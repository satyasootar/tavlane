//! The Board: a column a lane, folded lanes as strips, swimlanes, and cards that move by the pointer or
//! the keyboard. A store change replaces single cards (`fill`); the frame is built again only when the
//! lanes, or what cards show, change. A drag is the desktop's own; what is drawn here is the gap where
//! the card would land, which opens and closes so the cards around it slide.

use std::cell::{Cell, RefCell};
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, glib, graphene, gsk, pango};
use gtk4 as gtk;
use tavlane_core::{AgentSession, Lane, Priority, SwimlaneMove, TaskItem, TaskStatus};

use crate::toasts::{self, Toast};
use crate::ui::{self, Glyph, Item};
use crate::{A, State, Swim, dialogs, motion, pages, picks};

const LANE: i32 = 268;
const STRIP: i32 = 40;
const LIFTED: i32 = 340;
/// A lane makes this many cards, and as many more each time its end comes near.
const STEP: usize = 40;

struct Card {
    id: String,
    made: String,
    widget: gtk::Box,
}

/// One swimlane: the value its tasks have, and what a card dropped in it gets.
struct Group {
    key: String,
    name: String,
    glyph: Option<Glyph>,
    to: SwimlaneMove,
}

/// Where cards lie: a lane, or a lane's part of one swimlane.
pub struct Place {
    lane: String,
    group: Option<Rc<Group>>,
    column: usize,
    row: usize,
    folded: bool,
    /// What takes a drop and shows it.
    area: gtk::Box,
    holder: gtk::Box,
    cards: RefCell<Vec<Card>>,
}

struct Head {
    lane: String,
    count: gtk::Label,
    ring: gtk::DrawingArea,
    tasks: Cell<usize>,
}

pub struct Board {
    heads: Vec<Head>,
    places: Vec<Rc<Place>>,
    bands: Vec<(Rc<Group>, gtk::Label)>,
    /// All of it, which gets room at its end for the task panel over it.
    body: gtk::Box,
}

impl Board {
    /// The task panel covers this much of the board's right.
    pub fn cover(&self, wide: i32) {
        self.body.set_margin_end(wide);
    }

    /// Scrolls just enough sideways to bring a card out from under the panel, once the panel has its size.
    pub fn bring_out(&self, app: &A, id: &str) {
        let find = |place: &Rc<Place>| place.cards.borrow().iter().find(|c| c.id == id).map(|c| c.widget.clone());
        let Some(card) = self.places.iter().find_map(find) else { return };
        let (body, bar, panel) = (self.body.clone(), app.adjustment("board"), app.panel.clone());
        glib::timeout_add_local_once(Duration::from_millis(60), move || {
            let Some(at) = card.compute_bounds(&body) else { return };
            let (left, right) = (f64::from(at.x()), f64::from(at.x() + at.width()));
            let room = bar.page_size() - f64::from(panel.width());
            let from = bar.value();
            let to = if right > from + room - 16.0 { (right + 16.0 - room).min(left - 16.0) } else { from };
            let to = if left < to + 16.0 { (left - 16.0).max(0.0) } else { to };
            if (to - from).abs() > 1.0 {
                let own = bar.clone();
                motion::run(&body, 220, move |left| {
                    own.set_value(to + (from - to) * left);
                    true
                });
            }
        });
    }
}

/// The card in the air, by the pointer or by the keyboard; the List uses it for its rows.
pub struct Drag {
    pub id: String,
    lane: String,
    group: Option<Rc<Group>>,
    height: i32,
    /// How far under its top edge the card is held.
    hold: f64,
    keys: bool,
    card: Option<gtk::Box>,
    at: Option<(Rc<Place>, usize)>,
    gap: Option<gtk::Revealer>,
}

impl Drag {
    pub fn row(task: &TaskItem) -> Drag {
        Drag {
            id: task.id.clone(),
            lane: task.lane_id.clone(),
            group: None,
            height: 0,
            hold: 0.0,
            keys: false,
            card: None,
            at: None,
            gap: None,
        }
    }
}

/// A task's id as people write it, `WEB-12`.
pub fn name(app: &A, id: &str) -> String {
    let s = app.st.borrow();
    let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
    s.tasks.iter().find(|t| t.id == id).map_or_else(String::new, |t| pages::task_id(key, t))
}

/// Where a task lands in its whole lane when it is let go under `above` of the tasks shown there. Both
/// lists are without the task itself; a filter, a swimlane, or the Done window can hide some of the lane.
pub fn landing(whole: &[&str], shown: &[&str], above: usize) -> usize {
    let at = |id: &str| whole.iter().position(|other| *other == id);
    match shown.get(above) {
        Some(next) => at(next).unwrap_or(whole.len()),
        None => shown.last().and_then(|last| at(last)).map_or(whole.len(), |last| last + 1),
    }
}

/// Moves a task and says so, with an Undo that puts it back in its lane and place.
pub fn move_task(app: &A, id: &str, lane: &str, index: usize, swim: Option<SwimlaneMove>) {
    let Some(before) = app.task(id) else { return };
    let (at, to, done) = {
        let s = app.st.borrow();
        let at = s.tasks.iter().filter(|t| t.lane_id == before.lane_id).position(|t| t.id == id).unwrap_or(0);
        let Some(to) = s.lanes.iter().find(|l| l.id == lane) else { return };
        (at, to.name.clone(), to.status == TaskStatus::Done)
    };
    if before.lane_id == lane && at == index && swim.is_none() {
        return app.refresh();
    }
    let Some(after) = app.act(app.store.move_task_to_swimlane(id.into(), lane.into(), index as u32, swim)) else {
        return;
    };
    if done && let Some(board) = app.board.borrow().as_ref() {
        board.tick(lane);
    }
    let name = name(app, id);
    let says = if before.lane_id == lane { format!("{name} moved in {to}") } else { format!("{name} moved to {to}") };
    let a = app.clone();
    let undo = move || {
        if a.act(a.store.move_task(before.id.clone(), before.lane_id.clone(), at as u32)).is_none() {
            return;
        }
        // What the swimlane set goes back too, on the task as it is now.
        let values = |t: &TaskItem| (t.module_id.clone(), t.priority, t.label_ids.clone());
        if values(&before) != values(&after)
            && let Ok(Some(now)) = a.store.task(before.id.clone())
        {
            let (module_id, priority, label_ids) = values(&before);
            let back = TaskItem { module_id, priority, label_ids, ..now.clone() };
            a.act(a.store.update_task_from(now, back));
        }
    };
    toasts::show(app, &says, Some(Box::new(undo)));
}

/// Asks unless the setting is off. A deleted task is archived first, and gone for good once the message
/// with its Undo has gone, so an app that stops in between loses nothing.
pub fn delete_task(app: &A, id: &str) {
    if app.task(id).is_none() {
        return;
    }
    let (a, own) = (app.clone(), id.to_string());
    let delete = move || delete_after(&a, &own);
    if !app.st.borrow().ask_deletes {
        return delete();
    }
    let (a, own) = (app.clone(), id.to_string());
    let archive = Box::new(move || picks::archive(&a, vec![own.clone()]));
    dialogs::confirm_or(
        app,
        &format!("Delete {}?", name(app, id)),
        "Its history and files go too. You can undo this for 10 seconds, or archive it and keep everything.",
        "Delete",
        Some(("Archive instead", archive)),
        delete,
    );
}

fn delete_after(app: &A, id: &str) {
    let text = format!("{} deleted", name(app, id));
    let put = |app: &A, id: &str, away: bool| {
        picks::call(app, "set_tasks_archived", &serde_json::json!({ "ids": [id], "archived": away }))
    };
    if !put(app, id, true) {
        return;
    }
    let (a, own) = (app.clone(), id.to_string());
    let undo: Box<dyn Fn()> = Box::new(move || {
        put(&a, &own, false);
    });
    let (a, own) = (app.clone(), id.to_string());
    let gone: Box<dyn Fn()> = Box::new(move || {
        // Restored in the Archive meanwhile, it stays.
        if a.store.task(own.clone()).ok().flatten().is_some_and(|task| task.archived_at.is_some()) {
            a.act(a.store.delete_task(own.clone()));
        }
    });
    let actions = vec![("Undo".to_string(), undo)];
    toasts::say(app, Toast { id: "task-deleted", text, actions, stays: 10, gone: Some(gone), ..Toast::default() });
}

/// Scrolls while something is dragged near an edge of `scroller`.
pub fn auto_scroll(scroller: &gtk::ScrolledWindow, sideways: bool) {
    const EDGE: f64 = 44.0;
    let speed = Rc::new(Cell::new(0.0));
    let motion = gtk::DropControllerMotion::new();
    let weak = scroller.downgrade();
    let of = speed.clone();
    motion.connect_motion(move |_, x, y| {
        let Some(scroller) = weak.upgrade() else { return };
        let (at, size) = if sideways { (x, scroller.width()) } else { (y, scroller.height()) };
        let far = f64::from(size) - at;
        let new = if at < EDGE {
            (at - EDGE) / 3.0
        } else if far < EDGE {
            (EDGE - far) / 3.0
        } else {
            0.0
        };
        if of.replace(new) == 0.0 && new != 0.0 {
            let (of, adjustment) = (of.clone(), if sideways { scroller.hadjustment() } else { scroller.vadjustment() });
            glib::timeout_add_local(Duration::from_millis(16), move || {
                adjustment.set_value(adjustment.value() + of.get());
                if of.get() == 0.0 { glib::ControlFlow::Break } else { glib::ControlFlow::Continue }
            });
        }
    });
    motion.connect_leave(move |_| speed.set(0.0));
    scroller.add_controller(motion);
}

/// The picture that follows the pointer: the card as it is, a little larger, turned, over a shadow.
pub fn lifted(widget: &impl IsA<gtk::Widget>, turn: f32) -> Option<gdk::Paintable> {
    const ROOM: f32 = 16.0;
    // A row's picture is its first part: whole, it would cover the line that says where it lands.
    let (w, h) = (widget.width().min(LIFTED) as f32, widget.height() as f32);
    let snapshot = gtk::Snapshot::new();
    snapshot.translate(&graphene::Point::new(ROOM, ROOM));
    snapshot.rotate(turn);
    snapshot.scale(1.02, 1.02);
    let edge = gsk::RoundedRect::from_rect(graphene::Rect::new(0.0, 0.0, w, h), 8.0);
    snapshot.append_outset_shadow(&edge, &gdk::RGBA::new(0.0, 0.0, 0.0, 0.25), 0.0, 4.0, 0.0, 12.0);
    let ground = ui::color("raised").rgba();
    snapshot.push_rounded_clip(&edge);
    snapshot.append_color(&ground, &graphene::Rect::new(0.0, 0.0, w, h));
    gtk::WidgetPaintable::new(Some(widget)).current_image().snapshot(
        &snapshot,
        f64::from(widget.width()),
        f64::from(h),
    );
    snapshot.pop();
    snapshot.to_paintable(Some(&graphene::Size::new(w * 1.02 + 2.0 * ROOM, h * 1.02 + 2.0 * ROOM)))
}

/// `lifted`, held where the widget was pressed. Runs `begin` once the drag is on, with how far
/// under its top edge it is held, and `end` as it ends.
pub fn drags(
    widget: &gtk::Box,
    turn: f32,
    id: impl Fn() -> Option<String> + 'static,
    begin: impl Fn(f64) + 'static,
    end: impl Fn() + 'static,
) {
    let drag = gtk::DragSource::new();
    drag.set_actions(gdk::DragAction::MOVE);
    let hold = Rc::new(Cell::new((0.0, 0.0)));
    let held = hold.clone();
    drag.connect_prepare(move |_, x, y| {
        held.set((x, y));
        id().map(|id| gdk::ContentProvider::for_value(&id.to_value()))
    });
    let (weak, begin) = (widget.downgrade(), Rc::new(begin));
    let escape: Rc<RefCell<Option<(gtk::Root, gtk::EventControllerKey)>>> = Rc::default();
    let listens = escape.clone();
    drag.connect_drag_begin(move |drag, _| {
        let Some(widget) = weak.upgrade() else { return };
        let (x, y) = hold.get();
        drag.set_icon(lifted(&widget, turn).as_ref(), (x as i32).min(LIFTED - 20) + 16, y as i32 + 16);
        // On X11 GTK can miss Escape while a drag is on; the window hears it.
        if let Some(root) = widget.root() {
            let keys = gtk::EventControllerKey::new();
            keys.set_propagation_phase(gtk::PropagationPhase::Capture);
            let source = drag.downgrade();
            keys.connect_key_pressed(move |_, key, _, _| {
                if key != gdk::Key::Escape {
                    return glib::Propagation::Proceed;
                }
                source.upgrade().inspect(|drag| drag.drag_cancel());
                glib::Propagation::Stop
            });
            root.add_controller(keys.clone());
            if let Some(old) = escape.replace(Some((root, keys))) {
                old.0.remove_controller(&old.1);
            }
        }
        // Not in this call: it hides the widget the drag is just starting from.
        let begin = begin.clone();
        glib::idle_add_local_once(move || begin(y));
    });
    drag.connect_drag_end(move |_, _, _| {
        if let Some((root, keys)) = listens.take() {
            root.remove_controller(&keys);
        }
        end();
    });
    widget.add_controller(drag);
}

impl Board {
    fn tick(&self, lane: &str) {
        let Some(head) = self.heads.iter().find(|head| head.lane == lane) else { return };
        let ring = head.ring.clone();
        ring.add_css_class("ob-tick");
        glib::timeout_add_local_once(Duration::from_millis(400), move || ring.remove_css_class("ob-tick"));
    }

    /// The lanes' numbers, as they would be if the card in the air were let go now.
    fn show_counts(&self, drag: Option<&Drag>) {
        for head in &self.heads {
            let mut count = head.tasks.get() as i64;
            if let Some((drag, (to, _))) = drag.and_then(|drag| drag.at.as_ref().map(|at| (drag, at))) {
                count += i64::from(to.lane == head.lane) - i64::from(drag.lane == head.lane);
            }
            head.count.set_text(&count.max(0).to_string());
        }
    }

    fn place(&self, column: i64, row: i64) -> Option<&Rc<Place>> {
        self.places.iter().find(|p| (p.column as i64, p.row as i64) == (column, row))
    }

    /// The open place `step` columns along, past folded lanes; only one with cards when `cards`.
    fn beside(&self, from: &Place, step: i64, cards: bool) -> Option<&Rc<Place>> {
        let mut column = from.column as i64 + step;
        while let Some(place) = self.place(column, from.row as i64) {
            if !place.folded && !(cards && place.cards.borrow().is_empty()) {
                return Some(place);
            }
            column += step;
        }
        None
    }
}

impl Place {
    /// The cards that stay while `drag` is in the air.
    fn others(&self, drag: &str) -> Vec<gtk::Box> {
        self.cards.borrow().iter().filter(|c| c.id != drag).map(|c| c.widget.clone()).collect()
    }

    /// How many cards are above the top edge of the one in the air, counted as if there were no gap: so the gap that opens
    /// doesn't move what is measured.
    fn above(&self, drag: &str, y: f64) -> usize {
        let Some(top) = self.area.compute_point(&self.holder, &graphene::Point::new(0.0, y as f32)) else { return 0 };
        let mut under = f64::from(top.y());
        self.others(drag)
            .iter()
            .take_while(|card| {
                let height = f64::from(card.height()) + 8.0;
                under -= height;
                under > -height / 2.0
            })
            .count()
    }
}

fn close(gap: &gtk::Revealer) {
    gap.set_reveal_child(false);
    let gap = gap.clone();
    glib::timeout_add_local_once(Duration::from_millis(200), move || {
        if let Some(holder) = gap.parent().and_downcast::<gtk::Box>() {
            holder.remove(&gap);
        }
    });
}

/// Opens the gap in `place` under `above` cards, and closes the one before it.
fn show_gap(app: &A, place: &Rc<Place>, above: usize, moves: bool) {
    let mut drag = app.drag.borrow_mut();
    let Some(drag) = drag.as_mut() else { return };
    if drag.at.as_ref().is_some_and(|(old, at)| Rc::ptr_eq(old, place) && *at == above) && drag.gap.is_some() {
        return;
    }
    if let Some((old, _)) = &drag.at {
        old.area.remove_css_class("ob-drop");
    }
    if let Some(old) = drag.gap.take() {
        close(&old);
    }
    place.area.add_css_class("ob-drop");
    drag.at = Some((place.clone(), above));
    if !place.folded {
        let room = ui::hbox(0);
        room.add_css_class("ob-gap");
        room.set_size_request(-1, drag.height);
        let gap = gtk::Revealer::new();
        gap.set_transition_type(gtk::RevealerTransitionType::SlideDown);
        gap.set_transition_duration(if moves { 180 } else { 0 });
        gap.set_child(Some(&room));
        let before = above.checked_sub(1).and_then(|at| place.others(&drag.id).get(at).cloned());
        place.holder.insert_child_after(&gap, before.as_ref());
        gap.set_reveal_child(true);
        gap.set_transition_duration(180);
        drag.gap = Some(gap);
    }
    if let Some(board) = app.board.borrow().as_ref() {
        board.show_counts(Some(drag));
    }
}

/// The pointer left the lanes: nothing would take the card now.
fn no_gap(app: &A) {
    let mut drag = app.drag.borrow_mut();
    let Some(drag) = drag.as_mut() else { return };
    if let Some((old, _)) = drag.at.take() {
        old.area.remove_css_class("ob-drop");
    }
    if let Some(gap) = drag.gap.take() {
        close(&gap);
    }
    if let Some(board) = app.board.borrow().as_ref() {
        board.show_counts(None);
    }
}

/// Ends a drag with nothing moved: the card is back where it was.
pub fn end_drag(app: &A) {
    let Some(drag) = app.drag.take() else { return };
    if let Some((place, _)) = &drag.at {
        place.area.remove_css_class("ob-drop");
    }
    if let Some(gap) = &drag.gap {
        gap.set_transition_duration(0);
        close(gap);
    }
    if let Some(card) = &drag.card {
        card.set_visible(true);
        card.remove_css_class("ob-carried");
    }
    if let Some(board) = app.board.borrow().as_ref() {
        board.show_counts(None);
    }
    // What changed in the store meanwhile, or in the lanes, is drawn now.
    app.refresh();
}

/// Lets the card go where the gap is. The gap stays until the redraw puts the card in its place.
fn land(app: &A) -> bool {
    let Some(drag) = app.drag.take() else { return false };
    let Some((place, above)) = drag.at.clone() else { return false };
    place.area.remove_css_class("ob-drop");
    if let Some(card) = &drag.card {
        card.remove_css_class("ob-carried");
    }
    let index = {
        let s = app.st.borrow();
        let whole: Vec<&str> =
            s.tasks.iter().filter(|t| t.lane_id == place.lane && t.id != drag.id).map(|t| t.id.as_str()).collect();
        let Some(lane) = s.lanes.iter().find(|l| l.id == place.lane) else { return false };
        let shown: Vec<&str> = of_place(&s, lane, place.group.as_deref())
            .iter()
            .map(|t| t.id.as_str())
            .filter(|id| *id != drag.id)
            .collect();
        if place.folded { 0 } else { landing(&whole, &shown, above) }
    };
    let swim = place.group.as_ref().filter(|to| drag.group.as_ref().is_none_or(|from| from.key != to.key)).map(|to| {
        match (&to.to, drag.group.as_ref().map(|from| &from.to)) {
            // The label of the row it came from goes, the others stay.
            (SwimlaneMove::Label { to_label_id, .. }, Some(SwimlaneMove::Label { to_label_id: from, .. })) => {
                SwimlaneMove::Label { from_label_id: from.clone(), to_label_id: to_label_id.clone() }
            }
            (to, _) => to.clone(),
        }
    });
    move_task(app, &drag.id, &place.lane, index, swim);
    true
}

fn takes_drop(app: &A, place: &Rc<Place>) {
    let drop = gtk::DropTarget::new(glib::types::Type::STRING, gdk::DragAction::MOVE);
    let over = {
        let (a, place) = (app.clone(), place.clone());
        move |y: f64| {
            // Something else in the air, like a project of the switcher.
            let held = a.drag.borrow().as_ref().map(|d| (d.id.clone(), d.hold));
            let Some((id, hold)) = held else { return gdk::DragAction::empty() };
            show_gap(&a, &place, place.above(&id, y - hold), true);
            gdk::DragAction::MOVE
        }
    };
    let enter = over.clone();
    drop.connect_enter(move |_, _, y| enter(y));
    drop.connect_motion(move |_, _, y| over(y));
    let a = app.clone();
    drop.connect_leave(move |_| no_gap(&a));
    let (a, to) = (app.clone(), place.clone());
    drop.connect_drop(move |_, _, _, y| {
        let Some((id, hold)) = a.drag.borrow().as_ref().map(|d| (d.id.clone(), d.hold)) else { return false };
        // GTK says the pointer left before it says the card was dropped.
        show_gap(&a, &to, to.above(&id, y - hold), false);
        land(&a)
    });
    place.area.add_controller(drop);
}

// ---- cards ----

fn card(app: &A, s: &State, key: &str, place: &Rc<Place>, task: &TaskItem) -> gtk::Box {
    let [with_id, with_prio, with_due, with_labels, with_module, with_kind, with_start, with_maker] = s.show;
    let done = task.status == TaskStatus::Done;
    let card = ui::tab_stop(gtk::Orientation::Vertical, 6);
    card.set_widget_name(&format!("card-{}", task.id));
    card.add_css_class("ob-card");
    if done {
        card.add_css_class("ob-done");
    }
    card.update_property(&[gtk::accessible::Property::Label(&pages::says(s, key, task))]);

    let top = ui::hbox(6);
    top.set_height_request(16);
    if with_id {
        top.append(&ui::lbl(&pages::task_id(key, task), "faint small"));
    }
    if s.blocked.contains(&task.id) {
        top.append(&ui::lbl("Blocked", "late small"));
    }
    top.append(&ui::spacer());
    if with_kind || task.kind == tavlane_core::TaskKind::Bug {
        top.append(&ui::glyph(Glyph::Kind(task.kind), 14));
    }
    if with_prio && task.priority != Priority::NoPriority {
        let bars = ui::glyph(Glyph::Prio(task.priority), 14);
        bars.set_tooltip_text(Some(ui::prio_title(task.priority)));
        top.append(&bars);
    }
    if top.observe_children().n_items() > 1 {
        card.append(&top);
    }

    let title = ui::wrapped(&task.title, "card-title", 30);
    title.set_lines(3);
    title.set_ellipsize(pango::EllipsizeMode::End);
    card.append(&title);

    let facts = ui::hbox(6);
    let labels: Vec<_> = s.labels.iter().filter(|l| with_labels && task.label_ids.contains(&l.id)).collect();
    if let Some(first) = labels.first() {
        facts.append(&ui::glyph(Glyph::Dot(ui::label_color(&first.color)), 10));
        let more = if labels.len() > 1 { format!("{} +{}", first.name, labels.len() - 1) } else { first.name.clone() };
        facts.append(&ui::lbl(&more, "dim small"));
    }
    if let Some(module) = s.modules.iter().find(|m| with_module && Some(&m.id) == task.module_id.as_ref()) {
        facts.append(&ui::lbl(&module.name, "faint small"));
    }
    if with_maker && !task.created_by.is_empty() {
        facts.append(&ui::lbl(&format!("by {}", task.created_by), "faint small"));
    }
    let start = task.start_date.as_ref().filter(|_| with_start).map(|day| ui::due_text(day));
    let due = task.due_date.as_ref().filter(|_| with_due);
    if start.is_some() || due.is_some() {
        facts.append(&ui::spacer());
        let mut text = start.unwrap_or_default();
        if let Some(due) = due {
            text += if text.is_empty() { "" } else { " to " };
            text += &ui::due_text(due);
        }
        let date = ui::lbl(&text, &format!("small {}", pages::due_class(task)));
        date.set_ellipsize(pango::EllipsizeMode::None);
        facts.append(&date);
    }
    if facts.first_child().is_some() {
        card.append(&facts);
    }

    if task.agent_session.holds() {
        let row = ui::hbox(8);
        row.add_css_class("ob-agent");
        let stuck = task.agent_session == AgentSession::Blocked;
        let dot = ui::hbox(0);
        dot.add_css_class(if stuck { "ob-dot-stuck" } else { "ob-dot-live" });
        dot.set_valign(gtk::Align::Center);
        if !stuck {
            motion::live(&dot);
        }
        row.append(&dot);
        let says = if stuck { "needs you" } else { "is working" };
        row.append(&ui::lbl(&format!("{} {says}", task.agent), if stuck { "today small" } else { "accent small" }));
        card.append(&row);
    }

    let (a, id, own) = (app.clone(), task.id.clone(), card.downgrade());
    ui::on_click(&card, move || {
        if let Some(own) = own.upgrade() {
            own.grab_focus();
        }
        a.select(Some(id.clone()));
    });
    let (a, id) = (app.clone(), task.id.clone());
    ui::on_double_click(&card, move || a.open_page(&id));
    let (a, id, target) = (app.clone(), task.id.clone(), card.downgrade());
    ui::on_right_click(&card, move |x, y| {
        // The task as it is now: a card outlives changes that don't show on it.
        if let Some((task, target)) = a.task(&id).zip(target.upgrade()) {
            ui::context_menu(&target, x, y, pages::task_items(&a, &task));
        }
    });
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, id, at) = (app.clone(), task.id.clone(), place.clone());
    keys.connect_key_pressed(move |_, key, _, mods| on_key(&a, &at, &id, key, mods));
    card.add_controller(keys);

    let (own, id, a, from) = (card.downgrade(), task.id.clone(), app.clone(), place.clone());
    let begin = move |hold| {
        let Some(own) = own.upgrade() else { return };
        pick_up(&a, &from, &id, &own, Some(hold));
        own.set_visible(false);
    };
    let (id, a) = (task.id.clone(), app.clone());
    drags(
        &card,
        1.2,
        move || Some(id.clone()),
        begin,
        move || {
            if a.drag.borrow().as_ref().is_some_and(|drag| !drag.keys) {
                end_drag(&a);
            }
        },
    );
    card
}

fn pick_up(app: &A, place: &Rc<Place>, id: &str, card: &gtk::Box, hold: Option<f64>) {
    end_drag(app);
    let above = place.cards.borrow().iter().position(|c| c.id == id).unwrap_or(0);
    app.drag.replace(Some(Drag {
        id: id.to_string(),
        lane: place.lane.clone(),
        group: place.group.clone(),
        height: card.height(),
        hold: hold.unwrap_or(0.0),
        keys: hold.is_none(),
        card: Some(card.clone()),
        at: None,
        gap: None,
    }));
    show_gap(app, place, above, false);
}

/// Says where a card picked up by the keyboard is now.
fn say_place(app: &A) {
    let says = {
        let drag = app.drag.borrow();
        let Some((drag, (place, above))) = drag.as_ref().and_then(|d| d.at.as_ref().map(|at| (d, at))) else { return };
        let s = app.st.borrow();
        let lane = s.lanes.iter().find(|l| l.id == place.lane).map_or("", |l| l.name.as_str());
        let group = place.group.as_ref().map_or(String::new(), |g| format!(", {}", g.name));
        format!("{lane}{group}, place {} of {}", above + 1, place.others(&drag.id).len() + 1)
    };
    toasts::say(app, Toast { id: "drag", text: says, ..Toast::default() });
}

fn on_key(app: &A, place: &Rc<Place>, id: &str, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
    use gdk::Key;
    if mods.intersects(gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::ALT_MASK) {
        return glib::Propagation::Proceed;
    }
    let Some(board) = app.board.borrow().clone() else { return glib::Propagation::Proceed };
    let carried = app.drag.borrow().as_ref().filter(|d| d.keys).and_then(|d| d.at.clone());
    if let Some((at, above)) = carried {
        let count = at.others(id).len();
        let to = match key {
            Key::Up => (above > 0).then(|| (at.clone(), above - 1)),
            Key::Down => (above < count).then(|| (at.clone(), above + 1)),
            Key::Left | Key::Right => board
                .beside(&at, if key == Key::Left { -1 } else { 1 }, false)
                .map(|to| (to.clone(), above.min(to.others(id).len()))),
            Key::space | Key::Return | Key::KP_Enter => {
                land(app);
                None
            }
            Key::Escape => {
                end_drag(app);
                toasts::dismiss(app, "drag");
                None
            }
            _ => return glib::Propagation::Proceed,
        };
        if let Some((to, above)) = to {
            show_gap(app, &to, above, true);
            say_place(app);
        }
        return glib::Propagation::Stop;
    }
    let focus = |place: &Place, at: usize| {
        let cards = place.cards.borrow();
        if let Some(card) = cards.get(at.min(cards.len().saturating_sub(1))) {
            card.widget.grab_focus();
        }
    };
    let at = place.cards.borrow().iter().position(|c| c.id == id).unwrap_or(0);
    match key {
        Key::Up if at > 0 => focus(place, at - 1),
        Key::Down if at + 1 < place.cards.borrow().len() => focus(place, at + 1),
        // On into the swimlane above or below.
        Key::Up | Key::Down => {
            let step = if key == Key::Up { -1 } else { 1 };
            if let Some(next) = board.place(place.column as i64, place.row as i64 + step) {
                focus(next, if step < 0 { usize::MAX } else { 0 });
            }
        }
        Key::Left | Key::Right => {
            if let Some(next) = board.beside(place, if key == Key::Left { -1 } else { 1 }, true) {
                focus(next, at);
            }
        }
        Key::space => {
            let card = place.cards.borrow().get(at).map(|c| c.widget.clone());
            if let Some(card) = card {
                pick_up(app, place, id, &card, None);
                card.add_css_class("ob-carried");
                let says =
                    format!("{} is picked up. Arrows move it, Space lets it go, Esc puts it back", name(app, id));
                toasts::show(app, &says, None);
            }
        }
        Key::Delete => delete_task(app, id),
        _ => {
            let card = place.cards.borrow().get(at).map(|c| c.widget.clone());
            let Some((pick, card)) = picks::of_key(key).zip(card) else { return glib::Propagation::Proceed };
            picks::show(app, pick, vec![id.to_string()], &card);
        }
    }
    glib::Propagation::Stop
}

// ---- lanes ----

/// Deletes a lane after its tasks went to another, with an Undo.
pub fn remove_lane(app: &A, lane: &Lane, to: &Lane, count: usize) {
    let Some(removed) = app.act(app.store.remove_lane(lane.id.clone(), to.id.clone())) else { return };
    let a = app.clone();
    let undo = move || {
        a.act(a.store.restore_lane(removed.clone()));
    };
    let name = &lane.name;
    let says =
        if count == 0 { format!("{name} deleted") } else { format!("{name} deleted, tasks moved to {}", to.name) };
    toasts::show(app, &says, Some(Box::new(undo)));
}

/// Deletes a lane: at once when it is empty, else asks where its tasks go. Either way there is an Undo.
fn delete_lane(app: &A, lane: &Lane) {
    let (others, count) = {
        let s = app.st.borrow();
        let others: Vec<Lane> = s.lanes.iter().filter(|l| l.id != lane.id).cloned().collect();
        (others, s.tasks.iter().filter(|t| t.lane_id == lane.id).count())
    };
    let (a, own) = (app.clone(), lane.clone());
    let remove = move |to: &Lane| remove_lane(&a, &own, to, count);
    let Some(first) = others.first().cloned() else { return };
    if count == 0 {
        return remove(&first);
    }
    let (window, body) = dialogs::modal(app, &format!("Delete {}", lane.name), 380);
    let tasks = if count == 1 { "1 task".to_string() } else { format!("{count} tasks") };
    body.append(&ui::lbl(&format!("Where do its {tasks} go?"), ""));
    let names: Vec<&str> = others.iter().map(|l| l.name.as_str()).collect();
    let to = gtk::DropDown::from_strings(&names);
    body.append(&to);
    let weak = window.downgrade();
    body.append(&dialogs::buttons(&window, "Delete column", move || {
        remove(&others[(to.selected() as usize).min(others.len() - 1)]);
        if let Some(window) = weak.upgrade() {
            window.close();
        }
    }));
    window.present();
}

pub fn add_lane(app: &A) {
    let a = app.clone();
    dialogs::prompt(app, "New column", "", move |name| {
        let pid = a.st.borrow().pid.clone();
        a.act(a.store.create_lane(pid, name, TaskStatus::Doing));
    });
}

fn lane_items(app: &A, lane: &Lane, rename: Rc<dyn Fn()>) -> Vec<Item> {
    let s = app.st.borrow();
    let mut items = vec![ui::item("Rename", move || rename())];
    let (a, id, folded) = (app.clone(), lane.id.clone(), s.folded(lane));
    items.push(ui::item(if folded { "Open" } else { "Collapse" }, move || a.fold(&id, !folded)));
    // The backlog keeps its type and its place as the first column.
    if lane.status != TaskStatus::Backlog {
        for (status, title) in
            [(TaskStatus::Todo, "To Do"), (TaskStatus::Doing, "In Progress"), (TaskStatus::Done, "Done")]
        {
            if status != lane.status {
                let (a, id) = (app.clone(), lane.id.clone());
                items.push(ui::item(&format!("Counts as {title}"), move || {
                    a.act(a.store.set_lane_status(id.clone(), status));
                }));
            }
        }
        let at = s.lanes.iter().position(|l| l.id == lane.id).unwrap_or(0);
        for (title, to) in [("Move left", at.wrapping_sub(1)), ("Move right", at + 1)] {
            if (1..s.lanes.len()).contains(&to) {
                let (a, id) = (app.clone(), lane.id.clone());
                items.push(ui::item(title, move || {
                    a.act(a.store.move_lane(id.clone(), to as u32));
                }));
            }
        }
    }
    let a = app.clone();
    items.push(ui::item("Add a column", move || add_lane(&a)));
    if lane.status != TaskStatus::Backlog {
        let (a, lane) = (app.clone(), lane.clone());
        items.push(ui::item("Delete column", move || delete_lane(&a, &lane)));
    }
    items
}

/// Opens the lane's menu where it was right-clicked.
fn lane_menu(app: &A, widget: &impl IsA<gtk::Widget>, lane: &Lane, rename: Rc<dyn Fn()>) {
    let (a, lane, target) = (app.clone(), lane.clone(), widget.clone().upcast::<gtk::Widget>().downgrade());
    ui::on_right_click(widget, move |x, y| {
        if let Some(target) = target.upgrade() {
            ui::context_menu(&target, x, y, lane_items(&a, &lane, rename.clone()));
        }
    });
}

/// An open lane's header: ring, name (a double click renames it in place), count, menu, collapse, plus.
fn head(app: &A, s: &State, lane: &Lane, add: impl Fn() + 'static) -> (gtk::Box, Head) {
    let row = ui::hbox(8);
    row.add_css_class("ob-lane-head");
    let ring = ui::lane_glyph(&s.lanes, lane, 16);
    row.append(&ring);
    let title = gtk::Stack::new();
    title.set_hhomogeneous(false);
    let name = ui::lbl(&lane.name, "strong13");
    title.add_named(&name, Some("name"));
    let field = gtk::Entry::new();
    field.set_max_width_chars(14);
    title.add_named(&field, Some("field"));
    row.append(&title);
    let rename: Rc<dyn Fn()> = {
        let (title, field, name) = (title.clone(), field.clone(), lane.name.clone());
        Rc::new(move || {
            field.set_text(&name);
            title.set_visible_child_name("field");
            field.grab_focus();
        })
    };
    let (a, id, old, shown) = (app.clone(), lane.id.clone(), lane.name.clone(), title.clone());
    field.connect_activate(move |field| {
        let new = field.text().trim().to_string();
        shown.set_visible_child_name("name");
        if !new.is_empty() && new != old {
            a.act(a.store.rename_lane(id.clone(), new));
        }
    });
    leaves(&field, {
        let title = title.clone();
        move |_| title.set_visible_child_name("name")
    });
    let twice = gtk::GestureClick::new();
    let begin = rename.clone();
    twice.connect_pressed(move |_, presses, _, _| {
        if presses == 2 {
            begin();
        }
    });
    name.add_controller(twice);

    let count = ui::lbl("", "count");
    row.append(&count);
    row.append(&ui::spacer());
    let dots = gtk::MenuButton::new();
    dots.set_child(Some(&ui::icon("dots")));
    dots.add_css_class("ob-bare");
    dots.add_css_class("ob-ghost");
    dots.set_valign(gtk::Align::Center);
    dots.set_tooltip_text(Some("Column menu"));
    let (a, own, begin) = (app.clone(), lane.clone(), rename.clone());
    dots.set_create_popup_func(move |button| {
        button.set_popover(Some(&ui::menu(lane_items(&a, &own, begin.clone()))));
    });
    row.append(&dots);
    let (a, id) = (app.clone(), lane.id.clone());
    let fold = ui::button(&ui::icon("collapse"), "bare", &format!("Collapse {}", lane.name), move || a.fold(&id, true));
    fold.set_widget_name(&format!("fold-{}", lane.id));
    row.append(&fold);
    row.append(&ui::button(&ui::icon("plus"), "bare", &format!("New task in {}", lane.name), add));
    lane_menu(app, &row, lane, rename);
    (row, Head { lane: lane.id.clone(), count, ring, tasks: Cell::new(0) })
}

/// Runs `f` when the keyboard leaves a field or Escape is pressed in it (`true` then).
pub fn leaves(field: &gtk::Entry, f: impl Fn(bool) + 'static) {
    let f = Rc::new(f);
    let focus = gtk::EventControllerFocus::new();
    let left = f.clone();
    focus.connect_leave(move |_| left(false));
    field.add_controller(focus);
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    keys.connect_key_pressed(move |_, key, _, _| {
        if key != gdk::Key::Escape {
            return glib::Propagation::Proceed;
        }
        f(true);
        glib::Propagation::Stop
    });
    field.add_controller(keys);
}

fn new_place(lane: &Lane, group: Option<&Rc<Group>>, column: usize, row: usize, folded: bool) -> Rc<Place> {
    Rc::new(Place {
        lane: lane.id.clone(),
        group: group.cloned(),
        column,
        row,
        folded,
        area: ui::vbox(0),
        holder: ui::vbox(0),
        cards: RefCell::default(),
    })
}

/// An open lane without its cards: `fill` puts them in.
fn open_lane(app: &A, s: &State, lane: &Lane, column: usize) -> (Rc<Place>, Head) {
    let place = new_place(lane, None, column, 0, false);
    place.area.add_css_class("ob-lane");
    place.area.set_size_request(LANE, -1);
    let list = ui::vbox(0);
    // The plus opens this field at the top; Return adds and stays, Escape closes it.
    let field = gtk::Entry::new();
    field.set_placeholder_text(Some("Task title"));
    field.set_margin_bottom(8);
    field.set_visible(false);
    let (a, id) = (app.clone(), lane.id.clone());
    field.connect_activate(move |field| {
        let title = field.text().trim().to_string();
        if !title.is_empty() && a.act(a.store.create_task(id.clone(), title, a.st.borrow().new_on_top)).is_some() {
            field.set_text("");
        }
    });
    let own = field.downgrade();
    leaves(&field, move |escaped| {
        if let Some(field) = own.upgrade()
            && (escaped || field.text().trim().is_empty())
        {
            field.set_text("");
            field.set_visible(false);
        }
    });
    list.append(&field);
    list.append(&place.holder);
    let (head, counts) = head(app, s, lane, move || {
        field.set_visible(true);
        field.grab_focus();
    });
    place.area.append(&head);
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment(&format!("lane:{}", lane.id)))
        .vexpand(true)
        .child(&list)
        .build();
    auto_scroll(&scroller, false);
    // More cards as the end comes near.
    let (a, id) = (app.clone(), lane.id.clone());
    scroller.vadjustment().connect_value_changed(move |at| {
        if at.value() + 2.0 * at.page_size() < at.upper() {
            return;
        }
        let Ok(s) = a.st.try_borrow() else { return };
        let all = s.tasks.iter().filter(|t| t.lane_id == id).count();
        let mut limits = a.limits.borrow_mut();
        let limit = limits.entry(id.clone()).or_insert(STEP);
        if *limit < all {
            *limit += STEP;
            drop(limits);
            drop(s);
            a.refresh();
        }
    });
    place.area.append(&scroller);
    takes_drop(app, &place);
    (place, counts)
}

/// A folded lane: a strip that opens on a click, or Return or Space, and still takes a card.
fn strip(app: &A, s: &State, lane: &Lane, column: usize) -> (Rc<Place>, Head) {
    let place = new_place(lane, None, column, 0, true);
    let inside = ui::vbox(8);
    let ring = ui::lane_glyph(&s.lanes, lane, 16);
    ring.set_halign(gtk::Align::Center);
    inside.append(&ring);
    let count = ui::lbl("", "count");
    count.set_halign(gtk::Align::Center);
    inside.append(&count);
    let name = gtk::Label::new(Some(&lane.name));
    name.add_css_class("ob-strong13");
    let turned = gtk::Fixed::new();
    turned.put(&name, 0.0, 0.0);
    let place_at = gsk::Transform::new().translate(&graphene::Point::new(18.0, 0.0)).rotate(90.0);
    turned.set_child_transform(&name, Some(&place_at));
    turned.set_halign(gtk::Align::Center);
    inside.append(&turned);
    let (a, id) = (app.clone(), lane.id.clone());
    let open = ui::button(&inside, "strip-lane", &format!("Open {}", lane.name), move || a.fold(&id, false));
    open.set_widget_name(&format!("fold-{}", lane.id));
    open.set_valign(gtk::Align::Fill);
    open.set_vexpand(true);
    open.set_size_request(STRIP, -1);
    let (a, id, old) = (app.clone(), lane.id.clone(), lane.name.clone());
    let rename = Rc::new(move || {
        let (b, id) = (a.clone(), id.clone());
        dialogs::prompt(&a, "Rename column", &old, move |name| {
            b.act(b.store.rename_lane(id.clone(), name));
        });
    });
    lane_menu(app, &open, lane, rename);
    place.area.append(&open);
    takes_drop(app, &place);
    (place, Head { lane: lane.id.clone(), count, ring, tasks: Cell::new(0) })
}

/// The swimlanes of the open project, every value one, the last for tasks without.
fn groups(s: &State) -> Vec<Rc<Group>> {
    let group = |key: &str, name: &str, glyph: Option<Glyph>, to: SwimlaneMove| {
        Rc::new(Group { key: format!("{}-{key}", s.pid), name: name.to_string(), glyph, to })
    };
    match s.swim {
        Swim::None => Vec::new(),
        Swim::Priority => ui::PRIOS
            .iter()
            .map(|p| {
                let title = ui::prio_title(*p);
                group(title, title, Some(Glyph::Prio(*p)), SwimlaneMove::Priority { priority: *p })
            })
            .collect(),
        Swim::Module => {
            let of = |id| SwimlaneMove::Module { module_id: id };
            let some =
                s.modules.iter().map(|m| group(&m.id, &m.name, Some(Glyph::Icon("layers")), of(Some(m.id.clone()))));
            some.chain([group("module", "No module", None, of(None))]).collect()
        }
        Swim::Label => {
            let of = |id| SwimlaneMove::Label { from_label_id: None, to_label_id: id };
            let some = s
                .labels
                .iter()
                .map(|l| group(&l.id, &l.name, Some(Glyph::Dot(ui::label_color(&l.color))), of(Some(l.id.clone()))));
            some.chain([group("label", "No label", None, of(None))]).collect()
        }
    }
}

fn in_group(task: &TaskItem, group: &Group) -> bool {
    match &group.to {
        SwimlaneMove::Module { module_id } => task.module_id == *module_id,
        SwimlaneMove::Priority { priority } => task.priority == *priority,
        SwimlaneMove::Label { to_label_id: Some(id), .. } => task.label_ids.contains(id),
        SwimlaneMove::Label { to_label_id: None, .. } => task.label_ids.is_empty(),
    }
}

fn of_place<'a>(s: &'a State, lane: &Lane, group: Option<&Group>) -> Vec<&'a TaskItem> {
    let mut tasks = pages::shown(s, lane);
    tasks.retain(|task| group.is_none_or(|group| in_group(task, group)));
    tasks
}

fn columns(s: &State) -> Vec<&Lane> {
    let shows = |lane: &&Lane| match lane.status {
        TaskStatus::Backlog => s.backlog_column,
        TaskStatus::Done => s.done_shows != 2,
        _ => true,
    };
    s.lanes.iter().filter(shows).collect()
}

pub fn build(app: &A, s: &State) -> (gtk::Widget, Board) {
    let mut board = Board { heads: Vec::new(), places: Vec::new(), bands: Vec::new(), body: ui::hbox(0) };
    let body = if s.swim == Swim::None {
        let lanes = ui::hbox(12);
        lanes.add_css_class("ob-board");
        for (at, lane) in columns(s).into_iter().enumerate() {
            let (place, head) = if s.folded(lane) { strip(app, s, lane, at) } else { open_lane(app, s, lane, at) };
            lanes.append(&place.area);
            board.places.push(place);
            board.heads.push(head);
        }
        lanes
    } else {
        swimlanes(app, s, &mut board)
    };
    board.body = body.clone();
    let scroller = gtk::ScrolledWindow::builder()
        .vscrollbar_policy(gtk::PolicyType::Never)
        .hadjustment(&app.adjustment("board"))
        .child(&body)
        .build();
    auto_scroll(&scroller, true);
    (scroller.upcast(), board)
}

/// The lanes' headers once, and under them a band a group with a plain cell a lane.
fn swimlanes(app: &A, s: &State, board: &mut Board) -> gtk::Box {
    let body = ui::vbox(8);
    body.add_css_class("ob-board");
    let heads = ui::hbox(12);
    let columns = columns(s);
    for lane in &columns {
        let folded = s.folded(lane);
        if folded {
            let ring = ui::lane_glyph(&s.lanes, lane, 16);
            let inside = ui::hbox(4);
            inside.append(&ring);
            let count = ui::lbl("", "count");
            inside.append(&count);
            let (a, id) = (app.clone(), lane.id.clone());
            let open = ui::button(&inside, "bare", &format!("Open {}", lane.name), move || a.fold(&id, false));
            open.set_widget_name(&format!("fold-{}", lane.id));
            open.set_size_request(STRIP, 32);
            heads.append(&open);
            board.heads.push(Head { lane: lane.id.clone(), count, ring, tasks: Cell::new(0) });
        } else {
            let (a, id) = (app.clone(), lane.id.clone());
            let (row, head) = head(app, s, lane, move || crate::new_task::open(&a, Some(id.clone())));
            row.set_size_request(LANE, -1);
            heads.append(&row);
            board.heads.push(head);
        }
    }
    body.append(&heads);
    let rows = ui::vbox(8);
    for (at, group) in groups(s).iter().enumerate() {
        let folded = s.folded.get(&group.key).copied().unwrap_or(false);
        let line = ui::hbox(8);
        let chevron = ui::icon("chevron");
        chevron.add_css_class("ob-turns");
        if !folded {
            chevron.add_css_class("ob-open");
        }
        line.append(&chevron);
        if let Some(glyph) = group.glyph {
            line.append(&ui::glyph(glyph, 14));
        }
        line.append(&ui::lbl(&group.name, "strong13"));
        let count = ui::lbl("", "count");
        line.append(&count);
        let (a, key) = (app.clone(), group.key.clone());
        let tip = format!("{} {}", if folded { "Open" } else { "Collapse" }, group.name);
        let band = ui::button(&line, "band", &tip, move || a.fold(&key, !folded));
        band.set_widget_name(&format!("fold-{}", group.key));
        rows.append(&band);
        board.bands.push((group.clone(), count));
        if folded {
            continue;
        }
        let cells = ui::hbox(12);
        for (column, lane) in columns.iter().enumerate() {
            let folded = s.folded(lane);
            let place = new_place(lane, Some(group), column, at, folded);
            place.area.add_css_class("ob-cell");
            place.area.set_size_request(if folded { STRIP } else { LANE }, 40);
            if !folded {
                place.area.append(&place.holder);
            }
            takes_drop(app, &place);
            cells.append(&place.area);
            board.places.push(place);
        }
        rows.append(&cells);
    }
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment("swimlanes"))
        .vexpand(true)
        .child(&rows)
        .build();
    auto_scroll(&scroller, false);
    body.append(&scroller);
    body
}

/// Brings the Board to what the store has: a task that didn't change keeps its card, and with it the
/// pointer, the keyboard, and an open menu.
pub fn fill(app: &A, s: &State, board: &Board) {
    let Some(project) = s.projects.iter().find(|p| p.id == s.pid) else { return };
    let focused = gtk::prelude::RootExt::focus(&app.win).map(|w| w.widget_name()).filter(|n| n.starts_with("card-"));
    for head in &board.heads {
        let count = s.lanes.iter().find(|l| l.id == head.lane).map_or(0, |lane| pages::shown(s, lane).len());
        head.tasks.set(count);
    }
    for (group, count) in &board.bands {
        let lanes = columns(s);
        count.set_text(&lanes.iter().map(|lane| of_place(s, lane, Some(group)).len()).sum::<usize>().to_string());
    }
    for place in board.places.iter().filter(|place| !place.folded) {
        let Some(lane) = s.lanes.iter().find(|l| l.id == place.lane) else { continue };
        let mut child = place.holder.first_child();
        while let Some(widget) = child {
            child = widget.next_sibling();
            if widget.is::<gtk::Revealer>() {
                place.holder.remove(&widget);
            }
        }
        let limit = app.limits.borrow().get(&place.lane).copied().unwrap_or(STEP);
        let mut old = place.cards.take();
        let mut cards = Vec::new();
        for task in of_place(s, lane, place.group.as_deref()).into_iter().take(limit) {
            let made = format!("{task:?}{}", s.blocked.contains(&task.id));
            // The card a drag started from stays whatever changes on it: the drag ends with it.
            let held = app.drag.borrow().as_ref().is_some_and(|drag| drag.id == task.id);
            cards.push(match old.iter().position(|card| card.id == task.id && (held || card.made == made)) {
                Some(at) => old.swap_remove(at),
                None => Card { id: task.id.clone(), made, widget: card(app, s, &project.key, place, task) },
            });
        }
        for gone in old {
            app.let_go(&gone.widget);
            place.holder.remove(&gone.widget);
        }
        let mut before: Option<gtk::Widget> = None;
        for card in &cards {
            let widget = &card.widget;
            if widget.parent().is_none() {
                place.holder.insert_child_after(widget, before.as_ref());
            } else if widget.prev_sibling() != before {
                place.holder.reorder_child_after(widget, before.as_ref());
            }
            widget.set_visible(true);
            if s.selected.as_ref() == Some(&card.id) {
                widget.add_css_class("ob-sel");
            } else {
                widget.remove_css_class("ob-sel");
            }
            before = Some(widget.clone().upcast());
        }
        place.cards.replace(cards);
    }
    go_on(app, board);
    if let Some(name) = focused
        && gtk::prelude::RootExt::focus(&app.win).is_none_or(|now| now.widget_name() != name)
    {
        // After this redraw: taking the keyboard notes it in the state that is still read here.
        let a = app.clone();
        glib::idle_add_local_once(move || {
            ui::focus_named(a.page.upcast_ref(), &name);
        });
    }
}

/// A drag goes on over a redraw: its card, maybe a new one, is hidden again, and the gap is opened again.
fn go_on(app: &A, board: &Board) {
    let at = {
        let mut drag = app.drag.borrow_mut();
        let Some(drag) = drag.as_mut() else { return board.show_counts(None) };
        drag.gap = None;
        let had = drag.card.take();
        let from = board.places.iter().find(|p| {
            p.cards.borrow().iter().any(|c| c.id == drag.id)
                && p.group.as_ref().map(|g| &g.key) == drag.group.as_ref().map(|g| &g.key)
        });
        drag.card = from.and_then(|p| p.cards.borrow().iter().find(|c| c.id == drag.id).map(|c| c.widget.clone()));
        if !drag.keys && drag.card != had {
            // Someone moved it to another lane meanwhile: the drag's own card is gone.
            drag.card = None;
        }
        if let Some(card) = &drag.card {
            if drag.keys {
                card.add_css_class("ob-carried");
            } else {
                card.set_visible(false);
            }
        }
        drag.at.take()
    };
    if app.drag.borrow().as_ref().is_some_and(|drag| drag.card.is_none()) {
        // An agent archived or finished it, or a filter hides it.
        app.drag.take();
        return board.show_counts(None);
    }
    match at {
        Some((place, above)) => {
            let id = app.drag.borrow().as_ref().map(|d| d.id.clone()).unwrap_or_default();
            show_gap(app, &place, above.min(place.others(&id).len()), false);
            board.show_counts(app.drag.borrow().as_ref());
        }
        None => board.show_counts(None),
    }
}

#[cfg(test)]
mod tests {
    use super::landing;

    #[test]
    fn a_card_lands_where_the_gap_is_also_with_hidden_tasks() {
        let whole = ["a", "b", "c", "d"];
        assert_eq!(landing(&whole, &whole, 0), 0);
        assert_eq!(landing(&whole, &whole, 2), 2);
        assert_eq!(landing(&whole, &whole, 4), 4);
        // Only b and c are shown: above b, between them, and right under c, not at the lane's end.
        assert_eq!(landing(&whole, &["b", "c"], 0), 1);
        assert_eq!(landing(&whole, &["b", "c"], 1), 2);
        assert_eq!(landing(&whole, &["b", "c"], 2), 3);
        assert_eq!(landing(&whole, &[], 0), 4);
        assert_eq!(landing(&[], &[], 0), 0);
    }
}
