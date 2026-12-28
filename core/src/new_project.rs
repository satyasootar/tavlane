//! What the New project page asks: whether a key or a folder can be used, and the project with its
//! notes and its folder in one transaction.

use std::path::Path;

use rusqlite::OptionalExtension;
use serde::Serialize;

use crate::db;
use crate::error::CoreError;
use crate::model::{Lane, NewProject, Project, TaskStatus, suggested_key};
use crate::store::{ProjectStore, created_project, free_key, linked_repository};

/// A folder a project can be linked to.
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ProjectFolder {
    /// The working tree the folder is in: what the project is linked to.
    pub path: String,
    /// The name of a project that is linked to it already.
    pub linked_to: Option<String>,
}

/// What a file chosen on the page brings: a Tavlane export with projects of its own, or a list of
/// tasks for the new project (Jira or Linear CSV, GitHub JSON: `projects` is 0).
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct ImportFile {
    pub projects: u32,
    pub tasks: u32,
}

/// The first word in capitals, at most five letters: "Field Notes" is FIELD.
fn first_word_key(name: &str) -> String {
    let word: String = name
        .split(|c: char| !c.is_ascii_alphanumeric())
        .find(|word| word.starts_with(|c: char| c.is_ascii_alphabetic()))
        .unwrap_or_default()
        .chars()
        .take(5)
        .collect();
    if word.is_empty() { suggested_key(name) } else { word.to_ascii_uppercase() }
}

fn working_tree(path: &str) -> Result<String, CoreError> {
    let folder = Path::new(path);
    if !folder.is_absolute() {
        return Err(CoreError::invalid("Give the folder's whole path, from the drive on."));
    }
    if !folder.is_dir() {
        return Err(CoreError::invalid("There is no folder here."));
    }
    let not_a_drive = || CoreError::invalid("This is a whole drive. Choose the project's own folder.");
    if folder.parent().is_none() {
        return Err(not_a_drive());
    }
    let tree = crate::git::repository(path).map_err(|error| match error {
        CoreError::InvalidInput { message } if !message.contains("could not be started") => CoreError::invalid(
            "Git finds no repository in this folder. Run git init in it, or leave this empty and link it later.",
        ),
        other => other,
    })?;
    if Path::new(&tree).parent().is_none() {
        return Err(not_a_drive());
    }
    Ok(tree)
}

impl ProjectStore {
    /// The key a new project of this name gets by itself: one no other project has.
    pub fn first_key(&self, name: String) -> Result<String, CoreError> {
        db::unique_key(&self.connection(), &first_word_key(&name), "")
    }

    /// What is in a file, without bringing it in, or why it can't be read.
    pub fn check_import_file(&self, content: String) -> Result<ImportFile, CoreError> {
        let content = content.trim_start_matches('\u{feff}').trim_start();
        if content.starts_with('{') {
            let (projects, tasks) = crate::transfer::counts(content)?;
            return Ok(ImportFile { projects, tasks });
        }
        let tasks = crate::external_import::items(content)?.len() as u32;
        Ok(ImportFile { projects: 0, tasks })
    }

    /// The key as it would be saved, or why it can't be used.
    pub fn check_project_key(&self, key: String) -> Result<String, CoreError> {
        free_key(&self.connection(), &key, "")
    }

    /// The working tree `path` is in and the project linked to it, or why it can't be linked.
    pub fn check_project_folder(&self, path: String) -> Result<ProjectFolder, CoreError> {
        let path = working_tree(path.trim())?;
        let linked_to = self
            .connection()
            .query_row(
                "SELECT p.name FROM project_repository r JOIN project p ON p.id = r.project_id
                 WHERE r.path = ?1 COLLATE NOCASE ORDER BY p.archived, p.sort_order LIMIT 1",
                [&path],
                |row| row.get(0),
            )
            .optional()?;
        Ok(ProjectFolder { path, linked_to })
    }

    /// A new project with its notes and, when `folder` isn't empty, its linked folder: all of it or nothing.
    /// It has a Review column too, where what an agent finished waits for the user.
    pub fn start_project(&self, mut draft: NewProject, notes: String, folder: String) -> Result<Project, CoreError> {
        let folder = folder.trim();
        // Git is asked before the store is locked.
        let tree = if folder.is_empty() { None } else { Some(working_tree(folder)?) };
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        if draft.key.trim().is_empty() {
            draft.key = db::unique_key(&transaction, &first_word_key(&draft.name), "")?;
        }
        let project = created_project(&transaction, &draft, notes.trim())?;
        for mut lane in db::lanes(&transaction, &project.id)?.into_iter().filter(|lane| lane.status == TaskStatus::Done)
        {
            let review = Lane {
                id: db::new_id(),
                project_id: project.id.clone(),
                name: "Review".into(),
                status: TaskStatus::Doing,
                sort_order: lane.sort_order,
            };
            lane.sort_order += 1;
            db::upsert_lane(&transaction, &lane)?;
            db::upsert_lane(&transaction, &review)?;
        }
        linked_repository(&transaction, &project.id, tree)?;
        transaction.commit()?;
        Ok(project)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::store::IN_MEMORY;

    #[test]
    fn a_project_starts_with_its_notes_and_its_folder_or_not_at_all() {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let (path, _) = crate::git::test_repository();
        let named = |name: &str| NewProject::named(name.into());

        let missing = Path::new(&path).join("not-there").to_string_lossy().into_owned();
        assert!(store.start_project(named("Lost"), String::new(), missing).is_err());
        assert!(store.projects(true).unwrap().is_empty());

        let first = store.start_project(named("Field Notes"), " What it is. ".into(), path.clone()).unwrap();
        assert_eq!((first.key.as_str(), first.notes.as_str()), ("FIELD", "What it is."));
        assert!(store.project_repository(first.id.clone()).unwrap().is_some());
        assert_eq!(store.check_project_folder(path.clone()).unwrap().linked_to.as_deref(), Some("Field Notes"));

        let second = store.start_project(named("Field Notes"), String::new(), String::new()).unwrap();
        assert_eq!(second.key, "FIEL2");
        let lanes: Vec<_> = store.lanes(second.id.clone()).unwrap().into_iter().map(|lane| lane.name).collect();
        assert_eq!(lanes, ["Backlog", "To Do", "In Progress", "Review", "Done"]);
        assert_eq!(store.project_repository(second.id).unwrap(), None);
        std::fs::remove_dir_all(path).unwrap();
    }

    #[test]
    fn a_folder_must_be_there_be_a_repository_and_not_a_drive() {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let reason = |path: &str| store.check_project_folder(path.into()).unwrap_err().to_string();
        let folder = std::env::temp_dir().join(format!("tavlane-plain-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&folder).unwrap();
        let root = folder.ancestors().last().unwrap().to_string_lossy().into_owned();
        assert!(reason("notes").contains("whole path"));
        assert!(reason(&folder.join("gone").to_string_lossy()).contains("no folder"));
        assert!(reason(&root).contains("whole drive"));
        assert!(reason(&folder.to_string_lossy()).contains("git init"));
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_key_follows_the_first_word() {
        assert_eq!(first_word_key("field notes"), "FIELD");
        assert_eq!(first_word_key("Personal Website"), "PERSO");
        assert_eq!(first_word_key("2026 plans"), "PLANS");
        assert_eq!(first_word_key("Ремонт"), "PRJ");
    }

    #[test]
    fn a_file_says_what_is_in_it() {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        store.import_external(project.id, "title\nOne\nTwo\n".into()).unwrap();
        let of = |content: String| store.check_import_file(content);
        assert_eq!(of(store.export_json().unwrap()).unwrap(), ImportFile { projects: 1, tasks: 2 });
        assert_eq!(of("\u{feff}Title,Status\nA,Done\n,\nB,\n".into()).unwrap(), ImportFile { projects: 0, tasks: 2 });
        assert_eq!(of(r#"[{"title":"A"}]"#.into()).unwrap().tasks, 1);
        assert!(of("{}".into()).is_err());
        assert!(of("name,when\nA,B".into()).is_err());
        assert!(of("title\n".into()).is_err());
        assert_eq!(store.projects(true).unwrap().len(), 1);
    }

    #[test]
    fn a_key_is_checked_as_it_is_typed() {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        store.create_project("Website".into()).unwrap();
        assert_eq!(store.check_project_key(" gdn ".into()).unwrap(), "GDN");
        assert!(
            store.check_project_key("web".into()).unwrap_err().to_string().contains("WEB is used by another project")
        );
        assert!(store.check_project_key("TOOLONG".into()).is_err());
    }
}
