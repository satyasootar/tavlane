use std::cmp::Reverse;
use std::collections::HashMap;

use rusqlite::Connection;

use crate::db;
use crate::error::CoreError;
use crate::model::{Module, Project, TaskItem, TaskStatus};

#[derive(Debug, Clone, PartialEq, Eq, Default, serde::Serialize, serde::Deserialize, uniffi::Record)]
pub struct SearchResults {
    pub projects: Vec<Project>,
    pub tasks: Vec<TaskItem>,
    pub modules: Vec<Module>,
}

const MAX_OTHER_RESULTS: usize = 8;

#[derive(Default)]
pub(crate) struct SearchIndex {
    version: Option<(u64, i64)>,
    projects: Vec<IndexedProject>,
}

struct IndexedProject {
    project: Project,
    name: String,
    key: String,
    notes: String,
    modules: Vec<(Module, String)>,
    tasks: Vec<IndexedTask>,
}

struct IndexedTask {
    task: TaskItem,
    id: String,
    title: String,
    notes: String,
    labels: Vec<String>,
    module: Option<String>,
}

impl SearchIndex {
    pub(crate) fn search(&mut self, conn: &Connection, query: &str, limit: u32) -> Result<SearchResults, CoreError> {
        // `@` in front: only the tasks an agent holds, all of them when nothing follows it.
        let (held, query) = match query.trim().strip_prefix('@') {
            Some(rest) => (true, rest.trim().to_lowercase()),
            None => (false, query.trim().to_lowercase()),
        };
        let words: Vec<&str> = query.split_whitespace().collect();
        if words.is_empty() && !held {
            return Ok(SearchResults::default());
        }
        let version = (conn.total_changes(), conn.query_row("PRAGMA data_version", [], |row| row.get(0))?);
        if self.version != Some(version) {
            let snapshot = conn.unchecked_transaction()?;
            let projects = db::projects(&snapshot, false)?
                .into_iter()
                .map(|project| IndexedProject::load(&snapshot, project))
                .collect::<Result<Vec<_>, _>>()?;
            snapshot.commit()?;
            self.projects = projects;
            self.version = Some(version);
        }

        let mut results = SearchResults::default();
        let mut ranked_tasks = Vec::new();
        for project in &self.projects {
            let in_project = |word: &str| project.name.contains(word) || project.key.contains(word);
            if !held
                && results.projects.len() < MAX_OTHER_RESULTS
                && words.iter().all(|word| in_project(word) || project.notes.contains(word))
            {
                results.projects.push(project.project.clone());
            }
            for (module, text) in &project.modules {
                if held || results.modules.len() == MAX_OTHER_RESULTS {
                    break;
                }
                if words.iter().any(|word| text.contains(word))
                    && words.iter().all(|word| text.contains(word) || in_project(word))
                {
                    results.modules.push(module.clone());
                }
            }
            if limit > 0 {
                for task in project.tasks.iter().filter(|task| !held || task.task.agent_session.holds()) {
                    if let Some(rank) = task.rank(&query, &words, held, in_project) {
                        ranked_tasks.push((rank, &task.task));
                    }
                }
            }
        }
        // The best match first; among equals open before done, then the newer one.
        ranked_tasks.sort_by_key(|(rank, task)| {
            let changed = task.created_at.max(task.completed_at.unwrap_or_default());
            (*rank, task.status == TaskStatus::Done, Reverse(changed), Reverse(task.number))
        });
        results.tasks = ranked_tasks.into_iter().take(limit as usize).map(|(_, task)| task.clone()).collect();
        Ok(results)
    }
}

impl IndexedProject {
    fn load(conn: &Connection, project: Project) -> Result<Self, CoreError> {
        let name = project.name.to_lowercase();
        let key = project.key.to_lowercase();
        let notes = project.notes.to_lowercase();
        let labels: HashMap<_, _> =
            db::labels(conn, &project.id)?.into_iter().map(|label| (label.id, label.name.to_lowercase())).collect();
        let modules = db::modules(conn, Some(&project.id))?;
        let module_names: HashMap<_, _> =
            modules.iter().map(|module| (module.id.as_str(), module.name.to_lowercase())).collect();
        let tasks = db::tasks_in_project(conn, &project.id)?
            .into_iter()
            .map(|task| IndexedTask {
                id: format!("{key}-{}", task.number),
                title: task.title.to_lowercase(),
                notes: task.notes.to_lowercase(),
                labels: task.label_ids.iter().filter_map(|id| labels.get(id).cloned()).collect(),
                module: task.module_id.as_deref().and_then(|id| module_names.get(id).cloned()),
                task,
            })
            .collect();
        let modules = modules
            .into_iter()
            .map(|module| {
                let text = format!("{} {}", module.name.to_lowercase(), module.description.to_lowercase());
                (module, text)
            })
            .collect();
        Ok(Self { project, name, key, notes, modules, tasks })
    }
}

impl IndexedTask {
    /// How well the task matches, 0 the best; none when a word is found nowhere. The Windows app
    /// ranks what it has loaded by the same rule (`SearchRank` in PaletteSearch.cs): change both.
    fn rank(&self, query: &str, words: &[&str], held: bool, in_project: impl Fn(&str) -> bool) -> Option<u8> {
        const STARTS: u8 = 1;
        const WORD_STARTS: u8 = 2;
        const IN_TITLE: u8 = 3;
        const ELSEWHERE: u8 = 4;
        if words.is_empty() {
            return Some(ELSEWHERE);
        }
        if self.id == query {
            return Some(0);
        }
        if self.title.starts_with(query) || (query.contains('-') && self.id.starts_with(query)) {
            return Some(STARTS);
        }
        let mut rank = None;
        for word in words {
            let hit = if self.title.split(|c: char| !c.is_alphanumeric()).any(|part| part.starts_with(word))
                || self.title.starts_with(word)
            {
                WORD_STARTS
            } else if self.title.contains(word) {
                IN_TITLE
            } else if (word.contains('-') && self.id.contains(word))
                || self.labels.iter().any(|label| label.contains(word))
                || self.module.as_ref().is_some_and(|name| name.contains(word))
                || self.notes.contains(word)
                || (held && self.task.agent.to_lowercase().contains(word))
            {
                ELSEWHERE
            } else if in_project(word) {
                // It only narrows to the project: another word has to hit the task itself.
                continue;
            } else {
                return None;
            };
            rank = rank.max(Some(hit));
        }
        rank
    }
}
