//! Home: what to do now, across all projects, in one read. The apps' first page shows what this
//! returns and decides nothing itself, so they show the same thing.
//!
//! The store has no time zone: the app says which day it is (`today`, `YYYY-MM-DD`) and when that
//! day began (`today_started`, Unix milliseconds).

use std::collections::HashMap;

use rusqlite::OptionalExtension;
use serde::Serialize;

use crate::db;
use crate::error::CoreError;
use crate::model::{AgentSession, Priority, TaskChange, TaskItem, TaskStatus, validate_date};
use crate::prototype::state_name;
use crate::store::ProjectStore;

/// How many finished tasks Home puts first, how many come next, and how many changes.
const WAITING: usize = 3;
const UP_NEXT: usize = 3;
const RECENT: usize = 8;
const DAY_MILLIS: i64 = 86_400_000;

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct Home {
    /// Tasks an agent finished that wait for the user in review, the newest first. At most three:
    /// all of them are in `today`.
    pub waiting: Vec<HomeWaiting>,
    /// Every task an agent holds: blocked ones first, then the one claimed last.
    pub working: Vec<HomeWorking>,
    /// Late, then due today, then waiting for the user in review.
    pub today: Vec<HomeToday>,
    /// The next three To Do items of all projects, in `next_task`'s order, without those in `today`.
    pub up_next: Vec<TaskItem>,
    /// What changed since yesterday began, newest first, one row a thing. At most eight.
    pub recent: Vec<HomeRecent>,
    /// One per project that isn't archived, in the projects' order.
    pub projects: Vec<HomeProject>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeWaiting {
    pub task: TaskItem,
    /// The agent that moved it to review, and when.
    pub actor: String,
    pub at: i64,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeWorking {
    pub task: TaskItem,
    /// When the agent that holds it claimed it, from its History.
    pub claimed_at: Option<i64>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum HomeReason {
    Late,
    Due,
    /// In the last In Progress lane before Done, of a project that has more than one, and no agent
    /// holds it: it waits for the user.
    Review,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeToday {
    pub reason: HomeReason,
    pub task: TaskItem,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum HomeKind {
    Task,
    Diagram,
    Prototype,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeRecent {
    pub kind: HomeKind,
    pub id: String,
    /// `WEB-12`, `WEB-C1`, `WEB-P3`.
    pub key: String,
    pub project_id: String,
    pub title: String,
    /// What its latest change did, in words: "moved to Testing"; for a design it follows the title:
    /// "is ready for review", "changed".
    pub change: String,
    pub at: i64,
    /// Who did it, as History has it (`claude-code`, `cli`, or empty for the app).
    pub actor: String,
    /// The task itself; nothing for a design.
    pub task: Option<TaskItem>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeProject {
    pub project_id: String,
    /// Not done: backlog, to do, and in progress.
    pub open: i64,
    pub done: i64,
    pub late: i64,
    /// The earliest due date of an open item, late ones included.
    pub next_due: Option<String>,
    /// What `tavlane next` gives for the project: the top To Do item.
    pub up_next: Option<TaskItem>,
}

/// Orders To Do items for "what next": priority (urgent first), then the earliest due date (none
/// last), then board position. The smallest key is the next item.
pub(crate) fn next_key(task: &TaskItem) -> (u8, u8, String, i64, i64) {
    let priority = match task.priority {
        Priority::Urgent => 0,
        Priority::High => 1,
        Priority::Medium => 2,
        Priority::Low => 3,
        _ => 4,
    };
    (
        priority,
        u8::from(task.due_date.is_none()),
        task.due_date.clone().unwrap_or_default(),
        task.sort_order,
        task.created_at,
    )
}

/// A History entry in a few words, for the Recent list.
fn describe(change: &TaskChange) -> String {
    let (old, new) = (change.old_value.as_str(), change.new_value.as_str());
    let set = |what: &str| if new.is_empty() { format!("{what} removed") } else { format!("{what} set to {new}") };
    match change.field.as_str() {
        "created" | "archived" | "restored" => change.field.clone(),
        "status" => format!("moved to {new}"),
        "title" => "renamed".into(),
        "notes" => "notes edited".into(),
        "how to test" => "how to test edited".into(),
        "type" | "priority" | "module" | "cycle" => set(&change.field),
        "due date" if new.is_empty() => "due date removed".into(),
        "due date" => format!("due {new}"),
        "start date" if new.is_empty() => "start date removed".into(),
        "start date" => format!("starts {new}"),
        "labels" => "labels changed".into(),
        "agent" if new.is_empty() => format!("released by {}", old.split(" · ").next().unwrap_or(old)),
        "agent" => new.to_string(),
        "attachment" if new.is_empty() => "image removed".into(),
        "attachment" => "image attached".into(),
        "links" | "outside link" if new.is_empty() => "link removed".into(),
        "links" | "outside link" => "linked".into(),
        "commit ID" if new.is_empty() => "commit unlinked".into(),
        "commit ID" | "commit date" => "commit linked".into(),
        field => format!("{field} changed"),
    }
}

/// The latest change of a prototype, to follow its name.
fn describe_design(field: &str, new: &str) -> String {
    match field {
        "created" => "added".into(),
        "version" => format!("has v{}", new.trim_start_matches('V')),
        _ if new == state_name("review") => "is ready for review".into(),
        _ if new == state_name("approved") => "is approved".into(),
        _ => "is a draft again".into(),
    }
}

/// The agent whose change is the newest in the store.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct LastAgent {
    pub actor: String,
    pub at: i64,
}

impl ProjectStore {
    /// The last agent that changed something, for Settings: not the app and not the plain command.
    pub fn last_agent(&self) -> Result<Option<LastAgent>, CoreError> {
        let connection = self.connection();
        let mut last: Option<LastAgent> = None;
        for table in ["task_change", "entity_change", "canvas_change"] {
            // From the newest entry back: the first one of an agent is the answer.
            let found = connection
                .query_row(
                    &format!("SELECT actor, at FROM {table} WHERE actor NOT IN ('', 'cli') ORDER BY seq DESC LIMIT 1"),
                    [],
                    |row| Ok(LastAgent { actor: row.get(0)?, at: row.get(1)? }),
                )
                .optional()?;
            if let Some(found) = found
                && last.as_ref().is_none_or(|last| found.at > last.at)
            {
                last = Some(found);
            }
        }
        Ok(last)
    }

    /// Home's lists. `today` is the app's date (`YYYY-MM-DD`) and `today_started` the moment that
    /// day began there, in Unix milliseconds.
    // Not exported to Swift yet: the Mac and Linux Home pages follow in their own tickets.
    pub fn home(&self, today: String, today_started: i64) -> Result<Home, CoreError> {
        validate_date(&today)?;
        // ponytail: the day after a clock change this is an hour off; pass yesterday's start from
        // the app if that hour ever matters.
        let since = today_started - DAY_MILLIS;
        let connection = self.connection();
        let mut home = Home::default();
        let mut live: HashMap<String, TaskItem> = HashMap::new();
        let mut keys: HashMap<String, String> = HashMap::new();
        let mut next: Vec<TaskItem> = Vec::new();
        // The agent's last move into the review lane. Not the app's: a task that was approved and
        // taken back by Undo was still finished by the agent.
        let mut finished = connection.prepare_cached(
            "SELECT actor, at FROM task_change WHERE task_id = ?1 AND field = 'status' AND new_value = ?2
             AND actor NOT IN ('', 'cli') ORDER BY seq DESC LIMIT 1",
        )?;

        for project in db::projects(&connection, false)? {
            let doing: Vec<_> = db::lanes(&connection, &project.id)?
                .into_iter()
                .filter(|lane| lane.status == TaskStatus::Doing)
                .collect();
            let review = doing.last().filter(|_| doing.len() > 1);
            let mut numbers = HomeProject {
                project_id: project.id.clone(),
                open: 0,
                done: 0,
                late: 0,
                next_due: None,
                up_next: None,
            };
            for task in db::tasks_in_project(&connection, &project.id)? {
                if task.status == TaskStatus::Done {
                    numbers.done += 1;
                    live.insert(task.id.clone(), task);
                    continue;
                }
                numbers.open += 1;
                if let Some(due) = &task.due_date
                    && numbers.next_due.as_ref().is_none_or(|next| due < next)
                {
                    numbers.next_due = Some(due.clone());
                }
                let held = task.agent_session.holds();
                let waits = review.filter(|lane| !held && lane.id == task.lane_id);
                if let Some(lane) = waits
                    && let Some((actor, at)) =
                        finished.query_row([&task.id, &lane.name], |row| Ok((row.get(0)?, row.get(1)?))).optional()?
                {
                    home.waiting.push(HomeWaiting { task: task.clone(), actor, at });
                }
                // Dates of this shape sort as text.
                let reason = match &task.due_date {
                    Some(due) if *due < today => Some(HomeReason::Late),
                    Some(due) if *due == today => Some(HomeReason::Due),
                    _ if waits.is_some() => Some(HomeReason::Review),
                    _ => None,
                };
                numbers.late += i64::from(reason == Some(HomeReason::Late));
                if held {
                    home.working.push(HomeWorking { task: task.clone(), claimed_at: None });
                }
                if task.status == TaskStatus::Todo {
                    if numbers.up_next.as_ref().is_none_or(|top| next_key(&task) < next_key(top)) {
                        numbers.up_next = Some(task.clone());
                    }
                    if reason.is_none() {
                        next.push(task.clone());
                    }
                }
                if let Some(reason) = reason {
                    home.today.push(HomeToday { reason, task: task.clone() });
                }
                live.insert(task.id.clone(), task);
            }
            keys.insert(project.id, project.key);
            home.projects.push(numbers);
        }

        // Stable sorts: what is equal stays in the projects' order.
        home.today.sort_by_cached_key(|item| {
            let due = if item.reason == HomeReason::Review { None } else { item.task.due_date.clone() };
            (item.reason, due, next_key(&item.task).0)
        });
        next.sort_by_cached_key(next_key);
        next.truncate(UP_NEXT);
        home.up_next = next;

        // The claim is the last entry in which the task went to this agent from nobody or another.
        let mut statement = connection.prepare_cached(
            "SELECT at FROM task_change WHERE task_id = ?1 AND field = 'agent'
             AND substr(new_value, 1, length(?2)) = ?2 AND substr(old_value, 1, length(?2)) <> ?2
             ORDER BY seq DESC LIMIT 1",
        )?;
        for item in &mut home.working {
            let holder = format!("{} · ", item.task.agent);
            item.claimed_at = statement.query_row([&item.task.id, &holder], |row| row.get(0)).optional()?;
        }
        home.working
            .sort_by_key(|item| (item.task.agent_session != AgentSession::Blocked, std::cmp::Reverse(item.claimed_at)));
        home.waiting.sort_by_key(|item| std::cmp::Reverse(item.at));
        home.waiting.truncate(WAITING);

        // The tasks that changed last, from History's (task, time) index alone: the entries' text
        // (whole notes) stays unread. Then what the last change that took effect was, for those few.
        let mut statement = connection.prepare_cached(
            "SELECT task_id FROM task_change WHERE at >= ?1 GROUP BY task_id ORDER BY max(at) DESC, max(seq) DESC",
        )?;
        let mut newest: Vec<&TaskItem> = Vec::new();
        let mut rows = statement.query([since])?;
        while newest.len() < RECENT
            && let Some(row) = rows.next()?
        {
            newest.extend(live.get(&row.get::<_, String>(0)?));
        }
        let mut statement = connection.prepare_cached(
            "SELECT at, field, old_value, new_value, actor FROM task_change
             WHERE task_id = ?1 AND at >= ?2 AND outcome NOT IN ('older', 'refused')
             ORDER BY at DESC, seq DESC LIMIT 1",
        )?;
        for task in newest {
            let change = statement
                .query_row(rusqlite::params![task.id, since], |row| {
                    Ok(TaskChange {
                        task_id: task.id.clone(),
                        at: row.get(0)?,
                        field: row.get(1)?,
                        old_value: row.get(2)?,
                        new_value: row.get(3)?,
                        actor: row.get(4)?,
                        outcome: String::new(),
                        seq: 0,
                    })
                })
                .optional()?;
            if let Some(change) = change {
                home.recent.push(HomeRecent {
                    kind: HomeKind::Task,
                    id: task.id.clone(),
                    key: format!("{}-{}", keys[&task.project_id], task.number),
                    project_id: task.project_id.clone(),
                    title: task.title.clone(),
                    change: describe(&change),
                    at: change.at,
                    actor: change.actor,
                    task: Some(task.clone()),
                });
            }
        }

        // Designs: each prototype's last version or state, and each diagram page's last change.
        for (kind, letter, sql) in [
            (
                HomeKind::Prototype,
                'P',
                "SELECT p.id, p.project_id, p.number, p.name, h.at, h.actor, h.field, h.new_value
                 FROM prototype p JOIN entity_change h ON h.seq = (
                     SELECT max(seq) FROM entity_change WHERE entity = 'prototype' AND entity_id = p.id
                     AND field IN ('created', 'version', 'state'))
                 WHERE p.archived_at IS NULL AND h.at >= ?1",
            ),
            (
                HomeKind::Diagram,
                'C',
                "SELECT c.id, c.project_id, c.number, c.name, h.at, h.actor, h.kind, ''
                 FROM canvas c JOIN canvas_change h ON h.seq = (
                     SELECT max(seq) FROM canvas_change WHERE canvas_id = c.id)
                 WHERE c.archived_at IS NULL AND h.at >= ?1",
            ),
        ] {
            let mut statement = connection.prepare_cached(sql)?;
            let mut rows = statement.query([since])?;
            while let Some(row) = rows.next()? {
                let project_id: String = row.get(1)?;
                let Some(key) = keys.get(&project_id) else { continue };
                let (what, new): (String, String) = (row.get(6)?, row.get(7)?);
                home.recent.push(HomeRecent {
                    kind,
                    id: row.get(0)?,
                    key: format!("{key}-{letter}{}", row.get::<_, i64>(2)?),
                    title: row.get(3)?,
                    change: match kind {
                        HomeKind::Prototype => describe_design(&what, &new),
                        _ if what == "create" => "added".into(),
                        _ => "changed".into(),
                    },
                    at: row.get(4)?,
                    actor: row.get(5)?,
                    project_id,
                    task: None,
                });
            }
        }
        home.recent.sort_by_key(|item| std::cmp::Reverse(item.at));
        home.recent.truncate(RECENT);
        Ok(home)
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use serde_json::{Value, json};

    use super::*;
    use crate::model::Project;
    use crate::store::IN_MEMORY;

    const DAY_STARTED: i64 = 1_800_000_000_000;

    fn store() -> Arc<ProjectStore> {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        project(&store, "Website", "WEB");
        store
    }

    fn project(store: &Arc<ProjectStore>, name: &str, key: &str) -> Project {
        let project = store.create_project(name.into()).unwrap();
        store.update_project(Project { key: key.into(), ..project }).unwrap()
    }

    fn run(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Value {
        crate::agent::call(store, tool, &args).unwrap()
    }

    fn add(store: &Arc<ProjectStore>, title: &str, extra: Value) -> String {
        let mut args = json!({ "project": "WEB", "title": title });
        args.as_object_mut().unwrap().extend(extra.as_object().unwrap().clone());
        run(store, "create_task", args)["id"].as_str().unwrap().to_string()
    }

    /// The Today list as (title, reason) pairs.
    fn today(home: &Home) -> Vec<(&str, HomeReason)> {
        home.today.iter().map(|item| (item.task.title.as_str(), item.reason)).collect()
    }

    #[test]
    fn today_is_late_then_due_then_waiting_for_review() {
        use HomeReason::*;
        let store = store();
        let web = store.projects(false).unwrap().remove(0);
        // One In Progress lane is no review lane; with a second, the last one is.
        add(&store, "Being built", json!({ "status": "doing" }));
        assert!(store.home("2026-12-26".into(), DAY_STARTED).unwrap().today.is_empty());
        store.create_lane(web.id, "Testing".into(), TaskStatus::Doing).unwrap();

        add(&store, "Look at this", json!({ "status": "Testing" }));
        add(&store, "Today", json!({ "due": "2026-12-26" }));
        add(&store, "Today, urgent", json!({ "due": "2026-12-26", "priority": "urgent" }));
        add(&store, "Yesterday", json!({ "due": "2026-12-25" }));
        add(&store, "Late in testing", json!({ "due": "2026-12-20", "status": "Testing" }));
        add(&store, "Tomorrow", json!({ "due": "2026-12-27" }));
        add(&store, "Done", json!({ "due": "2026-12-20", "status": "done" }));
        let archived = add(&store, "Archived", json!({ "due": "2026-12-26" }));
        run(&store, "archive_task", json!({ "id": archived }));
        let held = add(&store, "An agent tests this", json!({ "status": "Testing" }));
        run(&store, "claim_task", json!({ "id": held, "agent": "claude" }));
        run(&store, "update_task", json!({ "id": held, "status": "Testing" }));
        let other = project(&store, "Archived project", "OLD");
        run(&store, "create_task", json!({ "project": "OLD", "title": "elsewhere", "due": "2026-12-26" }));
        store.set_project_archived(other.id, true).unwrap();

        let home = store.home("2026-12-26".into(), DAY_STARTED).unwrap();
        assert_eq!(
            today(&home),
            [
                ("Late in testing", Late),
                ("Yesterday", Late),
                ("Today, urgent", Due),
                ("Today", Due),
                ("Look at this", Review)
            ]
        );
        assert_eq!(serde_json::to_value(&home.today[0]).unwrap()["reason"], "late");
        // What is in Today is not up next too, but it is the project's own next item.
        assert_eq!(home.up_next.iter().map(|task| task.title.as_str()).collect::<Vec<_>>(), ["Tomorrow"]);
        assert_eq!(home.projects[0].up_next.as_ref().unwrap().title, "Today, urgent");
        assert_eq!((home.projects[0].late, home.projects[0].done), (2, 1));

        // Midnight: tomorrow's item is due, today's are late.
        let home = store.home("2026-12-27".into(), DAY_STARTED + DAY_MILLIS).unwrap();
        assert_eq!(today(&home)[4..], [("Tomorrow", Due), ("Look at this", Review)]);
        assert!(store.home("today".into(), 0).is_err());
    }

    #[test]
    fn up_next_is_three_of_all_projects() {
        let store = store();
        project(&store, "Mobile App", "APP");
        project(&store, "Empty", "NIL");
        add(&store, "Low", json!({ "priority": "low" }));
        add(&store, "Urgent later", json!({ "priority": "urgent", "due": "2027-03-01" }));
        add(&store, "Backlog", json!({ "status": "backlog", "priority": "urgent" }));
        run(&store, "create_task", json!({ "project": "APP", "title": "App, high", "priority": "high" }));
        run(
            &store,
            "create_task",
            json!({ "project": "APP", "title": "App, urgent", "priority": "urgent", "due": "2026-12-30" }),
        );
        let home = store.home("2026-12-23".into(), DAY_STARTED).unwrap();
        assert_eq!(
            home.up_next.iter().map(|task| task.title.as_str()).collect::<Vec<_>>(),
            ["App, urgent", "Urgent later", "App, high"]
        );
        // One entry per project; an empty one is all zeros.
        assert_eq!(run(&store, "next_task", json!({ "project": "WEB" }))["title"], "Urgent later");
        assert_eq!(home.projects[0].up_next.as_ref().unwrap().title, "Urgent later");
        assert_eq!((home.projects[0].open, home.projects[0].next_due.as_deref()), (3, Some("2027-03-01")));
        let empty = &home.projects[2];
        assert_eq!((empty.open, empty.done, empty.late, &empty.next_due, &empty.up_next), (0, 0, 0, &None, &None));
    }

    #[test]
    fn working_shows_the_blocked_one_first_and_when_it_was_claimed() {
        let store = store();
        let mut claims = Vec::new();
        for title in ["First", "Second", "Third", "Fourth"] {
            let id = add(&store, title, json!({}));
            let claim = run(&store, "claim_task", json!({ "id": id, "agent": "claude" }))["claim"].clone();
            claims.push((id, claim));
            std::thread::sleep(std::time::Duration::from_millis(3));
        }
        let claimed = store.home("2026-12-23".into(), DAY_STARTED).unwrap();
        assert_eq!(
            claimed.working.iter().map(|item| item.task.title.as_str()).collect::<Vec<_>>(),
            ["Fourth", "Third", "Second", "First"]
        );
        let (id, claim) = &claims[0];
        run(&store, "update_task", json!({ "id": id, "agent_session": "blocked", "agent": "claude", "claim": claim }));
        let home = store.home("2026-12-23".into(), DAY_STARTED).unwrap();
        assert_eq!(
            home.working.iter().map(|item| item.task.title.as_str()).collect::<Vec<_>>(),
            ["First", "Fourth", "Third", "Second"]
        );
        // Blocked is not a new claim: it still counts from the first one.
        assert!(home.working[0].claimed_at.unwrap() < home.working[2].claimed_at.unwrap());
        run(&store, "release_task", json!({ "id": id, "agent": "claude", "claim": claim }));
        assert!(
            store.home("2026-12-23".into(), DAY_STARTED).unwrap().working.iter().all(|item| item.task.title != "First")
        );
    }

    #[test]
    fn what_an_agent_finished_waits_for_the_user() {
        let store = store();
        let web = store.projects(false).unwrap().remove(0);
        store.create_lane(web.id, "Review".into(), TaskStatus::Doing).unwrap();
        let mine = add(&store, "Moved by hand", json!({}));
        store.set_actor("");
        run(&store, "update_task", json!({ "id": mine, "status": "Review" }));
        store.set_actor("codex");
        let mut ids = Vec::new();
        for title in ["One", "Two, late", "Three", "Four"] {
            let id =
                add(&store, title, json!({ "due": if title == "Two, late" { "2026-12-01" } else { "2027-03-01" } }));
            run(&store, "update_task", json!({ "id": id, "status": "Review" }));
            ids.push(id);
            std::thread::sleep(std::time::Duration::from_millis(3));
        }
        let waiting = |store: &ProjectStore| {
            let home = store.home("2026-12-23".into(), DAY_STARTED).unwrap();
            assert!(home.waiting.iter().all(|item| item.actor == "codex" && item.at > 0));
            home.waiting.into_iter().map(|item| item.task.title).collect::<Vec<_>>()
        };
        assert_eq!(waiting(&store), ["Four", "Three", "Two, late"]);
        // Approved in the app, and taken back: it waits again. One an agent took on doesn't.
        store.set_actor("");
        run(&store, "update_task", json!({ "id": ids[3], "status": "done" }));
        assert_eq!(waiting(&store), ["Three", "Two, late", "One"]);
        run(&store, "update_task", json!({ "id": ids[3], "status": "Review" }));
        run(&store, "claim_task", json!({ "id": ids[2], "agent": "claude" }));
        assert_eq!(waiting(&store), ["Four", "Two, late", "One"]);
    }

    #[test]
    fn recent_has_tasks_and_designs_since_yesterday() {
        // A prototype keeps files, so this store is a file.
        let store = ProjectStore::open(crate::attachments::tests::scratch("home-recent").1).unwrap();
        project(&store, "Website", "WEB");
        let low = add(&store, "Low", json!({}));
        let testing = add(&store, "Ship it", json!({}));
        let started = crate::db::now_millis() - 1000;
        let canvas = run(&store, "create_canvas", json!({ "project": "WEB", "name": "Site map" }))["id"].clone();
        let prototype = run(
            &store,
            "create_prototype",
            json!({ "project": "WEB", "name": "About page", "files": [{ "path": "index.html", "text": "<p>Hi" }] }),
        )["id"]
            .clone();
        std::thread::sleep(std::time::Duration::from_millis(3));
        run(&store, "update_task", json!({ "id": low, "append_notes": "More." }));
        std::thread::sleep(std::time::Duration::from_millis(3));
        run(&store, "update_task", json!({ "id": testing, "status": "done" }));
        std::thread::sleep(std::time::Duration::from_millis(3));
        run(&store, "update_prototype", json!({ "id": prototype, "state": "review" }));
        std::thread::sleep(std::time::Duration::from_millis(3));
        run(&store, "update_canvas", json!({ "canvas": canvas, "add_nodes": [{ "type": "text", "text": "Home" }] }));

        let home = store.home("2026-12-23".into(), started).unwrap();
        let rows: Vec<_> =
            home.recent.iter().map(|item| (item.key.as_str(), item.title.as_str(), item.change.as_str())).collect();
        assert_eq!(
            rows,
            [
                ("WEB-C1", "Site map", "changed"),
                ("WEB-P1", "About page", "is ready for review"),
                ("WEB-2", "Ship it", "moved to Done"),
                ("WEB-1", "Low", "notes edited"),
            ]
        );
        assert_eq!(serde_json::to_value(&home.recent[0]).unwrap()["kind"], "diagram");
        assert!(home.recent[0].task.is_none() && home.recent[2].task.is_some());

        // Two days later nothing of it is left; an archived task or design leaves at once.
        assert!(store.home("2026-12-25".into(), started + 3 * DAY_MILLIS).unwrap().recent.is_empty());
        run(&store, "archive_task", json!({ "id": low }));
        run(&store, "archive_canvas", json!({ "canvas": canvas }));
        run(&store, "archive_prototype", json!({ "id": prototype }));
        assert_eq!(store.home("2026-12-23".into(), started).unwrap().recent.len(), 1);
        for index in 0..12 {
            add(&store, &format!("Extra {index}"), json!({}));
        }
        assert_eq!(store.home("2026-12-23".into(), started).unwrap().recent.len(), RECENT);
    }

    #[test]
    fn the_last_agent_is_neither_the_app_nor_the_command() {
        let store = store();
        assert_eq!(store.last_agent().unwrap(), None);
        run(&store, "create_task", json!({ "project": "WEB", "title": "By the command" }));
        store.set_actor("claude-code");
        run(&store, "create_task", json!({ "project": "WEB", "title": "By an agent" }));
        store.set_actor("cli");
        run(&store, "create_task", json!({ "project": "WEB", "title": "By the command again" }));
        assert_eq!(store.last_agent().unwrap().unwrap().actor, "claude-code");
    }

    #[test]
    fn history_entries_read_as_a_few_words() {
        let change = |field: &str, old: &str, new: &str| {
            describe(&TaskChange {
                task_id: String::new(),
                at: 0,
                field: field.into(),
                old_value: old.into(),
                new_value: new.into(),
                actor: String::new(),
                outcome: String::new(),
                seq: 0,
            })
        };
        assert_eq!(change("status", "To Do", "Testing"), "moved to Testing");
        assert_eq!(change("priority", "Low", "High"), "priority set to High");
        assert_eq!(change("module", "Launch", ""), "module removed");
        assert_eq!(change("due date", "", "2026-12-01"), "due 2026-12-01");
        assert_eq!(change("agent", "claude · Working", ""), "released by claude");
        assert_eq!(change("attachment", "", "a.png"), "image attached");
        assert_eq!(change("something new", "", "x"), "something new changed");
        assert_eq!(describe_design("version", "Version 3B"), "has version 3B");
        assert_eq!(describe_design("state", "Approved"), "is approved");
        assert_eq!(describe_design("state", "Draft"), "is a draft again");
    }
}
