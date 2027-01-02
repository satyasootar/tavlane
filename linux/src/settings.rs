//! Settings: a page over the one that is open, which is as it was when they close. The page is made from
//! `ENTRIES`, and `control` has a case for each of them, so none can be left out. A change works at once.
//! `frame` and `groups` are what it shares with a project's own settings.

use std::cell::{Cell, RefCell};
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{Lane, TaskStatus};

use crate::agents::{self, Tool};
use crate::theme::{self, Tint};
use crate::ui::{self, Glyph};
use crate::{
    A, Over, SHOW, State, assets, diagram, dialogs, history, markdown, motion, pages, palette, project_settings,
    toasts, update, wrap, zoom,
};

const REPOSITORY: &str = "https://github.com/satyasootar/tavlane";
/// The page's width under which its groups are tabs over the content.
const NARROW: i32 = 760;

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum Pane {
    #[default]
    General,
    Appearance,
    Tasks,
    Agents,
    Data,
    About,
}

pub const PANES: [(Pane, &str, &str, &str); 6] = [
    (Pane::General, "general", "General", "gear"),
    (Pane::Appearance, "appearance", "Appearance", "moon"),
    (Pane::Tasks, "tasks", "Tasks", "tasks"),
    (Pane::Agents, "agents", "Agents", "spark"),
    (Pane::Data, "data", "Data", "server"),
    (Pane::About, "about", "About", "book"),
];

/// What an entry sets or does.
#[derive(Clone, Copy, Debug, PartialEq)]
enum Is {
    Launch,
    Updates,
    Swipe,
    Planning,
    UpNext,
    Look,
    Accent,
    TextSize,
    Density,
    Theme,
    Animations,
    AppIcon,
    NewTasks,
    CardsShow,
    Backlog,
    DoneColumn,
    DoneDays,
    Command,
    Tool(usize),
    Instructions,
    Access,
    DataFile,
    Export,
    Import,
    Prototypes,
    Memory,
    Disk,
    AskDeletes,
    Backups,
    LastBackup,
    Version,
    News,
    Privacy,
    Source,
    Report,
    Licences,
}

pub struct Entry {
    pub id: &'static str,
    is: Is,
    pane: Pane,
    section: &'static str,
    pub title: &'static str,
    /// Other words to find it by, and the line of help under it.
    words: &'static str,
    help: &'static str,
}

const fn entry(
    is: Is,
    pane: Pane,
    section: &'static str,
    id: &'static str,
    title: &'static str,
    words: &'static str,
    help: &'static str,
) -> Entry {
    Entry { id, is, pane, section, title, words, help }
}

const fn tool(at: usize, words: &'static str) -> Entry {
    let tool = &agents::TOOLS[at];
    entry(Is::Tool(at), Pane::Agents, "Connect an agent", tool.id, tool.name, words, tool.help)
}

/// Every setting, once, in the order the page shows them. Names and help are the Windows app's.
pub const ENTRIES: [Entry; 46] = [
    entry(
        Is::Launch,
        Pane::General,
        "",
        "launch-page",
        "Open at start",
        "startup with page home last project",
        "What you see first.",
    ),
    entry(
        Is::AskDeletes,
        Pane::General,
        "",
        "confirm-deletes",
        "Ask before deleting",
        "confirm delete warning undo",
        "Either way you can undo it for 10 seconds.",
    ),
    entry(
        Is::Updates,
        Pane::General,
        "",
        "check-updates",
        "Check for updates",
        "upgrade new version release download install",
        "Once a day, when Tavlane starts. Nothing about you is sent.",
    ),
    entry(
        Is::Swipe,
        Pane::General,
        "Sidebar",
        "swipe",
        "Switch projects by scrolling",
        "swipe touchpad trackpad gesture space shift",
        "Scroll sideways over the sidebar, or hold Shift and scroll.",
    ),
    entry(
        Is::Planning,
        Pane::General,
        "Sidebar",
        "sidebar-planning",
        "Show modules and labels",
        "planning hide",
        "Under the pages, for one click filters.",
    ),
    entry(
        Is::UpNext,
        Pane::General,
        "Sidebar",
        "sidebar-up-next",
        "Show Up next",
        "card next item agent working hide",
        "The next task, or the one an agent is working on.",
    ),
    entry(Is::Look, Pane::Appearance, "", "appearance", "Light or dark theme", "appearance mode night system", ""),
    entry(
        Is::Accent,
        Pane::Appearance,
        "",
        "accent",
        "Accent colour",
        "colour color highlight tint project desktop blue purple pink red orange green teal gray",
        "For selection, links and live work.",
    ),
    entry(
        Is::TextSize,
        Pane::Appearance,
        "",
        "text-size",
        "Text size",
        "font larger smaller bigger zoom scale interface 80% 90% 100% 110% 125% 150%",
        "Also Ctrl with + or \u{2212}, or Ctrl and the mouse wheel.",
    ),
    entry(
        Is::Density,
        Pane::Appearance,
        "",
        "density",
        "Density",
        "spacing size compact comfortable",
        "Compact fits more on the board and list.",
    ),
    entry(
        Is::Theme,
        Pane::Appearance,
        "",
        "theme-tint",
        "Project theme",
        "color colour tint gradient sidebar window off",
        "Where the colours and grain of a project show.",
    ),
    entry(
        Is::Animations,
        Pane::Appearance,
        "",
        "animations",
        "Animations",
        "motion movement reduce transitions effects",
        "Also off when your desktop is set to show less movement.",
    ),
    entry(
        Is::AppIcon,
        Pane::Appearance,
        "",
        "app-icon",
        "App icon",
        "logo launcher dock dark light",
        "Launchers may show it only after you log in again.",
    ),
    entry(
        Is::NewTasks,
        Pane::Tasks,
        "",
        "new-task-position",
        "New tasks are added",
        "work item position order lane top bottom",
        "Where they stand in the column.",
    ),
    entry(
        Is::CardsShow,
        Pane::Tasks,
        "",
        "cards-show",
        "Cards show",
        "card type id identifier priority labels tags due date deadline module start made by",
        "What you see on the board before you open a task.",
    ),
    entry(
        Is::Backlog,
        Pane::Tasks,
        "",
        "show-backlog",
        "Backlog as the first column",
        "lane hide",
        "Off keeps it out of the board.",
    ),
    entry(
        Is::DoneColumn,
        Pane::Tasks,
        "",
        "done-display",
        "Done column",
        "lanes finished completed minimize collapse expand hide folded open hidden",
        "Folded keeps the count in sight.",
    ),
    entry(
        Is::DoneDays,
        Pane::Tasks,
        "",
        "done-window",
        "Keep done tasks for",
        "finished completed hide old stay days week month always",
        "Older ones leave the board. They stay in Insights and search.",
    ),
    entry(
        Is::Command,
        Pane::Agents,
        "",
        "command-path",
        "The tavlane command",
        "cli terminal mcp agent path install remove uninstall",
        "",
    ),
    tool(0, "mcp server agent anthropic set-up setup test check works"),
    tool(1, "openai mcp server agent set-up setup test"),
    tool(2, "google mcp server agent set-up setup test"),
    tool(3, "google agy json mcp server agent set-up setup test"),
    tool(4, "json mcp server agent set-up setup test"),
    tool(5, "github copilot visual studio code json mcp server agent set-up setup test"),
    tool(6, "github mcp server agent set-up setup test"),
    tool(7, "codeium cascade json mcp server agent set-up setup test"),
    tool(8, "json mcp server agent set-up setup test"),
    tool(9, "aws amazon json mcp server agent set-up setup test"),
    tool(10, "alibaba mcp server agent set-up setup test"),
    entry(
        Is::Instructions,
        Pane::Agents,
        "Connect an agent",
        "copy-instructions",
        "Instructions for any other AI",
        "guide help agents.md claude.md prompt copy",
        "One text that explains the command. Paste it into AGENTS.md or CLAUDE.md.",
    ),
    entry(
        Is::Access,
        Pane::Agents,
        "Connect an agent",
        "agent-access",
        "What an agent may do",
        "permission rights allowed delete safe security",
        "Over MCP: read, make, change and archive tasks, diagrams and prototypes. It can't delete, export or approve. The command can also delete, when told to with --yes. Each change is in the task's activity.",
    ),
    entry(
        Is::DataFile,
        Pane::Data,
        "",
        "show-data",
        "Where your data is",
        "location path folder sqlite database storage open size",
        "",
    ),
    entry(
        Is::Export,
        Pane::Data,
        "",
        "export",
        "Export",
        "json save copy another computer mac windows migrate",
        "One file with every project, task and design. Images and prototype files stay here.",
    ),
    entry(
        Is::Import,
        Pane::Data,
        "",
        "import",
        "Import",
        "json move restore another computer mac windows migrate replace merge",
        "From a Tavlane export. It asks before anything changes.",
    ),
    entry(
        Is::Prototypes,
        Pane::Data,
        "",
        "clear-prototype-data",
        "Prototype pages",
        "clear web view cache stored data pictures storage delete free space",
        "Pictures of prototypes, taken again as you open them.",
    ),
    entry(
        Is::Memory,
        Pane::Data,
        "",
        "resource-memory",
        "Memory in use",
        "ram usage resource",
        "The window and the core. An open prototype has programs of its own.",
    ),
    entry(
        Is::Disk,
        Pane::Data,
        "",
        "resource-disk",
        "Space on disk",
        "size storage usage resource images",
        "Your data with its images and prototypes, and the backups.",
    ),
    entry(
        Is::Backups,
        Pane::Data,
        "Backups",
        "backups",
        "Back up every day",
        "daily automatic",
        "One file next to your data. The newest 14 are kept.",
    ),
    entry(Is::LastBackup, Pane::Data, "Backups", "last-backup", "Last backup", "back up now backups show restore", ""),
    entry(Is::Version, Pane::About, "", "version", "Version", "about release update number", ""),
    entry(
        Is::News,
        Pane::About,
        "",
        "whats-new",
        "What is new",
        "release notes changelog changes",
        "The changes in each version.",
    ),
    entry(
        Is::Privacy,
        Pane::About,
        "",
        "privacy",
        "Privacy",
        "data tracking telemetry analytics policy online",
        "What is kept where, and when the app goes online.",
    ),
    entry(Is::Source, Pane::About, "", "source", "Source code", "github links website open", "On GitHub."),
    entry(
        Is::Report,
        Pane::About,
        "",
        "report",
        "Report a problem",
        "github links issue bug feedback",
        "Opens a new issue with your version filled in.",
    ),
    entry(
        Is::Licences,
        Pane::About,
        "",
        "licences",
        "Licences",
        "license mit open source trademarks legal font",
        "Of Tavlane and the parts it uses.",
    ),
];

impl Entry {
    /// `Data › Backups`.
    pub fn place(&self) -> String {
        let pane = title(self.pane);
        if self.section.is_empty() { pane.into() } else { format!("{pane} › {}", self.section) }
    }
}

fn title(pane: Pane) -> &'static str {
    PANES.iter().find(|(own, ..)| *own == pane).map_or("", |(_, _, title, _)| title)
}

/// The settings with a word that begins with each of the typed ones, those that have them in the name first.
pub fn matching(text: &str) -> Vec<&'static Entry> {
    static ALL: [Entry; ENTRIES.len()] = ENTRIES;
    if text.trim().is_empty() {
        return Vec::new();
    }
    let fits = |entry: &&Entry| {
        palette::begins(&format!("{} {} {} {}", title(entry.pane), entry.title, entry.section, entry.words), text)
    };
    let mut found: Vec<&Entry> = ALL.iter().filter(fits).collect();
    found.sort_by_key(|entry| !palette::begins(entry.title, text));
    found
}

// ---- the frame, which a project's settings have too ----

/// A group of settings: its id, its name, and its icon.
pub type Group = (&'static str, &'static str, &'static str);

/// The page's bar over a room that `groups` fills.
pub fn frame(name: &impl IsA<gtk::Widget>, beside: Option<&gtk::Widget>) -> (gtk::Box, gtk::Box) {
    let page = ui::vbox(0);
    page.add_css_class("ob-page");
    let bar = ui::hbox(8);
    bar.add_css_class("ob-page-head");
    bar.append(name);
    bar.append(&ui::spacer());
    beside.inspect(|widget| bar.append(*widget));
    page.append(&bar);
    let room = ui::hbox(0);
    room.set_vexpand(true);
    page.append(&room);
    (page, room)
}

/// The groups at the left, or as tabs over the content where there is little room, and the content, at
/// most 640 px wide. It fades in when it is of another group than before.
pub fn groups(
    app: &A,
    room: &gtk::Box,
    all: &[Group],
    at: &str,
    content: &gtk::Box,
    scroll: &str,
    go: impl Fn(&A, &'static str) + 'static,
) -> gtk::Viewport {
    let narrow = room.width().max(app.width() - 224) < NARROW;
    ui::clear(room);
    let way = if narrow { gtk::Orientation::Vertical } else { gtk::Orientation::Horizontal };
    room.set_orientation(way);
    let list = gtk::Box::new(if narrow { gtk::Orientation::Horizontal } else { gtk::Orientation::Vertical }, 1);
    list.add_css_class(if narrow { "ob-group-tabs" } else { "ob-groups" });
    let go = Rc::new(go);
    for (id, title, icon) in all.iter().copied() {
        let inside = ui::hbox(9);
        inside.append(&ui::icon(icon));
        inside.append(&ui::lbl(title, ""));
        let (a, go) = (app.clone(), go.clone());
        let button =
            ui::button(&inside, if id == at { "bare group sel" } else { "bare group" }, "", move || go(&a, id));
        button.set_widget_name(&format!("settings-tab-{id}"));
        list.append(&button);
    }
    room.append(&list);
    content.add_css_class("ob-settings");
    let view = gtk::Viewport::new(gtk::Adjustment::NONE, gtk::Adjustment::NONE);
    view.set_child(Some(&wrap::at_left(content, 752)));
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment(scroll))
        .hexpand(true)
        .vexpand(true)
        .child(&view)
        .build();
    room.append(&scroller);
    view
}

/// A row: its name with a line under it, and its control at the right.
pub fn row(title: &str, under: &impl IsA<gtk::Widget>, control: Option<gtk::Widget>) -> gtk::Box {
    let row = ui::hbox(24);
    row.add_css_class("ob-setting");
    let words = ui::vbox(1);
    words.set_valign(gtk::Align::Center);
    words.set_hexpand(true);
    words.append(&ui::lbl(title, "medium"));
    words.append(under);
    row.append(&words);
    if let Some(control) = control {
        control.set_valign(gtk::Align::Center);
        control.update_property(&[gtk::accessible::Property::Label(title)]);
        row.append(&control);
    }
    row
}

/// The line of help under a name.
pub fn help(text: &str) -> gtk::Label {
    let line = ui::wrapped(text, "dim small", 1);
    line.set_hexpand(true);
    line.set_visible(!text.is_empty());
    line
}

// ---- the page ----

pub struct Page {
    room: gtk::Box,
    search: gtk::SearchEntry,
    /// What it was made for: the group, the search, and the look.
    stamp: RefCell<String>,
    /// The entry to show and mark next.
    reveal: Cell<Option<&'static str>>,
}

pub fn open(app: &A) {
    app.open_over(Over::Settings);
}

/// The sidebar's icon and Ctrl comma: a second press closes the page.
pub fn toggle(app: &A) {
    if app.st.borrow().over == Some(Over::Settings) { app.close_over() } else { open(app) }
}

/// Opens the page at an entry, which is marked for a moment.
pub fn reveal(app: &A, entry: &Entry) {
    app.st.borrow_mut().settings_pane = entry.pane;
    open(app);
    let (a, id) = (app.clone(), entry.id);
    // The page is made with the next redraw.
    glib::timeout_add_local_once(ui::SETTLED, move || {
        let page = a.settings.borrow().clone();
        let Some(page) = page else { return };
        page.reveal.set(Some(id));
        page.stamp.take();
        page.search.set_text("");
        fill(&a, &page);
    });
}

/// Gives the keyboard to the group that is open.
pub fn focus(app: &A) {
    let (over, pane) = (app.st.borrow().over, app.st.borrow().settings_pane);
    let id = match over {
        Some(Over::Project(section)) => {
            project_settings::SECTIONS.iter().find(|(own, _)| *own == section).map_or("", |(_, (id, ..))| id)
        }
        _ => PANES.iter().find(|(own, ..)| *own == pane).map_or("", |(_, id, ..)| id),
    };
    ui::focus_named(app.over_page.upcast_ref(), &format!("settings-tab-{id}"));
}

pub fn build(app: &A) {
    let kept = app.settings.borrow().clone();
    if let Some(page) = kept {
        return fill(app, &page);
    }
    let search = gtk::SearchEntry::builder().placeholder_text("Search settings").width_chars(26).build();
    search.set_valign(gtk::Align::Center);
    search.set_search_delay(0);
    search.set_widget_name("settings-search");
    let (root, room) = frame(&ui::lbl("Settings", "strong"), Some(search.upcast_ref()));
    let page = Rc::new(Page { room, search, stamp: RefCell::default(), reveal: Cell::new(None) });
    let (a, own) = (app.clone(), Rc::downgrade(&page));
    page.search.connect_search_changed(move |_| {
        own.upgrade().inspect(|page| fill(&a, page));
    });
    page.search.connect_activate(|search| {
        let first = matching(&search.text()).first().map(|entry| format!("settings-result-{}", entry.id));
        let root = search.root().and_upcast::<gtk::Widget>();
        let row = first.zip(root).and_then(|(name, root)| ui::find_named(&root, &name));
        row.and_downcast::<gtk::Button>().inspect(|row| row.emit_clicked());
    });
    let a = app.clone();
    page.search.connect_stop_search(
        move |search| {
            if search.text().is_empty() { a.close_over() } else { search.set_text("") }
        },
    );
    let keys = gtk::EventControllerKey::new();
    let field = page.search.downgrade();
    keys.connect_key_pressed(move |_, key, _, mods| {
        if key == gdk::Key::f && mods.contains(gdk::ModifierType::CONTROL_MASK) {
            let _ = field.upgrade().is_some_and(|field| field.grab_focus());
            return glib::Propagation::Stop;
        }
        glib::Propagation::Proceed
    });
    root.add_controller(keys);
    app.over_page.append(&root);
    app.settings.replace(Some(page.clone()));
    fill(app, &page);
}

fn fill(app: &A, page: &Rc<Page>) {
    let query = page.search.text().trim().to_string();
    let (pane, stamp) = {
        let s = app.st.borrow();
        let looks = (s.appearance, s.tint, &s.pid, app.dark(), app.accent().css(), app.width() < 1100, s.text_size);
        (s.settings_pane, format!("{:?}{query}{looks:?}{}", s.settings_pane, app.width() - 224 < NARROW))
    };
    if *page.stamp.borrow() == stamp {
        return;
    }
    let before = page.stamp.replace(stamp);
    let inside = |widget: &gtk::Widget| widget.is_ancestor(&page.room);
    let focused = gtk::prelude::RootExt::focus(&app.win).filter(inside).map(|now| now.widget_name().to_string());
    app.let_go(&page.room);
    let content = ui::vbox(0);
    let at = PANES.iter().find(|(own, ..)| *own == pane).map_or("", |(_, id, ..)| id);
    let wanted = page.reveal.take();
    let mut marked = None;
    if query.is_empty() {
        if !before.starts_with(&format!("{pane:?}")) {
            app.adjustment("settings").set_value(0.0);
            content.add_css_class("ob-swap");
        }
        content.append(&ui::lbl(title(pane), "h2"));
        let mut section = "";
        for entry in ENTRIES.iter().filter(|entry| entry.pane == pane) {
            if entry.section != section {
                section = entry.section;
                content.append(&ui::lbl(section, "setting-section"));
            }
            let row = control(app, entry);
            row.set_widget_name(&format!("setting-row-{}", entry.id));
            content.append(&row);
            if wanted == Some(entry.id) {
                marked = Some(row);
            }
        }
    } else {
        results(app, &content, &query);
    }
    let all = PANES.map(|(_, id, title, icon)| (id, title, icon));
    let own = Rc::downgrade(page);
    let view =
        groups(app, &page.room, &all, if query.is_empty() { at } else { "" }, &content, "settings", move |app, id| {
            let pane = PANES.iter().find(|(_, own, ..)| *own == id).map(|(pane, ..)| *pane).unwrap_or_default();
            app.st.borrow_mut().settings_pane = pane;
            app.save_settings();
            let Some(page) = own.upgrade() else { return };
            page.search.set_text("");
            fill(app, &page);
        });
    if let Some(name) = focused.filter(|name| !name.is_empty()) {
        ui::focus_named(page.room.upcast_ref(), &name);
    }
    if let Some(row) = marked {
        row.add_css_class("ob-marked");
        glib::timeout_add_local_once(ui::SETTLED, move || {
            view.scroll_to(&row, None);
            control_in(row.upcast_ref()).inspect(|control| {
                control.grab_focus();
            });
            glib::timeout_add_local_once(Duration::from_millis(1500), move || row.remove_css_class("ob-marked"));
        });
    }
}

/// The first button or switch in a row.
fn control_in(at: &gtk::Widget) -> Option<gtk::Widget> {
    if at.is::<gtk::Button>() || at.is::<gtk::Switch>() {
        return Some(at.clone());
    }
    std::iter::successors(at.first_child(), |child| child.next_sibling()).find_map(|child| control_in(&child))
}

/// What the search finds in every group. A press opens the group with the row marked.
fn results(app: &A, content: &gtk::Box, query: &str) {
    let found = matching(query);
    let says = match found.len() {
        0 => "No setting has that name".into(),
        count => history::counted(count as i64, "setting"),
    };
    content.append(&ui::lbl(&says, "h2"));
    for entry in found {
        let inside = ui::hbox(12);
        let name = ui::lbl(entry.title, "medium");
        name.set_hexpand(true);
        inside.append(&name);
        inside.append(&ui::lbl(&entry.place(), "faint small"));
        inside.append(&ui::glyph(Glyph::Icon("chevron"), 14));
        let a = app.clone();
        let row = ui::button(&inside, "bare result", "", move || reveal(&a, entry));
        row.set_widget_name(&format!("settings-result-{}", entry.id));
        content.append(&row);
    }
}

// ---- the controls ----

/// Changes the state, writes it down, and draws what it changes.
fn set(app: &A, change: impl FnOnce(&mut State)) {
    change(&mut app.st.borrow_mut());
    app.save_settings();
    app.refresh();
}

fn switch(app: &A, name: &str, on: bool, change: impl Fn(&A, bool) + 'static) -> gtk::Widget {
    let switch = gtk::Switch::builder().active(on).valign(gtk::Align::Center).build();
    switch.set_widget_name(&format!("setting-{name}"));
    let a = app.clone();
    switch.connect_active_notify(move |switch| change(&a, switch.is_active()));
    switch.upcast()
}

/// One of two or three, side by side.
fn segments(app: &A, options: &[&'static str], at: usize, change: impl Fn(&mut State, usize) + 'static) -> gtk::Widget {
    let holder = ui::hbox(0);
    pages::segments(app, &holder, options, at, change);
    holder.upcast()
}

/// One of several: a button with the chosen one, which opens the others under it.
pub fn choice(
    app: &A,
    name: &str,
    options: Vec<(Option<Glyph>, String)>,
    at: usize,
    change: impl Fn(&A, usize) + 'static,
) -> gtk::Widget {
    let options = Rc::new(options);
    let show = {
        let options = options.clone();
        move |button: &gtk::Button, at: usize| {
            let inside = ui::hbox(6);
            let (glyph, text) = &options[at];
            glyph.inspect(|glyph| inside.append(&ui::glyph(*glyph, 14)));
            inside.append(&ui::lbl(text, ""));
            inside.append(&ui::glyph(Glyph::Icon("chevron-down"), 12));
            button.set_child(Some(&inside));
        }
    };
    let button = ui::button(&ui::hbox(0), "pill", "", || {});
    button.set_widget_name(name);
    show(&button, at);
    let (a, now, change, show) = (app.clone(), Rc::new(Cell::new(at)), Rc::new(change), Rc::new(show));
    button.connect_clicked(move |button| {
        let pop = ui::popover("ob-menu");
        let list = ui::vbox(0);
        for (index, (glyph, text)) in options.iter().enumerate() {
            let line = ui::hbox(8);
            glyph.inspect(|glyph| line.append(&ui::glyph(*glyph, 14)));
            let name = ui::lbl(text, "");
            name.set_hexpand(true);
            line.append(&name);
            if now.get() == index {
                line.append(&ui::icon("check"));
            }
            let (a, weak, now, change) = (a.clone(), pop.downgrade(), now.clone(), change.clone());
            let (show, at) = (show.clone(), button.clone());
            list.append(&ui::button(&line, "bare menu-item", "", move || {
                weak.upgrade().iter().for_each(ui::shut);
                now.set(index);
                show(&at, index);
                change(&a, index);
            }));
        }
        pop.set_child(Some(&list));
        ui::show_at(&a, &pop, button, button.width(), button.height() + 4, gtk::PositionType::Bottom);
        pop.set_halign(gtk::Align::End);
    });
    button.upcast()
}

fn press(text: &str, name: &str, run: impl Fn() + 'static) -> gtk::Button {
    let button = ui::text_button(text, "pill", run);
    button.set_widget_name(&format!("setting-{name}"));
    button
}

fn web(app: &A, text: &str, entry: &Entry, address: String) -> gtk::Widget {
    let a = app.clone();
    let button = press(text, entry.id, move || {
        markdown::open_address(&a, &address);
    });
    button.upcast()
}

/// The row of an entry.
fn control(app: &A, entry: &Entry) -> gtk::Box {
    let s = app.st.borrow();
    let own = |control: gtk::Widget| row(entry.title, &help(entry.help), Some(control));
    let id = entry.id;
    let a = app.clone();
    match entry.is {
        Is::Launch => {
            own(segments(app, &["Last project", "Home"], usize::from(s.launch_home), |s, at| s.launch_home = at == 1))
        }
        Is::Updates if update::packaged() => {
            row(entry.title, &help("New versions come with your system's updates."), None)
        }
        Is::Updates => {
            let both = ui::hbox(12);
            both.append(&press("Check now", "check-updates-now", move || update::check(&a, false)));
            both.append(&switch(app, id, s.updates, |a, on| set(a, |s| s.updates = on)));
            own(both.upcast())
        }
        Is::Swipe => own(switch(app, id, s.swipe, |a, on| set(a, |s| s.swipe = on))),
        Is::Planning => own(switch(app, id, s.planning, |a, on| set(a, |s| s.planning = on))),
        Is::UpNext => own(switch(app, id, s.up_next, |a, on| set(a, |s| s.up_next = on))),
        Is::Look => looks(app, s.appearance),
        Is::Accent => {
            let color = |choice: &str| match choice {
                "project" => s
                    .projects
                    .iter()
                    .find(|p| p.id == s.pid)
                    .map_or(ui::color("blue"), |p| theme::label(&p.color, app.dark())),
                "system" => app.system_accent(),
                other => theme::label(other, app.dark()),
            };
            let options = ACCENTS.iter().map(|(id, name)| (Some(Glyph::Dot(color(id))), name.to_string())).collect();
            let at = ACCENTS.iter().position(|(id, _)| *id == s.accent).unwrap_or(0);
            own(choice(app, "setting-accent", options, at, |a, at| set(a, |s| s.accent = ACCENTS[at].0.into())))
        }
        Is::TextSize => {
            let options = zoom::STEPS.iter().map(|size| (None, format!("{size}%"))).collect();
            let at = zoom::STEPS.iter().position(|size| *size == s.text_size).unwrap_or(2);
            own(choice(app, "setting-text-size", options, at, |a, at| zoom::set(a, zoom::STEPS[at])))
        }
        Is::Density => {
            own(segments(app, &["Compact", "Comfortable"], usize::from(!s.dense), |s, at| s.dense = at == 0))
        }
        Is::Theme => {
            let both = ui::hbox(8);
            let at = Tint::ALL.iter().position(|(tint, ..)| *tint == s.tint).unwrap_or(0);
            both.append(&segments(app, &["Window", "Sidebar", "Off"], at, |s, at| s.tint = Tint::ALL[at].0));
            let edit = press("Edit theme", "edit-theme", move || {
                a.project().inspect(|project| dialogs::edit_theme(&a, project));
            });
            edit.set_sensitive(!s.pid.is_empty());
            both.append(&edit);
            if s.pid.is_empty() {
                both.set_tooltip_text(Some("Open a project first"));
            }
            own(both.upcast())
        }
        Is::Animations => own(switch(app, id, s.animations, |a, on| {
            motion::allow(on);
            set(a, |s| s.animations = on);
        })),
        Is::AppIcon => own(app_icon(app, &s.icon)),
        Is::NewTasks => own(segments(app, &["At the top", "At the bottom"], usize::from(!s.new_on_top), |s, at| {
            s.new_on_top = at == 0
        })),
        Is::CardsShow => {
            let button = press("Choose", id, || {});
            button.connect_clicked(move |button| {
                let list = ui::vbox(2);
                for (index, title) in SHOW.iter().enumerate() {
                    let on = a.st.borrow().show[index];
                    pages::check(&a, &list, title, on, move |s, on| s.show[index] = on);
                }
                let pop = ui::popover("ob-pop");
                pop.set_child(Some(&list));
                ui::show_at(&a, &pop, button, button.width(), button.height() + 4, gtk::PositionType::Bottom);
                pop.set_halign(gtk::Align::End);
            });
            own(button.upcast())
        }
        Is::Backlog => own(switch(app, id, s.backlog_column, |a, on| set(a, |s| s.backlog_column = on))),
        Is::DoneColumn => own(segments(app, &["Folded", "Open", "Hidden"], s.done_shows.min(2).into(), |s, at| {
            s.done_shows = at as u8;
            // It counts for every Done lane, also one that was folded or opened by hand.
            let done: Vec<&Lane> = s.lanes.iter().filter(|lane| lane.status == TaskStatus::Done).collect();
            s.folded.retain(|id, _| done.iter().all(|lane| lane.id != *id));
        })),
        Is::DoneDays => {
            const DAYS: [i64; 3] = [7, 30, 0];
            let at = DAYS.iter().position(|days| *days == s.done_days).unwrap_or(1);
            own(segments(app, &["A week", "A month", "Always"], at, |s, at| s.done_days = DAYS[at]))
        }
        Is::Command => command(app),
        Is::Tool(at) => tool_row(app, &agents::TOOLS[at]),
        Is::Instructions => own(press("Copy", id, move || copy(&a, &agents::guide(), "Instructions copied")).upcast()),
        Is::Access => row(entry.title, &help(entry.help), None),
        Is::DataFile => {
            let line = path_line(&app.store_path);
            let open = press("Open folder", id, move || {
                let file = gio::File::for_path(&a.store_path);
                gtk::FileLauncher::new(Some(&file)).open_containing_folder(
                    Some(&a.win),
                    gio::Cancellable::NONE,
                    |_| {},
                );
            });
            row(entry.title, &line, Some(open.upcast()))
        }
        Is::Export => own(press("Export", id, move || dialogs::export(&a, None)).upcast()),
        Is::Import => own(press("Import", id, move || dialogs::import(&a)).upcast()),
        Is::Prototypes => {
            let folder = diagram::picture_file("x").with_file_name("");
            let line = help(entry.help);
            measured(&line, entry.help, vec![folder.clone()]);
            let (own, says) = (line.clone(), entry.help);
            let clear = press("Clear", id, move || {
                if folder.is_dir()
                    && let Err(error) = std::fs::remove_dir_all(&folder)
                {
                    return a.error(&format!("{}: {error}", folder.display()));
                }
                toasts::show(&a, "Pictures of prototypes cleared", None);
                own.set_text(says);
            });
            row(entry.title, &line, Some(clear.upcast()))
        }
        Is::Memory => {
            let now = ui::lbl(&size(memory()), "");
            now.set_widget_name("resource-memory");
            // Read only while it is on screen.
            let weak = now.downgrade();
            glib::timeout_add_seconds_local(2, move || {
                let Some(now) = weak.upgrade().filter(|now| now.root().is_some()) else {
                    return glib::ControlFlow::Break;
                };
                if now.is_mapped() {
                    now.set_text(&size(memory()));
                }
                glib::ControlFlow::Continue
            });
            own(now.upcast())
        }
        Is::Disk => {
            let now = ui::lbl("", "");
            let store = Path::new(&app.store_path);
            let beside = |name: &str| store.with_file_name(name);
            let end = |end: &str| PathBuf::from(format!("{}{end}", app.store_path));
            let all = vec![store.into(), end("-wal"), beside("Screenshots"), beside("Prototypes"), app.backups()];
            weigh(&now, all, size);
            own(now.upcast())
        }
        Is::AskDeletes => own(switch(app, id, s.ask_deletes, |a, on| set(a, |s| s.ask_deletes = on))),
        Is::Backups => own(switch(app, id, s.backups, |a, on| set(a, |s| s.backups = on))),
        Is::LastBackup => {
            let line = help(&last_backup(app));
            let both = ui::hbox(8);
            let (b, own) = (app.clone(), line.clone());
            both.append(&press("Back up now", "back-up-now", move || {
                if b.write_backup("") {
                    own.set_text(&last_backup(&b));
                    toasts::show(&b, "Backed up just now", None);
                } else {
                    b.error("The backup could not be written.");
                }
            }));
            both.append(&press("Show backups", "show-backups", move || {
                let folder = a.backups();
                let _ = std::fs::create_dir_all(&folder);
                let launcher = gtk::FileLauncher::new(Some(&gio::File::for_path(folder)));
                launcher.launch(Some(&a.win), gio::Cancellable::NONE, |_| {});
            }));
            row(entry.title, &line, Some(both.upcast()))
        }
        Is::Version => version(app),
        Is::News => own(web(app, "Read", entry, format!("{REPOSITORY}/releases"))),
        Is::Privacy => own(web(app, "Read", entry, format!("{REPOSITORY}/blob/main/PRIVACY.md"))),
        Is::Source => own(web(app, "Open", entry, REPOSITORY.into())),
        Is::Report => {
            let desktop = std::env::var("XDG_CURRENT_DESKTOP").unwrap_or_default();
            let about = format!("\n\nTavlane {}, Linux {desktop}", update::version());
            let about = glib::Uri::escape_string(&about, None, false);
            own(web(app, "Report", entry, format!("{REPOSITORY}/issues/new?body={about}")))
        }
        Is::Licences => own(web(app, "Read", entry, format!("{REPOSITORY}/blob/main/LICENSE"))),
    }
}

const ACCENTS: [(&str, &str); 11] = [
    ("project", "Project colour"),
    ("system", "Desktop accent"),
    ("indigo", "Indigo"),
    ("blue", "Blue"),
    ("purple", "Violet"),
    ("pink", "Pink"),
    ("red", "Red"),
    ("orange", "Orange"),
    ("green", "Green"),
    ("teal", "Teal"),
    ("graphite", "Gray"),
];

pub fn copy(app: &A, text: &str, says: &str) {
    app.win.clipboard().set_text(text);
    toasts::show(app, says, None);
}

/// Light, dark, and the system's as three cards with a small picture of the window.
fn looks(app: &A, now: u8) -> gtk::Box {
    let line = ui::hbox(12);
    line.set_homogeneous(true);
    line.add_css_class("ob-looks");
    line.update_property(&[gtk::accessible::Property::Label("Light or dark theme")]);
    for (look, name) in [(1u8, "Light"), (2, "Dark"), (0, "System")] {
        let card = ui::vbox(0);
        let picture = gtk::DrawingArea::builder().content_height(74).build();
        picture.set_draw_func(move |_, cr, width, height| {
            let (w, h) = (f64::from(width), f64::from(height));
            let ink = |name: &str, dark: bool| {
                let color = theme::tone(name, dark);
                cr.set_source_rgb(color.0, color.1, color.2);
            };
            let dark = look == 2;
            // Rounded where the card is, and square at its foot.
            ui::rrect(cr, 0.0, 0.0, w, h + 8.0, 7.0);
            cr.clip();
            ink("window", dark);
            let _ = cr.paint();
            let x = (w * 0.32).round();
            let page = |dark: bool| {
                ui::rrect(cr, x + 0.5, 10.5, w - x + 8.0, h, 6.0);
                ink("page", dark);
                let _ = cr.fill_preserve();
                ink(if look == 0 { "strong" } else { "line" }, dark);
                cr.set_line_width(1.0);
                let _ = cr.stroke();
            };
            page(dark);
            if look == 0 {
                cr.rectangle((x + (w - x) * 0.4).round(), 0.0, w, h);
                cr.clip();
                page(true);
            }
        });
        card.append(&picture);
        let title = ui::lbl(name, "");
        title.add_css_class("ob-look-name");
        card.append(&title);
        let a = app.clone();
        let class = if look == now { "look on" } else { "look" };
        let button = ui::button(&card, class, "", move || set(&a, |s| s.appearance = look));
        button.set_widget_name(&format!("setting-appearance-{}", name.to_lowercase()));
        button.update_state(&[gtk::accessible::State::Selected(Some(look == now))]);
        line.append(&button);
    }
    line
}

/// The app icons the binary carries: choosing one writes it where launchers look.
fn app_icon(app: &A, now: &str) -> gtk::Widget {
    let now = if now.is_empty() { assets::DEFAULT_ICON } else { now };
    let at = assets::ICONS.iter().position(|(name, _)| *name == now).unwrap_or(0);
    let holder = ui::hbox(0);
    let a = app.clone();
    pages::segments(app, &holder, &["Dark", "Light"], at, move |s, at| {
        let name = assets::ICONS[at].0;
        match assets::set_icon(name) {
            Ok(()) => s.icon = name.into(),
            Err(error) => {
                let (a, why) = (a.clone(), format!("Couldn't write {}: {error}", assets::icon_path().display()));
                glib::idle_add_local_once(move || a.error(&why));
            }
        }
    });
    holder.upcast()
}

// ---- agents ----

/// Whether the command is there and who used it last, over its path with what changes that.
fn command(app: &A) -> gtk::Box {
    let whole = ui::vbox(0);
    let state = help("");
    state.set_visible(true);
    state.set_widget_name("setting-agent-state");
    whole.append(&state);
    let holder = ui::vbox(0);
    whole.append(&holder);
    show_command(app, &state, &holder);
    whole
}

fn show_command(app: &A, state: &gtk::Label, holder: &gtk::Box) {
    let found = agents::installed();
    let says = match &found {
        Some((_, true)) => "The tavlane command is installed.",
        Some(_) => "The tavlane command is installed, but terminals don't find it: its folder is not on your PATH.",
        None => "The tavlane command is not installed. The set-ups below work without it.",
    };
    let last = tavlane_core::ffi::call(&app.store, "last_agent", &serde_json::json!({}));
    let used = match (last["ok"]["actor"].as_str(), last["ok"]["at"].as_i64()) {
        (Some(actor), Some(at)) => format!("{actor} last used it {}.", history::ago(at)),
        _ => "No agent has used it so far.".into(),
    };
    state.set_text(&format!("{says} {used}"));
    let buttons = ui::hbox(8);
    let change = |text: &str, name: &str, run: fn() -> Result<String, String>| {
        let (a, state, holder) = (app.clone(), state.clone(), holder.clone());
        press(text, name, move || match run() {
            Ok(says) => {
                toasts::show(&a, &says, None);
                a.let_go(&holder);
                show_command(&a, &state, &holder);
                ui::focus_named(holder.upcast_ref(), "setting-command-path");
            }
            Err(why) => a.error(&why),
        })
    };
    let install = || agents::install().map(|needs| needs.unwrap_or("The command is installed".into()));
    if found.is_some() {
        let ready = ui::hbox(6);
        ready.add_css_class("ob-ready");
        ready.append(&ui::icon("check"));
        ready.append(&ui::lbl("Installed", ""));
        buttons.append(&ready);
        if agents::link().is_some() {
            buttons.append(&change("Remove", "command-remove", || {
                let Some(link) = agents::link() else { return Ok("The command is removed".into()) };
                let removed = std::fs::remove_file(&link).map_err(|error| format!("{}: {error}", link.display()));
                removed.map(|()| "The command is removed".into())
            }));
        }
    }
    let again = if found.is_some() { "Install again" } else { "Install" };
    buttons.append(&change(again, "command-path", install));
    ui::clear(holder);
    let path = path_line(&agents::command().to_string_lossy());
    holder.append(&row("The tavlane command", &path, Some(buttons.upcast())));
}

/// A path in the code font, from the home folder on.
fn path_line(path: &str) -> gtk::Label {
    let line = ui::wrapped(&crate::overview::short_path(path, &glib::home_dir().to_string_lossy()), "dim mono", 1);
    line.set_wrap_mode(gtk::pango::WrapMode::Char);
    line.set_selectable(true);
    // Chosen with the pointer; Tab goes on to the buttons.
    line.set_focusable(false);
    line.set_hexpand(true);
    line
}

/// A tool agents run in: its letter, its name over how it stands, Test, and its set-up to copy.
fn tool_row(app: &A, tool: &'static Tool) -> gtk::Box {
    let line = ui::hbox(12);
    line.add_css_class("ob-setting");
    let letter = ui::lbl(tool.letter, "tool-letter");
    letter.set_xalign(0.5);
    letter.set_valign(gtk::Align::Center);
    line.append(&letter);
    let words = ui::vbox(1);
    words.set_valign(gtk::Align::Center);
    words.set_hexpand(true);
    words.append(&ui::lbl(tool.name, "medium"));
    let state = gtk::Box::builder().spacing(5).accessible_role(gtk::AccessibleRole::Status).build();
    words.append(&state);
    line.append(&words);
    let say = {
        let state = state.clone();
        move |icon: Option<&'static str>, class: &str, text: &str| {
            ui::clear(&state);
            state.set_css_classes(&[class]);
            icon.inspect(|icon| state.append(&ui::glyph(Glyph::Icon(icon), 13)));
            let words = ui::wrapped(text, "small", 1);
            words.set_hexpand(true);
            state.append(&words);
        }
    };
    if tool.is_set_up() {
        say(Some("check"), "ob-ready", "Set up")
    } else {
        say(None, "ob-dim", tool.help)
    }

    let test = ui::text_button("Test", "bare", || {});
    test.set_widget_name(&format!("setting-test-{}", tool.id));
    let a = app.clone();
    test.connect_clicked(move |test| {
        test.set_sensitive(false);
        let (store, say, test) = (a.store_path.clone(), say.clone(), test.clone());
        glib::spawn_future_local(async move {
            let ran = gio::spawn_blocking(move || agents::test(&store)).await;
            let name = if tool.id == "cursor" { "Cursor" } else { tool.name };
            match ran.unwrap_or_else(|_| Err("The test stopped.".into())) {
                Err(why) => say(Some("alert"), "ob-late", &why),
                Ok(count) if tool.is_set_up() => {
                    say(Some("check"), "ob-ready", &format!("Works: {name} can see {count}"))
                }
                Ok(_) => {
                    let text =
                        format!("The command works, but {name} is not set up yet. Copy the set-up. {}", tool.help);
                    say(Some("alert"), "ob-today", &text)
                }
            }
            test.set_sensitive(true);
            test.grab_focus();
        });
    });
    let a = app.clone();
    let copy = press("Copy set-up", &format!("copy-mcp-{}", tool.id), move || {
        copy(&a, &tool.set_up(), &format!("Set-up for {} copied. {}", tool.name, tool.help));
    });
    copy.set_tooltip_text(Some(tool.help));
    for (button, does) in [(&test, "Test"), (&copy, "Copy the set-up for")] {
        button.set_valign(gtk::Align::Center);
        button.update_property(&[gtk::accessible::Property::Label(&format!("{does} {}", tool.name))]);
        line.append(button);
    }
    line
}

// ---- data and about ----

fn last_backup(app: &A) -> String {
    let files = std::fs::read_dir(app.backups()).into_iter().flatten().flatten();
    let json = files.filter(|file| file.path().extension().is_some_and(|end| end == "json"));
    let newest = json.filter_map(|file| file.metadata().ok()?.modified().ok()).max();
    let at = newest.and_then(|at| at.duration_since(std::time::UNIX_EPOCH).ok());
    at.map_or("None so far".into(), |at| ui::stamp(at.as_millis() as i64))
}

/// How much memory the app has now.
fn memory() -> u64 {
    let status = std::fs::read_to_string("/proc/self/status").unwrap_or_default();
    let line = status.lines().find_map(|line| line.strip_prefix("VmRSS:"));
    line.and_then(|line| line.split_whitespace().next()?.parse::<u64>().ok()).unwrap_or(0) * 1024
}

fn size(bytes: u64) -> String {
    match bytes {
        0..1024 => format!("{bytes} bytes"),
        1024..1_048_576 => format!("{} KB", bytes / 1024),
        _ if bytes < 1 << 30 => format!("{:.1} MB", bytes as f64 / 1_048_576.0),
        _ => format!("{:.1} GB", bytes as f64 / 1_073_741_824.0),
    }
}

/// The size of a file, or of a folder with everything in it; a link is not followed.
fn weight(path: &Path) -> u64 {
    let Ok(about) = std::fs::symlink_metadata(path) else { return 0 };
    if !about.is_dir() {
        return about.len();
    }
    std::fs::read_dir(path).into_iter().flatten().flatten().map(|file| weight(&file.path())).sum()
}

/// Writes how much some files take together, counted off the main thread.
fn weigh(line: &gtk::Label, files: Vec<PathBuf>, says: impl FnOnce(u64) -> String + 'static) {
    let line = line.clone();
    glib::spawn_future_local(async move {
        let all = gio::spawn_blocking(move || files.iter().map(|file| weight(file)).sum()).await;
        line.set_text(&says(all.unwrap_or(0)));
    });
}

fn measured(line: &gtk::Label, help: &'static str, files: Vec<PathBuf>) {
    weigh(line, files, move |all| if all == 0 { help.into() } else { format!("{} They take {}.", help, size(all)) });
}

/// About's first row: the icon, the name with the version, and one sentence.
fn version(app: &A) -> gtk::Box {
    let line = ui::hbox(14);
    line.add_css_class("ob-about");
    let icon = assets::ICONS.iter().find(|(name, _)| *name == assets::DEFAULT_ICON).map(|(_, png)| *png);
    let icon = icon.and_then(|png| gdk::Texture::from_bytes(&glib::Bytes::from_static(png)).ok());
    let picture = gtk::Image::from_paintable(icon.as_ref());
    picture.set_pixel_size(48);
    picture.set_accessible_role(gtk::AccessibleRole::Presentation);
    line.append(&picture);
    let words = ui::vbox(2);
    words.set_valign(gtk::Align::Center);
    words.set_hexpand(true);
    let name = ui::lbl(&format!("Tavlane {}", update::version()), "module-name");
    name.set_widget_name("about-version");
    words.append(&name);
    words.append(&ui::wrapped("Free and open source. Your data never leaves this computer.", "dim", 1));
    line.append(&words);
    let a = app.clone();
    let check = press("Check for updates", "check-now", move || update::check(&a, false));
    check.set_valign(gtk::Align::Center);
    line.append(&check);
    line
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_setting_is_there_once_in_groups_that_stay_together() {
        let mut ids: Vec<&str> = ENTRIES.iter().map(|entry| entry.id).collect();
        ids.sort();
        ids.dedup();
        assert_eq!(ids.len(), ENTRIES.len());
        let mut places: Vec<String> = ENTRIES.iter().map(Entry::place).collect();
        places.dedup();
        let count = places.len();
        places.sort();
        places.dedup();
        assert_eq!(places.len(), count, "a section is in two places");
        let tools = ENTRIES.iter().filter(|entry| matches!(entry.is, Is::Tool(_))).count();
        assert_eq!(tools, agents::TOOLS.len());
        assert!(PANES.iter().all(|(pane, ..)| ENTRIES.iter().any(|entry| entry.pane == *pane)));
    }

    #[test]
    fn the_search_finds_a_setting_by_its_name_first_then_by_other_words() {
        let ids = |text: &str| matching(text).iter().map(|entry| entry.id).collect::<Vec<_>>();
        assert_eq!(ids("back up")[0], "backups");
        assert!(ids("ram").contains(&"resource-memory"));
        assert_eq!(ids("theme")[..2], ["appearance", "theme-tint"]);
        assert!(ids("").is_empty() && ids("zzz").is_empty());
    }

    #[test]
    fn sizes_read_as_people_write_them() {
        assert_eq!([12, 2048, 5_452_595].map(size), ["12 bytes", "2 KB", "5.2 MB"]);
    }
}
