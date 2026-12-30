//! A project's Overview: what it is, what is next, and its brief at the left; progress, modules, designs,
//! and the repository at the right. The project's notes are two texts here: the first paragraph is the
//! line under the name, the rest is the Brief, a field in its place. The page is kept while it shows, and
//! its parts are made again when what they show changes; the brief never is while it is typed in.

use std::cell::{Cell, RefCell};
use std::path::Path;
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{Lane, Project, TaskItem, TaskStatus};

use crate::markdown::{self, Notes};
use crate::ui::{self, Glyph};
use crate::{A, Filter, State, View, agents, handoff, home, motion, pages, project_settings, task_view, toasts, wrap};

/// How wide the brief is at most, and where a long one is cut.
const TEXT: i32 = 600;
const FOLD: i32 = 400;
/// The side column's width, and the page's from which it is beside the rest.
const SIDE: i32 = 340;
const WIDE: i32 = 1000;
/// A first paragraph longer than this is part of the brief: it would push the page down.
const SUMMARY: usize = 400;
const HEADINGS: [&str; 3] = ["What it is", "How it is built", "Rules to follow"];

// ---- the rules, the same as the Windows app's `ProjectOverview.cs`: change both ----

/// What to do next: late first (the longest late at the top), then due today, then To Do in the core's order.
pub fn next<'a>(tasks: &'a [TaskItem], today: &str) -> Vec<&'a TaskItem> {
    let due = |task: &TaskItem| task.due_date.as_deref().is_some_and(|day| day <= today);
    let wanted = |task: &&TaskItem| task.status != TaskStatus::Done && (due(task) || task.status == TaskStatus::Todo);
    let mut next: Vec<&TaskItem> = tasks.iter().filter(wanted).collect();
    next.sort_by_key(|task| {
        let late = if due(task) { task.due_date.clone() } else { None };
        let place = (task.sort_order, task.created_at);
        let date = (task.due_date.is_none(), task.due_date.clone());
        (late.is_none(), late, ui::PRIOS.iter().position(|one| *one == task.priority), date, place)
    });
    next
}

/// The lanes with tasks in them and how many, from Done back to the Backlog.
fn parts<'a>(lanes: &'a [Lane], tasks: &[TaskItem]) -> Vec<(&'a Lane, usize)> {
    let rank = |lane: &Lane| match lane.status {
        TaskStatus::Done => 0,
        TaskStatus::Doing => 1,
        TaskStatus::Todo => 2,
        _ => 3,
    };
    let mut lanes: Vec<&Lane> = lanes.iter().collect();
    lanes.sort_by_key(|lane| (rank(lane), std::cmp::Reverse(lane.sort_order)));
    let count = |lane: &Lane| tasks.iter().filter(|task| task.lane_id == lane.id).count();
    lanes.into_iter().map(|lane| (lane, count(lane))).filter(|(_, count)| *count > 0).collect()
}

/// Whether a line begins a heading, a list, a quote, code, or a rule, and so no paragraph.
fn block(line: &str) -> bool {
    let line = line.trim_start();
    let after = |marks: &str| line.trim_start_matches(|c| marks.contains(c));
    let spaced = |rest: &str| rest.starts_with(char::is_whitespace) || rest.is_empty();
    let hashes = line.len() - after("#").len();
    let digits = line.len() - after("0123456789").len();
    (1..=6).contains(&hashes) && spaced(&line[hashes..])
        || line.starts_with(['-', '*', '+']) && spaced(&line[1..])
        || digits > 0 && line[digits..].starts_with(['.', ')']) && spaced(&line[digits + 1..])
        || [">", "```", "---", "***", "___"].iter().any(|mark| line.starts_with(mark))
}

/// The first paragraph as plain text, and where in the notes the brief begins. Notes that begin with a
/// heading, a list, or code have no summary: all of them are the brief.
fn split(notes: &str) -> (String, usize) {
    let mut at = 0;
    let lines: Vec<(usize, &str)> = notes
        .split_inclusive('\n')
        .map(|line| {
            at += line.len();
            (at - line.len(), line)
        })
        .collect();
    let blank = |line: &str| line.trim().is_empty();
    let first = lines.iter().position(|(_, line)| !blank(line)).unwrap_or(lines.len());
    let count = lines[first..].iter().take_while(|(_, line)| !blank(line) && !block(line)).count();
    let begins = |at: usize| lines.get(at).map_or(notes.len(), |(from, _)| *from);
    let text = &notes[begins(first)..begins(first + count)];
    if count == 0 || text.chars().count() > SUMMARY {
        return (String::new(), 0);
    }
    let plain: Vec<String> = text.lines().map(markdown::plain).collect();
    let brief = lines[first + count..].iter().position(|(_, line)| !blank(line));
    let words: Vec<&str> = plain.iter().flat_map(|line| line.split_whitespace()).collect();
    (words.join(" "), brief.map_or(notes.len(), |at| begins(first + count + at)))
}

/// The first paragraph as it is written, or nothing.
pub fn lead(notes: &str) -> String {
    notes[..split(notes).1].trim().into()
}

/// The notes with another first paragraph, or `None` for a text that would not be one.
pub fn with_lead(notes: &str, text: &str) -> Option<String> {
    let text: Vec<&str> = text.trim().lines().filter(|line| !line.trim().is_empty()).collect();
    let text = text.join("\n");
    let now = join(&text, &notes[split(notes).1..]);
    (text.is_empty() || lead(&now) == text).then_some(now)
}

/// The notes with another brief: the summary stays as it was written, with a blank line under it.
fn join(summary: &str, brief: &str) -> String {
    match summary.trim_end() {
        "" => brief.into(),
        first if brief.trim().is_empty() => first.into(),
        first => format!("{first}\n\n{brief}"),
    }
}

/// What a person pastes into their AI to have the brief written.
fn request(project: &Project, repository: Option<&str>) -> String {
    let Project { name, key, .. } = project;
    let first = repository.map_or("Ask me about the project where you can't tell.".into(), |path| {
        format!("Read the repository first: {path}")
    });
    format!(
        "Write the brief of the project \"{name}\" ({key}) in Tavlane. Every AI that gets work from this project reads it first, so keep it short and true.
{first}
Read what is there now: tavlane handoff {key}
Begin with one paragraph of one or two sentences that says what the project is. Then the headings \"What it is\", \"How it is built\", and \"Rules to follow\", with a few lines under each: the stack, how to run and test it, and the rules that are not plain from the code.
Save it as Markdown with: tavlane project-edit {key} --notes \"<the text>\"
This replaces the project's notes, so keep what is still true of them."
    )
}

/// A path as people write it: `~` for the home folder.
pub fn short_path(path: &str, home: &str) -> String {
    let home = home.trim_end_matches('/');
    match path.strip_prefix(home).filter(|rest| !home.is_empty() && (rest.is_empty() || rest.starts_with('/'))) {
        Some(rest) => format!("~{rest}"),
        None => path.into(),
    }
}

// ---- the page ----

/// The notes the field was filled with: whole, and as the summary and the brief.
#[derive(Default, Clone)]
struct Text {
    notes: String,
    summary: String,
    brief: String,
}

impl Text {
    fn of(notes: &str) -> Text {
        let (summary, brief) = notes.split_at(split(notes).1);
        Text { notes: notes.into(), summary: summary.into(), brief: brief.into() }
    }
}

pub struct Overview {
    pid: String,
    name: gtk::Label,
    summary: gtk::Label,
    next: gtk::Box,
    /// The side column's two places: beside the rest, and under Next on a narrow page.
    beside: gtk::Box,
    under: gtk::Box,
    side: gtk::Box,
    progress: gtk::Box,
    modules: gtk::Box,
    designs: gtk::Box,
    repository: gtk::Box,
    access: gtk::Box,
    /// What each part was last made from.
    stamps: RefCell<[String; 6]>,

    field: Notes,
    clip: gtk::Box,
    fade: gtk::Box,
    actions: gtk::Box,
    edit: gtk::Button,
    hint: gtk::Label,
    help: gtk::Box,
    headings: Vec<gtk::Button>,
    more: gtk::Button,
    text: RefCell<Text>,
    /// The notes as editing began, for Cancel; `None` while the brief is at rest.
    before: RefCell<Option<String>>,
    /// The brief was empty at rest: the headings to start from stay while it is written.
    offers: Cell<bool>,
    long: Cell<bool>,
    pause: RefCell<Option<glib::SourceId>>,
    asking: Cell<bool>,
}

fn wide(app: &A, s: &State) -> bool {
    app.width() - if s.sidebar_shown() { 224 } else { 52 } >= WIDE
}

pub fn bar(app: &A) -> gtk::Box {
    let bar = ui::hbox(4);
    bar.add_css_class("ob-page-head");
    let title = ui::lbl("Overview", "strong");
    title.set_margin_start(12);
    bar.append(&title);
    bar.append(&ui::spacer());
    let named = |icon: &'static str, text: &str| {
        let inside = ui::hbox(6);
        inside.append(&ui::icon(icon));
        inside.append(&ui::lbl(text, ""));
        inside
    };
    let a = app.clone();
    let settings = ui::button(&named("sliders", "Project settings"), "bare", "", move || {
        project_settings::open_at(&a, project_settings::Section::Details);
    });
    settings.set_widget_name("overview-edit-project");
    bar.append(&settings);
    let a = app.clone();
    let hand =
        ui::button(&named("hand-off", "Hand off"), "pill primary", "Give it to an AI (Ctrl Shift H)", move || {
            a.project().inspect(|project| handoff::show_for(&a, &project.key, None, None));
        });
    hand.set_widget_name("handoff-button");
    hand.set_margin_start(6);
    bar.append(&hand);
    bar
}

/// A quiet button where a list has nothing yet.
fn add(text: &str, name: &str, f: impl Fn() + 'static) -> gtk::Button {
    let inside = ui::hbox(6);
    inside.append(&ui::icon("plus"));
    inside.append(&ui::lbl(text, ""));
    let button = ui::button(&inside, "bare", "", f);
    button.set_widget_name(name);
    button.set_halign(gtk::Align::Start);
    button.add_css_class("ob-out");
    button
}

/// The colour of a lane's part in a line or a chart.
pub fn ink(lanes: &[Lane], lane: &Lane) -> ui::Rgb {
    let doing = lanes.iter().filter(|lane| lane.status == TaskStatus::Doing).min_by_key(|lane| lane.sort_order);
    match lane.status {
        TaskStatus::Done => ui::color("done"),
        TaskStatus::Doing if doing.is_some_and(|first| first.id == lane.id) => ui::color("doing"),
        TaskStatus::Doing => ui::color("review"),
        TaskStatus::Todo => ui::color("text3"),
        _ => ui::color("strong"),
    }
}

/// A row of the side column.
fn side_row(tall: i32, name: &str, says: &str, open: impl Fn() + 'static) -> gtk::Box {
    let row = ui::tab_stop(gtk::Orientation::Horizontal, 9);
    row.add_css_class("ob-task-row");
    row.add_css_class("ob-side-row");
    row.set_size_request(-1, tall);
    row.set_widget_name(name);
    row.update_property(&[gtk::accessible::Property::Label(says)]);
    ui::on_click(&row, open);
    row
}

pub fn build(app: &A, s: &State) -> (gtk::Widget, Rc<Overview>) {
    let field = markdown::field(app);
    field.set_widget_name("overview-description");
    field.update_property(&[gtk::accessible::Property::Label("Brief")]);
    // Tab goes on to Cancel and Save.
    field.set_accepts_tab(false);

    let name = ui::wrapped("", "h1", 40);
    let summary = ui::wrapped("", "dim reading", 76);
    summary.set_selectable(false);
    let words = ui::vbox(8);
    words.append(&name);
    words.append(&summary);
    let (next, under, side) = (ui::vbox(0), ui::vbox(0), ui::vbox(28));
    let beside = wrap::column(&ui::vbox(0), SIDE);
    let (progress, modules, designs, repository) = (ui::vbox(0), ui::vbox(0), ui::vbox(0), ui::vbox(0));
    for part in [&progress, &modules, &designs, &repository] {
        side.append(part);
    }

    // The brief: its heading, the text or field with its fade, Cancel and Save, and what helps to begin.
    let inside = ui::hbox(6);
    inside.append(&ui::icon("compose"));
    inside.append(&ui::lbl("Edit", ""));
    let own = field.clone();
    let edit = ui::button(&inside, "bare", "Edit the brief", move || {
        own.grab_focus();
    });
    edit.set_widget_name("overview-description-edit");
    let head = home::heading("Brief", 0);
    head.append(&edit);
    let hint = ui::wrapped("Every AI you hand work to reads this first. Keep it short and true.", "faint", 80);
    hint.set_margin_bottom(6);
    let told: Rc<RefCell<std::rc::Weak<Overview>>> = Rc::default();
    let own = told.clone();
    let clip = wrap::folding(&field, TEXT, FOLD, move |long| {
        own.borrow().upgrade().inspect(|page| {
            page.long.set(long);
            page.fold();
        });
    });
    let fade = ui::hbox(0);
    fade.add_css_class("ob-fade-out");
    fade.set_valign(gtk::Align::End);
    fade.set_can_target(false);
    let over = gtk::Overlay::new();
    over.set_child(Some(&clip));
    over.add_overlay(&fade);
    let actions = ui::hbox(8);
    actions.set_margin_top(18);
    actions.set_visible(false);
    let says = ui::lbl("Markdown works here.", "dim small");
    says.set_hexpand(true);
    actions.append(&says);
    let help = wrap::row(6);
    help.set_margin_top(6);
    let more = ui::text_button("Show all", "bare", || {});
    more.set_widget_name("overview-description-more");
    more.set_halign(gtk::Align::Start);
    more.add_css_class("ob-out");
    more.set_margin_top(4);

    let holder = ui::vbox(0);
    holder.append(&over);
    holder.append(&wrap::folding(&actions, TEXT, 0, |_| {}));
    let brief = ui::vbox(0);
    brief.append(&head);
    brief.append(&hint);
    brief.append(&holder);
    brief.append(&more);
    brief.append(&help);

    let headings = HEADINGS.map(|title| {
        let own = field.clone();
        let button = ui::text_button(title, "pill", move || {
            let buffer = own.buffer();
            let had = own.text();
            let gap = if had.trim().is_empty() { "" } else { "\n\n" };
            buffer.set_text(&format!("{}{gap}## {title}\n\n", had.trim_end()));
            buffer.place_cursor(&buffer.end_iter());
            own.grab_focus();
        });
        button.set_focus_on_click(false);
        help.append(&button);
        button
    });
    let (a, pid) = (app.clone(), s.pid.clone());
    let ask = add("Ask your AI to write it", "overview-brief-ask", move || {
        let Some(project) = a.project() else { return };
        let path = a.store.project_repository(pid.clone()).ok().flatten();
        a.win.clipboard().set_text(&request(&project, path.as_deref()));
        toasts::show(&a, "Request copied. Paste it into your AI.", None);
    });
    ask.remove_css_class("ob-out");
    help.append(&ask);

    let left = ui::vbox(28);
    left.set_hexpand(true);
    let access = ui::vbox(0);
    for part in [&words, &access, &next, &under, &brief] {
        left.append(part);
    }
    beside.set_size_request(SIDE, -1);
    beside.set_hexpand(false);
    let page = ui::hbox(64);
    page.append(&left);
    page.append(&beside);
    page.set_margin_top(36);
    page.set_margin_bottom(36);
    let edge = if app.width() < 860 { 24 } else { 48 };
    page.set_margin_start(edge);
    page.set_margin_end(edge);

    let up = app.adjustment(&format!("overview-{}", s.pid));
    let body = task_view::following(app, &page, &page, [field.clone().upcast()], &up);
    let page = Rc::new(Overview {
        pid: s.pid.clone(),
        name,
        summary,
        next,
        beside,
        under,
        side,
        progress,
        modules,
        designs,
        repository,
        access,
        stamps: RefCell::default(),
        field,
        clip,
        fade,
        actions,
        edit,
        hint,
        help,
        headings: headings.into(),
        more,
        text: RefCell::default(),
        before: RefCell::default(),
        offers: Cell::new(false),
        long: Cell::new(false),
        pause: RefCell::default(),
        asking: Cell::new(false),
    });
    told.replace(Rc::downgrade(&page));
    page.listen(app, &holder);
    (body.upcast(), page)
}

/// Brings the page up to date.
pub fn fill(app: &A, s: &State, page: &Rc<Overview>) {
    let Some(project) = s.projects.iter().find(|project| project.id == page.pid) else { return };
    page.name.set_text(&project.name);
    if page.before.borrow().is_none() {
        // What was typed and isn't saved yet stays too.
        if page.field.text() == page.text.borrow().brief && page.text.borrow().notes != project.notes {
            page.load(&project.notes);
        }
        let summary = split(&project.notes).0;
        page.summary.set_text(&summary);
        page.summary.set_visible(!summary.is_empty());
        page.offers.set(page.field.text().trim().is_empty());
    }
    let to = if wide(app, s) { &page.beside } else { &page.under };
    if page.side.parent().as_ref() != Some(to.upcast_ref()) {
        app.let_go(&page.side);
        for place in [&page.beside, &page.under] {
            ui::clear(place);
            place.set_visible(place == to);
        }
        to.append(&page.side);
    }
    page.fill_next(app, s, project);
    page.fill_progress(app, s);
    page.fill_modules(app, s);
    page.fill_designs(app, s, project);
    page.fill_repository(app, project);
    page.fill_access(app, s);
    page.open(s.briefs_open.contains(&page.pid));
}

/// Writes what is still being typed, before the page goes or something else reads it.
pub fn save(app: &A) {
    let page = app.overview.borrow().clone();
    page.inspect(|page| page.save(app));
}

impl Overview {
    fn listen(self: &Rc<Self>, app: &A, holder: &gtk::Box) {
        // Leaving is leaving the field and its two buttons.
        let focus = gtk::EventControllerFocus::new();
        let me = Rc::downgrade(self);
        focus.connect_enter(move |_| {
            me.upgrade().inspect(|me| me.begin());
        });
        let (a, me) = (app.clone(), Rc::downgrade(self));
        focus.connect_leave(move |_| {
            me.upgrade().inspect(|me| me.end(&a));
        });
        holder.add_controller(focus);
        let keys = gtk::EventControllerKey::new();
        keys.set_propagation_phase(gtk::PropagationPhase::Capture);
        let me = Rc::downgrade(self);
        keys.connect_key_pressed(move |_, key, _, _| {
            if key != gdk::Key::Escape {
                return glib::Propagation::Proceed;
            }
            me.upgrade().inspect(|me| me.leave());
            glib::Propagation::Stop
        });
        holder.add_controller(keys);

        let (a, me) = (app.clone(), Rc::downgrade(self));
        self.field.buffer().connect_changed(move |_| {
            let Some(me) = me.upgrade() else { return };
            me.offer();
            if me.field.text() == me.text.borrow().brief {
                return;
            }
            let (a, own) = (a.clone(), Rc::downgrade(&me));
            let timer = glib::timeout_add_local_once(Duration::from_secs(2), move || {
                if let Some(me) = own.upgrade() {
                    me.pause.take();
                    me.save(&a);
                }
            });
            if let Some(old) = me.pause.replace(Some(timer)) {
                old.remove();
            }
        });

        let me = Rc::downgrade(self);
        let cancel = ui::text_button("Cancel", "bare", move || {
            let Some(me) = me.upgrade() else { return };
            // What was typed may be saved already, after a pause: this puts back what was there.
            if let Some(before) = me.before.borrow().clone() {
                let from = me.text.borrow().summary.len().min(before.len());
                me.field.buffer().set_text(before.get(from..).unwrap_or_default());
            }
            me.leave();
        });
        cancel.set_widget_name("overview-description-cancel");
        let (a, me) = (app.clone(), Rc::downgrade(self));
        let save = ui::text_button("Save", "pill primary", move || {
            let Some(me) = me.upgrade() else { return };
            let before = me.before.borrow().clone();
            me.save(&a);
            let now = me.text.borrow().notes.clone();
            me.leave();
            if let Some(before) = before.filter(|before| *before != now && !me.asking.get()) {
                let (b, pid) = (a.clone(), me.pid.clone());
                toasts::show(&a, "Brief saved", Some(Box::new(move || write(&b, &pid, before.clone()))));
            }
        });
        save.set_widget_name("overview-description-save");
        for button in [cancel, save] {
            // The caret stays in the text until the press has done its work.
            button.set_focus_on_click(false);
            self.actions.append(&button);
        }

        let (a, me) = (app.clone(), Rc::downgrade(self));
        self.more.connect_clicked(move |_| {
            let Some(me) = me.upgrade() else { return };
            let open = {
                let mut s = a.st.borrow_mut();
                let had = s.briefs_open.iter().position(|id| *id == me.pid);
                had.map(|at| s.briefs_open.remove(at));
                if had.is_none() {
                    s.briefs_open.push(me.pid.clone());
                }
                had.is_none()
            };
            me.open(open);
        });
    }

    fn begin(&self) {
        let before = self.text.borrow().notes.clone();
        self.before.replace(Some(before));
        self.clip.add_css_class("ob-editing");
        self.actions.set_visible(true);
        self.edit.set_visible(false);
        self.offer();
        self.fold();
    }

    /// Out of the field: the keyboard goes to Edit, and what was typed is saved by that.
    fn leave(&self) {
        self.edit.set_visible(true);
        self.edit.grab_focus();
    }

    fn end(&self, app: &A) {
        self.save(app);
        self.before.take();
        self.clip.remove_css_class("ob-editing");
        self.actions.set_visible(false);
        self.edit.set_visible(true);
        self.offer();
        self.fold();
        // A first paragraph written here is the line under the name from now on.
        app.refresh();
    }

    fn load(&self, notes: &str) {
        let text = Text::of(notes);
        self.text.replace(text.clone());
        self.field.buffer().set_text(&text.brief);
    }

    /// The hint and the headings show while the brief is empty, and until it is left when it began empty.
    fn offer(&self) {
        let text = self.field.text();
        if text.trim().is_empty() {
            self.offers.set(true);
        } else if self.before.borrow().is_none() {
            self.offers.set(false);
        }
        self.hint.set_visible(self.offers.get());
        self.help.set_visible(self.offers.get());
        let text = text.to_lowercase();
        for (button, title) in self.headings.iter().zip(HEADINGS) {
            button.set_visible(!text.contains(&format!("# {}", title.to_lowercase())));
        }
    }

    fn open(&self, open: bool) {
        self.more.set_label(if open { "Show less" } else { "Show all" });
        self.fold();
        self.offer();
    }

    /// Cuts a long brief, or shows it whole: while it is written, or when the person asked for all of it.
    fn fold(&self) {
        let open = self.more.label().as_deref() == Some("Show less");
        let editing = self.before.borrow().is_some();
        let cut = self.long.get() && !open && !editing;
        wrap::fold(&self.clip, !open && !editing);
        self.fade.set_visible(cut);
        self.more.set_visible(self.long.get() && !editing);
    }

    fn save(&self, app: &A) {
        if let Some(timer) = self.pause.take() {
            timer.remove();
        }
        let (was, brief) = (self.text.borrow().clone(), self.field.text());
        if brief == was.brief || self.asking.get() {
            return;
        }
        let Some(project) = stored(app, &self.pid) else { return };
        let mine = join(&was.summary, &brief);
        if project.notes != was.notes && project.notes != mine {
            return self.ask(app, project.notes, mine);
        }
        if app.act(app.store.update_project(Project { notes: mine.clone(), ..project })).is_some() {
            self.text.replace(Text { notes: mine, summary: was.summary, brief });
        }
    }

    /// An agent wrote the notes meanwhile, and they have no History: one of the two texts is chosen.
    fn ask(&self, app: &A, theirs: String, mine: String) {
        self.asking.set(true);
        let begins: String = theirs.chars().take(120).collect();
        let dialog = gtk::AlertDialog::builder()
            .message("The brief changed while you were typing")
            .detail(format!("The other text begins with “{begins}”."))
            .buttons(["Use the other", "Keep mine"])
            .default_button(1)
            .cancel_button(1)
            .modal(true)
            .build();
        let (a, pid) = (app.clone(), self.pid.clone());
        dialog.choose(Some(&app.win), gio::Cancellable::NONE, move |choice| {
            let text = if choice == Ok(0) { theirs } else { mine };
            write(&a, &pid, text.clone());
            let page = a.overview.borrow().clone().filter(|page| page.pid == pid);
            page.inspect(|page| {
                page.asking.set(false);
                page.load(&text);
            });
        });
    }

    /// Whether a part has to be made again; it is empty then, and the answer is the name of what had the
    /// keyboard in it.
    fn stale(&self, app: &A, at: usize, part: &gtk::Box, stamp: String) -> Option<String> {
        if self.stamps.borrow()[at] == stamp {
            return None;
        }
        self.stamps.borrow_mut()[at] = stamp;
        let focus = gtk::prelude::RootExt::focus(&app.win).filter(|widget| widget.is_ancestor(part));
        app.let_go(part);
        ui::clear(part);
        Some(focus.map_or(String::new(), |widget| widget.widget_name().to_string()))
    }

    fn fill_next(&self, app: &A, s: &State, project: &Project) {
        let next: Vec<&TaskItem> = next(&s.tasks, &ui::today()).into_iter().take(3).collect();
        let stamp =
            format!("{next:?}{:?}{:?}{}{}{}", s.lanes, s.selected, project.key, ui::today(), s.tasks.is_empty());
        let Some(had) = self.stale(app, 0, &self.next, stamp) else { return };
        let head = home::heading("Next", next.len());
        let a = app.clone();
        let all = ui::text_button("All tasks", "bare", move || a.show_items(Filter::default()));
        all.set_widget_name("overview-open-board");
        head.append(&all);
        self.next.append(&head);
        for task in &next {
            // Named as a card is, so the commands on a task work here too.
            let row = home::Row::task(format!("card-{}", task.id), pages::task_id(&project.key, task), task, &s.lanes);
            let (a, id) = (app.clone(), task.id.clone());
            let row = row.build(app, Some(task), move || a.select(Some(id.clone())));
            if s.selected.as_ref() == Some(&task.id) {
                row.add_css_class("ob-sel");
            }
            let (a, id, target) = (app.clone(), task.id.clone(), row.downgrade());
            ui::on_right_click(&row, move |x, y| {
                if let Some((row, task)) = target.upgrade().zip(a.task(&id)) {
                    ui::context_menu(&row, x, y, pages::task_items(&a, &task));
                }
            });
            self.next.append(&row);
        }
        if next.is_empty() {
            let says = if s.tasks.is_empty() { "No tasks yet." } else { "Nothing is waiting in To Do." };
            self.next.append(&ui::lbl(says, "faint"));
            let a = app.clone();
            self.next.append(&add("New task", "overview-new-task", move || crate::new_task::open(&a, None)));
        }
        ui::focus_named(self.next.upcast_ref(), &had);
    }

    fn fill_progress(&self, app: &A, s: &State) {
        let parts = parts(&s.lanes, &s.tasks);
        let stamp = format!("{parts:?}");
        let first = self.stamps.borrow()[1].is_empty();
        let Some(had) = self.stale(app, 1, &self.progress, stamp) else { return };
        let done: usize =
            parts.iter().filter(|(lane, _)| lane.status == TaskStatus::Done).map(|(_, count)| count).sum();
        let head = home::heading("Progress", 0);
        let says = if s.tasks.is_empty() { "No tasks yet".into() } else { format!("{done} of {} done", s.tasks.len()) };
        head.append(&ui::lbl(&says, "dim"));
        self.progress.append(&head);

        let ink = |lane: &Lane| ink(&s.lanes, lane);
        let line = gtk::DrawingArea::builder().content_height(8).build();
        let shares: Vec<(ui::Rgb, f64, String)> =
            parts.iter().map(|(lane, count)| (ink(lane), *count as f64, lane.id.clone())).collect();
        let total: f64 = shares.iter().map(|(_, count, _)| count).sum::<f64>().max(1.0);
        // Where each part is, 3 px apart and never under 4 px wide.
        let places = move |width: f64, shares: &[(ui::Rgb, f64, String)]| {
            let room = width - 3.0 * (shares.len() as f64 - 1.0) - 4.0 * shares.len() as f64;
            let mut x = 0.0;
            let place = |count: f64| {
                let from = x;
                let wide = 4.0 + room.max(0.0) * count / total;
                x += wide + 3.0;
                (from, wide)
            };
            shares.iter().map(|(_, count, _)| *count).map(place).collect::<Vec<_>>()
        };
        let grown = Rc::new(Cell::new(if first { 0.0 } else { 1.0 }));
        let (own, to) = (shares.clone(), grown.clone());
        line.set_draw_func(move |_, cr, width, _| {
            let fill = |ink: ui::Rgb, x: f64, wide: f64| {
                cr.set_source_rgb(ink.0, ink.1, ink.2);
                ui::rrect(cr, x, 0.0, wide, 8.0, 4.0f64.min(wide / 2.0));
                let _ = cr.fill();
            };
            if own.is_empty() {
                fill(ui::color("selected"), 0.0, f64::from(width));
            }
            for ((ink, _, _), (x, wide)) in own.iter().zip(places(f64::from(width), &own)) {
                fill(*ink, x, (wide * to.get()).max(1.0));
            }
        });
        let area = line.downgrade();
        motion::run(&line, 240, move |left| {
            grown.set(1.0 - left);
            area.upgrade().inspect(|area| area.queue_draw());
            true
        });
        let open = |app: &A, lane: &str| app.show_items(Filter { lanes: vec![lane.to_string()], ..Filter::default() });
        let press = gtk::GestureClick::new();
        let a = app.clone();
        press.connect_released(move |press, _, x, _| {
            let width = press.widget().map_or(0, |line| line.width());
            let at =
                places(f64::from(width), &shares).iter().position(|(from, wide)| (*from..from + wide).contains(&x));
            at.inspect(|at| open(&a, &shares[*at].2));
        });
        line.add_controller(press);
        self.progress.append(&line);

        // The line is 8 px high: the legend does the same for the keyboard and a less steady hand.
        let legend = wrap::row(4);
        legend.set_margin_top(8);
        legend.add_css_class("ob-out");
        for (lane, count) in &parts {
            let inside = ui::hbox(5);
            inside.append(&ui::glyph(Glyph::Dot(ink(lane)), 12));
            inside.append(&ui::lbl(&format!("{} {count}", lane.name), "small"));
            let (a, id) = (app.clone(), lane.id.clone());
            let name = ui::button(&inside, "bare", "", move || open(&a, &id));
            name.set_widget_name(&format!("overview-part-{}", lane.name));
            legend.append(&name);
        }
        self.progress.append(&legend);
        ui::focus_named(self.progress.upcast_ref(), &had);
    }

    fn fill_modules(&self, app: &A, s: &State) {
        let today = ui::today();
        let rows: Vec<(&str, &str, usize, usize, usize)> = s
            .modules
            .iter()
            .map(|module| {
                let tasks = s.module_tasks(&module.id);
                let done = tasks.iter().filter(|task| task.status == TaskStatus::Done).count();
                let late = tasks.iter().filter(|task| pages::is_overdue(task, &today)).count();
                (module.id.as_str(), module.name.as_str(), done, tasks.len(), late)
            })
            .collect();
        let Some(had) = self.stale(app, 2, &self.modules, format!("{rows:?}")) else { return };
        self.modules.append(&home::heading("Modules", rows.len()));
        for (id, name, done, all, late) in &rows {
            let late = if *late > 0 { format!("{late} late") } else { String::new() };
            let says = format!("{name}, {done} of {all} done{}{late}", if late.is_empty() { "" } else { ", " });
            let (a, own) = (app.clone(), id.to_string());
            let row = side_row(40, &format!("progress-{name}"), &says, move || a.show_items(Filter::module(&own)));
            row.append(&ui::icon("layers"));
            let title = ui::lbl(name, "");
            title.set_hexpand(true);
            row.append(&title);
            row.append(&ui::lbl(&late, "faint small"));
            let bar = pages::progress(*done, *all);
            bar.add_css_class("ob-quiet");
            bar.set_size_request(90, -1);
            row.append(&bar);
            let count = ui::lbl(&format!("{done}/{all}"), "faint small");
            count.set_size_request(34, -1);
            count.set_xalign(1.0);
            row.append(&count);
            self.modules.append(&row);
        }
        if rows.is_empty() {
            let a = app.clone();
            self.modules.append(&add("New module", "overview-new-module", move || {
                crate::modules::new(&a);
            }));
        }
        ui::focus_named(self.modules.upcast_ref(), &had);
    }

    /// The two pages or prototypes changed last.
    fn fill_designs(&self, app: &A, s: &State, project: &Project) {
        let prototypes = app.store.prototypes(self.pid.clone(), false).unwrap_or_default();
        let mut all: Vec<(i64, String, String, &str, &'static str)> = Vec::new();
        for one in prototypes {
            let state = match one.state.as_str() {
                "review" => "In review",
                "approved" => "Approved",
                _ => "Draft",
            };
            all.push((one.updated_at, format!("{}-P{}", project.key, one.number), one.name, state, "prototypes"));
        }
        for page in &s.pages {
            all.push((page.updated_at, page.id.clone(), page.name.clone(), "Diagram", "canvas"));
        }
        all.sort_by_key(|one| std::cmp::Reverse(one.0));
        let count = all.len();
        all.truncate(2);
        let shown: Vec<_> = all.into_iter().map(|(_, id, name, state, icon)| (id, name, state, icon)).collect();
        let Some(had) = self.stale(app, 3, &self.designs, format!("{count}{shown:?}")) else { return };
        let head = home::heading("Design", count);
        if count > 0 {
            let a = app.clone();
            let all = ui::text_button("All", "bare", move || a.go(View::Design));
            all.set_widget_name("overview-designs-all");
            all.set_tooltip_text(Some("All designs"));
            head.append(&all);
        }
        self.designs.append(&head);
        for (id, name, state, icon) in &shown {
            let (a, own) = (app.clone(), id.clone());
            let row = side_row(36, &format!("overview-design-{id}"), &format!("{id} {name}, {state}"), move || {
                {
                    a.st.borrow_mut().view = View::Design;
                }
                a.open_design(&own);
            });
            row.append(&ui::icon(icon));
            let title = ui::lbl(name, "");
            title.set_hexpand(true);
            row.append(&title);
            row.append(&ui::lbl(state, "faint small"));
            self.designs.append(&row);
        }
        if count == 0 {
            let a = app.clone();
            self.designs.append(&add("Add a design", "overview-new-design", move || a.go(View::Design)));
        }
        ui::focus_named(self.designs.upcast_ref(), &had);
    }

    /// The card on a new project's Overview, until it is closed. Once an agent worked in the project it
    /// says so, and closes by itself after 4 seconds.
    fn fill_access(&self, app: &A, s: &State) {
        let shows = s.access_card == self.pid;
        let agents = if shows { app.store.project_agents(self.pid.clone()).unwrap_or_default() } else { Vec::new() };
        let agent = agents.first().map(|agent| agent.actor.clone());
        let there = shows && agents::installed().is_some();
        let Some(had) = self.stale(app, 5, &self.access, format!("{shows}{agent:?}{there}")) else { return };
        self.access.set_visible(shows);
        if !shows {
            return;
        }
        self.access.append(&access(app, agent.as_deref()));
        ui::focus_named(self.access.upcast_ref(), &had);
        if agent.is_some() {
            let (a, pid) = (app.clone(), self.pid.clone());
            glib::timeout_add_local_once(std::time::Duration::from_secs(4), move || {
                if a.st.borrow().access_card == pid {
                    close_access(&a);
                }
            });
        }
    }

    fn fill_repository(&self, app: &A, project: &Project) {
        let path = app.store.project_repository(project.id.clone()).ok().flatten();
        let Some(had) = self.stale(app, 4, &self.repository, format!("{path:?}!")) else { return };
        self.repository.append(&home::heading("Repository", 0));
        let (a, pid) = (app.clone(), project.id.clone());
        let Some(path) = path else {
            self.repository.append(&add("Link a folder", "overview-link-repository", move || choose_folder(&a, &pid)));
            return;
        };
        let target: Rc<glib::WeakRef<gtk::Box>> = Rc::default();
        let (own, folder) = (target.clone(), path.clone());
        let row = side_row(36, "overview-repository-more", &format!("Folder {path}"), move || {
            if let Some(row) = own.upgrade() {
                ui::show_at(&a, &folder_menu(&a, &pid, &folder), &row, 0, row.height(), gtk::PositionType::Bottom);
            }
        });
        target.set(Some(&row));
        row.set_tooltip_text(Some(&path));
        row.append(&ui::icon("folder"));
        let name = ui::lbl(&short_path(&path, &glib::home_dir().to_string_lossy()), "mono");
        // The folder's own name is at the end: a long path loses its start.
        name.set_ellipsize(gtk::pango::EllipsizeMode::Start);
        name.set_hexpand(true);
        row.append(&name);
        row.append(&ui::icon("dots"));
        self.repository.append(&row);
        ui::focus_named(self.repository.upcast_ref(), &had);
    }

    pub fn test_state(self: &Rc<Self>, app: &A, state: &str) {
        match state {
            "overview-edit" => drop(self.field.grab_focus()),
            _ => {
                let row = ui::find_named(self.repository.upcast_ref(), "overview-repository-more");
                let menu = folder_menu(app, &self.pid, "");
                row.inspect(|row| ui::show_at(app, &menu, row, 0, row.height(), gtk::PositionType::Bottom));
            }
        }
    }
}

fn stored(app: &A, pid: &str) -> Option<Project> {
    app.store.projects(false).unwrap_or_default().into_iter().find(|project| project.id == pid)
}

fn write(app: &A, pid: &str, notes: String) {
    if let Some(project) = stored(app, pid) {
        app.act(app.store.update_project(Project { notes, ..project }));
    }
}

// ---- the repository ----

fn folder_menu(app: &A, pid: &str, path: &str) -> gtk::Popover {
    let mut items = Vec::new();
    let (a, folder) = (app.clone(), path.to_string());
    items.push(ui::item("Open folder", move || {
        if there(&a, &folder) {
            let launcher = gtk::FileLauncher::new(Some(&gio::File::for_path(&folder)));
            launcher.launch(Some(&a.win), gio::Cancellable::NONE, |_| {});
        }
    }));
    let (a, folder) = (app.clone(), path.to_string());
    items.push(ui::item("Open terminal", move || {
        if there(&a, &folder) && !open_terminal(&folder) {
            a.error("No terminal was found. Set TERMINAL to the one you use.");
        }
    }));
    let (a, folder) = (app.clone(), path.to_string());
    items.push(ui::item("Copy path", move || {
        a.win.clipboard().set_text(&folder);
        toasts::show(&a, "Path copied", None);
    }));
    let (a, id) = (app.clone(), pid.to_string());
    items.push(ui::item("Choose another folder", move || choose_folder(&a, &id)));
    let (a, id, folder) = (app.clone(), pid.to_string(), path.to_string());
    items.push(ui::item("Unlink", move || {
        if a.act(a.store.set_project_repository(id.clone(), None)).is_none() {
            return;
        }
        let (b, id, folder) = (a.clone(), id.clone(), folder.clone());
        let undo = move || {
            b.act(b.store.set_project_repository(id.clone(), Some(folder.clone())));
        };
        toasts::show(&a, "Folder unlinked", Some(Box::new(undo)));
    }));
    ui::menu(items)
}

/// The folder may have been moved: said when it is asked for, not looked up while drawing.
fn there(app: &A, folder: &str) -> bool {
    let is = Path::new(folder).is_dir();
    if !is {
        app.error(&format!(
            "The folder {folder} isn't there any more. Unlink it, then link the one the project is in now."
        ));
    }
    is
}

/// The terminal the person named, the desktop's own choice, or the first one that is there.
fn open_terminal(folder: &str) -> bool {
    let named = std::env::var("TERMINAL").unwrap_or_default();
    let known = [
        "xdg-terminal-exec",
        "x-terminal-emulator",
        "gnome-terminal",
        "kgx",
        "konsole",
        "alacritty",
        "kitty",
        "foot",
        "xterm",
    ];
    std::iter::once(named.as_str()).chain(known).filter(|name| !name.is_empty()).any(|name| {
        let mut command = std::process::Command::new(name);
        // Its server opens the window, in its own folder.
        if name == "gnome-terminal" {
            command.arg(format!("--working-directory={folder}"));
        }
        let Ok(mut child) = command.current_dir(folder).spawn() else { return false };
        // Waited for, or it stays in the list of processes after it closes.
        std::thread::spawn(move || child.wait());
        true
    })
}

fn choose_folder(app: &A, pid: &str) {
    let (a, pid) = (app.clone(), pid.to_string());
    pick_folder(app, move |path| {
        a.act(a.store.set_project_repository(pid.clone(), Some(path)));
    });
}

/// Asks for the folder a project's code is in.
pub fn pick_folder(app: &A, then: impl Fn(String) + 'static) {
    let dialog = gtk::FileDialog::builder().title("The project's Git repository").build();
    dialog.select_folder(Some(&app.win), gio::Cancellable::NONE, move |folder| {
        if let Some(path) = folder.ok().and_then(|folder| folder.path()) {
            then(path.to_string_lossy().into_owned());
        }
    });
}

// ---- give your AI access ----

/// Whether the command is there, and each tool's set-up to copy; or that an agent works here now.
fn access(app: &A, agent: Option<&str>) -> gtk::Box {
    let card = ui::hbox(12);
    card.add_css_class("ob-block");
    card.set_widget_name("overview-access");
    let words = ui::vbox(12);
    words.set_hexpand(true);
    let told = |good: bool, says: &str, class: &str| {
        let line = ui::hbox(8);
        let mark = ui::hbox(0);
        mark.add_css_class(if good { "ob-ready" } else { "ob-today" });
        mark.append(&ui::icon(if good { "check" } else { "alert" }));
        line.append(&mark);
        let says = ui::wrapped(says, class, 1);
        says.set_hexpand(true);
        says.set_accessible_role(gtk::AccessibleRole::Status);
        line.append(&says);
        line
    };
    if let Some(agent) = agent {
        words.append(&told(true, &format!("{agent} is connected"), "strong"));
    } else {
        words.append(&ui::lbl("Give your AI access", "strong"));
        let there = agents::installed().is_some();
        let says =
            if there { "The tavlane command is installed." } else { "The tavlane command is not installed yet." };
        let line = told(there, says, "dim");
        if !there {
            let a = app.clone();
            let install = ui::text_button("Install", "pill", move || match agents::install() {
                Ok(needs) => {
                    needs.inspect(|needs| toasts::show(&a, needs, None));
                    a.refresh();
                }
                Err(why) => a.error(&why),
            });
            install.set_widget_name("overview-access-install");
            line.append(&install);
        }
        words.append(&line);
        let help = "Copy the set-up for your tool, and run it once in a terminal. Cursor, VS Code and others take it in their mcp.json.";
        words.append(&ui::wrapped(help, "dim small", 1));
        let tools = wrap::row(6);
        for tool in &agents::TOOLS {
            let a = app.clone();
            let copy = ui::text_button(tool.name, "pill", move || {
                a.win.clipboard().set_text(&tool.set_up());
                toasts::show(&a, &format!("Set-up for {} copied. {}", tool.name, tool.help), None);
            });
            copy.set_widget_name(&format!("overview-access-{}", tool.id));
            copy.set_tooltip_text(Some("Copy its set-up"));
            tools.append(&copy);
        }
        words.append(&tools);
    }
    card.append(&words);
    let a = app.clone();
    let close = ui::button(&ui::icon("close"), "bare", "Close", move || close_access(&a));
    close.set_widget_name("overview-access-close");
    close.set_valign(gtk::Align::Start);
    card.append(&close);
    card
}

fn close_access(app: &A) {
    app.st.borrow_mut().access_card.clear();
    app.save_settings();
    app.refresh();
}

#[cfg(test)]
mod tests {
    use super::*;
    use tavlane_core::{Priority, ProjectStore};

    #[test]
    fn another_first_paragraph_leaves_the_brief_alone() {
        let notes = "A quiet site.\n\n## How\n- Astro";
        assert_eq!(lead(notes), "A quiet site.");
        assert_eq!(with_lead(notes, "A loud\n\nsite.").as_deref(), Some("A loud\nsite.\n\n## How\n- Astro"));
        assert_eq!(with_lead(notes, " ").as_deref(), Some("## How\n- Astro"));
        assert_eq!(with_lead("", "New").as_deref(), Some("New"));
        assert_eq!(with_lead(notes, "- a list"), None);
    }

    #[test]
    fn the_first_paragraph_is_the_summary() {
        let cases = [
            ("", "", 0),
            ("A quiet site.", "A quiet site.", 13),
            ("A **quiet** site,\nwith [notes](https://a.b).\n\n## How\n- Astro", "A quiet site, with notes.", 46),
            // A list or a heading right under the paragraph ends it.
            ("Rules:\n- one", "Rules:", 7),
            // Notes that begin with a heading, a list, or code are all brief.
            ("# Site\n\nText", "", 0),
            ("- one\n- two", "", 0),
            ("```\ncode\n```", "", 0),
        ];
        for (notes, summary, brief) in cases {
            assert_eq!(split(notes), (summary.to_string(), brief), "{notes}");
        }
        assert_eq!(split(&"word ".repeat(10_000)), (String::new(), 0));
    }

    #[test]
    fn another_brief_keeps_the_summary() {
        let cases = [
            ("A quiet site.", "Astro.", "A quiet site.\n\nAstro."),
            ("Rules:\n", "- one", "Rules:\n\n- one"),
            ("", "# Site", "# Site"),
            ("A quiet site.\n\n", " ", "A quiet site."),
        ];
        for (summary, brief, notes) in cases {
            assert_eq!(join(summary, brief), notes);
        }
    }

    #[test]
    fn next_is_late_then_today_then_the_top_of_to_do() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let lanes = store.lanes(project.id).unwrap();
        let blank = store.create_task(lanes[0].id.clone(), "One".into(), false).unwrap();
        let task = |id: &str, status: TaskStatus, due: Option<&str>, priority: Priority, order: i64| TaskItem {
            id: id.into(),
            status,
            due_date: due.map(str::to_string),
            priority,
            sort_order: order,
            ..blank.clone()
        };
        use Priority::*;
        use TaskStatus::*;
        let tasks = [
            task("done", Done, Some("2026-12-01"), NoPriority, 0),
            task("backlog", Backlog, None, Urgent, 0),
            task("doing", Doing, None, NoPriority, 0),
            task("second", Todo, None, Low, 1),
            task("first", Todo, None, High, 2),
            task("dated", Todo, Some("2026-12-15"), High, 3),
            task("today", Doing, Some("2026-12-10"), NoPriority, 0),
            task("late", Backlog, Some("2026-12-08"), NoPriority, 0),
            task("later", Todo, Some("2026-12-09"), Urgent, 0),
        ];
        let ids: Vec<&str> = next(&tasks, "2026-12-10").iter().map(|task| task.id.as_str()).collect();
        assert_eq!(ids, ["late", "later", "today", "dated", "first", "second"]);
        let all = parts(&lanes, &store.tasks(blank.project_id.clone()).unwrap()).len();
        assert_eq!(all, 1);
    }

    #[test]
    fn a_path_under_home_is_short() {
        let of = |path: &str| short_path(path, "/home/ada");
        assert_eq!(
            [of("/home/ada/code/web"), of("/home/adam/x"), of("/srv/web")],
            ["~/code/web", "/home/adam/x", "/srv/web"]
        );
    }
}
