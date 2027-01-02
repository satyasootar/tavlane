//! Tavlane for Linux: a GTK 4 window over the same Rust core as the Mac app.
//!
//! The window is drawn from the store after each change (`App::refresh`): the store is the only state
//! that matters. The sidebar, the page, and the panel each keep a key of what they show and are built
//! again only when it changes; the Tasks views then bring their own cards and rows up to date. Started with arguments, the same
//! executable is the `tavlane` agent command and never opens a display.

mod agents;
mod archive;
mod assets;
mod board;
mod calendar;
mod canvas;
mod canvas_edit;
mod design;
mod diagram;
mod dialogs;
mod gantt;
mod handoff;
mod history;
mod home;
mod icons;
mod insights;
mod layer;
mod lines;
mod links;
mod list;
mod markdown;
mod menu;
mod modules;
mod month;
mod motion;
mod new_project;
mod new_task;
mod overview;
mod pages;
mod palette;
mod panel;
mod pen;
mod pickers;
mod picks;
mod pictures;
mod progress;
mod project_settings;
mod prototype;
mod settings;
mod sidebar;
mod spreadsheet;
mod states;
mod syntax;
mod table;
mod task_page;
mod task_view;
mod theme;
mod timeline;
mod title_facts;
mod toasts;
mod tweaks;
mod ui;
mod update;
mod webview;
mod wrap;
mod zoom;

use std::cell::{Cell, RefCell};
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::Arc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{
    AgentSession, CoreError, Lane, Module, Pin, PinKind, Priority, Project, ProjectStore, TaskItem, TaskKind,
    TaskLabel, TaskStatus,
};

use crate::toasts::{Look, Toast};

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum View {
    Home,
    Overview,
    #[default]
    Items,
    Design,
    Modules,
    /// In place of Tasks, which it is opened from and goes back to.
    Insights,
}

/// A page over the one that is open, which is as it was when it closes.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Over {
    Settings,
    /// The open project's own.
    Project(project_settings::Section),
    NewProject,
    Archive,
}

/// How the Work items page lays its items out.
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum Layout {
    #[default]
    Kanban,
    List,
    Table,
    Calendar,
    Gantt,
}

impl Layout {
    pub const ALL: [(Layout, &'static str, &'static str); 5] = [
        (Layout::Kanban, "kanban", "Board"),
        (Layout::List, "list", "List"),
        (Layout::Table, "table", "Table"),
        (Layout::Calendar, "calendar", "Calendar"),
        (Layout::Gantt, "gantt", "Timeline"),
    ];
}

/// The Filters menu: a work item passes when it matches every part that is set.
#[derive(Clone, Debug, PartialEq, Default)]
pub struct Filter {
    pub kinds: Vec<TaskKind>,
    pub priorities: Vec<Priority>,
    pub labels: Vec<String>,
    pub modules: Vec<String>,
    pub lanes: Vec<String>,
    /// Only open items past their due date.
    pub late: bool,
    /// Words that each have to be in the title or a text: what Search was looking for.
    pub text: String,
}

impl Filter {
    pub fn module(id: &str) -> Filter {
        Filter { modules: vec![id.to_string()], ..Filter::default() }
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
            // An empty id stands for the tasks without a module.
            && (self.modules.is_empty() || self.modules.iter().any(|id| id == task.module_id.as_deref().unwrap_or("")))
            && (self.lanes.is_empty() || self.lanes.contains(&task.lane_id))
            && (!self.late || pages::is_overdue(task, &ui::today()))
            && self.text.to_lowercase().split_whitespace().all(|word| {
                let has = |text: &str| text.to_lowercase().contains(word);
                has(&task.title) || has(&task.notes) || has(&task.how_to_test)
            })
    }
}

/// The rows a Board is cut into, beside its columns.
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum Swim {
    #[default]
    None,
    Module,
    Priority,
    Label,
}

impl Swim {
    pub const ALL: [(Swim, &'static str, &'static str); 4] = [
        (Swim::None, "none", "None"),
        (Swim::Module, "module", "Module"),
        (Swim::Priority, "priority", "Priority"),
        (Swim::Label, "label", "Label"),
    ];
}

/// What cards and rows can show, in the order of `State::show`.
pub const SHOW: [&str; 8] = ["ID", "Priority", "Due date", "Labels", "Module", "Type", "Start date", "Made by"];

#[derive(Default)]
pub struct State {
    pub projects: Vec<Project>,
    /// The current project's id; empty when there are no projects.
    pub pid: String,
    pub view: View,
    /// What lies over the page, and the group of settings that was open last.
    pub over: Option<Over>,
    pub settings_pane: settings::Pane,
    /// What was opened or run last, the newest first: see `palette::note`.
    pub recent: Vec<String>,
    pub layout: Layout,
    /// The Modules page shows one module a row instead of cards.
    pub modules_list: bool,
    /// The module that is being written on that page, by its id; a new one has none.
    pub module_form: Option<String>,
    /// Insights counts months instead of weeks, archived tasks too, and shows the open tasks by property.
    pub insights_months: bool,
    pub insights_archived: bool,
    pub insights_more: bool,
    /// Home lists all of Today, however many, and the projects whose brief is shown whole.
    pub all_today: bool,
    pub briefs_open: Vec<String>,
    pub filter: Filter,
    pub lanes: Vec<Lane>,
    pub tasks: Vec<TaskItem>,
    pub labels: Vec<TaskLabel>,
    pub modules: Vec<Module>,
    pub pins: Vec<Pin>,
    /// The project's design pages, in its own order.
    pub pages: Vec<canvas::Info>,
    /// Design pages and prototypes pinned to the sidebar, by the id people see: their files stay on this
    /// device, so their pins do too.
    pub pinned_designs: Vec<String>,
    /// The prototype whose viewer shows over the design page, by its id in the store.
    pub prototype: Option<String>,
    /// Tasks that wait for another open one.
    pub blocked: Vec<String>,
    pub selected: Option<String>,
    /// The task whose card or row has the keyboard: the commands on a task work on it first.
    pub focused: Option<String>,
    /// The rows ticked in the List.
    pub chosen: Vec<String>,
    /// Lanes and swimlanes folded or opened by hand, by id; a Done lane starts folded.
    pub folded: HashMap<String, bool>,
    pub swim: Swim,
    /// What the Table shows and how it is sorted, by project.
    pub sheets: HashMap<String, spreadsheet::Choices>,
    /// The parts Hand off leaves out, by what is handed off: `task`, `project`, `diagram`.
    pub hand_off_off: HashMap<String, String>,
    /// The Calendar shows one week, and the day that says which; its first weekday (0 as the system, 1
    /// Monday, 2 Sunday, 3 Saturday), and whether the tasks without a date are folded away.
    pub calendar_week: bool,
    pub calendar_day: Option<i64>,
    pub first_day: u8,
    pub no_date_folded: bool,
    /// The Timeline's scale: see `timeline::SCALES`.
    pub timeline_scale: usize,
    /// The selected task shows as a page of its own, not in the panel; what was selected before it, and
    /// the tasks before and after it where it was opened.
    pub full: bool,
    pub before: Option<String>,
    pub steps: Vec<String>,
    pub panel_width: i32,
    pub sidebar: bool,
    /// 0 follows the system, 1 light, 2 dark.
    pub appearance: u8,
    pub accent: String,
    /// In percent: see `zoom::STEPS`.
    pub text_size: u32,
    /// What cards show: see `SHOW`.
    pub show: [bool; 8],
    pub backlog_column: bool,
    pub dense: bool,
    /// Done lanes show items finished in this many days; 0 shows all.
    pub done_days: i64,
    /// Done lanes start folded (0) or open (1), or are not on the Board (2).
    pub done_shows: u8,
    /// New tasks go to the top of their lane.
    pub new_on_top: bool,
    /// The app opens on Home, not on the last project.
    pub launch_home: bool,
    /// Scrolling sideways over the sidebar goes to the next project.
    pub swipe: bool,
    /// An export beside the store once a day.
    pub backups: bool,
    /// A question comes before a task is deleted.
    pub ask_deletes: bool,
    /// The new project whose Overview offers to set up an AI, and the one whose tile grows in.
    pub access_card: String,
    pub arrived: String,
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

    pub fn folded(&self, lane: &Lane) -> bool {
        self.folded.get(&lane.id).copied().unwrap_or(lane.status == TaskStatus::Done && self.done_shows == 0)
    }

    /// The task commands work on: the one with the keyboard, else the open one.
    pub fn current(&self) -> Option<&TaskItem> {
        let id = self.focused.as_ref().or(self.selected.as_ref())?;
        self.tasks.iter().find(|t| &t.id == id)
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
    /// The open task over the right of the page, what dims the page under it in a narrow window, and the
    /// task as a page of its own.
    pub panel: gtk::Box,
    pub scrim: gtk::Box,
    pub full_page: gtk::Box,
    /// Settings and the other pages over the page, and what had the keyboard before.
    pub over_page: gtk::Box,
    before_over: RefCell<Option<glib::WeakRef<gtk::Widget>>>,
    pub settings: RefCell<Option<Rc<settings::Page>>>,
    pub project_page: RefCell<Option<Rc<project_settings::Page>>>,
    pub new_project: RefCell<Option<Rc<new_project::Page>>>,
    pub archive: RefCell<Option<Rc<archive::Page>>>,
    /// What the Archive shows as it opens.
    pub archive_show: Cell<archive::Show>,
    /// Texts two changed at once that wait for an answer.
    pub clashes: RefCell<std::collections::VecDeque<dialogs::Clash>>,
    pub update: RefCell<Option<update::News>>,
    over_shown: Cell<Option<std::mem::Discriminant<Over>>>,
    pub st: RefCell<State>,
    /// Scroll positions by name, so a rebuilt board stays where it was.
    pub scroll: RefCell<HashMap<String, gtk::Adjustment>>,
    pub task_panel: RefCell<Option<Rc<panel::Panel>>>,
    pub task_page: RefCell<Option<Rc<task_page::Page>>>,
    /// What the sidebar and the page were last built from: they are built again only when it changes.
    pub sidebar_key: RefCell<String>,
    pub page_key: RefCell<String>,
    /// The open Board or List: a change to a task replaces its card or row, not the page.
    pub board: RefCell<Option<Rc<board::Board>>>,
    pub list: RefCell<Option<Rc<list::List>>>,
    pub table: RefCell<Option<Rc<table::Table>>>,
    pub calendar: RefCell<Option<Rc<calendar::Calendar>>>,
    pub timeline: RefCell<Option<Rc<timeline::Timeline>>>,
    /// The Design page while it shows, and what is kept of it when it doesn't.
    pub design: RefCell<Option<Rc<design::Design>>>,
    pub designs: RefCell<design::Designs>,
    /// The viewer of prototypes, from the first one that opened.
    pub prototype: RefCell<Option<Rc<prototype::Viewer>>>,
    /// The Tasks page's bar, made again without the page under it.
    pub bar: RefCell<Option<pages::Bar>>,
    /// The card or row in the air.
    pub drag: RefCell<Option<board::Drag>>,
    /// How many cards a lane has made so far: more come as it is scrolled.
    pub limits: RefCell<HashMap<String, usize>>,
    pub toasts: toasts::Toasts,
    /// What lies over the whole window, New task among it, and the draft it was closed with.
    pub layer: layer::Layer,
    pub new_task: RefCell<Option<Rc<new_task::NewTask>>>,
    pub draft: RefCell<Option<new_task::Draft>>,
    /// The Overview while it shows.
    pub overview: RefCell<Option<Rc<overview::Overview>>>,
    pub modules: RefCell<Option<Rc<modules::Modules>>>,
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
        ui::set_look(dark, self.accent());
        let pid = self.st.borrow().pid.clone();
        let shown = self.preview.borrow().clone().filter(|p| p.id.is_empty() || p.id == pid).or_else(|| self.project());
        let settings = gtk::Settings::default();
        // A high contrast desktop has no project themes.
        let plain =
            settings.as_ref().and_then(|s| s.gtk_theme_name()).is_some_and(|name| name.contains("HighContrast"));
        let tint = if plain { theme::Tint::Off } else { self.st.borrow().tint };
        let css = theme::stylesheet(shown.as_ref(), dark, self.accent(), tint) + &zoom::style();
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

    /// Says what went wrong; it stays until it is closed.
    pub fn error(self: &Rc<Self>, message: &str) {
        // A message of the page would be under what is open.
        if layer::is_open(self) {
            return gtk::AlertDialog::builder().message(message).modal(true).build().show(Some(&self.win));
        }
        toasts::say(self, Toast { id: "error", look: Look::Error, text: message.into(), stays: 0, ..Toast::default() });
    }

    /// The same for an error of the core. When the data itself can't be reached, what is loaded stays.
    pub fn fail(self: &Rc<Self>, error: CoreError) {
        let CoreError::Storage { message } = error else { return self.error(&error.to_string()) };
        let a = self.clone();
        let again: Box<dyn Fn()> = Box::new(move || a.refresh());
        toasts::say(
            self,
            Toast {
                id: STORE_FAILED,
                look: Look::Error,
                text: "Could not reach your data. The page shows it as it was last read.".into(),
                details: message,
                actions: vec![("Try again".into(), again)],
                stays: 0,
                ..Toast::default()
            },
        );
    }

    /// Shows a failed store call, or redraws after one that worked.
    pub fn act<T>(self: &Rc<Self>, result: Result<T, CoreError>) -> Option<T> {
        match result {
            Ok(value) => {
                self.refresh();
                Some(value)
            }
            Err(error) => {
                self.fail(error);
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

    fn reload(self: &Rc<Self>) {
        let news = match self.read() {
            Ok(news) => news,
            Err(error) => {
                // The check once a second reads again as soon as the store answers.
                self.st.borrow_mut().version = 0;
                return self.fail(error);
            }
        };
        toasts::dismiss(self, STORE_FAILED);
        if let Some((text, id)) = news {
            let a = self.clone();
            let review: Box<dyn Fn()> = Box::new(move || a.open_page(&id));
            let actions = vec![("Review".into(), review)];
            toasts::say(self, Toast { id: "agent-finished", look: Look::Agent, text, actions, ..Toast::default() });
        }
    }

    /// Reads the open project, whole or not at all. What an agent finished meanwhile is the answer: the
    /// words for it, and the task.
    fn read(&self) -> Result<Option<(String, String)>, CoreError> {
        let projects = self.store.projects(false)?;
        let version = self.store.data_version()?;
        let was = self.st.borrow().pid.clone();
        let pid = projects.iter().find(|p| p.id == was).or(projects.first()).map(|p| p.id.clone()).unwrap_or_default();
        let (lanes, tasks) = (self.store.lanes(pid.clone())?, self.store.tasks(pid.clone())?);
        let mut s = self.st.borrow_mut();
        s.projects = projects;
        s.pid = pid.clone();
        s.lanes = lanes;
        let before = std::mem::replace(&mut s.tasks, tasks);
        s.labels = self.store.labels(pid.clone()).unwrap_or_default();
        s.modules = self.store.modules(pid.clone()).unwrap_or_default();
        s.pins = self.store.pins(pid.clone()).unwrap_or_default();
        s.pages = canvas_edit::pages(&self.store, &pid);
        prototype::still_there(self, &mut s);
        s.blocked = self.store.blocked_task_ids(Some(pid.clone())).unwrap_or_default();
        let wrote = std::mem::replace(&mut s.version, version) != version;
        if let Some(id) = &s.selected
            && !s.tasks.iter().any(|t| &t.id == id)
        {
            s.selected = None;
        }
        // Only what another program wrote: what is moved here is no news.
        let news = (was == pid && wrote).then(|| finished(&before, &s)).flatten();
        let State { tasks, chosen, focused, .. } = &mut *s;
        chosen.retain(|id| tasks.iter().any(|t| &t.id == id));
        focused.take_if(|id| !tasks.iter().any(|t| &t.id == id));
        Ok(news)
    }

    fn rebuild(self: &Rc<Self>) {
        self.pending.set(false);
        self.reload();
        {
            let mut s = self.st.borrow_mut();
            // Without a project there is only the page that makes one.
            if s.projects.is_empty() && s.over.is_none() {
                s.over = Some(Over::NewProject);
            }
            self.sidebar.set_visible(!s.projects.is_empty());
            for what in palette::open_now(self, &s) {
                palette::note(&mut s, what);
            }
        }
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
        task_page::build(self);
        self.build_over();
    }

    /// Shows a page over the one that is open.
    pub fn open_over(self: &Rc<Self>, over: Over) {
        self.save_texts();
        if self.st.borrow_mut().over.replace(over).is_none() {
            let now = gtk::prelude::RootExt::focus(&self.win);
            self.before_over.replace(now.map(|now| now.downgrade()));
        }
        self.refresh();
    }

    pub fn close_over(self: &Rc<Self>) {
        self.st.borrow_mut().over = None;
        self.refresh();
    }

    fn build_over(self: &Rc<Self>) {
        let over = self.st.borrow().over;
        let kind = over.map(|over| std::mem::discriminant(&over));
        let changes = self.over_shown.replace(kind) != kind;
        let opens = changes && over.is_some();
        if changes && self.over_page.is_visible() {
            // What is typed there is saved as its field loses the keyboard.
            self.let_go(&self.over_page);
            project_settings::save(self);
            self.settings.take();
            self.project_page.take();
            self.archive.take();
            ui::clear(&self.over_page);
            if self.preview.take().is_some() {
                self.restyle();
            }
        }
        for under in [&self.page, &self.panel, &self.full_page] {
            if opens {
                self.let_go(under);
            }
            under.set_can_focus(over.is_none());
        }
        match over {
            Some(Over::Settings) => settings::build(self),
            Some(Over::Project(_)) => project_settings::build(self),
            Some(Over::NewProject) => new_project::build(self),
            Some(Over::Archive) => archive::build(self),
            None if changes => {
                self.over_page.set_visible(false);
                match self.before_over.take().and_then(|w| w.upgrade()).filter(|w| w.is_mapped()) {
                    Some(before) => drop(before.grab_focus()),
                    None => self.refocus(),
                }
            }
            None => {}
        }
        if opens {
            self.over_page.set_visible(true);
            match over {
                Some(Over::NewProject) => new_project::focus(self),
                Some(Over::Archive) => archive::focus(self),
                _ => settings::focus(self),
            }
        }
    }

    /// The window's width, in the units pages are laid out in (`zoom`); before it has one, the width it will open with.
    pub fn width(&self) -> i32 {
        zoom::inside(Some(self.win.width()).filter(|width| *width > 0).unwrap_or(self.win.default_width()))
    }

    pub fn height(&self) -> i32 {
        zoom::inside(Some(self.win.height()).filter(|height| *height > 0).unwrap_or(self.win.default_height()))
    }

    /// Writes what is still being typed, before something else reads it or the window closes.
    pub fn save_texts(self: &Rc<Self>) {
        panel::save(self);
        task_page::save(self);
        prototype::save(self);
        overview::save(self);
        project_settings::save(self);
    }

    /// Shows a task as a page of its own, over the page that is open.
    pub fn open_page(self: &Rc<Self>, id: &str) {
        let Ok(Some(task)) = self.store.task(id.to_string()) else { return };
        {
            let mut s = self.st.borrow_mut();
            if s.pid != task.project_id {
                s.pid = task.project_id.clone();
                s.filter = Filter::default();
                s.selected = None;
                s.steps.clear();
            }
            if !s.full {
                s.before = s.selected.take();
                s.steps = s.lanes.iter().flat_map(|lane| pages::shown(&s, lane)).map(|t| t.id.clone()).collect();
            }
            s.full = true;
            s.over = None;
            s.selected = Some(task.id);
            s.focused = None;
        }
        self.refresh();
    }

    /// Back to the page the task was opened from, and to what was selected there.
    pub fn close_page(self: &Rc<Self>) {
        {
            let mut s = self.st.borrow_mut();
            s.full = false;
            s.selected = s.before.take();
        }
        self.refresh();
    }

    /// The task before or after the open one, in the list it was opened from.
    pub fn step_page(self: &Rc<Self>, step: isize) {
        let next = {
            let s = self.st.borrow();
            let at = s.selected.as_ref().and_then(|id| s.steps.iter().position(|other| other == id));
            at.and_then(|at| at.checked_add_signed(step)).and_then(|at| s.steps.get(at)).cloned()
        };
        next.inspect(|id| self.open_page(id));
    }

    /// Opens a diagram page or a prototype by the id people see.
    pub fn open_design(self: &Rc<Self>, id: &str) {
        let Some((key, number)) = id.rsplit_once('-') else { return };
        let pid = {
            let mut s = self.st.borrow_mut();
            let pid = s.projects.iter().find(|project| project.key == key).map(|project| project.id.clone());
            if let Some(pid) = pid.filter(|pid| *pid != s.pid) {
                s.pid = pid;
                s.filter = Filter::default();
            }
            s.selected = None;
            s.full = false;
            s.over = None;
            s.prototype = None;
            s.pid.clone()
        };
        let Some(number) = number.strip_prefix('P') else { return design::open_page(self, id, None) };
        let all = self.store.prototypes(pid, false).unwrap_or_default();
        match all.iter().find(|one| one.number.to_string() == number) {
            Some(one) => prototype::open(self, &one.id),
            None => toasts::show(self, &format!("{id} is not there any more"), None),
        }
    }

    /// The title strip's path: `Personal Website › Tasks`.
    fn name_path(&self) {
        let (project, page, task) = {
            let s = self.st.borrow();
            let open = s.selected.as_ref().filter(|_| s.full);
            let task = open.and_then(|id| s.tasks.iter().find(|t| &t.id == id)).map(|t| t.number);
            let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
            let task = task.map(|number| format!("{key}-{number}"));
            let project = s.projects.iter().find(|p| p.id == s.pid && s.view != View::Home).map(|p| p.name.clone());
            let open = s.prototype.as_ref().filter(|_| s.view == View::Design);
            let name = open.and_then(|id| self.store.prototype(id.clone()).ok()).map(|one| one.name);
            let task = task.or(name).filter(|_| s.over.is_none());
            let own = |over| matches!(over, Over::Project(_));
            let project = project.filter(|_| s.over.is_none_or(own));
            let page = match s.view {
                _ if s.over == Some(Over::NewProject) => "New project",
                _ if s.over == Some(Over::Settings) => "Settings",
                _ if s.over == Some(Over::Archive) => "Archive",
                _ if s.over.is_some() => "Project settings",
                View::Home => "Home",
                _ if project.is_none() => "Tavlane",
                View::Overview => "Overview",
                View::Items => "Tasks",
                View::Design => "Design",
                View::Modules => "Modules",
                View::Insights => "Insights",
            };
            (project, page, task)
        };
        ui::clear(&self.path);
        if let Some(project) = project {
            self.path.append(&ui::lbl(&project, ""));
            self.path.append(&ui::glyph(ui::Glyph::Icon("chevron"), 12));
        }
        self.path.append(&ui::lbl(page, if task.is_some() { "" } else { "here" }));
        if let Some(task) = task {
            self.path.append(&ui::glyph(ui::Glyph::Icon("chevron"), 12));
            self.path.append(&ui::lbl(&task, "here"));
        }
    }

    pub fn save_settings(&self) {
        let s = self.st.borrow();
        let show: String = s.show.iter().map(|on| if *on { '1' } else { '0' }).collect();
        let layout =
            Layout::ALL.iter().find(|(layout, _, _)| *layout == s.layout).map(|(_, name, _)| *name).unwrap_or("");
        let mut text = format!(
            "project={}\nlayout={layout}\nmodulesView={}\nappearance={}\naccent={}\nsidebar={}\nshow={show}\nbacklog={}\ndense={}\nswim={}\nfolded={}\ndone={}\nicon={}\nupdates={}\nchecked={}\nanimations={}\ntint={}\nplanning={}\nupNext={}\ncalendarWeek={}\nfirstDay={}\nnoDateFolded={}\nscale={}\npanel={}\n",
            s.pid,
            if s.modules_list { "list" } else { "cards" },
            s.appearance,
            s.accent,
            s.sidebar,
            s.backlog_column,
            s.dense,
            Swim::ALL.iter().find(|(swim, _, _)| *swim == s.swim).map_or("none", |(_, name, _)| name),
            s.folded.iter().map(|(id, on)| format!("{id}:{}", u8::from(*on))).collect::<Vec<_>>().join(","),
            s.done_days,
            s.icon,
            s.updates,
            s.checked,
            s.animations,
            theme::Tint::ALL.iter().find(|(tint, _, _)| *tint == s.tint).map_or("window", |(_, name, _)| name),
            s.planning,
            s.up_next,
            s.calendar_week,
            s.first_day,
            s.no_date_folded,
            s.timeline_scale,
            s.panel_width
        );
        for (project, sheet) in &s.sheets {
            text += &format!("table.{project}={}\n", sheet.format());
        }
        for (kind, off) in &s.hand_off_off {
            text += &format!("handOffOff.{kind}={off}\n");
        }
        text += &format!(
            "analyticsSpan={}\nanalyticsArchived={}\n",
            if s.insights_months { "month" } else { "week" },
            s.insights_archived
        );
        text += &format!("pinnedDesigns={}\n", s.pinned_designs.join(","));
        text += &format!(
            "textSize={}\nsettingsTab={}\nrecent={}\ndoneShows={}\nnewOnTop={}\nlaunchHome={}\nswipe={}\nbackups={}\naccessCard={}\nconfirmDeletes={}\n",
            s.text_size,
            settings::PANES.iter().find(|(pane, ..)| *pane == s.settings_pane).map_or("", |(_, id, ..)| id),
            s.recent.join(","),
            s.done_shows,
            s.new_on_top,
            s.launch_home,
            s.swipe,
            s.backups,
            s.access_card,
            s.ask_deletes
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
            s.over = None;
            s.view = view;
            s.prototype = None;
            s.filter = Filter::default();
            s.chosen.clear();
            if std::mem::take(&mut s.full) {
                s.selected = None;
            }
        }
        self.refresh();
    }

    pub fn open_project(self: &Rc<Self>, pid: &str) {
        {
            let mut s = self.st.borrow_mut();
            s.over = None;
            if s.pid != pid {
                s.pid = pid.to_string();
                s.selected = None;
                s.filter = Filter::default();
                s.chosen.clear();
            }
            if std::mem::take(&mut s.full) {
                s.selected = None;
            }
            if matches!(s.view, View::Home | View::Insights) {
                s.view = View::Items;
            }
        }
        self.save_settings();
        self.refresh();
    }

    pub fn select(self: &Rc<Self>, id: Option<String>) {
        {
            let mut s = self.st.borrow_mut();
            s.selected = id;
            s.over = None;
            s.full = false;
        }
        self.refresh();
    }

    /// Shows a work item of any project on its board.
    pub fn open_task(self: &Rc<Self>, task: &TaskItem) {
        {
            let mut s = self.st.borrow_mut();
            s.pid = task.project_id.clone();
            s.over = None;
            s.view = View::Items;
            s.filter = Filter::default();
            s.selected = Some(task.id.clone());
            s.full = false;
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
            self.act(self.store.update_task_from(before, task));
        }
    }

    /// Shows the board with `filter` on.
    pub fn show_items(self: &Rc<Self>, filter: Filter) {
        {
            let mut s = self.st.borrow_mut();
            s.over = None;
            s.view = View::Items;
            s.filter = filter;
            if std::mem::take(&mut s.full) {
                s.selected = None;
            }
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
        {
            let mut s = self.st.borrow_mut();
            s.over = None;
            s.layout = layout;
        }
        self.save_settings();
        self.refresh();
    }

    pub fn set_modules_list(self: &Rc<Self>, list: bool) {
        self.st.borrow_mut().modules_list = list;
        self.save_settings();
        self.refresh();
    }

    /// Folds a lane or a swimlane, or opens it.
    pub fn fold(self: &Rc<Self>, id: &str, on: bool) {
        self.st.borrow_mut().folded.insert(id.to_string(), on);
        self.save_settings();
        self.refresh();
    }

    /// Folds the Done lanes, or opens them when all are folded.
    pub fn fold_done(self: &Rc<Self>) {
        {
            let mut s = self.st.borrow_mut();
            let done: Vec<Lane> = s.lanes.iter().filter(|l| l.status == TaskStatus::Done).cloned().collect();
            let on = !done.iter().all(|lane| s.folded(lane));
            s.folded.extend(done.into_iter().map(|lane| (lane.id, on)));
        }
        self.save_settings();
        self.refresh();
    }

    /// Takes the keyboard off a widget that is about to go. GTK would give it to a neighbour a frame
    /// later, over what `refocus` or a redraw chose.
    pub fn let_go(&self, widget: &impl IsA<gtk::Widget>) {
        if gtk::prelude::RootExt::focus(&self.win).is_some_and(|w| &w == widget.as_ref() || w.is_ancestor(widget)) {
            gtk::prelude::GtkWindowExt::set_focus(&self.win, gtk::Widget::NONE);
        }
    }

    /// Gives the keyboard back to the card or row it was last on.
    pub fn refocus(self: &Rc<Self>) {
        if layer::is_open(self) {
            return;
        }
        if self.st.borrow().over == Some(Over::Archive) {
            return archive::focus(self);
        }
        let Some(id) = self.st.borrow().focused.clone() else { return };
        if gtk::prelude::RootExt::focus(&self.win).is_some_and(|w| w.is_ancestor(&self.page) && w.is_mapped()) {
            return;
        }
        if let Some(list) = self.list.borrow().as_ref() {
            list.focus(&id);
        } else if let Some(table) = self.table.borrow().as_ref() {
            table.focus();
        } else if let Some(calendar) = self.calendar.borrow().as_ref() {
            calendar.focus();
        } else if let Some(timeline) = self.timeline.borrow().as_ref() {
            timeline.focus();
        } else if let Some(sheet) = design::sheet(self) {
            sheet.focus();
        } else {
            ui::focus_named(self.page.upcast_ref(), &format!("card-{id}"));
        }
    }

    /// Finds the card or row the keyboard is on or in. A popover opened from it keeps it: what is chosen
    /// there is for that task.
    fn follow_focus(self: &Rc<Self>) {
        let Some(now) = gtk::prelude::RootExt::focus(&self.win) else { return };
        if now.ancestor(gtk::Popover::static_type()).is_some() {
            return;
        }
        let card = std::iter::successors(Some(now), |widget| widget.parent())
            .find_map(|widget| widget.widget_name().strip_prefix("card-").map(str::to_string));
        let row = || self.list.borrow().as_ref().and_then(|list| list.focused()).map(|(name, _)| name);
        let cell = || self.table.borrow().as_ref().and_then(|table| table.focused());
        let day = || self.calendar.borrow().as_ref().and_then(|calendar| calendar.focused());
        let bar = || self.timeline.borrow().as_ref().and_then(|timeline| timeline.focused());
        let id = card.or_else(row).or_else(cell).or_else(day).or_else(bar).filter(|id| self.task(id).is_some());
        self.set_focused(id);
    }

    /// Notes which task has the keyboard, and turns the commands for it on.
    pub fn set_focused(self: &Rc<Self>, id: Option<String>) {
        let mut s = self.st.borrow_mut();
        if s.focused != id {
            s.focused = id;
            drop(s);
            menu::update(self);
        }
    }

    /// Moves the task with the keyboard, or the open one, `step` lanes along the board, to that lane's top.
    pub fn move_selected(self: &Rc<Self>, step: i64) {
        let target = {
            let s = self.st.borrow();
            let Some(task) = s.current() else { return };
            let Some(at) = s.lanes.iter().position(|l| l.id == task.lane_id) else { return };
            let Some(lane) = usize::try_from(at as i64 + step).ok().and_then(|i| s.lanes.get(i)) else { return };
            (task.id.clone(), lane.id.clone())
        };
        board::move_task(self, &target.0, &target.1, 0, None);
    }

    pub fn done_selected(self: &Rc<Self>) {
        let target = {
            let s = self.st.borrow();
            let done = s.lanes.iter().find(|l| l.status == TaskStatus::Done);
            s.current().filter(|t| t.status != TaskStatus::Done).zip(done).map(|(t, l)| (t.id.clone(), l.id.clone()))
        };
        let Some((id, lane)) = target else { return };
        let list = self.list.borrow().clone();
        match list {
            Some(list) => list.finish(self, id, lane),
            None => board::move_task(self, &id, &lane, 0, None),
        }
    }

    pub fn backups(&self) -> PathBuf {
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

const STORE_FAILED: &str = "store-failed";

/// What agents held and is finished now: in a Done lane, or in the last of several In Progress lanes, where
/// it waits for a look.
fn finished(before: &[TaskItem], s: &State) -> Option<(String, String)> {
    let holds = |task: &TaskItem| matches!(task.agent_session, AgentSession::Working | AgentSession::Blocked);
    let doing: Vec<&Lane> = s.lanes.iter().filter(|lane| lane.status == TaskStatus::Doing).collect();
    let review = doing.last().filter(|_| doing.len() > 1).map(|lane| &lane.id);
    let done: Vec<(&TaskItem, &TaskItem)> = before
        .iter()
        .filter(|was| holds(was))
        .filter_map(|was| Some((was, s.tasks.iter().find(|now| now.id == was.id)?)))
        .filter(|(was, now)| !holds(now) && now.lane_id != was.lane_id)
        .filter(|(_, now)| now.status == TaskStatus::Done || Some(&now.lane_id) == review)
        .collect();
    let (was, now) = done.first()?;
    let key = s.projects.iter().find(|project| project.id == s.pid).map_or("", |project| project.key.as_str());
    let text = match done.len() {
        1 => format!("{} finished {}", was.agent, pages::task_id(key, now)),
        count => format!("{count} tasks are finished"),
    };
    Some((text, now.id.clone()))
}

fn load_settings(state: &mut State) {
    state.sidebar = true;
    state.accent = "project".into();
    state.text_size = 100;
    state.animations = true;
    state.ask_deletes = true;
    state.insights_archived = true;
    state.planning = true;
    state.up_next = true;
    state.show = [true, true, true, true, true, false, false, false];
    state.backlog_column = true;
    state.done_days = 30;
    state.timeline_scale = 1;
    state.panel_width = panel::WIDTH;
    state.updates = true;
    state.swipe = true;
    state.backups = true;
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
            "analyticsSpan" => state.insights_months = value == "month",
            "analyticsArchived" => state.insights_archived = value != "false",
            "appearance" => state.appearance = value.parse().unwrap_or(0),
            "accent" => state.accent = value.into(),
            "textSize" => state.text_size = zoom::nearest(value.parse().unwrap_or(100)),
            "sidebar" => state.sidebar = value != "false",
            "show" => value.chars().zip(state.show.iter_mut()).for_each(|(c, on)| *on = c != '0'),
            "backlog" => state.backlog_column = value != "false",
            "dense" => state.dense = value == "true",
            "swim" => {
                state.swim = Swim::ALL.iter().find(|(_, name, _)| *name == value).map(|s| s.0).unwrap_or_default()
            }
            "folded" => {
                state.folded = value
                    .split(',')
                    .filter_map(|part| part.split_once(':'))
                    .map(|(id, on)| (id.to_string(), on == "1"))
                    .collect()
            }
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
            "pinnedDesigns" => {
                state.pinned_designs = value.split(',').filter(|id| !id.is_empty()).map(str::to_string).collect()
            }
            "settingsTab" => {
                let pane = settings::PANES.iter().find(|(_, id, ..)| *id == value);
                state.settings_pane = pane.map(|(pane, ..)| *pane).unwrap_or_default()
            }
            "recent" => state.recent = value.split(',').filter(|one| !one.is_empty()).map(str::to_string).collect(),
            "doneShows" => state.done_shows = value.parse().unwrap_or(0),
            "newOnTop" => state.new_on_top = value == "true",
            "launchHome" => state.launch_home = value == "true",
            "swipe" => state.swipe = value != "false",
            "confirmDeletes" => state.ask_deletes = value != "false",
            "accessCard" => state.access_card = value.into(),
            "backups" => state.backups = value != "false",
            "planning" => state.planning = value != "false",
            "upNext" => state.up_next = value != "false",
            "calendarWeek" => state.calendar_week = value == "true",
            "firstDay" => state.first_day = value.parse().unwrap_or(0),
            "noDateFolded" => state.no_date_folded = value == "true",
            "panel" => state.panel_width = value.parse().unwrap_or(panel::WIDTH).clamp(340, 640),
            "scale" => state.timeline_scale = value.parse().unwrap_or(1),
            _ if key.starts_with("handOffOff.") => {
                state.hand_off_off.insert(key[11..].to_string(), value.into());
            }
            _ if key.starts_with("table.") => {
                state.sheets.insert(key[6..].to_string(), spreadsheet::Choices::parse(value));
            }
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
        page if page.starts_with("overview") || page.starts_with("project-") => View::Overview,
        page if page.starts_with("modules") => View::Modules,
        page if page.starts_with("insights") => View::Insights,
        page if page.starts_with("design") || page.starts_with("diagram") || page.starts_with("prototype") => {
            View::Design
        }
        _ => View::Items,
    };
    match page.as_str() {
        "task" => {
            s.selected = s.tasks.iter().find(|t| !t.notes.is_empty()).or(s.tasks.first()).map(|t| t.id.clone());
        }
        "overview-access" => s.access_card = s.pid.clone(),
        "page" | "review" | "handoff" => {
            let lanes: Vec<String> =
                s.lanes.iter().filter(|l| l.status == TaskStatus::Doing).map(|l| l.id.clone()).collect();
            let wanted = |t: &&TaskItem| {
                if page != "review" { !t.notes.is_empty() } else { Some(&t.lane_id) == lanes.last() }
            };
            s.selected = s.tasks.iter().find(wanted).map(|t| t.id.clone());
            s.full = true;
        }
        "modules-new" => s.module_form = Some(String::new()),
        "modules-list" => s.modules_list = true,
        "insights-more" => (s.insights_more, s.insights_months) = (true, true),
        "swimlanes" => s.swim = Swim::Module,
        "week" => s.calendar_week = true,
        "months" => s.timeline_scale = 2,
        "sorted" => {
            let pid = s.pid.clone();
            s.sheets.entry(pid).or_default().click(spreadsheet::Column::Due);
        }
        "filtered" => s.filter.kinds = vec![TaskKind::Improvement],
        "nothing" => {
            s.filter = Filter { kinds: vec![TaskKind::Bug], priorities: vec![Priority::Low], ..s.filter.clone() }
        }
        "chosen" => {
            s.chosen = s.tasks.iter().filter(|t| t.status == TaskStatus::Todo).take(2).map(|t| t.id.clone()).collect()
        }
        "folded" => {
            let lanes: Vec<Lane> = s.lanes.clone();
            s.folded = lanes.iter().map(|l| (l.id.clone(), l.status == TaskStatus::Todo)).collect();
        }
        _ => {}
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
            return states::failed(application, &store_path, &error.to_string());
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
    let toasts = toasts::Toasts::new();
    let over = gtk::Overlay::new();
    over.set_child(Some(&page));
    over.set_hexpand(true);
    over.set_vexpand(true);
    let scrim = ui::hbox(0);
    scrim.add_css_class("ob-scrim");
    let full_page = ui::vbox(0);
    let over_page = ui::vbox(0);
    for shade in [&scrim, &panel, &full_page, &over_page] {
        shade.set_visible(false);
        over.add_overlay(shade);
    }
    panel.set_halign(gtk::Align::End);
    over.add_overlay(&toasts.host);
    content.append(&over);
    let main = ui::vbox(0);
    main.set_hexpand(true);
    main.append(&handle);
    main.append(&content);
    root.append(&sidebar);
    root.append(&main);
    let layer = layer::Layer::new(root);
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
    zoom::begin(state.text_size);
    win.set_child(Some(&zoom::Zoom::new(&layer.over)));
    if state.launch_home {
        state.view = View::Home;
    }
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
        scrim,
        full_page,
        over_page,
        before_over: RefCell::default(),
        settings: RefCell::default(),
        project_page: RefCell::default(),
        new_project: RefCell::default(),
        archive: RefCell::default(),
        archive_show: Cell::default(),
        clashes: RefCell::default(),
        update: RefCell::default(),
        over_shown: Cell::new(None),
        st: RefCell::new(state),
        scroll: RefCell::default(),
        task_panel: RefCell::default(),
        task_page: RefCell::default(),
        sidebar_key: RefCell::default(),
        page_key: RefCell::default(),
        board: RefCell::default(),
        list: RefCell::default(),
        table: RefCell::default(),
        calendar: RefCell::default(),
        timeline: RefCell::default(),
        design: RefCell::default(),
        designs: RefCell::default(),
        prototype: RefCell::default(),
        bar: RefCell::default(),
        drag: RefCell::default(),
        limits: RefCell::default(),
        toasts,
        layer,
        new_task: RefCell::default(),
        draft: RefCell::default(),
        overview: RefCell::default(),
        modules: RefCell::default(),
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
        let (a, tier) = (a.clone(), Cell::new(0));
        surface.connect_width_notify(move |surface| {
            // The sidebar is a strip, the panel dims the page, a task's page has no facts at its right.
            let width = zoom::inside(surface.width());
            let now =
                [1100, 1052, 1000, 912].iter().filter(|least| width < **least).count() + usize::from(width < 1224) * 8;
            if tier.replace(now) != now {
                a.st.borrow_mut().compact = width < 1100;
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
        if !a.st.borrow().swipe {
            return glib::Propagation::Proceed;
        }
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
    zoom::listen(&app);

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

    let a = app.clone();
    win.connect_focus_widget_notify(move |_| {
        // Not in this call: a redraw that moves the keyboard still reads the state.
        let a = a.clone();
        glib::idle_add_local_once(move || a.follow_focus());
    });
    let keys = gtk::EventControllerKey::new();
    let a = app.clone();
    // Escape alone: every other key is a command's (menu.rs). A field or a popover has it first.
    keys.connect_key_pressed(move |_, key, code, mods| {
        if key == gdk::Key::F6 && toasts::focus(&a) {
            return glib::Propagation::Stop;
        }
        if key != gdk::Key::Escape {
            return if menu::digit(&a, code, mods) { glib::Propagation::Stop } else { glib::Propagation::Proceed };
        }
        // On the first start there is nothing under the page.
        if archive::back(&a) {
            return glib::Propagation::Stop;
        }
        if a.st.borrow().over.is_some() {
            a.close_over();
            return glib::Propagation::Stop;
        }
        if !a.st.borrow().chosen.is_empty() {
            a.st.borrow_mut().chosen.clear();
            a.refresh();
            return glib::Propagation::Stop;
        }
        if a.st.borrow().selected.is_none() {
            if a.st.borrow().view == View::Insights {
                insights::close(&a);
                return glib::Propagation::Stop;
            }
            return glib::Propagation::Proceed;
        }
        if a.st.borrow().full {
            a.close_page()
        } else {
            a.select(None)
        }
        glib::Propagation::Stop
    });
    win.add_controller(keys);
    let a = app.clone();
    let beside = gtk::GestureClick::new();
    beside.connect_pressed(move |_, _, _, _| a.select(None));
    app.scrim.add_controller(beside);
    layer::listen(&app);
    // The mouse's back button.
    let back = gtk::GestureClick::builder().button(8).build();
    let a = app.clone();
    back.connect_pressed(move |_, _, _, _| {
        let (full, over) = (a.st.borrow().full, a.st.borrow().over.is_some());
        if over {
            a.close_over();
        } else if full {
            a.close_page();
        } else if a.st.borrow().prototype.is_some() {
            prototype::close(&a);
        } else if a.st.borrow().view == View::Insights {
            insights::close(&a);
        }
    });
    win.add_controller(back);
    let a = app.clone();
    let asked = Cell::new(false);
    win.connect_close_request(move |_| {
        a.save_texts();
        // Something typed waits for an answer or could not be saved: the first time the window stays.
        let waits = layer::is_firm(&a) || toasts::has(&a, task_view::SAVE_FAILED);
        if waits && !asked.replace(true) {
            return glib::Propagation::Stop;
        }
        toasts::finish(&a);
        a.save_settings();
        pictures::forget();
        glib::Propagation::Proceed
    });

    // Agents write through their own connection; `data_version` moves only then. One cheap query a
    // second while the window exists, and a backup check once an hour.
    let a = app.clone();
    let (ticks, day) = (Cell::new(0u32), RefCell::new(ui::today()));
    glib::timeout_add_seconds_local(1, move || {
        if a.store.data_version().unwrap_or(0) != a.st.borrow().version {
            a.refresh();
        }
        // Home says how long ago things were, and every page what is due today.
        let today = ui::today();
        if day.replace(today.clone()) != today
            || (ticks.get().is_multiple_of(60) && a.st.borrow().view == View::Home && !a.st.borrow().full)
        {
            a.refresh();
        }
        if ticks.replace(ticks.get() + 1).is_multiple_of(3600) && a.st.borrow().backups {
            a.back_up_if_due();
        }
        glib::ControlFlow::Continue
    });

    let page = test_page(&app);
    app.rebuild();
    win.present();
    match page.as_deref() {
        Some(state) if state.starts_with("search") => palette::open(
            &app,
            match state {
                "search-find" => "export",
                "search-nothing" => "a page about cats",
                _ => "",
            },
        ),
        Some(state) if state.starts_with("settings") => {
            let wanted = state.strip_prefix("settings-").unwrap_or("appearance");
            if let Some((pane, ..)) = settings::PANES.iter().find(|(_, id, ..)| *id == wanted) {
                app.st.borrow_mut().settings_pane = *pane;
            }
            settings::open(&app);
        }
        Some(state) if state.starts_with("project-") => {
            let wanted = state.strip_prefix("project-").unwrap_or_default();
            let found = project_settings::SECTIONS.iter().find(|(_, (id, ..))| wanted.starts_with(id));
            project_settings::open_at(&app, found.map(|(section, _)| *section).unwrap_or_default());
            let (a, wanted) = (app.clone(), wanted.to_string());
            glib::timeout_add_local_once(std::time::Duration::from_millis(700), move || {
                let press = match wanted.as_str() {
                    "labels-edit" => "label-edit-Bug",
                    "columns-delete" => "column-delete-In Progress",
                    "danger-ask" => "project-delete",
                    _ => return,
                };
                let button = ui::find_named(a.over_page.upcast_ref(), press).and_downcast::<gtk::Button>();
                button.inspect(|button| button.emit_clicked());
            });
        }
        Some("new-project") => new_project::open(&app),
        Some(state) if state.starts_with("archive") => {
            archive::open(&app, archive::Show::Everything);
            if state == "archive-open" {
                let a = app.clone();
                glib::timeout_add_local_once(std::time::Duration::from_millis(900), move || archive::test_open(&a));
            }
        }
        Some("confirm") => {
            let id = app.st.borrow().tasks.first().map(|task| task.id.clone());
            id.inspect(|id| board::delete_task(&app, id));
        }
        Some("conflict") => {
            let clash = dialogs::Clash {
                title: "claude changed this while you typed".into(),
                help: "Description of OB-7. Both versions are kept until you pick one.".into(),
                mine: "Short bio and a photo.".into(),
                theirs: "Short bio, photo, and links to past work.".into(),
                who: "claude, 1 minute ago".into(),
                done: Box::new(|_| {}),
            };
            dialogs::pick_text(&app, clash);
        }
        Some("error") => app.fail(CoreError::Storage { message: "disk I/O error".into() }),
        Some("update") => {
            app.update.replace(Some(update::News::Ready("1.2.0".into(), "tavlane".into())));
            app.refresh();
        }
        Some(state) if state.starts_with("new-task") => {
            new_task::open(&app, None);
            let (a, state) = (app.clone(), state.to_string());
            glib::timeout_add_local_once(std::time::Duration::from_millis(700), move || {
                let window = a.new_task.borrow().clone();
                window.inspect(|window| window.test_state(&a, &state));
            });
        }
        Some(state) if (state.starts_with("design-")) || state.starts_with("diagram") => {
            let (a, state) = (app.clone(), state.to_string());
            glib::timeout_add_local_once(std::time::Duration::from_millis(900), move || design::test_state(&a, &state));
        }
        Some(state) if state.starts_with("prototype") => prototype::test_state(&app, state),
        Some(state) if state.starts_with("overview-") && state != "overview-access" => {
            let (a, state) = (app.clone(), state.to_string());
            glib::timeout_add_local_once(std::time::Duration::from_millis(700), move || {
                let page = a.overview.borrow().clone();
                page.inspect(|page| page.test_state(&a, &state));
            });
        }
        // These hang on the window, so they open once it is there.
        Some(
            over @ ("theme" | "projects" | "menu" | "filter" | "display" | "toast" | "date" | "cell" | "columns"
            | "drag" | "undated" | "add" | "handoff"),
        ) => {
            let (a, over) = (app.clone(), over.to_string());
            glib::timeout_add_local_once(std::time::Duration::from_millis(700), move || match over.as_str() {
                "projects" => sidebar::show_projects(&a),
                "handoff" => {
                    let id = a.st.borrow().selected.clone();
                    id.inspect(|id| handoff::show(&a, id));
                }
                "menu" => a.menu.popup(),
                "filter" => pages::show_filter(&a, &a.page),
                "display" => pages::show_display(&a, &a.page),
                "cell" | "columns" => {
                    let table = a.table.borrow().clone();
                    if let Some(table) = table {
                        table.test_state(&a, over == "cell");
                    }
                }
                "drag" | "undated" | "add" => {
                    let (calendar, timeline) = (a.calendar.borrow().clone(), a.timeline.borrow().clone());
                    calendar.inspect(|calendar| calendar.test_state(over == "add"));
                    timeline.inspect(|timeline| timeline.test_state(&a, over == "drag"));
                }
                "toast" => {
                    let id = a.st.borrow().tasks.first().map(|t| t.id.clone());
                    a.set_focused(id);
                    a.done_selected();
                }
                "date" => {
                    let id = a.st.borrow().tasks.first().map(|t| t.id.clone());
                    picks::show(&a, picks::Pick::Due, id.into_iter().collect(), &a.page);
                }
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
