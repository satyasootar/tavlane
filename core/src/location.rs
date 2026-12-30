//! Where the store is when nobody names another, and how the Microsoft Store version of the Windows
//! app gets its data there.
//!
//! What a packaged app creates in `%APPDATA%` lands in a private folder that Windows deletes with
//! the app, so the Store version keeps its data in the user's own folder, `%USERPROFILE%\Tavlane`.
//! The version from GitHub and the command use that folder too as soon as a store is in it, and
//! `%APPDATA%\Tavlane` before, so both versions on one PC share one store.

use std::ffi::OsStr;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};

use rusqlite::{Connection, OpenFlags, backup::Backup};

/// The default store's file name.
pub(crate) const STORE_FILE: &str = "Tavlane.sqlite";

/// Whether this process runs from an MSIX package (the Microsoft Store version).
#[cfg(windows)]
pub fn is_packaged() -> bool {
    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn GetCurrentPackageFullName(length: *mut u32, name: *mut u16) -> i32;
    }
    const APPMODEL_ERROR_NO_PACKAGE: i32 = 15700;
    let mut length = 0;
    // SAFETY: with a length of 0 only the length is written.
    unsafe { GetCurrentPackageFullName(&mut length, std::ptr::null_mut()) != APPMODEL_ERROR_NO_PACKAGE }
}

#[cfg(not(windows))]
pub fn is_packaged() -> bool {
    false
}

fn variable(name: &str) -> Option<PathBuf> {
    std::env::var_os(name).filter(|value| !value.is_empty()).map(PathBuf::from)
}

/// Where the app keeps its data on this platform, and so where the command looks by default:
/// `~/Library/Application Support/Tavlane` on macOS, the rule above on Windows, and the XDG
/// data folder elsewhere.
pub fn default_store_path() -> PathBuf {
    if cfg!(windows) {
        let home = variable("USERPROFILE").unwrap_or_default();
        return on_windows(&home, &roaming(&home), is_packaged());
    }
    let folder = if cfg!(target_os = "macos") {
        variable("HOME").unwrap_or_default().join("Library/Application Support")
    } else {
        variable("XDG_DATA_HOME")
            .filter(|path| path.is_absolute())
            .or_else(|| variable("HOME").map(|home| home.join(".local").join("share")))
            .unwrap_or_default()
    };
    folder.join("Tavlane").join(STORE_FILE)
}

fn roaming(home: &Path) -> PathBuf {
    variable("APPDATA").unwrap_or_else(|| home.join("AppData").join("Roaming"))
}

/// The shared folder is `Tavlane` in the user's folder, or `Tavlane Data` when something else is
/// there already (a clone of the repository, say).
fn on_windows(home: &Path, roaming: &Path, packaged: bool) -> PathBuf {
    let shared = ["Tavlane", "Tavlane Data"].map(|name| home.join(name));
    if let Some(folder) = shared.iter().find(|folder| folder.join(STORE_FILE).is_file()) {
        return folder.join(STORE_FILE);
    }
    if !packaged {
        return roaming.join("Tavlane").join(STORE_FILE);
    }
    shared.iter().find(|folder| is_free(folder)).unwrap_or(&shared[1]).join(STORE_FILE)
}

/// Nothing is there, or an empty folder.
fn is_free(folder: &Path) -> bool {
    match fs::read_dir(folder) {
        Ok(mut entries) => entries.next().is_none(),
        Err(error) => error.kind() == io::ErrorKind::NotFound,
    }
}

/// The default store, ready to open: the first start of the Store version (the app or its command,
/// whichever comes first) copies the data of `%APPDATA%\Tavlane` there. `true` when it just did.
pub fn ready_default_store() -> Result<(PathBuf, bool), String> {
    let store = default_store_path();
    if !is_packaged() || store.is_file() {
        return Ok((store, false));
    }
    let home = variable("USERPROFILE").unwrap_or_default();
    let old = roaming(&home).join("Tavlane");
    if !old.join(STORE_FILE).is_file() {
        return Ok((store, false));
    }
    let new = store.parent().unwrap_or(Path::new("."));
    copy_data(&old, new).map(|()| (store.clone(), true)).map_err(|error| {
        format!(
            "Your data could not be copied from {} to {}. {error} Nothing in the old folder was changed.",
            old.display(),
            new.display()
        )
    })
}

/// Copies a data folder: the store through SQLite, so what still waits in its `-wal` file comes
/// along, and everything beside it but the backups. It is put together in a folder of its own and
/// gets its name last, so a copy that fails leaves nothing behind that looks like a store.
fn copy_data(old: &Path, new: &Path) -> Result<(), String> {
    let mut name = new.file_name().unwrap_or_default().to_os_string();
    name.push(format!(".copying-{}", std::process::id()));
    let staging = new.with_file_name(name);
    let copied = (|| {
        fs::create_dir_all(&staging).map_err(|error| error.to_string())?;
        for entry in fs::read_dir(old).map_err(|error| error.to_string())? {
            let entry = entry.map_err(|error| error.to_string())?;
            let name = entry.file_name();
            if name == OsStr::new("Backups") || name.to_string_lossy().starts_with(STORE_FILE) {
                continue;
            }
            copy_entry(&entry.path(), &staging.join(name))
                .map_err(|error| format!("{}: {error}", entry.path().display()))?;
        }
        copy_store(&old.join(STORE_FILE), &staging.join(STORE_FILE)).map_err(|error| error.to_string())?;
        // An empty folder may be in the way; one with something in it is not touched.
        let _ = fs::remove_dir(new);
        match fs::rename(&staging, new) {
            // The app and its command started together, and the other one was first.
            Err(_) if new.join(STORE_FILE).is_file() => Ok(()),
            answer => answer.map_err(|error| error.to_string()),
        }
    })();
    if staging.exists() {
        let _ = fs::remove_dir_all(&staging);
    }
    copied
}

/// A file or a folder with all that is in it. Links are left out: what they lead to isn't Tavlane's.
fn copy_entry(from: &Path, to: &Path) -> io::Result<()> {
    let kind = fs::symlink_metadata(from)?.file_type();
    if kind.is_symlink() {
        return Ok(());
    }
    if kind.is_file() {
        return fs::copy(from, to).map(|_| ());
    }
    fs::create_dir_all(to)?;
    for entry in fs::read_dir(from)? {
        let entry = entry?;
        copy_entry(&entry.path(), &to.join(entry.file_name()))?;
    }
    Ok(())
}

fn copy_store(from: &Path, to: &Path) -> rusqlite::Result<()> {
    let source =
        Connection::open_with_flags(from, OpenFlags::SQLITE_OPEN_READ_WRITE | OpenFlags::SQLITE_OPEN_NO_MUTEX)?;
    source.busy_timeout(std::time::Duration::from_secs(5))?;
    let mut target = Connection::open(to)?;
    Backup::new(&source, &mut target)?.run_to_completion(1000, std::time::Duration::from_millis(20), None)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn folder(name: &str) -> PathBuf {
        let folder = std::env::temp_dir().join(format!("tavlane-location-{name}-{}", uuid::Uuid::new_v4()));
        fs::create_dir_all(&folder).unwrap();
        folder
    }

    #[test]
    fn the_default_store_is_in_the_platform_data_folder() {
        let path = default_store_path();
        assert!(path.ends_with("Tavlane.sqlite"), "{}", path.display());
    }

    #[test]
    fn windows_shares_the_users_folder_once_a_store_is_in_it() {
        let home = folder("rule");
        let roaming = home.join("AppData").join("Roaming");
        let old = roaming.join("Tavlane").join(STORE_FILE);
        let shared = home.join("Tavlane").join(STORE_FILE);
        assert_eq!(on_windows(&home, &roaming, false), old);
        assert_eq!(on_windows(&home, &roaming, true), shared);
        // Something else has the name: the other one is taken, and the version from GitHub finds it there.
        fs::create_dir_all(home.join("Tavlane").join(".git")).unwrap();
        let other = home.join("Tavlane Data").join(STORE_FILE);
        assert_eq!(on_windows(&home, &roaming, true), other);
        assert_eq!(on_windows(&home, &roaming, false), old);
        fs::create_dir_all(other.parent().unwrap()).unwrap();
        fs::write(&other, "").unwrap();
        assert_eq!(on_windows(&home, &roaming, false), other);
        assert_eq!(on_windows(&home, &roaming, true), other);
        fs::remove_dir_all(home).unwrap();
    }

    #[test]
    fn data_is_copied_whole_with_what_waits_in_the_wal_and_the_old_folder_stays() {
        let home = folder("copy");
        let old = home.join("old");
        fs::create_dir_all(old.join("Screenshots").join("p")).unwrap();
        fs::create_dir_all(old.join("Backups")).unwrap();
        fs::write(old.join("Screenshots").join("p").join("a.png"), "picture").unwrap();
        fs::write(old.join("settings.json"), "{}").unwrap();
        let open = Connection::open(old.join(STORE_FILE)).unwrap();
        open.pragma_update(None, "journal_mode", "wal").unwrap();
        open.execute_batch(
            "PRAGMA wal_autocheckpoint = 0; CREATE TABLE note (text TEXT); INSERT INTO note VALUES ('kept');",
        )
        .unwrap();

        let new = home.join("Tavlane");
        copy_data(&old, &new).unwrap();
        let copy = Connection::open(new.join(STORE_FILE)).unwrap();
        assert_eq!(copy.query_row("SELECT text FROM note", [], |row| row.get::<_, String>(0)).unwrap(), "kept");
        assert_eq!(fs::read_to_string(new.join("Screenshots").join("p").join("a.png")).unwrap(), "picture");
        assert!(new.join("settings.json").is_file() && !new.join("Backups").exists());
        assert!(old.join(STORE_FILE).is_file() && old.join("Backups").is_dir());
        drop((open, copy));
        fs::remove_dir_all(home).unwrap();
    }

    #[test]
    fn a_copy_that_fails_leaves_nothing_behind() {
        let home = folder("fail");
        let old = home.join("old");
        fs::create_dir_all(&old).unwrap();
        fs::write(old.join("settings.json"), "{}").unwrap();
        fs::write(old.join(STORE_FILE), "this is not a database, whatever its name says it is").unwrap();
        assert!(copy_data(&old, &home.join("Tavlane")).is_err());
        assert_eq!(fs::read_dir(&home).unwrap().count(), 1);
        fs::remove_dir_all(home).unwrap();
    }
}
