//! The app's own updates, from the GitHub releases of `tavlane_core::update::REPOSITORY`: ask for
//! the newest release, and when it is newer download its archive, check it, put its `tavlane` in
//! place of this one, and start again. The rules for reading a release are the core's.
//!
//! It runs `curl`, `sha256sum`, and `tar` rather than carrying an HTTP client, TLS, and gzip in the
//! binary: every desktop this runs on has them.

use std::ffi::OsStr;
use std::path::{Path, PathBuf};
use std::process::Command;

use gtk::prelude::*;
use gtk::{gio, glib};
use gtk4 as gtk;
use tavlane_core::update::{AppUpdate, latest_release_url, newer_release};

use crate::toasts::{self, Look, Toast};
use crate::{A, ui};

/// The version a release build stamps in (`TAVLANE_VERSION`, set by `release.yml`).
const STAMPED: Option<&str> = option_env!("TAVLANE_VERSION");
const ASSET: &str = "Tavlane-linux-x86_64.tar.gz";

/// Whether the system's package manager installed this copy (the .deb, which puts it in /usr/bin): then that
/// updates it, and the app never touches its own file.
pub fn packaged() -> bool {
    std::env::current_exe().is_ok_and(|exe| of_system(&exe))
}

fn of_system(exe: &Path) -> bool {
    exe.starts_with("/usr") && !exe.starts_with("/usr/local")
}

pub fn version() -> &'static str {
    STAMPED.unwrap_or(env!("CARGO_PKG_VERSION"))
}

/// Whether the launch should look for an update: a release build (one built from the source has no
/// version to compare and would be replaced by a download), the setting on, not yet today, and not
/// while trying things out on another store.
pub fn due(app: &A) -> bool {
    let s = app.st.borrow();
    STAMPED.is_some()
        && !packaged()
        && s.updates
        && s.checked != ui::today()
        && std::env::var_os("TAVLANE_STORE").is_none()
}

/// How far the newer release is, on the card in the sidebar.
#[derive(Clone, Debug)]
pub enum News {
    Found(AppUpdate),
    Loading,
    /// It is in this program's place, which it starts from.
    Ready(String, PathBuf),
    Failed(AppUpdate, String),
}

fn set(app: &A, news: Option<News>) {
    app.update.replace(news);
    app.refresh();
}

/// Looks for a newer release. `quiet` says nothing when there is none or the check fails.
pub fn check(app: &A, quiet: bool) {
    if packaged() {
        if !quiet {
            toasts::show(app, "New versions come with your system's updates.", None);
        }
        return;
    }
    // What the card says stands until it is answered.
    if matches!(*app.update.borrow(), Some(News::Loading | News::Ready(..))) {
        return;
    }
    let a = app.clone();
    glib::spawn_future_local(async move {
        let found = gio::spawn_blocking(latest).await.unwrap_or_else(|_| Err("The check stopped.".into()));
        a.st.borrow_mut().checked = ui::today();
        a.save_settings();
        match found {
            Ok(Some(update)) => set(&a, Some(News::Found(update))),
            Ok(None) if !quiet => {
                toasts::show(&a, &format!("Tavlane is up to date. You have version {}.", version()), None);
            }
            Err(error) if !quiet => {
                let text = "Could not check for updates.".into();
                toasts::say(
                    &a,
                    Toast { id: "update", look: Look::Error, text, details: error, stays: 0, ..Toast::default() },
                );
            }
            _ => {}
        }
    });
}

fn load(app: &A, update: AppUpdate) {
    let Ok(exe) = std::env::current_exe() else { return };
    set(app, Some(News::Loading));
    let a = app.clone();
    glib::spawn_future_local(async move {
        let (version, target, from) = (update.version.clone(), exe.clone(), update.clone());
        let done = gio::spawn_blocking(move || install(&from, &target)).await;
        let news = match done.unwrap_or_else(|_| Err("The install stopped.".into())) {
            Ok(()) => News::Ready(version, exe),
            Err(error) => News::Failed(update, error),
        };
        set(&a, Some(news));
    });
}

/// The card over the sidebar's bottom icons: a newer version, its download, and Restart. It is the only
/// place that speaks of an update, and nothing is stopped by it.
pub fn card(app: &A) -> Option<gtk::Box> {
    let news = app.update.borrow().clone()?;
    let card = gtk::Box::builder().orientation(gtk::Orientation::Vertical).spacing(6).build();
    card.set_accessible_role(gtk::AccessibleRole::Status);
    card.add_css_class("ob-live-card");
    card.set_widget_name("update-available");
    let says = |title: &str, about: &str| {
        card.append(&ui::wrapped(title, "medium", 1));
        if !about.is_empty() {
            card.append(&ui::wrapped(about, "faint small", 1));
        }
    };
    let row = ui::hbox(4);
    let button = |text: &str, class: &str, name: &str, run: Box<dyn Fn(&A)>| {
        let a = app.clone();
        let button = ui::text_button(text, class, move || run(&a));
        button.set_widget_name(name);
        row.append(&button);
    };
    let later = |a: &A| set(a, None);
    match news {
        News::Found(update) => {
            says(&format!("Version {} is out", update.version), "Your data is not touched.");
            button("Download", "pill", "update-install", Box::new(move |a| load(a, update.clone())));
            button("Later", "bare", "update-later", Box::new(later));
        }
        News::Loading => {
            says("Downloading the update", "");
            // ponytail: the line only moves; curl says no size. Read it from the release once downloads grow.
            let line = gtk::ProgressBar::new();
            line.add_css_class("ob-thin");
            let weak = line.downgrade();
            glib::timeout_add_local(std::time::Duration::from_millis(120), move || match weak.upgrade() {
                Some(line) => {
                    line.pulse();
                    glib::ControlFlow::Continue
                }
                None => glib::ControlFlow::Break,
            });
            card.append(&line);
        }
        News::Ready(version, exe) => {
            says(&format!("Version {version} is ready"), "Restart when you are ready.");
            button("Restart", "pill", "update-restart", Box::new(move |a| restart(a, &exe)));
            button("Later", "bare", "update-later", Box::new(later));
        }
        News::Failed(update, why) => {
            says("The update did not install", &format!("{why} You can download it from {}", update.page_url));
            button("Try again", "pill", "update-retry", Box::new(move |a| load(a, update.clone())));
            button("Later", "bare", "update-later", Box::new(later));
        }
    }
    if row.first_child().is_some() {
        card.append(&row);
    }
    Some(card)
}

/// Starts the new program once this one has gone (a second copy would only wake this one), and quits.
fn restart(app: &A, exe: &Path) {
    let wait = r#"while kill -0 "$1" 2>/dev/null; do sleep 0.2; done; exec "$2""#;
    let started = Command::new("sh").args(["-c", wait, "sh", &std::process::id().to_string()]).arg(exe).spawn();
    if started.is_err() {
        toasts::show(app, "The update is installed. Start Tavlane again to use it.", None);
    } else {
        // As closing it does: texts are saved and what was deleted goes.
        app.win.close();
    }
}

fn run(program: &str, args: &[&OsStr]) -> Result<String, String> {
    let output = Command::new(program).args(args).output().map_err(|error| format!("{program}: {error}"))?;
    if output.status.success() {
        Ok(String::from_utf8_lossy(&output.stdout).into_owned())
    } else {
        Err(format!("{program}: {}", String::from_utf8_lossy(&output.stderr).trim()))
    }
}

fn curl(args: &[&str]) -> Result<String, String> {
    let mut all: Vec<&OsStr> = ["--silent", "--show-error", "--location", "--max-time", "300"].map(OsStr::new).into();
    all.extend(args.iter().map(OsStr::new));
    run("curl", &all)
}

fn latest() -> Result<Option<AppUpdate>, String> {
    // The archive holds an x86-64 program.
    if !cfg!(target_arch = "x86_64") {
        return Ok(None);
    }
    let url = latest_release_url();
    let answer = curl(&["--header", "Accept: application/vnd.github+json", "--write-out", "\n%{http_code}", &url])?;
    let (json, code) = answer.rsplit_once('\n').unwrap_or((&answer, ""));
    match code {
        "200" => Ok(newer_release(json.into(), version().into(), ASSET.into())),
        // No release published yet.
        "404" => Ok(None),
        _ => Err(format!("GitHub answered {code}.")),
    }
}

fn install(update: &AppUpdate, exe: &Path) -> Result<(), String> {
    let folder = glib::user_cache_dir().join("Tavlane/update");
    let _ = std::fs::remove_dir_all(&folder);
    std::fs::create_dir_all(&folder).map_err(|error| format!("{}: {error}", folder.display()))?;
    let archive = folder.join(ASSET);
    curl(&["--fail", "--output", &archive.to_string_lossy(), &update.download_url])?;
    replace(&archive, &update.sha256, exe)
}

/// Checks the archive against the release's SHA-256, unpacks it in its folder, and puts its
/// `tavlane` in place of `exe`. A refused or broken archive leaves `exe` as it was.
fn replace(archive: &Path, sha256: &str, exe: &Path) -> Result<(), String> {
    let folder = archive.parent().ok_or("The download has no folder.")?;
    if !sha256.is_empty() {
        let sum = run("sha256sum", &[archive.as_os_str()])?;
        if !sum.split_whitespace().next().is_some_and(|sum| sum.eq_ignore_ascii_case(sha256)) {
            let _ = std::fs::remove_file(archive);
            return Err("The download doesn't match the release's checksum, so it wasn't installed.".into());
        }
    }
    run("tar", &[OsStr::new("-xzf"), archive.as_os_str(), OsStr::new("-C"), folder.as_os_str()])?;
    // A copy beside the old program, then a rename over it: the running one keeps its file until it
    // exits, and a copy that fails halfway changes nothing.
    let staged = exe.with_extension("new");
    std::fs::copy(folder.join("Tavlane/tavlane"), &staged)
        .and_then(|_| std::fs::rename(&staged, exe))
        .map_err(|error| format!("{}: {error}", exe.display()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn only_a_copy_of_the_system_leaves_updates_to_it() {
        assert!(of_system(Path::new("/usr/bin/tavlane")));
        for own in ["/home/ada/.local/bin/tavlane", "/usr/local/bin/tavlane", "/opt/tavlane"] {
            assert!(!of_system(Path::new(own)), "{own}");
        }
    }

    #[test]
    fn an_archive_replaces_the_program_only_when_its_checksum_matches() {
        let folder = std::env::temp_dir().join(format!("tavlane-update-test-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(folder.join("pack/Tavlane")).unwrap();
        std::fs::write(folder.join("pack/Tavlane/tavlane"), "new").unwrap();
        let archive = folder.join(ASSET);
        run(
            "tar",
            &["-czf", archive.to_str().unwrap(), "-C", folder.join("pack").to_str().unwrap(), "Tavlane"]
                .map(OsStr::new),
        )
        .unwrap();
        let sum = run("sha256sum", &[archive.as_os_str()]).unwrap();
        let sum = sum.split_whitespace().next().unwrap().to_uppercase();
        let exe = folder.join("tavlane");
        std::fs::write(&exe, "old").unwrap();

        replace(&archive, &sum, &exe).unwrap();
        assert_eq!(std::fs::read_to_string(&exe).unwrap(), "new");

        std::fs::write(&exe, "old").unwrap();
        assert!(replace(&archive, &"0".repeat(64), &exe).unwrap_err().contains("checksum"));
        assert_eq!(std::fs::read_to_string(&exe).unwrap(), "old");
        assert!(!archive.exists(), "a refused download is deleted");
        let _ = std::fs::remove_dir_all(&folder);
    }
}
