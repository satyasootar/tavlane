//! Everything that opens over the window: prompts, the work item and project forms, Settings,
//! the Ctrl K bar, export, and import.

use std::cell::RefCell;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{ImportMode, NewProject, Project, ThemeMode};

use crate::theme::Tint;
use crate::ui::{self, Item};
use crate::{A, View, pickers};

/// The accent colors of Settings, as in the Mac app.
/// A modal window on the page colors; Escape closes it.
pub fn modal(app: &A, title: &str, width: i32) -> (gtk::Window, gtk::Box) {
    let window = gtk::Window::builder()
        .transient_for(&app.win)
        .modal(true)
        .title(title)
        .default_width(width)
        .resizable(false)
        .build();
    window.add_css_class("ob-dialog-ob");
    let body = ui::vbox(10);
    body.set_margin_top(16);
    body.set_margin_bottom(16);
    body.set_margin_start(16);
    body.set_margin_end(16);
    window.set_child(Some(&body));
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

fn field(title: &str, value: &impl IsA<gtk::Widget>) -> gtk::Box {
    let row = ui::hbox(10);
    let label = ui::lbl(title, "dim");
    label.set_width_chars(10);
    row.append(&label);
    value.set_hexpand(true);
    row.append(value);
    row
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

pub fn confirm(app: &A, message: &str, detail: &str, action: &str, f: impl Fn() + 'static) {
    let dialog = gtk::AlertDialog::builder()
        .message(message)
        .detail(detail)
        .buttons(["Cancel", action])
        .cancel_button(0)
        .default_button(0)
        .modal(true)
        .build();
    dialog.choose(Some(&app.win), gio::Cancellable::NONE, move |choice| {
        if choice == Ok(1) {
            f();
        }
    });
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

/// The project form: name, key, icon, and theme. `None` makes a new project, which starts as the
/// Mac app's does: a folder icon, the next color in the rotation, and the theme at half strength.
pub fn edit_project(app: &A, project: Option<Project>) {
    let is_new = project.is_none();
    let (window, body) = modal(app, if is_new { "New project" } else { "Project settings" }, 440);
    let draft = Rc::new(RefCell::new(project.unwrap_or_else(|| Project {
        id: String::new(),
        name: String::new(),
        notes: String::new(),
        archived: false,
        sort_order: 0,
        created_at: 0,
        key: String::new(),
        icon: "folder".into(),
        color: ui::TOKENS[app.st.borrow().projects.len() % ui::TOKENS.len()].into(),
        theme_colors: Vec::new(),
        theme_mode: ThemeMode::Auto,
        theme_intensity: 50,
        theme_grain: 0,
    })));
    let name = gtk::Entry::new();
    name.set_text(&draft.borrow().name);
    let key = gtk::Entry::new();
    key.set_text(&draft.borrow().key);
    key.set_placeholder_text(Some("From the name, like WEB"));
    key.set_max_length(5);
    body.append(&field("Name", &name));
    body.append(&field("Key", &key));

    // Icon and theme open the same pickers as the page; here they change the draft until Save.
    let looks = ui::hbox(8);
    let icon = gtk::Button::new();
    icon.set_child(Some(&ui::project_icon(&draft.borrow().icon, 24)));
    icon.add_css_class("ob-pill");
    icon.set_tooltip_text(Some("Change Icon…"));
    let d = draft.clone();
    icon.connect_clicked(move |button| {
        let (d, shown) = (d.clone(), button.clone());
        let current = d.borrow().icon.clone();
        pickers::icon_picker(button, gtk::PositionType::Bottom, &current, move |picked| {
            d.borrow_mut().icon = picked.to_string();
            shown.set_child(Some(&ui::project_icon(picked, 24)));
        });
    });
    looks.append(&icon);
    let theme = gtk::Button::with_label("Edit Theme…");
    theme.add_css_class("ob-pill");
    let (a, d) = (app.clone(), draft.clone());
    theme.connect_clicked(move |button| {
        let (a, d) = (a.clone(), d.clone());
        let current = d.borrow().clone();
        pickers::theme_editor(
            button,
            gtk::PositionType::Right,
            current,
            None,
            move |edited| {
                {
                    let mut d = d.borrow_mut();
                    d.theme_colors = edited.theme_colors.clone();
                    (d.theme_mode, d.theme_intensity, d.theme_grain) =
                        (edited.theme_mode, edited.theme_intensity, edited.theme_grain);
                }
                a.preview.replace(Some(d.borrow().clone()));
                a.restyle();
            },
            |_| {},
        );
    });
    looks.append(&theme);
    looks.append(&ui::spacer());
    body.append(&field("Look", &looks));

    // The window shows the draft's theme while the form is open, saved or not.
    let a = app.clone();
    window.connect_close_request(move |_| {
        a.preview.take();
        a.restyle();
        glib::Propagation::Proceed
    });

    let (a, weak, name_field) = (app.clone(), window.downgrade(), name.clone());
    let save = Rc::new(move || {
        let draft =
            Project { name: name_field.text().to_string(), key: key.text().to_string(), ..draft.borrow().clone() };
        let saved = if is_new {
            a.store.create_project_from(NewProject {
                name: draft.name,
                key: draft.key,
                icon: draft.icon,
                color: draft.color,
                theme_colors: draft.theme_colors,
                theme_mode: draft.theme_mode,
                theme_intensity: draft.theme_intensity,
                theme_grain: draft.theme_grain,
            })
        } else {
            a.store.update_project(draft)
        };
        if let Some(saved) = a.act(saved) {
            a.open_project(&saved.id);
            if let Some(window) = weak.upgrade() {
                window.close();
            }
        }
    });
    let on_enter = save.clone();
    name.connect_activate(move |_| on_enter());
    body.append(&buttons(&window, if is_new { "Create" } else { "Save" }, move || save()));
    window.present();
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
    items.push(ui::item("Project Settings…", move || edit_project(&a, Some(p.clone()))));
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
    let (a, pid) = (app.clone(), project.id.clone());
    items.push(ui::item("Archived work items", move || {
        a.open_project(&pid);
        a.go(View::Archived);
    }));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Export project…", move || export(&a, Some(p.clone()))));
    let (a, pid) = (app.clone(), project.id.clone());
    items.push(ui::item("Archive project", move || {
        a.act(a.store.set_project_archived(pid.clone(), true));
    }));
    let (a, p) = (app.clone(), project.clone());
    items.push(ui::item("Delete project…", move || {
        let (b, pid) = (a.clone(), p.id.clone());
        confirm(
            &a,
            &format!("Delete “{}”?", p.name),
            "The project and all of its work items are deleted. This can't be undone.",
            "Delete",
            move || {
                b.act(b.store.delete_project(pid.clone()));
            },
        );
    }));
    items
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
        let ask = gtk::AlertDialog::builder()
            .message("Import this file?")
            .detail(
                "Merge adds its items and overwrites items with the same id. Replace deletes everything here first.",
            )
            .buttons(["Cancel", "Merge", "Replace everything"])
            .cancel_button(0)
            .default_button(1)
            .modal(true)
            .build();
        let b = a.clone();
        ask.choose(Some(&a.win), gio::Cancellable::NONE, move |choice| {
            let mode = match choice {
                Ok(1) => ImportMode::Merge,
                Ok(2) => ImportMode::Replace,
                _ => return,
            };
            // Replace can't be undone from the app: keep what was here first, or don't replace.
            if mode == ImportMode::Replace && !b.write_backup("before import") {
                return b.error("Couldn't write a backup first, so nothing was replaced.");
            }
            if let Some(summary) = b.act(b.store.import_json(json.clone(), mode)) {
                b.error(&format!("Imported {} projects and {} work items.", summary.projects, summary.tasks));
            }
        });
    });
}
