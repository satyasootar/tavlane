//! What asks something: prompts, a project's menu and its deletion, its icon and theme, export, and import.

use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{ImportMode, Project};

use crate::history::counted;
use crate::project_settings::{self, Section};
use crate::theme::Tint;
use crate::ui::{self, Item};
use crate::{A, Over, archive, canvas_edit, layer, pickers, toasts, zoom};

/// A modal window on the page colors; Escape closes it.
pub fn modal(app: &A, title: &str, width: i32) -> (gtk::Window, gtk::Box) {
    let window = gtk::Window::builder()
        .transient_for(&app.win)
        .modal(true)
        .title(title)
        .default_width((f64::from(width) * zoom::now()) as i32)
        .resizable(false)
        .build();
    window.add_css_class("ob-dialog-ob");
    let body = ui::vbox(10);
    body.set_margin_top(16);
    body.set_margin_bottom(16);
    body.set_margin_start(16);
    body.set_margin_end(16);
    window.set_child(Some(&zoom::Zoom::new(&body)));
    let keys = gtk::EventControllerKey::new();
    let weak = window.downgrade();
    keys.connect_key_pressed(move |_, key, _, _| {
        if key == gdk::Key::Escape
            && let Some(window) = weak.upgrade()
        {
            window.close();
            return glib::Propagation::Stop;
        }
        glib::Propagation::Proceed
    });
    window.add_controller(keys);
    (window, body)
}

/// Cancel and the main button, right-aligned.
pub fn buttons(window: &gtk::Window, action: &str, f: impl Fn() + 'static) -> gtk::Box {
    let row = ui::hbox(8);
    row.set_margin_top(6);
    row.append(&ui::spacer());
    let weak = window.downgrade();
    row.append(&ui::text_button("Cancel", "pill", move || {
        if let Some(window) = weak.upgrade() {
            window.close();
        }
    }));
    row.append(&ui::text_button(action, "pill primary", f));
    row
}

/// Asks before something that can't be undone. The keyboard is on Cancel.
pub fn confirm(app: &A, message: &str, detail: &str, action: &str, f: impl Fn() + 'static) {
    confirm_or(app, message, detail, action, None, f);
}

/// What a milder way is called, and what it does.
pub type Instead<'a> = (&'a str, Box<dyn Fn()>);

/// The same with a milder way at the left, like Archive instead.
pub fn confirm_or(
    app: &A,
    message: &str,
    detail: &str,
    action: &str,
    instead: Option<Instead>,
    f: impl Fn() + 'static,
) {
    let window = layer::frame(380);
    window.add_css_class("ob-ask");
    window.set_widget_name("confirmation");
    window.append(&ui::wrapped(message, "title", 1));
    window.append(&ui::wrapped(detail, "dim", 1));
    let row = ui::hbox(8);
    let button = |text: &str, class: &str, name: &str, run: Box<dyn Fn()>| {
        let a = app.clone();
        let button = ui::text_button(text, class, move || {
            layer::close(&a);
            run();
        });
        button.set_widget_name(name);
        button
    };
    if let Some((text, run)) = instead {
        row.append(&button(text, "bare out", "confirmation-instead", run));
    }
    row.append(&ui::spacer());
    let cancel = button("Cancel", "pill", "confirmation-cancel", Box::new(|| {}));
    row.append(&cancel);
    row.append(&button(action, "pill danger", "confirmation-confirm", Box::new(f)));
    window.append(&row);
    layer::open(app, &window, || {});
    cancel.grab_focus();
}

/// A text two changed at once, for the person to pick one.
pub struct Clash {
    pub title: String,
    pub help: String,
    pub mine: String,
    pub theirs: String,
    /// `claude, 1 minute ago`.
    pub who: String,
    /// Hears whether mine is kept.
    pub done: Box<dyn Fn(bool)>,
}

/// Shows both texts; nothing is written until one is picked. Several wait for each other.
pub fn pick_text(app: &A, clash: Clash) {
    app.clashes.borrow_mut().push_back(clash);
    if !layer::is_firm(app) {
        next_clash(app);
    }
}

fn next_clash(app: &A) {
    let Some(clash) = app.clashes.borrow_mut().pop_front() else { return };
    let window = layer::frame(380);
    window.add_css_class("ob-ask");
    window.set_widget_name("conflict");
    window.append(&ui::wrapped(&clash.title, "title", 1));
    window.append(&ui::wrapped(&clash.help, "dim", 1));
    let versions = ui::vbox(8);
    let version = |who: &str, text: &str, name: &str| {
        let both = ui::vbox(2);
        both.append(&ui::lbl(who, "faint small"));
        let words =
            ui::wrapped(if text.is_empty() { "Empty" } else { text }, if text.is_empty() { "faint" } else { "" }, 1);
        let room = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .propagate_natural_height(true)
            .max_content_height(140)
            .child(&words)
            .build();
        both.append(&room);
        let button = gtk::ToggleButton::new();
        button.set_child(Some(&both));
        button.set_css_classes(&["ob-start"]);
        button.set_widget_name(name);
        versions.append(&button);
        button
    };
    let mine = version("Yours", &clash.mine, "conflict-mine");
    let theirs = version(&clash.who, &clash.theirs, "conflict-theirs");
    theirs.set_group(Some(&mine));
    mine.set_active(true);
    window.append(&versions);
    let row = ui::hbox(8);
    row.append(&ui::spacer());
    let (a, both) = (app.clone(), format!("{}\n\n{}", clash.mine, clash.theirs));
    let copy = ui::text_button("Copy both", "bare", || {});
    copy.connect_clicked(move |copy| {
        a.win.clipboard().set_text(&both);
        copy.set_label("Both versions copied");
    });
    row.append(&copy);
    let keep = ui::text_button("Keep mine", "pill primary", || {});
    keep.set_widget_name("conflict-keep");
    row.append(&keep);
    window.append(&row);
    let button = keep.clone();
    mine.connect_toggled(move |mine| button.set_label(if mine.is_active() { "Keep mine" } else { "Keep theirs" }));
    let a = app.clone();
    keep.connect_clicked(move |_| {
        let own = mine.is_active();
        layer::close(&a);
        (clash.done)(own);
        next_clash(&a);
    });
    layer::ask(app, &window, || {});
    keep.grab_focus();
}

/// Asks for one line of text; empty answers are dropped.
pub fn prompt(app: &A, title: &str, initial: &str, f: impl Fn(String) + 'static) {
    let (window, body) = modal(app, title, 360);
    let entry = gtk::Entry::new();
    entry.set_text(initial);
    body.append(&entry);
    let (weak, field) = (window.downgrade(), entry.clone());
    let submit = Rc::new(move || {
        let text = field.text().trim().to_string();
        if let Some(window) = weak.upgrade() {
            window.close();
        }
        if !text.is_empty() {
            f(text);
        }
    });
    let on_enter = submit.clone();
    entry.connect_activate(move |_| on_enter());
    body.append(&buttons(&window, "OK", move || submit()));
    window.present();
}

/// The icon picker for a stored project: every pick saves at once.
pub fn change_icon(app: &A, anchor: &impl IsA<gtk::Widget>, side: gtk::PositionType, project: &Project) {
    let (a, pid) = (app.clone(), project.id.clone());
    pickers::icon_picker(anchor, side, &project.icon, move |icon| {
        // The project as it is now: its name or theme may have changed while the picker was open.
        let stored = a.st.borrow().projects.iter().find(|p| p.id == pid).cloned();
        if let Some(stored) = stored {
            a.act(a.store.update_project(Project { icon: icon.to_string(), ..stored }));
        }
    });
}

/// The theme editor beside the sidebar: the window shows every change, and closing it saves.
pub fn edit_theme(app: &A, project: &Project) {
    let (a, b, pid) = (app.clone(), app.clone(), project.id.clone());
    let anchor = &app.sidebar;
    let c = app.clone();
    let scope: Rc<dyn Fn(Tint)> = Rc::new(move |tint| {
        c.st.borrow_mut().tint = tint;
        c.save_settings();
        c.restyle();
    });
    pickers::theme_editor(
        anchor,
        gtk::PositionType::Right,
        project.clone(),
        Some((app.st.borrow().tint, scope)),
        move |draft| {
            a.preview.replace(Some(draft.clone()));
            a.restyle();
        },
        move |draft| {
            b.preview.take();
            let stored = b.st.borrow().projects.iter().find(|p| p.id == pid).cloned();
            match (draft, stored) {
                (Some(draft), Some(stored)) => {
                    b.act(b.store.update_project(Project {
                        theme_colors: draft.theme_colors.clone(),
                        theme_mode: draft.theme_mode,
                        theme_intensity: draft.theme_intensity,
                        theme_grain: draft.theme_grain,
                        ..stored
                    }));
                }
                _ => b.restyle(),
            }
        },
    );
}

/// The one project menu, for the page header and a right-click on a project in the bottom bar.
pub fn project_items(app: &A, project: &Project) -> Vec<Item> {
    let mut items = Vec::new();
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Change Icon…", move || {
        let anchor = if a.sidebar.is_visible() { &a.sidebar } else { &a.page };
        change_icon(&a, anchor, gtk::PositionType::Right, &p);
    }));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Edit Theme…", move || edit_theme(&a, &p)));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Project Settings…", move || project_settings::open(&a, &p.id, Section::Details)));
    let (at, count) = {
        let s = app.st.borrow();
        (s.projects.iter().position(|p| p.id == project.id).unwrap_or(0), s.projects.len())
    };
    for (title, to) in [("Move left", at.wrapping_sub(1)), ("Move right", at + 1)] {
        if to < count {
            let (a, pid) = (app.clone(), project.id.clone());
            items.push(ui::item(title, move || {
                a.act(a.store.move_project(pid.clone(), to as u32));
            }));
        }
    }
    let a = app.clone();
    items.push(ui::item("Archive", move || archive::open(&a, archive::Show::Everything)));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Export project…", move || export(&a, Some(p.clone()))));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Archive project", move || archive_project(&a, &p)));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Delete project…", move || delete_project(&a, &p)));
    items
}

pub fn archive_project(app: &A, project: &Project) {
    if app.act(app.store.set_project_archived(project.id.clone(), true)).is_none() {
        return;
    }
    app.close_over();
    let (a, id) = (app.clone(), project.id.clone());
    let undo = move || {
        if a.act(a.store.set_project_archived(id.clone(), false)).is_some() {
            a.open_project(&id);
        }
    };
    toasts::show(app, &format!("{} is archived", project.name), Some(Box::new(undo)));
}

/// What is deleted with a project, archived tasks too: `8 tasks and 2 design pages go`.
pub fn goes(app: &A, project: &Project) -> String {
    let count = |tasks: Result<Vec<_>, _>| tasks.map_or(0, |tasks| tasks.len());
    let tasks = count(app.store.tasks(project.id.clone())) + count(app.store.archived_tasks(project.id.clone()));
    let pages = canvas_edit::pages(&app.store, &project.id).len();
    let and = if pages > 0 { format!(" and {}", counted(pages as i64, "design page")) } else { String::new() };
    format!("{}{and} {}", counted(tasks as i64, "task"), if tasks + pages == 1 { "goes" } else { "go" })
}

/// Asks for the project's key, since nothing brings a deleted project back.
pub fn delete_project(app: &A, project: &Project) {
    let window = layer::frame(440);
    window.add_css_class("ob-ask");
    window.set_widget_name("project-delete-dialog");
    window.append(&ui::wrapped(&format!("Delete {}?", project.name), "h2", 1));
    let key = project.key.clone();
    let says = format!("{} with it. This cannot be undone. Type {key} to confirm.", goes(app, project));
    window.append(&ui::wrapped(&says, "dim", 1));
    let field = gtk::Entry::new();
    field.set_placeholder_text(Some(&key));
    field.set_widget_name("project-delete-key");
    field.set_css_classes(&["ob-tall", "ob-key"]);
    field.update_property(&[gtk::accessible::Property::Label(&format!("Type {key} to confirm"))]);
    window.append(&field);
    let missing = ui::wrapped(&format!("Type {key} to delete it."), "late small", 1);
    missing.set_visible(false);
    window.append(&missing);
    let row = ui::hbox(8);
    let (a, own) = (app.clone(), project.clone());
    let first = ui::text_button("Export first", "bare out", move || export(&a, Some(own.clone())));
    first.set_widget_name("project-delete-export");
    row.append(&first);
    row.append(&ui::spacer());
    let a = app.clone();
    row.append(&ui::text_button("Cancel", "pill", move || {
        layer::close(&a);
    }));
    let (a, id, typed) = (app.clone(), project.id.clone(), field.clone());
    let under = missing.clone();
    let delete = Rc::new(move || {
        if !typed.text().trim().eq_ignore_ascii_case(&key) {
            under.set_visible(true);
            typed.grab_focus();
            return;
        }
        layer::close(&a);
        if a.act(a.store.delete_project(id.clone())).is_some() && matches!(a.st.borrow().over, Some(Over::Project(_))) {
            a.close_over();
        }
    });
    let run = delete.clone();
    let button = ui::text_button("Delete project", "pill danger", move || run());
    button.set_widget_name("project-delete-confirm");
    row.append(&button);
    window.append(&row);
    field.connect_activate(move |_| delete());
    field.connect_changed(move |_| missing.set_visible(false));
    layer::open(app, &window, || {});
    field.grab_focus();
}

pub fn export(app: &A, project: Option<Project>) {
    let name = project.as_ref().map(|p| format!("Tavlane {}.json", p.key)).unwrap_or("Tavlane.json".into());
    let dialog = gtk::FileDialog::builder().title("Export").initial_name(name).build();
    let a = app.clone();
    dialog.save(Some(&app.win), gio::Cancellable::NONE, move |file| {
        let Some(path) = file.ok().and_then(|f| f.path()) else { return };
        let json = match &project {
            Some(p) => a.store.export_project_json(p.id.clone()),
            None => a.store.export_json(),
        };
        match json {
            Ok(json) => {
                if let Err(error) = std::fs::write(&path, json) {
                    a.error(&format!("Couldn't write {}: {error}", path.display()));
                }
            }
            Err(error) => a.error(&error.to_string()),
        }
    });
}

pub fn import(app: &A) {
    let dialog = gtk::FileDialog::builder().title("Import").build();
    let a = app.clone();
    dialog.open(Some(&app.win), gio::Cancellable::NONE, move |file| {
        let Some(path) = file.ok().and_then(|f| f.path()) else { return };
        let json = match std::fs::read_to_string(&path) {
            Ok(json) => json,
            Err(error) => return a.error(&format!("Couldn't read {}: {error}", path.display())),
        };
        bring_in(&a, json, || {});
    });
}

/// Asks how an export's items come in, brings them in, and then runs `then`.
pub fn bring_in(app: &A, json: String, then: impl Fn() + 'static) {
    let a = app.clone();
    let run = move |mode| {
        // Replace can't be undone from the app: keep what was here first, or don't replace.
        if mode == ImportMode::Replace && !a.write_backup("before import") {
            return a.error("Couldn't write a backup first, so nothing was replaced.");
        }
        if let Some(summary) = a.act(a.store.import_json(json.clone(), mode)) {
            let projects = counted(i64::from(summary.projects), "project");
            toasts::show(&a, &format!("Imported {projects} and {}", counted(i64::from(summary.tasks), "task")), None);
            then();
        }
    };
    // Nothing is here yet that could be replaced.
    if app.st.borrow().projects.is_empty() {
        return run(ImportMode::Merge);
    }
    let ask = gtk::AlertDialog::builder()
        .message("Import this file?")
        .detail("Merge adds its items and overwrites items with the same id. Replace deletes everything here first.")
        .buttons(["Cancel", "Merge", "Replace everything"])
        .cancel_button(0)
        .default_button(1)
        .modal(true)
        .build();
    ask.choose(Some(&app.win), gio::Cancellable::NONE, move |choice| match choice {
        Ok(1) => run(ImportMode::Merge),
        Ok(2) => run(ImportMode::Replace),
        _ => {}
    });
}
