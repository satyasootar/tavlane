//! The moments between pages, one pattern each: nothing here yet, and a store that can't be opened. All
//! reads are local and quick, so there are no grey bars for waiting.

use std::path::{Path, PathBuf};

use gtk::prelude::*;
use gtk::{gio, glib};
use gtk4 as gtk;
use tavlane_core::{CoreError, ImportMode, Project, ProjectStore};

use crate::ui::{self, Rgb};
use crate::{A, Filter, build, new_task, theme, toasts, wrap};

/// A tile with an icon, one line, a line or two of help, and what to do about it.
pub fn empty(icon: &'static str, line: &str, help: &str, actions: &[gtk::Button]) -> gtk::Box {
    let column = ui::vbox(6);
    column.add_css_class("ob-nothing");
    column.set_halign(gtk::Align::Center);
    column.set_valign(gtk::Align::Center);
    let tile = ui::hbox(0);
    tile.add_css_class("ob-nothing-tile");
    let drawn = ui::glyph(ui::Glyph::Icon(icon), 20);
    drawn.set_hexpand(true);
    drawn.set_halign(gtk::Align::Center);
    tile.append(&drawn);
    tile.set_halign(gtk::Align::Center);
    column.append(&tile);
    for (text, class) in [(line, "nothing-line"), (help, "dim")] {
        let words = ui::wrapped(text, class, 46);
        words.set_justify(gtk::Justification::Center);
        words.set_xalign(0.5);
        words.set_halign(gtk::Align::Center);
        words.set_visible(!text.is_empty());
        column.append(&words);
    }
    if !actions.is_empty() {
        let row = wrap::row(8);
        row.set_halign(gtk::Align::Center);
        row.set_margin_top(10);
        actions.iter().for_each(|action| row.append(action));
        column.append(&row);
    }
    column
}

/// A button with an icon before its words.
pub fn action(icon: &'static str, text: &str, class: &str, run: impl Fn() + 'static) -> gtk::Button {
    let inside = ui::hbox(6);
    inside.append(&ui::icon(icon));
    inside.append(&ui::lbl(text, ""));
    ui::button(&inside, class, "", run)
}

/// What an AI needs to plan a project: `ProjectOverview.PlanRequest` of the Windows app.
fn plan_request(project: &Project, repository: Option<&str>) -> String {
    let Project { name, key, .. } = project;
    let look = repository.map_or("Ask me about the project where you can't tell.".into(), |path| {
        format!("Then look at the repository: {path}")
    });
    format!(
        "Plan the project \"{name}\" ({key}) in Tavlane and add its tasks.
Read the project first: tavlane handoff {key}
{look}
Show me the plan as a short list and wait for my yes. Then add each task: tavlane add {key} \"<title>\" --notes \"<what to do, and when it is done>\" --status todo
Keep a task small enough to finish in one sitting, and put the first ones to do at the top."
    )
}

pub fn no_tasks(app: &A) -> gtk::Box {
    let (a, b) = (app.clone(), app.clone());
    let new = action("plus", "New task", "pill primary", move || new_task::open(&a, None));
    new.set_widget_name("empty-new-task");
    let copy = action("copy", "Copy prompt for AI", "pill", move || {
        let Some(project) = b.project() else { return };
        let path = b.store.project_repository(project.id.clone()).ok().flatten();
        b.win.clipboard().set_text(&plan_request(&project, path.as_deref()));
        toasts::show(&b, "Prompt copied. Paste it into any AI.", None);
    });
    copy.set_widget_name("empty-copy-prompt");
    let help = "Write the first one yourself, or ask your AI to plan the project and add them.";
    empty("tasks", "No tasks yet", help, &[new, copy])
}

/// Nothing fits the filter. The label is the line that says how many tasks there are.
pub fn no_match(app: &A) -> gtk::Box {
    let a = app.clone();
    let clear = ui::text_button("Clear the filter", "pill", move || {
        a.st.borrow_mut().filter = Filter::default();
        a.refresh();
    });
    clear.set_widget_name("empty-clear-filter");
    empty("filter", "Nothing matches", "Clear the filter to see all tasks.", &[clear])
}

// ---- a store that can't be opened ----

fn backups(store: &str) -> Vec<PathBuf> {
    let folder = Path::new(store).with_file_name("Backups");
    let files = std::fs::read_dir(folder).into_iter().flatten().flatten().map(|file| file.path());
    let mut files: Vec<PathBuf> = files.filter(|file| file.extension().is_some_and(|end| end == "json")).collect();
    files.sort();
    files.reverse();
    files
}

/// Makes a new store from a backup. The file that can't be opened is renamed and kept beside it.
fn restore(store: &str, backup: &Path, now: &str) -> Result<(), CoreError> {
    let fresh = format!("{store}.restoring");
    let parts = ["", "-wal", "-shm"];
    let there = |path: &str| Path::new(path).exists();
    // What a restore that didn't finish left behind.
    for part in parts.iter().filter(|part| there(&format!("{fresh}{part}"))) {
        std::fs::remove_file(format!("{fresh}{part}"))?;
    }
    let json = std::fs::read_to_string(backup)?;
    // Closed again as it is dropped, before its file moves.
    ProjectStore::open(fresh.clone())?.import_json(json, ImportMode::Replace)?;
    for (from, to) in [(store, format!("{store}.unreadable-{now}").as_str()), (&fresh, store)] {
        for part in parts.iter().filter(|part| there(&format!("{from}{part}"))) {
            std::fs::rename(format!("{from}{part}"), format!("{to}{part}"))?;
        }
    }
    Ok(())
}

/// The window in place of the app's: where the data is, what went wrong, and the ways out. Nothing here
/// deletes anything.
pub fn failed(application: &gtk::Application, path: &str, problem: &str) {
    let dark = gtk::Settings::default().is_some_and(|s| s.is_gtk_application_prefer_dark_theme());
    ui::set_look(dark, Rgb::token("blue"));
    let css = gtk::CssProvider::new();
    css.load_from_string(&theme::stylesheet(None, dark, Rgb::token("blue"), theme::Tint::Off));
    if let Some(display) = gtk::gdk::Display::default() {
        gtk::style_context_add_provider_for_display(&display, &css, gtk::STYLE_PROVIDER_PRIORITY_USER + 1);
    }
    let win = gtk::ApplicationWindow::builder()
        .application(application)
        .title("Tavlane")
        .default_width(900)
        .default_height(600)
        .build();
    win.add_css_class("ob-ob");
    let again = {
        let (application, win) = (application.clone(), win.clone());
        move || {
            // The new window first: without one the app would end.
            build(&application);
            win.destroy();
        }
    };
    let says = ui::wrapped(problem, "dim small", 80);
    says.set_selectable(true);
    says.set_justify(gtk::Justification::Center);
    let try_again = ui::text_button("Try again", "pill primary", again.clone());
    let (folder, own) = (gio::File::for_path(path), win.clone());
    let open = ui::text_button("Open the folder", "pill", move || {
        let launcher = gtk::FileLauncher::new(Some(&folder));
        launcher.open_containing_folder(Some(&own), gio::Cancellable::NONE, |_| {});
    });
    let mut actions = vec![try_again.clone(), open];
    let files = backups(path);
    if !files.is_empty() {
        let restores = ui::text_button("Restore a backup", "pill", || {});
        let (store, told) = (path.to_string(), says.clone());
        restores.connect_clicked(move |button| {
            let items = files.iter().map(|file| {
                let (store, file, told, again) = (store.clone(), file.clone(), told.clone(), again.clone());
                let name = file.file_stem().unwrap_or_default().to_string_lossy().into_owned();
                ui::item(&name, move || {
                    let now = glib::DateTime::now_local().and_then(|now| now.format("%Y-%m-%dT%H-%M-%S"));
                    match restore(&store, &file, &now.unwrap_or_default()) {
                        Ok(()) => again(),
                        Err(error) => told.set_text(&error.to_string()),
                    }
                })
            });
            ui::context_menu(button, 0.0, f64::from(button.height()), items.collect());
        });
        actions.push(restores);
    }
    let help = "Nothing was changed. If it is on a drive that is not connected, connect it and try again.";
    let page = empty("alert", "Your data could not be opened", help, &actions);
    page.set_vexpand(true);
    let place = ui::wrapped(path, "mono dim small", 80);
    place.set_selectable(true);
    place.set_margin_top(18);
    let kept = if actions.len() > 2 {
        "Restoring a backup starts a new data file. The one that can't be opened is kept beside it."
    } else {
        "There is no backup beside it."
    };
    for line in [&place, &says, &ui::wrapped(kept, "faint small", 80)] {
        line.set_halign(gtk::Align::Center);
        page.append(line);
    }
    win.set_child(Some(&page));
    win.present();
    try_again.grab_focus();
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_backup_takes_the_place_of_a_store_that_cannot_be_read() {
        let folder = std::env::temp_dir().join(format!("tavlane-restore-{}", std::process::id()));
        std::fs::create_dir_all(folder.join("Backups")).unwrap();
        let store = folder.join("s.sqlite").to_string_lossy().into_owned();
        std::fs::write(&store, "not a store at all, only some text that is long enough to be read as one").unwrap();
        let backup = folder.join("Backups/Tavlane 2026-12-30.json");
        std::fs::write(&backup, include_str!("../../samples/sample-data.json")).unwrap();
        assert!(ProjectStore::open(store.clone()).is_err());
        assert_eq!(backups(&store), std::slice::from_ref(&backup));
        restore(&store, &backup, "now").unwrap();
        assert!(!ProjectStore::open(store.clone()).unwrap().projects(true).unwrap().is_empty());
        assert!(Path::new(&format!("{store}.unreadable-now")).exists());
        std::fs::remove_dir_all(&folder).unwrap();
    }
}
