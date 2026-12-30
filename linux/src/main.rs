//! Tavlane for Linux: a GTK 4 window over the same Rust core as the Mac app.
//!
//! The window is drawn from the store after each change (`App::refresh`): the store is the only state
//! that matters. The sidebar, the page, and the panel each keep a key of what they show and are built
//! again only when it changes; the Board and the List then replace single cards and rows. Started with arguments, the same
//! executable is the `tavlane` agent command and never opens a display.

mod assets;
mod dialogs;
mod gantt;
mod icons;
mod lines;
mod markdown;
mod menu;
mod motion;
mod pages;
mod panel;
mod pickers;
mod progress;
mod sidebar;
mod theme;
mod ui;
mod update;

use std::cell::{Cell, RefCell};
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::Arc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{
    CoreError, Lane, Module, Pin, PinKind, Priority, Project, ProjectStore, TaskItem, TaskKind, TaskLabel, TaskStatus,
};

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum View {
    Home,
    Overview,
    #[default]
    Items,
    Modules,
    Labels,
    Archived,
}

/// How the Work items page lays its items out.
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum Layout {
    #[default]
    Kanban,
    List,
    Gantt,
}

impl Layout {
    pub const ALL: [(Layout, &'static str, &'static str); 3] =
        [(Layout::Kanban, "kanban", "Board"), (Layout::List, "list", "List"), (Layout::Gantt, "gantt", "Timeline")];
}

/// The Filters menu: a work item passes when it matches every part that is set.
#[derive(Clone, Debug, PartialEq, Default)]
pub struct Filter {
    pub kinds: Vec<TaskKind>,
    pub priorities: Vec<Priority>,
    pub labels: Vec<String>,
    pub module: Option<String>,
}

impl Filter {
    pub fn module(id: &str) -> Filter {
        Filter { module: Some(id.to_string()), ..Filter::default() }
    }

    pub fn label(id: &str) -> Filter {
        Filter { labels: vec![id.to_string()], ..Filter::default() }
    }

    pub fn active(&self) -> bool {
        *self != Filter::default()
    }

    pub fn matches(&self, task: &TaskItem) -> bool {
        (self.kinds.is_empty() || self.kinds.contains(&task.kind))
            && (self.priorities.is_empty() || self.priorities.contains(&task.priority))
            && (self.labels.is_empty() || self.labels.iter().any(|id| task.label_ids.contains(id)))
            && self.module.as_ref().is_none_or(|id| task.module_id.as_ref() == Some(id))
    }
}

#[derive(Default)]
pub struct State {
    pub projects: Vec<Project>,
    /// The current project's id; empty when there are no projects.
    pub pid: String,
    pub view: View,
    pub layout: Layout,
    /// The Modules page shows one module a row instead of cards.
    pub modules_list: bool,
    pub filter: Filter,
    pub lanes: Vec<Lane>,
    pub tasks: Vec<TaskItem>,
    pub labels: Vec<TaskLabel>,
    pub modules: Vec<Module>,
    pub pins: Vec<Pin>,
    pub selected: Option<String>,
    pub history_tab: bool,
    pub sidebar: bool,
    /// 0 follows the system, 1 light, 2 dark.
    pub appearance: u8,
    pub accent: String,
    /// What cards show: id, priority, due date, labels, module.
    pub show: [bool; 5],
    pub backlog_column: bool,
    pub dense: bool,
    /// Solid cards instead of the default glass ones, which let the theme show through, as on the Mac.
    pub solid: bool,
    /// Done lanes show items finished in this many days; 0 shows all.
    pub done_days: i64,
    /// The app icon chosen in Settings, like `tavlane-dark`.
    pub icon: String,
    /// Look for a new version once a day, and the day it last looked (`2026-12-22`).
    pub updates: bool,
    pub checked: String,
    /// Movement, on unless this or the desktop's own setting is off.
    pub animations: bool,
    /// Where a project's theme shows.
    pub tint: theme::Tint,
    /// The sidebar lists modules and labels, and shows the agent at work or what is next.
    pub planning: bool,
    pub up_next: bool,
    /// The window is narrow (half a screen in a tiling layout): less sits side by side.
    pub compact: bool,
    pub version: i64,
}

impl State {
    /// The current project's work items in a module.
    pub fn module_tasks(&self, id: &str) -> Vec<&TaskItem> {
        self.tasks.iter().filter(|task| task.module_id.as_deref() == Some(id)).collect()
    }

    /// Hidden by Ctrl S, and in a narrow window: then it is the strip of icons.
    pub fn sidebar_shown(&self) -> bool {
        self.sidebar && !self.compact
    }
}

pub struct App {
    pub store: Arc<ProjectStore>,
    pub store_path: String,
    pub win: gtk::ApplicationWindow,
    pub sidebar: gtk::Box,
    /// The path in the title strip: the project and the page.
    path: gtk::Box,
    /// The three lines at the left of the title strip.
    pub menu: gtk::MenuButton,
    pub page: gtk::Box,
    pub panel: gtk::Box,
    pub st: RefCell<State>,
    /// Scroll positions by name, so a rebuilt board stays where it was.
    pub scroll: RefCell<HashMap<String, gtk::Adjustment>>,
    /// What the task panel last showed; it is rebuilt only when this changes, so typing survives.
    pub panel_key: RefCell<Option<panel::Key>>,
    /// What the sidebar and the page were last built from: they are built again only when it changes.
    pub sidebar_key: RefCell<String>,
    pub page_key: RefCell<String>,
    /// The lanes of the open Board or List: a change to a task replaces its card or row, not the page.
    pub groups: RefCell<Option<pages::Groups>>,
    /// The Overview's description field and its project, while that page shows: the page isn't
    /// rebuilt while the field has focus, so typing survives.
    pub overview: RefCell<Option<(String, gtk::TextView)>>,
    /// A project as the theme editor has it now, shown in place of the stored one until it closes.
    /// A project that isn't created yet has no id.
    pub preview: RefCell<Option<Project>>,
    css: gtk::CssProvider,
    last_css: RefCell<String>,
    pending: Cell<bool>,
    system: Option<gio::Settings>,
}

pub type A = Rc<App>;

fn settings_path() -> PathBuf {
    glib::user_config_dir().join("Tavlane/settings")
}

impl App {
    pub fn task(&self, id: &str) -> Option<TaskItem> {
        self.st.borrow().tasks.iter().find(|t| t.id == id).cloned()
    }

    pub fn project(&self) -> Option<Project> {
        let s = self.st.borrow();
        s.projects.iter().find(|p| p.id == s.pid).cloned()
    }

    pub fn dark(&self) -> bool {
        match self.st.borrow().appearance {
            1 => false,
            2 => true,
            _ => self.system.as_ref().is_some_and(|s| s.string("color-scheme") == "prefer-dark"),
        }
    }

    /// The accent color: the chosen one, or the desktop's for `system`.
    /// The accent brought to where it reads on the page: the chosen one, the project's, or the desktop's.
    pub fn accent(&self) -> ui::Rgb {
        let dark = self.dark();
        let chosen = self.st.borrow().accent.clone();
        let color = match chosen.as_str() {
            "system" => self.system_accent(),
            "project" => self.project().map_or(theme::tone("blue", dark), |p| ui::Rgb::token(&p.color)),
            "blue" => theme::tone("blue", dark),
            other => ui::Rgb::token(other),
        };
        theme::readable(color, theme::tone("page", dark), dark)
    }

    /// The desktop's accent color (GNOME 47 and later); blue where there is none.
    pub fn system_accent(&self) -> ui::Rgb {
        let desktop = self
            .system
            .as_ref()
            .filter(|s| s.settings_schema().is_some_and(|schema| schema.has_key("accent-color")))
            .map(|s| s.string("accent-color").to_string());
        ui::Rgb::token(desktop.as_deref().unwrap_or("blue"))
    }

    /// Loads the colors again, for the stored project or the one being previewed.
    pub fn restyle(&self) {
        let dark = self.dark();
        ui::set_dark(dark);
        let pid = self.st.borrow().pid.clone();
        let shown = self.preview.borrow().clone().filter(|p| p.id.is_empty() || p.id == pid).or_else(|| self.project());
        let settings = gtk::Settings::default();
        // A high contrast desktop has no project themes.
        let plain =
            settings.as_ref().and_then(|s| s.gtk_theme_name()).is_some_and(|name| name.contains("HighContrast"));
        let tint = if plain { theme::Tint::Off } else { self.st.borrow().tint };
        let css = theme::stylesheet(shown.as_ref(), dark, self.accent(), tint);
        if *self.last_css.borrow() != css {
            self.css.load_from_string(&css);
            if let Some(settings) = settings {
                settings.set_gtk_application_prefer_dark_theme(dark);
            }
            self.last_css.replace(css);
        }
    }

    pub fn adjustment(&self, name: &str) -> gtk::Adjustment {
        self.scroll.borrow_mut().entry(name.to_string()).or_default().clone()
    }

    pub fn error(&self, message: &str) {
        gtk::AlertDialog::builder().message(message).modal(true).build().show(Some(&self.win));
    }

    /// Shows a failed store call, or redraws after one that worked.
    pub fn act<T>(self: &Rc<Self>, result: Result<T, CoreError>) -> Option<T> {
        match result {
            Ok(value) => {
                self.refresh();
                Some(value)
            }
            Err(error) => {
                self.error(&error.to_string());
                None
            }
        }
    }

    /// Redraws on the next idle. Deferred so several changes draw once, and so a field that saves
    /// as it loses focus during a redraw can't start a second one inside the first.
    pub fn refresh(self: &Rc<Self>) {
        if self.pending.replace(true) {
            return;
        }
        let app = self.clone();
        glib::idle_add_local_once(move || app.rebuild());
    }

    fn reload(&self) {
        let mut s = self.st.borrow_mut();
        s.projects = self.store.projects(false).unwrap_or_default();
        if !s.projects.iter().any(|p| p.id == s.pid) {
            s.pid = s.projects.first().map(|p| p.id.clone()).unwrap_or_default();
        }
        let pid = s.pid.clone();
        s.lanes = self.store.lanes(pid.clone()).unwrap_or_default();
        s.tasks = self.store.tasks(pid.clone()).unwrap_or_default();
        s.labels = self.store.labels(pid.clone()).unwrap_or_default();
        s.modules = self.store.modules(pid.clone()).unwrap_or_default();
        s.pins = self.store.pins(pid).unwrap_or_default();
        s.version = self.store.data_version().unwrap_or(0);
        if let Some(id) = &s.selected
            && !s.tasks.iter().any(|t| &t.id == id)
        {
            s.selected = None;
        }
    }

    fn rebuild(self: &Rc<Self>) {
        self.pending.set(false);
        self.reload();
        self.restyle();
        if self.st.borrow().dense {
            self.page.add_css_class("ob-dense");
        } else {
            self.page.remove_css_class("ob-dense");
        }
        menu::update(self);
        self.name_path();
        sidebar::build(self);
        pages::build(self);
        panel::build(self);
    }

    /// The title strip's path: `Personal Website › Tasks`.
    fn name_path(&self) {
        let (project, page) = {
            let s = self.st.borrow();
            let project = s.projects.iter().find(|p| p.id == s.pid && s.view != View::Home).map(|p| p.name.clone());
            let page = match s.view {
                View::Home => "Home",
                _ if project.is_none() => "Tavlane",
                View::Overview => "Overview",
                View::Items => "Tasks",
                View::Modules => "Modules",
                View::Labels => "Labels",
                View::Archived => "Archive",
            };
            (project, page)
        };
        ui::clear(&self.path);
        if let Some(project) = project {
            self.path.append(&ui::lbl(&project, ""));
            self.path.append(&ui::glyph(ui::Glyph::Icon("chevron"), 12));
        }
        self.path.append(&ui::lbl(page, "here"));
    }

    pub fn save_settings(&self) {
        let s = self.st.borrow();
        let show: String = s.show.iter().map(|on| if *on { '1' } else { '0' }).collect();
        let layout =
            Layout::ALL.iter().find(|(layout, _, _)| *layout == s.layout).map(|(_, name, _)| *name).unwrap_or("");
        let text = format!(
            "project={}\nlayout={layout}\nmodulesView={}\nappearance={}\naccent={}\nsidebar={}\nshow={show}\nbacklog={}\ndense={}\nsolid={}\ndone={}\nicon={}\nupdates={}\nchecked={}\nanimations={}\ntint={}\nplanning={}\nupNext={}\n",
            s.pid,
            if s.modules_list { "list" } else { "cards" },
            s.appearance,
            s.accent,
            s.sidebar,
            s.backlog_column,
            s.dense,
            s.solid,
            s.done_days,
            s.icon,
            s.updates,
            s.checked,
            s.animations,
            theme::Tint::ALL.iter().find(|(tint, _, _)| *tint == s.tint).map_or("window", |(_, name, _)| name),
            s.planning,
            s.up_next
        );
        let path = settings_path();
        if let Some(folder) = path.parent() {
            let _ = std::fs::create_dir_all(folder);
        }
        let _ = std::fs::write(path, text);
    }

    pub fn go(self: &Rc<Self>, view: View) {
        {
            let mut s = self.st.borrow_mut();
            s.view = view;
            s.filter = Filter::default();
        }
        self.refresh();
    }

    pub fn open_project(self: &Rc<Self>, pid: &str) {
        {
            let mut s = self.st.borrow_mut();
            if s.pid != pid {
                s.pid = pid.to_string();
                s.selected = None;
                s.filter = Filter::default();
            }
            if matches!(s.view, View::Archived | View::Home) {
                s.view = View::Items;
            }
        }
        self.save_settings();
        self.refresh();
    }

    pub fn select(self: &Rc<Self>, id: Option<String>) {
        self.st.borrow_mut().selected = id;
        self.refresh();
    }

    /// Shows a work item of any project on its board.
    pub fn open_task(self: &Rc<Self>, task: &TaskItem) {
        {
            let mut s = self.st.borrow_mut();
            s.pid = task.project_id.clone();
            s.view = View::Items;
            s.filter = Filter::default();
            s.selected = Some(task.id.clone());
        }
        self.save_settings();
        self.refresh();
    }

    /// Changes the stored task, read now rather than when a widget was built, so two fields edited
    /// one after the other don't undo each other.
    pub fn edit_task(self: &Rc<Self>, id: &str, change: impl FnOnce(&mut TaskItem)) {
        let Some(mut task) = self.task(id) else { return };
        let before = task.clone();
        change(&mut task);
        if task != before {
            self.act(self.store.update_task(task));
        }
    }

    /// Shows the board with `filter` on.
    pub fn show_items(self: &Rc<Self>, filter: Filter) {
        {
            let mut s = self.st.borrow_mut();
            s.view = View::Items;
            s.filter = filter;
        }
        self.refresh();
    }

    pub fn toggle_pin(self: &Rc<Self>, kind: PinKind, id: &str, pinned: bool) {
        if pinned {
            self.act(self.store.unpin_item(kind, id.to_string()));
        } else {
            self.act(self.store.pin_item(kind, id.to_string()));
        }
    }

    /// The project `step` places along the bottom bar, for a swipe.
    pub fn step_project(self: &Rc<Self>, step: i64) {
        let pid = {
            let s = self.st.borrow();
            let at = s.projects.iter().position(|p| p.id == s.pid).unwrap_or(0) as i64;
            usize::try_from(at + step).ok().and_then(|i| s.projects.get(i)).map(|p| p.id.clone())
        };
        if let Some(pid) = pid {
            self.open_project(&pid);
        }
    }

    pub fn toggle_sidebar(self: &Rc<Self>) {
        {
            let mut s = self.st.borrow_mut();
            s.sidebar = !s.sidebar;
        }
        self.save_settings();
        self.refresh();
    }

    pub fn set_layout(self: &Rc<Self>, layout: Layout) {
        self.st.borrow_mut().layout = layout;
        self.save_settings();
        self.refresh();
    }

    pub fn set_modules_list(self: &Rc<Self>, list: bool) {
        self.st.borrow_mut().modules_list = list;
        self.save_settings();
        self.refresh();
    }

    /// Moves the selected work item `step` lanes along the board, to the end of that lane.
    pub fn move_selected(self: &Rc<Self>, step: i64) {
        let target = {
            let s = self.st.borrow();
            let Some(task) = s.selected.as_ref().and_then(|id| s.tasks.iter().find(|t| &t.id == id)) else { return };
            let Some(at) = s.lanes.iter().position(|l| l.id == task.lane_id) else { return };
            let Some(lane) = usize::try_from(at as i64 + step).ok().and_then(|i| s.lanes.get(i)) else { return };
            (task.id.clone(), lane.id.clone(), s.tasks.iter().filter(|t| t.lane_id == lane.id).count() as u32)
        };
        self.act(self.store.move_task(target.0, target.1, target.2));
    }

    pub fn done_selected(self: &Rc<Self>) {
        let selected = self.st.borrow().selected.clone();
        if let Some(id) = selected {
            self.act(self.store.set_task_status(id, TaskStatus::Done));
        }
    }

    fn backups(&self) -> PathBuf {
        Path::new(&self.store_path).parent().unwrap_or(Path::new(".")).join("Backups")
    }

    /// Writes a JSON export to `Backups/Tavlane <today> <tag>.json`; false when it couldn't.
    pub fn write_backup(&self, tag: &str) -> bool {
        let folder = self.backups();
        let name = format!("Tavlane {} {tag}", ui::today());
        let Ok(json) = self.store.export_json() else { return false };
        let written = std::fs::create_dir_all(&folder).is_ok()
            && std::fs::write(folder.join(format!("{}.json", name.trim_end())), json).is_ok();
        if !written {
            eprintln!("tavlane: backup to {} failed", folder.display());
        }
        written
    }

    /// A JSON export next to the data file once a day, the newest 14 kept, as the Mac app does.
    fn back_up_if_due(&self) {
        let folder = self.backups();
        let mut names: Vec<String> = std::fs::read_dir(&folder)
            .map(|entries| entries.flatten().filter_map(|e| e.file_name().into_string().ok()).collect())
            .unwrap_or_default();
        names.retain(|name| name.ends_with(".json"));
        if names.iter().any(|name| name.starts_with(&format!("Tavlane {}", ui::today()))) || !self.write_backup("") {
            return;
        }
        names.sort();
        for old in names.iter().rev().skip(13) {
            let _ = std::fs::remove_file(folder.join(old));
        }
    }
}

fn load_settings(state: &mut State) {
    state.sidebar = true;
    state.accent = "project".into();
    state.animations = true;
    state.planning = true;
    state.up_next = true;
    state.show = [true; 5];
    state.backlog_column = true;
    state.done_days = 30;
    state.updates = true;
    let Ok(text) = std::fs::read_to_string(settings_path()) else { return };
    for line in text.lines() {
        let Some((key, value)) = line.split_once('=') else { continue };
        match key {
            "project" => state.pid = value.into(),
            // `list` is what versions before the Gantt layout wrote.
            "list" if value == "true" => state.layout = Layout::List,
            "layout" => {
                state.layout =
                    Layout::ALL.iter().find(|(_, name, _)| *name == value).map(|(l, _, _)| *l).unwrap_or_default()
            }
            "modulesView" => state.modules_list = value == "list",
            "appearance" => state.appearance = value.parse().unwrap_or(0),
            "accent" => state.accent = value.into(),
            "sidebar" => state.sidebar = value != "false",
            "show" => value.chars().zip(state.show.iter_mut()).for_each(|(c, on)| *on = c != '0'),
            "backlog" => state.backlog_column = value != "false",
            "dense" => state.dense = value == "true",
            "solid" => state.solid = value == "true",
            "done" => state.done_days = value.parse().unwrap_or(30),
            "icon" => state.icon = value.into(),
            "updates" => state.updates = value != "false",
            "checked" => state.checked = value.into(),
            "animations" => state.animations = value != "false",
            "tint" => {
                state.tint = theme::Tint::ALL
                    .iter()
                    .find(|(_, name, _)| *name == value)
                    .map_or_else(theme::Tint::default, |t| t.0)
            }
            "planning" => state.planning = value != "false",
            "upNext" => state.up_next = value != "false",
            _ => {}
        }
    }
}

/// `TAVLANE_PAGE` names the page or dialog a test run opens (`tools/snap.sh`); only with a store of its own.
fn test_page(app: &A) -> Option<String> {
    std::env::var_os("TAVLANE_STORE").filter(|path| !path.is_empty())?;
    let page = std::env::var("TAVLANE_PAGE").ok()?;
    app.reload();
    let mut s = app.st.borrow_mut();
    s.view = match page.as_str() {
        "home" => View::Home,
        "overview" => View::Overview,
        "modules" => View::Modules,
        "labels" => View::Labels,
        "archived" => View::Archived,
        _ => View::Items,
    };
    if page == "task" {
        s.selected = s.tasks.iter().find(|t| !t.notes.is_empty()).or(s.tasks.first()).map(|t| t.id.clone());
    }
    Some(page)
}

fn build(application: &gtk::Application) {
    let chosen = std::env::var("TAVLANE_STORE").ok().filter(|path| !path.is_empty());
    let store_path =
        chosen.unwrap_or_else(|| tavlane_core::location::default_store_path().to_string_lossy().into_owned());
    let store = match ProjectStore::open(store_path.clone()) {
        Ok(store) => store,
        Err(error) => {
            eprintln!("tavlane: {store_path}: {error}");
            application.quit();
            return;
        }
    };

    let win = gtk::ApplicationWindow::builder()
        .application(application)
        .title("Tavlane")
        .default_width(1280)
        .default_height(800)
        .build();
    win.add_css_class("ob-ob");
    // No title bar of the desktop's: the title strip has the window's buttons and drags the window.
    let no_title = ui::hbox(0);
    no_title.set_visible(false);
    win.set_titlebar(Some(&no_title));

    let root = ui::hbox(0);
    let sidebar = ui::vbox(0);
    sidebar.add_css_class("ob-side");
    // Rows inside expand; without this the sidebar would share spare width with the page.
    sidebar.set_hexpand(false);
    let page = ui::vbox(0);
    page.set_hexpand(true);
    let panel = ui::vbox(0);
    panel.add_css_class("ob-panel");
    panel.set_hexpand(false);

    // The title strip, 44 px over the page: the app menu, the path, room that drags the window, its buttons.
    let menu = gtk::MenuButton::new();
    menu.set_child(Some(&ui::icon("menu")));
    menu.add_css_class("ob-bare");
    menu.set_tooltip_text(Some("App menu (F10)"));
    menu.set_valign(gtk::Align::Center);
    let path = ui::hbox(6);
    path.set_hexpand(true);
    let strip = ui::hbox(6);
    strip.add_css_class("ob-strip");
    strip.set_margin_start(6);
    strip.set_margin_end(6);
    strip.append(&menu);
    strip.append(&path);
    let controls = gtk::WindowControls::new(gtk::PackType::End);
    controls.set_valign(gtk::Align::Center);
    strip.append(&controls);
    let handle = gtk::WindowHandle::new();
    handle.set_child(Some(&strip));
    let content = ui::hbox(0);
    content.set_vexpand(true);
    content.append(&page);
    content.append(&panel);
    let main = ui::vbox(0);
    main.set_hexpand(true);
    main.append(&handle);
    main.append(&content);
    root.append(&sidebar);
    root.append(&main);
    win.set_child(Some(&root));

    let css = gtk::CssProvider::new();
    if let Some(display) = gdk::Display::default() {
        // Above the user's gtk.css: desktop themes installed there restyle every button otherwise.
        gtk::style_context_add_provider_for_display(&display, &css, gtk::STYLE_PROVIDER_PRIORITY_USER + 1);
    }
    let system = gio::SettingsSchemaSource::default()
        .and_then(|source| source.lookup("org.gnome.desktop.interface", true))
        .filter(|schema| schema.has_key("color-scheme"))
        .map(|_| gio::Settings::new("org.gnome.desktop.interface"));

    let mut state = State::default();
    load_settings(&mut state);
    assets::ensure_icon(&state.icon);
    let app = Rc::new(App {
        store,
        store_path,
        win: win.clone(),
        sidebar,
        path,
        menu,
        page,
        panel,
        st: RefCell::new(state),
        scroll: RefCell::default(),
        panel_key: RefCell::default(),
        sidebar_key: RefCell::default(),
        page_key: RefCell::default(),
        groups: RefCell::default(),
        overview: RefCell::default(),
        preview: RefCell::default(),
        css,
        last_css: RefCell::default(),
        pending: Cell::new(false),
        system,
    });

    if let Some(system) = &app.system {
        let a = app.clone();
        system.connect_changed(None, move |_, key| {
            if matches!(key, "color-scheme" | "accent-color") {
                a.refresh();
            }
        });
    }

    // The surface width, not the window's default size: a tiling compositor resizes without it.
    let a = app.clone();
    win.connect_realize(move |win| {
        let Some(surface) = win.surface() else { return };
        let a = a.clone();
        surface.connect_width_notify(move |surface| {
            let compact = surface.width() < 1100;
            if a.st.borrow().compact != compact {
                a.st.borrow_mut().compact = compact;
                a.refresh();
            }
        });
    });

    // A two-finger sideways swipe on the sidebar goes to the next project, once per swipe. A wheel
    // has no start or end, so each notch is one project.
    let swipe = gtk::EventControllerScroll::new(gtk::EventControllerScrollFlags::HORIZONTAL);
    swipe.set_propagation_phase(gtk::PropagationPhase::Capture);
    let travelled = Rc::new(Cell::new(0.0));
    let reset = travelled.clone();
    swipe.connect_scroll_begin(move |_| reset.set(0.0));
    let a = app.clone();
    swipe.connect_scroll(move |swipe, dx, _| {
        let surface = swipe.unit() == gdk::ScrollUnit::Surface;
        let total: f64 = travelled.get() + dx;
        // NaN marks a swipe that already switched; it stays NaN until the next one begins.
        if surface && total.abs() > 90.0 {
            travelled.set(f64::NAN);
            a.step_project(total.signum() as i64);
        } else if surface {
            travelled.set(total);
        } else if dx != 0.0 {
            a.step_project(dx.signum() as i64);
        }
        glib::Propagation::Proceed
    });
    app.sidebar.add_controller(swipe);

    motion::allow(app.st.borrow().animations);
    menu::install(&app, application);
    // The menu is made as it opens: it names the projects, and only what can run now.
    let a = app.clone();
    app.menu.set_create_popup_func(move |button| {
        let pop = gtk::PopoverMenu::from_model(Some(&menu::model(&a)));
        pop.set_has_arrow(false);
        pop.add_css_class("ob-menu");
        button.set_popover(Some(&pop));
    });

    let keys = gtk::EventControllerKey::new();
    let a = app.clone();
    // Escape alone: every other key is a command's (menu.rs). A field or a popover has it first.
    keys.connect_key_pressed(move |_, key, _, _| {
        if key != gdk::Key::Escape || a.st.borrow().selected.is_none() {
            return glib::Propagation::Proceed;
        }
        a.select(None);
        glib::Propagation::Stop
    });
    win.add_controller(keys);

    // Agents write through their own connection; `data_version` moves only then. One cheap query a
    // second while the window exists, and a backup check once an hour.
    let a = app.clone();
    let ticks = Cell::new(0u32);
    glib::timeout_add_seconds_local(1, move || {
        if a.store.data_version().unwrap_or(0) != a.st.borrow().version {
            a.refresh();
        }
        if ticks.replace(ticks.get() + 1).is_multiple_of(3600) {
            a.back_up_if_due();
        }
        glib::ControlFlow::Continue
    });

    let page = test_page(&app);
    app.rebuild();
    win.present();
    match page.as_deref() {
        Some("search") => dialogs::palette(&app),
        Some("settings") => dialogs::settings(&app),
        Some("new-task") => dialogs::new_task(&app, None),
        // These hang on the window, so they open once it is there.
        Some(over @ ("theme" | "projects" | "menu")) => {
            let (a, over) = (app.clone(), over.to_string());
            glib::timeout_add_local_once(std::time::Duration::from_millis(700), move || match over.as_str() {
                "projects" => sidebar::show_projects(&a),
                "menu" => a.menu.popup(),
                _ => {
                    if let Some(project) = a.project() {
                        dialogs::edit_theme(&a, &project);
                    }
                }
            });
        }
        _ => {}
    }
    if update::due(&app) {
        update::check(&app, true);
    }
}

fn main() -> glib::ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if !args.is_empty() {
        std::process::exit(tavlane_core::cli::run(args));
    }
    // Flat fills and text need no GPU. Measured on an RTX 5060 with a 22-item board: the default
    // GPU renderer rests at 206 MB (46 MB of video memory, 0.5 % CPU), Cairo at 69 MB and 0.1 %.
    // `GSK_RENDERER=gl tavlane` brings the GPU back.
    if std::env::var_os("GSK_RENDERER").is_none() {
        // Safe here: the first thing the process does, before GTK or any thread starts.
        unsafe { std::env::set_var("GSK_RENDERER", "cairo") };
    }
    assets::load_font();
    // Every window, dialogs too, carries the app id, so the desktop file and window rules match.
    glib::set_prgname(Some("io.github.satyasootar.Tavlane"));
    let application = gtk::Application::builder().application_id("io.github.satyasootar.Tavlane").build();
    application.connect_activate(|application| match application.active_window() {
        Some(window) => window.present(),
        None => build(application),
    });
    application.run_with_args::<&str>(&[])
}
