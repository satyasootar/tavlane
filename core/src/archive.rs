//! The Archive page: everything put away, in one list. An archived project comes first, then what
//! was archived in the project that is open, then the rest, the newest first in each.
//!
//! What agents do with archived items stays as it was (`archive_task`, `restore_canvas`, …); this is
//! what the app's page asks for: a page of the list, and several items restored or deleted at once.

use rusqlite::params;
use serde::{Deserialize, Serialize};
use serde_json::json;

use crate::db;
use crate::error::CoreError;
use crate::model::TaskStatus;
use crate::store::ProjectStore;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum ArchivedKind {
    Project,
    Task,
    Canvas,
    Prototype,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ArchivedItem {
    pub kind: ArchivedKind,
    pub id: String,
    /// `WEB-12`, `WEB-C1`, `WEB-P3`, or a project's `WEB`.
    pub key: String,
    pub name: String,
    pub project_id: String,
    pub project_name: String,
    /// Its project is archived itself.
    pub project_archived: bool,
    /// When it was put away; its last change where the store doesn't know.
    pub archived_at: i64,
    /// A task's status, for its ring.
    pub status: Option<TaskStatus>,
    /// How many tasks a project has.
    pub tasks: i64,
    /// It belongs to another project than the open one (projects themselves never do).
    pub elsewhere: bool,
}

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct ArchivePage {
    /// How many items there are with this filter, on all pages.
    pub total: usize,
    pub items: Vec<ArchivedItem>,
}

/// One item of the list, as the app sends it back.
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct ArchivedRef {
    pub kind: ArchivedKind,
    pub id: String,
}

/// Where a restored item is again.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct RestoredItem {
    pub id: String,
    /// The lane a task is in, or empty.
    pub lane: String,
}

const LIST: &str = "
    SELECT 'project', p.id, p.key, p.name, p.id, p.name, 1,
           COALESCE((SELECT MAX(at) FROM change_feed WHERE entity = 'project' AND entity_id = p.id AND op = 'archive'),
                    p.created_at),
           NULL, (SELECT COUNT(*) FROM task WHERE project_id = p.id)
      FROM project p WHERE p.archived = 1
    UNION ALL
    SELECT 'task', t.id, p.key || '-' || t.number, t.title, p.id, p.name, p.archived, t.archived_at, t.status, 0
      FROM task t JOIN project p ON p.id = t.project_id WHERE t.archived_at IS NOT NULL
    UNION ALL
    SELECT 'canvas', c.id, p.key || '-C' || c.number, c.name, p.id, p.name, p.archived, c.archived_at, NULL, 0
      FROM canvas c JOIN project p ON p.id = c.project_id WHERE c.archived_at IS NOT NULL
    UNION ALL
    SELECT 'prototype', d.id, p.key || '-P' || d.number, d.name, p.id, p.name, p.archived, d.archived_at, NULL, 0
      FROM prototype d JOIN project p ON p.id = d.project_id WHERE d.archived_at IS NOT NULL
    ORDER BY 8 DESC, 3";

impl ProjectStore {
    /// What is archived in all projects: `limit` items from `offset` on. `project_id` is the open
    /// project, whose items come before the others'; `kinds` keeps only those (empty: all); every
    /// word of `text` must be in the item's id or name, or in its project's name.
    pub fn archive(
        &self,
        project_id: Option<String>,
        kinds: Vec<ArchivedKind>,
        text: String,
        limit: usize,
        offset: usize,
    ) -> Result<ArchivePage, CoreError> {
        let connection = self.connection();
        let mut statement = connection.prepare_cached(LIST)?;
        let rows = statement.query_map([], |row| {
            let kind = match row.get::<_, String>(0)?.as_str() {
                "project" => ArchivedKind::Project,
                "task" => ArchivedKind::Task,
                "canvas" => ArchivedKind::Canvas,
                _ => ArchivedKind::Prototype,
            };
            let status = row.get::<_, Option<String>>(8)?;
            Ok(ArchivedItem {
                kind,
                id: row.get(1)?,
                key: row.get(2)?,
                name: row.get(3)?,
                project_id: row.get(4)?,
                project_name: row.get(5)?,
                project_archived: row.get(6)?,
                archived_at: row.get(7)?,
                status: status.and_then(|status| serde_json::from_value(json!(status)).ok()),
                tasks: row.get(9)?,
                elsewhere: false,
            })
        })?;
        let words: Vec<String> = text.to_lowercase().split_whitespace().map(String::from).collect();
        let mut items = Vec::new();
        for item in rows {
            let mut item = item?;
            if !kinds.is_empty() && !kinds.contains(&item.kind) {
                continue;
            }
            let found = format!("{} {} {}", item.key, item.name, item.project_name).to_lowercase();
            if !words.iter().all(|word| found.contains(word)) {
                continue;
            }
            item.elsewhere = item.kind != ArchivedKind::Project && Some(&item.project_id) != project_id.as_ref();
            items.push(item);
        }
        // Stable, so each group stays newest first.
        items.sort_by_key(|item| (item.kind != ArchivedKind::Project, item.elsewhere));
        Ok(ArchivePage { total: items.len(), items: items.into_iter().skip(offset).take(limit).collect() })
    }

    /// Brings items back, all of them or none: a task to the top of its lane, a canvas to the end of
    /// its project's pages, a prototype to the pages it is on, a project to the end of the list.
    pub fn restore_archived(&self, items: Vec<ArchivedRef>) -> Result<Vec<RestoredItem>, CoreError> {
        crate::agent::together(self, || {
            let mut restored = Vec::new();
            for ArchivedRef { kind, id } in items {
                let mut lane = String::new();
                match kind {
                    ArchivedKind::Task => {
                        // A deleted lane's archived tasks moved out of it with the others, so the lane is there.
                        let task = self.restore_task(id.clone())?;
                        self.move_task(id.clone(), task.lane_id.clone(), 0)?;
                        lane = db::lane(&self.connection(), &task.lane_id)?.name;
                    }
                    ArchivedKind::Canvas => {
                        let args = json!({ "canvas": id });
                        crate::canvas::tools::call(self, "restore_canvas", args.as_object().expect("an object"))?;
                    }
                    ArchivedKind::Prototype => drop(self.set_prototype_archived(id.clone(), false)?),
                    ArchivedKind::Project => {
                        self.set_project_archived(id.clone(), false)?;
                        self.move_project(id.clone(), u32::MAX)?;
                    }
                }
                restored.push(RestoredItem { id, lane });
            }
            Ok(restored)
        })
    }

    /// Deletes archived items for good, with their files. One that was restored meanwhile is refused,
    /// and so is what comes after it.
    pub fn delete_archived(&self, items: Vec<ArchivedRef>) -> Result<(), CoreError> {
        for ArchivedRef { kind, id } in items {
            let sql = match kind {
                ArchivedKind::Project => "SELECT COUNT(*) FROM project WHERE id = ?1 AND archived = 0",
                ArchivedKind::Task => "SELECT COUNT(*) FROM task WHERE id = ?1 AND archived_at IS NULL",
                ArchivedKind::Canvas => "SELECT COUNT(*) FROM canvas WHERE id = ?1 AND archived_at IS NULL",
                ArchivedKind::Prototype => "SELECT COUNT(*) FROM prototype WHERE id = ?1 AND archived_at IS NULL",
            };
            let back: i64 = self.connection().query_row(sql, params![id], |row| row.get(0))?;
            if back > 0 {
                return Err(CoreError::invalid("It is not archived any more, so it was not deleted."));
            }
            match kind {
                ArchivedKind::Project => self.delete_project(id)?,
                ArchivedKind::Task => self.delete_task(id)?,
                ArchivedKind::Canvas => {
                    let args = json!({ "canvas": id });
                    crate::canvas::tools::call(self, "delete_canvas", args.as_object().expect("an object"))?;
                }
                ArchivedKind::Prototype => self.delete_prototype(id)?,
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::IN_MEMORY;

    fn refs(items: &[(ArchivedKind, &str)]) -> Vec<ArchivedRef> {
        items.iter().map(|(kind, id)| ArchivedRef { kind: *kind, id: id.to_string() }).collect()
    }

    fn keys(store: &ProjectStore, open: &str, kinds: &[ArchivedKind], text: &str) -> Vec<String> {
        let page = store.archive(Some(open.into()), kinds.to_vec(), text.into(), 100, 0).unwrap();
        page.items.into_iter().map(|item| item.key).collect()
    }

    #[test]
    fn everything_put_away_is_one_list_and_comes_back_to_its_place() {
        let store = ProjectStore::open(IN_MEMORY.to_string()).unwrap();
        let web = store.create_project("Website".into()).unwrap();
        let app = store.create_project("Mobile".into()).unwrap();
        let old = store.create_project("Trip planner".into()).unwrap();
        let lane = store.lanes(web.id.clone()).unwrap()[0].clone();
        let other = store.lanes(app.id.clone()).unwrap()[0].clone();
        let gone = store.lanes(old.id.clone()).unwrap()[0].clone();
        let fonts = store.create_task(lane.id.clone(), "Try three fonts".into(), false).unwrap();
        let stays = store.create_task(lane.id.clone(), "Stays".into(), true).unwrap();
        let there = store.create_task(other.id.clone(), "Elsewhere".into(), false).unwrap();
        let packed = store.create_task(gone.id.clone(), "Packing list".into(), false).unwrap();
        for id in [&fonts.id, &there.id, &packed.id] {
            store.archive_task(id.clone()).unwrap();
        }
        store.set_project_archived(old.id.clone(), true).unwrap();
        // `archived_at` counts milliseconds: give them an order of their own.
        for (at, id) in [(3, &fonts.id), (1, &there.id), (2, &packed.id)] {
            store.connection().execute("UPDATE task SET archived_at = ?1 WHERE id = ?2", params![at, id]).unwrap();
        }

        let key = |project: &crate::model::Project, number: i64| format!("{}-{number}", project.key);
        assert_eq!(
            keys(&store, &web.id, &[], ""),
            [old.key.clone(), key(&web, 1), key(&old, 1), key(&app, 1)],
            "the project, this project's, then the others' newest first"
        );
        assert_eq!(keys(&store, &app.id, &[ArchivedKind::Task], "")[0], key(&app, 1));
        assert_eq!(keys(&store, &web.id, &[], "trip pack"), [key(&old, 1)]);
        let page = store.archive(None, vec![], String::new(), 1, 1).unwrap();
        assert_eq!((page.total, page.items.len()), (4, 1));

        // A task of an archived project says so, and comes back to the top of its lane.
        let back = store.restore_archived(refs(&[(ArchivedKind::Task, &fonts.id)])).unwrap();
        assert_eq!(back[0].lane, lane.name);
        let order: Vec<String> = store.tasks(web.id.clone()).unwrap().into_iter().map(|task| task.id).collect();
        assert_eq!(order, [fonts.id.clone(), stays.id]);
        assert!(store.archive(None, vec![], "packing".into(), 9, 0).unwrap().items[0].project_archived);

        // One that isn't there: nothing comes back.
        assert!(
            store.restore_archived(refs(&[(ArchivedKind::Task, &there.id), (ArchivedKind::Task, "nope")])).is_err()
        );
        assert_eq!(keys(&store, &app.id, &[ArchivedKind::Task], "elsewhere").len(), 1);

        // The project goes to the end of the list, and can't be deleted once it is back.
        store.restore_archived(refs(&[(ArchivedKind::Project, &old.id)])).unwrap();
        assert_eq!(store.projects(false).unwrap().last().unwrap().id, old.id);
        assert!(store.delete_archived(refs(&[(ArchivedKind::Project, &old.id)])).is_err());
        store.delete_archived(refs(&[(ArchivedKind::Task, &there.id)])).unwrap();
        assert!(store.task(there.id).unwrap().is_none());
    }

    #[test]
    fn an_archived_task_has_no_agent_when_it_comes_back() {
        let store = ProjectStore::open(IN_MEMORY.to_string()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        let lane = store.lanes(project.id.clone()).unwrap()[1].clone();
        let task = store.create_task(lane.id, "Held".into(), false).unwrap();
        store.claim_task(task.id.clone(), "claude".into(), None, false).unwrap();
        store.archive_task(task.id.clone()).unwrap();
        store.restore_archived(refs(&[(ArchivedKind::Task, &task.id)])).unwrap();
        let back = store.task(task.id).unwrap().unwrap();
        // The name stays, to say who had it; nobody holds it.
        assert_eq!((back.agent_session, back.agent_claim.is_empty()), (crate::AgentSession::None, true));
    }
}
