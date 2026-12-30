//! The viewer of a prototype, over the design page it was opened from. From the top: the bar (back, name,
//! version, state, Approve, Hand off), a line when there is something to say, then the stage under its own
//! bar (Preview or Code, width, option, Comment, Reload) with Comments and Adjust at its right. The page
//! runs in the one web view (`webview.rs`), made as the first prototype opens and closed a minute after the
//! viewer was left. The rules of Adjust and of the widths are in `tweaks.rs`.
//!
//! The viewer is built once and kept (`App.prototype`); each of its parts is made again only when it would
//! show something else (`remake`), so an open menu and the keyboard stay.

use std::cell::{Cell, OnceCell, RefCell};
use std::collections::{BTreeSet, HashMap, HashSet};
use std::path::Path;
use std::rc::{Rc, Weak};
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib, pango};
use gtk4 as gtk;
use serde_json::{Map, Value, json};
use tavlane_core::{Prototype, PrototypeComment, PrototypeVersion, TaskStatus, VersionChange};

use crate::design::{self, act, pick, under};
use crate::tweaks::{self, Fit, Knob, WIDTHS};
use crate::ui::{self, Glyph};
use crate::webview::{Event, Picked, Said, Web};
use crate::{
    A, State, board, diagram, handoff, history, layer, markdown, motion, new_task, picks, syntax, toasts, wrap,
};

/// Narrower than this, Comments and Adjust start folded.
const WIDE: i32 = 900;
const MISSING: &str = "Prototypes run in WebKitGTK, which is not on this computer. Install it (libwebkitgtk-6.0-4 on Debian and Ubuntu, webkitgtk6.0 on Fedora, webkitgtk-6.0 on Arch) and start Tavlane again.";

#[derive(Default)]
struct Now {
    record: Option<Prototype>,
    versions: Vec<PrototypeVersion>,
    comments: Vec<PrototypeComment>,
    /// The version and the option on screen.
    version: i64,
    variant: String,
    /// The newest version when the user chose the one on screen: an older one is then looked at on purpose.
    newest: i64,
    /// The version that was on screen when a newer one came, and the newer one.
    compare: Option<(i64, i64)>,
    code: bool,
    file: Option<String>,
    width: usize,
    /// Comments and Adjust show; none until the user says, and then a wide window shows them.
    side: Option<bool>,
    adjusting: bool,
    commenting: bool,
    /// The element the comment being written is about; none is the whole prototype.
    picked: Option<Picked>,
    gone: HashSet<i64>,
    resolved: bool,
    asked: bool,
    loaded: bool,
    /// The first screen of this open has been there: its picture isn't needed any more.
    seen: bool,
    problem: Option<String>,
    refused: usize,
    first_refused: String,
    errors: Vec<String>,
    knobs: Vec<Knob>,
    /// What Adjust is at while it is being moved, and the prototype that is of.
    values: Option<(String, Map<String, Value>)>,
}

impl Now {
    fn options(&self) -> Vec<String> {
        let of = |version: &&PrototypeVersion| version.number == self.version;
        let mut all: Vec<String> = self.versions.iter().filter(of).map(|version| version.variant.clone()).collect();
        all.sort();
        all
    }

    fn saved(&self) -> Map<String, Value> {
        let saved = || self.record.as_ref().and_then(|record| record.tweaks.as_object().cloned());
        self.values.as_ref().map(|(_, values)| values.clone()).or_else(saved).unwrap_or_default()
    }

    fn next_comment(&self) -> i64 {
        self.comments.iter().map(|comment| comment.number).max().unwrap_or(0) + 1
    }
}

pub struct Viewer {
    app: A,
    root: gtk::Box,
    bar: gtk::Box,
    notice: gtk::Box,
    tools: gtk::Box,
    /// Knows how large the stage is.
    room: gtk::DrawingArea,
    /// The ground that glides to a new width, and the page on it, which is there at once.
    ground: gtk::Box,
    front: gtk::Overlay,
    shot: gtk::Picture,
    no_shot: gtk::Label,
    size: gtk::Label,
    code: gtk::Box,
    side: gtk::Box,
    tabs: gtk::Box,
    talk: gtk::Box,
    open: gtk::Box,
    about: gtk::Box,
    field: gtk::TextView,
    hint: gtk::Label,
    done: gtk::Box,
    ask: gtk::Box,
    adjust: gtk::Box,
    web: RefCell<Option<Rc<Web>>>,
    now: RefCell<Now>,
    stamps: RefCell<HashMap<&'static str, String>>,
    /// Turns of what waits for a rest: a page that was left, a knob, errors, a load, the word Copied.
    turns: RefCell<HashMap<&'static str, u32>>,
    pushing: Cell<bool>,
    own: OnceCell<Weak<Viewer>>,
}

pub fn viewer(app: &A) -> Option<Rc<Viewer>> {
    app.prototype.borrow().clone()
}

/// The id people see of the prototype that is open.
pub fn open_id(app: &A) -> Option<String> {
    let id = app.st.borrow().prototype.clone()?;
    let one = app.store.prototype(id).ok()?;
    app.project().map(|project| format!("{}-P{}", project.key, one.number))
}

/// Opens the viewer for a prototype of the open project, by its id in the store.
pub fn open(app: &A, id: &str) {
    if let Some(viewer) = viewer(app) {
        viewer.save_tweaks();
        // From its first screen, also when it is the one that is open.
        viewer.now.borrow_mut().record = None;
    }
    {
        let mut s = app.st.borrow_mut();
        s.view = crate::View::Design;
        s.over = None;
        s.selected = None;
        s.full = false;
        s.prototype = Some(id.to_string());
    }
    app.refresh();
}

/// Back to the design page, which is as it was left.
pub fn close(app: &A) {
    app.save_texts();
    app.st.borrow_mut().prototype = None;
    app.refresh();
    let a = app.clone();
    glib::timeout_add_local_once(ui::SETTLED, move || {
        design::sheet(&a).inspect(|sheet| sheet.focus());
    });
}

/// Puts the viewer into the page.
pub fn build(app: &A, page: &gtk::Box) {
    let viewer = viewer(app).unwrap_or_else(|| {
        let made = Viewer::new(app);
        app.prototype.replace(Some(made.clone()));
        made
    });
    viewer.turn("left");
    page.append(&viewer.root);
    let own = Rc::downgrade(&viewer);
    glib::timeout_add_local_once(ui::SETTLED, move || {
        own.upgrade().inspect(|own| own.focus("prototype-comment-mode"));
    });
}

/// Takes the viewer out of the page that is about to go. A minute later its web view closes.
pub fn leave(app: &A) {
    let Some(viewer) = viewer(app) else { return };
    let Some(parent) = viewer.root.parent().and_downcast::<gtk::Box>() else { return };
    app.let_go(&viewer.root);
    parent.remove(&viewer.root);
    viewer.now.borrow_mut().record = None;
    viewer.after("left", Duration::from_secs(60), |own| {
        own.front.set_child(gtk::Widget::NONE);
        own.web.replace(None);
    });
}

pub fn fill(app: &A) {
    if let Some(viewer) = viewer(app) {
        viewer.fill();
    }
}

pub fn save(app: &A) {
    if let Some(viewer) = viewer(app) {
        viewer.save_tweaks();
    }
}

pub fn reload(app: &A) {
    if let Some(viewer) = viewer(app) {
        viewer.load();
    }
}

pub fn toggle_side(app: &A) {
    if let Some(viewer) = viewer(app) {
        let on = viewer.side_shown();
        viewer.now.borrow_mut().side = Some(!on);
        viewer.draw();
    }
}

/// One of a few side by side: what it shows, its tip, whether it is the one, and what a press does.
type Segment = (gtk::Widget, String, bool, Box<dyn Fn()>);

fn segments(name: &str, all: Vec<Segment>) -> gtk::Box {
    let row = ui::hbox(2);
    row.add_css_class("ob-tabs");
    row.set_valign(gtk::Align::Center);
    for (at, (child, tip, on, run)) in all.into_iter().enumerate() {
        let button = ui::button(&child, if on { "on" } else { "" }, &tip, run);
        button.set_widget_name(&format!("{name}-{at}"));
        row.append(&button);
    }
    row
}

fn with_icon(icon: &'static str, text: &str) -> gtk::Box {
    let row = ui::hbox(6);
    row.append(&ui::icon(icon));
    row.append(&ui::lbl(text, ""));
    row
}

fn who(actor: &str) -> &str {
    if actor.is_empty() { "You" } else { actor }
}

fn state_title(state: &str) -> &'static str {
    match state {
        "review" => "In review",
        "approved" => "Approved",
        _ => "Draft",
    }
}

fn messages(record: &Prototype) -> Vec<String> {
    let all = record.errors["messages"].as_array().into_iter().flatten();
    all.filter_map(Value::as_str).map(str::to_string).collect()
}

fn size_text(bytes: u64) -> String {
    match bytes {
        ..1024 => format!("{bytes} B"),
        1024..1_048_576 => format!("{} KB", (bytes as f64 / 102.4).round() / 10.0),
        _ => format!("{} MB", (bytes as f64 / 104_857.6).round() / 10.0),
    }
}

/// The mark a comment has in the page too: round, with one sharp corner.
fn number_mark(number: i64, open: bool) -> gtk::Label {
    let mark = ui::lbl(&number.to_string(), if open { "pin" } else { "pin-done" });
    mark.set_xalign(0.5);
    mark.set_valign(gtk::Align::Start);
    mark
}

fn copy_all(from: &Path, to: &Path) -> std::io::Result<()> {
    std::fs::create_dir_all(to)?;
    for entry in std::fs::read_dir(from)? {
        let entry = entry?;
        let there = to.join(entry.file_name());
        if entry.file_type()?.is_dir() {
            copy_all(&entry.path(), &there)?
        } else {
            std::fs::copy(entry.path(), there)?;
        }
    }
    Ok(())
}

impl Viewer {
    fn new(app: &A) -> Rc<Viewer> {
        let bar = ui::hbox(4);
        bar.add_css_class("ob-page-head");
        let notice = gtk::Box::builder().spacing(8).accessible_role(gtk::AccessibleRole::Status).build();
        notice.add_css_class("ob-proto-notice");
        notice.set_visible(false);
        let tools = ui::hbox(10);
        tools.add_css_class("ob-proto-tools");

        let room = gtk::DrawingArea::new();
        room.set_hexpand(true);
        room.set_vexpand(true);
        let stage = gtk::Overlay::new();
        stage.set_child(Some(&room));
        let ground = ui::hbox(0);
        ground.add_css_class("ob-proto-ground");
        let front = gtk::Overlay::new();
        front.add_css_class("ob-proto-front");
        front.set_overflow(gtk::Overflow::Hidden);
        let shot = gtk::Picture::new();
        shot.set_content_fit(gtk::ContentFit::Fill);
        shot.set_valign(gtk::Align::Start);
        shot.set_can_target(false);
        let no_shot = ui::lbl("There is no picture of this prototype yet", "faint");
        no_shot.set_halign(gtk::Align::Center);
        no_shot.set_valign(gtk::Align::Center);
        front.add_overlay(&shot);
        front.add_overlay(&no_shot);
        for part in [ground.upcast_ref::<gtk::Widget>(), front.upcast_ref()] {
            part.set_halign(gtk::Align::Start);
            part.set_valign(gtk::Align::Start);
            stage.add_overlay(part);
        }
        let code = ui::hbox(0);
        code.add_css_class("ob-proto-code");
        code.set_overflow(gtk::Overflow::Hidden);
        stage.add_overlay(&code);
        let left = ui::vbox(0);
        left.add_css_class("ob-proto-stage");
        left.append(&tools);
        left.append(&stage);

        // Comments and Adjust.
        let side = ui::vbox(8);
        side.add_css_class("ob-design-side");
        side.set_size_request(300, -1);
        side.set_hexpand(false);
        let tabs = ui::hbox(2);
        side.append(&tabs);
        let field = gtk::TextView::new();
        field.add_css_class("ob-notes");
        field.add_css_class("ob-comment");
        field.set_wrap_mode(gtk::WrapMode::WordChar);
        field.set_accepts_tab(false);
        field.set_widget_name("prototype-comment-text");
        field.update_property(&[gtk::accessible::Property::Label("New comment")]);
        let hint = layer::cut("", "faint");
        hint.set_halign(gtk::Align::Start);
        hint.set_valign(gtk::Align::Start);
        hint.set_margin_start(11);
        hint.set_margin_top(9);
        hint.set_can_target(false);
        let over = gtk::Overlay::new();
        over.set_child(Some(&field));
        over.add_overlay(&hint);
        let a = app.clone();
        let add = ui::text_button("Add comment", "pill", move || {
            viewer(&a).inspect(|own| own.add_comment());
        });
        add.set_halign(gtk::Align::End);
        add.set_visible(false);
        let (shown, button) = (hint.clone(), add.clone());
        field.buffer().connect_changed(move |buffer| {
            shown.set_visible(buffer.char_count() == 0);
            button.set_visible(buffer.char_count() > 0);
        });
        let (open, about, done) = (ui::vbox(2), ui::hbox(8), ui::vbox(2));
        let column = ui::vbox(8);
        for part in [open.upcast_ref::<gtk::Widget>(), about.upcast_ref(), over.upcast_ref(), add.upcast_ref()] {
            column.append(part);
        }
        column.append(&done);
        let scroller =
            gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).vexpand(true).child(&column);
        let talk = ui::vbox(8);
        talk.append(&scroller.build());
        let ask = ui::hbox(0);
        talk.append(&ask);
        side.append(&talk);
        let adjust = ui::vbox(8);
        side.append(&adjust);

        let body = ui::hbox(0);
        body.append(&left);
        body.append(&side);
        body.set_vexpand(true);
        let root = ui::vbox(0);
        root.set_vexpand(true);
        root.set_widget_name("prototype-viewer");
        root.append(&bar);
        root.append(&notice);
        root.append(&body);

        let own = Rc::new(Viewer {
            app: app.clone(),
            root,
            bar,
            notice,
            tools,
            room,
            ground,
            front,
            shot,
            no_shot,
            size: ui::lbl("", "dim small"),
            code,
            side,
            tabs,
            talk,
            open,
            about,
            field,
            hint,
            done,
            ask,
            adjust,
            web: RefCell::default(),
            now: RefCell::default(),
            stamps: RefCell::default(),
            turns: RefCell::default(),
            pushing: Cell::default(),
            own: OnceCell::new(),
        });
        let _ = own.own.set(Rc::downgrade(&own));

        // Not in the call that tells the size: a part can't ask for another one there.
        let run = own.calls(|own| own.draw());
        let run = Rc::new(run);
        own.room.connect_resize(move |_, _, _| {
            let run = run.clone();
            glib::idle_add_local_once(move || run());
        });
        let keys = gtk::EventControllerKey::new();
        let weak = Rc::downgrade(&own);
        keys.connect_key_pressed(move |_, key, _, mods| {
            let Some(own) = weak.upgrade() else { return glib::Propagation::Proceed };
            let typing = gtk::prelude::RootExt::focus(&own.app.win)
                .is_some_and(|w| w.is::<gtk::TextView>() || w.is::<gtk::Text>());
            let held = gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::ALT_MASK | gdk::ModifierType::SHIFT_MASK;
            if key != gdk::Key::c || typing || mods.intersects(held) || own.page_has_keyboard() {
                return glib::Propagation::Proceed;
            }
            let on = own.now.borrow().commenting;
            own.comment(!on);
            glib::Propagation::Stop
        });
        own.root.add_controller(keys);
        let keys = gtk::EventControllerKey::new();
        keys.set_propagation_phase(gtk::PropagationPhase::Capture);
        let weak = Rc::downgrade(&own);
        keys.connect_key_pressed(move |_, key, _, mods| {
            let Some(own) = weak.upgrade() else { return glib::Propagation::Proceed };
            match key {
                gdk::Key::Return | gdk::Key::KP_Enter if !mods.contains(gdk::ModifierType::SHIFT_MASK) => {
                    own.add_comment()
                }
                // The pin goes first; what was typed stays, about the whole prototype.
                gdk::Key::Escape if own.now.borrow().picked.is_some() => own.unpin(),
                gdk::Key::Escape => own.focus("prototype-comment-mode"),
                _ => return glib::Propagation::Proceed,
            }
            glib::Propagation::Stop
        });
        own.field.add_controller(keys);
        own
    }

    /// A press that does something with the viewer.
    fn calls(&self, run: impl Fn(&Viewer) + 'static) -> impl Fn() + 'static {
        let own = self.own.get().cloned().unwrap_or_default();
        move || {
            own.upgrade().inspect(|own| run(own));
        }
    }

    fn press(&self, run: impl Fn(&Viewer) + 'static) -> Box<dyn Fn()> {
        Box::new(self.calls(run))
    }

    fn turn(&self, name: &'static str) -> u32 {
        let mut turns = self.turns.borrow_mut();
        let turn = turns.entry(name).or_default();
        *turn += 1;
        *turn
    }

    /// Runs something after a rest: another call with this name starts the rest again.
    fn after(&self, name: &'static str, rest: Duration, run: impl Fn(&Viewer) + 'static) {
        let turn = self.turn(name);
        let run = self.calls(move |own| {
            let now = own.turns.borrow().get(name).copied();
            if now == Some(turn) {
                run(own);
            }
        });
        glib::timeout_add_local_once(rest, run);
    }

    fn focus(&self, name: &str) {
        ui::focus_named(self.root.upcast_ref(), name);
    }

    fn page_has_keyboard(&self) -> bool {
        let focus = gtk::prelude::RootExt::focus(&self.app.win);
        self.web.borrow().as_ref().is_some_and(|web| focus.as_ref() == Some(&web.view))
    }

    fn record(&self) -> Option<Prototype> {
        self.now.borrow().record.clone()
    }

    /// The id people see.
    fn name_of(&self, record: &Prototype) -> String {
        format!("{}-P{}", self.app.project().map_or(String::new(), |project| project.key), record.number)
    }

    fn folder(&self) -> Option<String> {
        let (id, version, variant) = {
            let now = self.now.borrow();
            (now.record.as_ref()?.id.clone(), now.version, now.variant.clone())
        };
        self.app
            .store
            .prototype_folder(id, Some(version), Some(variant))
            .map_err(|why| self.app.error(&why.to_string()))
            .ok()
    }

    /// Does something to the prototype, and draws what came of it.
    fn change<T>(
        &self,
        run: impl FnOnce(&tavlane_core::ProjectStore, String) -> Result<T, tavlane_core::CoreError>,
    ) -> Option<T> {
        let id = self.now.borrow().record.as_ref()?.id.clone();
        self.app.act(run(&self.app.store, id))
    }

    // What the store has

    fn fill(&self) {
        let Some(id) = self.app.st.borrow().prototype.clone() else { return };
        let store = &self.app.store;
        let Ok(record) = store.prototype(id.clone()) else { return };
        let fresh = {
            let mut now = self.now.borrow_mut();
            let before = now.record.replace(record.clone());
            now.versions = store.prototype_versions(id.clone()).unwrap_or_default();
            now.comments = store.prototype_comments(id.clone()).unwrap_or_default();
            // The version on screen was taken back, or another prototype opened.
            before.is_none_or(|before| before.id != id) || now.version > record.version
        };
        if fresh {
            {
                let mut now = self.now.borrow_mut();
                (now.code, now.file, now.compare, now.commenting) = (false, None, None, false);
                (now.picked, now.asked, now.seen) = (None, false, false);
            }
            self.field.buffer().set_text("");
            let picture = gdk::Texture::from_filename(diagram::picture_file(&record.id)).ok();
            self.shot.set_paintable(picture.as_ref());
            self.show_newest();
        }
        self.draw();
    }

    fn show_newest(&self) {
        let Some(record) = self.record() else { return };
        {
            let mut now = self.now.borrow_mut();
            now.version = record.version;
            now.variant = if record.variant.is_empty() { "A".into() } else { record.variant };
            (now.newest, now.file) = (record.version, None);
        }
        self.load();
    }

    /// Any version there is, in the option on screen when it has that.
    fn show_version(&self, version: i64) {
        {
            let mut now = self.now.borrow_mut();
            now.version = version;
            if !now.options().contains(&now.variant) {
                now.variant = "A".into();
            }
            now.newest = now.record.as_ref().map_or(version, |record| record.version);
            now.file = None;
        }
        self.load();
    }

    fn show_option(&self, option: &str) {
        self.now.borrow_mut().variant = option.to_string();
        self.load();
    }

    /// Sends the web view to the version on screen, from its first page. The first time, it is made.
    fn load(&self) {
        let Some(record) = self.record() else { return };
        self.save_tweaks();
        self.turn("errors");
        self.turn("picture");
        let folder = self.folder();
        {
            let mut now = self.now.borrow_mut();
            (now.loaded, now.problem, now.refused, now.errors) = (false, None, 0, Vec::new());
            now.gone.clear();
            let read =
                folder.as_ref().and_then(|folder| std::fs::read_to_string(Path::new(folder).join("tweaks.json")).ok());
            now.knobs = tweaks::read(&read.unwrap_or_default());
        }
        let Some(folder) = folder else { return self.draw() };
        if self.web.borrow().is_none() {
            let own = self.own.get().cloned().unwrap_or_default();
            let made = Web::new(move |event| {
                own.upgrade().inspect(|own| own.happened(event));
            });
            if let Some(web) = &made {
                web.view.update_property(&[gtk::accessible::Property::Label("Prototype")]);
                self.front.set_child(Some(&web.view));
            }
            self.web.replace(made);
        }
        let web = self.web.borrow().clone();
        match web {
            Some(web) => web.load(&record.id, &folder),
            None => self.now.borrow_mut().problem = Some(MISSING.into()),
        }
        self.draw();
    }

    fn happened(&self, event: Event) {
        match event {
            Event::Loaded => {
                let first = {
                    let mut now = self.now.borrow_mut();
                    now.loaded = now.problem.is_none();
                    !std::mem::replace(&mut now.seen, true)
                };
                // A new document starts out of comment mode, without pins, and at the file's own values.
                self.stamps.borrow_mut().remove("pins");
                self.send_pins();
                self.send_mode();
                self.send_values();
                self.settle_errors();
                if first {
                    self.after("picture", Duration::from_millis(700), |own| own.take_picture());
                }
            }
            Event::Failed(why) => {
                let mut now = self.now.borrow_mut();
                (now.loaded, now.problem) = (false, Some(why));
            }
            Event::Refused(what) => {
                let mut now = self.now.borrow_mut();
                now.refused += 1;
                if now.refused == 1 {
                    now.first_refused = what;
                }
            }
            Event::Said(said) => return self.said(said),
        }
        self.draw();
    }

    fn said(&self, said: Said) {
        match said {
            Said::Escape => {
                self.comment(false);
                self.focus("prototype-comment-mode");
            }
            Said::Comment => self.comment(true),
            Said::Refused(what) => self.happened(Event::Refused(what)),
            Said::Error(what) => {
                {
                    let mut now = self.now.borrow_mut();
                    // The core keeps 20; the same message twice says nothing more.
                    if now.errors.len() >= 20 || now.errors.contains(&what) {
                        return;
                    }
                    now.errors.push(what);
                }
                self.settle_errors();
            }
            Said::Picked(picked) => {
                {
                    let mut now = self.now.borrow_mut();
                    // A page can't open the comment by itself.
                    if !std::mem::take(&mut now.commenting) {
                        return;
                    }
                    (now.picked, now.side, now.adjusting) = (Some(picked), Some(true), false);
                }
                self.send_mode();
                self.draw();
                self.field.grab_focus();
            }
            Said::Hover(number) => {
                let mut child = self.open.first_child();
                while let Some(line) = child {
                    let on = number > 0 && line.widget_name() == format!("prototype-comment-{number}");
                    if on {
                        line.add_css_class("ob-over-row")
                    } else {
                        line.remove_css_class("ob-over-row")
                    }
                    child = line.next_sibling();
                }
            }
            Said::Gone(numbers) => {
                self.now.borrow_mut().gone = numbers.into_iter().collect();
                self.draw();
            }
        }
    }

    /// Kept beside the prototype for agents a moment after the last one, when they differ from the last run's.
    fn settle_errors(&self) {
        self.after("errors", Duration::from_millis(600), |own| {
            let (errors, version, variant) = {
                let now = own.now.borrow();
                let Some(record) = now.record.as_ref().filter(|_| now.loaded) else { return };
                if messages(record) == now.errors {
                    return;
                }
                (now.errors.clone(), now.version, now.variant.clone())
            };
            own.change(|store, id| store.set_prototype_errors(id, version, variant, errors));
        });
    }

    /// Keeps a picture of what the newest version opens with, for its frame on a design page.
    fn take_picture(&self) {
        let id = {
            let now = self.now.borrow();
            let Some(record) = &now.record else { return };
            let picked = if record.variant.is_empty() { "A" } else { &record.variant };
            let fits = now.version == record.version && now.variant == picked && now.width == 0 && !now.code;
            // The pins of comments are not the page's.
            if !fits || !now.loaded || now.commenting || !self.root.is_mapped() {
                return;
            }
            record.id.clone()
        };
        let Some(web) = self.web.borrow().clone() else { return };
        let app = self.app.clone();
        web.picture(move |picture| {
            let file = diagram::picture_file(&id);
            glib::spawn_future_local(async move {
                let to = file.clone();
                let written = gio::spawn_blocking(move || {
                    let part = to.with_extension("part");
                    let _ = to.parent().map(std::fs::create_dir_all);
                    picture.save_to_png(&part).is_ok() && std::fs::rename(&part, &to).is_ok()
                });
                if written.await.unwrap_or(false) {
                    design::sheet(&app).inspect(|sheet| sheet.forget_picture(&id));
                }
            });
        });
    }

    // What the page is told

    fn tell(&self, message: Value) {
        if self.now.borrow().loaded {
            self.web.borrow().as_ref().inspect(|web| web.tell(&message));
        }
    }

    fn send_mode(&self) {
        let on = self.now.borrow().commenting;
        self.tell(json!({ "kind": "mode", "comment": on }));
    }

    fn send_values(&self) {
        let values = {
            let now = self.now.borrow();
            tweaks::variables(&now.knobs, &now.saved())
        };
        self.tell(json!({ "kind": "tweaks", "values": values }));
    }

    /// The pins of the open comments, and of the one being written. The page draws them, so they scroll with it.
    fn send_pins(&self) {
        let message = {
            let now = self.now.borrow();
            if !now.loaded {
                return;
            }
            let open = now.comments.iter().filter(|one| one.state == "open" && !one.selector.is_empty());
            let mut pins: Vec<Value> = open
                .map(|one| json!({ "number": one.number, "selector": one.selector, "place": one.place, "drop": false }))
                .collect();
            if let Some(picked) = &now.picked {
                pins.push(json!({ "number": now.next_comment(), "selector": picked.selector, "place": picked.place, "drop": true }));
            }
            json!({ "kind": "pins", "tint": self.app.accent().css(), "ink": ui::color("page").css(),
                "scale": self.fit().map_or(1.0, |fit| fit.scale), "motion": motion::enabled(), "pins": pins })
        };
        if self.stamp("pins", message.to_string()) {
            self.tell(message);
        }
    }

    // Drawing

    /// Notes what a part shows now; false when it shows that already.
    fn stamp(&self, part: &'static str, stamp: String) -> bool {
        self.stamps.borrow_mut().insert(part, stamp.clone()) != Some(stamp)
    }

    /// Empties a part that would show something else. What it is filled with gets the keyboard back by its
    /// name, with what is returned.
    fn remake(&self, part: &'static str, holder: &gtk::Box, stamp: String) -> Option<String> {
        let stamp = format!("{}{}{stamp}", self.app.dark(), self.app.accent().css());
        if !self.stamp(part, stamp) {
            return None;
        }
        let focus = gtk::prelude::RootExt::focus(&self.app.win).filter(|widget| widget.is_ancestor(holder));
        self.app.let_go(holder);
        ui::clear(holder);
        Some(focus.map_or(String::new(), |widget| widget.widget_name().to_string()))
    }

    fn give_back(&self, name: String) {
        if !name.is_empty() {
            self.focus(&name);
        }
    }

    fn side_shown(&self) -> bool {
        let width = self.root.width();
        self.now.borrow().side.unwrap_or(width == 0 || width >= WIDE)
    }

    fn draw(&self) {
        let Some(record) = self.record() else { return };
        self.draw_bar(&record);
        self.draw_tools(&record);
        self.draw_notice(&record);
        let (code, missing, seen) = {
            let now = self.now.borrow();
            (now.code, self.web.borrow().is_none(), now.seen)
        };
        self.ground.set_visible(!code);
        self.front.set_visible(!code);
        self.code.set_visible(code);
        let picture = self.shot.paintable().is_some();
        self.shot.set_visible(picture && (missing || !seen));
        self.no_shot.set_visible(!picture && missing);
        if code {
            self.draw_code(&record);
        }
        self.place(false);
        self.send_pins();
        let shown = self.side_shown();
        if !shown {
            self.app.let_go(&self.side);
        }
        self.side.set_visible(shown);
        if shown {
            self.draw_side(&record);
        }
    }

    fn fit(&self) -> Option<Fit> {
        let room = self.room.width() - 32;
        (room > 40).then(|| Fit::of(self.now.borrow().width, f64::from(room)))
    }

    /// Puts the page on the stage, 16 px from its edges. The page gets its size at once and is laid out
    /// once; with `glide` the ground under it goes there in 240 ms.
    fn place(&self, glide: bool) {
        let (Some(fit), high) = (self.fit(), self.room.height() - 20) else { return };
        if high < 40 {
            return;
        }
        let room = self.room.width() - 32;
        let wide = (fit.width * fit.scale).round() as i32;
        self.size.set_text(&fit.says());
        let put = move |part: &gtk::Widget, wide: i32| {
            part.set_margin_start(16 + (room - wide) / 2);
            part.set_margin_top(4);
            part.set_size_request(wide, high);
        };
        let before = self.ground.width();
        put(self.front.upcast_ref(), wide);
        self.web.borrow().as_ref().inspect(|web| web.scale(fit.scale));
        if !glide || before == 0 {
            put(self.ground.upcast_ref(), wide);
            return;
        }
        let (ground, front) = (self.ground.clone(), self.front.clone());
        motion::run(&self.ground, 240, move |left| {
            put(ground.upcast_ref(), wide + (f64::from(before - wide) * left) as i32);
            front.set_opacity(1.0 - left);
            true
        });
    }

    fn draw_bar(&self, record: &Prototype) {
        let (version, variant, several) = {
            let now = self.now.borrow();
            (now.version, now.variant.clone(), record.variants.len() > 1)
        };
        let task = record.task_id.as_ref().and_then(|id| self.app.task(id));
        let narrow = (1..700).contains(&self.root.width());
        let errors = messages(record);
        let stamp = format!(
            "{}{}{}{version}{variant}{several}{errors:?}{narrow}{:?}",
            record.id,
            record.name,
            record.state,
            task.as_ref().map(|t| (t.number, &t.title))
        );
        let Some(focus) = self.remake("bar", &self.bar, stamp) else { return };
        let bar = &self.bar;
        let a = self.app.clone();
        let back = ui::button(&with_icon("back", "Design"), "bare", "Back to the page", move || close(&a));
        back.set_widget_name("prototype-back");
        bar.append(&back);
        let name = layer::cut(&record.name, "strong");
        name.set_tooltip_text(Some(&format!("{} {}", self.name_of(record), record.name)));
        name.set_margin_start(6);
        bar.append(&name);

        let inside = ui::hbox(5);
        inside.append(&ui::lbl(&format!("Version {version}"), ""));
        inside.append(&ui::glyph(Glyph::Icon("chevron-down"), 12));
        let button =
            ui::button(&inside, "bare", "Versions: the last 20 are kept", self.calls(|own| own.versions_menu()));
        button.set_widget_name("prototype-version");
        bar.append(&button);

        let inside = ui::hbox(6);
        let dot = ui::hbox(0);
        dot.add_css_class("ob-state-dot");
        dot.set_valign(gtk::Align::Center);
        inside.append(&dot);
        inside.append(&ui::lbl(state_title(&record.state), "small strong13"));
        let tip = "State. Only you approve a prototype; agents can't.";
        let button = ui::button(&inside, "bare", tip, self.calls(|own| own.state_menu()));
        button.add_css_class(&format!("ob-state-{}", record.state));
        button.set_widget_name("prototype-state");
        bar.append(&button);

        if !errors.is_empty() {
            let says = history::counted(errors.len() as i64, "problem");
            let label = ui::lbl(&says, "small late");
            let run = self.calls(move |own| own.show_errors(&errors));
            let button = ui::button(&label, "bare", "Problems in the page's last run", run);
            button.set_widget_name("prototype-errors");
            bar.append(&button);
        }
        if let Some(task) = task.filter(|_| !narrow) {
            let (a, own) = (self.app.clone(), task.clone());
            let button = ui::text_button(&board::name(&self.app, &task.id), "bare", move || a.open_task(&own));
            button.set_tooltip_text(Some(&task.title));
            bar.append(&button);
        }
        bar.append(&ui::spacer());

        let more = ui::button(&ui::icon("dots"), "bare", "More", self.calls(|own| own.more_menu()));
        more.set_widget_name("prototype-more");
        bar.append(&more);
        let approve = if record.state == "approved" {
            let button = ui::text_button("Reopen", "pill", self.calls(|own| own.set_state("review")));
            button.set_tooltip_text(Some("Back to In review"));
            button
        } else {
            let option = if several { format!(" {variant}") } else { String::new() };
            let button = ui::text_button(&format!("Approve{option}"), "pill", self.calls(|own| own.approve()));
            button.set_tooltip_text(Some("Only you can approve a prototype"));
            button
        };
        approve.set_widget_name("prototype-variant-pick");
        bar.append(&approve);
        let (a, id) = (self.app.clone(), self.name_of(record));
        let run = move || handoff::show_for(&a, &id, None, None);
        let hand = ui::button(&with_icon("hand-off", "Hand off"), "pill primary", "Hand off (Ctrl Shift H)", run);
        hand.set_widget_name("handoff-button");
        hand.set_margin_start(6);
        bar.append(&hand);
        self.give_back(focus);
    }

    fn draw_tools(&self, record: &Prototype) {
        let side = self.side_shown();
        // Words go first, then the widths: a stage this narrow shows every width the same.
        let tier = match self.room.width() {
            0 | 640.. => 0,
            420.. => 1,
            _ => 2,
        };
        let stamp = {
            let now = self.now.borrow();
            let options = now.options();
            format!(
                "{}{}{:?}{}{}{side}{}{tier}",
                now.code, now.width, options, now.variant, now.commenting, record.open_comments
            )
        };
        let Some(focus) = self.remake("tools", &self.tools, stamp) else { return };
        let now = self.now.borrow();
        let tools = &self.tools;
        let modes = [("Preview", false, "The running page"), ("Code", true, "Its files")].map(|(name, code, tip)| {
            let run = self.press(move |own| {
                own.now.borrow_mut().code = code;
                if code {
                    // There is nothing to point at.
                    own.comment(false);
                }
                own.draw();
            });
            (ui::lbl(name, "").upcast(), tip.to_string(), now.code == code, run)
        });
        tools.append(&segments("prototype-mode", modes.into()));
        tools.append(&ui::spacer());
        if !now.code {
            if tier < 2 {
                let widths = WIDTHS.iter().enumerate().map(|(at, (name, icon, _))| {
                    let run = self.press(move |own| {
                        own.now.borrow_mut().width = at;
                        own.place(true);
                        own.draw_later();
                    });
                    (ui::icon(icon).upcast(), name.to_string(), now.width == at, run)
                });
                tools.append(&segments("prototype-width", widths.collect()));
            }
            if tier == 0 {
                self.size.set_width_chars(8);
                tools.append(&self.size);
            }
        }
        let options = now.options();
        if options.len() > 1 {
            let all = options.iter().map(|option| {
                let own = option.clone();
                let words = if tier == 0 { format!("Option {option}") } else { option.clone() };
                let run = self.press(move |viewer| viewer.show_option(&own));
                (ui::lbl(&words, "").upcast(), format!("Option {option}"), *option == now.variant, run)
            });
            tools.append(&segments("prototype-variant", all.collect()));
        }
        let last = ui::hbox(2);
        if !now.code {
            let inside = ui::hbox(6);
            inside.append(&ui::icon("comment"));
            if tier == 0 {
                inside.append(&ui::lbl("Comment", ""));
            }
            let on = now.commenting;
            let class = if on { "tool on" } else { "tool" };
            let button = ui::button(
                &inside,
                class,
                "Comment on something in the page (C)",
                self.calls(move |own| own.comment(!on)),
            );
            button.set_widget_name("prototype-comment-mode");
            last.append(&button);
            let button =
                ui::button(&ui::icon("refresh"), "tool", "Start the page again (F5)", self.calls(|own| own.load()));
            button.set_widget_name("prototype-reload");
            last.append(&button);
        }
        if !side {
            let inside = ui::hbox(6);
            inside.append(&ui::icon("sidebar"));
            if record.open_comments > 0 {
                inside.append(&ui::lbl(&record.open_comments.to_string(), "small"));
            }
            let a = self.app.clone();
            let button = ui::button(&inside, "tool", "Comments and Adjust (Ctrl Shift C)", move || toggle_side(&a));
            button.set_widget_name("prototype-side-open");
            last.append(&button);
        }
        tools.append(&last);
        drop(now);
        self.give_back(focus);
    }

    /// Draws once the press that asked for it is over: it may be on a button that is made again.
    fn draw_later(&self) {
        glib::idle_add_local_once(self.press(|own| own.draw()));
    }

    /// One line when there is something to say.
    fn draw_notice(&self, record: &Prototype) {
        let newest = record.version;
        let (text, late, kind, version) = {
            let mut now = self.now.borrow_mut();
            now.compare.take_if(|(_, new)| *new != newest);
            let version = now.version;
            let (text, late, kind) = if let Some(problem) = &now.problem {
                (problem.clone(), true, if self.web.borrow().is_some() { "reload" } else { "" })
            } else if now.compare.is_some() {
                ("Compare".into(), false, "compare")
            } else if version < newest && newest == now.newest {
                (format!("You look at Version {version}. Agents work on version {newest}."), false, "old")
            } else if version < newest {
                (format!("Version {newest} is here"), false, "new")
            } else if now.refused > 0 {
                let what = &now.first_refused;
                let says = if now.refused == 1 {
                    format!("The page asked for something outside its own files, which was refused: {what}")
                } else {
                    format!(
                        "The page asked {} times for something outside its own files, which was refused. The first: {what}",
                        now.refused
                    )
                };
                (says, false, "refused")
            } else {
                (String::new(), false, "")
            };
            (text, late, kind, version)
        };
        self.notice.set_visible(!text.is_empty());
        let compare = self.now.borrow().compare;
        let Some(focus) = self.remake("notice", &self.notice, format!("{text}{version}{compare:?}")) else { return };
        let line = ui::wrapped(&text, if late { "late" } else { "" }, 60);
        line.set_hexpand(true);
        line.set_valign(gtk::Align::Center);
        self.notice.append(&line);
        let button = |text: &str, class: &str, name: &str, run: Box<dyn Fn()>| {
            let button = ui::text_button(text, class, run);
            button.set_valign(gtk::Align::Center);
            button.set_widget_name(name);
            self.notice.append(&button);
        };
        match (kind, compare) {
            ("reload", _) => button("Reload", "pill", "prototype-notice-reload", self.press(|own| own.load())),
            ("compare", Some((old, new))) => {
                let both = [old, new].map(|one| {
                    let run = self.press(move |own| own.show_version(one));
                    (
                        ui::lbl(&format!("Version {one}"), "").upcast(),
                        format!("Show version {one}"),
                        one == version,
                        run,
                    )
                });
                self.notice.append(&segments("prototype-compare", both.into()));
                button(
                    "Done",
                    "pill",
                    "prototype-compare-done",
                    self.press(|own| {
                        own.now.borrow_mut().compare = None;
                        own.show_newest();
                    }),
                );
            }
            ("old", _) => {
                let back = format!("Back to version {newest}");
                button(&back, "bare", "prototype-notice-newer", self.press(|own| own.show_newest()));
                button("Use this one", "pill", "prototype-notice-use", self.press(|own| own.use_version()));
            }
            ("new", _) => {
                button(
                    "Compare",
                    "bare",
                    "prototype-notice-compare",
                    self.press(move |own| {
                        own.now.borrow_mut().compare = Some((version, newest));
                        own.show_version(newest);
                    }),
                );
                button("Show", "pill", "prototype-notice-newer", self.press(|own| own.show_newest()));
            }
            _ => {}
        }
        self.give_back(focus);
    }

    /// The files of the version on screen: their names at the left when there are several, the text of one.
    fn draw_code(&self, record: &Prototype) {
        let (files, file, stamp) = {
            let now = self.now.borrow();
            let shown = |one: &&PrototypeVersion| one.number == now.version && one.variant == now.variant;
            let files = now.versions.iter().find(shown).map(|version| version.files.clone()).unwrap_or_default();
            let named = |name: &str| files.iter().find(|file| file.path == name);
            let file = now.file.as_deref().and_then(named).or_else(|| named("index.html")).or(files.first()).cloned();
            let stamp = format!("{}{}{}{:?}", record.id, now.version, now.variant, file.as_ref().map(|f| &f.path));
            (files, file, stamp)
        };
        let Some(focus) = self.remake("code", &self.code, stamp) else { return };
        if files.len() > 1 {
            let list = ui::vbox(1);
            list.set_margin_start(6);
            list.set_margin_end(6);
            list.set_margin_top(6);
            for one in &files {
                let label = layer::cut(&one.path, "");
                let own = one.path.clone();
                let on = file.as_ref().is_some_and(|file| file.path == one.path);
                let run = self.calls(move |viewer| {
                    viewer.now.borrow_mut().file = Some(own.clone());
                    viewer.draw();
                });
                let tip = format!("{}, {}", one.path, size_text(one.size));
                let button = ui::button(&label, if on { "bare menu-item chosen" } else { "bare menu-item" }, &tip, run);
                button.set_widget_name(&format!("prototype-file-{}", one.path));
                list.append(&button);
            }
            let scroller =
                gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).child(&list).build();
            scroller.set_size_request(180, -1);
            self.code.append(&scroller);
            self.code.append(&gtk::Separator::new(gtk::Orientation::Vertical));
        }
        let Some(file) = file else { return };
        let text = std::fs::read(Path::new(&self.folder().unwrap_or_default()).join(&file.path)).ok();
        let kind = file.path.rsplit('.').next().unwrap_or("").to_ascii_lowercase();
        let text = text.filter(|_| matches!(kind.as_str(), "html" | "css" | "js" | "json" | "svg"));
        let Some(text) = text.map(|bytes| String::from_utf8_lossy(&bytes).replace("\r\n", "\n").replace('\0', " "))
        else {
            let says = ui::lbl(&format!("{} is not text ({}).", file.path, size_text(file.size)), "dim");
            says.set_hexpand(true);
            says.set_halign(gtk::Align::Center);
            self.code.append(&says);
            return self.give_back(focus);
        };
        let view = gtk::TextView::new();
        view.add_css_class("ob-code");
        view.set_editable(false);
        view.set_monospace(true);
        view.set_left_margin(20);
        view.set_right_margin(20);
        view.set_top_margin(18);
        view.set_bottom_margin(18);
        // 12 px text in lines of 21.
        view.set_pixels_above_lines(3);
        view.set_pixels_below_lines(3);
        view.update_property(&[gtk::accessible::Property::Label(&file.path)]);
        view.set_widget_name("prototype-code-text");
        let buffer = view.buffer();
        markdown::code_tags(&self.app, &buffer);
        buffer.set_text(&text);
        // ponytail: colors stop after 2,000 lines; only the lines in view if longer files are read here.
        for (number, line) in text.split('\n').enumerate().take(2000).filter(|(_, line)| line.len() < 2000) {
            for (from, to, tag) in syntax::colors(&line.chars().collect::<Vec<char>>(), &kind) {
                let place = |at: usize| buffer.iter_at_line_offset(number as i32, at as i32);
                if let (Some(from), Some(to)) = (place(from), place(to)) {
                    buffer.apply_tag_by_name(tag, &from, &to);
                }
            }
        }
        buffer.place_cursor(&buffer.start_iter());
        let over = gtk::Overlay::new();
        over.set_hexpand(true);
        over.set_child(Some(&gtk::ScrolledWindow::builder().child(&view).build()));
        let (a, path) = (self.app.clone(), file.path.clone());
        let run = move || design::copy(&a, &text, &format!("{path} copied"));
        let copy = ui::button(&with_icon("copy", "Copy"), "pill", "Copy this file", run);
        copy.set_widget_name("prototype-code-copy");
        copy.set_halign(gtk::Align::End);
        copy.set_valign(gtk::Align::Start);
        copy.set_margin_top(10);
        copy.set_margin_end(18);
        over.add_overlay(&copy);
        self.code.append(&over);
        self.give_back(focus);
    }

    // Comments

    /// Comment mode, by the button, C, or Escape. On, the page has the keyboard: Tab goes through what it shows.
    fn comment(&self, on: bool) {
        let page = self.web.borrow().clone();
        {
            let mut now = self.now.borrow_mut();
            if on && now.code {
                return;
            }
            now.commenting = on && page.is_some();
            if on {
                (now.side, now.adjusting) = (Some(true), false);
            }
        }
        self.send_mode();
        self.draw();
        match page {
            Some(web) if on => drop(web.view.grab_focus()),
            // Without a page to point at, it is about the whole prototype.
            None if on => drop(self.field.grab_focus()),
            _ => {}
        }
    }

    fn unpin(&self) {
        self.now.borrow_mut().picked = None;
        self.draw();
    }

    fn add_comment(&self) {
        let buffer = self.field.buffer();
        let text = buffer.text(&buffer.start_iter(), &buffer.end_iter(), false).trim().to_string();
        if text.is_empty() {
            return;
        }
        let (picked, version, variant) = {
            let now = self.now.borrow();
            (now.picked.clone(), now.version, now.variant.clone())
        };
        let on = picked.unwrap_or(Picked { selector: String::new(), text: String::new(), place: String::new() });
        let added = self.change(|store, id| {
            store.add_prototype_comment(id, text, on.selector, on.text, on.place, version, variant)
        });
        if added.is_some() {
            buffer.set_text("");
            self.now.borrow_mut().picked = None;
        }
    }

    fn draw_side(&self, record: &Prototype) {
        let adjusting = self.now.borrow().adjusting;
        self.talk.set_visible(!adjusting);
        self.adjust.set_visible(adjusting);
        if let Some(focus) = self.remake("tabs", &self.tabs, format!("{adjusting}{}", record.open_comments)) {
            let inside = ui::hbox(6);
            inside.append(&ui::lbl("Comments", ""));
            if record.open_comments > 0 {
                inside.append(&ui::lbl(&record.open_comments.to_string(), "faint small"));
            }
            let tab = |child: &gtk::Widget, to: bool, name: &str| {
                let run = self.calls(move |own| {
                    own.now.borrow_mut().adjusting = to;
                    own.draw_later();
                });
                let button = ui::button(child, if adjusting == to { "tool on" } else { "tool" }, "", run);
                button.set_widget_name(name);
                self.tabs.append(&button);
            };
            tab(inside.upcast_ref(), false, "prototype-comments");
            tab(ui::lbl("Adjust", "").upcast_ref(), true, "prototype-tweaks");
            self.tabs.append(&ui::spacer());
            let a = self.app.clone();
            let hide = ui::button(&ui::icon("chevron"), "tool", "Hide (Ctrl Shift C)", move || toggle_side(&a));
            hide.set_widget_name("prototype-side-close");
            self.tabs.append(&hide);
            self.give_back(focus);
        }
        if adjusting {
            return self.draw_adjust(record);
        }
        self.draw_comments(record);
    }

    fn draw_comments(&self, record: &Prototype) {
        let now = self.now.borrow();
        let next = now.next_comment();
        self.hint.set_text(if now.picked.is_some() {
            "Write it, then Enter"
        } else {
            "Comment on the whole prototype"
        });
        if self.remake("about", &self.about, format!("{:?}{next}", now.picked)).is_some() {
            self.about.set_visible(now.picked.is_some());
            if let Some(picked) = &now.picked {
                self.about.append(&number_mark(next, true));
                let words = if picked.text.is_empty() {
                    picked.selector.clone()
                } else {
                    format!("\u{201c}{}\u{201d}", picked.text)
                };
                let words = layer::cut(&words, "dim small");
                words.set_hexpand(true);
                self.about.append(&words);
                self.about.append(&ui::button(
                    &ui::icon("close"),
                    "bare",
                    "Remove the pin (Esc)",
                    self.calls(|own| own.unpin()),
                ));
            }
        }
        if self.remake("ask", &self.ask, now.asked.to_string()).is_some() {
            let (icon, says) =
                if now.asked { ("check", "Changes copied for your AI") } else { ("hand-off", "Ask for these changes") };
            let inside = with_icon(icon, says);
            inside.set_halign(gtk::Align::Center);
            let tip = "Copies the prototype with its open comments for your AI, and sets it to Draft";
            let button = ui::button(&inside, "pill", tip, self.calls(|own| own.ask_for_changes()));
            button.set_hexpand(true);
            button.set_widget_name("prototype-ask");
            self.ask.append(&button);
        }
        let mut gone: Vec<&i64> = now.gone.iter().collect();
        gone.sort();
        let stamp = format!("{}{}{gone:?}{}{:?}", record.id, now.version, now.resolved, now.comments);
        let Some(focus) = self.remake("comments", &self.open, stamp) else { return };
        self.app.let_go(&self.done);
        ui::clear(&self.done);
        let (open, done): (Vec<&PrototypeComment>, Vec<_>) = now.comments.iter().partition(|one| one.state == "open");
        if now.comments.is_empty() {
            self.open.append(&ui::wrapped("No comments yet. Press C, then click what should change.", "dim", 34));
        }
        open.iter().for_each(|one| self.open.append(&self.comment_line(one, &now)));
        if !done.is_empty() {
            let shown = now.resolved;
            let row = ui::hbox(6);
            row.append(&ui::glyph(Glyph::Icon(if shown { "chevron-down" } else { "chevron" }), 12));
            row.append(&ui::lbl(&format!("{} resolved", done.len()), "small"));
            let fold = ui::button(
                &row,
                "bare",
                "",
                self.calls(move |own| {
                    own.now.borrow_mut().resolved = !shown;
                    own.draw_later();
                }),
            );
            fold.set_halign(gtk::Align::Start);
            fold.set_widget_name("prototype-comments-resolved");
            self.done.append(&fold);
            if shown {
                done.iter().for_each(|one| self.done.append(&self.comment_line(one, &now)));
            }
        }
        drop(now);
        self.give_back(focus);
    }

    fn comment_line(&self, comment: &PrototypeComment, now: &Now) -> gtk::Box {
        let (number, open) = (comment.number, comment.state == "open");
        let line = ui::hbox(10);
        line.add_css_class("ob-comment-line");
        line.set_widget_name(&format!("prototype-comment-{number}"));
        line.append(&number_mark(number, open));
        let words = ui::vbox(2);
        words.set_hexpand(true);
        let head = ui::hbox(6);
        let about = layer::cut(&format!("{}, {}", who(&comment.actor), history::ago(comment.created_at)), "dim small");
        about.set_tooltip_text(Some(&format!("Version {}, {}", comment.version, ui::stamp(comment.created_at))));
        about.set_hexpand(true);
        head.append(&about);
        let reply = comment.reply.clone();
        let button = ui::text_button(
            if open { "Resolve" } else { "Reopen" },
            "bare small",
            self.calls(move |own| {
                own.resolve(number, open, reply.clone());
                if open {
                    let (back, reply) = (own.own.get().cloned().unwrap_or_default(), reply.clone());
                    let undo = move || {
                        back.upgrade().inspect(|own| own.resolve(number, false, reply.clone()));
                    };
                    toasts::show(&own.app, "Comment resolved", Some(Box::new(undo)));
                }
            }),
        );
        button.set_widget_name(&format!("prototype-comment-done-{number}"));
        head.append(&button);
        words.append(&head);
        let says = |text: &str, class: &str| {
            let label = ui::wrapped(text, class, 28);
            label.set_wrap_mode(pango::WrapMode::WordChar);
            words.append(&label);
        };
        says(&comment.text, if open { "" } else { "dim" });
        if open && now.gone.contains(&number) {
            // On the version it was made on, the element is only on another screen of the prototype.
            says(
                if comment.version == now.version { "Not on this screen" } else { "Not on this version" },
                "faint small",
            );
        }
        if !comment.reply.is_empty() {
            says(&format!("{}: {}", who(&comment.resolved_by), comment.reply), "dim");
        }
        line.append(&words);
        // The pointer on it makes its pin larger; a click brings the page to it.
        let over = gtk::EventControllerMotion::new();
        let tell = self.calls(move |own| own.tell(json!({ "kind": "hover", "number": number })));
        over.connect_enter(move |_, _, _| tell());
        let tell = self.calls(|own| own.tell(json!({ "kind": "hover", "number": 0 })));
        over.connect_leave(move |_| tell());
        line.add_controller(over);
        if !comment.selector.is_empty() {
            let selector = comment.selector.clone();
            ui::on_click(
                &line,
                self.calls(move |own| {
                    own.now.borrow_mut().code = false;
                    own.draw();
                    own.tell(json!({ "kind": "show", "selector": selector }));
                }),
            );
        }
        line
    }

    fn resolve(&self, number: i64, resolved: bool, reply: String) {
        self.change(|store, id| store.resolve_prototype_comment(id, number, resolved, reply));
    }

    /// The hand-off with the open comments and the adjusted values goes to the clipboard, about the option on
    /// screen, and the prototype is a draft again until the next version.
    fn ask_for_changes(&self) {
        let Some(record) = self.record() else { return };
        if record.open_comments == 0 {
            // Nothing is asked for yet: the caret goes to where it is written.
            self.field.grab_focus();
            return;
        }
        self.save_tweaks();
        self.pick_shown();
        if record.state != "draft" && self.change(|store, id| store.set_prototype_state(id, "draft".into())).is_none() {
            return;
        }
        let text = handoff::read(&self.app, &self.name_of(&record), &BTreeSet::new(), false, None);
        let Some(text) = text["markdown"].as_str() else { return };
        self.app.win.clipboard().set_text(text);
        toasts::show(&self.app, "Copied. Paste it into your AI.", None);
        self.now.borrow_mut().asked = true;
        self.draw_later();
        self.after("asked", Duration::from_secs(4), |own| {
            own.now.borrow_mut().asked = false;
            own.draw();
        });
    }

    // Adjust

    fn adjust_stamp(&self) -> String {
        let now = self.now.borrow();
        let approved = now.record.as_ref().is_some_and(|record| record.state == "approved");
        format!(
            "{:?}{}{}{approved}",
            now.knobs,
            now.version,
            Value::Object(tweaks::variables(&now.knobs, &now.saved()))
        )
    }

    fn draw_adjust(&self, record: &Prototype) {
        let Some(focus) = self.remake("adjust", &self.adjust, self.adjust_stamp()) else { return };
        let (knobs, saved, version) = {
            let now = self.now.borrow();
            (now.knobs.clone(), now.saved(), now.version)
        };
        if knobs.is_empty() {
            let says = "Nothing to adjust here. Ask your AI to add a tweaks.json that names the sizes and colours worth trying.";
            self.adjust.append(&ui::wrapped(says, "dim", 34));
            return;
        }
        // What was approved stays as it was approved.
        let locked = record.state == "approved";
        let rows = ui::vbox(20);
        rows.set_sensitive(!locked);
        rows.set_margin_top(8);
        knobs.iter().for_each(|knob| rows.append(&self.knob_row(knob, &knob.value(&saved))));
        let scroller =
            gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).vexpand(true).child(&rows);
        self.adjust.append(&scroller.build());
        let says = if locked {
            "It is approved with these values. Reopen it to change them."
        } else {
            "Your values are kept and go along when you hand off."
        };
        self.adjust.append(&ui::wrapped(says, "faint small", 34));
        let reset = ui::text_button(
            &format!("Reset to version {version}"),
            "pill",
            self.calls(|own| {
                let Some(record) = own.record() else { return };
                own.now.borrow_mut().values = Some((record.id, Map::new()));
                own.send_values();
                own.save_tweaks();
                own.draw_later();
            }),
        );
        reset.set_tooltip_text(Some("Back to the prototype's own values"));
        reset.set_sensitive(!locked);
        reset.set_widget_name("prototype-tweaks-reset");
        self.adjust.append(&reset);
        self.give_back(focus);
    }

    fn knob_row(&self, knob: &Knob, value: &Value) -> gtk::Box {
        let named = format!("prototype-tweak-{}", knob.name);
        let name = layer::cut(&knob.name, "");
        name.set_hexpand(true);
        let set = {
            let own = self.own.get().cloned().unwrap_or_default();
            let knob = knob.name.clone();
            Rc::new(move |value: Value, again: bool| {
                own.upgrade().inspect(|own| own.move_knob(&knob, value, again));
            })
        };
        let label = |control: &gtk::Widget| {
            control.update_property(&[gtk::accessible::Property::Label(&knob.name)]);
            control.set_widget_name(&named);
        };
        let row = ui::vbox(8);
        let head = ui::hbox(8);
        head.append(&name);
        row.append(&head);
        match knob.kind.as_str() {
            "number" => {
                row.set_spacing(4);
                let says = ui::lbl(&knob.says(value), "dim small");
                head.append(&says);
                let scale = gtk::Scale::with_range(gtk::Orientation::Horizontal, knob.min, knob.max, knob.step);
                scale.set_draw_value(false);
                scale.set_value(value.as_f64().unwrap_or(knob.min));
                label(scale.upcast_ref());
                let knob = knob.clone();
                scale.connect_value_changed(move |scale| {
                    says.set_text(&knob.says(&json!(scale.value())));
                    set(json!(scale.value()), false);
                });
                row.append(&scale);
            }
            "switch" => {
                let switch = gtk::Switch::new();
                switch.set_active(value == &json!(true));
                switch.set_valign(gtk::Align::Center);
                label(switch.upcast_ref());
                switch.connect_active_notify(move |switch| set(json!(switch.is_active()), false));
                head.append(&switch);
            }
            // A few short words fit side by side.
            "choice" if knob.options.len() <= 4 && knob.options.iter().map(String::len).sum::<usize>() <= 24 => {
                let all = knob.options.iter().map(|option| {
                    let (set, own) = (set.clone(), json!(option));
                    let run: Box<dyn Fn()> = Box::new(move || set(own.clone(), true));
                    (ui::lbl(option, "").upcast(), option.clone(), value == option.as_str(), run)
                });
                let all = segments(&named, all.collect());
                all.set_halign(gtk::Align::Start);
                row.append(&all);
            }
            "choice" => {
                let words: Vec<&str> = knob.options.iter().map(String::as_str).collect();
                let list = gtk::DropDown::from_strings(&words);
                list.set_selected(words.iter().position(|word| value == *word).unwrap_or(0) as u32);
                label(list.upcast_ref());
                let options = knob.options.clone();
                list.connect_selected_notify(move |list| {
                    options.get(list.selected() as usize).inspect(|word| set(json!(word), false));
                });
                row.append(&list);
            }
            _ => {
                let now = tweaks::six_digits(value.as_str().unwrap_or("#000000"));
                let colors = wrap::row(6);
                for color in knob.colors(&now) {
                    let disc = ui::glyph(Glyph::Dot(ui::Rgb::hex(&color).unwrap_or(ui::color("text"))), 22);
                    let (set, own) = (set.clone(), json!(color));
                    let class = if color == now { "tool swatch on" } else { "tool swatch" };
                    let button = ui::button(&disc, class, &color, move || set(own.clone(), true));
                    button.set_widget_name(&format!("{named}-{color}"));
                    colors.append(&button);
                }
                let other = gtk::ColorDialogButton::new(Some(gtk::ColorDialog::builder().with_alpha(false).build()));
                other.set_rgba(&ui::Rgb::hex(&now).unwrap_or(ui::color("text")).rgba());
                other.set_tooltip_text(Some("Another color"));
                label(other.upcast_ref());
                other.connect_rgba_notify(move |button| {
                    let color = button.rgba();
                    let part = |part: f32| (part * 255.0).round() as u8;
                    set(
                        json!(format!(
                            "#{:02x}{:02x}{:02x}",
                            part(color.red()),
                            part(color.green()),
                            part(color.blue())
                        )),
                        true,
                    );
                });
                colors.append(&other);
                row.append(&colors);
            }
        }
        row
    }

    /// A knob moved: the page follows at most once a frame, and the values are written once it rests.
    fn move_knob(&self, name: &str, value: Value, again: bool) {
        {
            let mut now = self.now.borrow_mut();
            let Some(id) = now.record.as_ref().map(|record| record.id.clone()) else { return };
            let mut values = now.saved();
            values.insert(name.to_string(), value);
            now.values = Some((id, values));
        }
        if again {
            self.draw_later();
        } else {
            // The control shows it already, and must not be made again under the pointer.
            let stamp = format!("{}{}{}", self.app.dark(), self.app.accent().css(), self.adjust_stamp());
            self.stamp("adjust", stamp);
        }
        if !self.pushing.replace(true) {
            let push = self.calls(|own| {
                own.pushing.set(false);
                own.send_values();
            });
            self.root.add_tick_callback(move |_, _| {
                push();
                glib::ControlFlow::Break
            });
        }
        self.after("values", Duration::from_millis(600), |own| own.save_tweaks());
    }

    /// Writes what Adjust was left at: only this version's knobs, each at a value it allows.
    pub fn save_tweaks(&self) {
        let (id, kept) = {
            let mut now = self.now.borrow_mut();
            let Some((id, values)) = now.values.take() else { return };
            let knobs = now.knobs.iter().filter(|knob| values.contains_key(&knob.name));
            let kept: Map<String, Value> = knobs.map(|knob| (knob.name.clone(), knob.value(&values))).collect();
            let Some(record) = now.record.as_mut().filter(|record| record.id == id) else { return };
            if record.tweaks.as_object().cloned().unwrap_or_default() == kept {
                return;
            }
            record.tweaks = Value::Object(kept.clone());
            (id, kept)
        };
        self.app.act(self.app.store.set_prototype_tweaks(id, Value::Object(kept)));
    }

    // Its state, its versions, and More

    fn at(&self, name: &str) -> Option<gtk::Button> {
        ui::find_named(self.root.upcast_ref(), name).and_downcast()
    }

    fn versions_menu(&self) {
        let Some(button) = self.at("prototype-version") else { return };
        let now = self.now.borrow();
        let mut lines = Vec::new();
        let mut firsts: Vec<&PrototypeVersion> = now.versions.iter().filter(|one| one.variant == "A").collect();
        firsts.sort_by_key(|one| -one.number);
        for one in firsts {
            let number = one.number;
            let run = self.calls(move |own| own.show_version(number));
            let line = pick(Some("prototypes"), &format!("Version {number}"), number == now.version, run);
            lines.push(
                line.map(|line| line.noted(&format!("{}, {}", history::ago(one.at), who(&one.actor).to_lowercase()))),
            );
        }
        under(&self.app, &button, lines);
    }

    fn state_menu(&self) {
        let (Some(button), Some(record)) = (self.at("prototype-state"), self.record()) else { return };
        let line = |state: &'static str| {
            let run = self.calls(move |own| if state == "approved" { own.approve() } else { own.set_state(state) });
            pick(None, state_title(state), record.state == state, run)
        };
        under(&self.app, &button, vec![line("draft"), line("review"), line("approved")]);
    }

    fn set_state(&self, state: &'static str) {
        self.change(|store, id| store.set_prototype_state(id, state.into()));
    }

    /// The option on screen is the one to go on from, when the newest version has several.
    fn pick_shown(&self) {
        let picked = {
            let now = self.now.borrow();
            let Some(record) = &now.record else { return };
            let other = record.variants.len() > 1 && now.version == record.version && record.variant != now.variant;
            other.then(|| now.variant.clone())
        };
        picked.inspect(|variant| drop(self.change(|store, id| store.pick_prototype_variant(id, variant.clone()))));
    }

    fn approve(&self) {
        let Some(record) = self.record() else { return };
        // Approving marks the newest version: it has to be the one on screen.
        if self.now.borrow().version != record.version {
            return toasts::show(&self.app, "Press Use this one first, then approve it", None);
        }
        self.save_tweaks();
        self.pick_shown();
        self.set_state("approved");
    }

    /// The older version on screen, in its option, is the next version, and Undo takes that away.
    fn use_version(&self) {
        let (Some(record), Some(folder)) = (self.record(), self.folder()) else { return };
        let note = format!("Version {} again", self.now.borrow().version);
        let change = VersionChange { folder: Some(folder), note, ..VersionChange::default() };
        let Some((made, _)) = self.change(|store, id| store.save_prototype_version(id, change)) else { return };
        let number = made.number;
        let undo = self.calls(move |own| {
            let store = &own.app.store;
            if own.app.act(store.undo_prototype_version(record.id.clone(), number)).is_none() {
                return;
            }
            // What the save took with it: the picked option, and an approval.
            if !record.variant.is_empty() {
                own.app.act(store.pick_prototype_variant(record.id.clone(), record.variant.clone()));
            }
            if record.state == "approved" {
                own.app.act(store.set_prototype_state(record.id.clone(), "approved".into()));
            }
        });
        toasts::show(&self.app, &format!("The old version is now version {number}"), Some(Box::new(undo)));
        // The store has it; the page is drawn again after this.
        {
            let id = made.prototype_id;
            let mut now = self.now.borrow_mut();
            now.record = self.app.store.prototype(id.clone()).ok();
            now.versions = self.app.store.prototype_versions(id).unwrap_or_default();
        }
        self.show_newest();
    }

    fn show_errors(&self, errors: &[String]) {
        let Some(button) = self.at("prototype-errors") else { return };
        let pop = ui::popover("ob-pop");
        let list = ui::vbox(8);
        list.add_css_class("ob-proto-errors");
        list.append(&ui::lbl("Problems in the page's last run", "title"));
        for error in errors {
            let line = ui::wrapped(error, "mono", 60);
            line.set_selectable(true);
            list.append(&line);
        }
        list.append(&ui::lbl("Your AI reads these with the prototype.", "faint small"));
        pop.set_child(Some(&list));
        ui::show_at(&self.app, &pop, &button, 0, button.height() + 4, gtk::PositionType::Bottom);
    }

    fn more_menu(&self) {
        let (Some(button), Some(record)) = (self.at("prototype-more"), self.record()) else { return };
        let mut lines = vec![act("link", "Link to a task", self.calls(|own| own.link_task()))];
        if let Some(task) = record.task_id.as_ref().and_then(|id| self.app.task(id)) {
            let says = format!("Unlink {}", board::name(&self.app, &task.id));
            let run = self.calls(|own| drop(own.change(|store, id| store.set_prototype_task(id, None))));
            lines.push(act("close", &says, run));
        }
        lines.push(act("plus", "New task from this", self.calls(|own| own.new_task())));
        lines.push(None);
        lines.push(act("arrow-down", "Save a copy", self.calls(|own| own.save_copy())));
        lines.push(act(
            "folder",
            "Show folder",
            self.calls(|own| {
                let Some(folder) = own.folder() else { return };
                let launcher = gtk::FileLauncher::new(Some(&gio::File::for_path(folder).child("index.html")));
                launcher.open_containing_folder(Some(&own.app.win), gio::Cancellable::NONE, |_| {});
            }),
        ));
        lines.push(None);
        let (a, id) = (self.app.clone(), self.name_of(&record));
        let pinned = a.st.borrow().pinned_designs.contains(&id);
        let says = if pinned { "Unpin from sidebar" } else { "Pin to sidebar" };
        lines.push(act("pin", says, move || design::pin(&a, &id)));
        lines.push(act("archive", "Archive", self.calls(|own| own.archive())));
        under(&self.app, &button, lines);
    }

    fn archive(&self) {
        let Some(record) = self.record() else { return };
        if self.change(|store, id| store.set_prototype_archived(id, true)).is_none() {
            return;
        }
        close(&self.app);
        let (a, id) = (self.app.clone(), record.id);
        let undo = move || drop(a.act(a.store.set_prototype_archived(id.clone(), false)));
        toasts::show(&self.app, &format!("{} is archived", record.name), Some(Box::new(undo)));
    }

    fn link_task(&self) {
        let (Some(button), Some(record)) = (self.at("prototype-more"), self.record()) else { return };
        let (own, before) = (self.own.get().cloned().unwrap_or_default(), record.task_id.clone());
        let linked = before.clone();
        let rows = design::task_rows(
            &self.app,
            |task| linked.as_deref() == Some(task),
            move |task| {
                let Some(own) = own.upgrade() else { return };
                if own.change(|store, id| store.set_prototype_task(id, Some(task.to_string()))).is_none() {
                    return;
                }
                let before = before.clone();
                let undo =
                    own.calls(move |own| drop(own.change(|store, id| store.set_prototype_task(id, before.clone()))));
                toasts::show(&own.app, &format!("Linked to {}", board::name(&own.app, task)), Some(Box::new(undo)));
            },
        );
        let then = Rc::new(self.calls(|own| own.focus("prototype-more")));
        picks::list(&self.app, &button, "Link to a task", None, rows, |_| None, then);
    }

    /// New task, written about the prototype; the task made from it is the prototype's when it has none.
    fn new_task(&self) {
        let Some(record) = self.record() else { return };
        let id = self.name_of(&record);
        let lane = {
            let s = self.app.st.borrow();
            s.lanes.iter().find(|lane| lane.status == TaskStatus::Todo).map(|lane| lane.id.clone())
        };
        let notes = format!(
            "Build what the prototype **{id} {}** shows.\n\nIts brief (the approved version's files, the picked variant, the tweak values, and the comments): `tavlane prototype-handoff {id}`",
            record.name
        );
        new_task::begin(&self.app, new_task::of_prototype(&self.app, lane.unwrap_or_default(), &record, notes));
    }

    fn save_copy(&self) {
        let (Some(record), Some(folder)) = (self.record(), self.folder()) else { return };
        let name: String = format!("{} {}", self.name_of(&record), record.name)
            .chars()
            .map(|c| if c == '/' || c.is_control() { '-' } else { c })
            .collect();
        let app = self.app.clone();
        gtk::FileDialog::builder().title("Save a copy in").build().select_folder(
            Some(&self.app.win),
            gio::Cancellable::NONE,
            move |picked| {
                let Some(to) = picked.ok().and_then(|picked| picked.path()).map(|path| path.join(&name)) else {
                    return;
                };
                if to.exists() {
                    return app.error(&format!("{} is there already.", to.display()));
                }
                match copy_all(Path::new(&folder), &to) {
                    Ok(()) => toasts::show(&app, "Copy saved", None),
                    Err(why) => app.error(&why.to_string()),
                }
            },
        );
    }

    /// What a test run shows (`TAVLANE_PAGE`).
    fn test_state(&self, state: &str) {
        let element = |selector: &str, text: &str, dx: i64| Picked {
            selector: selector.into(),
            text: text.into(),
            place: json!({ "x": 0, "y": 0, "width": 100, "height": 40, "dx": dx, "dy": 20 }).to_string(),
        };
        match state {
            "prototype-code" => self.now.borrow_mut().code = true,
            "prototype-adjust" => self.now.borrow_mut().adjusting = true,
            "prototype-phone" => {
                self.now.borrow_mut().width = 2;
                self.place(true);
            }
            "prototype-comment" => {
                for (on, says) in [(element("h1", "", 60), "One size smaller"), (element("#old", "", 0), "Too close")] {
                    let version = self.now.borrow().version - 1;
                    self.change(|store, id| {
                        store.add_prototype_comment(
                            id,
                            says.into(),
                            on.selector,
                            on.text,
                            on.place,
                            version,
                            "A".into(),
                        )
                    });
                }
                self.now.borrow_mut().picked = Some(element("a.button", "Say hello", 50));
            }
            "prototype-versions" => return self.versions_menu(),
            "prototype-old-version" => return self.show_version(1),
            "prototype-approved" => return self.approve(),
            _ => {}
        }
        self.draw();
    }
}

/// Opens the sample's prototype, then puts it in one of its drawn states.
pub fn test_state(app: &A, state: &str) {
    let key = app.project().map_or(String::new(), |project| project.key);
    app.open_design(&format!("{key}-P2"));
    let (a, state) = (app.clone(), state.to_string());
    glib::timeout_add_local_once(Duration::from_millis(1500), move || {
        viewer(&a).inspect(|own| own.test_state(&state));
    });
}

/// Where the state is written while the viewer shows: the prototype has to be one of the open project.
pub fn still_there(app: &crate::App, s: &mut State) {
    let there = |id: &String| {
        app.store.prototype(id.clone()).is_ok_and(|one| one.project_id == s.pid && one.archived_at.is_none())
    };
    if !s.prototype.as_ref().is_some_and(there) {
        s.prototype = None;
    }
}
