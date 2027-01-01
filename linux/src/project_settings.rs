//! Everything about one project: a page over the project's own, in the frame Settings have. Every change
//! saves as it is made. One row at a time turns into its editor (`editing`); what is typed is kept in
//! `drafts` until it is saved, so drawing the page again, or a change the core refuses, loses none of it.
//! The page isn't drawn again under a field that is typed in. The texts and rules are the Windows app's.

use std::cell::{Cell, RefCell};
use std::collections::HashMap;
use std::path::Path;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{cairo, gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{CoreError, Lane, Project, ProjectAgent, TaskLabel, TaskStatus};

use crate::history::{self, counted};
use crate::settings::{self, Group, help};
use crate::ui::{self, Glyph, Rgb};
use crate::{A, Filter, Over, board, dialogs, overview, toasts};

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum Section {
    #[default]
    Details,
    Columns,
    Labels,
    Repository,
    Agents,
    Danger,
}

pub const SECTIONS: [(Section, Group); 6] = [
    (Section::Details, ("details", "Details", "sliders")),
    (Section::Columns, ("columns", "Board columns", "kanban")),
    (Section::Labels, ("labels", "Labels", "tag")),
    (Section::Repository, ("repository", "Repository", "folder")),
    (Section::Agents, ("agents", "Agents", "spark")),
    (Section::Danger, ("danger", "Archive or delete", "archive")),
];

/// What a board lane can count as, in the order of the board.
const KINDS: [(TaskStatus, &str); 3] =
    [(TaskStatus::Todo, "To Do"), (TaskStatus::Doing, "In Progress"), (TaskStatus::Done, "Done")];

/// A label's colors, by the name the store keeps.
const COLORS: [(&str, &str); 8] = [
    ("blue", "Blue"),
    ("teal", "Teal"),
    ("green", "Green"),
    ("yellow", "Amber"),
    ("orange", "Orange"),
    ("red", "Red"),
    ("pink", "Pink"),
    ("purple", "Violet"),
];

const NAME: &str = "project-settings-name";
const KEY: &str = "project-settings-key";
const LEAD: &str = "project-settings-description";
const LABEL: &str = "label-name";
const COLUMN: &str = "column-name";
const REPOSITORY: &str = "repository";
const NO_NAME: &str = "Write a name first.";

/// The row that is an editor now, by its id; an empty id is a new one.
#[derive(Clone, Debug, PartialEq, Default)]
enum Editing {
    #[default]
    None,
    Label(String),
    Lane(String),
    /// A lane that is deleted once it is said where its tasks go.
    Drop(String),
}

#[derive(Default)]
pub struct Page {
    room: gtk::Box,
    pid: RefCell<String>,
    stamp: RefCell<String>,
    editing: RefCell<Editing>,
    drafts: RefCell<HashMap<&'static str, String>>,
    /// What the core said about a field, and the line under it that says so.
    errors: RefCell<HashMap<&'static str, String>>,
    says: RefCell<HashMap<&'static str, gtk::Label>>,
    color: RefCell<String>,
    kind: Cell<Option<TaskStatus>>,
    target: RefCell<String>,
    /// Drawn again even under a typed field, with the keyboard on this control after it.
    focus: RefCell<Option<String>>,
    /// The lane that is dragged.
    held: RefCell<Option<String>>,
}

/// Opens the page of a project at a section.
pub fn open(app: &A, pid: &str, section: Section) {
    if app.st.borrow().pid != pid {
        app.open_project(pid);
    }
    app.open_over(Over::Project(section));
}

/// The same for the open project, for a command.
pub fn open_at(app: &A, section: Section) {
    let pid = app.st.borrow().pid.clone();
    open(app, &pid, section);
}

fn now(app: &A) -> Option<Rc<Page>> {
    app.project_page.borrow().clone()
}

/// The project as the store has it: what is loaded is a moment older.
fn stored(app: &A, pid: &str) -> Option<Project> {
    app.store.projects(true).unwrap_or_default().into_iter().find(|project| project.id == pid)
}

fn refusal<T>(app: &A, result: Result<T, CoreError>) -> Option<String> {
    app.refresh();
    result.err().map(|error| error.to_string())
}

/// Draws the section again, with the keyboard on `focus`.
fn redraw(app: &A, focus: &str) {
    now(app).inspect(|page| drop(page.focus.replace(Some(focus.into()))));
    app.refresh();
}

/// Writes a name or a description that is still being typed.
pub fn save(app: &A) {
    if let Some(page) = now(app) {
        save_name(app, &page);
        save_lead(app, &page);
    }
}

pub fn build(app: &A) {
    let (section, pid) = {
        let s = app.st.borrow();
        let Some(Over::Project(section)) = s.over else { return };
        (section, s.pid.clone())
    };
    let page = now(app).unwrap_or_else(|| {
        let (root, room) = settings::frame(
            &ui::lbl("Project settings", "strong"),
            Some(ui::lbl("Changes save as you make them", "faint small").upcast_ref()),
        );
        app.over_page.append(&root);
        let page = Rc::new(Page { room, ..Page::default() });
        app.project_page.replace(Some(page.clone()));
        page
    });
    let at = format!("{pid} {section:?}");
    let other = *page.pid.borrow() != at;
    if other {
        // What was typed in the section that goes is written as its field loses the keyboard.
        app.let_go(&page.room);
        page.forget();
        page.drafts.borrow_mut().clear();
        page.errors.borrow_mut().clear();
        page.pid.replace(at);
        app.adjustment("project-settings").set_value(0.0);
    }
    let inside = gtk::prelude::RootExt::focus(&app.win).filter(|now| now.is_ancestor(&page.room));
    let typing = inside.as_ref().is_some_and(|now| now.is::<gtk::Text>() || now.is::<gtk::TextView>());
    let stamp = page.stamp(app, section);
    let wanted = page.focus.borrow().is_some();
    if !other && !wanted && (typing || *page.stamp.borrow() == stamp) {
        return;
    }
    page.stamp.replace(stamp);
    let focus = page.focus.take().or_else(|| inside.map(|now| now.widget_name().to_string()));
    app.let_go(&page.room);
    page.says.borrow_mut().clear();
    let Some(project) = app.project() else { return };
    let content = ui::vbox(0);
    if other {
        content.add_css_class("ob-swap");
    }
    let (_, (id, title, _)) = SECTIONS.iter().find(|(own, _)| *own == section).unwrap_or(&SECTIONS[0]);
    let heading = ui::lbl(title, "h2");
    content.append(&heading);
    match section {
        Section::Details => page.details(app, &project, &content),
        Section::Columns => page.columns(app, &content),
        Section::Labels => page.labels(app, &content),
        Section::Repository => page.repository(app, &project, &content),
        Section::Agents => agents(app, &project, &content),
        Section::Danger => danger(app, &project, &content),
    }
    settings::groups(
        app,
        &page.room,
        &SECTIONS.map(|(_, group)| group),
        id,
        &content,
        "project-settings",
        |app, id| {
            let to = SECTIONS.iter().find(|(_, (own, ..))| *own == id).map(|(section, _)| *section);
            app.open_over(Over::Project(to.unwrap_or_default()));
        },
    );
    if let Some(name) = focus.filter(|name| !name.is_empty()) {
        ui::focus_named(page.room.upcast_ref(), &name);
    }
}

/// What a section is for, under its title.
fn about(content: &gtk::Box, text: &str) {
    let line = ui::wrapped(text, "dim", 1);
    line.set_margin_bottom(12);
    content.append(&line);
}

/// The quiet button under a list that adds to it.
fn add(text: &str, name: &str, run: impl Fn() + 'static) -> gtk::Button {
    let inside = ui::hbox(6);
    inside.append(&ui::icon("plus"));
    inside.append(&ui::lbl(text, ""));
    let button = ui::button(&inside, "bare out", "", run);
    button.set_widget_name(name);
    button.set_halign(gtk::Align::Start);
    button.set_margin_top(10);
    button
}

/// A field under its name.
pub fn labelled(title: &str, field: &impl IsA<gtk::Widget>) -> gtk::Box {
    let both = ui::vbox(6);
    both.append(&ui::lbl(title, "medium"));
    both.append(field);
    field.as_ref().update_property(&[gtk::accessible::Property::Label(title)]);
    both
}

/// The colors of a project's theme in a circle.
pub fn theme_dot(colors: Vec<Rgb>) -> gtk::DrawingArea {
    let dot = gtk::DrawingArea::builder().content_width(18).content_height(18).valign(gtk::Align::Center).build();
    dot.set_draw_func(move |_, cr, _, _| {
        let blend = cairo::LinearGradient::new(0.0, 0.0, 18.0, 18.0);
        for (at, color) in colors.iter().enumerate() {
            blend.add_color_stop_rgb(at as f64 / (colors.len() - 1).max(1) as f64, color.0, color.1, color.2);
        }
        ui::circle(cr, 9.0, 9.0, 9.0);
        let _ = cr.set_source(&blend);
        let _ = cr.fill();
    });
    dot
}

fn icon_button(icon: &'static str, tip: &str, name: String, says: &str, run: impl Fn() + 'static) -> gtk::Button {
    let button = ui::button(&ui::icon(icon), "bare", tip, run);
    button.set_widget_name(&name);
    button.set_valign(gtk::Align::Center);
    button.update_property(&[gtk::accessible::Property::Label(says)]);
    button
}

impl Page {
    fn forget(&self) {
        self.editing.take();
        for id in [LABEL, COLUMN] {
            self.drafts.borrow_mut().remove(id);
            self.errors.borrow_mut().remove(id);
        }
    }

    fn edit(&self, app: &A, what: Editing, focus: &str) {
        self.forget();
        self.editing.replace(what);
        redraw(app, focus);
    }

    /// What the open section shows, as text.
    fn stamp(&self, app: &A, section: Section) -> String {
        let s = app.st.borrow();
        let looks = (app.dark(), app.accent().css(), app.width() < 1100);
        let errors = self.errors.borrow();
        let own = match section {
            Section::Columns => {
                let count = |lane: &Lane| s.tasks.iter().filter(|task| task.lane_id == lane.id).count();
                format!("{:?}", s.lanes.iter().map(|lane| (lane, count(lane))).collect::<Vec<_>>())
            }
            Section::Labels => {
                let count = |label: &TaskLabel| s.tasks.iter().filter(|t| t.label_ids.contains(&label.id)).count();
                format!("{:?}", s.labels.iter().map(|label| (label, count(label))).collect::<Vec<_>>())
            }
            Section::Repository => format!("{:?}", app.store.project_repository(s.pid.clone())),
            Section::Agents => format!("{:?}", app.store.project_agents(s.pid.clone())),
            _ => s.tasks.len().to_string(),
        };
        let project = s.projects.iter().find(|project| project.id == s.pid);
        format!("{section:?}{looks:?}{:?}{errors:?}{project:?}{own}", self.editing.borrow())
    }

    fn typed(&self, id: &'static str, saved: &str) -> String {
        self.drafts.borrow().get(id).cloned().unwrap_or_else(|| saved.into()).trim().to_string()
    }

    /// A field whose text is kept until it is saved. Return is `enter`.
    fn field(&self, app: &A, id: &'static str, saved: &str, enter: impl Fn(&A) + 'static) -> gtk::Entry {
        let field = gtk::Entry::new();
        field.set_text(self.drafts.borrow().get(id).map_or(saved, String::as_str));
        field.set_position(-1);
        field.set_widget_name(id);
        let a = app.clone();
        field.connect_changed(move |field| {
            now(&a).inspect(|page| drop(page.drafts.borrow_mut().insert(id, field.text().into())));
        });
        let a = app.clone();
        field.connect_activate(move |_| enter(&a));
        self.left(app, &field, |_| {});
        field
    }

    /// What changed meanwhile was not drawn under the field.
    fn left(&self, app: &A, field: &impl IsA<gtk::Widget>, then: impl Fn(&A) + 'static) {
        let focus = gtk::EventControllerFocus::new();
        let a = app.clone();
        focus.connect_leave(move |_| {
            then(&a);
            a.refresh();
        });
        field.add_controller(focus);
    }

    /// The line under a field for why it was refused. It is written in place: the page is not drawn
    /// again while the next field has the keyboard.
    fn refused(&self, id: &'static str) -> gtk::Label {
        let line = ui::wrapped("", "late small", 1);
        line.set_widget_name(&format!("{id}-error"));
        self.says.borrow_mut().insert(id, line.clone());
        self.say(id);
        line
    }

    fn say(&self, id: &'static str) {
        let text = self.errors.borrow().get(id).cloned().unwrap_or_default();
        if let Some(line) = self.says.borrow().get(id) {
            line.set_text(&text);
            line.set_visible(!text.is_empty());
        }
    }

    fn answer(&self, id: &'static str, refused: Option<String>) -> bool {
        let done = refused.is_none();
        match refused {
            Some(why) => drop(self.errors.borrow_mut().insert(id, why)),
            None => {
                self.errors.borrow_mut().remove(id);
                self.drafts.borrow_mut().remove(id);
            }
        }
        self.say(id);
        done
    }

    /// After a row's editor saved: back to the row, or the editor again with the reason under it.
    fn saved(&self, app: &A, id: &'static str, refused: Option<String>, focus: &str) {
        if self.answer(id, refused) {
            self.edit(app, Editing::None, focus);
        } else {
            redraw(app, id);
        }
    }

    // ---- details ----

    fn details(&self, app: &A, project: &Project, content: &gtk::Box) {
        let (a, own) = (app.clone(), project.clone());
        let icon = gtk::Button::new();
        icon.set_child(Some(&ui::project_icon(&project.icon, 20)));
        icon.set_css_classes(&["ob-pill", "ob-tall", "ob-square"]);
        icon.set_tooltip_text(Some("Choose an icon"));
        icon.set_widget_name("project-settings-icon");
        icon.connect_clicked(move |button| dialogs::change_icon(&a, button, gtk::PositionType::Bottom, &own));
        icon.set_valign(gtk::Align::End);
        let name = self.field(app, NAME, &project.name, |app| {
            now(app).inspect(|page| save_name(app, page));
        });
        name.add_css_class("ob-tall");
        self.left(app, &name, |app| {
            now(app).inspect(|page| save_name(app, page));
        });
        let first = ui::hbox(10);
        first.append(&icon);
        let named = labelled("Name", &name);
        named.set_hexpand(true);
        first.append(&named);

        // Another key is said in words first, and saved only when that is agreed to.
        let asks = ui::hbox(8);
        asks.set_css_classes(&["ob-block", "ob-asks"]);
        let note = ui::wrapped("", "", 1);
        note.set_hexpand(true);
        note.set_widget_name("project-key-note");
        asks.append(&note);
        let a = app.clone();
        let keep = ui::text_button(&format!("Keep {}", project.key), "bare", move || {
            now(&a).inspect(|page| {
                page.answer(KEY, None);
            });
            redraw(&a, KEY);
        });
        keep.set_widget_name("project-key-cancel");
        asks.append(&keep);
        let a = app.clone();
        let change = ui::text_button("Change ids", "pill primary", move || {
            now(&a).inspect(|page| save_key(&a, page));
        });
        change.set_widget_name("project-key-change");
        asks.append(&change);
        for button in [&keep, &change] {
            button.set_valign(gtk::Align::Center);
        }
        let (line, press) = (asks.clone(), change.clone());
        let key = self.field(app, KEY, &project.key, move |_| {
            if line.is_visible() {
                press.grab_focus();
            }
        });
        key.set_max_length(5);
        key.set_width_chars(7);
        key.set_max_width_chars(7);
        key.set_css_classes(&["ob-tall", "ob-key"]);
        let number = app.st.borrow().tasks.first().map_or(7, |task| task.number);
        let (old, line) = (project.key.clone(), asks.clone());
        let tell = move |typed: &str| {
            let typed = typed.trim().to_uppercase();
            line.set_visible(!typed.is_empty() && typed != old);
            note.set_text(&format!("{old}-{number} becomes {typed}-{number}. Old ids in commits keep the old key."));
        };
        tell(&key.text());
        key.connect_changed(move |key| tell(&key.text()));
        first.append(&labelled("Key", &key));

        let lead = lines(84);
        lead.set_widget_name(LEAD);
        let text = self.drafts.borrow().get(LEAD).cloned().unwrap_or_else(|| overview::lead(&project.notes));
        lead.buffer().set_text(&text);
        let a = app.clone();
        lead.buffer().connect_changed(move |buffer| {
            let text = buffer.text(&buffer.start_iter(), &buffer.end_iter(), false);
            now(&a).inspect(|page| drop(page.drafts.borrow_mut().insert(LEAD, text.into())));
        });
        self.left(app, &lead, |app| {
            now(app).inspect(|page| save_lead(app, page));
        });

        let under = ui::vbox(20);
        under.set_margin_top(6);
        let top = ui::vbox(6);
        top.append(&first);
        top.append(&self.refused(NAME));
        top.append(&self.refused(KEY));
        under.append(&top);
        under.append(&asks);
        let what = labelled("What is it for?", &in_field(&lead));
        what.append(&help("One paragraph. The Overview shows it under the name."));
        what.append(&self.refused(LEAD));
        under.append(&what);
        content.append(&under);

        let inside = ui::hbox(6);
        inside.append(&theme_dot(ui::theme_colors(project)));
        inside.append(&ui::lbl("Edit theme", ""));
        let a = app.clone();
        let theme = ui::button(&inside, "pill", "", move || {
            a.project().inspect(|project| dialogs::edit_theme(&a, project));
        });
        theme.set_widget_name("project-settings-theme");
        content.append(&settings::row("Theme", &help("Colours and grain of the sidebar."), Some(theme.upcast())));
    }

    // ---- board columns ----

    fn columns(&self, app: &A, content: &gtk::Box) {
        about(
            content,
            "Work moves from the first column to the last. Each column counts as To Do, In Progress or Done.",
        );
        let (lanes, counts) = {
            let s = app.st.borrow();
            let count = |lane: &Lane| s.tasks.iter().filter(|task| task.lane_id == lane.id).count();
            (s.lanes.clone(), s.lanes.iter().map(count).collect::<Vec<_>>())
        };
        let editing = self.editing.borrow().clone();
        for (at, lane) in lanes.iter().enumerate() {
            let row = match &editing {
                Editing::Lane(id) if *id == lane.id => self.lane_editor(app, Some(lane)),
                Editing::Drop(id) if *id == lane.id => self.lane_deletion(app, &lanes, lane, counts[at]),
                _ => self.lane_row(app, &lanes, at, counts[at]),
            };
            content.append(&row);
        }
        if editing == Editing::Lane(String::new()) {
            content.append(&self.lane_editor(app, None));
        }
        let a = app.clone();
        content.append(&add("New column", "project-settings-add-column", move || {
            now(&a).inspect(|page| {
                page.kind.set(Some(TaskStatus::Doing));
                page.edit(&a, Editing::Lane(String::new()), COLUMN);
            });
        }));
    }

    fn lane_row(&self, app: &A, lanes: &[Lane], at: usize, count: usize) -> gtk::Box {
        let lane = &lanes[at];
        let (backlog, name) = (lane.status == TaskStatus::Backlog, lane.name.clone());
        let row = ui::hbox(12);
        row.add_css_class("ob-edit-row");
        row.set_widget_name(&format!("column-{name}"));
        row.append(&ui::lane_glyph(lanes, lane, 16));
        let title = ui::lbl(&name, "medium");
        title.set_hexpand(true);
        row.append(&title);
        row.append(&ui::lbl(&counted(count as i64, "task"), "faint small"));
        let a = app.clone();
        let mv = Rc::new(move |id: &str, to: usize, focus: &str| {
            a.act(a.store.move_lane(id.into(), to as u32));
            redraw(&a, focus);
        });
        if backlog {
            let kind = ui::lbl("Backlog", "dim");
            kind.set_size_request(WIDE_KIND, -1);
            kind.set_margin_start(10);
            row.append(&kind);
        } else {
            let id = lane.id.clone();
            row.append(&kind_choice(app, &format!("column-kind-{name}"), lane.status, move |app, kind| {
                app.act(app.store.set_lane_status(id.clone(), kind));
            }));
        }
        // The backlog stays first, so the lane after it has no way up.
        if at > 1 {
            let (mv, id) = (mv.clone(), lane.id.clone());
            let focus = if at == 2 { format!("column-edit-{name}") } else { format!("column-up-{name}") };
            row.append(&icon_button(
                "arrow-up",
                "Move up (Alt Up)",
                format!("column-up-{name}"),
                &format!("Move {name} up"),
                move || mv(&id, at - 1, &focus),
            ));
        } else {
            row.append(&gap());
        }
        let (a, id) = (app.clone(), lane.id.clone());
        row.append(&icon_button(
            "compose",
            "Rename",
            format!("column-edit-{name}"),
            &format!("Rename {name}"),
            move || {
                now(&a).inspect(|page| page.edit(&a, Editing::Lane(id.clone()), COLUMN));
            },
        ));
        if backlog {
            row.append(&gap());
            return row;
        }
        let (a, own, first) = (app.clone(), lane.clone(), lanes[0].clone());
        let target = lanes.iter().find(|other| other.id != lane.id && other.status == lane.status);
        let target = target.unwrap_or(&first).id.clone();
        row.append(&icon_button(
            "trash",
            "Delete",
            format!("column-delete-{name}"),
            &format!("Delete {name}"),
            move || {
                if count == 0 {
                    board::remove_lane(&a, &own, &first, 0);
                    return redraw(&a, "project-settings-add-column");
                }
                now(&a).inspect(|page| {
                    page.target.replace(target.clone());
                    page.edit(&a, Editing::Drop(own.id.clone()), "column-delete-to");
                });
            },
        ));

        // A row drags onto another to take its place; Alt with Up or Down does it from the keyboard.
        let keys = gtk::EventControllerKey::new();
        let (by, id, last, focus) = (mv.clone(), lane.id.clone(), lanes.len() - 1, format!("column-edit-{name}"));
        keys.connect_key_pressed(move |_, key, _, mods| {
            let to = match key {
                gdk::Key::Up if at > 1 => at - 1,
                gdk::Key::Down if at < last => at + 1,
                _ => return glib::Propagation::Proceed,
            };
            if !mods.contains(gdk::ModifierType::ALT_MASK) {
                return glib::Propagation::Proceed;
            }
            by(&id, to, &focus);
            glib::Propagation::Stop
        });
        row.add_controller(keys);
        let (begun, ended, id, held) = (app.clone(), app.clone(), lane.id.clone(), lane.id.clone());
        board::drags(
            &row,
            0.0,
            move || Some(id.clone()),
            move |_| {
                now(&begun).inspect(|page| drop(page.held.replace(Some(held.clone()))));
            },
            move || {
                now(&ended).inspect(|page| drop(page.held.take()));
            },
        );
        let takes = gtk::DropTarget::new(glib::types::Type::STRING, gdk::DragAction::MOVE);
        let (a, own) = (app.clone(), lane.id.clone());
        let other = Rc::new(move || now(&a)?.held.borrow().clone().filter(|held| *held != own));
        let (may, weak) = (other.clone(), row.downgrade());
        takes.connect_enter(move |_, _, _| {
            if may().is_none() {
                return gdk::DragAction::empty();
            }
            weak.upgrade().inspect(|row| row.add_css_class("ob-taking"));
            gdk::DragAction::MOVE
        });
        let weak = row.downgrade();
        takes.connect_leave(move |_| {
            weak.upgrade().inspect(|row| row.remove_css_class("ob-taking"));
        });
        takes.connect_drop(move |_, _, _, _| {
            let held = other();
            held.inspect(|id| mv(id, at, "project-settings-add-column")).is_some()
        });
        row.add_controller(takes);
        row
    }

    fn lane_editor(&self, app: &A, lane: Option<&Lane>) -> gtk::Box {
        let (id, old) = lane.map_or(Default::default(), |lane| (lane.id.clone(), lane.name.clone()));
        let was = old.clone();
        let keep = Rc::new(move |app: &A| {
            let Some(page) = now(app) else { return };
            let name = page.typed(COLUMN, &was);
            let pid = app.st.borrow().pid.clone();
            let refused = if name.is_empty() {
                Some(NO_NAME.into())
            } else if id.is_empty() {
                let kind = page.kind.get().unwrap_or(TaskStatus::Doing);
                refusal(app, app.store.create_lane(pid, name.clone(), kind))
            } else {
                refusal(app, app.store.rename_lane(id.clone(), name.clone()))
            };
            let focus =
                if id.is_empty() { "project-settings-add-column".into() } else { format!("column-edit-{name}") };
            page.saved(app, COLUMN, refused, &focus);
        });
        let enter = keep.clone();
        let field = self.field(app, COLUMN, &old, move |app| enter(app));
        field.set_placeholder_text(Some("Name"));
        field.set_hexpand(true);
        let line = ui::hbox(12);
        line.append(&field);
        if lane.is_none() {
            let kind = self.kind.get().unwrap_or(TaskStatus::Doing);
            line.append(&kind_choice(app, "column-new-kind", kind, |app, kind| {
                now(app).inspect(|page| page.kind.set(Some(kind)));
            }));
        }
        let back = if lane.is_none() { "project-settings-add-column".into() } else { format!("column-edit-{old}") };
        self.ends(app, &line, "column", back, keep);
        let row = ui::vbox(4);
        row.set_css_classes(&["ob-edit-row", "ob-swap"]);
        line.set_vexpand(true);
        row.append(&line);
        row.append(&self.refused(COLUMN));
        self.escapes(app, &row);
        row
    }

    fn lane_deletion(&self, app: &A, lanes: &[Lane], lane: &Lane, count: usize) -> gtk::Box {
        let others: Vec<Lane> = lanes.iter().filter(|other| other.id != lane.id).cloned().collect();
        let at = others.iter().position(|other| other.id == *self.target.borrow()).unwrap_or(0);
        let card = ui::hbox(8);
        card.set_css_classes(&["ob-block", "ob-asks", "ob-swap"]);
        let goes = if count == 1 { "goes" } else { "go" };
        let says = format!("Delete {}. Its {} {goes} to", lane.name, counted(count as i64, "task"));
        let words = ui::wrapped(&says, "medium", 1);
        words.set_hexpand(true);
        card.append(&words);
        let options = others.iter().map(|other| (Some(ui::lane_ring(lanes, other)), other.name.clone())).collect();
        let (ids, chosen) = (others.clone(), Rc::new(Cell::new(at)));
        let to = chosen.clone();
        card.append(&settings::choice(app, "column-delete-to", options, at, move |_, at| to.set(at)));
        let (a, back) = (app.clone(), format!("column-delete-{}", lane.name));
        card.append(&ui::text_button("Cancel", "bare", move || {
            now(&a).inspect(|page| page.edit(&a, Editing::None, &back));
        }));
        let (a, lane) = (app.clone(), lane.clone());
        let delete = ui::text_button("Delete column", "pill danger", move || {
            board::remove_lane(&a, &lane, &ids[chosen.get()], count);
            now(&a).inspect(|page| page.edit(&a, Editing::None, "project-settings-add-column"));
        });
        delete.set_widget_name("column-delete-confirm");
        card.append(&delete);
        let mut child = card.first_child();
        while let Some(part) = child {
            part.set_valign(gtk::Align::Center);
            child = part.next_sibling();
        }
        self.escapes(app, &card);
        card
    }

    /// Cancel and Save at the end of an editor's line.
    fn ends(&self, app: &A, line: &gtk::Box, name: &str, back: String, keep: Rc<impl Fn(&A) + 'static>) {
        let a = app.clone();
        let cancel = ui::text_button("Cancel", "bare", move || {
            now(&a).inspect(|page| page.edit(&a, Editing::None, &back));
        });
        cancel.set_widget_name(&format!("{name}-cancel"));
        let a = app.clone();
        let save = ui::text_button("Save", "pill primary", move || keep(&a));
        save.set_widget_name(&format!("{name}-save"));
        for button in [cancel, save] {
            button.set_valign(gtk::Align::Center);
            line.append(&button);
        }
    }

    /// Escape closes the row's editor and not the page.
    fn escapes(&self, app: &A, row: &gtk::Box) {
        let a = app.clone();
        ui::on_escape(&app.win, row, move || {
            let Some(page) = now(&a).filter(|page| *page.editing.borrow() != Editing::None) else { return false };
            let back = match &*page.editing.borrow() {
                Editing::Label(_) => "project-settings-add-label",
                _ => "project-settings-add-column",
            };
            page.edit(&a, Editing::None, back);
            true
        });
    }

    // ---- labels ----

    fn labels(&self, app: &A, content: &gtk::Box) {
        about(content, "Use a few. A label is for finding things later.");
        let labels = app.st.borrow().labels.clone();
        let editing = self.editing.borrow().clone();
        for label in &labels {
            let row = match &editing {
                Editing::Label(id) if *id == label.id => self.label_editor(app, Some(label)),
                _ => label_row(app, label),
            };
            content.append(&row);
        }
        if labels.is_empty() && editing == Editing::None {
            content.append(&ui::wrapped("No labels yet. Bug, Design and Docs are common ones.", "dim", 1));
        }
        if editing == Editing::Label(String::new()) {
            content.append(&self.label_editor(app, None));
        }
        let a = app.clone();
        content.append(&add("New label", "project-settings-add-label", move || {
            now(&a).inspect(|page| {
                page.color.replace("purple".into());
                page.edit(&a, Editing::Label(String::new()), LABEL);
            });
        }));
    }

    fn label_editor(&self, app: &A, label: Option<&TaskLabel>) -> gtk::Box {
        let own = label.cloned();
        let old = label.map_or(String::new(), |label| label.name.clone());
        let was = old.clone();
        let keep = Rc::new(move |app: &A| {
            let Some(page) = now(app) else { return };
            let (name, color) = (page.typed(LABEL, &was), page.color.borrow().clone());
            let pid = app.st.borrow().pid.clone();
            let refused = if name.is_empty() {
                Some(NO_NAME.into())
            } else {
                refusal(
                    app,
                    match own.clone() {
                        None => app.store.create_label(pid, name.clone(), color),
                        Some(label) => app.store.update_label(TaskLabel { name: name.clone(), color, ..label }),
                    },
                )
            };
            let focus = if own.is_none() { "project-settings-add-label".into() } else { format!("label-edit-{name}") };
            page.saved(app, LABEL, refused, &focus);
        });
        let enter = keep.clone();
        let field = self.field(app, LABEL, &old, move |app| enter(app));
        field.set_css_classes(&["ob-plain", "ob-medium"]);
        field.set_placeholder_text(Some("Name"));
        field.set_hexpand(true);
        let dot = ui::glyph(Glyph::Dot(ui::label_color(&self.color.borrow())), 14);
        let line = ui::hbox(10);
        line.append(&dot);
        line.append(&field);
        let back = if label.is_none() { "project-settings-add-label".into() } else { format!("label-edit-{old}") };
        self.ends(app, &line, "label", back, keep);
        let refused = self.refused(LABEL);
        // Two labels of one name are refused by the core; it is said as soon as it is typed.
        let id = label.map(|label| label.id.clone()).unwrap_or_default();
        let others: Vec<String> = {
            let s = app.st.borrow();
            s.labels.iter().filter(|other| other.id != id).map(|other| other.name.to_lowercase()).collect()
        };
        let under = refused.clone();
        field.connect_changed(move |field| {
            let twice = others.contains(&field.text().trim().to_lowercase());
            under.set_text("There is already a label with this name.");
            under.set_visible(twice);
        });
        let colors = ui::hbox(6);
        // An older color shows its nearest as the chosen one.
        let same = |token: &str| ui::label_color(token) == ui::label_color(&self.color.borrow());
        for (token, title) in COLORS {
            let color = gtk::ToggleButton::new();
            color.set_child(Some(&ui::glyph(Glyph::Dot(ui::label_color(token)), 22)));
            color.set_css_classes(&["ob-swatch"]);
            color.set_tooltip_text(Some(title));
            color.set_widget_name(&format!("swatch-{token}"));
            color.set_active(same(token));
            if let Some(first) = colors.first_child().and_downcast::<gtk::ToggleButton>() {
                color.set_group(Some(&first));
            }
            let (a, dot) = (app.clone(), dot.clone());
            color.connect_toggled(move |button| {
                if button.is_active() {
                    ui::set_glyph(&dot, Glyph::Dot(ui::label_color(token)));
                    now(&a).inspect(|page| drop(page.color.replace(token.into())));
                }
            });
            colors.append(&color);
        }
        let card = ui::vbox(10);
        card.set_css_classes(&["ob-block", "ob-asks", "ob-swap"]);
        card.append(&line);
        card.append(&refused);
        card.append(&colors);
        self.escapes(app, &card);
        card
    }

    // ---- repository ----

    fn repository(&self, app: &A, project: &Project, content: &gtk::Box) {
        about(content, "It goes along when you hand off work.");
        let a = app.clone();
        let link = Rc::new(move |folder: Option<String>| {
            let pid = a.st.borrow().pid.clone();
            now(&a).inspect(|page| {
                page.answer(REPOSITORY, refusal(&a, a.store.set_project_repository(pid, folder)));
            });
            redraw(&a, "project-repository-choose");
        });
        let (a, choose) = (app.clone(), link.clone());
        let choose = move || {
            let choose = choose.clone();
            overview::pick_folder(&a, move |folder| choose(Some(folder)));
        };
        let Some(path) = app.store.project_repository(project.id.clone()).ok().flatten() else {
            let card = ui::vbox(4);
            card.set_css_classes(&["ob-block", "ob-empty-card"]);
            card.append(&ui::lbl("No folder yet", "strong"));
            card.append(&ui::lbl("Choose the folder where the code is.", "dim"));
            let button = ui::text_button("Choose a folder", "pill primary", choose);
            button.set_widget_name("project-repository-choose");
            button.set_margin_top(10);
            card.append(&button);
            card.append(&self.refused(REPOSITORY));
            let mut child = card.first_child();
            while let Some(part) = child {
                part.set_halign(gtk::Align::Center);
                child = part.next_sibling();
            }
            return content.append(&card);
        };
        let state = help("");
        state.set_visible(true);
        state.set_widget_name("project-repository-state");
        // Read on another thread: the folder may be on a drive that takes its time.
        let (line, folder) = (state.clone(), path.clone());
        glib::spawn_future_local(async move {
            let says = gio::spawn_blocking(move || repository_says(Path::new(&folder))).await;
            line.set_text(&says.unwrap_or_default());
        });
        let buttons = ui::hbox(8);
        let unlink = ui::text_button("Unlink", "bare", move || link(None));
        unlink.set_widget_name("project-repository-unlink");
        buttons.append(&unlink);
        let other = ui::text_button("Choose another", "pill", choose);
        other.set_widget_name("project-repository-choose");
        buttons.append(&other);
        let row = settings::row(
            &overview::short_path(&path, &glib::home_dir().to_string_lossy()),
            &state,
            Some(buttons.upcast()),
        );
        row.set_tooltip_text(Some(&path));
        content.append(&row);
        content.append(&self.refused(REPOSITORY));
    }
}

const WIDE_KIND: i32 = 130;

/// The room of a button that isn't there.
fn gap() -> gtk::Box {
    let gap = ui::hbox(0);
    gap.set_size_request(28, -1);
    gap
}

/// What tasks in a column count as.
fn kind_choice(app: &A, name: &str, now: TaskStatus, pick: impl Fn(&A, TaskStatus) + 'static) -> gtk::Widget {
    let options = KINDS.iter().map(|(kind, title)| (Some(Glyph::Status(*kind, false)), title.to_string())).collect();
    let at = KINDS.iter().position(|(kind, _)| *kind == now).unwrap_or(0);
    let button = settings::choice(app, name, options, at, move |app, at| pick(app, KINDS[at].0));
    button.set_size_request(WIDE_KIND, -1);
    button.set_tooltip_text(Some("What its tasks count as"));
    button
}

/// A field of several lines, `tall` high.
pub fn lines(tall: i32) -> gtk::TextView {
    let field = gtk::TextView::new();
    field.set_wrap_mode(gtk::WrapMode::WordChar);
    field.set_accepts_tab(false);
    field.set_size_request(-1, tall - 20);
    field.add_css_class("ob-lines");
    field
}

/// The same field in its frame, which scrolls.
pub fn in_field(field: &gtk::TextView) -> gtk::ScrolledWindow {
    let frame = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .min_content_height(64)
        .max_content_height(64)
        .child(field)
        .build();
    frame.add_css_class("ob-lines-frame");
    frame
}

// ---- saving ----

fn save_name(app: &A, page: &Page) {
    let Some(name) = page.drafts.borrow().get(NAME).map(|name| name.trim().to_string()) else { return };
    let Some(project) = stored(app, &app.st.borrow().pid.clone()) else { return };
    if name == project.name {
        page.answer(NAME, None);
        return;
    }
    let refused = if name.is_empty() {
        Some(NO_NAME.into())
    } else {
        refusal(app, app.store.update_project(Project { name, ..project }))
    };
    page.answer(NAME, refused);
}

/// The first paragraph of the notes; what is under it is the brief, which the Overview edits.
fn save_lead(app: &A, page: &Page) {
    let Some(text) = page.drafts.borrow().get(LEAD).cloned() else { return };
    let Some(project) = stored(app, &app.st.borrow().pid.clone()) else { return };
    let refused = match overview::with_lead(&project.notes, &text) {
        None => Some("Write a sentence here. Headings, lists and code go in the brief on the Overview.".into()),
        Some(notes) if notes == project.notes => None,
        Some(notes) => refusal(app, app.store.update_project(Project { notes, ..project })),
    };
    page.answer(LEAD, refused);
}

fn save_key(app: &A, page: &Page) {
    let Some(project) = stored(app, &app.st.borrow().pid.clone()) else { return };
    let key = page.typed(KEY, &project.key).to_uppercase();
    let refused = refusal(app, app.store.update_project(Project { key, ..project.clone() }));
    if page.answer(KEY, refused) {
        let a = app.clone();
        let undo = move || {
            if let Some(now) = stored(&a, &project.id) {
                a.act(a.store.update_project(Project { key: project.key.clone(), ..now }));
            }
        };
        toasts::show(app, "Ids changed", Some(Box::new(undo)));
    }
    redraw(app, KEY);
}

// ---- labels ----

fn label_row(app: &A, label: &TaskLabel) -> gtk::Box {
    let count = app.st.borrow().tasks.iter().filter(|task| task.label_ids.contains(&label.id)).count();
    let row = ui::hbox(12);
    row.add_css_class("ob-edit-row");
    row.append(&ui::glyph(Glyph::Dot(ui::label_color(&label.color)), 14));
    let name = ui::lbl(&label.name, "medium");
    name.set_hexpand(true);
    row.append(&name);
    let (a, id) = (app.clone(), label.id.clone());
    let says = counted(count as i64, "task");
    let show = ui::button(&ui::lbl(&says, "faint small"), "bare", "Show them in Tasks", move || {
        a.show_items(Filter { labels: vec![id.clone()], ..Filter::default() });
    });
    show.set_widget_name(&format!("label-count-{}", label.name));
    show.set_valign(gtk::Align::Center);
    show.update_property(&[gtk::accessible::Property::Label(&format!("Show {says} with {}", label.name))]);
    row.append(&show);
    let (a, own) = (app.clone(), label.clone());
    let says = format!("Edit {}", label.name);
    row.append(&icon_button("compose", "Edit", format!("label-edit-{}", label.name), &says, move || {
        now(&a).inspect(|page| {
            page.color.replace(own.color.clone());
            page.edit(&a, Editing::Label(own.id.clone()), LABEL);
        });
    }));
    let (a, own) = (app.clone(), label.clone());
    let says = format!("Delete {}", label.name);
    row.append(&icon_button("trash", "Delete", format!("label-delete-{}", label.name), &says, move || {
        let Some(removed) = a.act(a.store.remove_label(own.id.clone())) else { return };
        let lost = match removed.task_ids.len() {
            0 => format!("{} deleted", own.name),
            count => format!("{} deleted. {} lost the label.", own.name, counted(count as i64, "task")),
        };
        let b = a.clone();
        let undo = move || {
            b.act(b.store.restore_label(removed.clone()));
        };
        toasts::show(&a, &lost, Some(Box::new(undo)));
        redraw(&a, "project-settings-add-label");
    }));
    row
}

// ---- agents ----

/// `12 tasks finished, 1 in progress, 2 wait for you`.
fn worked(agent: &ProjectAgent) -> String {
    let parts = [
        (agent.finished, "finished", "finished"),
        (agent.working, "in progress", "in progress"),
        (agent.waiting, "waits for you", "wait for you"),
    ];
    let mut says: Vec<String> = Vec::new();
    for (count, one, many) in parts.into_iter().filter(|(count, ..)| *count > 0) {
        let number = if says.is_empty() { counted(count, "task") } else { count.to_string() };
        says.push(format!("{number} {}", if count == 1 { one } else { many }));
    }
    if says.is_empty() { format!("{} changed", counted(agent.tasks, "task")) } else { says.join(", ") }
}

/// What goes into a repository's AGENTS.md: the notes, and how to use the command here.
fn instructions(project: &Project) -> String {
    let Project { name, key, notes, .. } = project;
    let brief = if notes.trim().is_empty() { String::new() } else { format!("# {name}\n\n{}\n\n", notes.trim()) };
    format!(
        "{brief}# Tasks

The tasks of {name} are in Tavlane, project `{key}`. Use the `tavlane` command or its MCP server.

- `tavlane tasks {key}` lists the open tasks, `tavlane show {key}-1` one of them with its notes.
- Before you start: `tavlane claim {key}-1 --agent <your name>`, or `tavlane claim {key} --agent <your name>` for the next one. Keep the claim key it answers with.
- Say what you did with `tavlane edit {key}-1 --append-notes \"…\"`, and finish with `tavlane done {key}-1`.
- `tavlane handoff {key}` gives the project's brief, `tavlane help` every command."
    )
}

fn agents(app: &A, project: &Project, content: &gtk::Box) {
    about(content, "Who worked in this project, newest first.");
    let all = app.store.project_agents(project.id.clone()).unwrap_or_default();
    if all.is_empty() {
        content.append(&ui::wrapped("No agent has worked here so far.", "dim", 1));
    }
    for agent in &all {
        let row = ui::hbox(12);
        row.set_css_classes(&["ob-edit-row", "ob-agent-row"]);
        row.set_widget_name(&format!("project-agent-{}", agent.actor));
        let first = agent.actor.chars().next().unwrap_or('?').to_uppercase().to_string();
        let letter = ui::lbl(&first, "tool-letter");
        letter.set_xalign(0.5);
        letter.set_valign(gtk::Align::Center);
        row.append(&letter);
        let words = ui::vbox(0);
        words.set_valign(gtk::Align::Center);
        words.set_hexpand(true);
        words.append(&ui::lbl(&agent.actor, "medium"));
        words.append(&ui::lbl(&worked(agent), "dim small"));
        row.append(&words);
        let ago = ui::lbl(&history::ago(agent.at), "faint small");
        ago.set_tooltip_text(Some(&ui::stamp(agent.at)));
        row.append(&ago);
        content.append(&row);
    }
    let a = app.clone();
    let copy = ui::text_button("Copy", "pill", move || {
        a.project().inspect(|project| {
            let says = "Project instructions copied. Paste them into the repository's AGENTS.md or CLAUDE.md.";
            settings::copy(&a, &instructions(project), says);
        });
    });
    copy.set_widget_name("project-copy-instructions");
    let about = help("The brief and how to use the command here.");
    content.append(&settings::row("Project instructions", &about, Some(copy.upcast())));
}

// ---- the repository, archive, delete ----

/// What a linked folder is now.
fn repository_says(path: &Path) -> String {
    if !path.is_dir() {
        return "The folder is not there any more.".into();
    }
    let mut git = path.join(".git");
    // In a worktree it is a file that names the folder.
    if let Ok(named) = std::fs::read_to_string(&git)
        && let Some(folder) = named.trim().strip_prefix("gitdir:")
    {
        git = path.join(folder.trim());
    }
    match std::fs::read_to_string(git.join("HEAD")) {
        Ok(head) => match head.trim().strip_prefix("ref: refs/heads/") {
            Some(branch) => format!("A git repository, on branch {branch}."),
            None => "A git repository.".into(),
        },
        Err(_) => "Not a git repository any more.".into(),
    }
}

fn danger(app: &A, project: &Project, content: &gtk::Box) {
    let row = |title: &str, about: &str, text: &str, name: &str, run: fn(&A, &Project)| {
        let (a, own) = (app.clone(), project.clone());
        let button = ui::text_button(text, "pill", move || run(&a, &own));
        button.set_widget_name(name);
        content.append(&settings::row(title, &help(about), Some(button.clone().upcast())));
        button
    };
    let about = "It leaves the sidebar and search. Bring it back any time.";
    row("Archive this project", about, "Archive", "project-archive", dialogs::archive_project);
    let export = |app: &A, project: &Project| dialogs::export(app, Some(project.clone()));
    row("Export this project", "One file with its tasks and designs.", "Export", "project-export", export);
    let goes = format!("{} with it.", dialogs::goes(app, project));
    let delete = row("Delete this project", &goes, "Delete", "project-delete", dialogs::delete_project);
    delete.child().inspect(|words| words.add_css_class("ob-late"));
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_agents_work_reads_as_a_sentence() {
        let agent = |tasks, finished, working, waiting| {
            worked(&ProjectAgent { actor: "claude".into(), tasks, finished, working, waiting, at: 0 })
        };
        assert_eq!(agent(12, 9, 1, 2), "9 tasks finished, 1 in progress, 2 wait for you");
        assert_eq!(agent(1, 0, 0, 1), "1 task waits for you");
        assert_eq!(agent(3, 0, 0, 0), "3 tasks changed");
    }

    #[test]
    fn a_folder_says_whether_it_is_a_repository() {
        let folder = std::env::temp_dir().join(format!("tavlane-says-{}", std::process::id()));
        std::fs::create_dir_all(folder.join(".git")).unwrap();
        assert_eq!(repository_says(&folder), "Not a git repository any more.");
        std::fs::write(folder.join(".git/HEAD"), "ref: refs/heads/main\n").unwrap();
        assert_eq!(repository_says(&folder), "A git repository, on branch main.");
        std::fs::create_dir_all(folder.join("tree")).unwrap();
        std::fs::write(folder.join("tree/.git"), "gitdir: ../.git\n").unwrap();
        assert_eq!(repository_says(&folder.join("tree")), "A git repository, on branch main.");
        std::fs::remove_dir_all(&folder).unwrap();
        assert_eq!(repository_says(&folder), "The folder is not there any more.");
    }
}
