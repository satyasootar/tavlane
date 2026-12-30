//! The page beside the sidebar: Home, and a project's Overview, Work items (Kanban, List, or
//! Gantt), Modules, Labels, and archived items.

use std::rc::Rc;

use gtk::prelude::*;
use gtk::{cairo, glib, pango};
use gtk4 as gtk;
use tavlane_core::{AgentSession, Lane, Module, PinKind, Priority, Project, TaskItem, TaskStatus};

use crate::ui::{self, Glyph, Item, Rgb};
use crate::{
    A, Filter, Layout, SHOW, State, Swim, View, board, dialogs, gantt, list, panel, picks, progress, table, toasts,
};

/// The Tasks page's bar, made again when the filter or the view changes while the page under it stays.
pub struct Bar {
    holder: gtk::Box,
    key: String,
    /// "4 of 11 tasks", while a filter is on.
    says: gtk::Label,
    /// The view, or the words that nothing fits the filter.
    stack: gtk::Stack,
}

/// Everything the page shows, but the tasks of a Board or List: those are brought up to date one by one.
fn key(app: &A) -> String {
    let s = app.st.borrow();
    let looks = (app.dark(), app.accent().css(), s.compact, s.sidebar_shown(), ui::today());
    let mut key = format!("{looks:?}{:?}{:?}{:?}{:?}{:?}{:?}", s.view, s.layout, s.pid, s.lanes, s.labels, s.modules);
    if s.view == View::Items && s.layout != Layout::Gantt {
        key += &format!("{:?}{:?}", app.project(), s.show);
        if s.layout == Layout::Kanban {
            key += &format!("{:?}{}{:?}", s.swim, s.backlog_column, folds(&s));
        }
        return key;
    }
    key += &format!("{:?}{:?}{:?}{:?}{:?}", s.modules_list, s.filter, s.show, s.done_days, s.pins);
    match s.view {
        View::Home => {
            for project in &s.projects {
                key += &format!("{project:?}{:?}", app.store.tasks(project.id.clone()));
            }
        }
        View::Archived => key += &format!("{:?}{:?}", app.project(), app.store.archived_tasks(s.pid.clone())),
        _ => key += &format!("{:?}{:?}{:?}", app.project(), s.tasks, s.selected),
    }
    key
}

/// What is folded, in one order: a map prints in another one each time.
fn folds(s: &State) -> Vec<&String> {
    let mut ids: Vec<&String> = s.folded.iter().filter(|(_, on)| **on).map(|(id, _)| id).collect();
    ids.extend(s.lanes.iter().filter(|lane| s.folded(lane)).map(|lane| &lane.id));
    ids.sort();
    ids
}

/// Brings the open view's cards or rows, and the bar over them, up to date.
fn fill(app: &A, s: &State) {
    if let Some(board) = app.board.borrow().as_ref() {
        board::fill(app, s, board);
    }
    if let Some(list) = app.list.borrow().as_ref() {
        list::fill(app, s, list);
    }
    if let Some(table) = app.table.borrow().as_ref() {
        table::fill(app, s, table);
    }
    let mut bar = app.bar.borrow_mut();
    let Some(bar) = bar.as_mut() else { return };
    let key = format!("{:?}{:?}{:?}{:?}{:?}{}", s.layout, s.filter, s.lanes, s.labels, s.modules, s.compact);
    if bar.key != key {
        ui::clear(&bar.holder);
        bar.holder.append(&items_bar(app, s));
        if s.filter.active() {
            bar.holder.append(&filter_bar(app, s, &bar.says));
        }
        bar.key = key;
    }
    let count: usize = s.lanes.iter().map(|lane| shown(s, lane).len()).sum();
    bar.says.set_text(&format!("{count} of {} tasks", s.tasks.len()));
    bar.stack.set_visible_child_name(if count == 0 && s.filter.active() { "nothing" } else { "view" });
}

pub fn build(app: &A) {
    // While the Overview's description is being typed in, the page stays as it is: a new field
    // would take the caret away. Leaving the field redraws. A card in the air keeps its lanes too.
    let typing = {
        let s = app.st.borrow();
        s.view == View::Overview
            && app.overview.borrow().as_ref().is_some_and(|(pid, field)| *pid == s.pid && field.has_focus())
    };
    if typing {
        return;
    }
    let key = key(app);
    if *app.page_key.borrow() == key || app.drag.borrow().is_some() {
        return fill(app, &app.st.borrow());
    }
    app.page_key.replace(key);
    // The keyboard goes on from the button or card it was on, like the strip a lane was folded to.
    let focused = gtk::prelude::RootExt::focus(&app.win)
        .filter(|widget| widget.is_ancestor(&app.page))
        .map(|widget| widget.widget_name().to_string());
    app.board.replace(None);
    app.list.replace(None);
    app.table.replace(None);
    app.bar.replace(None);
    app.overview.replace(None);
    app.let_go(&app.page);
    ui::clear(&app.page);
    let s = app.st.borrow();
    let page = ui::vbox(0);
    page.add_css_class("ob-page");
    page.set_vexpand(true);
    let project = s.projects.iter().find(|p| p.id == s.pid);
    match (s.view, project) {
        (View::Home, _) => page.append(&home(app, &s)),
        (_, None) => page.append(&welcome(app)),
        (View::Overview, Some(p)) => shell(&page, None, overview(app, &s, p)),
        (View::Items, Some(p)) => {
            let body = match s.layout {
                Layout::Kanban => {
                    let (body, board) = board::build(app, &s);
                    app.board.replace(Some(Rc::new(board)));
                    body
                }
                Layout::List => {
                    let (body, list) = list::build(app);
                    app.list.replace(Some(list));
                    body
                }
                Layout::Table => {
                    let (body, table) = table::build(app);
                    app.table.replace(Some(table));
                    body
                }
                Layout::Gantt => gantt(app, &s, p),
            };
            let stack = gtk::Stack::new();
            stack.add_named(&body, Some("view"));
            stack.add_named(&nothing(app), Some("nothing"));
            let holder = ui::vbox(0);
            app.bar.replace(Some(Bar {
                holder: holder.clone(),
                key: String::new(),
                says: ui::lbl("", "dim small"),
                stack: stack.clone(),
            }));
            shell(&page, Some(holder), stack.upcast());
        }
        (View::Modules, Some(_)) => {
            let a = app.clone();
            let add = ui::text_button("New module", "pill primary", move || dialogs::new_module(&a));
            let mut trailing = Vec::new();
            for (list, icon, title) in [(false, "grid", "Cards"), (true, "list", "List")] {
                let a = app.clone();
                trailing.push(choice(icon, title, s.modules_list == list, s.compact, move || a.set_modules_list(list)));
            }
            trailing.push(add.upcast());
            let (bar, _) = bar("layers", "Modules", s.modules.len(), trailing);
            shell(&page, Some(bar), modules(app, &s))
        }
        (View::Labels, Some(_)) => {
            let a = app.clone();
            let add = ui::text_button("New label", "pill primary", move || {
                let b = a.clone();
                dialogs::prompt(&a, "New label", "", move |name| {
                    let (pid, count) = {
                        let s = b.st.borrow();
                        (s.pid.clone(), s.labels.len())
                    };
                    b.act(b.store.create_label(pid, name, ui::TOKENS[count % ui::TOKENS.len()].into()));
                });
            });
            let (bar, _) = bar("tag", "Labels", s.labels.len(), vec![add.upcast()]);
            shell(&page, Some(bar), labels(app, &s))
        }
        (View::Archived, Some(p)) => {
            let (bar, _) =
                bar("archive", "Archive", app.store.archived_tasks(p.id.clone()).map_or(0, |t| t.len()), vec![]);
            shell(&page, Some(bar), archived(app, p))
        }
    }
    app.page.append(&page);
    fill(app, &s);
    drop(s);
    if let Some(name) = focused.filter(|name| !name.is_empty()) {
        ui::focus_named(app.page.upcast_ref(), &name);
    }
}

/// A page: its one bar, 48 px, when it has one, and the body.
fn shell(page: &gtk::Box, toolbar: Option<gtk::Box>, body: gtk::Widget) {
    if let Some(toolbar) = toolbar {
        page.append(&toolbar);
    }
    body.set_vexpand(true);
    page.append(&body);
}

fn bar(icon: &'static str, title: &str, count: usize, trailing: Vec<gtk::Widget>) -> (gtk::Box, gtk::Label) {
    let bar = ui::hbox(10);
    bar.add_css_class("ob-page-head");
    bar.append(&ui::icon(icon));
    bar.append(&ui::lbl(title, "strong"));
    let number = ui::lbl(&count.to_string(), "count");
    bar.append(&number);
    bar.append(&ui::spacer());
    for widget in trailing {
        bar.append(&widget);
    }
    (bar, number)
}

/// One of a toolbar's choices, like Kanban or List: its icon, and its title where there is room.
fn choice(icon: &'static str, title: &str, on: bool, compact: bool, f: impl Fn() + 'static) -> gtk::Widget {
    let row = ui::hbox(6);
    row.append(&ui::icon(icon));
    if !compact {
        row.append(&ui::lbl(title, ""));
    }
    ui::button(&row, if on { "pill tab on" } else { "pill tab" }, title, f).upcast()
}

fn scrolled(app: &A, name: &str, child: &impl IsA<gtk::Widget>) -> gtk::Widget {
    gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment(name))
        .child(child)
        .build()
        .upcast()
}

fn progress(done: usize, total: usize) -> gtk::ProgressBar {
    let bar = gtk::ProgressBar::new();
    bar.set_fraction(if total == 0 { 0.0 } else { done as f64 / total as f64 });
    bar.set_valign(gtk::Align::Center);
    bar
}

fn percent(done: usize, total: usize) -> String {
    format!("{}%", done * 100 / total.max(1))
}

/// The lane's work items that pass the filters; a Done lane also leaves out items finished before
/// the Display menu's window.
pub fn shown<'a>(s: &'a State, lane: &Lane) -> Vec<&'a TaskItem> {
    let cutoff = (lane.status == TaskStatus::Done && s.done_days > 0)
        .then(|| glib::real_time() / 1000 - s.done_days * 24 * 60 * 60 * 1000);
    s.tasks
        .iter()
        .filter(|t| t.lane_id == lane.id && s.filter.matches(t))
        .filter(|t| cutoff.is_none_or(|cutoff| t.completed_at.is_none_or(|at| at >= cutoff)))
        .collect()
}

pub fn is_overdue(task: &TaskItem, today: &str) -> bool {
    task.status != TaskStatus::Done && task.due_date.as_deref().is_some_and(|due| due < today)
}

/// Priority, labels, module, and due date as chips. Labels and modules are looked up in the current
/// project, so Home (every project) shows only priority and date.
fn chips(s: &State, task: &TaskItem) -> Vec<(gtk::Box, i32)> {
    let mut chips = Vec::new();
    if s.show[1] && task.priority != Priority::NoPriority {
        let (chip, width) = ui::chip(Some(ui::glyph(Glyph::Prio(task.priority), 14)), "", "");
        chip.set_tooltip_text(Some(ui::prio_title(task.priority)));
        chips.push((chip, width));
    }
    if task.project_id == s.pid {
        for label in s.labels.iter().filter(|l| s.show[3] && task.label_ids.contains(&l.id)) {
            chips.push(ui::chip(Some(ui::glyph(Glyph::Dot(ui::label_color(&label.color)), 10)), &label.name, ""));
        }
        if let Some(module) = s.modules.iter().find(|m| s.show[4] && Some(&m.id) == task.module_id.as_ref()) {
            chips.push(ui::chip(Some(ui::glyph(Glyph::Icon("layers"), 12)), &module.name, ""));
        }
    }
    if let Some(due) = task.due_date.as_ref().filter(|_| s.show[2]) {
        let class = if is_overdue(task, &ui::today()) { "overdue" } else { "" };
        chips.push(ui::chip(Some(ui::glyph(Glyph::Icon("calendar"), 12)), &ui::due_text(due), class));
    }
    if task.agent_session.holds() {
        let blocked = task.agent_session == AgentSession::Blocked;
        let icon = if blocked { "alert" } else { "spark" };
        let (chip, width) =
            ui::chip(Some(ui::glyph(Glyph::Icon(icon), 12)), &task.agent, if blocked { "blocked" } else { "" });
        chip.set_tooltip_text(Some(&format!("Held by {}{}", task.agent, if blocked { ", blocked" } else { "" })));
        chips.push((chip, width));
    }
    chips
}

/// The right-click menu of a work item, built when asked for.
pub fn task_items(app: &A, task: &TaskItem) -> Vec<Item> {
    let s = app.st.borrow();
    let mut items = Vec::new();
    for lane in s.lanes.iter().filter(|l| l.id != task.lane_id) {
        let (a, id, lane_id) = (app.clone(), task.id.clone(), lane.id.clone());
        items.push(ui::item(&format!("Move to {}", lane.name), move || {
            board::move_task(&a, &id, &lane_id, 0, None);
        }));
    }
    let pinned = s.pins.iter().any(|p| p.kind == PinKind::Task && p.item_id == task.id);
    let (a, id) = (app.clone(), task.id.clone());
    items.push(ui::item(if pinned { "Unpin" } else { "Pin to sidebar" }, move || {
        a.toggle_pin(PinKind::Task, &id, pinned)
    }));
    if task.agent_session.holds() {
        let (a, id, agent) = (app.clone(), task.id.clone(), task.agent.clone());
        items.push(ui::item(&format!("Release from {}", task.agent), move || {
            // Only the claim shown here: if another agent took it over since, nothing changes.
            a.act(a.store.release_task(id.clone(), Some(agent.clone()), None));
        }));
    }
    let (a, id) = (app.clone(), task.id.clone());
    items.push(ui::item("Archive", move || picks::archive(&a, vec![id.clone()])));
    let (a, id, copied) = (app.clone(), task.id.clone(), task.number);
    items.insert(
        0,
        ui::item("Copy ID", move || {
            let Some(key) = a.project().map(|p| p.key) else { return };
            a.win.clipboard().set_text(&format!("{key}-{copied}"));
            toasts::show(&a, &format!("{key}-{copied} copied"), None);
        }),
    );
    let a = app.clone();
    items.push(ui::item("Delete", move || board::delete_task(&a, &id)));
    items
}

pub fn task_id(key: &str, task: &TaskItem) -> String {
    format!("{key}-{}", task.number)
}

/// How a due date is written: late, today, or like any other. A finished task's is never late.
pub fn due_class(task: &TaskItem) -> &'static str {
    let today = ui::today();
    if is_overdue(task, &today) {
        "late strong13"
    } else if task.status != TaskStatus::Done && task.due_date.as_deref() == Some(today.as_str()) {
        "today strong13"
    } else {
        "faint"
    }
}

/// A task in words, for a screen reader: `WEB-4, Fix the redirect loop, To Do, Urgent, due Dec 20, late`.
pub fn says(s: &State, key: &str, task: &TaskItem) -> String {
    let mut words = vec![task_id(key, task), task.title.clone()];
    words.extend(s.lanes.iter().find(|l| l.id == task.lane_id).map(|l| l.name.clone()));
    if task.priority != Priority::NoPriority {
        words.push(ui::prio_title(task.priority).into());
    }
    if let Some(due) = &task.due_date {
        words.push(format!("due {}", ui::due_text(due)));
        if is_overdue(task, &ui::today()) {
            words.push("late".into());
        }
    }
    if task.agent_session.holds() {
        let stuck = task.agent_session == AgentSession::Blocked;
        words.push(format!("{} {}", task.agent, if stuck { "needs you" } else { "is working" }));
    }
    words.join(", ")
}

/// Nothing fits the filter.
fn nothing(app: &A) -> gtk::Box {
    let body = ui::vbox(8);
    body.set_halign(gtk::Align::Center);
    body.set_valign(gtk::Align::Center);
    let title = ui::lbl("No task fits the filters", "title");
    title.set_halign(gtk::Align::Center);
    body.append(&title);
    let a = app.clone();
    let clear = ui::text_button("Clear filters", "pill", move || set_filter(&a, Filter::default()));
    clear.set_halign(gtk::Align::Center);
    body.append(&clear);
    body
}

fn set_filter(app: &A, filter: Filter) {
    app.st.borrow_mut().filter = filter;
    app.refresh();
}

fn toggle<T: PartialEq>(list: &mut Vec<T>, value: T) {
    match list.iter().position(|one| *one == value) {
        Some(at) => drop(list.remove(at)),
        None => list.push(value),
    }
}

/// One line of the filter: its drawing, its name, whether it is on, and what turns it on or off.
type Choice = (Option<Glyph>, String, fn(&Filter, &str) -> bool, String, Rc<dyn Fn(&mut Filter)>);

/// The properties a filter can ask for, each with its values.
fn filters(s: &State) -> Vec<(&'static str, Vec<Choice>)> {
    let kinds = ui::KINDS.iter().map(|k| -> Choice {
        let kind = *k;
        let on = |f: &Filter, id: &str| f.kinds.iter().any(|k| ui::kind_title(*k) == id);
        let name = ui::kind_title(kind).to_string();
        (Some(Glyph::Kind(kind)), name.clone(), on, name, Rc::new(move |f| toggle(&mut f.kinds, kind)))
    });
    let priorities = ui::PRIOS.iter().map(|p| -> Choice {
        let priority = *p;
        let on = |f: &Filter, id: &str| f.priorities.iter().any(|p| ui::prio_title(*p) == id);
        let name = ui::prio_title(priority).to_string();
        (Some(Glyph::Prio(priority)), name.clone(), on, name, Rc::new(move |f| toggle(&mut f.priorities, priority)))
    });
    let lanes = s.lanes.iter().map(|l| -> Choice {
        let id = l.id.clone();
        let on = |f: &Filter, id: &str| f.lanes.iter().any(|one| one == id);
        let run = Rc::new(move |f: &mut Filter| toggle(&mut f.lanes, id.clone()));
        (Some(ui::lane_ring(&s.lanes, l)), l.name.clone(), on, l.id.clone(), run)
    });
    let labels = s.labels.iter().map(|l| -> Choice {
        let id = l.id.clone();
        let on = |f: &Filter, id: &str| f.labels.iter().any(|one| one == id);
        let run = Rc::new(move |f: &mut Filter| toggle(&mut f.labels, id.clone()));
        (Some(Glyph::Dot(ui::label_color(&l.color))), l.name.clone(), on, l.id.clone(), run)
    });
    let modules = s.modules.iter().map(|m| -> Choice {
        let id = m.id.clone();
        let on = |f: &Filter, id: &str| f.modules.iter().any(|one| one == id);
        let run = Rc::new(move |f: &mut Filter| toggle(&mut f.modules, id.clone()));
        (Some(Glyph::Icon("layers")), m.name.clone(), on, m.id.clone(), run)
    });
    let late: Choice =
        (Some(Glyph::Icon("clock")), "Late".into(), |f, _| f.late, String::new(), Rc::new(|f| f.late = !f.late));
    let mut all = vec![
        ("Status", lanes.collect::<Vec<_>>()),
        ("Priority", priorities.collect()),
        ("Label", labels.collect()),
        ("Module", modules.collect()),
        ("Type", kinds.collect()),
        ("Show only", vec![late]),
    ];
    all.retain(|(_, values)| !values.is_empty());
    all
}

/// The second bar, while a filter is on: a chip a value, Add, how many tasks fit, and Clear.
fn filter_bar(app: &A, s: &State, says: &gtk::Label) -> gtk::Box {
    let bar = ui::hbox(6);
    bar.add_css_class("ob-filter-bar");
    let chips = ui::hbox(6);
    for (title, values) in filters(s) {
        for (_, name, on, id, run) in values {
            if !on(&s.filter, &id) {
                continue;
            }
            let inside = ui::hbox(6);
            inside.append(&ui::lbl(&format!("{title}: {name}"), "small"));
            inside.append(&ui::glyph(Glyph::Icon("close"), 12));
            let a = app.clone();
            let chip = ui::button(&inside, "pill", &format!("Take away {title}: {name}"), move || {
                run(&mut a.st.borrow_mut().filter);
                a.refresh();
            });
            chips.append(&chip);
        }
    }
    let a = app.clone();
    let add = ui::button(&ui::icon("plus"), "bare", "Add a filter", || {});
    add.connect_clicked(move |button| show_filter(&a, button));
    chips.append(&add);
    // Many chips scroll sideways and never push Clear off the page.
    let scroller = gtk::ScrolledWindow::builder()
        .vscrollbar_policy(gtk::PolicyType::Never)
        .hscrollbar_policy(gtk::PolicyType::External)
        .hexpand(true)
        .child(&chips)
        .build();
    bar.append(&scroller);
    if says.parent().is_some() {
        says.unparent();
    }
    bar.append(says);
    let a = app.clone();
    bar.append(&ui::text_button("Clear", "bare", move || set_filter(&a, Filter::default())));
    bar
}

/// Opens a popover of `body` under `at`, or inside a page's top right corner for a test picture.
fn open_under(app: &A, body: &impl IsA<gtk::Widget>, at: &impl IsA<gtk::Widget>) {
    let pop = ui::popover("ob-pop");
    pop.set_child(Some(body));
    let page = at.as_ref() == app.page.upcast_ref::<gtk::Widget>();
    let (x, y) = if page { (at.as_ref().width() - 260, 44) } else { (0, at.as_ref().height()) };
    ui::show_at(app, &pop, at, x, y, gtk::PositionType::Bottom);
}

/// The Filter popover: the properties, and behind each its values. Every press counts at once.
pub fn show_filter(app: &A, at: &impl IsA<gtk::Widget>) {
    let stack = gtk::Stack::new();
    stack.set_vhomogeneous(false);
    stack.set_hhomogeneous(true);
    let first = ui::vbox(0);
    first.set_size_request(200, -1);
    stack.add_named(&first, Some(""));
    let s = app.st.borrow();
    for (title, values) in filters(&s) {
        let line = ui::hbox(8);
        let name = ui::lbl(title, "");
        name.set_hexpand(true);
        line.append(&name);
        let count = ui::lbl("", "count");
        let counted: Vec<_> = values.iter().map(|(_, _, on, id, _)| (*on, id.clone())).collect();
        let (a, shown) = (app.clone(), count.clone());
        let recount = Rc::new(move || {
            let s = a.st.borrow();
            let on = counted.iter().filter(|(on, id)| on(&s.filter, id)).count();
            shown.set_text(&if on == 0 { String::new() } else { on.to_string() });
        });
        line.append(&count);
        line.append(&ui::glyph(Glyph::Icon("chevron"), 12));
        let to = stack.clone();
        first.append(&ui::button(&line, "bare menu-item", "", move || to.set_visible_child_name(title)));

        let page = ui::vbox(0);
        let back = ui::hbox(6);
        back.append(&ui::glyph(Glyph::Icon("back"), 14));
        back.append(&ui::lbl(title, "strong13"));
        let to = stack.clone();
        page.append(&ui::button(&back, "bare menu-item", "Back", move || to.set_visible_child_name("")));
        for (glyph, name, on, id, run) in values {
            let line = ui::hbox(8);
            if let Some(glyph) = glyph {
                line.append(&ui::glyph(glyph, 14));
            }
            let text = ui::lbl(&name, "");
            text.set_hexpand(true);
            line.append(&text);
            let tick = ui::glyph(Glyph::Icon("check"), 14);
            tick.set_opacity(f64::from(u8::from(on(&s.filter, &id))));
            line.append(&tick);
            let (a, again) = (app.clone(), recount.clone());
            page.append(&ui::button(&line, "bare menu-item", "", move || {
                run(&mut a.st.borrow_mut().filter);
                tick.set_opacity(f64::from(u8::from(on(&a.st.borrow().filter, &id))));
                again();
                a.refresh();
            }));
        }
        recount();
        let scroller = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .max_content_height(360)
            .propagate_natural_height(true)
            .child(&page)
            .build();
        stack.add_named(&scroller, Some(title));
    }
    drop(s);
    open_under(app, &stack, at);
}

/// A checkbox of the Display popover: what it changes is saved and drawn at once.
pub fn check(app: &A, list: &gtk::Box, text: &str, on: bool, set: impl Fn(&mut State, bool) + 'static) {
    let check = gtk::CheckButton::with_label(text);
    check.set_active(on);
    let a = app.clone();
    check.connect_toggled(move |check| {
        set(&mut a.st.borrow_mut(), check.is_active());
        a.save_settings();
        a.refresh();
    });
    list.append(&check);
}

/// One of a few, as a row of buttons.
fn segments(app: &A, list: &gtk::Box, options: &[&'static str], at: usize, set: impl Fn(&mut State, usize) + 'static) {
    let row = ui::hbox(2);
    row.add_css_class("ob-tabs");
    row.set_homogeneous(true);
    let set = Rc::new(set);
    for (index, title) in options.iter().enumerate() {
        let (a, set, own) = (app.clone(), set.clone(), row.clone());
        let button = ui::text_button(title, if index == at { "on" } else { "" }, move || {
            set(&mut a.st.borrow_mut(), index);
            let mut child = own.first_child();
            let mut place = 0;
            while let Some(one) = child {
                one.remove_css_class("ob-on");
                if place == index {
                    one.add_css_class("ob-on");
                }
                place += 1;
                child = one.next_sibling();
            }
            a.save_settings();
            a.refresh();
        });
        row.append(&button);
    }
    list.append(&row);
}

/// The Display popover: only what the open view has.
pub fn show_display(app: &A, at: &impl IsA<gtk::Widget>) {
    let list = ui::vbox(2);
    list.set_size_request(236, -1);
    let s = app.st.borrow();
    let board = s.layout == Layout::Kanban;
    if s.layout == Layout::Table {
        list.append(&ui::lbl("Columns", "section"));
        table::column_checks(app, &s, &list);
    }
    if board || s.layout == Layout::List {
        list.append(&ui::lbl(if board { "Show on cards" } else { "Show in rows" }, "section"));
        for (index, title) in SHOW.iter().enumerate().take(if board { SHOW.len() } else { 5 }) {
            check(app, &list, title, s.show[index], move |s, on| s.show[index] = on);
        }
    }
    if board {
        list.append(&ui::lbl("Columns", "section"));
        check(app, &list, "Backlog", s.backlog_column, |s, on| s.backlog_column = on);
        list.append(&ui::lbl("Swimlanes", "section"));
        let now = Swim::ALL.iter().position(|(swim, _, _)| *swim == s.swim).unwrap_or(0);
        segments(app, &list, &Swim::ALL.map(|(_, _, title)| title), now, |s, at| s.swim = Swim::ALL[at].0);
    }
    if s.layout != Layout::Gantt {
        list.append(&ui::lbl("Density", "section"));
        segments(app, &list, &["Comfortable", "Compact"], usize::from(s.dense), |s, at| s.dense = at == 1);
    }
    list.append(&ui::lbl("Done tasks", "section"));
    const DAYS: [i64; 3] = [7, 30, 0];
    let now = DAYS.iter().position(|d| *d == s.done_days).unwrap_or(1);
    segments(app, &list, &["7 days", "30 days", "All"], now, |s, at| s.done_days = DAYS[at]);
    if board {
        let a = app.clone();
        let add = ui::text_button("Add a column", "pill", move || board::add_lane(&a));
        add.set_margin_top(10);
        list.append(&add);
    }
    drop(s);
    open_under(app, &list, at);
}

/// The Tasks page's bar: the views at the left, Filter and Display at the right.
fn items_bar(app: &A, s: &State) -> gtk::Box {
    let bar = ui::hbox(4);
    bar.add_css_class("ob-page-head");
    for (layout, icon, title) in Layout::ALL {
        let a = app.clone();
        let tab = choice(icon, title, s.layout == layout, s.compact, move || a.set_layout(layout));
        tab.set_widget_name(&format!("view-{icon}"));
        bar.append(&tab);
    }
    bar.append(&ui::spacer());
    for (icon, title, show) in
        [("filter", "Filter", show_filter as fn(&A, &gtk::Button)), ("sliders", "Display", show_display)]
    {
        let on = icon == "filter" && s.filter.active();
        let inside = ui::hbox(6);
        inside.append(&ui::icon(icon));
        if !s.compact {
            inside.append(&ui::lbl(title, ""));
        }
        let button = ui::button(&inside, if on { "bare on" } else { "bare" }, title, || {});
        button.set_widget_name(&format!("open-{icon}"));
        let a = app.clone();
        button.connect_clicked(move |button| show(&a, button));
        bar.append(&button);
    }
    bar
}

/// One work item as a line: type, id, title, then its chips.
fn line(app: &A, s: &State, key: &str, task: &TaskItem, extra: Option<&gtk::Widget>) -> gtk::Box {
    let row = ui::tab_stop(gtk::Orientation::Horizontal, 10);
    row.add_css_class("ob-lrow");
    if s.selected.as_ref() == Some(&task.id) {
        row.add_css_class("ob-sel");
    }
    row.append(&ui::glyph(Glyph::Kind(task.kind), 16));
    let id = ui::lbl(&task_id(key, task), "dim");
    id.set_width_chars(8);
    row.append(&id);
    let title = ui::lbl(&task.title, if task.status == TaskStatus::Done { "dim" } else { "" });
    title.set_hexpand(true);
    row.append(&title);
    for (chip, _) in chips(s, task) {
        row.append(&chip);
    }
    if let Some(extra) = extra {
        row.append(extra);
    }
    let (a, t) = (app.clone(), task.clone());
    ui::on_click(&row, move || a.open_task(&t));
    row
}

const GANTT_ROW: i32 = 34;
const GANTT_HEAD: i32 = 46;
const GANTT_NAMES: i32 = 280;
/// The width of a day: the Weeks scale of the other apps. There is no zoom here.
const GANTT_DAY: f64 = 12.0;
const MONTHS: [&str; 12] = [
    "January",
    "February",
    "March",
    "April",
    "May",
    "June",
    "July",
    "August",
    "September",
    "October",
    "November",
    "December",
];

/// A work item's bar on the timeline, in the drawing's own coordinates.
struct GanttBar {
    id: String,
    x: f64,
    width: f64,
    /// `None` draws it in the text color: not started, and not late.
    color: Option<Rgb>,
    done: bool,
    tip: String,
}

/// The bar of the timeline row at `y`; a module's heading has none.
fn gantt_bar_at(rows: &[Option<GanttBar>], y: f64) -> Option<&GanttBar> {
    let at = (y - GANTT_HEAD as f64) / GANTT_ROW as f64;
    if at < 0.0 {
        return None;
    }
    rows.get(at as usize)?.as_ref()
}

fn gantt_dates(task: &TaskItem) -> String {
    match (task.start_date.as_deref(), task.due_date.as_deref()) {
        (Some(start), Some(due)) => format!("{} – {}", ui::due_text(start), ui::due_text(due)),
        (Some(start), None) => format!("Starts {}", ui::due_text(start)),
        (None, Some(due)) => format!("Due {}", ui::due_text(due)),
        (None, None) => String::new(),
    }
}

/// The names on the left and the timeline beside them, which scrolls sideways under its own scale.
/// Every row is `GANTT_ROW` tall on both sides, so a name and its bar line up.
fn timeline(app: &A, s: &State, project: &Project, chart: &gantt::Chart, today: i64) -> gtk::Box {
    let (accent, day_text) = (app.accent(), ui::today());
    let names = ui::vbox(0);
    names.add_css_class("ob-gnames");
    names.set_size_request(GANTT_NAMES, -1);
    names.set_valign(gtk::Align::Start);
    let corner = ui::hbox(0);
    corner.set_size_request(-1, GANTT_HEAD);
    names.append(&corner);
    let mut rows: Vec<Option<GanttBar>> = Vec::new();
    for group in &chart.groups {
        let heading = ui::hbox(8);
        heading.add_css_class("ob-dim");
        heading.set_size_request(-1, GANTT_ROW);
        heading.set_margin_start(10);
        heading.append(&ui::glyph(Glyph::Icon("layers"), 12));
        let module = ui::lbl(group.module.map_or("No module", |m| m.name.as_str()), "strong small");
        module.set_max_width_chars(30);
        heading.append(&module);
        names.append(&heading);
        rows.push(None);
        for bar in &group.bars {
            let task = bar.task;
            let done = task.status == TaskStatus::Done;
            let id = task_id(&project.key, task);
            let name = ui::tab_stop(gtk::Orientation::Horizontal, 8);
            name.add_css_class("ob-grow");
            name.set_size_request(-1, GANTT_ROW);
            if s.selected.as_ref() == Some(&task.id) {
                name.add_css_class("ob-sel");
            }
            name.append(&ui::glyph(Glyph::Kind(task.kind), 14));
            name.append(&ui::lbl(&id, "dim small"));
            // The column keeps its width: a long title is cut, it doesn't push the timeline away.
            let title = ui::lbl(&task.title, if done { "dim" } else { "" });
            title.set_max_width_chars(18);
            title.set_hexpand(true);
            name.append(&title);
            let (a, tid) = (app.clone(), task.id.clone());
            ui::on_click(&name, move || a.select(Some(tid.clone())));
            let (a, t, target) = (app.clone(), task.clone(), name.clone());
            ui::on_right_click(&name, move |x, y| ui::context_menu(&target, x, y, task_items(&a, &t)));
            names.append(&name);

            let color = if done {
                Some(ui::color("done"))
            } else if is_overdue(task, &day_text) {
                Some(ui::color("late"))
            } else {
                (task.status == TaskStatus::Doing).then_some(accent)
            };
            rows.push(Some(GanttBar {
                id: task.id.clone(),
                x: (bar.start - chart.from) as f64 * GANTT_DAY + 2.0,
                width: ((bar.end - bar.start + 1) as f64 * GANTT_DAY - 4.0).max(8.0),
                color,
                done,
                tip: format!("{id} {}\n{}", task.title, gantt_dates(task)),
            }));
        }
    }

    let rows = Rc::new(rows);
    let width = chart.days() as f64 * GANTT_DAY;
    let area = gtk::DrawingArea::new();
    area.set_content_width(width as i32);
    area.set_content_height(GANTT_HEAD + rows.len() as i32 * GANTT_ROW);
    let (from, drawn) = (chart.from, rows.clone());
    area.set_draw_func(move |area, cr, w, h| {
        let fg = area.color();
        let ink = |alpha: f64| {
            cr.set_source_rgba(fg.red() as f64, fg.green() as f64, fg.blue() as f64, fg.alpha() as f64 * alpha)
        };
        let fill = |x: f64, y: f64, w: f64, h: f64| {
            cr.rectangle(x, y, w, h);
            let _ = cr.fill();
        };
        let (w, h, head, row) = (w as f64, h as f64, GANTT_HEAD as f64, GANTT_ROW as f64);
        cr.select_font_face("Inter Variable", cairo::FontSlant::Normal, cairo::FontWeight::Normal);
        ink(0.05);
        for (at, bar) in drawn.iter().enumerate() {
            if bar.is_none() {
                fill(0.0, head + at as f64 * row, w, row);
            }
        }
        // The scale: months above, the day of each Monday below; weekends shaded. A window wider
        // than the plan gets more days, not an empty strip.
        for at in 0..(w / GANTT_DAY).ceil() as i64 {
            let (day, x) = (from + at, at as f64 * GANTT_DAY);
            let (year, month, of_month) = gantt::civil(day);
            if gantt::weekday(day) == 5 {
                ink(0.05);
                fill(x, head, 2.0 * GANTT_DAY, h - head);
            }
            // The first month is named at the left edge, unless the next one starts too near.
            if of_month == 1 || (at == 0 && of_month <= 20) {
                if at > 0 {
                    ink(0.12);
                    fill(x, 0.0, 1.0, h);
                }
                ink(0.7);
                cr.set_font_size(12.0);
                cr.move_to(x + 6.0, 18.0);
                let _ = cr.show_text(&format!("{} {year}", MONTHS[(month - 1) as usize]));
            }
            if gantt::weekday(day) == 0 {
                ink(0.1);
                fill(x, head - 6.0, 1.0, h - head + 6.0);
                ink(0.5);
                cr.set_font_size(11.0);
                cr.move_to(x + 4.0, 36.0);
                let _ = cr.show_text(&of_month.to_string());
            }
        }
        ink(0.12);
        fill(0.0, head - 1.0, w, 1.0);
        for (at, bar) in drawn.iter().enumerate() {
            let Some(bar) = bar else { continue };
            match bar.color {
                Some(color) => cr.set_source_rgba(color.0, color.1, color.2, if bar.done { 0.6 } else { 1.0 }),
                None => ink(0.45),
            }
            ui::rrect(cr, bar.x, head + at as f64 * row + (row - 18.0) / 2.0, bar.width, 18.0, 4.0);
            let _ = cr.fill();
        }
        // Today, over the rows.
        cr.set_source_rgba(accent.0, accent.1, accent.2, 1.0);
        fill((today - from) as f64 * GANTT_DAY + GANTT_DAY / 2.0 - 1.0, head - 4.0, 2.0, h - head + 4.0);
    });

    // A click anywhere on a row opens its item; a bar says what it is and when.
    let click = gtk::GestureClick::new();
    let (a, hit) = (app.clone(), rows.clone());
    click.connect_released(move |_, _, _, y| {
        if let Some(bar) = gantt_bar_at(&hit, y) {
            a.select(Some(bar.id.clone()));
        }
    });
    area.add_controller(click);
    area.set_has_tooltip(true);
    area.connect_query_tooltip(move |_, x, y, _, tip| {
        let x = x as f64;
        match gantt_bar_at(&rows, y as f64).filter(|bar| x >= bar.x && x <= bar.x + bar.width) {
            Some(bar) => {
                tip.set_text(Some(&bar.tip));
                true
            }
            None => false,
        }
    });

    // Each project's timeline keeps its place; one not scrolled yet opens with today three days in
    // from the left.
    let across = app.adjustment(&format!("gantt:{}", project.id));
    let start = ((today - chart.from - 3) as f64 * GANTT_DAY).max(0.0);
    if across.upper() == 0.0 {
        across.set_upper(width);
        across.set_value(start);
    }
    let jump = across.clone();
    let go_today = ui::text_button("Today", "pill", move || jump.set_value(start));
    go_today.set_margin_start(10);
    corner.append(&go_today);
    let scroller = gtk::ScrolledWindow::builder()
        .vscrollbar_policy(gtk::PolicyType::Never)
        .hadjustment(&across)
        .hexpand(true)
        .valign(gtk::Align::Start)
        .child(&area)
        .build();

    let card = ui::hbox(0);
    card.add_css_class("ob-block");
    card.set_valign(gtk::Align::Start);
    card.append(&names);
    card.append(&scroller);
    card
}

/// The Gantt layout: one row per dated work item, a bar from its start date to its due date, by
/// module. `gantt::plan` decides what goes where. Read-only: dates change in the task panel.
fn gantt(app: &A, s: &State, project: &Project) -> gtk::Widget {
    let today = gantt::day_number(&ui::today()).unwrap_or(0);
    let tasks: Vec<&TaskItem> = s.lanes.iter().flat_map(|lane| shown(s, lane)).collect();
    let chart = gantt::plan(&tasks, &s.modules, today);
    let body = padded();
    if chart.groups.is_empty() {
        let empty = ui::vbox(6);
        empty.set_halign(gtk::Align::Center);
        empty.set_margin_top(40);
        empty.set_margin_bottom(20);
        let title = ui::lbl("No dates yet", "title");
        title.set_halign(gtk::Align::Center);
        empty.append(&title);
        empty.append(&ui::lbl(
            "Give a work item a start date and a due date in its panel to see it on the timeline.",
            "dim",
        ));
        body.append(&empty);
    } else {
        body.append(&timeline(app, s, project, &chart, today));
    }
    if !chart.unscheduled.is_empty() {
        const LIMIT: usize = 30;
        let rest = block("calendar", &format!("Without dates · {}", chart.unscheduled.len()));
        for task in chart.unscheduled.iter().take(LIMIT) {
            rest.append(&line(app, s, &project.key, task, None));
        }
        if chart.unscheduled.len() > LIMIT {
            rest.append(&ui::lbl(&format!("+{} more on the board", chart.unscheduled.len() - LIMIT), "dim small"));
        }
        body.append(&rest);
    }
    scrolled(app, "gantt", &body)
}

fn block(icon: &'static str, title: &str) -> gtk::Box {
    let block = ui::vbox(4);
    block.add_css_class("ob-block");
    block.set_hexpand(true);
    block.set_valign(gtk::Align::Start);
    let head = ui::hbox(8);
    head.set_margin_bottom(6);
    head.append(&ui::icon(icon));
    head.append(&ui::lbl(title, "strong"));
    block.append(&head);
    block
}

fn home(app: &A, s: &State) -> gtk::Widget {
    let body = ui::vbox(20);
    body.set_margin_top(36);
    body.set_margin_bottom(36);
    body.set_margin_start(if s.compact { 20 } else { 48 });
    body.set_margin_end(if s.compact { 20 } else { 48 });
    let now = glib::DateTime::now_local().ok();
    let greeting = match now.as_ref().map(|n| n.hour()).unwrap_or(12) {
        5..12 => "Good morning",
        12..18 => "Good afternoon",
        _ => "Good evening",
    };
    let title = ui::vbox(2);
    title.append(&ui::lbl(greeting, "h1"));
    let date = now.and_then(|n| n.format("%A, %B %-d, %Y").ok()).map(|d| d.to_string()).unwrap_or_default();
    title.append(&ui::lbl(&date, "dim"));
    body.append(&title);

    let (today, week) = (ui::today(), ui::day_from_today(7));
    let all: Vec<(Project, Vec<TaskItem>)> =
        s.projects.iter().map(|p| (p.clone(), app.store.tasks(p.id.clone()).unwrap_or_default())).collect();
    let (overdue, due_week, doing) =
        (block("alert", "Overdue"), block("calendar", "Due this week"), block("play", "In progress"));
    let mut counts = [0, 0, 0];
    for (project, tasks) in &all {
        for task in tasks {
            let due = task.due_date.as_deref();
            let open = task.status != TaskStatus::Done;
            let lists = [
                (is_overdue(task, &today), &overdue),
                (open && due.is_some_and(|d| d >= today.as_str() && d <= week.as_str()), &due_week),
                (task.status == TaskStatus::Doing, &doing),
            ];
            for (index, (wanted, target)) in lists.into_iter().enumerate() {
                if wanted {
                    let tile: gtk::Widget = ui::project_tile(project, 18).upcast();
                    tile.set_tooltip_text(Some(&project.name));
                    target.append(&line(app, s, &project.key, task, Some(&tile)));
                    counts[index] += 1;
                }
            }
        }
    }
    for (count, target) in counts.into_iter().zip([&overdue, &due_week, &doing]) {
        if count == 0 {
            target.append(&ui::lbl("Nothing here.", "dim"));
        }
    }
    let top = gtk::Box::new(if s.compact { gtk::Orientation::Vertical } else { gtk::Orientation::Horizontal }, 20);
    top.set_homogeneous(!s.compact);
    top.append(&overdue);
    top.append(&due_week);
    body.append(&top);
    body.append(&doing);

    let projects = block("tasks", "Projects");
    // Three tiles a row, each a third of the block however wide the window is.
    let mut row = ui::hbox(14);
    row.set_homogeneous(true);
    for (index, (project, tasks)) in all.iter().enumerate() {
        if index > 0 && index % 3 == 0 {
            projects.append(&row);
            row = ui::hbox(14);
            row.set_homogeneous(true);
            row.set_margin_top(10);
        }
        let done = tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
        let tile = ui::tab_stop(gtk::Orientation::Vertical, 10);
        tile.add_css_class("ob-inner");
        tile.set_size_request(260, -1);
        tile.set_hexpand(true);
        let name = ui::hbox(10);
        name.append(&ui::project_tile(project, 26));
        let label = ui::lbl(&project.name, "strong");
        label.set_hexpand(true);
        name.append(&label);
        name.append(&ui::lbl(&project.key, "dim small"));
        tile.append(&name);
        tile.append(&progress(done, tasks.len()));
        let numbers = ui::hbox(0);
        numbers.append(&ui::lbl(&format!("{} open", tasks.len() - done), "dim small"));
        numbers.append(&ui::spacer());
        numbers.append(&ui::lbl(&percent(done, tasks.len()), "dim small"));
        tile.append(&numbers);
        let (a, pid) = (app.clone(), project.id.clone());
        ui::on_click(&tile, move || a.open_project(&pid));
        row.append(&tile);
    }
    // Empty cells keep the tiles of a last row as wide as the others.
    for _ in 0..(3 - all.len() % 3) % 3 {
        row.append(&ui::spacer());
    }
    projects.append(&row);
    if all.is_empty() {
        let a = app.clone();
        let create = ui::text_button("New project", "pill primary", move || dialogs::edit_project(&a, None));
        create.set_halign(gtk::Align::Start);
        projects.append(&create);
    }
    body.append(&projects);
    let page = scrolled(app, "home", &body);
    page.set_vexpand(true);
    page
}

fn welcome(app: &A) -> gtk::Box {
    let body = ui::vbox(12);
    body.set_valign(gtk::Align::Center);
    body.set_halign(gtk::Align::Center);
    body.set_vexpand(true);
    body.append(&ui::lbl("No projects yet", "h1"));
    body.append(&ui::lbl("A project holds a board, its modules, and its labels.", "dim"));
    let a = app.clone();
    let create = ui::text_button("New project", "pill primary", move || dialogs::edit_project(&a, None));
    create.set_halign(gtk::Align::Center);
    body.append(&create);
    body
}

fn padded() -> gtk::Box {
    let body = ui::vbox(14);
    body.set_margin_top(18);
    body.set_margin_bottom(18);
    body.set_margin_start(18);
    body.set_margin_end(18);
    body
}

/// The project's notes as a card to type in, saved on leaving the field like a work item's notes.
fn description(app: &A, project: &Project) -> gtk::Box {
    let card = block("compose", "Description");
    let field = gtk::TextView::new();
    field.buffer().set_text(&project.notes);
    crate::markdown::attach(&field);
    field.set_wrap_mode(gtk::WrapMode::WordChar);
    field.add_css_class("ob-plain");
    field.add_css_class("ob-notes");
    let focus = gtk::EventControllerFocus::new();
    let (a, pid, view) = (app.clone(), project.id.clone(), field.clone());
    focus.connect_leave(move |_| {
        let text = panel::notes_text(&view);
        // The project as it is now: its name or theme may have changed since the page was built.
        let stored = a.st.borrow().projects.iter().find(|p| p.id == pid).cloned();
        match stored {
            Some(stored) if stored.notes != text => {
                a.act(a.store.update_project(Project { notes: text, ..stored }));
            }
            // The page wasn't redrawn while the field had focus, so it may be behind.
            _ => a.refresh(),
        }
    });
    field.add_controller(focus);
    // As tall as its text up to a point, then it scrolls inside the card.
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .propagate_natural_height(true)
        .min_content_height(64)
        .max_content_height(320)
        .child(&field)
        .build();
    // A text view has no placeholder of its own: a label over it while it is empty.
    let hint = ui::lbl("Add a description…", "dim");
    hint.set_halign(gtk::Align::Start);
    hint.set_valign(gtk::Align::Start);
    hint.set_margin_start(6);
    hint.set_margin_top(8);
    hint.set_can_target(false);
    hint.set_visible(project.notes.is_empty());
    let shown = hint.clone();
    field.buffer().connect_changed(move |buffer| shown.set_visible(buffer.char_count() == 0));
    let over = gtk::Overlay::new();
    over.set_child(Some(&scroller));
    over.add_overlay(&hint);
    card.append(&over);
    app.overview.replace(Some((project.id.clone(), field)));
    card
}

fn overview(app: &A, s: &State, project: &Project) -> gtk::Widget {
    let body = padded();
    body.append(&description(app, project));
    let done = s.tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
    let today = ui::today();
    let summary = block("grid", "Progress");
    let numbers = ui::hbox(10);
    let bar = progress(done, s.tasks.len());
    bar.set_hexpand(true);
    numbers.append(&bar);
    numbers.append(&ui::lbl(&percent(done, s.tasks.len()), "strong"));
    summary.append(&numbers);
    summary.append(&ui::lbl(
        &format!(
            "{} open, {} done, {} overdue",
            s.tasks.len() - done,
            done,
            s.tasks.iter().filter(|t| is_overdue(t, &today)).count()
        ),
        "dim",
    ));
    body.append(&summary);

    let lanes = block("kanban", "Lanes");
    for lane in &s.lanes {
        let count = s.tasks.iter().filter(|t| t.lane_id == lane.id).count();
        let row = ui::hbox(10);
        row.set_margin_top(4);
        row.append(&ui::lane_glyph(&s.lanes, lane, 16));
        let name = ui::lbl(&lane.name, "");
        name.set_width_chars(16);
        row.append(&name);
        let bar = progress(count, s.tasks.len());
        bar.set_hexpand(true);
        row.append(&bar);
        let number = ui::lbl(&count.to_string(), "dim");
        number.set_width_chars(4);
        number.set_xalign(1.0);
        row.append(&number);
        lanes.append(&row);
    }
    body.append(&lanes);
    scrolled(app, "overview", &body)
}

/// A module's menu, for its card and its row.
fn module_items(app: &A, s: &State, module: &Module) -> Vec<Item> {
    let pinned = s.pins.iter().any(|p| p.kind == PinKind::Module && p.item_id == module.id);
    let mut items = Vec::new();
    let (a, id) = (app.clone(), module.id.clone());
    items.push(ui::item("Show work items", move || a.show_items(Filter::module(&id))));
    let (a, id) = (app.clone(), module.id.clone());
    items.push(ui::item(if pinned { "Unpin" } else { "Pin to sidebar" }, move || {
        a.toggle_pin(PinKind::Module, &id, pinned)
    }));
    for (title, describe) in [("Rename…", false), ("Description…", true)] {
        let (a, m) = (app.clone(), module.clone());
        items.push(ui::item(title, move || {
            let (b, m) = (a.clone(), m.clone());
            let current = if describe { m.description.clone() } else { m.name.clone() };
            dialogs::prompt(&a, title.trim_end_matches('…'), &current, move |text| {
                let mut edited = m.clone();
                if describe {
                    edited.description = text
                } else {
                    edited.name = text
                }
                b.act(b.store.update_module(edited));
            });
        }));
    }
    let (a, id, name) = (app.clone(), module.id.clone(), module.name.clone());
    items.push(ui::item("Delete…", move || {
        let (b, id) = (a.clone(), id.clone());
        dialogs::confirm(
            &a,
            &format!("Delete the module “{name}”?"),
            "Its work items stay.",
            "Delete",
            move || {
                b.act(b.store.delete_module(id.clone()));
            },
        );
    }));
    items
}

/// What both module views end with: "2 of 5 done", the percent, and View on Board.
fn module_numbers(app: &A, module: &Module, tasks: &[&TaskItem]) -> (gtk::Label, gtk::Label, gtk::Button) {
    let done = tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
    let (a, id) = (app.clone(), module.id.clone());
    (
        ui::lbl(&format!("{done} of {} done", tasks.len()), "dim small"),
        ui::lbl(&percent(done, tasks.len()), "strong small"),
        ui::text_button("View on Board", "pill", move || a.show_items(Filter::module(&id))),
    )
}

/// The modules as cards in equal columns that fill the page.
fn module_cards(app: &A, s: &State) -> gtk::FlowBox {
    let grid = gtk::FlowBox::new();
    grid.add_css_class("ob-cards");
    grid.set_homogeneous(true);
    grid.set_selection_mode(gtk::SelectionMode::None);
    grid.set_column_spacing(14);
    grid.set_row_spacing(14);
    grid.set_valign(gtk::Align::Start);
    // Never more columns than cards, so a few modules still take the whole width.
    grid.set_max_children_per_line(s.modules.len().clamp(1, 4) as u32);
    for module in &s.modules {
        let tasks = s.module_tasks(&module.id);
        let done = tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
        let card = ui::vbox(10);
        card.add_css_class("ob-block");
        card.set_size_request(280, -1);
        let head = ui::hbox(10);
        head.append(&ui::icon("layers"));
        let name = ui::lbl(&module.name, "strong");
        name.set_hexpand(true);
        head.append(&name);
        head.append(&ui::menu_button(&ui::icon("dots"), "Module", module_items(app, s, module)));
        card.append(&head);
        // A card is as tall as what it holds: no line kept free for a description that isn't there.
        if !module.description.is_empty() {
            let about = ui::wrapped(&module.description, "dim", 36);
            about.set_lines(3);
            about.set_ellipsize(pango::EllipsizeMode::End);
            card.append(&about);
        }
        card.append(&progress(done, tasks.len()));
        let (count, share, view) = module_numbers(app, module, &tasks);
        let numbers = ui::hbox(0);
        numbers.append(&count);
        numbers.append(&ui::spacer());
        numbers.append(&share);
        card.append(&numbers);
        card.append(&view);
        grid.insert(&card, -1);
        // The cell the grid wraps a card in is no Tab stop: the card's buttons are.
        if let Some(cell) = card.parent() {
            cell.set_focusable(false);
        }
    }
    grid
}

/// The modules one to a row: the progress ring the sidebar shows, name, description, counts.
fn module_list(app: &A, s: &State) -> gtk::Box {
    let rows = ui::vbox(0);
    rows.add_css_class("ob-block");
    let accent = app.accent();
    for module in &s.modules {
        let tasks = s.module_tasks(&module.id);
        let (parts, total) = progress::parts(&tasks, &s.lanes);
        let row = ui::hbox(12);
        row.add_css_class("ob-lrow");
        row.set_tooltip_text(Some(&progress::summary(&parts, total)));
        row.append(&ui::ring(&parts, total, accent));
        let name = ui::lbl(&module.name, "strong");
        name.set_width_chars(22);
        name.set_max_width_chars(22);
        row.append(&name);
        let about = ui::lbl(&module.description.replace('\n', " "), "dim");
        about.set_hexpand(true);
        row.append(&about);
        let (count, share, view) = module_numbers(app, module, &tasks);
        row.append(&count);
        share.set_width_chars(5);
        share.set_xalign(1.0);
        row.append(&share);
        row.append(&view);
        row.append(&ui::menu_button(&ui::icon("dots"), "Module", module_items(app, s, module)));
        rows.append(&row);
    }
    rows
}

fn modules(app: &A, s: &State) -> gtk::Widget {
    let body = padded();
    if s.modules.is_empty() {
        body.append(&ui::lbl("A module groups work items into a larger piece of work.", "dim"));
    } else if s.modules_list {
        body.append(&module_list(app, s));
    } else {
        body.append(&module_cards(app, s));
    }
    scrolled(app, "modules", &body)
}

fn labels(app: &A, s: &State) -> gtk::Widget {
    let body = padded();
    if s.labels.is_empty() {
        body.append(&ui::lbl("Labels mark work items across the board.", "dim"));
    }
    for label in &s.labels {
        let count = s.tasks.iter().filter(|t| t.label_ids.contains(&label.id)).count();
        let row = ui::hbox(10);
        row.add_css_class("ob-block");
        row.append(&ui::glyph(Glyph::Dot(ui::label_color(&label.color)), 14));
        row.append(&ui::lbl(&label.name, "strong"));
        row.append(&ui::spacer());
        row.append(&ui::lbl(&format!("{count} work items"), "dim small"));
        let mut items = Vec::new();
        let (a, l) = (app.clone(), label.clone());
        items.push(ui::item("Rename…", move || {
            let (b, l) = (a.clone(), l.clone());
            dialogs::prompt(&a, "Rename label", &l.name.clone(), move |name| {
                b.act(b.store.update_label(tavlane_core::TaskLabel { name, ..l.clone() }));
            });
        }));
        for token in ui::TOKENS.iter().filter(|token| **token != label.color) {
            let (a, l) = (app.clone(), label.clone());
            let mut title = token.to_string();
            title[..1].make_ascii_uppercase();
            items.push(ui::item(&title, move || {
                a.act(a.store.update_label(tavlane_core::TaskLabel { color: token.to_string(), ..l.clone() }));
            }));
        }
        let (a, id, name) = (app.clone(), label.id.clone(), label.name.clone());
        items.push(ui::item("Delete…", move || {
            let (b, id) = (a.clone(), id.clone());
            dialogs::confirm(
                &a,
                &format!("Delete the label “{name}”?"),
                "Work items lose it.",
                "Delete",
                move || {
                    b.act(b.store.delete_label(id.clone()));
                },
            );
        }));
        row.append(&ui::menu_button(&ui::icon("dots"), "Label", items));
        body.append(&row);
    }
    scrolled(app, "labels", &body)
}

fn archived(app: &A, project: &Project) -> gtk::Widget {
    let body = padded();
    let tasks = app.store.archived_tasks(project.id.clone()).unwrap_or_default();
    if tasks.is_empty() {
        body.append(&ui::lbl("No archived work items.", "dim"));
    }
    for task in &tasks {
        let row = ui::hbox(10);
        row.add_css_class("ob-lrow");
        row.append(&ui::glyph(Glyph::Kind(task.kind), 16));
        row.append(&ui::lbl(&task_id(&project.key, task), "dim"));
        let title = ui::lbl(&task.title, "");
        title.set_hexpand(true);
        row.append(&title);
        let (a, id) = (app.clone(), task.id.clone());
        row.append(&ui::text_button("Restore", "pill", move || {
            a.act(a.store.restore_task(id.clone()));
        }));
        let (a, id, name) = (app.clone(), task.id.clone(), task.title.clone());
        row.append(&ui::text_button("Delete…", "pill", move || {
            let (b, id) = (a.clone(), id.clone());
            dialogs::confirm(&a, &format!("Delete “{name}”?"), "This can't be undone.", "Delete", move || {
                b.act(b.store.delete_task(id.clone()));
            });
        }));
        body.append(&row);
    }
    scrolled(app, "archived", &body)
}
