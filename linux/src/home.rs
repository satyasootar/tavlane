//! Home: what to do now, across all projects. The core's one `home` call says what is on it; this file
//! draws that and has the words for it, which are those of the Windows app's `HomeText.cs` (change both).

use std::collections::HashMap;
use std::time::Duration;

use gtk::glib;
use gtk::prelude::*;
use gtk4 as gtk;
use tavlane_core::{
    AgentSession, Home, HomeKind, HomeProject, HomeReason, HomeRecent, Lane, Priority, Project, TaskItem, TaskStatus,
};

use crate::history::{ago, counted, short};
use crate::ui::{self, Glyph};
use crate::{A, State, View, dialogs, handoff, markdown, motion, pages, task_view, toasts, wrap};

/// How many tasks Today shows before "Show all".
const SHOWN: usize = 8;
/// The page's width from which Today and Since yesterday sit side by side.
const TWO_COLUMNS: i32 = 860;

// ---- the words ----

/// `1 task is due today and 1 is late.`
fn sentence(due: usize, late: usize) -> String {
    let is = |count: usize| if count == 1 { "is" } else { "are" };
    let tasks = |count: usize, what: &str| format!("{} {} {what}", counted(count as i64, "task"), is(count));
    match (due, late) {
        (0, 0) => "Nothing is due today.".into(),
        (0, _) => format!("{}.", tasks(late, "late")),
        (_, 0) => format!("{}.", tasks(due, "due today")),
        _ => format!("{} and {late} {} late.", tasks(due, "due today"), is(late)),
    }
}

/// A due date as a row says it: `4 days late`, `Today`, `Tomorrow`, `Sunday` in the days after, `Dec 30`.
pub fn due(day: Option<&str>) -> String {
    let Some(day) = day else { return "No date".into() };
    let today = ui::parse_day(&ui::today());
    let Some((date, today)) = ui::parse_day(day).zip(today) else { return day.into() };
    // In hours and rounded: a day in which the clock changes has 23 or 25.
    let days = (date.difference(&today).as_hours() as f64 / 24.0).round() as i64;
    match days {
        ..0 => format!("{} late", counted(-days, "day")),
        2..7 => date.format("%A").map(|name| name.to_string()).unwrap_or_default(),
        _ => ui::due_text(day),
    }
}

/// How a due date is written, for a task that isn't finished.
fn due_class(day: Option<&str>) -> &'static str {
    let today = ui::today();
    match day {
        Some(day) if day < today.as_str() => "late",
        Some(day) if day == today => "today",
        _ => "faint",
    }
}

/// When something changed, short: `12m`, `3h`, `Yesterday`.
fn when(millis: i64) -> String {
    let day = |at: Option<glib::DateTime>| at.and_then(|at| at.format("%Y-%m-%d").ok()).map(|day| day.to_string());
    let then = day(glib::DateTime::from_unix_local(millis / 1000).ok()).unwrap_or_default();
    if then == ui::today() {
        short(millis)
    } else if then == ui::day_from_today(-1) {
        "Yesterday".into()
    } else {
        ui::due_text(&then)
    }
}

/// `2 steps to test`: the boxes under How to test that aren't ticked yet.
fn to_test(how: &str) -> String {
    match markdown::boxes(how) {
        (_, 0) => String::new(),
        (done, all) if done == all => "All steps checked".into(),
        (done, all) => format!("{} to test", counted((all - done) as i64, "step")),
    }
}

/// A project card's one fact, the one that matters most.
fn fact(project: &HomeProject) -> String {
    match &project.next_due {
        _ if project.late > 0 => format!("{} late", project.late),
        None if project.open + project.done == 0 => "No tasks yet".into(),
        None => "No dates".into(),
        Some(day) => match ui::due_text(day).as_str() {
            soon @ ("Today" | "Tomorrow") => format!("Due {}", soon.to_lowercase()),
            later => format!("Next due {later}"),
        },
    }
}

fn greeting(hour: i32) -> &'static str {
    match hour {
        5..12 => "Good morning",
        12..18 => "Good afternoon",
        _ => "Good evening",
    }
}

// ---- the page ----

fn read(app: &A) -> Home {
    let began = ui::parse_day(&ui::today()).map_or(0, |day| day.to_unix() * 1000);
    app.store.home(ui::today(), began).unwrap_or_default()
}

fn narrow(app: &A, s: &State) -> bool {
    app.width() - if s.sidebar_shown() { 224 } else { 52 } < TWO_COLUMNS
}

/// Everything the page shows; it is built again only when this changes. The times are in it as words.
pub fn key(app: &A, s: &State) -> String {
    let home = read(app);
    let times: Vec<String> = (home.waiting.iter().map(|one| ago(one.at)))
        .chain(home.working.iter().filter_map(|one| one.claimed_at).map(ago))
        .chain(home.recent.iter().map(|one| when(one.at)))
        .collect();
    format!("{home:?}{times:?}{:?}{}{}", s.projects, s.all_today, narrow(app, s))
}

/// What a row shows, on Home and on the Overview.
pub struct Row {
    /// The widget's name, by which the keyboard finds it again.
    pub name: String,
    pub id: String,
    pub title: String,
    pub glyph: Glyph,
    pub prio: Priority,
    pub trailing: String,
    pub class: &'static str,
    pub tip: String,
}

impl Row {
    pub fn task(name: String, id: String, task: &TaskItem, lanes: &[Lane]) -> Row {
        let lane = lanes.iter().find(|lane| lane.id == task.lane_id);
        Row {
            name,
            id,
            title: task.title.clone(),
            glyph: lane.map_or(Glyph::Status(task.status, false), |lane| ui::lane_ring(lanes, lane)),
            prio: task.priority,
            trailing: due(task.due_date.as_deref()),
            class: due_class(task.due_date.as_deref()),
            tip: String::new(),
        }
    }

    /// 36 px: the ring (it finishes `task` when there is one), the id, the title, the priority, and the date.
    pub fn build(self, app: &A, task: Option<&TaskItem>, open: impl Fn() + 'static) -> gtk::Box {
        let row = ui::tab_stop(gtk::Orientation::Horizontal, 8);
        row.add_css_class("ob-task-row");
        row.set_widget_name(&self.name);
        let ring = ui::glyph(self.glyph, 16);
        match task.filter(|task| task.status != TaskStatus::Done) {
            Some(task) => {
                let done = ui::button(&ring, "value ring", "Finish (Ctrl Return)", || {});
                done.set_focusable(false);
                let run = {
                    let (a, row, ring, id) = (app.clone(), row.downgrade(), ring.clone(), task.id.clone());
                    move || {
                        row.upgrade().inspect(|row| finish(&a, row, &ring, &id));
                    }
                };
                let press = run.clone();
                done.connect_clicked(move |_| press());
                row.append(&done);
                let keys = gtk::EventControllerKey::new();
                keys.set_propagation_phase(gtk::PropagationPhase::Capture);
                keys.connect_key_pressed(move |_, key, _, mods| {
                    let enter = matches!(key, gtk::gdk::Key::Return | gtk::gdk::Key::KP_Enter);
                    if !enter || !mods.contains(gtk::gdk::ModifierType::CONTROL_MASK) {
                        return glib::Propagation::Proceed;
                    }
                    run();
                    glib::Propagation::Stop
                });
                row.add_controller(keys);
            }
            None => {
                ring.set_margin_start(6);
                ring.set_margin_end(6);
                row.append(&ring);
            }
        }
        let id = ui::lbl(&self.id, "faint small");
        id.set_size_request(58, -1);
        row.append(&id);
        let title = ui::lbl(&self.title, "");
        title.set_hexpand(true);
        row.append(&title);
        let mut says = vec![self.id.clone(), self.title.clone()];
        if self.prio != Priority::NoPriority {
            row.append(&ui::glyph(Glyph::Prio(self.prio), 14));
            says.push(ui::prio_title(self.prio).into());
        }
        row.append(&ui::lbl(&self.trailing, &format!("{} small", self.class)));
        says.push(self.trailing);
        row.set_tooltip_text(Some(&self.tip).filter(|tip| !tip.is_empty()).map(String::as_str));
        row.update_property(&[gtk::accessible::Property::Label(&says.join(", "))]);
        ui::on_click(&row, open);
        row
    }
}

/// A click on a ring: the tick plays, the row fades, and the task goes to Done, with Undo.
fn finish(app: &A, row: &gtk::Box, ring: &gtk::DrawingArea, id: &str) {
    if row.has_css_class("ob-finishing") {
        return;
    }
    if !motion::enabled() {
        return finish_now(app, id);
    }
    ui::set_glyph(ring, Glyph::Status(TaskStatus::Done, false));
    ring.add_css_class("ob-tick");
    row.add_css_class("ob-finishing");
    let (a, id) = (app.clone(), id.to_string());
    glib::timeout_add_local_once(Duration::from_millis(400), move || finish_now(&a, &id));
}

/// Of any project, so not by the board's own move.
fn finish_now(app: &A, id: &str) {
    // Only if it is still open: an agent may have finished it meanwhile.
    let task = app.store.task(id.to_string()).ok().flatten();
    let Some(task) = task.filter(|task| task.status != TaskStatus::Done) else { return app.refresh() };
    let lanes = app.store.lanes(task.project_id.clone()).unwrap_or_default();
    let Some(done) = lanes.iter().find(|lane| lane.status == TaskStatus::Done) else { return };
    let all = app.store.tasks(task.project_id.clone()).unwrap_or_default();
    let at = all.iter().filter(|other| other.lane_id == task.lane_id).position(|other| other.id == task.id);
    if app.act(app.store.move_task(task.id.clone(), done.id.clone(), 0)).is_none() {
        return;
    }
    let says = format!("{} moved to {}", task_name(app, &task), done.name);
    let a = app.clone();
    let undo = move || {
        a.act(a.store.move_task(task.id.clone(), task.lane_id.clone(), at.unwrap_or(0) as u32));
    };
    toasts::show(app, &says, Some(Box::new(undo)));
}

fn task_name(app: &A, task: &TaskItem) -> String {
    let s = app.st.borrow();
    named(&s, task)
}

fn named(s: &State, task: &TaskItem) -> String {
    let key = s.projects.iter().find(|project| project.id == task.project_id).map_or("", |project| &project.key);
    pages::task_id(key, task)
}

/// `Next 3`, with room for a button at the right.
pub fn heading(title: &str, count: usize) -> gtk::Box {
    let head = ui::hbox(8);
    head.add_css_class("ob-heading");
    head.append(&ui::lbl(title, "strong"));
    if count > 0 {
        head.append(&ui::lbl(&count.to_string(), "count"));
    }
    head.append(&ui::spacer());
    head
}

/// The right-click menu of a task that may be of another project than the open one.
fn menu(app: &A, row: &gtk::Box, task: &TaskItem) {
    let (a, target, task) = (app.clone(), row.downgrade(), task.clone());
    ui::on_right_click(row, move |x, y| {
        let Some(row) = target.upgrade() else { return };
        let name = task_name(&a, &task);
        let mut items = Vec::new();
        let (b, t) = (a.clone(), task.clone());
        items.push(ui::item("Open full page", move || b.open_page(&t.id)));
        let (b, t) = (a.clone(), task.clone());
        items.push(ui::item("Show in its project", move || b.open_task(&t)));
        let (b, id) = (a.clone(), name.clone());
        items.push(ui::item("Hand off", move || handoff::show_for(&b, &id, None, None)));
        let b = a.clone();
        items.push(ui::item("Copy ID", move || {
            b.win.clipboard().set_text(&name);
            toasts::show(&b, &format!("{name} copied"), None);
        }));
        ui::context_menu(&row, x, y, items);
    });
}

pub fn build(app: &A, s: &State) -> gtk::Widget {
    let home = read(app);
    let mut lanes: HashMap<&str, Vec<Lane>> = HashMap::new();
    for project in &s.projects {
        lanes.insert(&project.id, app.store.lanes(project.id.clone()).unwrap_or_default());
    }
    let none = Vec::new();
    let lanes = |task: &TaskItem| lanes.get(task.project_id.as_str()).unwrap_or(&none);
    let narrow = narrow(app, s);
    let side = if narrow { 24 } else { 48 };
    let page = ui::vbox(32);
    page.set_margin_top(40);
    page.set_margin_bottom(48);

    let now = glib::DateTime::now_local().ok();
    let of = |reason: HomeReason| home.today.iter().filter(|one| one.reason == reason).count();
    let date = now.as_ref().and_then(|now| now.format("%A %-d %B").ok()).unwrap_or_default();
    let words = ui::vbox(4);
    words.set_hexpand(true);
    words.append(&ui::lbl(greeting(now.map_or(12, |now| now.hour())), "h1"));
    let says = format!("{date}. {}", sentence(of(HomeReason::Due), of(HomeReason::Late)));
    words.append(&ui::wrapped(&says, "dim", 90));
    let inside = ui::hbox(6);
    inside.append(&ui::icon("plus"));
    inside.append(&ui::lbl("New project", ""));
    let a = app.clone();
    let add = ui::button(&inside, "bare", "", move || dialogs::edit_project(&a, None));
    add.set_widget_name("home-new-project");
    let head = ui::hbox(12);
    head.append(&words);
    head.append(&add);
    page.append(&head);

    if !home.waiting.is_empty() || !home.working.is_empty() {
        page.append(&working(app, s, &home, &lanes));
    }

    // Today over Up next, beside Since yesterday; under each other on a narrow page.
    let line = |prefix: &str, task: &TaskItem, review: bool| {
        let id = named(s, task);
        let mut row = Row::task(format!("{prefix}-{id}"), id, task, lanes(task));
        if review {
            (row.trailing, row.class) = ("Waiting for you".into(), "faint");
        }
        let (a, own) = (app.clone(), task.id.clone());
        let row = row.build(app, Some(task), move || a.open_page(&own));
        menu(app, &row, task);
        row
    };
    let left = ui::vbox(0);
    left.append(&heading("Today", home.today.len()));
    let cut = home.today.len() > SHOWN + 1;
    let shown = if cut && !s.all_today { SHOWN } else { home.today.len() };
    for one in &home.today[..shown] {
        left.append(&line("home-task", &one.task, one.reason == HomeReason::Review));
    }
    if home.today.is_empty() {
        left.append(&note("Nothing is due today."));
    }
    if cut {
        let says = if s.all_today { "Show fewer".to_string() } else { format!("Show all {}", home.today.len()) };
        let a = app.clone();
        let all = ui::text_button(&says, "bare", move || {
            {
                let mut s = a.st.borrow_mut();
                s.all_today = !s.all_today;
            }
            a.refresh();
        });
        all.set_widget_name("home-today-all");
        all.set_halign(gtk::Align::Start);
        left.append(&all);
    }
    if !home.up_next.is_empty() {
        let head = heading("Up next", home.up_next.len());
        head.set_margin_top(24);
        left.append(&head);
        for task in &home.up_next {
            left.append(&line("home-next", task, false));
        }
    }
    let right = ui::vbox(0);
    right.append(&heading("Since yesterday", home.recent.len()));
    for one in &home.recent {
        right.append(&changed(app, one, one.task.as_ref().map_or(&none, |task| lanes(task))));
    }
    if home.recent.is_empty() {
        right.append(&note("Nothing has changed."));
    }
    let way = if narrow { gtk::Orientation::Vertical } else { gtk::Orientation::Horizontal };
    let lists = gtk::Box::new(way, if narrow { 32 } else { 48 });
    lists.set_homogeneous(!narrow);
    lists.append(&left);
    lists.append(&right);
    page.append(&lists);

    let projects = ui::vbox(4);
    projects.append(&heading("Projects", s.projects.len()));
    let grid = gtk::Grid::builder().column_spacing(12).row_spacing(12).column_homogeneous(true).build();
    for (at, project) in s.projects.iter().enumerate() {
        let numbers = home.projects.iter().find(|one| one.project_id == project.id);
        grid.attach(&card(app, project, numbers), at as i32 % 3, at as i32 / 3, 1, 1);
    }
    // Empty places keep one or two cards a third of the row wide.
    for at in s.projects.len()..3 {
        grid.attach(&ui::spacer(), at as i32, 0, 1, 1);
    }
    projects.append(&grid);
    page.append(&projects);

    let middle = wrap::column(&page, 1024);
    middle.set_margin_start(side);
    middle.set_margin_end(side);
    middle.upcast()
}

fn note(text: &str) -> gtk::Label {
    let note = ui::lbl(text, "faint");
    note.set_margin_top(6);
    note.set_margin_bottom(4);
    note
}

/// What agents finished, which waits for the user, then what they hold: a row each.
fn working<'a>(app: &A, s: &State, home: &Home, lanes: &dyn Fn(&TaskItem) -> &'a Vec<Lane>) -> gtk::Box {
    let card = ui::vbox(0);
    card.add_css_class("ob-block");
    card.add_css_class("ob-working");
    let line = |mark: gtk::Widget, says: &str, class: &str, task: &TaskItem| {
        if card.first_child().is_some() {
            card.append(&gtk::Separator::new(gtk::Orientation::Horizontal));
        }
        let row = ui::hbox(12);
        mark.set_size_request(16, -1);
        row.append(&mark);
        let words = ui::vbox(2);
        words.set_hexpand(true);
        words.set_valign(gtk::Align::Center);
        words.append(&ui::lbl(says, class));
        words.append(&ui::lbl(&task.title, "strong"));
        row.append(&words);
        card.append(&row);
        row
    };
    let button = |text: &str, class: &str, name: &str, task: &TaskItem| {
        let (a, id) = (app.clone(), task.id.clone());
        let button = ui::text_button(text, class, move || a.open_page(&id));
        let id = named(s, task);
        button.set_widget_name(&format!("{name}-{id}"));
        button.update_property(&[gtk::accessible::Property::Label(&format!("{text}: {id} {}", task.title))]);
        button
    };
    for (at, one) in home.waiting.iter().enumerate() {
        let lanes = lanes(&one.task);
        let lane = lanes.iter().find(|lane| lane.id == one.task.lane_id);
        let ring = lane.map_or(Glyph::Status(one.task.status, true), |lane| ui::lane_ring(lanes, lane));
        let says = format!("{} finished {}. It waits for you.", one.actor, ago(one.at));
        let row = line(ui::glyph(ring, 16).upcast(), &says, "dim small", &one.task);
        row.append(&ui::lbl(&to_test(&one.task.how_to_test), "dim small"));
        // The first Review is the page's one primary button.
        row.append(&button("Review", if at == 0 { "pill primary" } else { "pill" }, "home-review", &one.task));
    }
    for one in &home.working {
        let stuck = one.task.agent_session == AgentSession::Blocked;
        let says = match one.claimed_at {
            _ if stuck => format!("{} needs you", one.task.agent),
            Some(at) => format!("{} is working, started {}", one.task.agent, ago(at)),
            None => format!("{} is working", one.task.agent),
        };
        let dot = task_view::dot(stuck);
        dot.set_halign(gtk::Align::Center);
        let mark = ui::hbox(0);
        dot.set_hexpand(true);
        mark.append(&dot);
        mark.set_hexpand(false);
        let row = line(mark.upcast(), &says, if stuck { "today small" } else { "dim small" }, &one.task);
        let (done, all) = markdown::boxes(&one.task.notes);
        if all > 0 {
            row.append(&ui::lbl(&format!("{done} of {}", counted(all as i64, "step")), "dim small"));
            let bar = pages::progress(done, all);
            bar.set_size_request(120, -1);
            row.append(&bar);
        }
        row.append(&button("Open task", "pill", "home-doing", &one.task));
    }
    card
}

/// One thing that changed since yesterday began: a task, a prototype, or a page of diagrams.
fn changed(app: &A, one: &HomeRecent, lanes: &[Lane]) -> gtk::Box {
    let by = match one.actor.as_str() {
        "" => String::new(),
        "cli" => " by the command line".into(),
        actor => format!(" by {actor}"),
    };
    let mut change = one.change.clone();
    if let Some(first) = change.get(..1).map(str::to_uppercase) {
        change.replace_range(..1, &first);
    }
    let tip = format!("{change}{by}, {}", ui::stamp(one.at));
    let mut row = match &one.task {
        Some(task) => {
            let done = task.status == TaskStatus::Done;
            let name = format!("{}-{}", if done { "home-done" } else { "home-recent" }, one.key);
            Row { prio: Priority::NoPriority, ..Row::task(name, one.key.clone(), task, lanes) }
        }
        None => {
            let who = if matches!(one.change.as_str(), "changed" | "added") { by.as_str() } else { "" };
            Row {
                name: format!("home-recent-{}", one.key),
                id: one.key.clone(),
                title: format!("{} {}{who}", one.title, one.change),
                glyph: Glyph::Icon(if one.kind == HomeKind::Prototype { "prototypes" } else { "canvas" }),
                prio: Priority::NoPriority,
                trailing: String::new(),
                class: "",
                tip: String::new(),
            }
        }
    };
    (row.trailing, row.class, row.tip) = (when(one.at), "faint", tip);
    let (a, key, id) = (app.clone(), one.key.clone(), one.task.as_ref().map(|task| task.id.clone()));
    let row = row.build(app, None, move || match &id {
        Some(id) => a.open_page(id),
        None => a.open_design(&key),
    });
    if let Some(task) = &one.task {
        menu(app, &row, task);
    }
    row
}

/// A project: its tile, name, and key, its one fact, and how much of it is done. It opens the Overview.
fn card(app: &A, project: &Project, numbers: Option<&HomeProject>) -> gtk::Box {
    let card = ui::tab_stop(gtk::Orientation::Vertical, 10);
    card.add_css_class("ob-inner");
    card.set_widget_name(&format!("home-project-{}", project.key));
    let top = ui::hbox(9);
    top.append(&ui::project_tile(project, 20));
    let name = ui::lbl(&project.name, "strong");
    name.set_hexpand(true);
    top.append(&name);
    top.append(&ui::lbl(&project.key, "faint small"));
    card.append(&top);
    let (done, all) = numbers.map_or((0, 0), |one| (one.done as usize, (one.open + one.done) as usize));
    let says = numbers.map_or_else(|| "No tasks yet".into(), fact);
    let middle = ui::hbox(9);
    let words = ui::lbl(&says, "dim small");
    words.set_hexpand(true);
    middle.append(&words);
    let counted = if all == 0 { String::new() } else { format!("{done} of {all} done") };
    middle.append(&ui::lbl(&counted, "dim small"));
    card.append(&middle);
    let bar = pages::progress(done, all);
    bar.add_css_class("ob-quiet");
    card.append(&bar);
    card.update_property(&[gtk::accessible::Property::Label(&format!("{}, {says}, {counted}", project.name))]);
    let (a, id) = (app.clone(), project.id.clone());
    ui::on_click(&card, move || {
        a.st.borrow_mut().view = View::Overview;
        a.open_project(&id);
    });
    let (a, own, target) = (app.clone(), project.clone(), card.downgrade());
    ui::on_right_click(&card, move |x, y| {
        target.upgrade().inspect(|card| ui::context_menu(card, x, y, dialogs::project_items(&a, &own)));
    });
    card
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_sentence_fits_what_is_due() {
        let says = [(0, 0), (1, 1), (3, 2), (2, 0), (0, 1)].map(|(due, late)| sentence(due, late));
        assert_eq!(
            says,
            [
                "Nothing is due today.",
                "1 task is due today and 1 is late.",
                "3 tasks are due today and 2 are late.",
                "2 tasks are due today.",
                "1 task is late."
            ]
        );
    }

    #[test]
    fn a_date_in_words() {
        let of = |days: i32| due(Some(&ui::day_from_today(days)));
        assert_eq!(due(None), "No date");
        assert_eq!([of(-1), of(-4), of(0), of(1)], ["1 day late", "4 days late", "Today", "Tomorrow"]);
        let weekday = ui::parse_day(&ui::day_from_today(6)).unwrap().format("%A").unwrap();
        assert_eq!((of(6), of(7)), (weekday.to_string(), ui::due_text(&ui::day_from_today(7))));
        let now = crate::history::now();
        assert_eq!((when(now), when(now - 86_400_000)), ("now".into(), "Yesterday".into()));
    }

    #[test]
    fn a_project_says_the_one_thing_that_matters() {
        let of = |open: i64, late: i64, days: Option<i32>| {
            let next_due = days.map(ui::day_from_today);
            fact(&HomeProject { project_id: String::new(), open, done: 0, late, next_due, up_next: None })
        };
        assert_eq!([of(0, 0, None), of(1, 0, None)], ["No tasks yet", "No dates"]);
        assert_eq!([of(1, 0, Some(1)), of(3, 2, Some(-1))], ["Due tomorrow", "2 late"]);
        assert_eq!(
            ["- [x] One\n- [ ] Two\n- [ ] Three", "- [ ] One", "- [x] One", "Words"].map(to_test),
            ["2 steps to test", "1 step to test", "All steps checked", ""]
        );
    }
}
