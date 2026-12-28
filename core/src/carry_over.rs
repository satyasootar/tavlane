//! Tavlane was called OpenBoard: the first start copies the data from the old folder. The old folder
//! is only read, so an older app still opens its own data, and nothing is copied once Tavlane has a
//! store. Connectors are left out: their saved settings and secrets go by the old name.

use std::fs;
use std::io::ErrorKind;
use std::path::Path;

use rusqlite::{Connection, OpenFlags};

use crate::error::CoreError;

const OLD: &str = "OpenBoard";
/// The old store's file name.
pub(crate) const OLD_FILE: &str = "OpenBoard.sqlite";

/// Copies the old default store to the new default place when only the old one is there.
pub fn carry_over() -> Result<(), CoreError> {
    let new = crate::cli::default_store_path();
    match new.parent().and_then(Path::parent) {
        Some(data) => copy(&data.join(OLD).join(OLD_FILE), &new),
        None => Ok(()),
    }
}

fn copy(old: &Path, new: &Path) -> Result<(), CoreError> {
    let (Some(from), Some(to)) = (old.parent(), new.parent()) else { return Ok(()) };
    if new.exists() || !old.exists() {
        return Ok(());
    }
    fs::create_dir_all(to)?;
    for name in ["Screenshots", "Prototypes", "Backups", "settings.json"] {
        copy_files(&from.join(name), &to.join(name))?;
    }
    // The store last, whole or not at all: that it is there is what says the rest is.
    let part = to.join(format!("carry-over-{}.sqlite", std::process::id()));
    let _ = fs::remove_file(&part);
    let store = Connection::open_with_flags(old, OpenFlags::SQLITE_OPEN_READ_ONLY)?;
    store.busy_timeout(std::time::Duration::from_secs(5))?;
    // Reads what is still in the write-ahead log too, also while an older app has the store open.
    store.execute("VACUUM INTO ?1", [part.to_string_lossy()])?;
    // A link, unlike a rename, never replaces a store another process put there meanwhile.
    let placed = match fs::hard_link(&part, new) {
        Err(error) if error.kind() != ErrorKind::AlreadyExists => fs::rename(&part, new),
        _ => Ok(()),
    };
    let _ = fs::remove_file(&part);
    Ok(placed?)
}

/// A file or a folder of files, without what is there already in the same size. Links are left out.
fn copy_files(from: &Path, to: &Path) -> Result<(), CoreError> {
    let Ok(kind) = fs::symlink_metadata(from) else { return Ok(()) };
    if kind.is_dir() {
        fs::create_dir_all(to)?;
        for entry in fs::read_dir(from)? {
            let entry = entry?;
            copy_files(&entry.path(), &to.join(entry.file_name()))?;
        }
    } else if kind.is_file() && fs::metadata(to).map(|there| there.len()).ok() != Some(kind.len()) {
        fs::copy(from, to)?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ProjectStore;

    #[test]
    fn the_first_start_copies_the_old_data_once_and_leaves_it_as_it_was() {
        let data = std::env::temp_dir().join(format!("tavlane-carry-{}", uuid::Uuid::new_v4()));
        let (old, new) = (data.join(OLD).join(OLD_FILE), data.join("Tavlane").join("Tavlane.sqlite"));
        copy(&old, &new).unwrap();
        assert!(!new.exists() && !data.join("Tavlane").exists(), "nothing to copy, nothing made");

        fs::create_dir_all(data.join(OLD).join("Screenshots/p/t")).unwrap();
        fs::write(data.join(OLD).join("Screenshots/p/t/a.png"), "picture").unwrap();
        fs::write(data.join(OLD).join("settings.json"), "{}").unwrap();
        // Open while it is copied, with its changes in the write-ahead log.
        let before = ProjectStore::open(old.to_string_lossy().into_owned()).unwrap();
        before.create_project("Website".into()).unwrap();
        copy(&old, &new).unwrap();

        let after = ProjectStore::open(new.to_string_lossy().into_owned()).unwrap();
        assert_eq!(after.projects(true).unwrap()[0].name, "Website");
        assert_eq!(fs::read_to_string(data.join("Tavlane/Screenshots/p/t/a.png")).unwrap(), "picture");
        assert!(data.join("Tavlane/settings.json").exists());

        // Both go their own way from here.
        after.create_project("New".into()).unwrap();
        before.create_project("Old".into()).unwrap();
        copy(&old, &new).unwrap();
        assert_eq!(after.projects(true).unwrap().len(), 2);
        assert!(after.projects(true).unwrap().iter().all(|project| project.name != "Old"));
        assert_eq!(before.projects(true).unwrap().len(), 2);
        assert!(
            fs::read_dir(data.join("Tavlane"))
                .unwrap()
                .all(|entry| { !entry.unwrap().file_name().to_string_lossy().starts_with("carry-over") })
        );
        drop((before, after));
        let _ = fs::remove_dir_all(data);
    }

    #[test]
    fn a_copy_that_fails_leaves_no_store() {
        let data = std::env::temp_dir().join(format!("tavlane-carry-{}", uuid::Uuid::new_v4()));
        let (old, new) = (data.join(OLD).join(OLD_FILE), data.join("Tavlane").join("Tavlane.sqlite"));
        fs::create_dir_all(data.join(OLD)).unwrap();
        fs::write(&old, "not a database, and long enough to be read as a broken one").unwrap();
        assert!(copy(&old, &new).is_err());
        assert!(!new.exists(), "an empty store would hide the old data for good");
        let _ = fs::remove_dir_all(data);
    }
}
