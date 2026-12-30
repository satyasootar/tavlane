//! The sidebar, 224 px: the project switcher and Search, New task, Home, the project's pages with
//! their counts, what is pinned, its modules and labels, the card of the agent at work, and the
//! app's own icons. Hidden (Ctrl S, or a narrow window) it is a strip of icons, 52 px.

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use tavlane_core::{AgentSession, PinKind, Priority, TaskItem, TaskStatus};

use crate::ui::{self, Glyph};
use crate::{A, Filter, Over, State, View, dialogs, motion, progress, project_settings, update};

const PAGES: [(View, &str, &str); 4] = [
    (View::Overview, "grid", "Overview"),
    (View::Items, "tasks", "Tasks"),
    (View::Design, "canvas", "Design"),
    (View::Modules, "layers", "Modules"),
];

fn row(icon: &impl IsA<gtk::Widget>, text: &str, selected: bool, f: impl Fn() + 'static) -> gtk::Box {
    let row = ui::tab_stop(gtk::Orientation::Horizontal, 10);
    row.add_css_class("ob-row");
    if selected {
        row.add_css_class("ob-sel");
    }
    row.append(icon);
    let label = ui::lbl(text, "");
    label.set_hexpand(true);
    row.append(&label);
    ui::on_click(&row, f);
    row
}

/// The number at a row's end, in the late color when `late` says why.
fn count(row: &gtk::Box, text: &str, late: Option<&str>) {
    let number = ui::lbl(text, if late.is_some() { "count late" } else { "count" });
    number.set_tooltip_text(late);
    row.append(&number);
}

/// The task an agent works on here, or else the one to do next: blocked and working first, then To
/// Do by priority, due date, and place.
fn next_up(s: &State) -> Option<(&TaskItem, bool)> {
    let held = s.tasks.iter().filter(|t| t.agent_session.holds() && t.status != TaskStatus::Done);
    if let Some(task) = held.min_by_key(|t| t.agent_session != AgentSession::Blocked) {
        return Some((task, true));
    }
    let rank = |p: Priority| ui::PRIOS.iter().position(|other| *other == p);
    s.tasks
        .iter()
        .filter(|t| t.status == TaskStatus::Todo)
        .min_by_key(|t| (rank(t.priority), t.due_date.is_none(), t.due_date.clone(), t.sort_order))
        .map(|task| (task, false))
}

/// Open and late tasks of the project: what the Tasks row counts.
fn counts(s: &State) -> (usize, usize) {
    let today = ui::today();
    let open = s.tasks.iter().filter(|t| t.status != TaskStatus::Done);
    let late = open.clone().filter(|t| t.due_date.as_ref().is_some_and(|due| *due < today));
    (open.count(), late.count())
}

/// Everything the sidebar shows. Of the tasks it shows only the pinned ones, the next one, the
/// counts, and how far a module is.
fn key(app: &A) -> String {
    let s = app.st.borrow();
    let counted: Vec<_> = s.tasks.iter().map(|t| (&t.module_id, &t.lane_id, t.status, &t.label_ids)).collect();
    let pinned: Vec<_> = s
        .tasks
        .iter()
        .filter(|t| s.pins.iter().any(|p| p.item_id == t.id))
        .map(|t| (&t.id, &t.title, t.status, s.selected.as_ref() == Some(&t.id)))
        .collect();
    let next = next_up(&s).map(|(t, live)| (&t.id, &t.title, &t.agent, t.agent_session, live));
    let looks = (app.dark(), app.accent().css(), s.sidebar_shown(), s.planning, s.up_next, s.tint);
    let shows = (looks, s.over, s.view, &s.pid, &s.filter, counts(&s), next);
    let designs = (&s.pages, &s.pinned_designs, app.designs.borrow().editor.page.clone(), &s.prototype);
    format!(
        "{shows:?}{designs:?}{:?}{:?}{:?}{:?}{:?}{:?}{counted:?}{pinned:?}",
        app.update.borrow(),
        s.projects,
        s.lanes,
        s.modules,
        s.labels,
        s.pins
    )
}

pub fn build(app: &A) {
    let key = key(app);
    if app.sidebar_key.replace(key.clone()) == key {
        return;
    }
    // The keyboard goes on from the row or button it was on.
    let focused = gtk::prelude::RootExt::focus(&app.win)
        .filter(|widget| widget.is_ancestor(&app.sidebar))
        .map(|widget| widget.widget_name().to_string());
    ui::clear(&app.sidebar);
    let full = app.st.borrow().sidebar_shown();
    app.sidebar.set_size_request(if full { 224 } else { 52 }, -1);
    if full {
        whole(app)
    } else {
        strip(app)
    }
    if let Some(name) = focused.filter(|name| !name.is_empty()) {
        ui::focus_named(app.sidebar.upcast_ref(), &name);
    }
}

/// The window's buttons, where the desktop has them at the left; they take no room otherwise.
fn left_controls() -> gtk::WindowControls {
    let controls = gtk::WindowControls::new(gtk::PackType::Start);
    controls.set_valign(gtk::Align::Center);
    controls.bind_property("empty", &controls, "visible").sync_create().invert_boolean().build();
    controls
}

/// Selected only when no module or label narrows the page: then that row is the selected one.
fn here(s: &State, view: View) -> bool {
    if matches!(s.over, Some(Over::Project(_))) {
        return view == View::Overview;
    }
    s.over.is_none()
        && (s.view == view || (s.view, view) == (View::Insights, View::Items))
        && (view != View::Items || !s.filter.active())
}

fn whole(app: &A) {
    let bar = &app.sidebar;
    let s = app.st.borrow();
    let project = s.projects.iter().find(|p| p.id == s.pid);

    let top = ui::hbox(2);
    top.set_height_request(44);
    top.append(&left_controls());
    let switch = ui::hbox(8);
    match project {
        Some(p) => {
            let tile = ui::project_tile(p, 20);
            // A project that was just made: its tile grows in.
            if s.arrived == p.id {
                tile.add_css_class("ob-arrives");
            }
            switch.append(&tile)
        }
        None => switch.append(&ui::icon("folder")),
    }
    let name = ui::lbl(project.map_or("No project", |p| p.name.as_str()), "");
    // The sidebar's width decides, not the longest name.
    name.set_max_width_chars(1);
    name.set_hexpand(true);
    switch.append(&name);
    switch.append(&ui::glyph(Glyph::Icon("chevron-up-down"), 14));
    let a = app.clone();
    let switcher = ui::button(&switch, "switch", "Projects (Ctrl P)", move || show_projects(&a));
    switcher.set_widget_name("sidebar-project-switch");
    switcher.set_hexpand(true);
    top.append(&switcher);
    let a = app.clone();
    top.append(&ui::button(&ui::icon("search"), "bare", "Search (Ctrl K)", move || crate::palette::open(&a, "")));
    let handle = gtk::WindowHandle::new();
    handle.set_child(Some(&top));
    bar.append(&handle);

    let list = ui::vbox(1);
    let new = ui::hbox(10);
    new.append(&ui::icon("plus"));
    let label = ui::lbl("New task", "");
    label.set_hexpand(true);
    new.append(&label);
    new.append(&ui::lbl("Ctrl N", "count"));
    let a = app.clone();
    let new = ui::button(&new, "new", "", move || crate::new_task::open(&a, None));
    new.set_widget_name("sidebar-new-item");
    new.set_margin_bottom(8);
    new.set_sensitive(project.is_some());
    list.append(&new);

    let a = app.clone();
    let home = row(&ui::icon("home"), "Home", s.view == View::Home, move || a.go(View::Home));
    home.set_widget_name("sidebar-home");
    home.set_margin_bottom(12);
    list.append(&home);
    if project.is_some() {
        let (open, late) = counts(&s);
        for (view, icon, title) in PAGES {
            let a = app.clone();
            let page = row(&ui::icon(icon), title, here(&s, view), move || a.go(view));
            page.set_widget_name(&format!("sidebar-{title}"));
            if view == View::Items {
                let why = (late > 0).then(|| format!("{late} late"));
                count(&page, &open.to_string(), why.as_deref());
            }
            if view == View::Design && !s.pages.is_empty() {
                count(&page, &s.pages.len().to_string(), None);
            }
            list.append(&page);
        }
        pinned(app, &s, &list);
        if s.planning {
            planning(app, &s, &list);
        }
    }
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment("sidebar"))
        .vexpand(true)
        .child(&list)
        .build();
    bar.append(&scroller);

    if s.up_next
        && let Some((task, live)) = next_up(&s)
    {
        bar.append(&card(app, task, live));
    }
    update::card(app).inspect(|card| bar.append(card));

    let bottom = ui::hbox(2);
    bottom.set_margin_top(8);
    for (icon, tip, name, run) in APP_ICONS {
        let a = app.clone();
        let button = ui::button(&ui::icon(icon), "bare", tip, move || run(&a));
        button.set_widget_name(name);
        bottom.append(&button);
    }
    bottom.append(&ui::spacer());
    let a = app.clone();
    let hide = ui::button(&ui::icon("sidebar"), "bare", "Hide sidebar (Ctrl S)", move || a.toggle_sidebar());
    hide.set_widget_name("sidebar-toggle");
    bottom.append(&hide);
    bar.append(&bottom);
}

type AppIcon = (&'static str, &'static str, &'static str, fn(&A));
const APP_ICONS: [AppIcon; 2] = [
    ("gear", "Settings (Ctrl ,)", "sidebar-settings", crate::settings::toggle),
    ("archive", "Archive", "sidebar-archive", |a| crate::archive::open(a, crate::archive::Show::Everything)),
];

/// `claude is working`, or Up next, with the task's title; a click opens it.
fn card(app: &A, task: &TaskItem, live: bool) -> gtk::Box {
    let card = ui::tab_stop(gtk::Orientation::Vertical, 2);
    card.add_css_class("ob-live-card");
    card.set_widget_name("sidebar-up-next");
    let head = ui::hbox(7);
    if live {
        let dot = ui::hbox(0);
        dot.add_css_class("ob-dot");
        dot.set_valign(gtk::Align::Center);
        motion::live(&dot);
        head.append(&dot);
    }
    let says = match (live, task.agent_session) {
        (false, _) => "Up next".to_string(),
        (true, AgentSession::Blocked) => format!("{} needs you", task.agent),
        _ => format!("{} is working", task.agent),
    };
    head.append(&ui::lbl(&says, "faint small"));
    card.append(&head);
    let title = ui::lbl(&task.title, "");
    title.set_max_width_chars(1);
    title.set_hexpand(true);
    card.append(&title);
    let (a, id) = (app.clone(), task.id.clone());
    ui::on_click(&card, move || {
        a.st.borrow_mut().view = View::Items;
        a.select(Some(id.clone()));
    });
    card
}

/// The pinned design pages and prototypes of the project: the id people see, the name, and the icon.
fn pinned_designs(app: &A, s: &State) -> Vec<(String, String, &'static str)> {
    let Some(key) = s.projects.iter().find(|p| p.id == s.pid).map(|p| &p.key) else { return Vec::new() };
    let own: Vec<&String> =
        s.pinned_designs.iter().filter(|id| id.rsplit_once('-').is_some_and(|(k, _)| k == key)).collect();
    if own.is_empty() {
        return Vec::new();
    }
    let prototypes = app.store.prototypes(s.pid.clone(), false).unwrap_or_default();
    let named = |id: &String| {
        let page = s.pages.iter().find(|page| page.id == *id).map(|page| (id.clone(), page.name.clone(), "canvas"));
        let one = || prototypes.iter().find(|one| format!("{key}-P{}", one.number) == *id);
        page.or_else(|| one().map(|one| (id.clone(), one.name.clone(), "prototypes")))
    };
    own.into_iter().filter_map(named).collect()
}

fn pinned(app: &A, s: &State, list: &gtk::Box) {
    let designs = pinned_designs(app, s);
    if !s.pins.is_empty() || !designs.is_empty() {
        list.append(&ui::lbl("Pinned", "section"));
    }
    for (at, pin) in s.pins.iter().enumerate() {
        let pin_row = match pin.kind {
            PinKind::Task => {
                let Some(task) = s.tasks.iter().find(|t| t.id == pin.item_id) else { continue };
                let (a, id) = (app.clone(), task.id.clone());
                let ring = match s.lanes.iter().find(|l| l.id == task.lane_id) {
                    Some(lane) => ui::lane_glyph(&s.lanes, lane, 16),
                    None => ui::glyph(Glyph::Status(task.status, false), 16),
                };
                row(&ring, &task.title, s.selected.as_ref() == Some(&task.id), move || {
                    a.st.borrow_mut().view = View::Items;
                    a.select(Some(id.clone()));
                })
            }
            PinKind::Module => {
                let Some(module) = s.modules.iter().find(|m| m.id == pin.item_id) else { continue };
                module_row(app, s, &module.id, &module.name)
            }
            // Cycles were removed from the app; the core still stores them.
            PinKind::Cycle => continue,
        };
        pin_row.set_widget_name(&format!("sidebar-pin-{}", pin.id));
        let (a, pin, last, target) = (app.clone(), pin.clone(), s.pins.len() - 1, pin_row.clone());
        ui::on_right_click(&pin_row, move |x, y| {
            let mut items = Vec::new();
            for (title, to) in [("Move up", at.wrapping_sub(1)), ("Move down", at + 1)] {
                if to <= last {
                    let (a, id) = (a.clone(), pin.id.clone());
                    items.push(ui::item(title, move || {
                        a.act(a.store.move_pin(id.clone(), to as u32));
                    }));
                }
            }
            let (a, pin) = (a.clone(), pin.clone());
            items.push(ui::item("Unpin", move || a.toggle_pin(pin.kind, &pin.item_id, true)));
            ui::context_menu(&target, x, y, items);
        });
        list.append(&pin_row);
    }
    let page = || app.designs.borrow().editor.page.clone();
    let open = crate::prototype::open_id(app).or_else(page).filter(|_| s.view == View::Design);
    for (id, name, icon) in designs {
        let (a, own) = (app.clone(), id.clone());
        let pin_row = row(&ui::icon(icon), &name, open.as_ref() == Some(&id), move || a.open_design(&own));
        pin_row.set_widget_name(&format!("sidebar-pin-{id}"));
        let (a, target) = (app.clone(), pin_row.clone());
        ui::on_right_click(&pin_row, move |x, y| {
            let (a, id) = (a.clone(), id.clone());
            ui::context_menu(&target, x, y, vec![ui::item("Unpin", move || crate::design::pin(&a, &id))]);
        });
        list.append(&pin_row);
    }
}

/// A module with how far it is: a ring, and the percent done.
fn module_row(app: &A, s: &State, id: &str, name: &str) -> gtk::Box {
    let (parts, total) = progress::parts(&s.module_tasks(id), &s.lanes);
    let ring = ui::ring(&parts, total, app.accent());
    let (a, module) = (app.clone(), id.to_string());
    let selected = s.view == View::Items && s.filter == Filter::module(id);
    let row = row(&ring, name, selected, move || a.show_items(Filter::module(&module)));
    row.set_tooltip_text(Some(&progress::summary(&parts, total)));
    let done: usize = parts.iter().filter(|part| part.done).map(|part| part.count).sum();
    if let Some(percent) = (done * 100).checked_div(total) {
        count(&row, &format!("{percent}%"), None);
    }
    row
}

fn planning(app: &A, s: &State, list: &gtk::Box) {
    if !s.modules.is_empty() {
        list.append(&ui::lbl("Modules", "section"));
    }
    for module in &s.modules {
        let module_row = module_row(app, s, &module.id, &module.name);
        module_row.set_widget_name(&format!("sidebar-module-{}", module.id));
        let (a, id, target) = (app.clone(), module.id.clone(), module_row.clone());
        ui::on_right_click(&module_row, move |x, y| ui::context_menu(&target, x, y, crate::modules::items(&a, &id)));
        list.append(&module_row);
    }
    if !s.labels.is_empty() {
        list.append(&ui::lbl("Labels", "section"));
    }
    for label in &s.labels {
        let (a, id) = (app.clone(), label.id.clone());
        let selected = s.view == View::Items && s.filter == Filter::label(&label.id);
        let dot = ui::glyph(Glyph::Dot(ui::label_color(&label.color)), 10);
        dot.set_margin_start(3);
        dot.set_margin_end(3);
        let row = row(&dot, &label.name, selected, move || a.show_items(Filter::label(&id)));
        row.set_widget_name(&format!("sidebar-label-{}", label.id));
        let open = s.tasks.iter().filter(|t| t.status != TaskStatus::Done && t.label_ids.contains(&label.id)).count();
        count(&row, &open.to_string(), None);
        list.append(&row);
    }
}

/// The 52 px strip in place of a hidden sidebar.
fn strip(app: &A) {
    let bar = &app.sidebar;
    let s = app.st.borrow();
    let button = |icon: &'static str, tip: &str, name: &str, on: bool, run: Box<dyn Fn(&A)>| {
        let a = app.clone();
        let button = ui::button(&ui::icon(icon), if on { "bare on" } else { "bare" }, tip, move || run(&a));
        button.set_widget_name(name);
        button.set_size_request(36, 32);
        button.set_halign(gtk::Align::Center);
        button
    };
    let top = ui::vbox(2);
    top.append(&left_controls());
    top.append(&button(
        "search",
        "Search (Ctrl K)",
        "sidebar-search",
        false,
        Box::new(|a| crate::palette::open(a, "")),
    ));
    top.set_margin_top(6);
    let handle = gtk::WindowHandle::new();
    handle.set_child(Some(&top));
    bar.append(&handle);
    let has_project = !s.pid.is_empty();
    if has_project {
        let new = button(
            "plus",
            "New task (Ctrl N)",
            "sidebar-new-item",
            false,
            Box::new(|a| crate::new_task::open(a, None)),
        );
        new.set_margin_bottom(10);
        bar.append(&new);
    }
    let home = s.view == View::Home;
    bar.append(&button("home", "Home (Ctrl 0)", "sidebar-home", home, Box::new(|a| a.go(View::Home))));
    if has_project {
        for (view, icon, title) in PAGES {
            let name = format!("sidebar-{title}");
            bar.append(&button(icon, title, &name, here(&s, view), Box::new(move |a| a.go(view))));
        }
    }
    let space = ui::vbox(0);
    space.set_vexpand(true);
    bar.append(&space);
    if let Some((task, true)) = next_up(&s) {
        let dot = ui::hbox(0);
        dot.add_css_class("ob-dot");
        dot.set_halign(gtk::Align::Center);
        dot.set_margin_bottom(10);
        dot.set_tooltip_text(Some(&format!("{} is working on {}", task.agent, task.title)));
        motion::live(&dot);
        bar.append(&dot);
    }
    if app.update.borrow().is_some() {
        bar.append(&button("refresh", "An update is there", "sidebar-update", false, Box::new(|a| a.toggle_sidebar())));
    }
    for (icon, tip, name, run) in APP_ICONS {
        bar.append(&button(icon, tip, name, false, Box::new(run)));
    }
    let show = "Show sidebar (Ctrl S)";
    bar.append(&button("sidebar", show, "sidebar-toggle", false, Box::new(|a| a.toggle_sidebar())));
}

/// The project switcher, under the project's name: a row a project with its open tasks and its keys,
/// a field to filter from nine projects on, rows that drag to another place, and what else projects need.
pub fn show_projects(app: &A) {
    let pop = ui::popover("ob-pop");
    let body = ui::vbox(1);
    body.set_size_request(300, -1);
    let s = app.st.borrow();
    let rows = ui::vbox(1);
    for (at, project) in s.projects.iter().enumerate() {
        let open = app.store.tasks(project.id.clone()).unwrap_or_default();
        let open = open.iter().filter(|t| t.status != TaskStatus::Done).count();
        let (a, pid, weak) = (app.clone(), project.id.clone(), pop.downgrade());
        let entry = row(&ui::project_tile(project, 20), &project.name, project.id == s.pid, move || {
            if let Some(pop) = weak.upgrade() {
                pop.popdown();
            }
            a.open_project(&pid);
        });
        entry.set_height_request(40);
        entry.set_widget_name(&project.name.to_lowercase());
        count(&entry, &open.to_string(), None);
        if at < 9 {
            let keys = ui::lbl(&format!("Alt {}", at + 1), "faint small");
            keys.set_width_chars(5);
            keys.set_xalign(1.0);
            entry.append(&keys);
        }
        let (a, p, target) = (app.clone(), project.clone(), entry.clone());
        ui::on_right_click(&entry, move |x, y| ui::context_menu(&target, x, y, dialogs::project_items(&a, &p)));
        let drag = gtk::DragSource::new();
        drag.set_actions(gdk::DragAction::MOVE);
        drag.set_content(Some(&gdk::ContentProvider::for_value(&project.id.to_value())));
        entry.add_controller(drag);
        let drop = gtk::DropTarget::new(glib::types::Type::STRING, gdk::DragAction::MOVE);
        let (a, weak) = (app.clone(), pop.downgrade());
        drop.connect_drop(move |_, value, _, _| {
            let Ok(id) = value.get::<String>() else { return false };
            a.act(a.store.move_project(id, at as u32));
            // It opens again with the new order.
            if let Some(pop) = weak.upgrade() {
                pop.popdown();
            }
            let a = a.clone();
            glib::idle_add_local_once(move || show_projects(&a));
            true
        });
        entry.add_controller(drop);
        rows.append(&entry);
    }
    if s.projects.len() > 8 {
        let filter = gtk::Entry::new();
        filter.set_placeholder_text(Some("Find a project"));
        filter.set_margin_bottom(4);
        let all = rows.clone();
        filter.connect_changed(move |filter| {
            let words = filter.text().to_lowercase();
            let mut child = all.first_child();
            while let Some(row) = child {
                row.set_visible(row.widget_name().contains(&words));
                child = row.next_sibling();
            }
        });
        body.append(&filter);
    }
    body.append(&rows);
    let line = gtk::Separator::new(gtk::Orientation::Horizontal);
    line.set_margin_top(5);
    line.set_margin_bottom(5);
    body.append(&line);
    let more: [AppIcon; 3] = [
        ("plus", "New project", "Ctrl Shift N", crate::new_project::open),
        ("moon", "Edit theme", "Ctrl Shift T", |a| {
            if let Some(p) = a.project() {
                dialogs::edit_theme(a, &p);
            }
        }),
        ("gear", "Project settings", "Ctrl Alt ,", |a| {
            project_settings::open_at(a, project_settings::Section::Details)
        }),
    ];
    for (icon, title, keys, run) in more {
        if s.pid.is_empty() && icon != "plus" {
            continue;
        }
        let (a, weak) = (app.clone(), pop.downgrade());
        let entry = row(&ui::icon(icon), title, false, move || {
            if let Some(pop) = weak.upgrade() {
                pop.popdown();
            }
            run(&a);
        });
        entry.append(&ui::lbl(keys, "faint small"));
        body.append(&entry);
    }
    drop(s);
    // The popover lies on the page's colors, not on the project's theme.
    body.add_css_class("ob-over");
    pop.set_child(Some(&body));
    ui::show_at(app, &pop, &app.sidebar, 8, 44, gtk::PositionType::Bottom);
}
