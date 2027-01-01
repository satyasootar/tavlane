//! The List: one line a task under a band a lane, in a `gtk::ListView`, so only the lines near the view
//! exist. A line's widgets are made once and written again as it is handed another task. A store change
//! replaces the lines that differ (`fill`), so the scroll place and the keyboard stay.

use std::cell::{Cell, OnceCell, RefCell};
use std::collections::HashMap;
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{AgentSession, Lane, Priority, TaskItem, TaskKind, TaskStatus};

use crate::picks::Pick;
use crate::ui::{self, Glyph};
use crate::{A, State, board, motion, pages, picks};

/// A line of the page: a lane's band, the field a new task is written in, or a task.
#[derive(Clone, Debug, PartialEq)]
enum Entry {
    Band(String),
    Add(String),
    Task(Box<TaskItem>),
}

impl Entry {
    fn key(&self) -> String {
        match self {
            Entry::Band(lane) => format!("band-{lane}"),
            Entry::Add(lane) => format!("add-{lane}"),
            Entry::Task(task) => task.id.clone(),
        }
    }
}

struct Band {
    root: gtk::Box,
    chevron: gtk::DrawingArea,
    ring: gtk::DrawingArea,
    name: gtk::Label,
    count: gtk::Label,
    lane: RefCell<String>,
}

struct Line {
    root: gtk::Box,
    check: gtk::CheckButton,
    ring: gtk::DrawingArea,
    id: gtk::Label,
    title: gtk::Label,
    bug: gtk::DrawingArea,
    dot: gtk::Box,
    agent: gtk::Label,
    label: gtk::Button,
    label_dot: gtk::DrawingArea,
    label_name: gtk::Label,
    module: gtk::Button,
    module_name: gtk::Label,
    prio: gtk::Button,
    prio_bars: gtk::DrawingArea,
    due: gtk::Button,
    due_day: gtk::Label,
    /// Set while the line is written, so its checkbox doesn't take that for a press.
    writing: Cell<bool>,
}

/// What a list item holds; each of the three is made the first time it is needed.
struct Slot {
    root: gtk::Box,
    entry: RefCell<Option<Rc<Entry>>>,
    band: OnceCell<Rc<Band>>,
    line: OnceCell<Rc<Line>>,
    add: OnceCell<gtk::Entry>,
}

pub struct List {
    view: gtk::ListView,
    model: gio::ListStore,
    entries: RefCell<Vec<Rc<Entry>>>,
    slots: RefCell<HashMap<gtk::ListItem, Rc<Slot>>>,
    counts: RefCell<HashMap<String, usize>>,
    /// The band of the lane being read, over the page's top edge.
    sticky: Rc<Band>,
    bulk: gtk::Box,
    chosen: gtk::Label,
    /// The lane with the field for a new task open.
    adding: RefCell<Option<String>>,
    /// The row last ticked: Shift and a click tick all from there.
    last: RefCell<Option<String>>,
    /// The line under the pointer during a drag, and whether the row lands under it.
    over: RefCell<Option<(gtk::Widget, String, bool)>>,
    width: Cell<i32>,
    /// As wide as the longest id, so titles line up.
    id_chars: Cell<i32>,
}

/// The lanes from the one worked in to what is finished: In Progress, To Do, Backlog, Done.
fn order(lanes: &[Lane]) -> Vec<&Lane> {
    let mut lanes: Vec<&Lane> = lanes.iter().collect();
    lanes.sort_by_key(|lane| match lane.status {
        TaskStatus::Doing => 0,
        TaskStatus::Todo => 1,
        TaskStatus::Backlog => 2,
        TaskStatus::Done => 3,
    });
    lanes
}

/// What differs between two lists, as (place, how many go, how many come), for `ListStore::splice`.
/// Single lines when no line came, went, or moved; else one range.
fn changes(old: &[Rc<Entry>], new: &[Rc<Entry>]) -> Vec<(usize, usize, usize)> {
    let same = |a: &Rc<Entry>, b: &Rc<Entry>| Rc::ptr_eq(a, b) || a == b;
    if old.len() == new.len() && old.iter().zip(new).all(|(a, b)| a.key() == b.key()) {
        return (0..old.len()).filter(|at| !same(&old[*at], &new[*at])).map(|at| (at, 1, 1)).collect();
    }
    let start = old.iter().zip(new).take_while(|(a, b)| same(a, b)).count();
    let end = old[start..].iter().rev().zip(new[start..].iter().rev()).take_while(|(a, b)| same(a, b)).count();
    vec![(start, old.len() - start - end, new.len() - start - end)]
}

fn band(app: &A) -> Rc<Band> {
    let root = ui::hbox(8);
    root.add_css_class("ob-band");
    let chevron = ui::icon("chevron");
    chevron.add_css_class("ob-turns");
    let ring = ui::glyph(Glyph::Status(TaskStatus::Todo, false), 16);
    let name = ui::lbl("", "strong13");
    let count = ui::lbl("", "count");
    root.append(&chevron);
    root.append(&ring);
    root.append(&name);
    root.append(&count);
    root.append(&ui::spacer());
    let band = Rc::new(Band { root, chevron, ring, name, count, lane: RefCell::default() });
    let (a, own) = (app.clone(), Rc::downgrade(&band));
    band.root.append(&ui::button(&ui::icon("plus"), "bare", "New task here", move || {
        let list = a.list.borrow().clone();
        if let Some((list, own)) = list.zip(own.upgrade()) {
            let lane = own.lane.borrow().clone();
            list.add(&a, &lane);
        }
    }));
    let click = gtk::GestureClick::new();
    let (a, own) = (app.clone(), Rc::downgrade(&band));
    click.connect_pressed(move |click, _, x, y| {
        if on_button(click, x, y) {
            return;
        }
        // Claimed, so the list doesn't take a double click for a third press.
        click.set_state(gtk::EventSequenceState::Claimed);
        if let Some(own) = own.upgrade() {
            let lane = own.lane.borrow().clone();
            turn(&a, &lane);
        }
    });
    band.root.add_controller(click);
    band
}

/// Whether a press on a line is on one of its buttons, which hears it only after the line does.
fn on_button(click: &gtk::GestureClick, x: f64, y: f64) -> bool {
    let Some(at) = click.widget().and_then(|line| line.pick(x, y, gtk::PickFlags::DEFAULT)) else { return false };
    let line = click.widget();
    std::iter::successors(Some(at), |widget| widget.parent())
        .take_while(|widget| Some(widget) != line.as_ref())
        .any(|widget| widget.is::<gtk::Button>() || widget.is::<gtk::CheckButton>())
}

/// Folds a lane's band, or opens it.
fn turn(app: &A, lane: &str) {
    let folded = {
        let s = app.st.borrow();
        s.lanes.iter().find(|l| l.id == lane).is_some_and(|lane| s.folded(lane))
    };
    app.fold(lane, !folded);
}

/// A button of a row whose list opens under it, `width` wide whatever it says.
fn value(app: &A, slot: &Rc<Slot>, what: Pick, tip: &str, width: i32, child: &impl IsA<gtk::Widget>) -> gtk::Button {
    let button = gtk::Button::new();
    button.set_child(Some(child));
    button.add_css_class("ob-value");
    button.set_tooltip_text(Some(tip));
    button.set_size_request(width, -1);
    button.set_hexpand(false);
    button.set_valign(gtk::Align::Center);
    let (a, own) = (app.clone(), Rc::downgrade(slot));
    button.connect_clicked(move |button| {
        if let Some(task) = own.upgrade().and_then(|slot| slot.task()) {
            picks::show(&a, what, vec![task], button);
        }
    });
    button
}

fn line(app: &A, slot: &Rc<Slot>) -> Rc<Line> {
    let root = ui::hbox(8);
    root.add_css_class("ob-lrow");
    let check = gtk::CheckButton::new();
    check.add_css_class("ob-ghost");
    check.set_valign(gtk::Align::Center);
    let ring = ui::glyph(Glyph::Status(TaskStatus::Todo, false), 16);
    let status = value(app, slot, Pick::Lane, "Status", 24, &ring);
    let id = ui::lbl("", "faint small");
    let title = ui::lbl("", "medium");
    title.set_hexpand(true);
    let bug = ui::glyph(Glyph::Kind(TaskKind::Bug), 14);
    let dot = ui::hbox(0);
    dot.set_valign(gtk::Align::Center);
    let agent = ui::lbl("", "accent small");
    let narrow = |class: &str| {
        let name = ui::lbl("", class);
        name.set_max_width_chars(1);
        name.set_hexpand(true);
        name
    };
    let label_dot = ui::glyph(Glyph::Dot(ui::color("text3")), 10);
    let label_name = narrow("dim small");
    let inside = ui::hbox(5);
    inside.append(&label_dot);
    inside.append(&label_name);
    let label = value(app, slot, Pick::Label, "Label", 98, &inside);
    let module_name = narrow("faint small");
    let module = value(app, slot, Pick::Module, "Module", 90, &module_name);
    let prio_bars = ui::glyph(Glyph::Prio(Priority::NoPriority), 14);
    let prio = value(app, slot, Pick::Priority, "Priority", 26, &prio_bars);
    let due_day = narrow("small");
    due_day.set_xalign(1.0);
    let due = value(app, slot, Pick::Due, "Due date", 72, &due_day);
    let all: [&gtk::Widget; 11] = [
        check.upcast_ref(),
        status.upcast_ref(),
        id.upcast_ref(),
        title.upcast_ref(),
        bug.upcast_ref(),
        dot.upcast_ref(),
        agent.upcast_ref(),
        label.upcast_ref(),
        module.upcast_ref(),
        prio.upcast_ref(),
        due.upcast_ref(),
    ];
    all.iter().for_each(|widget| root.append(*widget));
    let line = Rc::new(Line {
        root,
        check,
        ring,
        id,
        title,
        bug,
        dot,
        agent,
        label,
        label_dot,
        label_name,
        module,
        module_name,
        prio,
        prio_bars,
        due,
        due_day,
        writing: Cell::new(false),
    });

    let (a, own, me) = (app.clone(), Rc::downgrade(slot), Rc::downgrade(&line));
    line.check.connect_toggled(move |check| {
        if me.upgrade().is_none_or(|line| line.writing.get()) {
            return;
        }
        let Some(id) = own.upgrade().and_then(|slot| slot.task()) else { return };
        let shift = check.display().default_seat().and_then(|seat| seat.keyboard());
        let shift = shift.is_some_and(|keys| keys.modifier_state().contains(gdk::ModifierType::SHIFT_MASK));
        choose(&a, &id, check.is_active(), shift);
    });
    let click = gtk::GestureClick::new();
    let (a, own) = (app.clone(), Rc::downgrade(slot));
    click.connect_released(move |click, _, x, y| {
        if on_button(click, x, y) {
            return;
        }
        let Some(id) = own.upgrade().and_then(|slot| slot.task()) else { return };
        let mods = click.current_event_state();
        let on = !a.st.borrow().chosen.contains(&id);
        if mods.contains(gdk::ModifierType::SHIFT_MASK) {
            choose(&a, &id, true, true);
        } else if mods.contains(gdk::ModifierType::CONTROL_MASK) {
            choose(&a, &id, on, false);
        } else {
            a.select(Some(id));
        }
    });
    line.root.add_controller(click);
    let (a, own) = (app.clone(), Rc::downgrade(slot));
    ui::on_double_click(&line.root, move || {
        if let Some(id) = own.upgrade().and_then(|slot| slot.task()) {
            a.open_page(&id);
        }
    });
    let (a, own, target) = (app.clone(), Rc::downgrade(slot), line.root.downgrade());
    ui::on_right_click(&line.root, move |x, y| {
        let task = own.upgrade().and_then(|slot| slot.task()).and_then(|id| a.task(&id));
        if let Some((task, target)) = task.zip(target.upgrade()) {
            ui::context_menu(&target, x, y, pages::task_items(&a, &task));
        }
    });
    let own = Rc::downgrade(slot);
    let id = move || own.upgrade().and_then(|slot| slot.task());
    let (a, of) = (app.clone(), id.clone());
    let begin = move |_| {
        if let Some(task) = of().and_then(|id| a.task(&id)) {
            a.drag.replace(Some(board::Drag::row(&task)));
        }
    };
    let a = app.clone();
    board::drags(&line.root, 0.0, id, begin, move || {
        if let Some(list) = a.list.borrow().as_ref() {
            list.mark_over(None);
        }
        board::end_drag(&a);
    });
    line
}

/// Ticks a row, or with `range` every row from the last ticked one to it.
fn choose(app: &A, id: &str, on: bool, range: bool) {
    let Some(list) = app.list.borrow().clone() else { return };
    let last = list.last.replace(Some(id.to_string()));
    {
        let entries = list.entries.borrow();
        let tasks: Vec<&str> = entries
            .iter()
            .filter_map(|entry| match &**entry {
                Entry::Task(task) => Some(task.id.as_str()),
                _ => None,
            })
            .collect();
        let at = |id: &str| tasks.iter().position(|other| *other == id);
        let ids: Vec<String> = match (at(id), last.as_deref().filter(|_| range).and_then(at)) {
            (Some(a), Some(b)) => tasks[a.min(b)..=a.max(b)].iter().map(|id| id.to_string()).collect(),
            _ => vec![id.to_string()],
        };
        let mut s = app.st.borrow_mut();
        s.chosen.retain(|other| !ids.contains(other));
        if on {
            s.chosen.extend(ids);
        }
    }
    app.refresh();
}

impl Slot {
    fn task(&self) -> Option<String> {
        match self.entry.borrow().as_deref() {
            Some(Entry::Task(task)) => Some(task.id.clone()),
            _ => None,
        }
    }

    /// Shows one of the three and hides the others.
    fn show(&self, widget: &impl IsA<gtk::Widget>) {
        if widget.as_ref().parent().is_none() {
            self.root.append(widget);
        }
        let mut child = self.root.first_child();
        while let Some(one) = child {
            one.set_visible(&one == widget.as_ref());
            child = one.next_sibling();
        }
    }
}

impl List {
    fn write_band(&self, s: &State, band: &Band, id: &str) {
        let Some(lane) = s.lanes.iter().find(|l| l.id == id) else { return };
        band.lane.replace(id.to_string());
        ui::set_glyph(&band.ring, ui::lane_ring(&s.lanes, lane));
        band.name.set_text(&lane.name);
        band.count.set_text(&self.counts.borrow().get(id).copied().unwrap_or(0).to_string());
        if s.folded(lane) {
            band.chevron.remove_css_class("ob-open");
        } else {
            band.chevron.add_css_class("ob-open");
        }
    }

    fn write_line(&self, app: &A, s: &State, line: &Line, task: &TaskItem) {
        line.writing.set(true);
        let project = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
        let done = task.status == TaskStatus::Done;
        let [with_id, with_prio, with_due, with_labels, with_module, ..] = s.show;
        if let Some(lane) = s.lanes.iter().find(|l| l.id == task.lane_id) {
            ui::set_glyph(&line.ring, ui::lane_ring(&s.lanes, lane));
        }
        line.id.set_text(&pages::task_id(project, task));
        line.id.set_width_chars(self.id_chars.get());
        line.id.set_visible(with_id);
        line.title.set_text(&task.title);
        class(&line.title, "ob-dim", done);
        class(&line.title, "ob-medium", !done);
        line.bug.set_visible(task.kind == TaskKind::Bug);

        let (held, stuck) = (task.agent_session.holds(), task.agent_session == AgentSession::Blocked);
        line.dot.set_visible(held);
        class(&line.dot, "ob-dot-stuck", stuck);
        if held && !stuck && !line.dot.has_css_class("ob-dot-live") {
            motion::live(&line.dot);
        }
        class(&line.dot, "ob-dot-live", held && !stuck);
        line.agent.set_text(&task.agent);
        line.agent.set_visible(held && self.width.get() >= 700);
        class(&line.agent, "ob-today", stuck);

        let first = s.labels.iter().find(|l| task.label_ids.contains(&l.id));
        line.label.set_visible(with_labels && self.width.get() >= 800);
        class(&line.label, "ob-unset", first.is_none());
        ui::set_glyph(&line.label_dot, Glyph::Dot(first.map_or(ui::color("text3"), |l| ui::label_color(&l.color))));
        let more = if task.label_ids.len() > 1 { format!(" +{}", task.label_ids.len() - 1) } else { String::new() };
        line.label_name.set_text(&first.map_or("Label".into(), |l| format!("{}{more}", l.name)));

        let module = s.modules.iter().find(|m| Some(&m.id) == task.module_id.as_ref());
        line.module.set_visible(with_module && self.width.get() >= 900);
        class(&line.module, "ob-unset", module.is_none());
        line.module_name.set_text(module.map_or("Module", |m| m.name.as_str()));

        line.prio.set_visible(with_prio);
        class(&line.prio, "ob-unset", task.priority == Priority::NoPriority);
        ui::set_glyph(&line.prio_bars, Glyph::Prio(task.priority));

        line.due.set_visible(with_due);
        class(&line.due, "ob-unset", task.due_date.is_none());
        line.due_day.set_text(&task.due_date.as_deref().map_or("Date".into(), ui::due_text));
        let tone = pages::due_class(task);
        for one in ["late", "today", "faint"] {
            class(&line.due_day, &format!("ob-{one}"), tone.split(' ').any(|c| c == one));
        }

        let chosen = s.chosen.contains(&task.id);
        line.check.set_active(chosen);
        class(&line.check, "ob-shown", !s.chosen.is_empty());
        class(&line.root, "ob-sel", chosen || s.selected.as_ref() == Some(&task.id));
        line.root.remove_css_class("ob-finishing");
        line.writing.set(false);
        let _ = app;
    }

    fn write(&self, app: &A, s: &State, slot: &Rc<Slot>, item: &gtk::ListItem) {
        let Some(entry) = slot.entry.borrow().clone() else { return };
        slot.root.set_widget_name(&entry.key());
        match &*entry {
            Entry::Band(id) => {
                let band = slot.band.get_or_init(|| band(app));
                self.write_band(s, band, id);
                slot.show(&band.root);
                item.set_accessible_label(&format!("{}, {} tasks", band.name.text(), band.count.text()));
            }
            Entry::Add(_) => {
                let field = slot.add.get_or_init(|| self.field(app, slot));
                slot.show(field);
                item.set_accessible_label("New task");
            }
            Entry::Task(task) => {
                let line = slot.line.get_or_init(|| line(app, slot));
                self.write_line(app, s, line, task);
                slot.show(&line.root);
                let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
                item.set_accessible_label(&pages::says(s, key, task));
            }
        }
        // The new task's field takes the keyboard itself, not the line around it.
        item.set_focusable(!matches!(&*entry, Entry::Add(_)));
    }

    /// The field a new task is written in: Return adds it at the lane's top and stays, Escape closes.
    fn field(&self, app: &A, slot: &Rc<Slot>) -> gtk::Entry {
        let field = gtk::Entry::new();
        field.set_placeholder_text(Some("Task title"));
        field.set_margin_top(4);
        field.set_margin_bottom(4);
        let (a, own) = (app.clone(), Rc::downgrade(slot));
        field.connect_activate(move |field| {
            let title = field.text().trim().to_string();
            let entry = own.upgrade().and_then(|slot| slot.entry.borrow().clone());
            let Some(Entry::Add(lane)) = entry.as_deref() else { return };
            if !title.is_empty() && a.act(a.store.create_task(lane.clone(), title, a.st.borrow().new_on_top)).is_some()
            {
                field.set_text("");
            }
        });
        let (a, own) = (app.clone(), field.downgrade());
        board::leaves(&field, move |escaped| {
            let Some(field) = own.upgrade() else { return };
            // A field taken off the page by a redraw loses the keyboard too: that closes nothing.
            if !escaped && (!field.text().trim().is_empty() || !field.is_mapped()) {
                return;
            }
            field.set_text("");
            if let Some(list) = a.list.borrow().as_ref() {
                list.adding.replace(None);
            }
            a.refresh();
        });
        field
    }

    /// Opens the field at the top of a lane, and the lane when it is folded.
    fn add(&self, app: &A, lane: &str) {
        self.adding.replace(Some(lane.to_string()));
        app.fold(lane, false);
        let (a, key) = (app.clone(), format!("add-{lane}"));
        // Once the line is there.
        glib::timeout_add_local_once(Duration::from_millis(60), move || {
            let Some(list) = a.list.borrow().clone() else { return };
            let Some(at) = list.at(&key) else { return };
            list.view.scroll_to(at, gtk::ListScrollFlags::NONE, None);
            let slots = list.slots.borrow();
            let field = slots.values().filter(|slot| slot.root.widget_name() == key).find_map(|slot| slot.add.get());
            if let Some(field) = field.cloned() {
                drop(slots);
                field.grab_focus();
            }
        });
    }

    fn at(&self, key: &str) -> Option<u32> {
        self.entries.borrow().iter().position(|entry| entry.key() == key).map(|at| at as u32)
    }

    /// Gives the keyboard to a task's line, scrolled into view.
    pub fn focus(&self, id: &str) {
        if let Some(at) = self.at(id) {
            self.view.scroll_to(at, gtk::ListScrollFlags::FOCUS, None);
            self.view.grab_focus();
        }
    }

    /// The line with the keyboard on it or in it.
    pub fn focused(&self) -> Option<(String, gtk::Widget)> {
        let line = self.view.focus_child()?.first_child()?;
        Some((line.widget_name().to_string(), line))
    }

    /// Done from here: the row says so for a moment, then goes to the Done lane.
    pub fn finish(&self, app: &A, id: String, lane: String) {
        let slots = self.slots.borrow();
        let line = slots.values().filter(|slot| slot.root.is_mapped() && slot.task().as_ref() == Some(&id));
        let Some(line) = line.filter_map(|slot| slot.line.get()).next().filter(|_| motion::enabled()) else {
            drop(slots);
            return board::move_task(app, &id, &lane, 0, None);
        };
        ui::set_glyph(&line.ring, Glyph::Status(TaskStatus::Done, false));
        line.root.add_css_class("ob-finishing");
        let a = app.clone();
        glib::timeout_add_local_once(Duration::from_millis(400), move || {
            // Only if it is still open: an agent may have finished it meanwhile.
            if a.task(&id).is_some_and(|t| t.status != TaskStatus::Done) {
                board::move_task(&a, &id, &lane, 0, None);
            }
        });
    }

    fn on_key(&self, app: &A, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        let typing = gtk::prelude::RootExt::focus(&app.win).is_some_and(|w| w.is::<gtk::Text>());
        if typing || mods.intersects(gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::ALT_MASK) {
            return glib::Propagation::Proceed;
        }
        let Some((name, line)) = self.focused() else { return glib::Propagation::Proceed };
        // A button of the row has Space and Return for itself.
        let inside = gtk::prelude::RootExt::focus(&app.win).is_some_and(|w| w.is_ancestor(&line));
        let band = name.strip_prefix("band-").map(str::to_string);
        let task = if band.is_some() { None } else { app.task(&name) };
        let lane = band.clone().or(task.as_ref().map(|t| t.lane_id.clone()));
        let folded = {
            let s = app.st.borrow();
            s.lanes.iter().find(|l| Some(&l.id) == lane.as_ref()).is_some_and(|l| s.folded(l))
        };
        match (key, band, task) {
            (Key::Left, _, _) if !folded => {
                let lane = lane.unwrap_or_default();
                // The keyboard goes to the band first: its rows are about to go.
                self.focus(&format!("band-{lane}"));
                app.fold(&lane, true);
            }
            (Key::Right, Some(band), _) if folded => app.fold(&band, false),
            (Key::space | Key::Return | Key::KP_Enter, Some(band), _) if !inside => turn(app, &band),
            (Key::space, None, Some(task)) if !inside => {
                let on = !app.st.borrow().chosen.contains(&task.id);
                choose(app, &task.id, on, mods.contains(gdk::ModifierType::SHIFT_MASK));
            }
            (Key::Delete, None, Some(task)) => board::delete_task(app, &task.id),
            (_, None, Some(task)) => {
                let Some(pick) = picks::of_key(key) else { return glib::Propagation::Proceed };
                // For every ticked row when this is one of them.
                let chosen = app.st.borrow().chosen.clone();
                let ids = if chosen.contains(&task.id) { chosen } else { vec![task.id] };
                picks::show(app, pick, ids, &line);
            }
            _ => return glib::Propagation::Proceed,
        }
        glib::Propagation::Stop
    }

    /// The line at a place of the view, by its key.
    fn line_at(&self, x: f64, y: f64) -> Option<(gtk::Widget, String)> {
        let mut widget = self.view.pick(x, y, gtk::PickFlags::DEFAULT)?;
        loop {
            let name = widget.widget_name().to_string();
            if self.at(&name).is_some() {
                return Some((widget, name));
            }
            widget = widget.parent().filter(|parent| parent != self.view.upcast_ref::<gtk::Widget>())?;
        }
    }

    fn mark_over(&self, over: Option<(gtk::Widget, String, bool)>) {
        let class = |under: bool| if under { "ob-line-below" } else { "ob-line-above" };
        if let Some((old, _, under)) = self.over.replace(over.clone()) {
            old.remove_css_class(class(under));
        }
        if let Some((new, _, under)) = over {
            new.add_css_class(class(under));
        }
    }

    fn drag_over(&self, x: f64, y: f64) -> bool {
        let over = self.line_at(x, y).filter(|(_, key)| !key.starts_with("add-")).map(|(line, key)| {
            let top = line.compute_point(&self.view, &gtk::graphene::Point::zero()).map_or(0.0, |p| f64::from(p.y()));
            // On a band it lands at the lane's top.
            let under = key.starts_with("band-") || y > top + f64::from(line.height()) / 2.0;
            (line, key, under)
        });
        let on = over.is_some();
        self.mark_over(over);
        on
    }

    fn land(&self, app: &A) -> bool {
        let Some((_, key, under)) = self.over.borrow().clone() else { return false };
        self.mark_over(None);
        let Some(drag) = app.drag.take() else { return false };
        if drag.id == key {
            return false;
        }
        let to = {
            let s = app.st.borrow();
            let lane = key.strip_prefix("band-").map(str::to_string);
            let lane = lane.or_else(|| s.tasks.iter().find(|t| t.id == key).map(|t| t.lane_id.clone()));
            let Some(lane) = s.lanes.iter().find(|l| Some(&l.id) == lane.as_ref()) else { return false };
            let shown: Vec<&str> =
                pages::shown(&s, lane).iter().map(|t| t.id.as_str()).filter(|id| *id != drag.id).collect();
            let whole: Vec<&str> =
                s.tasks.iter().filter(|t| t.lane_id == lane.id && t.id != drag.id).map(|t| t.id.as_str()).collect();
            let above = shown.iter().position(|id| *id == key).map_or(0, |at| at + usize::from(under));
            let index = if key.starts_with("band-") { 0 } else { board::landing(&whole, &shown, above) };
            (lane.id.clone(), index)
        };
        board::move_task(app, &drag.id, &to.0, to.1, None);
        true
    }

    /// The band of the lane whose rows are at the top edge stays there.
    fn stick(&self, s: &State) {
        let top = self.line_at(20.0, 1.0).map(|(_, key)| key);
        let lane = top.and_then(|key| {
            let entries = self.entries.borrow();
            let at = entries.iter().position(|entry| entry.key() == key)?;
            entries[..=at].iter().rev().find_map(|entry| match &**entry {
                Entry::Band(lane) => Some(lane.clone()),
                _ => None,
            })
        });
        let scrolled = self.view.vadjustment().is_some_and(|at| at.value() > 0.0);
        self.sticky.root.set_visible(scrolled && lane.is_some());
        if let Some(lane) = lane {
            self.write_band(s, &self.sticky, &lane);
        }
    }

    fn write_all(&self, app: &A, s: &State) {
        for (item, slot) in self.slots.borrow().iter() {
            self.write(app, s, slot, item);
        }
    }
}

fn class(widget: &impl IsA<gtk::Widget>, name: &str, on: bool) {
    if on {
        widget.add_css_class(name);
    } else {
        widget.remove_css_class(name);
    }
}

/// The bar that comes up while rows are ticked: what it changes, it changes on all of them.
fn bulk_bar(app: &A) -> (gtk::Box, gtk::Label) {
    let bar = ui::hbox(6);
    bar.add_css_class("ob-toast");
    bar.set_halign(gtk::Align::Center);
    bar.set_valign(gtk::Align::End);
    bar.set_margin_bottom(20);
    bar.set_visible(false);
    let says = ui::lbl("", "strong13");
    says.set_margin_end(6);
    bar.append(&says);
    for (what, title) in [
        (Pick::Lane, "Status"),
        (Pick::Priority, "Priority"),
        (Pick::Label, "Label"),
        (Pick::Module, "Module"),
        (Pick::Due, "Date"),
    ] {
        let button = ui::text_button(title, "bare", || {});
        let a = app.clone();
        button.connect_clicked(move |button| {
            let ids = a.st.borrow().chosen.clone();
            picks::show(&a, what, ids, button);
        });
        bar.append(&button);
    }
    let a = app.clone();
    bar.append(&ui::text_button("Archive", "bare", move || {
        let ids = a.st.borrow().chosen.clone();
        picks::archive(&a, ids);
    }));
    let a = app.clone();
    bar.append(&ui::button(&ui::icon("close"), "bare", "Clear the choice (Esc)", move || {
        a.st.borrow_mut().chosen.clear();
        a.refresh();
    }));
    (bar, says)
}

pub fn build(app: &A) -> (gtk::Widget, Rc<List>) {
    let model = gio::ListStore::new::<glib::BoxedAnyObject>();
    let factory = gtk::SignalListItemFactory::new();
    let view = gtk::ListView::new(Some(gtk::NoSelection::new(Some(model.clone()))), None::<gtk::ListItemFactory>);
    view.add_css_class("ob-list");
    let (bulk, chosen) = bulk_bar(app);
    let list = Rc::new(List {
        view,
        model,
        entries: RefCell::default(),
        slots: RefCell::default(),
        counts: RefCell::default(),
        sticky: band(app),
        bulk,
        chosen,
        adding: RefCell::default(),
        last: RefCell::default(),
        over: RefCell::default(),
        width: Cell::new(1000),
        id_chars: Cell::new(0),
    });

    let own = Rc::downgrade(&list);
    factory.connect_setup(move |_, item| {
        let (Some(item), Some(list)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) else { return };
        let root = ui::vbox(0);
        item.set_child(Some(&root));
        let slot = Slot {
            root,
            entry: RefCell::default(),
            band: OnceCell::new(),
            line: OnceCell::new(),
            add: OnceCell::new(),
        };
        list.slots.borrow_mut().insert(item.clone(), Rc::new(slot));
    });
    let own = Rc::downgrade(&list);
    let a = app.clone();
    factory.connect_bind(move |_, item| {
        let (Some(item), Some(list)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) else { return };
        let slot = list.slots.borrow().get(item).cloned();
        let entry = item.item().and_downcast::<glib::BoxedAnyObject>().map(|o| o.borrow::<Rc<Entry>>().clone());
        let Some(slot) = slot else { return };
        slot.entry.replace(entry);
        list.write(&a, &a.st.borrow(), &slot, item);
    });
    let own = Rc::downgrade(&list);
    factory.connect_unbind(move |_, item| {
        let (Some(item), Some(list)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) else { return };
        if let Some(slot) = list.slots.borrow().get(item) {
            slot.entry.replace(None);
            // Not found by its old name while it waits for another line.
            slot.root.set_widget_name("");
        }
    });
    let own = Rc::downgrade(&list);
    factory.connect_teardown(move |_, item| {
        let (Some(item), Some(list)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) else { return };
        list.slots.borrow_mut().remove(item);
    });
    list.view.set_factory(Some(&factory));

    let (a, own) = (app.clone(), Rc::downgrade(&list));
    list.view.connect_activate(move |_, at| {
        let Some(entry) = own.upgrade().and_then(|list| list.entries.borrow().get(at as usize).cloned()) else {
            return;
        };
        if let Entry::Task(task) = &*entry {
            a.select(Some(task.id.clone()));
        }
    });
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, own) = (app.clone(), Rc::downgrade(&list));
    keys.connect_key_pressed(move |_, key, _, mods| {
        own.upgrade().map_or(glib::Propagation::Proceed, |list| list.on_key(&a, key, mods))
    });
    list.view.add_controller(keys);
    let drop = gtk::DropTarget::new(glib::types::Type::STRING, gdk::DragAction::MOVE);
    let (a, own) = (app.clone(), Rc::downgrade(&list));
    drop.connect_motion(move |_, x, y| {
        let on = a.drag.borrow().is_some() && own.upgrade().is_some_and(|list| list.drag_over(x, y));
        if on { gdk::DragAction::MOVE } else { gdk::DragAction::empty() }
    });
    let own = Rc::downgrade(&list);
    drop.connect_leave(move |_| {
        // Told also right before a drop, which still needs it.
        let own = own.clone();
        glib::idle_add_local_once(move || {
            if let Some(list) = own.upgrade() {
                list.mark_over(None);
            }
        });
    });
    let (a, own) = (app.clone(), Rc::downgrade(&list));
    drop.connect_drop(move |_, _, x, y| {
        own.upgrade().is_some_and(|list| {
            list.drag_over(x, y);
            list.land(&a)
        })
    });
    list.view.add_controller(drop);

    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment("list"))
        .child(&list.view)
        .build();
    board::auto_scroll(&scroller, false);
    let (a, own) = (app.clone(), Rc::downgrade(&list));
    scroller.vadjustment().connect_value_changed(move |_| {
        if let (Some(list), Ok(s)) = (own.upgrade(), a.st.try_borrow()) {
            list.stick(&s);
        }
    });
    let (a, own) = (app.clone(), Rc::downgrade(&list));
    scroller.hadjustment().connect_page_size_notify(move |at| {
        let Some(list) = own.upgrade() else { return };
        let tier = |width: i32| [700, 800, 900].iter().filter(|edge| width >= **edge).count();
        let old = list.width.replace(at.page_size() as i32);
        if tier(old) != tier(list.width.get()) {
            // Not while the page is being laid out.
            a.refresh();
        }
    });
    let over = gtk::Overlay::new();
    over.set_child(Some(&scroller));
    list.sticky.root.set_valign(gtk::Align::Start);
    list.sticky.root.set_margin_start(16);
    list.sticky.root.set_margin_end(16);
    list.sticky.root.add_css_class("ob-sticky");
    list.sticky.root.set_visible(false);
    over.add_overlay(&list.sticky.root);
    over.add_overlay(&list.bulk);
    (over.upcast(), list)
}

/// Brings the List to what the store has.
pub fn fill(app: &A, s: &State, list: &List) {
    let mut new = Vec::new();
    let mut counts = HashMap::new();
    for lane in order(&s.lanes) {
        let tasks = pages::shown(s, lane);
        counts.insert(lane.id.clone(), tasks.len());
        // A filter shows what fits it, not empty bands.
        if tasks.is_empty() && s.filter.active() {
            continue;
        }
        new.push(Rc::new(Entry::Band(lane.id.clone())));
        if s.folded(lane) {
            continue;
        }
        if list.adding.borrow().as_ref() == Some(&lane.id) {
            new.push(Rc::new(Entry::Add(lane.id.clone())));
        }
        new.extend(tasks.into_iter().map(|task| Rc::new(Entry::Task(Box::new(task.clone())))));
    }
    list.counts.replace(counts);
    let key = s.projects.iter().find(|p| p.id == s.pid).map_or(0, |p| p.key.chars().count());
    let last = s.tasks.iter().map(|t| t.number).max().unwrap_or(0);
    list.id_chars.set((key + 2 + last.to_string().len()) as i32);
    let had = list.focused().map(|(name, _)| name).filter(|name| !name.is_empty() && !name.starts_with("add-"));
    let changes = changes(&list.entries.borrow(), &new);
    list.entries.replace(new);
    for (at, gone, come) in changes {
        let items: Vec<glib::BoxedAnyObject> =
            list.entries.borrow()[at..at + come].iter().map(|entry| glib::BoxedAnyObject::new(entry.clone())).collect();
        list.model.splice(at as u32, gone as u32, &items);
    }
    // What is drawn on a line but is not its task: ticks, counts, what is open.
    list.write_all(app, s);
    list.stick(s);
    if let Some(name) = had
        && list.focused().is_none_or(|(now, _)| now != name)
    {
        // After this redraw: taking the keyboard asks for the state it still reads.
        let a = app.clone();
        glib::idle_add_local_once(move || {
            let list = a.list.borrow().clone();
            if let Some(list) = list {
                list.focus(&name);
            }
        });
    }
    list.bulk.set_visible(!s.chosen.is_empty());
    let count = s.chosen.len();
    list.chosen.set_text(&if count == 1 { "1 task chosen".to_string() } else { format!("{count} tasks chosen") });
    app.toasts.host.set_margin_bottom(if s.chosen.is_empty() { 20 } else { 72 });
}

#[cfg(test)]
mod tests {
    use super::*;

    fn bands(keys: &[&str]) -> Vec<Rc<Entry>> {
        keys.iter().map(|key| Rc::new(Entry::Band(key.to_string()))).collect()
    }

    #[test]
    fn only_what_differs_is_replaced() {
        let old = bands(&["a", "b", "c", "d"]);
        assert_eq!(changes(&old, &bands(&["a", "b", "c", "d"])), []);
        assert_eq!(changes(&old, &bands(&["a", "x", "b", "c", "d"])), [(1, 0, 1)]);
        assert_eq!(changes(&old, &bands(&["a", "d"])), [(1, 2, 0)]);
        assert_eq!(changes(&old, &bands(&["a", "c", "b", "d"])), [(1, 2, 2)]);
        assert_eq!(changes(&[], &old), [(0, 0, 4)]);
        // The same line twice in a row must not be counted from both ends.
        assert_eq!(changes(&bands(&["a", "a"]), &bands(&["a"])), [(1, 1, 0)]);
    }

    #[test]
    fn lanes_read_from_the_work_at_hand_to_done() {
        let lane = |name: &str, status| Lane {
            id: name.into(),
            project_id: String::new(),
            name: name.into(),
            status,
            sort_order: 0,
        };
        let lanes = [
            lane("Backlog", TaskStatus::Backlog),
            lane("To Do", TaskStatus::Todo),
            lane("In Progress", TaskStatus::Doing),
            lane("Review", TaskStatus::Doing),
            lane("Done", TaskStatus::Done),
        ];
        let names: Vec<&str> = order(&lanes).iter().map(|l| l.name.as_str()).collect();
        assert_eq!(names, ["In Progress", "Review", "To Do", "Backlog", "Done"]);
    }
}
