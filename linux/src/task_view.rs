//! The open task, for the panel beside the page (`panel.rs`) and the full page (`task_page.rs`): its
//! title and texts in fields that save by themselves, its facts as buttons, the agent that holds it, what
//! it is linked to, its pictures, and its History. A view is built once and filled again for another task.

use std::cell::{Cell, RefCell};
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use tavlane_core::{
    AgentSession, Attachment, CoreError, PinKind, Priority, TaskChange, TaskItem, TaskKind, TaskStatus,
};

use crate::markdown::{self, Notes};
use crate::picks::{self, Pick};
use crate::toasts::{self, Look, Toast};
use crate::ui::{self, Glyph};
use crate::{A, State, board, dialogs, history, links, motion, pages, pictures, wrap};

/// The message that a text could not be saved, which is there while one waits.
pub const SAVE_FAILED: &str = "save-failed";

/// How long a text rests before it saves.
const REST: Duration = Duration::from_secs(2);

pub struct TaskView {
    /// The full page, with its own order and more room.
    full: bool,
    /// The column of the task: everything but the page's facts at the right.
    pub root: gtk::Box,
    /// The facts and the agent at the right of the full page.
    pub side: gtk::Box,
    /// `Saved`, or `Saving` while a text waits.
    pub saved: gtk::Label,
    id: RefCell<String>,
    /// The task as the fields were filled: what a save is compared with.
    base: RefCell<Option<TaskItem>>,
    /// Both sides changed a text and the user is being asked which one stays.
    asking: Cell<bool>,
    typed: Cell<u32>,
    name: gtk::Label,
    title: gtk::TextView,
    notes: Notes,
    how: Notes,
    how_box: gtk::Box,
    how_count: gtk::Label,
    facts: gtk::Box,
    agent: gtk::Box,
    files: gtk::Box,
    linked: gtk::Box,
    history: gtk::Box,
    adds: gtk::Box,
    adding_how: Cell<bool>,
    open_history: Cell<bool>,
    lines: Cell<usize>,
    /// What everything but the texts was last drawn from.
    drawn: RefCell<String>,
    shown: RefCell<Vec<Attachment>>,
}

/// The task's place among a lane's columns: in the last of several In Progress lanes and held by nobody it
/// waits for the user. The rule of the core's `home.rs`.
pub fn waits_for_review(s: &State, task: &TaskItem) -> bool {
    let doing: Vec<&str> = s.lanes.iter().filter(|l| l.status == TaskStatus::Doing).map(|l| l.id.as_str()).collect();
    !task.agent_session.holds() && doing.len() > 1 && doing.last() == Some(&task.lane_id.as_str())
}

/// Ends an agent's hold at once, with Undo.
pub fn take_back(app: &A, task: &TaskItem) {
    // Only the claim shown here: if another agent took it over since, nothing changes.
    if app.act(app.store.release_task(task.id.clone(), Some(task.agent.clone()), None)).is_none() {
        return;
    }
    let (a, id) = (app.clone(), task.id.clone());
    let undo = move || {
        picks::call(&a, "undo_release", &serde_json::json!({ "id": id }));
    };
    toasts::show(app, &format!("{} no longer holds {}", task.agent, board::name(app, &task.id)), Some(Box::new(undo)));
}

pub fn copy_id(app: &A, id: &str) {
    let name = board::name(app, id);
    app.win.clipboard().set_text(&name);
    toasts::show(app, &format!("{name} copied"), None);
}

/// The dot of an agent: it breathes while the agent works.
pub fn dot(stuck: bool) -> gtk::Box {
    let dot = ui::hbox(0);
    dot.add_css_class(if stuck { "ob-dot-stuck" } else { "ob-dot-live" });
    dot.set_valign(gtk::Align::Center);
    if !stuck {
        motion::live(&dot);
    }
    dot
}

fn text_of(view: &gtk::TextView) -> String {
    let buffer = view.buffer();
    buffer.text(&buffer.start_iter(), &buffer.end_iter(), true).to_string()
}

/// Puts a text in a field with the caret where it was.
fn fill(view: &gtk::TextView, text: &str) {
    let buffer = view.buffer();
    let caret = buffer.iter_at_mark(&buffer.get_insert()).offset();
    buffer.set_text(text);
    buffer.place_cursor(&buffer.iter_at_offset(caret.min(buffer.char_count())));
}

fn heading(text: &str) -> gtk::Label {
    let label = ui::lbl(text, "strong13");
    label.set_hexpand(true);
    label
}

/// What a button for a fact says, or `None` when the fact isn't set.
fn fact(s: &State, task: &TaskItem, what: Pick) -> Option<(Option<Glyph>, String, &'static str)> {
    let date = |day: &Option<String>| day.as_deref().map(ui::due_text);
    Some(match what {
        Pick::Lane => {
            let lane = s.lanes.iter().find(|lane| lane.id == task.lane_id)?;
            (Some(ui::lane_ring(&s.lanes, lane)), lane.name.clone(), "")
        }
        Pick::Priority if task.priority == Priority::NoPriority => return None,
        Pick::Priority => (Some(Glyph::Prio(task.priority)), ui::prio_title(task.priority).into(), ""),
        Pick::Due => {
            let class = match pages::due_class(task) {
                "faint" => "",
                class => class,
            };
            (None, date(&task.due_date)?, class)
        }
        Pick::Start => (None, date(&task.start_date)?, ""),
        Pick::Module => {
            let module = s.modules.iter().find(|module| Some(&module.id) == task.module_id.as_ref())?;
            (Some(Glyph::Icon("layers")), module.name.clone(), "")
        }
        Pick::Label => {
            let own: Vec<_> = s.labels.iter().filter(|label| task.label_ids.contains(&label.id)).collect();
            let names: Vec<&str> = own.iter().map(|label| label.name.as_str()).collect();
            (Some(Glyph::Dot(ui::label_color(&own.first()?.color))), names.join(", "), "")
        }
        Pick::Kind => (Some(Glyph::Kind(task.kind)), ui::kind_title(task.kind).into(), ""),
        Pick::Commit => (None, task.commit_id.as_ref()?.chars().take(7).collect(), "mono"),
    })
}

/// Each fact with its name, what an unset one says, and the name its button goes by.
const FACTS: [(Pick, &str, &str, &str); 8] = [
    (Pick::Lane, "Status", "", "panel-status"),
    (Pick::Priority, "Priority", "No priority", "panel-priority"),
    (Pick::Due, "Due", "No date", "panel-due"),
    (Pick::Start, "Start", "No date", "panel-start"),
    (Pick::Module, "Module", "No module", "panel-module"),
    (Pick::Label, "Labels", "No labels", "panel-labels"),
    (Pick::Kind, "Type", "", "panel-type"),
    (Pick::Commit, "Commit", "None yet", "panel-commit"),
];

impl TaskView {
    pub fn new(app: &A, full: bool) -> Rc<TaskView> {
        let title: Notes = glib::Object::new();
        title.set_wrap_mode(gtk::WrapMode::WordChar);
        title.set_accepts_tab(false);
        title.add_css_class("ob-plain");
        title.add_css_class("ob-notes");
        title.add_css_class(if full { "ob-h1" } else { "ob-h2" });
        title.set_widget_name("panel-title");
        title.update_property(&[gtk::accessible::Property::Label("Title")]);
        let (notes, how) = (markdown::field(app), markdown::field(app));
        for (field, name) in [(&notes, "Description"), (&how, "How to test")] {
            field.set_accepts_tab(false);
            field.update_property(&[gtk::accessible::Property::Label(name)]);
            if full {
                field.add_css_class("ob-reading");
            }
        }
        let root = ui::vbox(0);
        let view = Rc::new(TaskView {
            full,
            root,
            side: ui::vbox(0),
            saved: ui::lbl("Saved", "faint small"),
            id: RefCell::default(),
            base: RefCell::default(),
            asking: Cell::default(),
            typed: Cell::default(),
            name: ui::lbl("", "faint small"),
            title: title.upcast(),
            notes,
            how,
            how_box: ui::vbox(8),
            how_count: ui::lbl("", "faint small"),
            facts: ui::vbox(0),
            agent: ui::vbox(0),
            files: ui::vbox(8),
            linked: ui::vbox(4),
            history: ui::vbox(4),
            adds: wrap::row(4),
            adding_how: Cell::default(),
            open_history: Cell::new(full),
            lines: Cell::new(20),
            drawn: RefCell::default(),
            shown: RefCell::default(),
        });
        view.lay_out();
        view.listen(app);
        view
    }

    fn lay_out(self: &Rc<Self>) {
        let part = |widget: &gtk::Widget, above: i32| {
            widget.set_margin_top(above);
            self.root.append(widget);
        };
        if self.full {
            part(self.name.upcast_ref(), 0);
        }
        part(self.title.upcast_ref(), if self.full { 6 } else { 0 });
        part(self.facts.upcast_ref(), 12);
        part(self.agent.upcast_ref(), 0);
        let about = markdown::with_hint(&self.notes, "Add a description…");
        part(about.upcast_ref(), 16);
        let head = ui::hbox(8);
        head.append(&heading("How to test"));
        head.append(&self.how_count);
        self.how_box.append(&head);
        self.how_box.append(&markdown::with_hint(&self.how, "The steps to try, one a line. - [ ] makes a box."));
        let space = if self.full { 28 } else { 24 };
        let files = !self.full;
        if files {
            part(self.files.upcast_ref(), 16);
        }
        part(self.how_box.upcast_ref(), space);
        part(self.linked.upcast_ref(), space);
        if !files {
            part(self.files.upcast_ref(), space);
        }
        if self.full {
            part(self.history.upcast_ref(), space);
            part(self.adds.upcast_ref(), space);
        } else {
            part(self.adds.upcast_ref(), 16);
            part(self.history.upcast_ref(), 16);
        }
    }

    fn fields(&self) -> [&gtk::TextView; 3] {
        [&self.title, self.notes.upcast_ref(), self.how.upcast_ref()]
    }

    fn listen(self: &Rc<Self>, app: &A) {
        for field in self.fields() {
            let (a, me) = (app.clone(), Rc::downgrade(self));
            field.buffer().connect_changed(move |_| {
                if let Some(me) = me.upgrade() {
                    me.changed(&a);
                }
            });
            let (a, me) = (app.clone(), Rc::downgrade(self));
            field.connect_has_focus_notify(move |field| {
                let Some(me) = me.upgrade().filter(|_| !field.has_focus()) else { return };
                // Not at once: this may be a redraw taking the keyboard away while the state is read.
                let a = a.clone();
                glib::idle_add_local_once(move || {
                    me.save(&a);
                    if text_of(me.how.upcast_ref()).is_empty() && me.adding_how.replace(false) {
                        me.draw_again(&a);
                    }
                });
            });
        }
        // Return ends a title, Escape puts back the one it had as the field was entered.
        let was = Rc::new(RefCell::new(String::new()));
        let own = was.clone();
        self.title.connect_has_focus_notify(move |title| {
            if title.has_focus() {
                own.replace(text_of(title));
            }
        });
        let keys = gtk::EventControllerKey::new();
        keys.set_propagation_phase(gtk::PropagationPhase::Capture);
        let (a, me) = (app.clone(), Rc::downgrade(self));
        keys.connect_key_pressed(move |_, key, _, _| {
            let Some(me) = me.upgrade() else { return glib::Propagation::Proceed };
            match key {
                gdk::Key::Return | gdk::Key::KP_Enter => {
                    me.save(&a);
                    me.notes.grab_focus();
                }
                gdk::Key::Escape if text_of(&me.title) != *was.borrow() => fill(&me.title, &was.borrow()),
                _ => return glib::Propagation::Proceed,
            }
            glib::Propagation::Stop
        });
        self.title.add_controller(keys);
        // A picture pasted or dropped anywhere on the task goes where the caret is, or to the end.
        let (me, a) = (Rc::downgrade(self), app.clone());
        pictures::take(app, &self.root, move |path| {
            if let Some(me) = me.upgrade() {
                me.add_picture(&a, path);
            }
        });
    }

    fn add_picture(self: &Rc<Self>, app: &A, path: &str) {
        let Some(name) = pictures::attach(app, &self.id.borrow(), path) else { return };
        let to = if self.how.has_focus() { &self.how } else { &self.notes };
        to.add_picture(&name);
        self.save(app);
        self.draw_again(app);
    }

    /// The texts as they are in the fields, on the task they were filled from.
    fn edited(&self) -> Option<(TaskItem, TaskItem)> {
        let base = self.base.borrow().clone()?;
        let title = text_of(&self.title).split_whitespace().collect::<Vec<_>>().join(" ");
        // The core refuses an empty title: the saved one stays.
        let title = if title.is_empty() { base.title.clone() } else { title };
        let edited = TaskItem { title, notes: self.notes.text(), how_to_test: self.how.text(), ..base.clone() };
        (edited != base).then_some((base, edited))
    }

    fn changed(self: &Rc<Self>, app: &A) {
        let mine = self.typed.get() + 1;
        self.typed.set(mine);
        self.count_boxes();
        if self.edited().is_none() {
            return;
        }
        let (me, a) = (Rc::downgrade(self), app.clone());
        glib::timeout_add_local_once(Duration::from_millis(400), {
            let me = me.clone();
            move || {
                if let Some(me) = me.upgrade().filter(|me| me.edited().is_some()) {
                    me.saved.set_text("Saving");
                }
            }
        });
        glib::timeout_add_local_once(REST, move || {
            if let Some(me) = me.upgrade().filter(|me| me.typed.get() == mine) {
                me.save(&a);
            }
        });
    }

    fn count_boxes(&self) {
        let (ticked, all) = markdown::boxes(&self.how.text());
        self.how_count.set_text(&if all > 0 { format!("{ticked} of {all} checked") } else { String::new() });
    }

    /// Writes what was typed: only the texts, onto the task as the store has it now.
    pub fn save(self: &Rc<Self>, app: &A) {
        let Some((base, edited)) = self.edited().filter(|_| !self.asking.get()) else { return };
        let edit = match app.store.save_task_edit(base.clone(), edited.clone()) {
            Ok(edit) => edit,
            Err(error) => return self.not_saved(app, error, &base, &edited),
        };
        toasts::dismiss(app, SAVE_FAILED);
        self.base.replace(Some(edit.task.clone()));
        self.saved.set_text("Saved");
        app.refresh();
        // Asked one after the other; nothing is saved from here until all are answered.
        let left = Rc::new(Cell::new(edit.conflicts.len()));
        self.asking.set(left.get() > 0);
        for clash in edit.conflicts {
            let who = if clash.actor.is_empty() { "Someone".to_string() } else { clash.actor.clone() };
            let what = match clash.field.as_str() {
                "title" => "Title",
                "notes" => "Description",
                _ => "How to test",
            };
            let name = crate::board::name(app, &edit.task.id);
            let (a, me, task, left) = (app.clone(), self.clone(), edit.task.id.clone(), left.clone());
            let (mine, theirs, actor) = (clash.mine.clone(), clash.theirs.clone(), who.clone());
            let done = move |own: bool| {
                left.set(left.get() - 1);
                me.asking.set(left.get() > 0);
                let (b, id, field, text) = (a.clone(), task.clone(), clash.field.clone(), mine.clone());
                let write = move || {
                    b.edit_task(&id, |now| match field.as_str() {
                        "title" => now.title = text.clone(),
                        "notes" => now.notes = text.clone(),
                        _ => now.how_to_test = text.clone(),
                    });
                };
                if own {
                    write();
                    return toasts::show(&a, "Your version is saved. The other one is in the history.", None);
                }
                if *me.id.borrow() == task {
                    let field: &gtk::TextView = match clash.field.as_str() {
                        "title" => &me.title,
                        "notes" => me.notes.upcast_ref(),
                        _ => me.how.upcast_ref(),
                    };
                    fill(field, &theirs);
                }
                // Mine was never saved, so the history doesn't have it.
                toasts::show(&a, &format!("The version of {actor} is saved"), Some(Box::new(write)));
            };
            dialogs::pick_text(
                app,
                dialogs::Clash {
                    title: format!("{who} changed this while you typed"),
                    help: format!("{what} of {name}. Both versions are kept until you pick one."),
                    mine: clash.mine,
                    theirs: clash.theirs,
                    who: if clash.at > 0 { format!("{who}, {}", history::ago(clash.at)) } else { who },
                    done: Box::new(done),
                },
            );
        }
    }

    /// What was typed stays in its field, and can be copied from the message when the task is gone.
    fn not_saved(self: &Rc<Self>, app: &A, error: CoreError, base: &TaskItem, edited: &TaskItem) {
        let toast = match error {
            CoreError::NotFound { .. } => {
                let texts = [
                    (&base.title, &edited.title),
                    (&base.notes, &edited.notes),
                    (&base.how_to_test, &edited.how_to_test),
                ];
                let typed = texts.iter().filter(|(was, now)| was != now).map(|(_, now)| now.as_str());
                // Asked for once: there is nothing to save it to.
                self.base.replace(None);
                Toast {
                    id: "task-gone",
                    text: "This task was deleted. Your text is kept here.".into(),
                    details: typed.collect::<Vec<_>>().join("\n\n"),
                    ..Toast::default()
                }
            }
            CoreError::Storage { message } => {
                let (a, me) = (app.clone(), self.clone());
                let again: Box<dyn Fn()> = Box::new(move || me.save(&a));
                Toast {
                    id: SAVE_FAILED,
                    text: "Could not save. Your text is kept.".into(),
                    details: message,
                    actions: vec![("Try again".into(), again)],
                    ..Toast::default()
                }
            }
            error => return app.error(&error.to_string()),
        };
        toasts::say(app, Toast { look: Look::Error, stays: 0, ..toast });
    }

    /// Shows a task: another one, or the same one as it is now. What is being typed stays.
    pub fn show(self: &Rc<Self>, app: &A, task: &TaskItem, narrow: bool) {
        let texts = [&task.title, &task.notes, &task.how_to_test];
        if *self.id.borrow() != task.id {
            self.save(app);
            self.id.replace(task.id.clone());
            self.base.replace(Some(task.clone()));
            for (field, text) in self.fields().into_iter().zip(texts) {
                let buffer = field.buffer();
                buffer.set_enable_undo(false);
                buffer.set_text(text);
                buffer.set_enable_undo(true);
                buffer.place_cursor(&buffer.start_iter());
            }
            self.adding_how.set(false);
            self.open_history.set(self.full);
            self.lines.set(20);
            self.shown.take();
            self.drawn.take();
            self.saved.set_text("Saved");
        } else {
            let typed = [text_of(&self.title), self.notes.text(), self.how.text()];
            let mut base = task.clone();
            let was = self.base.borrow().clone().unwrap_or_else(|| task.clone());
            let mut taken = Vec::new();
            let own = [&mut base.title, &mut base.notes, &mut base.how_to_test];
            let had = [was.title, was.notes, was.how_to_test];
            for (at, (base, had)) in own.into_iter().zip(had).enumerate() {
                if typed[at] == *base {
                    continue;
                }
                // Someone else's text comes in only where nothing was typed since the last one.
                if typed[at] == had { taken.push(at) } else { *base = had }
            }
            self.base.replace(Some(base));
            for at in taken {
                fill(self.fields()[at], texts[at]);
            }
        }
        self.count_boxes();
        let linked = links::of(app, task);
        let stamp = {
            let s = app.st.borrow();
            let links: Vec<_> = linked.iter().map(|link| (&link.name, &link.state, link.late)).collect();
            let bare = TaskItem { title: String::new(), ..task.clone() };
            let pinned = s.pins.iter().any(|pin| pin.kind == PinKind::Task && pin.item_id == task.id);
            format!(
                "{narrow}{pinned}{}{bare:?}{links:?}{:?}{:?}{:?}{}",
                ui::today(),
                s.lanes,
                s.labels,
                s.modules,
                history::now() / 60_000
            )
        };
        if *self.drawn.borrow() == stamp {
            return;
        }
        let other = self.drawn.replace(stamp).is_empty();
        let had = gtk::prelude::RootExt::focus(&app.win)
            .filter(|now| now.is_ancestor(&self.root) || now.is_ancestor(&self.side))
            .map(|now| now.widget_name().to_string())
            .filter(|name| name.starts_with("panel-") && name != "panel-title");
        let changes = app.store.task_history(task.id.clone()).unwrap_or_default();
        self.name.set_text(&board::name(app, &task.id));
        let has_how = !self.how.text().is_empty() || self.adding_how.get() || self.how.has_focus();
        self.how_box.set_visible(has_how);
        self.draw_facts(app, task, narrow);
        self.draw_agent(app, task, narrow, &changes);
        self.draw_links(app, linked);
        self.draw_adds(app, narrow, has_how);
        self.draw_history(app, task, &changes);
        self.draw_files(app, task);
        if let Some(name) = had
            && !ui::focus_named(self.root.upcast_ref(), &name)
        {
            ui::focus_named(self.side.upcast_ref(), &name);
        }
        if other && motion::enabled() {
            self.root.remove_css_class("ob-swap");
            let root = self.root.clone();
            glib::idle_add_local_once(move || root.add_css_class("ob-swap"));
        }
    }

    /// Draws all but the texts again, for something the task itself doesn't say.
    fn draw_again(self: &Rc<Self>, app: &A) {
        self.drawn.replace("again".into());
        app.refresh();
    }

    /// Gives the keyboard back to a fact's button once its list has closed and the task was drawn.
    fn back_to(self: &Rc<Self>, name: &'static str) -> Rc<dyn Fn()> {
        let me = Rc::downgrade(self);
        Rc::new(move || {
            let me = me.clone();
            glib::timeout_add_local_once(ui::SETTLED * 2, move || {
                let Some(me) = me.upgrade() else { return };
                if !ui::focus_named(me.root.upcast_ref(), name) {
                    ui::focus_named(me.side.upcast_ref(), name);
                }
            });
        })
    }

    fn fact_button(self: &Rc<Self>, app: &A, index: usize, inner: &gtk::Box, class: &str, said: &str) -> gtk::Button {
        let (what, title, _, name) = FACTS[index];
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let own: Rc<RefCell<glib::WeakRef<gtk::Button>>> = Rc::default();
        let at = own.clone();
        let button = ui::button(inner, class, title, move || {
            let Some((me, at)) = me.upgrade().zip(at.borrow().upgrade()) else { return };
            let id = me.id.borrow().clone();
            picks::open(&a, what, vec![id], &at, None, me.back_to(name));
        });
        own.replace(button.downgrade());
        button.set_widget_name(name);
        button.update_property(&[gtk::accessible::Property::Label(&format!("{title}: {said}"))]);
        button
    }

    fn draw_facts(self: &Rc<Self>, app: &A, task: &TaskItem, narrow: bool) {
        ui::clear(&self.facts);
        ui::clear(&self.side);
        let row = !self.full || narrow;
        self.facts.set_visible(row);
        self.side.set_visible(!row);
        let s = app.st.borrow();
        if row {
            let wrap = wrap::row(6);
            for (index, (what, ..)) in FACTS.iter().enumerate() {
                let Some((glyph, text, class)) = fact(&s, task, *what) else { continue };
                if *what == Pick::Kind && task.kind == TaskKind::Task {
                    continue;
                }
                let text = if *what == Pick::Start { format!("Starts {text}") } else { text };
                let inner = ui::hbox(6);
                glyph.inspect(|glyph| inner.append(&ui::glyph(*glyph, 14)));
                inner.append(&ui::lbl(&text, class));
                wrap.append(&self.fact_button(app, index, &inner, "pill", &text));
            }
            self.facts.append(&wrap);
            return;
        }
        for (index, (what, title, unset, _)) in FACTS.iter().enumerate() {
            if *what == Pick::Commit {
                let line = ui::hbox(0);
                line.add_css_class("ob-sep");
                line.set_margin_top(14);
                line.set_margin_bottom(14);
                self.side.append(&line);
            }
            let line = ui::hbox(0);
            line.set_height_request(34);
            let name = ui::lbl(title, "dim");
            name.set_size_request(84, -1);
            line.append(&name);
            let shown = fact(&s, task, *what);
            let inner = ui::hbox(8);
            let said = shown.as_ref().map_or(unset.to_string(), |(_, text, _)| text.clone());
            if let Some(glyph) = shown.as_ref().and_then(|(glyph, _, _)| *glyph).filter(|_| *what != Pick::Module) {
                inner.append(&ui::glyph(glyph, 14));
            }
            let value = ui::lbl(&said, shown.as_ref().map_or("faint", |(_, _, class)| class));
            value.set_ellipsize(gtk::pango::EllipsizeMode::End);
            inner.append(&value);
            let button = self.fact_button(app, index, &inner, "bare fact", &said);
            button.set_hexpand(true);
            line.append(&button);
            self.side.append(&line);
        }
        let added = ui::lbl(&format!("Added {}. ", ui::due_text(&day(task.created_at))), "faint small");
        added.set_margin_top(10);
        added.set_widget_name("task-added");
        self.side.append(&added);
    }

    fn draw_agent(self: &Rc<Self>, app: &A, task: &TaskItem, narrow: bool, changes: &[TaskChange]) {
        ui::clear(&self.agent);
        let s = app.st.borrow();
        let (holds, review) = (task.agent_session.holds(), waits_for_review(&s, task));
        let aside = self.full && !narrow;
        let stuck = task.agent_session == AgentSession::Blocked;
        let agent = task.agent.clone();
        let boxed = if aside || review { ui::vbox(8) } else { ui::hbox(8) };
        if holds {
            boxed.add_css_class("ob-held");
            let line = ui::hbox(8);
            line.append(&dot(stuck));
            let says = match (stuck, aside) {
                (true, _) => format!("{agent} needs you"),
                (_, true) => format!("{agent} is working"),
                _ => format!("{agent} is working on this"),
            };
            let says = ui::lbl(&says, if aside { "strong13" } else { "" });
            says.set_hexpand(true);
            says.set_ellipsize(gtk::pango::EllipsizeMode::End);
            line.append(&says);
            if let Some(at) = history::since(changes, &agent).filter(|_| aside) {
                line.append(&ui::lbl(&history::short(at), "dim small"));
            }
            line.set_hexpand(true);
            boxed.append(&line);
            let (a, held) = (app.clone(), task.clone());
            let back = ui::text_button("Take back", if aside { "pill" } else { "bare" }, move || take_back(&a, &held));
            back.set_tooltip_text(Some(&format!("Hand it back from {agent} so another agent can claim it")));
            back.set_widget_name("panel-release-agent");
            boxed.append(&back);
        } else if review && self.full {
            boxed.add_css_class("ob-review");
            let lane = s.lanes.iter().find(|lane| lane.id == task.lane_id);
            let line = ui::hbox(8);
            if let Some(lane) = lane {
                line.append(&ui::lane_glyph(&s.lanes, lane, 16));
            }
            line.append(&ui::lbl("Ready for you to check", "strong13"));
            boxed.append(&line);
            let moved = history::finished(changes);
            let by = moved.map(|change| change.actor.trim().to_string()).unwrap_or_default();
            let mut says = moved.map_or(String::new(), |change| match by.as_str() {
                "" => format!("You moved it to {} {}.", change.new_value, history::ago(change.at)),
                by => format!("{by} finished {}.", history::ago(change.at)),
            });
            let steps = markdown::boxes(&task.how_to_test).1;
            if steps > 0 {
                let count = if steps == 1 { "step".into() } else { format!("{steps} steps") };
                says += &format!(" Try the {count} under How to test.");
            }
            boxed.append(&ui::wrapped(says.trim(), "dim small", 30));
            let row = ui::hbox(6);
            row.set_homogeneous(true);
            let (a, id, who) = (app.clone(), task.id.clone(), by.clone());
            row.append(&ui::text_button("Send back", "pill", move || send_back(&a, &id, &who)));
            let done = s.lanes.iter().find(|lane| lane.status == TaskStatus::Done).map(|lane| lane.id.clone());
            let (a, id) = (app.clone(), task.id.clone());
            row.append(&ui::text_button("Approve", "pill primary", move || {
                if let Some(done) = &done {
                    board::move_task(&a, &id, done, 0, None);
                }
            }));
            boxed.append(&row);
        } else {
            self.agent.set_visible(false);
            return;
        }
        if aside {
            boxed.set_margin_bottom(16);
            self.side.prepend(&boxed);
        } else {
            boxed.set_margin_top(16);
            self.agent.append(&boxed);
        }
        self.agent.set_visible(!aside);
    }

    fn draw_links(self: &Rc<Self>, app: &A, all: Vec<links::Linked>) {
        ui::clear(&self.linked);
        self.linked.set_visible(!all.is_empty());
        if all.is_empty() {
            return;
        }
        let head = ui::hbox(8);
        head.append(&heading("Linked"));
        if self.full {
            head.append(&self.add_button(app, "link", "Link", "panel-add-link"));
        }
        self.linked.append(&head);
        let grid = gtk::Grid::builder().column_spacing(10).row_spacing(10).column_homogeneous(true).build();
        for (index, one) in all.into_iter().enumerate() {
            let line = ui::hbox(if self.full { 10 } else { 9 });
            line.add_css_class(if self.full { "ob-link-card" } else { "ob-link-row" });
            let name = ui::lbl(&one.name, if self.full { "strong13" } else { "" });
            name.set_ellipsize(gtk::pango::EllipsizeMode::End);
            let state = ui::lbl(&one.state, if one.late { "late small" } else { "faint small" });
            state.set_ellipsize(if self.full {
                gtk::pango::EllipsizeMode::End
            } else {
                gtk::pango::EllipsizeMode::None
            });
            if self.full {
                let tile = ui::hbox(0);
                tile.add_css_class("ob-tile");
                tile.set_valign(gtk::Align::Center);
                tile.set_hexpand(false);
                let icon = ui::glyph(one.glyph, 16);
                icon.set_hexpand(true);
                icon.set_halign(gtk::Align::Center);
                tile.append(&icon);
                line.append(&tile);
                let words = ui::vbox(2);
                words.set_valign(gtk::Align::Center);
                words.set_hexpand(true);
                words.append(&name);
                words.append(&state);
                line.append(&words);
            } else {
                line.append(&ui::glyph(one.glyph, 16));
                name.set_hexpand(true);
                line.append(&name);
                line.append(&state);
            }
            line.set_tooltip_text(Some(&format!("{}: {}", one.state, one.name)));
            if let Some(link) = one.link {
                let a = app.clone();
                let off =
                    ui::button(&ui::glyph(Glyph::Icon("close"), 12), "bare ghost", "Remove the link", move || {
                        links::remove(&a, link.clone());
                    });
                line.append(&off);
            }
            line.update_property(&[gtk::accessible::Property::Label(&format!("{}: {}", one.state, one.name))]);
            let (a, full, to) = (app.clone(), self.full, one.to);
            ui::on_click(&line, move || links::open(&a, &to, full));
            if self.full {
                line.set_hexpand(true);
                grid.attach(&line, index as i32 % 2, index as i32 / 2, 1, 1);
            } else {
                self.linked.append(&line);
            }
        }
        if self.full {
            self.linked.append(&grid);
        }
    }

    fn add_button(self: &Rc<Self>, app: &A, icon: &'static str, text: &str, name: &'static str) -> gtk::Button {
        let row = ui::hbox(6);
        row.append(&ui::glyph(Glyph::Icon(icon), 14));
        row.append(&ui::lbl(text, ""));
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let button = ui::button(&row, "bare", "", || {});
        button.set_widget_name(name);
        button.connect_clicked(move |button| {
            let Some(me) = me.upgrade() else { return };
            match name {
                "panel-add-link" => me.add_link(&a, button.upcast_ref()),
                "panel-add-how-to-test" => me.add_how(&a),
                "panel-attach" => me.attach(&a),
                _ => me.show_adds(&a, button),
            }
        });
        button
    }

    pub fn add_link(self: &Rc<Self>, app: &A, at: &gtk::Widget) {
        let id = self.id.borrow().clone();
        links::pick(app, &id, at, self.back_to("panel-add-link"));
    }

    fn attach(self: &Rc<Self>, app: &A) {
        let (a, me) = (app.clone(), Rc::downgrade(self));
        pictures::choose(app, move |path| {
            if let Some(me) = me.upgrade() {
                me.add_picture(&a, path);
            }
        });
    }

    fn add_how(self: &Rc<Self>, app: &A) {
        self.adding_how.set(true);
        self.how_box.set_visible(true);
        self.how.grab_focus();
        self.draw_again(app);
    }

    /// The panel's Add: what the task doesn't have yet.
    fn show_adds(self: &Rc<Self>, app: &A, at: &gtk::Button) {
        let Some(task) = app.task(&self.id.borrow()) else { return };
        let mut items = Vec::new();
        for (what, title, _, name) in FACTS {
            let set = fact(&app.st.borrow(), &task, what).is_some();
            if set && !(what == Pick::Kind && task.kind == TaskKind::Task) {
                continue;
            }
            let (a, me, at) = (app.clone(), Rc::downgrade(self), at.downgrade());
            let title = match title {
                "Due" => "Due date",
                "Start" => "Start date",
                title => title,
            };
            items.push(ui::item(title, move || {
                let Some((me, at)) = me.upgrade().zip(at.upgrade()) else { return };
                let id = me.id.borrow().clone();
                picks::open(&a, what, vec![id], &at, None, me.back_to(name));
            }));
        }
        let (a, me) = (app.clone(), Rc::downgrade(self));
        items.push(ui::item("Picture", move || drop(me.upgrade().inspect(|me| me.attach(&a)))));
        ui::show_at(app, &ui::menu(items), at, 0, at.height(), gtk::PositionType::Bottom);
    }

    fn draw_adds(self: &Rc<Self>, app: &A, narrow: bool, has_how: bool) {
        ui::clear(&self.adds);
        let linked = self.linked.is_visible();
        if narrow {
            self.adds.append(&self.add_button(app, "plus", "Add", "panel-add"));
        }
        if !has_how {
            let text = if self.full { "Add how to test" } else { "How to test" };
            self.adds.append(&self.add_button(app, "plus", text, "panel-add-how-to-test"));
        }
        if !linked || !self.full {
            self.adds.append(&self.add_button(app, "link", "Link", "panel-add-link"));
        }
        if self.full {
            self.adds.append(&self.add_button(app, "image", "Attach", "panel-attach"));
        }
    }

    fn draw_history(self: &Rc<Self>, app: &A, task: &TaskItem, changes: &[TaskChange]) {
        ui::clear(&self.history);
        let entries = history::entries(changes);
        let Some((last, _)) = entries.first() else { return };
        let by = if last.actor.trim().is_empty() { "you" } else { last.actor.trim() };
        let says = format!("Changed {} by {by}", history::ago(last.at));
        if self.full {
            let mut line = self.side.last_child();
            while let Some(widget) = line {
                if widget.widget_name() == "task-added"
                    && let Some(label) = widget.downcast_ref::<gtk::Label>()
                {
                    label.set_text(&format!("{}Changed {}.", label.text(), history::ago(last.at)));
                    label.set_wrap(true);
                }
                line = widget.prev_sibling();
            }
            self.history.append(&heading("Activity"));
        } else {
            let row = ui::hbox(6);
            row.append(&ui::lbl(&says, "small"));
            row.append(&ui::glyph(Glyph::Icon(if self.open_history.get() { "chevron-down" } else { "chevron" }), 12));
            let (a, me) = (app.clone(), Rc::downgrade(self));
            let fold = ui::button(&row, "bare", "Every change to this task", move || {
                if let Some(me) = me.upgrade() {
                    me.open_history.set(!me.open_history.get());
                    me.draw_again(&a);
                }
            });
            fold.set_halign(gtk::Align::Start);
            fold.add_css_class("ob-out");
            fold.set_widget_name("panel-history");
            self.history.append(&fold);
        }
        if !self.open_history.get() {
            return;
        }
        for (change, moved) in entries.iter().take(self.lines.get()) {
            self.history.append(&self.entry(app, task, change, *moved, changes));
        }
        if entries.len() > self.lines.get() {
            let (a, me) = (app.clone(), Rc::downgrade(self));
            let more = ui::text_button("Show older", "bare", move || {
                if let Some(me) = me.upgrade() {
                    me.lines.set(me.lines.get() + 50);
                    me.draw_again(&a);
                }
            });
            more.set_halign(gtk::Align::Start);
            self.history.append(&more);
        }
    }

    /// One change: who with their letter, what they did, and when, with Restore over the time.
    fn entry(
        &self,
        app: &A,
        task: &TaskItem,
        change: &TaskChange,
        moved: Option<&str>,
        all: &[TaskChange],
    ) -> gtk::Box {
        let row = ui::hbox(if self.full { 10 } else { 8 });
        row.add_css_class("ob-entry");
        let who = history::who(change);
        let letter = ui::lbl(&who.chars().next().unwrap_or('?').to_uppercase().to_string(), "letter");
        letter.set_xalign(0.5);
        letter.set_valign(gtk::Align::Center);
        if !change.actor.trim().is_empty() {
            letter.add_css_class("ob-agent-letter");
        }
        row.append(&letter);
        let moved = moved.map(|lane| format!(" and moved it to {lane}")).unwrap_or_default();
        let says = ui::wrapped("", if self.full { "" } else { "dim small" }, 1);
        says.set_markup(&format!("<b>{}</b> {}", glib::markup_escape_text(who), {
            glib::markup_escape_text(&format!("{}{moved}", history::says(change)))
        }));
        says.set_hexpand(true);
        row.append(&says);
        let time =
            ui::lbl(&if self.full { history::ago(change.at) } else { history::short(change.at) }, "faint small when");
        time.set_tooltip_text(Some(&ui::stamp(change.at)));
        match history::restore(app, task, change, all) {
            Some(restore) => {
                let end = gtk::Overlay::new();
                end.set_child(Some(&time));
                time.set_halign(gtk::Align::End);
                let back = ui::text_button("Restore", "bare ghost", restore);
                back.set_tooltip_text(Some("Set it back to what it was before this change"));
                back.set_halign(gtk::Align::End);
                end.add_overlay(&back);
                end.set_measure_overlay(&back, true);
                row.append(&end);
            }
            None => row.append(&time),
        }
        row
    }

    fn draw_files(self: &Rc<Self>, app: &A, task: &TaskItem) {
        let files = pictures::of(app, &task.id);
        let names = |files: &[Attachment]| files.iter().map(|file| file.name.clone()).collect::<Vec<_>>();
        if files.is_empty() {
            self.shown.take();
            ui::clear(&self.files);
            self.files.set_visible(false);
            return;
        }
        let fresh = names(&self.shown.borrow()) != names(&files);
        self.shown.replace(files.clone());
        if !fresh {
            return self.draw_thumbs(app);
        }
        let (a, me, id) = (app.clone(), Rc::downgrade(self), task.id.clone());
        pictures::load(files, move |read| {
            let Some(me) = me.upgrade().filter(|me| *me.id.borrow() == id) else { return };
            me.notes.set_pictures(read.clone());
            me.how.set_pictures(read);
            me.draw_thumbs(&a);
        });
    }

    /// The pictures no text names, small.
    fn draw_thumbs(self: &Rc<Self>, app: &A) {
        ui::clear(&self.files);
        let texts = format!("{}\n{}", self.notes.text(), self.how.text());
        let named: Vec<&str> = texts.lines().filter_map(markdown::picture).collect();
        let row = wrap::row(8);
        let mut some = false;
        for file in self.shown.borrow().iter().filter(|file| !named.contains(&file.name.as_str())) {
            let picture = gtk::Picture::new();
            picture.set_paintable(self.notes.picture_named(&file.name).as_ref());
            picture.set_content_fit(gtk::ContentFit::Cover);
            picture.set_size_request(120, 80);
            // A picture asks for its own size: in a clamp of the thumbnail's size it can't grow.
            let clip = gtk::ScrolledWindow::builder()
                .hscrollbar_policy(gtk::PolicyType::External)
                .vscrollbar_policy(gtk::PolicyType::External)
                .width_request(120)
                .height_request(80)
                .child(&picture)
                .build();
            clip.set_can_target(false);
            let (a, id, name) = (app.clone(), self.id.borrow().clone(), file.name.clone());
            let button = ui::button(&clip, "thumb", "Show it large", move || pictures::large(&a, &id, &name));
            row.append(&button);
            some = true;
        }
        self.files.set_visible(some);
        if some {
            self.files.append(&heading("Files"));
            self.files.append(&row);
        }
    }

    pub fn close(self: &Rc<Self>, app: &A) {
        self.save(app);
        self.id.take();
        self.base.take();
        self.drawn.take();
    }

    /// The task in a scroller, in the middle and at most `most` wide where that is given.
    pub fn scrolls(&self, app: &A, most: Option<i32>) -> gtk::ScrolledWindow {
        let inner = match most {
            Some(most) => wrap::column(&self.root, most),
            None => self.root.clone(),
        };
        following(app, &self.root, &inner, self.fields().map(Clone::clone), &gtk::Adjustment::default())
    }
}

/// A scroller that keeps the caret of the fields in view, and what the keyboard goes to: a viewport's own
/// way jumps to the top of a field that is taller than it.
pub fn following(
    app: &A,
    root: &gtk::Box,
    inner: &gtk::Box,
    fields: impl IntoIterator<Item = gtk::TextView>,
    up: &gtk::Adjustment,
) -> gtk::ScrolledWindow {
    let port = gtk::Viewport::builder().scroll_to_focus(false).child(inner).build();
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(up)
        .vexpand(true)
        .child(&port)
        .build();
    let up = up.clone();
    let reveal = Rc::new(move |top: f64, tall: f64| {
        let (from, room) = (up.value(), up.page_size());
        if top < from + 12.0 {
            up.set_value(top - 12.0);
        } else if top + tall > from + room - 12.0 {
            up.set_value(top + tall + 12.0 - room);
        }
    });
    for field in fields {
        let (field, root, reveal) = (field.clone(), root.clone(), reveal.clone());
        field.clone().buffer().connect_cursor_position_notify(move |_| {
            // After the line that was just typed has its room.
            let (field, root, reveal) = (field.clone(), root.clone(), reveal.clone());
            glib::timeout_add_local_once(Duration::from_millis(20), move || {
                let buffer = field.buffer();
                let at = field.iter_location(&buffer.iter_at_mark(&buffer.get_insert()));
                let place = field.compute_point(&root, &gtk::graphene::Point::new(0.0, at.y() as f32));
                if let Some(place) = place.filter(|_| field.has_focus()) {
                    reveal(f64::from(place.y()), f64::from(at.height()));
                }
            });
        });
    }
    let root = root.downgrade();
    app.win.connect_notify_local(Some("focus-widget"), move |win, _| {
        let Some(root) = root.upgrade() else { return };
        let now = gtk::prelude::RootExt::focus(win).filter(|now| now.is_ancestor(&root) && !now.is::<gtk::TextView>());
        if let Some(at) = now.and_then(|now| now.compute_bounds(&root)) {
            reveal(f64::from(at.y()), f64::from(at.height()));
        }
    });
    scroller
}

fn day(millis: i64) -> String {
    glib::DateTime::from_unix_local(millis / 1000)
        .and_then(|at| at.format("%Y-%m-%d"))
        .map(|day| day.to_string())
        .unwrap_or_default()
}

/// Asks what is missing: that goes to the end of the description as a note with the date, and the task
/// back to In Progress, in one save. Undo takes both back.
fn send_back(app: &A, id: &str, by: &str) {
    let (window, body) = dialogs::modal(app, "Send back", 440);
    body.append(&ui::lbl("What is missing?", "strong"));
    let field = markdown::field(app);
    field.remove_css_class("ob-plain");
    field.set_accepts_tab(false);
    field.set_size_request(-1, 110);
    body.append(&field);
    let sees =
        if by.is_empty() { "It goes to the end of the description.".into() } else { format!("{by} sees it first.") };
    body.append(&ui::lbl(&sees, "faint small"));
    let (a, id, by, weak, own) = (app.clone(), id.to_string(), by.to_string(), window.downgrade(), field.clone());
    body.append(&dialogs::buttons(&window, "Send back", move || {
        let missing = own.text().trim().to_string();
        let Some(task) = a.task(&id).filter(|_| !missing.is_empty()) else {
            own.grab_focus();
            return;
        };
        let (doing, was) = {
            let s = a.st.borrow();
            let name = |found: Option<&tavlane_core::Lane>| found.map(|lane| lane.name.clone()).unwrap_or_default();
            (
                name(s.lanes.iter().find(|lane| lane.status == TaskStatus::Doing)),
                name(s.lanes.iter().find(|lane| lane.id == task.lane_id)),
            )
        };
        let today = glib::DateTime::now_local().and_then(|now| now.format("%b %-d, %Y"));
        let note = format!("**Sent back {}:** {missing}", today.map(|day| day.to_string()).unwrap_or_default());
        let edit = (
            id.clone(),
            serde_json::json!({ "append_notes": note, "status": doing }),
            serde_json::json!({ "notes": task.notes, "status": was }),
        );
        let says = if by.is_empty() {
            "Sent back with your note".into()
        } else {
            format!("Sent back. {by} sees your note first.")
        };
        if picks::save(&a, vec![edit], Some(says))
            && let Some(window) = weak.upgrade()
        {
            window.close();
        }
    }));
    window.present();
    field.grab_focus();
}
