//! What a project's settings page asks beside the plain edits in `store.rs`: which agents worked in
//! the project, and taking a label, a module, or a lane away so that it can come back with its tasks.

use rusqlite::params;
use serde::{Deserialize, Serialize};
use serde_json::json;

use crate::db;
use crate::error::CoreError;
use crate::model::{Lane, Module, PinKind, TaskItem, TaskLabel, TaskStatus};
use crate::provider::matches;
use crate::store::{ProjectStore, end_claim_if_finished, record_raw};

/// An agent that changed something in a project.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ProjectAgent {
    pub actor: String,
    /// How many tasks it changed.
    pub tasks: i64,
    /// Of them: done with its last move, held now, and moved into review by it and held by nobody.
    pub finished: i64,
    pub working: i64,
    pub waiting: i64,
    /// Its last change, Unix milliseconds.
    pub at: i64,
}

/// A label that was deleted, with the tasks that had it, archived ones too.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct RemovedLabel {
    pub label: TaskLabel,
    pub task_ids: Vec<String>,
}

/// A module that was deleted, with the tasks that were in it, archived ones too.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct RemovedModule {
    pub module: Module,
    pub task_ids: Vec<String>,
    pub pinned: bool,
}

/// A lane that was deleted, with its tasks in their order and the lane they went to.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct RemovedLane {
    pub lane: Lane,
    /// Its place among the project's lanes, the backlog counted.
    pub index: u32,
    pub task_ids: Vec<String>,
    pub moved_to: String,
}

/// Puts tasks after the ones a lane has, with that lane's status, each with its History entry.
fn move_all(
    connection: &rusqlite::Connection,
    ids: &[String],
    from: &Lane,
    to: &Lane,
    actor: &str,
) -> Result<(), CoreError> {
    let order: Vec<String> = db::task_ids_in_lane(connection, &to.id)?.into_iter().chain(ids.iter().cloned()).collect();
    for id in ids {
        let moved = TaskItem { lane_id: to.id.clone(), ..db::task(connection, id)? }.with_status(to.status);
        db::upsert_task(connection, &moved)?;
        let (old, new) = ((from.name.as_str(), json!(from.id)), (to.name.as_str(), json!(to.id)));
        record_raw(connection, id, "status", old, new, actor)?;
        end_claim_if_finished(connection, &moved, actor)?;
    }
    db::set_task_order(connection, &order)
}

/// Refuses a name another label of the project has, whatever the case.
pub(crate) fn check_label_name(
    connection: &rusqlite::Connection,
    project_id: &str,
    label_id: &str,
    name: &str,
) -> Result<(), CoreError> {
    let name = name.trim().to_lowercase();
    match db::labels(connection, project_id)?
        .into_iter()
        .find(|label| label.id != label_id && label.name.to_lowercase() == name)
    {
        Some(label) => Err(CoreError::invalid(format!("This project already has a label named {}.", label.name))),
        None => Ok(()),
    }
}

impl ProjectStore {
    /// The agents of the project's History, the last one to work in it first: not the app and not
    /// the plain command.
    pub fn project_agents(&self, project_id: String) -> Result<Vec<ProjectAgent>, CoreError> {
        let connection = self.connection();
        let mut statement = connection.prepare(
            "SELECT actor, COUNT(DISTINCT task_id), MAX(at) FROM (
                 SELECT c.actor AS actor, c.task_id AS task_id, c.at AS at
                 FROM task_change c JOIN task t ON t.id = c.task_id WHERE t.project_id = ?1
                 UNION ALL
                 SELECT actor, NULL, at FROM entity_change WHERE project_id = ?1
             ) WHERE actor NOT IN ('', 'cli') GROUP BY actor ORDER BY MAX(at) DESC, actor",
        )?;
        let mut agents = statement
            .query_map([&project_id], |row| {
                Ok(ProjectAgent {
                    actor: row.get(0)?,
                    tasks: row.get(1)?,
                    finished: 0,
                    working: 0,
                    waiting: 0,
                    at: row.get(2)?,
                })
            })?
            .collect::<Result<Vec<_>, _>>()?;
        // As on Home: the last of several In Progress lanes is where work waits for the user.
        let doing: Vec<_> =
            db::lanes(&connection, &project_id)?.into_iter().filter(|lane| lane.status == TaskStatus::Doing).collect();
        let review = doing.last().filter(|_| doing.len() > 1).map(|lane| lane.id.clone()).unwrap_or_default();
        let mut tasks = connection.prepare(
            "SELECT completed_by, agent, (SELECT MAX(at) FROM task_change c WHERE c.task_id = task.id), status = 'done',
                    archived_at IS NULL AND agent_session IN ('working', 'blocked'), archived_at IS NULL AND lane_id = ?2
             FROM task WHERE project_id = ?1",
        )?;
        let mut rows = tasks.query([&project_id, &review])?;
        while let Some(row) = rows.next()? {
            let (mover, holder): (String, String) = (row.get(0)?, row.get(1)?);
            let (done, held, reviewed): (bool, bool, bool) = (row.get(3)?, row.get(4)?, row.get(5)?);
            if held {
                // An agent claims by the name it gives, which may not be the one its changes have:
                // the last one of the same provider, or itself where it changed nothing yet.
                let place = agents
                    .iter()
                    .position(|agent| agent.actor == holder)
                    .or_else(|| agents.iter().position(|agent| matches(&agent.actor, &holder)));
                let at = row.get::<_, Option<i64>>(2)?.unwrap_or_default();
                match place {
                    Some(place) => {
                        agents[place].working += 1;
                        agents[place].at = agents[place].at.max(at);
                    }
                    None => {
                        agents.push(ProjectAgent { actor: holder, tasks: 1, finished: 0, working: 1, waiting: 0, at })
                    }
                }
            } else if let Some(agent) = agents.iter_mut().find(|agent| agent.actor == mover) {
                agent.finished += i64::from(done);
                agent.waiting += i64::from(reviewed);
            }
        }
        agents.sort_by_key(|agent| std::cmp::Reverse(agent.at));
        Ok(agents)
    }

    /// Deletes a label and answers with what `restore_label` needs to bring it back.
    pub fn remove_label(&self, id: String) -> Result<RemovedLabel, CoreError> {
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let label = db::label(&transaction, &id)?;
        let task_ids = transaction
            .prepare("SELECT task_id FROM task_label WHERE label_id = ?1")?
            .query_map([&id], |row| row.get(0))?
            .collect::<Result<Vec<String>, _>>()?;
        db::delete_row(&transaction, "label", &id)?;
        transaction.commit()?;
        Ok(RemovedLabel { label, task_ids })
    }

    /// Brings a removed label back, on the tasks that had it and are still in its project. Whole or not at all.
    pub fn restore_label(&self, removed: RemovedLabel) -> Result<(), CoreError> {
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let RemovedLabel { label, task_ids } = removed;
        db::project(&transaction, &label.project_id)?;
        check_label_name(&transaction, &label.project_id, &label.id, &label.name)?;
        db::upsert_label(&transaction, &label)?;
        for task_id in task_ids {
            let here: bool = transaction.query_row(
                "SELECT EXISTS (SELECT 1 FROM task WHERE id = ?1 AND project_id = ?2)",
                params![task_id, label.project_id],
                |row| row.get(0),
            )?;
            if !here {
                continue;
            }
            let mut ids = db::task(&transaction, &task_id)?.label_ids;
            if !ids.contains(&label.id) {
                ids.push(label.id.clone());
                crate::store::set_task_labels_in_tx(&transaction, &task_id, &ids, &self.current_actor())?;
            }
        }
        transaction.commit()?;
        Ok(())
    }

    /// Deletes a module; its tasks stay, in none. Answers with what `restore_module` needs.
    pub fn remove_module(&self, id: String) -> Result<RemovedModule, CoreError> {
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let module = db::module(&transaction, &id)?;
        let task_ids = transaction
            .prepare("SELECT id FROM task WHERE module_id = ?1")?
            .query_map([&id], |row| row.get(0))?
            .collect::<Result<Vec<String>, _>>()?;
        let pinned = db::pin_for_item(&transaction, PinKind::Module, &id)?.is_some();
        db::delete_row(&transaction, "module", &id)?;
        transaction.commit()?;
        Ok(RemovedModule { module, task_ids, pinned })
    }

    /// Brings a removed module back at its place, with its pin and the tasks that are in no module since.
    pub fn restore_module(&self, removed: RemovedModule) -> Result<(), CoreError> {
        let RemovedModule { module, task_ids, pinned } = removed;
        {
            let mut connection = self.connection();
            let transaction = db::write(&mut connection)?;
            db::project(&transaction, &module.project_id)?;
            db::upsert_module(&transaction, &module)?;
            for id in task_ids {
                // Gone for good, or in another module or project by now: left as it is.
                let Ok(task) = db::task(&transaction, &id) else { continue };
                if task.project_id == module.project_id && task.module_id.is_none() {
                    db::upsert_task(&transaction, &TaskItem { module_id: Some(module.id.clone()), ..task })?;
                }
            }
            transaction.commit()?;
        }
        if pinned {
            self.pin_item(PinKind::Module, module.id)?;
        }
        Ok(())
    }

    /// Deletes a board lane after moving its tasks to the end of `move_tasks_to`. Answers with what
    /// `restore_lane` needs.
    pub fn remove_lane(&self, id: String, move_tasks_to: String) -> Result<RemovedLane, CoreError> {
        let mut connection = self.connection();
        // Read the lanes and their tasks inside the transaction, so a task an agent moves into this
        // lane meanwhile moves out with the rest instead of going with the lane.
        let transaction = db::write(&mut connection)?;
        let lane = db::lane(&transaction, &id)?;
        if lane.status == TaskStatus::Backlog {
            return Err(CoreError::invalid("The backlog can't be deleted."));
        }
        let target = db::lane(&transaction, &move_tasks_to)?;
        if target.id == lane.id || target.project_id != lane.project_id {
            return Err(CoreError::invalid("Choose another lane in the same project for its tasks."));
        }
        let index = db::lanes(&transaction, &lane.project_id)?.iter().position(|other| other.id == id).unwrap_or(0);
        let task_ids = db::task_ids_in_lane(&transaction, &lane.id)?;
        move_all(&transaction, &task_ids, &lane, &target, &self.current_actor())?;
        db::delete_row(&transaction, "lane", &lane.id)?;
        transaction.commit()?;
        Ok(RemovedLane { lane, index: index as u32, task_ids, moved_to: target.id })
    }

    /// Brings a removed lane back at its place, with the tasks that are still where they were moved to.
    pub fn restore_lane(&self, removed: RemovedLane) -> Result<(), CoreError> {
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let RemovedLane { lane, index, task_ids, moved_to } = removed;
        db::project(&transaction, &lane.project_id)?;
        let mut order: Vec<String> =
            db::lanes(&transaction, &lane.project_id)?.into_iter().map(|other| other.id).collect();
        order.insert((index as usize).min(order.len()), lane.id.clone());
        db::upsert_lane(&transaction, &lane)?;
        db::set_lane_order(&transaction, &order)?;
        // The lane they went to may be gone too by now, and its tasks with it to a third one: those stay there.
        if let Ok(from) = db::lane(&transaction, &moved_to) {
            let there = db::task_ids_in_lane(&transaction, &from.id)?;
            let back: Vec<String> = task_ids.into_iter().filter(|id| there.contains(id)).collect();
            move_all(&transaction, &back, &from, &lane, &self.current_actor())?;
        }
        transaction.commit()?;
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use super::*;
    use crate::model::{Project, TaskItem};
    use crate::store::IN_MEMORY;

    fn store() -> (Arc<ProjectStore>, Project) {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        (store, project)
    }

    fn task(store: &ProjectStore, project: &Project, title: &str) -> TaskItem {
        let lane = store.lanes(project.id.clone()).unwrap().remove(0);
        store.create_task(lane.id, title.into(), false).unwrap()
    }

    #[test]
    fn a_removed_label_comes_back_on_the_tasks_that_had_it() {
        let (store, project) = store();
        let bug = store.create_label(project.id.clone(), "Bug".into(), "red".into()).unwrap();
        let ui = store.create_label(project.id.clone(), "UI".into(), "blue".into()).unwrap();
        let (first, second, gone) =
            (task(&store, &project, "First"), task(&store, &project, "Second"), task(&store, &project, "Gone"));
        for id in [&first.id, &gone.id] {
            store.set_task_labels(id.clone(), vec![bug.id.clone(), ui.id.clone()]).unwrap();
        }
        let removed = store.remove_label(bug.id.clone()).unwrap();
        assert_eq!(removed.task_ids.len(), 2);
        store.delete_task(gone.id).unwrap();
        store.restore_label(removed).unwrap();
        let labels = |id: &str| {
            store.tasks(project.id.clone()).unwrap().into_iter().find(|task| task.id == id).unwrap().label_ids
        };
        assert_eq!(labels(&first.id).len(), 2);
        assert!(labels(&first.id).contains(&bug.id));
        assert!(labels(&second.id).is_empty());
    }

    #[test]
    fn a_removed_module_comes_back_with_its_tasks_and_its_pin() {
        let (store, project) = store();
        let launch = store.create_module(project.id.clone(), "Launch".into(), "Go live".into()).unwrap();
        let blog = store.create_module(project.id.clone(), "Blog".into(), String::new()).unwrap();
        store.pin_item(PinKind::Module, launch.id.clone()).unwrap();
        let [first, archived, moved] = ["First", "Archived", "Moved"].map(|title| {
            let made = task(&store, &project, title);
            store.update_task(TaskItem { module_id: Some(launch.id.clone()), ..made }).unwrap()
        });
        store.archive_task(archived.id.clone()).unwrap();
        let removed = store.remove_module(launch.id.clone()).unwrap();
        assert_eq!((removed.task_ids.len(), removed.pinned), (3, true));
        let module = |id: &str| store.task(id.into()).unwrap().unwrap().module_id;
        assert_eq!(module(&first.id), None);
        // A task that got another module meanwhile keeps that one.
        let now = store.task(moved.id.clone()).unwrap().unwrap();
        store.update_task(TaskItem { module_id: Some(blog.id.clone()), ..now }).unwrap();
        store.restore_module(removed).unwrap();
        assert_eq!(module(&first.id), Some(launch.id.clone()));
        assert_eq!(module(&archived.id), Some(launch.id.clone()));
        assert_eq!(module(&moved.id), Some(blog.id));
        assert_eq!(store.modules(project.id.clone()).unwrap()[0], launch);
        assert_eq!(store.pins(project.id).unwrap().len(), 1);
    }

    #[test]
    fn a_removed_lane_comes_back_at_its_place_with_its_tasks() {
        let (store, project) = store();
        let lanes = store.lanes(project.id.clone()).unwrap();
        let (todo, doing) = (lanes[1].clone(), lanes[2].clone());
        let [one, two, stays] =
            ["One", "Two", "Stays"].map(|title| store.create_task(doing.id.clone(), title.into(), false).unwrap());
        let removed = store.remove_lane(doing.id.clone(), todo.id.clone()).unwrap();
        assert_eq!(removed.task_ids, [one.id.clone(), two.id.clone(), stays.id.clone()]);
        // One the user moved on since is left where it is.
        store.move_task(stays.id.clone(), lanes[0].id.clone(), 0).unwrap();
        store.restore_lane(removed).unwrap();
        assert_eq!(store.lanes(project.id.clone()).unwrap(), lanes);
        let tasks = store.tasks(project.id).unwrap();
        let in_lane =
            |id: &str| tasks.iter().filter(|task| task.lane_id == id).map(|task| task.id.clone()).collect::<Vec<_>>();
        assert_eq!(in_lane(&doing.id), [one.id, two.id]);
        assert_eq!(in_lane(&lanes[0].id), [stays.id]);
        assert!(tasks.iter().filter(|task| task.lane_id == doing.id).all(|task| task.status == doing.status));
    }

    #[test]
    fn two_labels_cannot_have_the_same_name() {
        let (store, project) = store();
        let bug = store.create_label(project.id.clone(), "Bug".into(), "red".into()).unwrap();
        let ui = store.create_label(project.id.clone(), "UI".into(), "blue".into()).unwrap();
        assert!(store.create_label(project.id.clone(), " bug ".into(), "red".into()).is_err());
        assert!(store.update_label(TaskLabel { name: "BUG".into(), ..ui.clone() }).is_err());
        // Its own name in another case, and another colour, are fine.
        store.update_label(TaskLabel { name: "BUG".into(), color: "pink".into(), ..bug }).unwrap();
        // Another project has its own names.
        let book = store.create_project("Book".into()).unwrap();
        store.create_label(book.id, "Bug".into(), "red".into()).unwrap();
    }

    #[test]
    fn a_projects_agents_come_from_its_history() {
        let (store, project) = store();
        let book = store.create_project("Book".into()).unwrap();
        task(&store, &project, "By the app");
        store.set_actor("claude-code");
        task(&store, &project, "One");
        task(&store, &project, "Two");
        store.set_actor("codex");
        task(&store, &book, "Elsewhere");
        let agents = store.project_agents(project.id).unwrap();
        assert_eq!(agents.len(), 1);
        assert_eq!((agents[0].actor.as_str(), agents[0].tasks), ("claude-code", 2));
        assert_eq!((agents[0].finished, agents[0].working, agents[0].waiting), (0, 0, 0));
    }

    #[test]
    fn an_agent_has_what_it_finished_holds_and_left_for_review() {
        let (store, project) = store();
        let review = store.create_lane(project.id.clone(), "Review".into(), TaskStatus::Doing).unwrap();
        let done =
            store.lanes(project.id.clone()).unwrap().into_iter().find(|lane| lane.status == TaskStatus::Done).unwrap();
        store.set_actor("claude-code");
        let [one, two, three] = ["One", "Two", "Three"].map(|title| task(&store, &project, title));
        store.move_task(one.id, done.id, 0).unwrap();
        store.move_task(two.id, review.id, 0).unwrap();
        // The command without a name of its own: the claim is by the agent all the same.
        store.set_actor("cli");
        store.claim_task(three.id, "claude".into(), None, false).unwrap();
        let four = task(&store, &project, "Four");
        store.claim_task(four.id, "aider".into(), None, false).unwrap();
        let mut agents = store.project_agents(project.id).unwrap();
        agents.sort_by(|a, b| b.actor.cmp(&a.actor));
        let counts: Vec<_> =
            agents.iter().map(|agent| (agent.actor.as_str(), agent.finished, agent.working, agent.waiting)).collect();
        assert_eq!(counts, [("claude-code", 1, 1, 1), ("aider", 0, 1, 0)]);
    }
}
