//! What the Timeline shows: the days it spans, a bar per dated task by module, and the open tasks
//! without a date. Days are counted from 1970-01-01, so the plan needs no clock or calendar library;
//! `timeline.rs` only draws it. The same rules as the Windows app's `Gantt.cs`: change them together.

use tavlane_core::{Module, TaskItem, TaskStatus};

/// One work item on the timeline, from its first to its last day, both included.
pub struct Bar<'a> {
    pub task: &'a TaskItem,
    pub start: i64,
    pub end: i64,
}

/// A module's dated tasks, the first to start on top; `module` is `None` for the tasks without one.
/// `done` of `total` counts all of its tasks, also the ones without a date.
pub struct Group<'a> {
    pub module: Option<&'a Module>,
    pub bars: Vec<Bar<'a>>,
    pub done: usize,
    pub total: usize,
}

pub struct Chart<'a> {
    /// The first and the last day of the timeline.
    pub from: i64,
    pub to: i64,
    pub groups: Vec<Group<'a>>,
    pub unscheduled: Vec<&'a TaskItem>,
}

/// `2026-12-24`, as the store keeps a day.
pub fn iso(day: i64) -> String {
    let (year, month, day) = civil(day);
    format!("{year:04}-{month:02}-{day:02}")
}

/// The first and the last day of a dated task: a start after the due date counts as the due date, since
/// edits from another device arrive one field at a time.
pub fn span(task: &TaskItem) -> Option<(i64, i64)> {
    let start = task.start_date.as_deref().and_then(day_number);
    let due = task.due_date.as_deref().and_then(day_number);
    let end = due.or(start)?;
    Some((start.unwrap_or(end).min(end), end))
}

/// The ISO week a day is in: the week of its Thursday, counted in that Thursday's year.
pub fn week(day: i64) -> i64 {
    let thursday = day - weekday(day) + 3;
    let first = day_number(&format!("{:04}-01-01", civil(thursday).0)).unwrap_or(thursday);
    (thursday - first) / 7 + 1
}

/// "1 day", "7 days", counting both ends.
pub fn duration(start: i64, end: i64) -> String {
    match end - start + 1 {
        1 => "1 day".into(),
        days => format!("{days} days"),
    }
}

/// The day number of a `YYYY-MM-DD` date; `None` for anything else, a day like June 31 included.
pub fn day_number(text: &str) -> Option<i64> {
    let mut parts = text.split('-').map(|part| part.parse::<i64>().ok());
    let (year, month, day) = (parts.next()??, parts.next()??, parts.next()??);
    if parts.next().is_some() || !(1..=12).contains(&month) {
        return None;
    }
    // Years start in March here, so a leap day is the last day of its year.
    let y = if month <= 2 { year - 1 } else { year };
    let in_era = y.rem_euclid(400);
    let in_year = (153 * ((month + 9) % 12) + 2) / 5 + day - 1;
    let number = y.div_euclid(400) * 146_097 + in_era * 365 + in_era / 4 - in_era / 100 + in_year - 719_468;
    (civil(number) == (year, month, day)).then_some(number)
}

/// The year, month (1 to 12), and day of the month of a day number.
pub fn civil(day: i64) -> (i64, i64, i64) {
    let z = day + 719_468;
    let in_era = z.rem_euclid(146_097);
    let year_in_era = (in_era - in_era / 1460 + in_era / 36_524 - in_era / 146_096) / 365;
    let in_year = in_era - (365 * year_in_era + year_in_era / 4 - year_in_era / 100);
    let shifted = (5 * in_year + 2) / 153;
    let month = if shifted < 10 { shifted + 3 } else { shifted - 9 };
    let year = year_in_era + z.div_euclid(146_097) * 400 + i64::from(month <= 2);
    (year, month, in_year - (153 * shifted + 2) / 5 + 1)
}

/// 0 for Monday to 6 for Sunday.
pub fn weekday(day: i64) -> i64 {
    (day + 3).rem_euclid(7)
}

/// Lays out `tasks` (in board order, already filtered) on a timeline. A bar runs from the start date to
/// the due date; a task with one of the two is a one-day mark on it; one with neither is unscheduled, and
/// left out once it is done. The timeline starts on a Monday at least a week before the first bar and four
/// weeks before today, so today can stand in from its left edge at any scale, and ends three weeks after
/// the last.
pub fn plan<'a>(tasks: &[&'a TaskItem], modules: &'a [Module], today: i64) -> Chart<'a> {
    let group = |module| Group { module, bars: Vec::new(), done: 0, total: 0 };
    let mut groups: Vec<Group> = modules.iter().map(Some).chain([None]).map(group).collect();
    let mut unscheduled = Vec::new();
    let (mut first, mut last) = (today - 21, today);
    for &task in tasks {
        let at = modules.iter().position(|m| Some(&m.id) == task.module_id.as_ref()).unwrap_or(modules.len());
        let done = task.status == TaskStatus::Done;
        groups[at].total += 1;
        groups[at].done += usize::from(done);
        match span(task) {
            Some((start, end)) => {
                (first, last) = (first.min(start), last.max(end));
                groups[at].bars.push(Bar { task, start, end });
            }
            None if !done => unscheduled.push(task),
            None => {}
        }
    }
    groups.retain(|group| !group.bars.is_empty());
    groups.iter_mut().for_each(|group| group.bars.sort_by_key(|bar| bar.start));
    let from = first - 7;
    Chart { from: from - weekday(from), to: last + 21, groups, unscheduled }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tavlane_core::ProjectStore;

    #[test]
    fn days_convert_both_ways() {
        assert_eq!(day_number("1970-01-01"), Some(0));
        assert_eq!(day_number("2000-03-01"), Some(11_017));
        assert_eq!(day_number("2026-12-23"), Some(20_810));
        assert_eq!(civil(20_810), (2026, 12, 23));
        // 1970-01-01 was a Thursday, 2026-12-21 a Monday.
        assert_eq!(weekday(0), 3);
        assert_eq!(weekday(20_808), 0);
        for text in ["1969-12-31", "2024-02-29", "2100-02-28", "2026-01-01"] {
            let (y, m, d) = civil(day_number(text).unwrap());
            assert_eq!(format!("{y:04}-{m:02}-{d:02}"), text);
        }
        assert_eq!(day_number("2024-02-29").unwrap() + 1, day_number("2024-03-01").unwrap());
        for text in ["", "soon", "2026-13-01", "2026-06-31", "2025-02-29", "2026-12", "2026-12-01-02"] {
            assert_eq!(day_number(text), None, "{text}");
        }
    }

    #[test]
    fn bars_groups_and_the_span() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let lane = store.lanes(project.id.clone()).unwrap().remove(0);
        let launch = store.create_module(project.id.clone(), "Launch".into(), String::new()).unwrap();
        let empty = store.create_module(project.id.clone(), "Empty".into(), String::new()).unwrap();
        let add = |title: &str, start: Option<&str>, due: Option<&str>, module: Option<&Module>| {
            let mut task = store.create_task(lane.id.clone(), title.into(), false).unwrap();
            task.start_date = start.map(str::to_string);
            task.due_date = due.map(str::to_string);
            task.module_id = module.map(|m| m.id.clone());
            task
        };
        let tasks = [
            add("both", Some("2026-12-10"), Some("2026-12-18"), Some(&launch)),
            add("due only", None, Some("2026-12-30"), None),
            add("start only", Some("2026-12-02"), None, Some(&launch)),
            add("neither", None, None, Some(&launch)),
            add("start after due", Some("2026-12-20"), Some("2026-12-15"), None),
            add("not a date", Some("soon"), None, None),
        ];
        let modules = [launch, empty];
        let today = day_number("2026-12-23").unwrap();
        let chart = plan(&tasks.iter().collect::<Vec<_>>(), &modules, today);

        let day = |text: &str| day_number(text).unwrap();
        // Module, title, first day, last day: the modules in their order, then the items without one.
        let mut rows = Vec::new();
        for group in &chart.groups {
            for bar in &group.bars {
                rows.push((group.module.map(|m| m.name.as_str()), bar.task.title.as_str(), bar.start, bar.end));
            }
        }
        assert_eq!(
            rows,
            [
                (Some("Launch"), "start only", day("2026-12-02"), day("2026-12-02")),
                (Some("Launch"), "both", day("2026-12-10"), day("2026-12-18")),
                (None, "start after due", day("2026-12-15"), day("2026-12-15")),
                (None, "due only", day("2026-12-30"), day("2026-12-30")),
            ]
        );
        assert_eq!(chart.groups.len(), 2);
        let unscheduled: Vec<&str> = chart.unscheduled.iter().map(|task| task.title.as_str()).collect();
        assert_eq!(unscheduled, ["neither", "not a date"]);
        assert_eq!((chart.groups[0].done, chart.groups[0].total, chart.groups[1].total), (0, 3, 3));
        // Four weeks before today is November 25, as is a week before the first bar: back to Monday the 23rd.
        assert_eq!(chart.from, day("2026-11-23"));
        assert_eq!(weekday(chart.from), 0);
        assert_eq!(chart.to, day("2027-01-20"));

        // Without bars the timeline is around today.
        let none = plan(&[], &modules, today);
        assert!(none.groups.is_empty() && none.unscheduled.is_empty());
        assert_eq!((none.from, none.to), (day("2026-11-23"), day("2027-01-13")));
    }

    #[test]
    fn weeks_are_iso_weeks() {
        let of = |text: &str| week(day_number(text).unwrap());
        assert_eq!([of("2026-12-23"), of("2026-12-31"), of("2027-01-03"), of("2027-01-04")], [52, 53, 53, 1]);
        assert_eq!([of("2025-12-28"), of("2025-12-29")], [52, 1]);
        assert_eq!((duration(5, 5), duration(5, 11)), ("1 day".to_string(), "7 days".to_string()));
        assert_eq!(iso(day_number("2027-03-28").unwrap() + 4), "2027-04-01");
    }
}
