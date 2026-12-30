//! The Table's rules, without a widget: its columns, what a click on a header does to the sort, the
//! order of the rows, what a typed or pasted text means in a cell, and how a project's choices are kept.
//! The same rules as the Windows app's `Spreadsheet.cs`: change them together.

use std::cmp::Reverse;

use gtk::glib::{self, translate::IntoGlib};
use gtk4 as gtk;
use serde_json::{Value, json};
use tavlane_core::{Lane, Module, Priority, TaskItem, TaskLabel};

use crate::ui;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Column {
    /// The fixed first column: the id and the title.
    Title,
    Status,
    Priority,
    Labels,
    Module,
    Due,
    Type,
    Start,
    Created,
    Completed,
    Commit,
}

use Column::*;

/// The columns after the fixed one, in their own order.
pub const COLUMNS: [Column; 10] = [Status, Priority, Labels, Module, Due, Type, Start, Created, Completed, Commit];
pub const WIDTHS: std::ops::RangeInclusive<i32> = 60..=600;

impl Column {
    pub fn key(self) -> &'static str {
        match self {
            Title => "title",
            Status => "status",
            Priority => "priority",
            Labels => "labels",
            Module => "module",
            Due => "due",
            Type => "type",
            Start => "start",
            Created => "created",
            Completed => "completed",
            Commit => "commit",
        }
    }

    pub fn title(self) -> &'static str {
        match self {
            Title => "Task",
            Status => "Status",
            Priority => "Priority",
            Labels => "Label",
            Module => "Module",
            Due => "Due",
            Type => "Type",
            Start => "Start",
            Created => "Created",
            Completed => "Completed",
            Commit => "Commit",
        }
    }

    fn of(key: &str) -> Option<Column> {
        [Title].into_iter().chain(COLUMNS).find(|column| column.key() == key)
    }

    pub fn width(self) -> i32 {
        match self {
            // It fills what the others leave; this is the least it is given.
            Title => 280,
            Status | Type => 130,
            Due | Start => 96,
            Created | Completed => 120,
            // Seven characters of the hash and a date.
            Commit => 180,
            _ => 110,
        }
    }

    /// Whether Delete may empty it.
    pub fn optional(self) -> bool {
        matches!(self, Priority | Labels | Module | Start | Due)
    }
}

/// What a project's Table looks like. Its default is what a project that never chose shows.
#[derive(Clone, Debug, PartialEq)]
pub struct Choices {
    /// The column and whether it goes down. Without one the rows are in board order.
    pub sort: Option<(Column, bool)>,
    pub hidden: Vec<Column>,
    /// The widths that differ from the columns' own.
    pub widths: Vec<(Column, i32)>,
    /// The columns after the first, in the order the user gave them.
    pub order: Vec<Column>,
}

impl Default for Choices {
    fn default() -> Choices {
        Choices {
            sort: None,
            hidden: vec![Start, Created, Completed, Commit],
            widths: Vec::new(),
            order: COLUMNS.to_vec(),
        }
    }
}

impl Choices {
    /// `due:desc|created,commit|title:420|due,status`. What can't be read is left out.
    pub fn parse(text: &str) -> Choices {
        let mut parts = text.split('|');
        let mut part = || parts.next().unwrap_or("");
        let columns = |text: &str| -> Vec<Column> {
            let mut found = Vec::new();
            for column in text.split(',').filter_map(Column::of).filter(|column| *column != Title) {
                if !found.contains(&column) {
                    found.push(column);
                }
            }
            found
        };
        let first = part();
        let (name, way) = first.split_once(':').unwrap_or((first, ""));
        let sort = Column::of(name).map(|column| (column, way == "desc"));
        let hidden = columns(part());
        let mut choices = Choices { sort, hidden, ..Choices::default() };
        for (name, width) in part().split(',').filter_map(|one| one.split_once(':')) {
            if let (Some(column), Ok(width)) = (Column::of(name), width.parse()) {
                choices.set_width(column, width);
            }
        }
        // The ones it doesn't name follow in their own order, so a column added later has a place.
        choices.order = columns(part());
        choices.order.extend(COLUMNS.into_iter().filter(|column| !choices.order.contains(column)).collect::<Vec<_>>());
        choices
    }

    pub fn format(&self) -> String {
        let keys = |columns: &[Column]| columns.iter().map(|column| column.key()).collect::<Vec<_>>().join(",");
        let sort = self
            .sort
            .map_or(String::new(), |(column, down)| column.key().to_string() + if down { ":desc" } else { "" });
        let widths: Vec<String> =
            self.widths.iter().map(|(column, width)| format!("{}:{width}", column.key())).collect();
        format!("{sort}|{}|{}|{}", keys(&self.hidden), widths.join(","), keys(&self.order))
    }

    pub fn width(&self, column: Column) -> i32 {
        self.widths.iter().find(|(other, _)| *other == column).map_or(column.width(), |(_, width)| *width)
    }

    pub fn set_width(&mut self, column: Column, width: i32) {
        self.widths.retain(|(other, _)| *other != column);
        self.widths.push((column, width.clamp(*WIDTHS.start(), *WIDTHS.end())));
    }

    /// A click on a header: up, then down, then board order again.
    pub fn click(&mut self, column: Column) {
        self.sort = match self.sort {
            Some((sorted, false)) if sorted == column => Some((column, true)),
            Some((sorted, true)) if sorted == column => None,
            _ => Some((column, false)),
        };
    }

    pub fn show(&mut self, column: Column, on: bool) {
        self.hidden.retain(|other| *other != column);
        if !on {
            self.hidden.push(column);
            self.sort = self.sort.filter(|(sorted, _)| *sorted != column);
        }
    }

    /// Puts a column in front of another one, or at the end.
    pub fn put(&mut self, column: Column, before: Option<Column>) {
        if before == Some(column) {
            return;
        }
        self.order.retain(|other| *other != column);
        let at = self.order.iter().position(|other| Some(*other) == before).unwrap_or(self.order.len());
        self.order.insert(at, column);
    }

    /// The columns after the first that show.
    pub fn shown(&self) -> impl Iterator<Item = Column> {
        self.order.iter().copied().filter(|column| !self.hidden.contains(column))
    }
}

/// The names a project's tasks refer to by id.
pub struct Names<'a> {
    pub lanes: &'a [Lane],
    pub labels: &'a [TaskLabel],
    pub modules: &'a [Module],
}

impl Names<'_> {
    pub fn labels_of(&self, task: &TaskItem) -> Vec<&TaskLabel> {
        self.labels.iter().filter(|label| task.label_ids.contains(&label.id)).collect()
    }

    pub fn module_of(&self, task: &TaskItem) -> &str {
        self.modules.iter().find(|module| Some(&module.id) == task.module_id.as_ref()).map_or("", |m| &m.name)
    }

    pub fn lane_of(&self, task: &TaskItem) -> Option<&Lane> {
        self.lanes.iter().find(|lane| lane.id == task.lane_id)
    }
}

/// Sorts tasks that come in board order, which stays among equal values. Tasks without a value come
/// last, whichever way it goes. Status goes by the board's lanes, priority from Low to Urgent.
pub fn sort(tasks: &mut [&TaskItem], by: Option<(Column, bool)>, names: &Names) {
    let Some((column, down)) = by else { return };
    let text = |text: &str| (!text.is_empty()).then(|| (0, text.to_lowercase()));
    let number = |number: i64| Some((number, String::new()));
    let key = |task: &TaskItem| match column {
        Title => text(&task.title),
        Status => number(names.lanes.iter().position(|lane| lane.id == task.lane_id).unwrap_or(0) as i64),
        Priority => match task.priority {
            Priority::NoPriority => None,
            some => number(some as i64),
        },
        Labels => text(&names.labels_of(task).iter().map(|label| label.name.as_str()).collect::<Vec<_>>().join(", ")),
        Module => text(names.module_of(task)),
        Due => text(task.due_date.as_deref().unwrap_or("")),
        Start => text(task.start_date.as_deref().unwrap_or("")),
        Type => text(ui::kind_title(task.kind)),
        Created => number(task.created_at),
        Completed => task.completed_at.and_then(number),
        // By the moment: its text carries a time zone.
        Commit => task.commit_id.as_ref().and_then(|_| number(commit_time(task).map_or(i64::MIN, |at| at.to_unix()))),
    };
    if down {
        tasks.sort_by_cached_key(|task| key(task).map_or((true, None), |key| (false, Some(Reverse(key)))));
    } else {
        tasks.sort_by_cached_key(|task| key(task).map_or((true, None), |key| (false, Some(key))));
    }
}

pub fn commit_time(task: &TaskItem) -> Option<glib::DateTime> {
    glib::DateTime::from_iso8601(task.commit_date.as_deref()?, None).ok()
}

pub const MONTHS: [&str; 12] = [
    "january",
    "february",
    "march",
    "april",
    "may",
    "june",
    "july",
    "august",
    "september",
    "october",
    "november",
    "december",
];
const WEEKDAYS: [&str; 7] = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

fn text_of(day: &glib::DateTime) -> String {
    let (y, m, d) = day.ymd();
    format!("{y:04}-{m:02}-{d:02}")
}

/// A date as it is typed: `today`, `tomorrow`, a weekday (`fri`: the next one after today), a day of a
/// month (`jan 3`, `3 jan`: the next one from today on), `2026-12-27`, or numbers as the desktop's
/// language writes them. Nothing is no date (an empty text); `None` when it is none of these.
pub fn day(text: &str, today: &glib::DateTime) -> Option<String> {
    let words = text.trim().to_lowercase();
    let ahead = |days: i32| today.add_days(days).ok().map(|day| text_of(&day));
    match words.as_str() {
        "" | "none" | "-" => return Some(String::new()),
        "today" => return ahead(0),
        "tomorrow" => return ahead(1),
        "yesterday" => return ahead(-1),
        _ => {}
    }
    let begins = |names: &[&str], word: &str| {
        (word.chars().count() >= 3).then(|| names.iter().position(|name| name.starts_with(word))).flatten()
    };
    if let Some(at) = begins(&WEEKDAYS, &words) {
        let days = (at as i32 + 1 - today.day_of_week() + 6) % 7 + 1;
        return ahead(days);
    }
    if words.chars().any(char::is_alphabetic) {
        let (first, second) = words.split_once(char::is_whitespace)?;
        let (month, number) = [(first, second), (second, first)]
            .into_iter()
            .find_map(|(month, number)| begins(&MONTHS, month.trim()).zip(number.trim().parse::<i32>().ok()))?;
        let on = |year: i32| {
            glib::DateTime::from_local(year, month as i32 + 1, number, 0, 0, 0.0).ok().map(|day| text_of(&day))
        };
        // Days as text sort as days do.
        return on(today.year()).filter(|day| *day >= text_of(today)).or_else(|| on(today.year() + 1));
    }
    if words.matches('-').count() == 2 && words.find('-') == Some(4) {
        return ui::parse_day(&words).map(|day| text_of(&day));
    }
    let mut date = glib::Date::from_julian(1).ok()?;
    date.set_parse(&words).ok()?;
    date.valid().then(|| format!("{:04}-{:02}-{:02}", date.year(), date.month().into_glib(), date.day()))
}

/// A cell as text, for the clipboard: `edit` reads it back as the same value.
pub fn text(column: Column, task: &TaskItem, names: &Names) -> String {
    let millis = |at: i64| glib::DateTime::from_unix_local(at / 1000).map_or(String::new(), |day| text_of(&day));
    match column {
        Title => task.title.clone(),
        Status => names.lane_of(task).map_or(String::new(), |lane| lane.name.clone()),
        Priority if task.priority == Priority::NoPriority => String::new(),
        Priority => ui::prio_title(task.priority).into(),
        Labels => names.labels_of(task).iter().map(|label| label.name.as_str()).collect::<Vec<_>>().join(", "),
        Module => names.module_of(task).into(),
        Due => task.due_date.clone().unwrap_or_default(),
        Start => task.start_date.clone().unwrap_or_default(),
        Type => ui::kind_title(task.kind).into(),
        Created => millis(task.created_at),
        Completed => task.completed_at.map_or(String::new(), millis),
        Commit => task.commit_id.clone().unwrap_or_default(),
    }
}

/// What a text typed or pasted into a cell sets: a field of `update_tasks` and its value. Names are
/// matched whatever their case. The error says why it doesn't fit the column.
pub fn edit(
    column: Column,
    text: &str,
    names: &Names,
    today: &glib::DateTime,
) -> Result<(&'static str, Value), String> {
    let words = text.trim();
    let is = |name: &str| name.to_lowercase() == words.to_lowercase();
    match column {
        Title if words.is_empty() => Err("a title can't be empty".into()),
        Title => Ok(("title", json!(words))),
        Status => match names.lanes.iter().find(|lane| is(&lane.name)) {
            Some(lane) => Ok(("status", json!(lane.name))),
            None => Err(format!("there is no column named “{words}”")),
        },
        Priority if words.is_empty() || is("none") => Ok(("priority", json!("none"))),
        Priority => match ui::PRIOS.iter().find(|priority| is(ui::prio_title(**priority))) {
            Some(priority) => Ok(("priority", json!(priority))),
            None => Err(format!("“{words}” is not a priority")),
        },
        Type => match ui::KINDS.iter().find(|kind| is(ui::kind_title(**kind))) {
            Some(kind) => Ok(("type", json!(kind))),
            None => Err(format!("“{words}” is not a type")),
        },
        Labels => {
            let mut found: Vec<&str> = Vec::new();
            for name in words.split(',').map(str::trim).filter(|name| !name.is_empty()) {
                let label = names.labels.iter().find(|label| label.name.to_lowercase() == name.to_lowercase());
                let label = label.ok_or_else(|| format!("there is no label named “{name}”"))?;
                if !found.contains(&label.name.as_str()) {
                    found.push(&label.name);
                }
            }
            Ok(("labels", json!(found)))
        }
        Module if words.is_empty() => Ok(("module", json!(""))),
        Module => match names.modules.iter().find(|module| is(&module.name)) {
            Some(module) => Ok(("module", json!(module.name))),
            None => Err(format!("there is no module named “{words}”")),
        },
        Start | Due => match day(words, today) {
            Some(day) => Ok((column.key(), json!(day))),
            None => Err(format!("“{words}” is not a date")),
        },
        Created | Completed | Commit => Err(format!("{} can't be changed here", column.title())),
    }
}

/// Tab-separated text as rows of cells, without the empty line a spreadsheet ends its copy with.
pub fn block(text: &str) -> Vec<Vec<String>> {
    let text = text.replace("\r\n", "\n").replace('\r', "\n");
    let text = text.strip_suffix('\n').unwrap_or(&text);
    text.split('\n').map(|line| line.split('\t').map(str::to_string).collect()).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use tavlane_core::{TaskKind, TaskStatus};

    fn task(id: &str) -> TaskItem {
        serde_json::from_value(json!({
            "id": id, "project_id": "p", "title": id, "status": "todo", "priority": "none", "sort_order": 0,
            "created_at": 0, "lane_id": "todo",
        }))
        .unwrap()
    }

    fn lanes() -> Vec<Lane> {
        [("backlog", "Backlog"), ("todo", "To Do"), ("doing", "In Progress")]
            .map(|(id, name)| Lane {
                id: id.into(),
                project_id: "p".into(),
                name: name.into(),
                status: TaskStatus::Todo,
                sort_order: 0,
            })
            .to_vec()
    }

    fn labels() -> Vec<TaskLabel> {
        let label = |id: &str| json!({ "id": id, "project_id": "p", "name": id, "color": "red", "sort_order": 0 });
        serde_json::from_value(json!([label("Bug"), label("Design")])).unwrap()
    }

    fn modules() -> Vec<Module> {
        let module = |id: &str| json!({ "id": id, "project_id": "p", "name": id, "description": "", "sort_order": 0, "created_at": 0 });
        serde_json::from_value(json!([module("Launch"), module("checkout")])).unwrap()
    }

    fn sorted(tasks: &[TaskItem], column: Column, down: bool) -> Vec<&str> {
        let mut rows: Vec<&TaskItem> = tasks.iter().collect();
        let (lanes, labels, modules) = (lanes(), labels(), modules());
        sort(&mut rows, Some((column, down)), &Names { lanes: &lanes, labels: &labels, modules: &modules });
        let order: Vec<String> = rows.iter().map(|task| task.id.clone()).collect();
        order.iter().map(|id| tasks.iter().find(|task| task.id == *id).unwrap().id.as_str()).collect()
    }

    #[test]
    fn a_header_click_goes_up_then_down_then_back_to_board_order() {
        let mut choices = Choices::default();
        choices.click(Due);
        assert_eq!(choices.sort, Some((Due, false)));
        choices.click(Due);
        assert_eq!(choices.sort, Some((Due, true)));
        choices.click(Priority);
        assert_eq!(choices.sort, Some((Priority, false)));
        choices.click(Priority);
        choices.click(Priority);
        assert_eq!(choices.sort, None);
    }

    #[test]
    fn empty_values_come_last_both_ways_and_ties_keep_board_order() {
        let due = |id: &str, day: Option<&str>| TaskItem { due_date: day.map(str::to_string), ..task(id) };
        let tasks = [
            due("none", None),
            due("late", Some("2026-12-31")),
            due("early", Some("2026-01-05")),
            due("late-too", Some("2026-12-31")),
            due("none-too", None),
        ];
        assert_eq!(sorted(&tasks, Due, false), ["early", "late", "late-too", "none", "none-too"]);
        assert_eq!(sorted(&tasks, Due, true), ["late", "late-too", "early", "none", "none-too"]);
    }

    #[test]
    fn every_column_sorts() {
        let tasks = [
            TaskItem {
                priority: Priority::Urgent,
                lane_id: "doing".into(),
                module_id: Some("Launch".into()),
                label_ids: vec!["Bug".into(), "Design".into()],
                kind: TaskKind::Feature,
                created_at: 30,
                completed_at: Some(90),
                commit_id: Some("1111111111".into()),
                commit_date: Some("2026-12-01T09:00:00+05:30".into()),
                ..task("b")
            },
            TaskItem {
                priority: Priority::Low,
                lane_id: "backlog".into(),
                module_id: Some("checkout".into()),
                kind: TaskKind::Bug,
                created_at: 10,
                commit_id: Some("2222222222".into()),
                commit_date: Some("2026-12-01T04:00:00+00:00".into()),
                ..task("C")
            },
            TaskItem { label_ids: vec!["Bug".into()], created_at: 20, completed_at: Some(50), ..task("a") },
        ];
        assert_eq!(sorted(&tasks, Title, false), ["a", "b", "C"]);
        assert_eq!(sorted(&tasks, Status, false), ["C", "a", "b"]);
        // Low to Urgent; no priority is no value.
        assert_eq!(sorted(&tasks, Priority, false), ["C", "b", "a"]);
        assert_eq!(sorted(&tasks, Priority, true), ["b", "C", "a"]);
        assert_eq!(sorted(&tasks, Type, false), ["C", "b", "a"]);
        assert_eq!(sorted(&tasks, Module, false), ["C", "b", "a"]);
        assert_eq!(sorted(&tasks, Labels, false), ["a", "b", "C"]);
        assert_eq!(sorted(&tasks, Created, false), ["C", "a", "b"]);
        assert_eq!(sorted(&tasks, Completed, false), ["a", "b", "C"]);
        // By the moment, not the text: 09:00 at +05:30 is before 04:00 UTC.
        assert_eq!(sorted(&tasks, Commit, false), ["b", "C", "a"]);
        assert_eq!(sorted(&tasks, Commit, true), ["C", "b", "a"]);
    }

    #[test]
    fn the_choices_are_kept_as_one_line() {
        let read = Choices::parse(
            "due:desc|commit,created,title,nonsense|title:420,labels:9999,status:x,due:10|due,nonsense,status,title,due",
        );
        assert_eq!(read.sort, Some((Due, true)));
        assert_eq!(read.hidden, [Commit, Created]);
        assert_eq!((read.width(Title), read.width(Labels), read.width(Due), read.width(Status)), (420, 600, 60, 130));
        assert_eq!(read.order[..3], [Due, Status, Priority]);
        assert_eq!(read.order.len(), COLUMNS.len());
        assert_eq!(Choices::parse(&read.format()), read);
        assert_eq!(Choices::parse("title|||").sort, Some((Title, false)));
        assert_eq!(Choices::parse("nonsense:desc|||").sort, None);
        // Showing every column is kept as that, not taken for never having chosen.
        assert!(Choices::parse("|||").hidden.is_empty());
        assert_eq!(Choices::parse(&Choices::default().format()), Choices::default());
        assert!(COLUMNS.iter().all(|column| WIDTHS.contains(&column.width())));

        let mut moved = Choices::default();
        moved.put(Type, Some(Status));
        assert_eq!(moved.order[..2], [Type, Status]);
        moved.put(Type, None);
        assert_eq!(moved.order.last(), Some(&Type));
        // A column that goes takes its sort along.
        moved.click(Due);
        moved.show(Due, false);
        assert_eq!((moved.sort, moved.shown().any(|column| column == Due)), (None, false));
    }

    #[test]
    fn a_typed_date_is_a_word_a_weekday_a_day_of_a_month_or_a_date() {
        // A Friday.
        let today = glib::DateTime::from_local(2026, 12, 25, 10, 0, 0.0).unwrap();
        let read = |text: &str| day(text, &today);
        let is = |text: &str, day: &str| assert_eq!(read(text).as_deref(), Some(day), "{text}");
        is("today", "2026-12-25");
        is(" Tomorrow ", "2026-12-26");
        // A weekday is the next one after today: Friday typed on a Friday is next week's.
        is("fri", "2027-01-01");
        is("monday", "2026-12-28");
        is("sat", "2026-12-26");
        is("jan 3", "2027-01-03");
        is("27 dec", "2026-12-27");
        is("December 25", "2026-12-25");
        is("2026-03-04", "2026-03-04");
        is("", "");
        is("none", "");
        for no in ["soon", "fr", "feb 30", "2026-13-01", "jan"] {
            assert_eq!(read(no), None, "{no}");
        }
    }

    #[test]
    fn a_pasted_text_is_read_for_its_column_or_refused_with_a_reason() {
        let (lanes, labels, modules) = (lanes(), labels(), modules());
        let names = Names { lanes: &lanes, labels: &labels, modules: &modules };
        let today = glib::DateTime::from_local(2026, 12, 25, 10, 0, 0.0).unwrap();
        let read = |column, text: &str| edit(column, text, &names, &today);
        let fits = |column, text: &str, field, value: Value| assert_eq!(read(column, text), Ok((field, value)));
        let refused = |column, text: &str, why: &str| assert!(read(column, text).unwrap_err().contains(why));
        fits(Title, " Fix it ", "title", json!("Fix it"));
        refused(Title, "  ", "empty");
        fits(Status, "in progress", "status", json!("In Progress"));
        refused(Status, "Shipping", "Shipping");
        fits(Priority, "Urgent", "priority", json!("urgent"));
        fits(Priority, "", "priority", json!("none"));
        fits(Priority, "No priority", "priority", json!("none"));
        refused(Priority, "soon", "soon");
        fits(Type, "Bug", "type", json!("bug"));
        refused(Type, "", "type");
        fits(Labels, "design, BUG, design", "labels", json!(["Design", "Bug"]));
        fits(Labels, "", "labels", json!([]));
        refused(Labels, "Bug, Perf", "Perf");
        fits(Module, "launch", "module", json!("Launch"));
        fits(Module, "", "module", json!(""));
        fits(Due, "2026-03-04", "due", json!("2026-03-04"));
        fits(Start, "", "start", json!(""));
        refused(Due, "soon", "soon");
        refused(Created, "2026-03-04", "Created");

        // What a cell is copied as reads back as the same value.
        let task = TaskItem {
            priority: Priority::High,
            kind: TaskKind::Feature,
            due_date: Some("2026-03-04".into()),
            module_id: Some("Launch".into()),
            label_ids: vec!["Bug".into(), "Design".into()],
            ..task("A")
        };
        for column in [Title, Status, Priority, Type, Labels, Module, Due, Start] {
            assert!(read(column, &text(column, &task, &names)).is_ok(), "{column:?}");
        }
        assert_eq!(text(Labels, &task, &names), "Bug, Design");

        // A copy from a spreadsheet ends in an empty line, which is not a row.
        assert_eq!(block("a\tb\r\nc\td\r\n"), [["a", "b"], ["c", "d"]]);
        assert_eq!(block("one"), [["one"]]);
    }
}
