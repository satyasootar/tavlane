//! New task: the window that makes a task, over the page (`layer.rs`). It is built as it opens, from a
//! `Draft`; one that closes with something written in it is kept and is there the next time. The title's
//! words are read as facts (`title_facts.rs`), except for a fact chosen by hand.

use std::cell::{Cell, RefCell};
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use tavlane_core::{Attachment, Lane, Module, Priority, Prototype, TaskItem, TaskKind, TaskLabel, TaskStatus};

use crate::markdown::{self, Notes};
use crate::picks::{self, Pick, Row, Source};
use crate::title_facts::{ByHand, Facts, lines};
use crate::ui::{self, Glyph, Item};
use crate::{A, layer, pictures, toasts, wrap};

#[derive(Clone)]
pub struct Draft {
    pub project: String,
    pub lane: String,
    pub title: String,
    pub notes: String,
    pub how: String,
    kind: TaskKind,
    priority: Priority,
    labels: Vec<String>,
    pub due: Option<String>,
    start: Option<String>,
    module: Option<String>,
    /// Pictures its texts show; the ones still in a text become the task's once it is made.
    files: Vec<Attachment>,
    /// The prototype it is written about, whose task it becomes.
    prototype: Option<String>,
    by_hand: ByHand,
    /// Keep as text: the title is the title, whatever words are in it.
    keeps_title: bool,
    /// When it was put aside, for a draft that is back.
    kept_at: Option<String>,
}

impl Draft {
    fn new(project: String, lane: String) -> Draft {
        Draft {
            project,
            lane,
            title: String::new(),
            notes: String::new(),
            how: String::new(),
            kind: TaskKind::Task,
            priority: Priority::NoPriority,
            labels: Vec::new(),
            due: None,
            start: None,
            module: None,
            files: Vec::new(),
            prototype: None,
            by_hand: ByHand::default(),
            keeps_title: false,
            kept_at: None,
        }
    }

    fn is_written(&self) -> bool {
        [&self.title, &self.notes, &self.how].iter().any(|text| !text.trim().is_empty())
    }

    /// The draft as it will be saved: the words in the title read as facts.
    fn with(&self, read: &Facts) -> Draft {
        let mut draft = Draft { title: read.title.clone(), ..self.clone() };
        let own = self.by_hand;
        if let Some(priority) = read.priority.filter(|_| !own.priority) {
            draft.priority = priority;
        }
        if read.due.is_some() && !own.due {
            draft.due = read.due.clone();
        }
        if let Some(module) = read.module.as_ref().filter(|_| !own.module) {
            draft.module = Some(module.id.clone());
        }
        for label in read.labels.iter().filter(|_| !own.labels) {
            if !draft.labels.contains(&label.id) {
                draft.labels.push(label.id.clone());
            }
        }
        draft
    }
}

/// What the draft's project has.
#[derive(Default)]
struct Names {
    lanes: Vec<Lane>,
    labels: Vec<TaskLabel>,
    modules: Vec<Module>,
}

fn names_of(app: &A, project: &str) -> Names {
    let id = || project.to_string();
    Names {
        lanes: app.store.lanes(id()).unwrap_or_default(),
        labels: app.store.labels(id()).unwrap_or_default(),
        modules: app.store.modules(id()).unwrap_or_default(),
    }
}

pub struct NewTask {
    root: gtk::Box,
    draft: RefCell<Draft>,
    names: RefCell<Names>,
    project: gtk::Button,
    title: Notes,
    notes: Notes,
    how: Notes,
    how_box: gtk::Box,
    facts: gtk::Box,
    read: gtk::Box,
    says: gtk::Label,
    keep: gtk::Button,
    each: gtk::Button,
    /// The titles of several pasted lines, and the title they became.
    pasted: RefCell<Option<(Vec<String>, String)>>,
    missing: gtk::Label,
    another: gtk::Switch,
    aside: gtk::Box,
    /// The fields are being filled: what they say about it is not typing.
    filling: Cell<bool>,
}

/// Opens the window: in `lane` when one is named, and with the draft that was put aside, if there is one.
pub fn open(app: &A, lane: Option<String>) {
    let now = app.new_task.borrow().clone();
    if let Some(now) = &now
        && lane.is_none()
    {
        now.title.grab_focus();
        return;
    }
    if now.is_some() {
        layer::close(app);
    }
    let kept = app.draft.take();
    let project = {
        let s = app.st.borrow();
        let wanted = kept.as_ref().filter(|_| lane.is_none()).map(|kept| kept.project.clone());
        wanted.filter(|id| s.projects.iter().any(|p| p.id == *id)).unwrap_or(s.pid.clone())
    };
    let own = names_of(app, &project);
    let first = own.lanes.iter().find(|lane| lane.status == TaskStatus::Todo).or(own.lanes.first());
    let Some(first) = first.map(|lane| lane.id.clone()) else { return app.error("Create a project first.") };
    let there = |id: &String| own.lanes.iter().any(|lane| lane.id == *id);
    let mut draft = kept.unwrap_or_else(|| {
        let mut draft = Draft::new(project.clone(), first.clone());
        // The module the page is filtered to.
        draft.module =
            Some(app.st.borrow().filter.modules.clone()).filter(|on| on.len() == 1).map(|mut on| on.remove(0));
        draft
    });
    draft.project = project;
    draft.lane = lane.filter(there).unwrap_or(if there(&draft.lane) { draft.lane.clone() } else { first });
    // What was deleted meanwhile is gone from the draft too.
    draft.module = draft.module.filter(|id| own.modules.iter().any(|module| module.id == *id));
    draft.labels.retain(|id| own.labels.iter().any(|label| label.id == *id));
    begin(app, draft);
}

/// Opens the window with a draft that something else has begun, like a day of the Calendar.
pub fn begin(app: &A, draft: Draft) {
    let window = NewTask::new(app, draft);
    let a = app.clone();
    layer::open(app, &window.root, move || {
        let Some(window) = a.new_task.take() else { return };
        window.capture();
        let mut draft = window.draft.borrow().clone();
        // ponytail: one draft is kept, in memory; a list of them in the settings file if people lose any.
        if draft.is_written() {
            draft.kept_at =
                glib::DateTime::now_local().ok().and_then(|now| now.format("%H:%M").ok()).map(|now| now.to_string());
            a.draft.replace(Some(draft));
        }
    });
    app.new_task.replace(Some(window.clone()));
    window.fill(app);
    window.title.grab_focus();
}

/// A draft of a task of a module, in the open project.
pub fn in_module(app: &A, module: &str) -> Option<Draft> {
    let s = app.st.borrow();
    let lane = s.lanes.iter().find(|lane| lane.status == TaskStatus::Todo).or(s.lanes.first())?;
    let mut draft = Draft::new(s.pid.clone(), lane.id.clone());
    draft.module = Some(module.to_string());
    draft.by_hand.module = true;
    Some(draft)
}

/// Opens the window with a title: what Search didn't find.
pub fn named(app: &A, title: &str) {
    let lane = {
        let s = app.st.borrow();
        let lane = s.lanes.iter().find(|lane| lane.status == TaskStatus::Todo).or(s.lanes.first());
        lane.map(|lane| Draft { title: title.into(), ..Draft::new(s.pid.clone(), lane.id.clone()) })
    };
    lane.into_iter().for_each(|draft| begin(app, draft));
}

/// A draft of a task due on a day, in the open project.
pub fn on_day(app: &A, lane: String, title: String, day: String) -> Draft {
    let project = app.st.borrow().pid.clone();
    Draft { title, due: Some(day), ..Draft::new(project, lane) }
}

/// A draft written about a prototype of the open project.
pub fn of_prototype(app: &A, lane: String, prototype: &Prototype, notes: String) -> Draft {
    let project = app.st.borrow().pid.clone();
    let (title, id) = (prototype.name.clone(), Some(prototype.id.clone()));
    Draft { title, notes, prototype: id, keeps_title: true, ..Draft::new(project, lane) }
}

fn field(app: &A, name: &str) -> Notes {
    let field = markdown::field(app);
    field.set_accepts_tab(false);
    field.update_property(&[gtk::accessible::Property::Label(name)]);
    field
}

impl NewTask {
    fn new(app: &A, draft: Draft) -> Rc<NewTask> {
        let root = layer::frame(640);
        root.update_property(&[gtk::accessible::Property::Label("New task")]);
        let title: Notes = glib::Object::new();
        title.set_wrap_mode(gtk::WrapMode::WordChar);
        title.set_accepts_tab(false);
        for class in ["ob-plain", "ob-notes", "ob-h2"] {
            title.add_css_class(class);
        }
        title.set_widget_name("sheet-title");
        title.update_property(&[gtk::accessible::Property::Label("Task title")]);
        let wash = gtk::TextTag::builder()
            .name("wash")
            .background_rgba(&ui::color("page").mix(app.accent(), if app.dark() { 0.16 } else { 0.10 }).rgba())
            .build();
        title.buffer().tag_table().add(&wash);
        let slim = |text: &str| ui::text_button(text, "bare small", || {});
        let me = Rc::new(NewTask {
            root,
            names: RefCell::new(names_of(app, &draft.project)),
            draft: RefCell::new(draft),
            project: ui::button(&ui::hbox(0), "bare", "Change the project", || {}),
            title,
            notes: field(app, "Description"),
            how: field(app, "How to test"),
            how_box: ui::vbox(6),
            facts: ui::vbox(0),
            read: ui::hbox(8),
            says: ui::wrapped("", "dim small", 60),
            keep: slim("Keep as text"),
            each: slim(""),
            pasted: RefCell::default(),
            missing: ui::lbl("Write a title first.", "late small"),
            another: gtk::Switch::new(),
            aside: ui::hbox(6),
            filling: Cell::default(),
        });
        me.build(app);
        me
    }

    fn build(self: &Rc<Self>, app: &A) {
        let top = ui::hbox(6);
        top.add_css_class("ob-new-top");
        top.append(&self.project);
        top.append(&ui::glyph(Glyph::Icon("chevron"), 12));
        let name = ui::lbl("New task", "strong");
        name.set_hexpand(true);
        top.append(&name);
        let a = app.clone();
        top.append(&ui::button(&ui::icon("close"), "bare", "Close (Esc)", move || {
            layer::close(&a);
        }));
        self.root.append(&top);

        let title = markdown::with_hint(&self.title, "Task title");
        let title_scroll = scroll(&title, 28, 112);
        title_scroll.set_margin_start(20);
        title_scroll.set_margin_end(20);
        self.root.append(&title_scroll);

        self.how_box.append(&ui::lbl("How to test", "strong"));
        self.how_box.append(&markdown::with_hint(&self.how, "Setup, steps, expected results, and edge cases"));
        let texts = ui::vbox(16);
        texts.append(&markdown::with_hint(&self.notes, "What should be true when this is done?"));
        texts.append(&self.how_box);
        let body = scroll(&texts, 104, 280);
        body.set_margin_start(20);
        body.set_margin_end(20);
        body.set_margin_top(8);
        self.root.append(&body);

        let under = ui::vbox(8);
        under.add_css_class("ob-new-facts");
        under.append(&self.facts);
        self.read.append(&ui::glyph(Glyph::Icon("spark"), 14));
        for part in [self.says.upcast_ref::<gtk::Widget>(), self.each.upcast_ref(), self.keep.upcast_ref()] {
            self.read.append(part);
        }
        under.append(&self.read);
        self.missing.set_visible(false);
        under.append(&self.missing);
        self.root.append(&under);

        let foot = ui::hbox(10);
        foot.add_css_class("ob-new-foot");
        self.another.set_valign(gtk::Align::Center);
        self.another.update_property(&[gtk::accessible::Property::Label("Add another")]);
        foot.append(&self.another);
        foot.append(&ui::lbl("Add another", "dim"));
        self.aside.set_hexpand(true);
        foot.append(&self.aside);
        let keys = ui::lbl("Ctrl Enter", "kbd");
        keys.set_valign(gtk::Align::Center);
        foot.append(&keys);
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let add = ui::text_button("Add task", "pill primary", move || {
            if let Some(me) = me.upgrade() {
                me.add(&a);
            }
        });
        add.set_widget_name("sheet-add");
        foot.append(&add);
        self.root.append(&foot);
        self.listen(app);
    }

    fn listen(self: &Rc<Self>, app: &A) {
        let on = |button: &gtk::Button, run: fn(&Rc<NewTask>, &A)| {
            let (a, me) = (app.clone(), Rc::downgrade(self));
            button.connect_clicked(move |_| {
                if let Some(me) = me.upgrade() {
                    run(&me, &a);
                }
            });
        };
        on(&self.project, NewTask::pick_project);
        on(&self.keep, |me, a| {
            me.draft.borrow_mut().keeps_title = true;
            me.show_facts(a);
            me.title.grab_focus();
        });
        on(&self.each, NewTask::add_each);

        let (a, me) = (app.clone(), Rc::downgrade(self));
        self.title.buffer().connect_changed(move |_| {
            // Tags and lines can't change while the buffer tells of a change.
            let (a, me) = (a.clone(), me.clone());
            glib::idle_add_local_once(move || {
                if let Some(me) = me.upgrade().filter(|me| !me.filling.get()) {
                    me.title_changed(&a);
                }
            });
        });
        let keys = gtk::EventControllerKey::new();
        keys.set_propagation_phase(gtk::PropagationPhase::Capture);
        let me = Rc::downgrade(self);
        keys.connect_key_pressed(move |_, key, _, mods| {
            if !matches!(key, gdk::Key::Return | gdk::Key::KP_Enter) || mods.contains(gdk::ModifierType::CONTROL_MASK) {
                return glib::Propagation::Proceed;
            }
            me.upgrade().inspect(|me| {
                me.notes.grab_focus();
            });
            glib::Propagation::Stop
        });
        self.title.add_controller(keys);

        // Before a field hears it: Return with Ctrl would be a new line.
        let keys = gtk::EventControllerKey::new();
        keys.set_propagation_phase(gtk::PropagationPhase::Capture);
        let (a, me) = (app.clone(), Rc::downgrade(self));
        keys.connect_key_pressed(move |_, key, _, mods| {
            if !matches!(key, gdk::Key::Return | gdk::Key::KP_Enter) || !mods.contains(gdk::ModifierType::CONTROL_MASK)
            {
                return glib::Propagation::Proceed;
            }
            me.upgrade().inspect(|me| me.add(&a));
            glib::Propagation::Stop
        });
        self.root.add_controller(keys);
        let (a, me) = (app.clone(), Rc::downgrade(self));
        pictures::take(app, &self.root, move |path| {
            if let Some(me) = me.upgrade() {
                me.add_picture(&a, path);
            }
        });
    }

    /// Writes the draft into the fields.
    fn fill(self: &Rc<Self>, app: &A) {
        self.filling.set(true);
        let draft = self.draft.borrow().clone();
        for (field, text) in [(&self.title, &draft.title), (&self.notes, &draft.notes), (&self.how, &draft.how)] {
            field.buffer().set_text(text);
        }
        self.how_box.set_visible(!draft.how.is_empty());
        self.filling.set(false);
        ui::clear(&self.aside);
        if let Some(at) = &draft.kept_at {
            self.aside.append(&ui::lbl(&format!("Draft from {at}"), "dim small"));
            let (a, me) = (app.clone(), Rc::downgrade(self));
            self.aside.append(&ui::text_button("Clear", "bare small", move || {
                let Some(me) = me.upgrade() else { return };
                let empty = {
                    let draft = me.draft.borrow();
                    Draft::new(draft.project.clone(), draft.lane.clone())
                };
                me.draft.replace(empty);
                me.fill(&a);
                me.title.grab_focus();
            }));
        }
        self.show_pictures();
        self.show_project(app);
        self.show_facts(app);
    }

    fn show_pictures(self: &Rc<Self>) {
        let (files, me) = (self.draft.borrow().files.clone(), Rc::downgrade(self));
        if files.is_empty() {
            return;
        }
        pictures::load(files, move |read| {
            if let Some(me) = me.upgrade() {
                me.notes.set_pictures(read.clone());
                me.how.set_pictures(read);
            }
        });
    }

    fn add_picture(self: &Rc<Self>, app: &A, path: &str) {
        let Some(kept) = pictures::keep(app, path) else { return };
        let to = if self.how.has_focus() { &self.how } else { &self.notes };
        to.add_picture(&kept.name);
        self.draft.borrow_mut().files.push(kept);
        self.show_pictures();
    }

    fn show_project(&self, app: &A) {
        let project = self.draft.borrow().project.clone();
        let Some(project) = app.st.borrow().projects.iter().find(|p| p.id == project).cloned() else { return };
        let line = ui::hbox(8);
        line.append(&ui::project_tile(&project, 16));
        line.append(&layer::cut(&project.name, "dim"));
        self.project.set_child(Some(&line));
    }

    /// What the fields hold, in the draft.
    fn capture(&self) {
        let mut draft = self.draft.borrow_mut();
        (draft.title, draft.notes, draft.how) = (self.title.text(), self.notes.text(), self.how.text());
    }

    fn title_changed(self: &Rc<Self>, app: &A) {
        let text = self.title.text();
        if text.contains(['\n', '\r']) {
            // Only a paste has lines: Return goes to the description. They become one title, with the offer
            // to make a task of each.
            let titles = lines(&text);
            let one = titles.join(" ");
            self.pasted.replace((titles.len() > 1).then(|| (titles, one.clone())));
            self.title.buffer().set_text(&one);
            return;
        }
        if text.trim().is_empty() {
            // A title that was emptied is a new one: its words are read again.
            self.draft.borrow_mut().keeps_title = false;
        } else {
            self.missing.set_visible(false);
        }
        self.show_facts(app);
    }

    fn read(&self) -> Facts {
        let title = self.title.text();
        let names = self.names.borrow();
        match glib::DateTime::now_local() {
            Ok(today) if !self.draft.borrow().keeps_title => Facts::read(&title, &names.modules, &names.labels, &today),
            _ => Facts::plain(&title),
        }
    }

    /// The buttons, the line under them, and the wash, from the draft with its title read.
    fn show_facts(self: &Rc<Self>, app: &A) {
        let read = self.read();
        let shown = self.draft.borrow().with(&read);
        let buffer = self.title.buffer();
        buffer.remove_tag_by_name("wash", &buffer.start_iter(), &buffer.end_iter());
        for (from, to) in &read.words {
            buffer.apply_tag_by_name("wash", &buffer.iter_at_offset(*from as i32), &buffer.iter_at_offset(*to as i32));
        }
        let count = self.pasted.borrow().as_ref().filter(|(_, title)| *title == self.title.text()).map(|p| p.0.len());
        let says = match count {
            Some(count) => format!("You pasted {count} lines."),
            None if read.words.is_empty() => String::new(),
            None => read.says(self.draft.borrow().by_hand),
        };
        self.read.set_visible(!says.is_empty());
        self.says.set_text(&says);
        self.each.set_visible(count.is_some());
        self.each.set_label(&format!("Add {} tasks", count.unwrap_or(0)));
        self.keep.set_visible(count.is_none());

        let names = self.names.borrow();
        let row = wrap::row(6);
        let fact = |what: Pick, glyph: Option<Glyph>, set: Option<String>, unset: &str| {
            let inner = ui::hbox(6);
            glyph.inspect(|glyph| inner.append(&ui::glyph(*glyph, 14)));
            let text = set.as_deref().unwrap_or(unset);
            let label = layer::cut(text, if set.is_some() { "" } else { "dim" });
            label.set_max_width_chars(22);
            inner.append(&label);
            self.button(app, &row, what, &inner, &format!("{unset}: {}", set.as_deref().unwrap_or("None")));
        };
        if let Some(lane) = names.lanes.iter().find(|lane| lane.id == shown.lane) {
            fact(Pick::Lane, Some(ui::lane_ring(&names.lanes, lane)), Some(lane.name.clone()), "Status");
        }
        let priority = (shown.priority != Priority::NoPriority).then(|| ui::prio_title(shown.priority).to_string());
        fact(Pick::Priority, Some(Glyph::Prio(shown.priority)), priority, "Priority");
        fact(Pick::Due, Some(Glyph::Icon("calendar")), shown.due.as_deref().map(ui::due_text), "Date");
        let module = names.modules.iter().find(|module| Some(&module.id) == shown.module.as_ref());
        if !names.modules.is_empty() {
            fact(Pick::Module, Some(Glyph::Icon("layers")), module.map(|m| m.name.clone()), "Module");
        }
        let own: Vec<&TaskLabel> = names.labels.iter().filter(|label| shown.labels.contains(&label.id)).collect();
        let dot = own.first().map_or(Glyph::Icon("tag"), |label| Glyph::Dot(ui::label_color(&label.color)));
        let said = own.iter().map(|label| label.name.as_str()).collect::<Vec<_>>().join(", ");
        fact(Pick::Label, Some(dot), Some(said).filter(|said| !said.is_empty()), "Label");
        if let Some(start) = &shown.start {
            fact(Pick::Start, None, Some(format!("Starts {}", ui::due_text(start))), "Start");
        }
        if shown.kind != TaskKind::Task {
            fact(Pick::Kind, Some(Glyph::Kind(shown.kind)), Some(ui::kind_title(shown.kind).into()), "Type");
        }
        row.append(&self.more(app));
        ui::clear(&self.facts);
        self.facts.append(&row);
    }

    fn button(self: &Rc<Self>, app: &A, row: &gtk::Box, what: Pick, inner: &gtk::Box, said: &str) {
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let button = ui::button(inner, "pill", "", || {});
        button.set_widget_name(name(what));
        button.update_property(&[gtk::accessible::Property::Label(said)]);
        button.connect_clicked(move |button| {
            if let Some(me) = me.upgrade() {
                me.pick(&a, what, button);
            }
        });
        row.append(&button);
    }

    /// What is seldom changed is behind the dots until it is.
    fn more(self: &Rc<Self>, app: &A) -> gtk::Button {
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let more = ui::button(&ui::icon("dots"), "pill", "More", || {});
        more.set_widget_name("sheet-more");
        more.connect_clicked(move |button| {
            let Some(me) = me.upgrade() else { return };
            let pick = |text: &str, what: Pick| -> Item {
                let (a, me, at) = (a.clone(), Rc::downgrade(&me), button.clone());
                ui::item(text, move || {
                    let Some(me) = me.upgrade() else { return };
                    // Once the menu is gone, or it takes the list with it.
                    let (a, at) = (a.clone(), at.clone());
                    glib::timeout_add_local_once(ui::SETTLED, move || me.pick(&a, what, &at));
                })
            };
            let how = Rc::downgrade(&me);
            let (b, files) = (a.clone(), Rc::downgrade(&me));
            let items = vec![
                pick("Type…", Pick::Kind),
                pick("Start date…", Pick::Start),
                ui::item("How to test", move || {
                    let Some(me) = how.upgrade() else { return };
                    me.how_box.set_visible(true);
                    glib::timeout_add_local_once(ui::SETTLED * 2, move || {
                        me.how.grab_focus();
                    });
                }),
                ui::item("Attach a picture…", move || {
                    let (a, me) = (b.clone(), files.clone());
                    pictures::choose(&b, move |path| {
                        if let Some(me) = me.upgrade() {
                            me.add_picture(&a, path);
                        }
                    });
                }),
            ];
            let pop = ui::menu(items);
            ui::show_at(&a, &pop, button, 0, button.height() + 4, gtk::PositionType::Bottom);
        });
        more
    }

    /// A change by hand, which the title's words don't change afterwards.
    fn change(self: &Rc<Self>, app: &A, change: impl FnOnce(&mut Draft)) {
        change(&mut self.draft.borrow_mut());
        self.show_facts(app);
    }

    /// The values of a fact, each of which writes itself into the draft.
    fn source(self: &Rc<Self>, app: &A, what: Pick) -> Source {
        type Change = Box<dyn Fn(&mut Draft)>;
        let shown = self.draft.borrow().with(&self.read());
        let names = self.names.borrow();
        let set = |change: Change| {
            let (a, me) = (app.clone(), Rc::downgrade(self));
            move || {
                if let Some(me) = me.upgrade() {
                    me.change(&a, |draft| change(draft));
                }
            }
        };
        let row = |glyph: Glyph, text: &str, on: bool, change: Change| picks::row(Some(glyph), text, on, set(change));
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let day: Rc<dyn Fn(&str)> = Rc::new(move |day| {
            let day = Some(day.to_string()).filter(|day| !day.is_empty());
            let Some(me) = me.upgrade() else { return };
            me.change(&a, |draft| match what {
                Pick::Start => draft.start = day,
                _ => {
                    draft.due = day;
                    draft.by_hand.due = true;
                }
            });
        });
        let is = if what == Pick::Start { shown.start.clone() } else { shown.due.clone() };
        let rows: Vec<Row> = match what {
            Pick::Lane => names
                .lanes
                .iter()
                .map(|lane| {
                    let id = lane.id.clone();
                    let ring = ui::lane_ring(&names.lanes, lane);
                    row(ring, &lane.name, lane.id == shown.lane, Box::new(move |draft| draft.lane = id.clone()))
                })
                .collect(),
            Pick::Priority => ui::PRIOS
                .into_iter()
                .map(|one| {
                    row(
                        Glyph::Prio(one),
                        ui::prio_title(one),
                        one == shown.priority,
                        Box::new(move |draft| {
                            draft.priority = one;
                            draft.by_hand.priority = true;
                        }),
                    )
                })
                .collect(),
            Pick::Kind => ui::KINDS
                .into_iter()
                .map(|one| {
                    let on = one == shown.kind;
                    row(Glyph::Kind(one), ui::kind_title(one), on, Box::new(move |draft| draft.kind = one))
                })
                .collect(),
            Pick::Module => {
                let all = names.modules.iter().map(|module| (Some(module.id.clone()), module.name.as_str()));
                all.chain([(None, "No module")])
                    .map(|(id, name)| {
                        row(
                            Glyph::Icon("layers"),
                            name,
                            id == shown.module,
                            Box::new(move |draft| {
                                draft.module = id.clone();
                                draft.by_hand.module = true;
                            }),
                        )
                    })
                    .collect()
            }
            Pick::Label => names
                .labels
                .iter()
                .map(|label| {
                    let (id, read) = (label.id.clone(), shown.labels.clone());
                    let dot = Glyph::Dot(ui::label_color(&label.color));
                    row(
                        dot,
                        &label.name,
                        shown.labels.contains(&label.id),
                        Box::new(move |draft| {
                            // The first change by hand takes over what the title said.
                            if !draft.by_hand.labels {
                                draft.labels = read.clone();
                            }
                            draft.by_hand.labels = true;
                            match draft.labels.iter().position(|own| *own == id) {
                                Some(at) => drop(draft.labels.remove(at)),
                                None => draft.labels.push(id.clone()),
                            }
                        }),
                    )
                })
                .collect(),
            Pick::Due | Pick::Start => picks::day_rows(is.as_deref(), &day),
            Pick::Commit => Vec::new(),
        };
        let (a, me, read) = (app.clone(), Rc::downgrade(self), shown.labels.clone());
        let label = Rc::new(move |label: &str| {
            let Some(me) = me.upgrade() else { return };
            let project = me.draft.borrow().project.clone();
            me.names.replace(names_of(&a, &project));
            me.change(&a, |draft| {
                if !draft.by_hand.labels {
                    draft.labels = read.clone();
                }
                draft.by_hand.labels = true;
                draft.labels.push(label.to_string());
            });
        });
        Source { rows, day: is, set: day, label }
    }

    fn pick(self: &Rc<Self>, app: &A, what: Pick, at: &gtk::Button) {
        let me = Rc::downgrade(self);
        let then = Rc::new(move || {
            let me = me.clone();
            glib::timeout_add_local_once(ui::SETTLED * 2, move || {
                let Some(me) = me.upgrade() else { return };
                if !ui::focus_named(me.facts.upcast_ref(), name(what)) {
                    ui::focus_named(me.facts.upcast_ref(), "sheet-more");
                }
            });
        });
        picks::present(app, what, self.source(app, what), at, None, then);
    }

    fn pick_project(self: &Rc<Self>, app: &A) {
        let projects = app.st.borrow().projects.clone();
        let items = projects.into_iter().map(|project| {
            let (a, me, id) = (app.clone(), Rc::downgrade(self), project.id.clone());
            ui::item(&project.name, move || {
                if let Some(me) = me.upgrade() {
                    me.move_to(&a, &id);
                }
            })
        });
        let pop = ui::menu(items.collect());
        ui::show_at(app, &pop, &self.project, 0, self.project.height() + 4, gtk::PositionType::Bottom);
    }

    /// The draft goes to another project: the lane of the same status there, without this one's module and labels.
    fn move_to(self: &Rc<Self>, app: &A, project: &str) {
        if self.draft.borrow().project == project {
            return;
        }
        self.capture();
        let own = names_of(app, project);
        {
            let mut draft = self.draft.borrow_mut();
            let status = self.names.borrow().lanes.iter().find(|lane| lane.id == draft.lane).map(|lane| lane.status);
            let lane = own.lanes.iter().find(|lane| Some(lane.status) == status).or(own.lanes.first());
            draft.lane = lane.map(|lane| lane.id.clone()).unwrap_or_default();
            draft.project = project.to_string();
            draft.module = None;
            draft.labels.clear();
            (draft.by_hand.module, draft.by_hand.labels) = (false, false);
        }
        self.names.replace(own);
        self.fill(app);
        self.title.grab_focus();
    }

    /// Makes the task, or says why not.
    fn make(&self, app: &A, draft: &Draft) -> Option<TaskItem> {
        if draft.start.as_ref().zip(draft.due.as_ref()).is_some_and(|(start, due)| start > due) {
            app.error("The start date is after the due date.");
            return None;
        }
        let task =
            app.act(app.store.create_task(draft.lane.clone(), draft.title.clone(), app.st.borrow().new_on_top))?;
        // A prototype that has a task keeps it.
        if let Some(id) = &draft.prototype
            && app.store.prototype(id.clone()).is_ok_and(|one| one.task_id.is_none())
        {
            app.act(app.store.set_prototype_task(id.clone(), Some(task.id.clone())));
        }
        let (mut notes, mut how) = (draft.notes.clone(), draft.how.clone());
        for file in &draft.files {
            if !notes.contains(&file.name) && !how.contains(&file.name) {
                continue;
            }
            // The task's copy has a name of its own, which the text takes over.
            if let Some(name) = pictures::attach(app, &task.id, &file.path) {
                (notes, how) = (notes.replace(&file.name, &name), how.replace(&file.name, &name));
            }
        }
        let edited = TaskItem {
            notes,
            how_to_test: how,
            kind: draft.kind,
            priority: draft.priority,
            start_date: draft.start.clone(),
            due_date: draft.due.clone(),
            module_id: draft.module.clone(),
            ..task.clone()
        };
        // The task is there either way; a refused detail is shown and can be set in the panel.
        if edited != task {
            app.act(app.store.update_task_from(task.clone(), edited));
        }
        if !draft.labels.is_empty() {
            app.act(app.store.set_task_labels(task.id.clone(), draft.labels.clone()));
        }
        Some(task)
    }

    fn add(self: &Rc<Self>, app: &A) {
        self.capture();
        let shown = self.draft.borrow().with(&self.read());
        if shown.title.trim().is_empty() {
            self.missing.set_visible(true);
            self.title.grab_focus();
            return;
        }
        let Some(made) = self.make(app, &shown) else { return };
        let key = app.st.borrow().projects.iter().find(|p| p.id == made.project_id).map(|p| p.key.clone());
        let id = format!("{}-{}", key.unwrap_or_default(), made.number);
        self.next(app, shown, &format!("{id} added"));
        let a = app.clone();
        let open: Box<dyn Fn()> = Box::new(move || {
            layer::close(&a);
            a.open_task(&made);
        });
        toasts::offer(app, &format!("Task added as {id}"), Some(("Open", open)));
    }

    /// A task of each pasted line, in their order.
    fn add_each(self: &Rc<Self>, app: &A) {
        self.capture();
        let Some((titles, _)) = self.pasted.take() else { return };
        let shown = self.draft.borrow().with(&Facts::default());
        let made = titles
            .iter()
            .take_while(|title| self.make(app, &Draft { title: title.to_string(), ..shown.clone() }).is_some());
        let says = format!("{} added", crate::history::counted(made.count() as i64, "task"));
        self.next(app, shown, &says);
        toasts::show(app, &says, None);
    }

    /// After adding: with Add another on, the texts clear and the facts stay; else the window closes.
    fn next(self: &Rc<Self>, app: &A, facts: Draft, says: &str) {
        let (title, notes, how) = Default::default();
        self.draft.replace(Draft {
            title,
            notes,
            how,
            files: Vec::new(),
            prototype: None,
            kept_at: None,
            keeps_title: false,
            ..facts
        });
        self.fill(app);
        if !self.another.is_active() {
            layer::close(app);
            return;
        }
        self.aside.append(&ui::glyph(Glyph::Icon("check"), 14));
        self.aside.append(&ui::lbl(says, "dim small"));
        self.title.grab_focus();
    }

    /// Puts it in one of its drawn states, for a picture (`tools/snap.sh`).
    pub fn test_state(self: &Rc<Self>, app: &A, state: &str) {
        self.title.buffer().set_text("Write a post about the move to Rust !high tomorrow #Board");
        match state {
            "new-task-date" => {
                let at = ui::find_named(self.facts.upcast_ref(), name(Pick::Due)).and_downcast::<gtk::Button>();
                at.inspect(|at| self.pick(app, Pick::Due, at));
            }
            "new-task-another" => {
                self.another.set_active(true);
                self.add(app);
            }
            "new-task-empty" => {
                self.title.buffer().set_text("");
                self.add(app);
            }
            _ => {}
        }
    }
}

fn name(what: Pick) -> &'static str {
    match what {
        Pick::Lane => "sheet-status",
        Pick::Priority => "sheet-priority",
        Pick::Due => "sheet-due",
        Pick::Module => "sheet-module",
        Pick::Label => "sheet-labels",
        Pick::Start => "sheet-start",
        _ => "sheet-type",
    }
}

fn scroll(child: &impl IsA<gtk::Widget>, least: i32, most: i32) -> gtk::ScrolledWindow {
    gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .min_content_height(least)
        .max_content_height(most)
        .propagate_natural_height(true)
        .child(child)
        .build()
}
