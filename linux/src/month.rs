//! What the Calendar shows: the weeks of a month, or one week, the bars on them, and the open tasks
//! without a due date. Days are `gantt`'s day numbers. The same rules as the Windows app's
//! `CalendarPlan.cs`: change them together.

use tavlane_core::{TaskItem, TaskStatus};

use crate::gantt::{civil, day_number, iso, week, weekday};

pub const MONTHS: [&str; 12] = [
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
pub const DAYS: [&str; 7] = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

/// One task on one week: from column `column` for `span` columns, on line `line` (0 is the top one). One
/// that runs over a week's end has a bar in each week; `before` and `after` say that it goes on there.
/// `ranged` is a task with a start before its due date: a bar, also in a week where it has one day.
#[derive(Clone, Debug, PartialEq)]
pub struct Bar {
    /// Its place in the tasks that were planned.
    pub task: usize,
    pub column: i64,
    pub span: i64,
    pub line: usize,
    pub before: bool,
    pub after: bool,
    pub ranged: bool,
}

impl Bar {
    fn on(&self, column: i64) -> bool {
        self.column <= column && column < self.column + self.span
    }
}

/// A row of the calendar: its first day and the bars on its seven days.
#[derive(Clone, Debug, PartialEq)]
pub struct Week {
    pub first: i64,
    pub bars: Vec<Bar>,
}

impl Week {
    /// The row's ISO week; one that starts on a Sunday or a Saturday takes the week of its Thursday.
    pub fn number(&self) -> i64 {
        week(self.first + (3 - weekday(self.first)).rem_euclid(7))
    }

    /// The lines of bars over a day: its own tasks begin under them.
    pub fn bar_lines(&self, column: i64) -> usize {
        self.bars.iter().filter(|bar| bar.ranged && bar.on(column)).map(|bar| bar.line + 1).max().unwrap_or(0)
    }

    /// The tasks that are on one day only, from the top down.
    pub fn singles(&self, column: i64) -> Vec<&Bar> {
        let mut bars: Vec<&Bar> = self.bars.iter().filter(|bar| !bar.ranged && bar.column == column).collect();
        bars.sort_by_key(|bar| bar.line);
        bars
    }

    /// A day's tasks from the top line down.
    pub fn on(&self, column: i64) -> Vec<&Bar> {
        let mut bars: Vec<&Bar> = self.bars.iter().filter(|bar| bar.on(column)).collect();
        bars.sort_by_key(|bar| bar.line);
        bars
    }
}

#[derive(Default)]
pub struct Plan {
    pub weeks: Vec<Week>,
    /// The open tasks without a due date, by their places.
    pub loose: Vec<usize>,
}

/// The first day of the week `day` is in; `first` is 0 for Monday to 6 for Sunday.
pub fn week_start(day: i64, first: i64) -> i64 {
    day - (weekday(day) - first).rem_euclid(7)
}

fn month_start(day: i64) -> i64 {
    day - civil(day).2 + 1
}

/// The first of the month `by` months on.
fn months_on(day: i64, by: i64) -> i64 {
    let (year, month, _) = civil(day);
    let at = year * 12 + month - 1 + by;
    day_number(&format!("{:04}-{:02}-01", at.div_euclid(12), at.rem_euclid(12) + 1)).unwrap_or(day)
}

/// Lays out `tasks` (in board order, already filtered) on the month, or the week, that `anchor` is in. A
/// task shows on its due date; with a start before it, as one bar from the start to the due date.
pub fn plan(tasks: &[&TaskItem], anchor: i64, one_week: bool, first: i64) -> Plan {
    let from = week_start(if one_week { anchor } else { month_start(anchor) }, first);
    let to = if one_week { from + 6 } else { week_start(months_on(anchor, 1) - 1, first) + 6 };
    let mut spans = Vec::new();
    let mut loose = Vec::new();
    for (at, task) in tasks.iter().enumerate() {
        match task.due_date.as_deref().and_then(day_number) {
            Some(due) => {
                let start = task.start_date.as_deref().and_then(day_number).map_or(due, |start| start.min(due));
                spans.push((at, start, due));
            }
            None if task.status != TaskStatus::Done => loose.push(at),
            None => {}
        }
    }
    // Bars come first, the earlier and longer ones on the upper lines; then the tasks of one day, which
    // keep the board's order.
    spans.sort_by_key(|(_, start, end)| (start == end, *start, -end));
    let weeks = (from..=to).step_by(7).map(|first| {
        let mut bars: Vec<Bar> = Vec::new();
        let mut bar_lines = 0;
        for &(task, start, end) in &spans {
            let (left, right) = (start.max(first), end.min(first + 6));
            if left > right {
                continue;
            }
            let (column, span, ranged) = (left - first, right - left + 1, start < end);
            // A task of one day is under every bar of its week, so no day has a bar below a single task.
            let mut line = if ranged { 0 } else { bar_lines };
            while bars.iter().any(|b| b.line == line && b.column < column + span && column < b.column + b.span) {
                line += 1;
            }
            if ranged {
                bar_lines = bar_lines.max(line + 1);
            }
            bars.push(Bar { task, column, span, line, before: start < first, after: end > first + 6, ranged });
        }
        Week { first, bars }
    });
    Plan { weeks: weeks.collect(), loose }
}

/// The start and due date of a task after it is dropped on `day`. Taken by `grabbed`, one of its days, it
/// moves by the days between the two, so a bar keeps its length. One without a due date is due on `day`; a
/// start after that day moves to it, since a start can't be after the due date.
pub fn drop(task: &TaskItem, grabbed: Option<i64>, day: i64) -> (Option<i64>, i64) {
    let start = task.start_date.as_deref().and_then(day_number);
    let Some(due) = task.due_date.as_deref().and_then(day_number) else {
        return (start.map(|start| start.min(day)), day);
    };
    let moved = day - grabbed.unwrap_or(due);
    (start.map(|start| start + moved), due + moved)
}

/// The dates after one end of a bar is dragged to `day`: the start (`first`) or the due date. The other
/// end stays, unless the dragged one passes it: then it comes along.
pub fn resize(from: i64, due: i64, first: bool, day: i64) -> (i64, i64) {
    if first { (day, day.max(due)) } else { (day.min(from), day) }
}

/// The month, or the week, `by` on from the one `anchor` is in.
pub fn step(anchor: i64, one_week: bool, by: i64) -> i64 {
    if one_week { anchor + 7 * by } else { months_on(anchor, by) }
}

/// "Dec 24".
pub fn short(day: i64) -> String {
    let (_, month, day) = civil(day);
    format!("{} {day}", &MONTHS[month as usize - 1][..3])
}

/// "Thursday, December 24".
pub fn long(day: i64) -> String {
    let (_, month, of_month) = civil(day);
    format!("{}, {} {of_month}", DAYS[weekday(day) as usize], MONTHS[month as usize - 1])
}

/// "December 2026" for a month, "Dec 28, 2026 - Jan 3, 2027" for a week.
pub fn title(anchor: i64, one_week: bool, first: i64) -> String {
    let (year, month, _) = civil(anchor);
    if !one_week {
        return format!("{} {year}", MONTHS[month as usize - 1]);
    }
    let start = week_start(anchor, first);
    let (from, to) = (civil(start).0, civil(start + 6).0);
    let begin = if from == to { short(start) } else { format!("{}, {from}", short(start)) };
    format!("{begin} - {}, {to}", short(start + 6))
}

/// A day's number; the first of a month carries the month too: "Dec 1".
pub fn label(day: i64) -> String {
    if civil(day).2 == 1 { short(day) } else { civil(day).2.to_string() }
}

/// What the store takes for a date that may be missing.
pub fn text(day: Option<i64>) -> String {
    day.map_or(String::new(), iso)
}

#[cfg(test)]
mod tests {
    use super::*;
    use tavlane_core::ProjectStore;

    fn d(text: &str) -> i64 {
        day_number(text).unwrap()
    }

    fn tasks(of: &[(&str, Option<&str>, Option<&str>)]) -> Vec<TaskItem> {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let lane = store.lanes(project.id).unwrap().remove(0);
        let one = |(title, start, due): &(&str, Option<&str>, Option<&str>)| {
            let mut task = store.create_task(lane.id.clone(), (*title).into(), false).unwrap();
            task.start_date = start.map(str::to_string);
            task.due_date = due.map(str::to_string);
            task
        };
        of.iter().map(one).collect()
    }

    fn weeks(day: &str, one_week: bool, first: i64) -> Vec<Week> {
        plan(&[], d(day), one_week, first).weeks
    }

    #[test]
    fn a_month_is_whole_weeks_from_the_first_weekday() {
        let ends = |weeks: Vec<Week>| (iso(weeks[0].first), iso(weeks[weeks.len() - 1].first + 6), weeks.len());
        let is = |from: &str, to: &str, rows| (from.to_string(), to.to_string(), rows);
        assert_eq!(ends(weeks("2026-12-23", false, 0)), is("2026-11-30", "2027-01-03", 5));
        assert_eq!(ends(weeks("2026-11-10", false, 0)), is("2026-10-26", "2026-12-06", 6));
        assert_eq!(ends(weeks("2026-02-14", false, 6)), is("2026-02-01", "2026-02-28", 4));
        assert_eq!(ends(weeks("2027-02-10", false, 0)), is("2027-02-01", "2027-02-28", 4));
        assert_eq!(ends(weeks("2026-12-23", true, 0)), is("2026-12-21", "2026-12-27", 1));
        let numbers = |day, first| weeks(day, false, first).iter().map(Week::number).collect::<Vec<_>>();
        for first in [0, 5, 6] {
            assert_eq!(numbers("2026-12-23", first), [49, 50, 51, 52, 53]);
        }
        assert_eq!(numbers("2027-01-10", 0), [53, 1, 2, 3, 4]);
        assert_eq!(numbers("2025-12-10", 0), [49, 50, 51, 52, 1]);
    }

    #[test]
    fn tasks_sit_on_their_due_date_and_span_from_their_start() {
        let mut tasks = tasks(&[
            ("due", None, Some("2026-12-31")),
            ("span", Some("2026-12-24"), Some("2026-12-29")),
            ("none", None, None),
            ("start only", Some("2026-12-10"), None),
            ("finished", None, None),
            ("backwards", Some("2026-12-20"), Some("2026-12-15")),
            ("other month", None, Some("2026-10-01")),
        ]);
        tasks[4].status = TaskStatus::Done;
        let plan = plan(&tasks.iter().collect::<Vec<_>>(), d("2026-12-01"), false, 0);
        assert_eq!(plan.loose, [2, 3]);
        let bars = plan.weeks.iter().enumerate().flat_map(|(week, w)| {
            w.bars.iter().map(move |b| (tasks_title(b.task), week, b.column, b.span, b.before, b.after))
        });
        fn tasks_title(at: usize) -> &'static str {
            ["due", "span", "", "", "", "backwards"][at]
        }
        assert_eq!(
            bars.collect::<Vec<_>>(),
            [
                ("backwards", 2, 1, 1, false, false),
                ("span", 3, 3, 4, false, true),
                ("span", 4, 0, 2, true, false),
                ("due", 4, 3, 1, false, false),
            ]
        );
    }

    #[test]
    fn bars_come_first_and_a_days_own_tasks_are_under_them() {
        let tasks = tasks(&[
            ("single", None, Some("2026-12-24")),
            ("early", Some("2026-12-21"), Some("2026-12-22")),
            ("over", Some("2026-12-22"), Some("2026-12-25")),
            ("alone", None, Some("2026-12-27")),
        ]);
        let plan = plan(&tasks.iter().collect::<Vec<_>>(), d("2026-12-23"), true, 0);
        let week = &plan.weeks[0];
        let lines: Vec<_> = week.bars.iter().map(|bar| (bar.task, bar.line, bar.ranged)).collect();
        assert_eq!(lines, [(1, 0, true), (2, 1, true), (0, 2, false), (3, 2, false)]);
        let on = |bars: Vec<&Bar>| bars.iter().map(|bar| bar.task).collect::<Vec<_>>();
        assert_eq!((on(week.on(3)), on(week.singles(3)), on(week.singles(1))), (vec![2, 0], vec![0], vec![]));
        assert_eq!((week.bar_lines(3), week.bar_lines(6)), (2, 0));
    }

    #[test]
    fn a_drop_moves_the_due_date_and_keeps_a_bars_length() {
        let tasks = tasks(&[
            ("due", None, Some("2026-12-20")),
            ("bar", Some("2026-12-20"), Some("2026-12-26")),
            ("none", None, None),
            ("start", Some("2026-12-28"), None),
        ]);
        let moved = |at: usize, grabbed: Option<&str>, day| {
            let (start, due) = drop(&tasks[at], grabbed.map(d), d(day));
            (text(start), iso(due))
        };
        let is = |start: &str, due: &str| (start.to_string(), due.to_string());
        assert_eq!(moved(0, Some("2026-12-20"), "2026-12-25"), is("", "2026-12-25"));
        assert_eq!(moved(1, Some("2026-12-22"), "2026-12-25"), is("2026-12-23", "2026-12-29"));
        assert_eq!(moved(1, None, "2027-01-03"), is("2026-12-28", "2027-01-03"));
        assert_eq!(moved(2, None, "2026-12-25"), is("", "2026-12-25"));
        assert_eq!(moved(3, None, "2026-12-25"), is("2026-12-25", "2026-12-25"));
        assert_eq!((resize(20, 26, true, 22), resize(20, 26, false, 30)), ((22, 26), (20, 30)));
        assert_eq!((resize(20, 26, true, 28), resize(20, 26, false, 18)), ((28, 28), (18, 18)));
    }

    #[test]
    fn steps_titles_and_labels() {
        assert_eq!(iso(step(d("2026-12-31"), false, 1)), "2027-01-01");
        assert_eq!(iso(step(d("2026-03-31"), false, -1)), "2026-02-01");
        assert_eq!(iso(step(d("2026-12-23"), true, 1)), "2026-12-30");
        assert_eq!(title(d("2026-12-23"), false, 0), "December 2026");
        assert_eq!(title(d("2026-12-30"), true, 0), "Dec 28, 2026 - Jan 3, 2027");
        assert_eq!(title(d("2026-12-23"), true, 0), "Dec 21 - Dec 27, 2026");
        assert_eq!((label(d("2026-12-01")), label(d("2026-11-30"))), ("Dec 1".into(), "30".into()));
        assert_eq!(long(d("2026-12-24")), "Thursday, December 24");
        assert_eq!(iso(week_start(d("2026-12-23"), 6)), "2026-12-20");
    }
}
