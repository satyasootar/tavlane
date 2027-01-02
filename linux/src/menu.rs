//! The one table of commands: the app menu, the keyboard, and the Ctrl K bar come from it. Each is an
//! action of the window (`win.<id>`), so GTK shows its keys in the menu and leaves out what can't run now.

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;

use crate::project_settings::{self, Section};
use crate::{
    A, Layout, State, View, archive, board, dialogs, new_project, new_task, pages, palette, picks, settings, ui, zoom,
};

pub struct Command {
    pub id: &'static str,
    pub title: &'static str,
    /// Keys as GTK writes them; the first is shown.
    pub keys: &'static [&'static str],
    menu: Menu,
    /// Whether it can run now.
    pub on: fn(&State) -> bool,
    pub run: fn(&A),
}

#[derive(Clone, Copy, PartialEq)]
enum Menu {
    File,
    View,
    Go,
    Project,
    Task,
    App,
}

const fn command(
    menu: Menu,
    id: &'static str,
    title: &'static str,
    keys: &'static [&'static str],
    on: fn(&State) -> bool,
    run: fn(&A),
) -> Command {
    Command { id, title, keys, menu, on, run }
}

fn always(_: &State) -> bool {
    true
}
fn project(s: &State) -> bool {
    !s.pid.is_empty()
}
fn design(s: &State) -> bool {
    s.view == View::Design && s.pages.len() > 1 && s.prototype.is_none()
}
fn prototype(s: &State) -> bool {
    s.view == View::Design && s.prototype.is_some()
}
fn task(s: &State) -> bool {
    s.focused.is_some() || s.selected.is_some()
}

fn layout(app: &A, layout: Layout) {
    app.st.borrow_mut().view = View::Items;
    app.set_layout(layout);
}

fn with_project(app: &A, f: impl Fn(&A, tavlane_core::Project)) {
    if let Some(project) = app.project() {
        f(app, project);
    }
}

fn with_task(app: &A, f: impl Fn(&A, &str)) {
    let id = app.st.borrow().current().map(|task| task.id.clone());
    id.inspect(|id| f(app, id));
}

/// Whether a command can run now. Under Settings there is no task to work on.
pub fn can(s: &State, command: &Command) -> bool {
    (command.on)(s) && (s.over.is_none() || command.menu != Menu::Task || command.id == "back")
}

/// The icon a command has in Search.
pub fn icon(id: &str) -> &'static str {
    match id {
        "new-task" | "new-project" | "new-module" | "sample" => "plus",
        "view-board" => "kanban",
        "view-list" => "list",
        "view-table" => "table",
        "view-calendar" => "calendar",
        "view-timeline" => "gantt",
        "filter" => "filter",
        "insights" => "insights",
        "sidebar" => "sidebar",
        "home" => "home",
        "tab-overview" => "grid",
        "tab-tasks" | "mark-done" => "tasks",
        "tab-modules" => "layers",
        "tab-labels" => "tag",
        "tab-design" => "canvas",
        "archive" | "archive-task" => "archive",
        "all-projects" => "folder",
        "hand-off" => "hand-off",
        "add-prototype" | "reload-prototype" => "play",
        "edit-theme" => "moon",
        "project-settings" | "settings" => "gear",
        "open-task" => "expand",
        "add-link" => "link",
        "copy-id" => "rectangle",
        "delete-task" => "trash",
        "shortcuts" => "book",
        "check-updates" => "refresh",
        "back" | "previous-page" | "previous-task" | "previous-project" => "back",
        "next-lane" | "next-page" | "next-task" | "next-project" => "chevron",
        "previous-lane" => "back",
        "exit" | "close-task" => "close",
        _ => "arrow-up-right",
    }
}

pub const COMMANDS: &[Command] = &[
    command(Menu::File, "new-task", "New task", &["<Ctrl>n"], project, |a| new_task::open(a, None)),
    command(Menu::File, "new-project", "New project", &["<Ctrl><Shift>n"], always, new_project::open),
    command(Menu::File, "sample", "Look around with sample tasks", &[], |s| s.projects.is_empty(), new_project::sample),
    command(Menu::File, "import", "Import", &["<Ctrl><Shift>i"], always, dialogs::import),
    command(Menu::File, "export", "Export", &["<Ctrl><Shift>e"], always, |a| dialogs::export(a, None)),
    command(Menu::View, "view-board", "Board", &["<Ctrl><Shift>1"], project, |a| layout(a, Layout::Kanban)),
    command(Menu::View, "view-list", "List", &["<Ctrl><Shift>2"], project, |a| layout(a, Layout::List)),
    command(Menu::View, "view-table", "Table", &["<Ctrl><Shift>3"], project, |a| layout(a, Layout::Table)),
    command(Menu::View, "view-calendar", "Calendar", &["<Ctrl><Shift>4"], project, |a| layout(a, Layout::Calendar)),
    command(Menu::View, "view-timeline", "Timeline", &["<Ctrl><Shift>5"], project, |a| layout(a, Layout::Gantt)),
    command(
        Menu::View,
        "filter",
        "Filter",
        &[],
        |s| project(s) && s.view == View::Items && s.over.is_none() && !s.full,
        |a| {
            let button = ui::find_named(a.page.upcast_ref(), "open-filter");
            button.inspect(|button| pages::show_filter(a, button));
        },
    ),
    command(Menu::View, "fold-done", "Fold or open Done", &["<Ctrl><Shift>d"], project, |a| a.fold_done()),
    command(Menu::View, "sidebar", "Sidebar as icons", &["<Ctrl>s"], always, |a| a.toggle_sidebar()),
    command(
        Menu::View,
        "text-larger",
        "Larger text",
        &["<Ctrl>plus", "<Ctrl>equal", "<Ctrl>KP_Add"],
        |s| s.text_size < 150,
        |a| zoom::step(a, 1),
    ),
    command(
        Menu::View,
        "text-smaller",
        "Smaller text",
        &["<Ctrl>minus", "<Ctrl>KP_Subtract"],
        |s| s.text_size > 80,
        |a| zoom::step(a, -1),
    ),
    command(Menu::View, "text-reset", "Normal text size", &[], |s| s.text_size != 100, |a| zoom::set(a, 100)),
    command(Menu::Go, "home", "Home", &["<Ctrl>0"], always, |a| a.go(View::Home)),
    command(Menu::Go, "tab-overview", "Overview", &["<Ctrl>1"], project, |a| a.go(View::Overview)),
    command(Menu::Go, "tab-tasks", "Tasks", &["<Ctrl>2"], project, |a| a.go(View::Items)),
    command(Menu::Go, "tab-modules", "Modules", &["<Ctrl>3"], project, |a| a.go(View::Modules)),
    command(Menu::View, "insights", "Insights", &[], project, crate::insights::open),
    command(Menu::Go, "tab-labels", "Labels", &["<Ctrl>4"], project, |a| project_settings::open_at(a, Section::Labels)),
    command(Menu::Go, "tab-design", "Design", &["<Ctrl>5"], project, |a| a.go(View::Design)),
    command(Menu::Go, "previous-page", "Previous page", &["<Ctrl>Page_Up"], design, |a| {
        crate::design::step_page(a, -1)
    }),
    command(Menu::Go, "next-page", "Next page", &["<Ctrl>Page_Down"], design, |a| crate::design::step_page(a, 1)),
    command(Menu::Go, "archive", "Archive", &[], always, |a| archive::open(a, archive::Show::Everything)),
    command(Menu::Go, "next-project", "Next project", &["<Ctrl>Tab", "<Ctrl><Alt>Right"], project, |a| {
        a.step_project(1)
    }),
    command(
        Menu::Go,
        "previous-project",
        "Previous project",
        &["<Ctrl><Shift>ISO_Left_Tab", "<Ctrl><Alt>Left"],
        project,
        |a| a.step_project(-1),
    ),
    command(Menu::Go, "all-projects", "All projects", &["<Ctrl>p"], project, crate::sidebar::show_projects),
    command(Menu::Project, "edit-theme", "Edit theme", &["<Ctrl><Shift>t"], project, |a| {
        with_project(a, |a, p| dialogs::edit_theme(a, &p))
    }),
    command(Menu::Project, "project-settings", "Project settings", &["<Ctrl><Alt>comma"], project, |a| {
        project_settings::open_at(a, Section::Details)
    }),
    command(Menu::Project, "change-icon", "Change icon", &["<Ctrl><Alt>i"], project, |a| {
        with_project(a, |a, p| dialogs::change_icon(a, &a.sidebar, gtk::PositionType::Right, &p))
    }),
    command(Menu::Project, "add-prototype", "Add prototype", &["<Ctrl>6"], project, crate::design::go_add_prototype),
    command(Menu::View, "reload-prototype", "Reload prototype", &["F5"], prototype, crate::prototype::reload),
    command(
        Menu::View,
        "prototype-comments",
        "Comments and Adjust",
        &["<Ctrl><Shift>c"],
        prototype,
        crate::prototype::toggle_side,
    ),
    command(Menu::Project, "new-module", "New module", &["<Ctrl><Alt>m"], project, crate::modules::new),
    command(Menu::Project, "export-project", "Export project", &["<Ctrl><Alt>e"], project, |a| {
        with_project(a, |a, p| dialogs::export(a, Some(p)))
    }),
    command(Menu::Task, "next-lane", "Move to next column", &["<Ctrl>bracketright"], task, |a| a.move_selected(1)),
    command(Menu::Task, "previous-lane", "Move to previous column", &["<Ctrl>bracketleft"], task, |a| {
        a.move_selected(-1)
    }),
    command(Menu::Task, "mark-done", "Mark as done", &["<Ctrl>Return"], task, |a| a.done_selected()),
    command(
        Menu::Task,
        "open-task",
        "Open full page",
        &["<Ctrl>o"],
        |s| s.current().is_some() && !s.full,
        |a| {
            let id = a.st.borrow().current().map(|task| task.id.clone());
            id.inspect(|id| a.open_page(id));
        },
    ),
    command(Menu::Task, "previous-task", "Previous task", &["<Ctrl>Up"], |s| s.full, |a| a.step_page(-1)),
    command(Menu::Task, "next-task", "Next task", &["<Ctrl>Down"], |s| s.full, |a| a.step_page(1)),
    command(
        Menu::Task,
        "add-link",
        "Link",
        &["<Ctrl>l"],
        |s| s.selected.is_some(),
        |a| {
            let full = a.st.borrow().full;
            if full { crate::task_page::add_link(a) } else { crate::panel::add_link(a) }
        },
    ),
    command(Menu::Project, "hand-off", "Hand off", &["<Ctrl><Shift>h"], project, |a| {
        let id = crate::handoff::selection(a);
        id.inspect(|id| crate::handoff::show_for(a, id, None, None));
    }),
    command(
        Menu::Task,
        "back",
        "Go back",
        &["<Alt>Left"],
        |s| s.full || s.view == View::Insights || s.over.is_some(),
        |a| {
            if a.st.borrow().over.is_some() {
                return a.close_over();
            }
            if a.st.borrow().full { a.close_page() } else { crate::insights::close(a) }
        },
    ),
    command(Menu::Task, "copy-id", "Copy id", &[], task, |a| {
        with_task(a, |a, id| crate::design::copy(a, &board::name(a, id), &format!("{} copied", board::name(a, id))))
    }),
    command(Menu::Task, "archive-task", "Archive", &[], task, |a| {
        with_task(a, |a, id| picks::archive(a, vec![id.into()]))
    }),
    command(Menu::Task, "delete-task", "Delete", &[], task, |a| with_task(a, board::delete_task)),
    command(Menu::Task, "close-task", "Close the task", &[], |s| s.selected.is_some(), |a| a.select(None)),
    command(Menu::App, "search", "Search and commands", &["<Ctrl>k"], always, |a| palette::open(a, "")),
    command(Menu::App, "commands", "Run a command", &["<Ctrl><Shift>p"], always, |a| palette::open(a, ">")),
    command(Menu::App, "settings", "Settings", &["<Ctrl>comma"], always, settings::toggle),
    command(Menu::App, "shortcuts", "Keyboard shortcuts", &["<Ctrl>slash"], always, shortcuts),
    command(Menu::App, "check-updates", "Check for updates", &[], always, |a| crate::update::check(a, false)),
    command(Menu::App, "exit", "Exit", &["<Ctrl>q"], always, |a| a.win.close()),
];

/// Makes the window's actions and their keys, once.
pub fn install(app: &A, application: &gtk::Application) {
    for command in COMMANDS {
        let action = gio::SimpleAction::new(command.id, None);
        let (a, run) = (app.clone(), command.run);
        action.connect_activate(move |_, _| run(&a));
        app.win.add_action(&action);
        application.set_accels_for_action(&format!("win.{}", command.id), command.keys);
    }
    // The first nine projects, by their place.
    let go = gio::SimpleAction::new("go", Some(glib::VariantTy::INT32));
    let a = app.clone();
    go.connect_activate(move |_, at| {
        let at = at.and_then(|v| v.get::<i32>()).unwrap_or(0) as usize;
        let pid = a.st.borrow().projects.get(at).map(|p| p.id.clone());
        if let Some(pid) = pid.filter(|_| !crate::layer::is_open(&a)) {
            a.open_project(&pid);
        }
    });
    app.win.add_action(&go);
    for at in 0..9 {
        application.set_accels_for_action(&format!("win.go({at})"), &[&format!("<Alt>{}", at + 1)]);
    }
    let menu = gio::SimpleAction::new("menu", None);
    let button = app.menu.clone();
    menu.connect_activate(move |_, _| button.popup());
    app.win.add_action(&menu);
    application.set_accels_for_action("win.menu", &["F10"]);
}

/// Runs the command of Ctrl Shift and a digit. GTK compares keys by what they type, and with Shift a
/// digit's key types something else, another thing on each keyboard: so this asks which key it is.
pub fn digit(app: &A, code: u32, mods: gdk::ModifierType) -> bool {
    let both = gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::SHIFT_MASK;
    if crate::layer::is_open(app) || !mods.contains(both) || mods.contains(gdk::ModifierType::ALT_MASK) {
        return false;
    }
    let typed = gtk::prelude::WidgetExt::display(&app.win).map_keycode(code).unwrap_or_default();
    let digit = typed.iter().find_map(|(_, key)| key.to_unicode().filter(char::is_ascii_digit));
    let Some(keys) = digit.map(|digit| format!("<Ctrl><Shift>{digit}")) else { return false };
    let command = COMMANDS.iter().find(|c| c.keys.contains(&keys.as_str()) && can(&app.st.borrow(), c));
    command.map(|command| (command.run)(app)).is_some()
}

/// What can run now: the others are not in the menu, and their keys do nothing.
pub fn update(app: &A) {
    // Under New task or Search nothing else runs.
    let (over, firm) = (crate::layer::is_open(app), crate::layer::is_firm(app));
    let s = app.st.borrow();
    for command in COMMANDS {
        if let Some(action) = app.win.lookup_action(command.id).and_downcast::<gio::SimpleAction>() {
            action.set_enabled(
                can(&s, command)
                    && (!over
                        || !firm
                            && matches!(
                                command.id,
                                "new-task" | "search" | "commands" | "text-larger" | "text-smaller"
                            )),
            );
        }
    }
}

/// The app menu: a submenu a group, then the app's own commands.
pub fn model(app: &A) -> gio::Menu {
    let line = |title: &str, action: &str| {
        let item = gio::MenuItem::new(Some(title), Some(action));
        item.set_attribute_value("hidden-when", Some(&"action-disabled".to_variant()));
        item
    };
    let of = |menu: Menu| {
        let list = gio::Menu::new();
        for command in COMMANDS.iter().filter(|command| command.menu == menu) {
            list.append_item(&line(command.title, &format!("win.{}", command.id)));
        }
        list
    };
    let root = gio::Menu::new();
    let groups = gio::Menu::new();
    groups.append_submenu(Some("File"), &of(Menu::File));
    groups.append_submenu(Some("View"), &of(Menu::View));
    let go = of(Menu::Go);
    let projects = gio::Menu::new();
    for (at, project) in app.st.borrow().projects.iter().take(9).enumerate() {
        projects.append_item(&line(&format!("Go to {}", project.name), &format!("win.go({at})")));
    }
    go.append_section(None, &projects);
    groups.append_submenu(Some("Go"), &go);
    if !app.st.borrow().pid.is_empty() {
        groups.append_submenu(Some("Project"), &of(Menu::Project));
    }
    if task(&app.st.borrow()) {
        groups.append_submenu(Some("Task"), &of(Menu::Task));
    }
    root.append_section(None, &groups);
    root.append_section(None, &of(Menu::App));
    root
}

/// A command's first keys as people read them: `Ctrl Shift N`.
pub fn keys(command: &Command) -> String {
    let Some((key, mods)) = command.keys.first().and_then(|keys| gtk::accelerator_parse(*keys)) else {
        return String::new();
    };
    gtk::accelerator_get_label(key, mods).replace('+', " ")
}

fn shortcuts(app: &A) {
    let (window, body) = dialogs::modal(app, "Keyboard shortcuts", 420);
    let list = ui::vbox(0);
    let more = [("Go to a project", "Alt 1 to Alt 9"), ("App menu", "F10"), ("Close the task or a window", "Esc")];
    let commands = COMMANDS.iter().map(|c| (c.title, keys(c))).filter(|(_, keys)| !keys.is_empty());
    for (title, keys) in commands.chain(more.map(|(title, keys)| (title, keys.to_string()))) {
        let row = ui::hbox(12);
        row.add_css_class("ob-sep");
        row.set_height_request(32);
        let name = ui::lbl(title, "");
        name.set_hexpand(true);
        row.append(&name);
        row.append(&ui::lbl(&keys, "faint small"));
        list.append(&row);
    }
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .min_content_height(460)
        .child(&list)
        .build();
    body.append(&scroller);
    window.present();
}

#[cfg(test)]
mod tests {
    use super::COMMANDS;

    #[test]
    fn every_command_has_its_own_id_and_keys() {
        let mut ids: Vec<_> = COMMANDS.iter().map(|c| c.id).collect();
        let mut keys: Vec<_> = COMMANDS.iter().flat_map(|c| c.keys).collect();
        let (all_ids, all_keys) = (ids.len(), keys.len());
        ids.sort();
        ids.dedup();
        keys.sort();
        keys.dedup();
        assert_eq!((ids.len(), keys.len()), (all_ids, all_keys));
    }
}
