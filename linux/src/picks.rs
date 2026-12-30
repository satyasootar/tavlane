//! The lists a value is chosen from: status, priority, label, module, and due date, for one task
//! or several. A change on several is one save (the core's `update_tasks`) and one Undo.

use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use serde_json::{Map, Value, json};
use tavlane_core::TaskItem;

use crate::ui::{self, Glyph};
use crate::{A, board, spreadsheet, toasts};

#[derive(Clone, Copy, PartialEq)]
pub enum Pick {
    Lane,
    Priority,
    Label,
    Module,
    Due,
    Start,
    Kind,
    Commit,
}

pub struct Row {
    pub glyph: Option<Glyph>,
    pub text: String,
    /// What stands at the end of the line, like a task's id. It is searched too.
    pub note: String,
    pub on: bool,
    pub run: Box<dyn Fn()>,
}

/// Where the values of a list come from, and what sets one that is typed: tasks of the store (`of_tasks`),
/// or a draft that isn't one yet.
pub struct Source {
    pub rows: Vec<Row>,
    /// The date there is now.
    pub day: Option<String>,
    /// Sets a day that was typed or picked from the month, or a typed commit. An empty one clears it.
    pub set: Rc<dyn Fn(&str)>,
    /// Puts on a label that was just made.
    pub label: Rc<dyn Fn(&str)>,
}

/// The lines of a list of dates.
pub fn day_rows(day: Option<&str>, set: &Rc<dyn Fn(&str)>) -> Vec<Row> {
    [("Today", Some(0)), ("Tomorrow", Some(1)), ("Next week", Some(7)), ("No date", None)]
        .into_iter()
        .map(|(name, days)| {
            let (own, set) = (days.map(ui::day_from_today), set.clone());
            let icon = Glyph::Icon(if days.is_some() { "calendar" } else { "close" });
            row(Some(icon), name, day == own.as_deref(), move || set(own.as_deref().unwrap_or("")))
        })
        .collect()
}

pub fn row(glyph: Option<Glyph>, text: &str, on: bool, run: impl Fn() + 'static) -> Row {
    Row { glyph, text: text.to_string(), note: String::new(), on, run: Box::new(run) }
}

impl Row {
    pub fn new(glyph: Glyph, text: &str, note: &str, run: impl Fn() + 'static) -> Row {
        Row { note: note.to_string(), ..row(Some(glyph), text, false, run) }
    }
}

/// A list to pick one thing from, with a field to find it in. `head` stands over the field; `other` makes
/// a line of what was typed when that is a thing itself, like a web address.
pub fn list(
    app: &A,
    at: &impl IsA<gtk::Widget>,
    hint: &str,
    head: Option<gtk::Widget>,
    rows: Vec<Row>,
    other: impl Fn(&str) -> Option<Row> + 'static,
    then: Then,
) {
    let pop = ui::popover("ob-pop");
    let body = ui::vbox(4);
    body.set_size_request(300, -1);
    if let Some(head) = head {
        body.append(&head);
    }
    let find = gtk::Entry::new();
    find.set_placeholder_text(Some(hint));
    body.append(&find);
    let lines = ui::vbox(0);
    let line = {
        let (weak, then) = (pop.downgrade(), then.clone());
        move |one: Row| {
            let line = ui::hbox(8);
            line.append(&ui::glyph(one.glyph.unwrap_or(Glyph::Icon("link")), 14));
            let name = ui::lbl(&one.text, "");
            name.set_ellipsize(gtk::pango::EllipsizeMode::End);
            name.set_max_width_chars(1);
            name.set_hexpand(true);
            line.append(&name);
            line.append(&ui::lbl(&one.note, "faint small"));
            let (weak, then) = (weak.clone(), then.clone());
            ui::button(&line, "bare menu-item", "", move || {
                if let Some(pop) = weak.upgrade() {
                    ui::shut(&pop);
                }
                (one.run)();
                then();
            })
        }
    };
    let none = ui::lbl("Nothing has that name.", "faint small");
    none.set_margin_start(8);
    let all: Vec<(String, gtk::Button)> = rows
        .into_iter()
        .map(|one| {
            let words = format!("{} {}", one.text, one.note).to_lowercase();
            let button = line(one);
            lines.append(&button);
            (words, button)
        })
        .collect();
    let typed = ui::vbox(0);
    // Fifty lines at a time: a project may have thousands of tasks, and what is meant is found by typing.
    let (all, holder) = (Rc::new(all), typed.clone());
    let show = {
        let (all, none) = (all.clone(), none.clone());
        move |words: &str| {
            let low = words.to_lowercase();
            let mut left = 50;
            for (name, button) in all.iter() {
                let fits = left > 0 && low.split_whitespace().all(|word| name.contains(word));
                button.set_visible(fits);
                left -= i32::from(fits);
            }
            ui::clear(&holder);
            let own = other(words);
            none.set_visible(left == 50 && own.is_none());
            if let Some(own) = own {
                holder.append(&line(own));
            }
        }
    };
    show("");
    find.connect_changed(move |find| show(&find.text()));
    let own = typed.clone();
    find.connect_activate(move |_| {
        let first = own.first_child().and_downcast::<gtk::Button>();
        if let Some(first) = first.or_else(|| all.iter().map(|(_, b)| b).find(|b| b.is_visible()).cloned()) {
            first.emit_clicked();
        }
    });
    body.append(&typed);
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .max_content_height(300)
        .propagate_natural_height(true)
        .child(&lines)
        .build();
    body.append(&scroller);
    body.append(&none);
    pop.set_child(Some(&body));
    ui::show_at(app, &pop, at, 0, at.as_ref().height(), gtk::PositionType::Bottom);
    find.grab_focus();
}

/// A new label of the project, made and put on at once.
fn new_label(app: &A, put: Rc<dyn Fn(&str)>, at: &impl IsA<gtk::Widget>) {
    let pop = ui::popover("ob-pop");
    let body = ui::vbox(8);
    body.set_size_request(200, -1);
    body.append(&ui::lbl("New label", "medium"));
    let name = gtk::Entry::new();
    name.set_placeholder_text(Some("Name"));
    body.append(&name);
    let color = Rc::new(std::cell::RefCell::new("blue".to_string()));
    let dots = crate::wrap::row(2);
    let mut all: Vec<(&str, gtk::Button)> = Vec::new();
    for token in ui::TOKENS {
        let own = color.clone();
        let dot = ui::button(&ui::glyph(Glyph::Dot(ui::label_color(token)), 14), "bare", token, move || {
            own.replace(token.to_string());
        });
        dots.append(&dot);
        all.push((token, dot));
    }
    let all = Rc::new(all);
    let mark = {
        let (all, color) = (all.clone(), color.clone());
        move || {
            for (token, dot) in all.iter() {
                if *color.borrow() == *token {
                    dot.add_css_class("ob-chosen")
                } else {
                    dot.remove_css_class("ob-chosen")
                }
            }
        }
    };
    mark();
    for (_, dot) in all.iter() {
        let mark = mark.clone();
        dot.connect_clicked(move |_| mark());
    }
    body.append(&dots);
    let (a, weak, field) = (app.clone(), pop.downgrade(), name.clone());
    let make = move || {
        let text = field.text().trim().to_string();
        let pid = a.st.borrow().pid.clone();
        if text.is_empty() {
            return field.add_css_class("ob-wrong");
        }
        match a.store.create_label(pid, text, color.borrow().clone()) {
            Ok(label) => {
                if let Some(pop) = weak.upgrade() {
                    ui::shut(&pop);
                }
                a.refresh();
                put(&label.id);
            }
            Err(error) => {
                field.add_css_class("ob-wrong");
                field.set_tooltip_text(Some(&error.to_string()));
            }
        }
    };
    let on_enter = make.clone();
    name.connect_activate(move |_| on_enter());
    let button = ui::text_button("Create label", "pill primary", make);
    button.set_halign(gtk::Align::End);
    body.append(&button);
    pop.set_child(Some(&body));
    ui::show_at(app, &pop, at, 0, at.as_ref().height(), gtk::PositionType::Bottom);
    name.grab_focus();
}

/// Runs a store call of the C ABI's table, which has what `ProjectStore` doesn't export.
pub fn call(app: &A, method: &str, arguments: &Value) -> bool {
    let answer = tavlane_core::ffi::call(&app.store, method, arguments);
    if let Some(message) = answer["error"]["message"].as_str() {
        app.error(message);
        return false;
    }
    app.refresh();
    true
}

/// Saves changes of tasks as one: all or none. Each is a task's id, its new values, and the ones it has
/// now, for the Undo of the message. Without words there is no message.
pub fn save(app: &A, edits: Vec<(String, Value, Value)>, says: Option<String>) -> bool {
    let Some(key) = app.project().map(|p| p.key) else { return false };
    let edit = |id: &str, fields: &Value| {
        let task = app.task(id)?;
        let mut edit = Map::from_iter([("id".to_string(), json!(format!("{key}-{}", task.number)))]);
        edit.extend(fields.as_object().cloned().unwrap_or_default());
        Some(Value::Object(edit))
    };
    let before: Vec<Value> = edits.iter().filter_map(|(id, _, old)| edit(id, old)).collect();
    let after: Vec<Value> = edits.iter().filter_map(|(id, new, _)| edit(id, new)).collect();
    if after.is_empty() || !call(app, "update_tasks", &json!({ "tasks": after })) {
        return false;
    }
    if let Some(says) = says {
        let a = app.clone();
        let undo = move || {
            call(&a, "update_tasks", &json!({ "tasks": before }));
        };
        toasts::show(app, &says, Some(Box::new(undo)));
    }
    true
}

/// Saves the same change on every task. `old` reads what a task has now, for the Undo.
fn change(app: &A, ids: &[String], new: &Value, old: impl Fn(&TaskItem) -> Value) {
    let edits: Vec<_> =
        ids.iter().filter_map(|id| app.task(id)).map(|t| (t.id.clone(), new.clone(), old(&t))).collect();
    let says = (edits.len() > 1).then(|| format!("{} tasks changed", edits.len()));
    save(app, edits, says);
}

/// Moves tasks to a lane, to its top, as every change of status does.
fn move_to(app: &A, ids: &[String], lane: &str) {
    if let [id] = ids {
        return board::move_task(app, id, lane, 0, None);
    }
    let (name, mut places) = {
        let s = app.st.borrow();
        let Some(to) = s.lanes.iter().find(|l| l.id == lane) else { return };
        let place = |id: &String| {
            let task = s.tasks.iter().find(|t| &t.id == id)?;
            let at = s.tasks.iter().filter(|t| t.lane_id == task.lane_id).position(|t| &t.id == id)?;
            Some((id.clone(), task.lane_id.clone(), at as u32))
        };
        (to.name.clone(), ids.iter().filter_map(place).collect::<Vec<_>>())
    };
    let calls: Vec<Value> = {
        let s = app.st.borrow();
        let key = s.projects.iter().find(|p| p.id == s.pid).map(|p| p.key.clone()).unwrap_or_default();
        let numbers = s.tasks.iter().filter(|t| ids.contains(&t.id)).map(|t| t.number);
        numbers.map(|number| json!({ "id": format!("{key}-{number}"), "status": name })).collect()
    };
    if !call(app, "update_tasks", &json!({ "tasks": calls })) {
        return;
    }
    // From the top of each lane down, so every place is right when its task arrives.
    places.sort_by_key(|(_, _, at)| *at);
    let a = app.clone();
    let undo = move || {
        for (id, lane, at) in &places {
            if a.act(a.store.move_task(id.clone(), lane.clone(), *at)).is_none() {
                break;
            }
        }
    };
    toasts::show(app, &format!("{} tasks moved to {name}", ids.len()), Some(Box::new(undo)));
}

fn day_of(what: Pick, task: &TaskItem) -> &Option<String> {
    if what == Pick::Start { &task.start_date } else { &task.due_date }
}

/// An empty day takes the date away.
fn set_day(app: &A, what: Pick, ids: &[String], day: &str) {
    let field = if what == Pick::Start { "start" } else { "due" };
    change(app, ids, &json!({ field: day }), |task| json!({ field: day_of(what, task).clone().unwrap_or_default() }));
}

pub fn archive(app: &A, ids: Vec<String>) {
    if ids.is_empty() || !call(app, "set_tasks_archived", &json!({ "ids": ids, "archived": true })) {
        return;
    }
    let says = match ids.as_slice() {
        [id] => format!("{} is archived", board::name(app, id)),
        _ => format!("{} tasks archived", ids.len()),
    };
    let a = app.clone();
    let undo = move || {
        call(&a, "set_tasks_archived", &json!({ "ids": ids, "archived": false }));
    };
    toasts::show(app, &says, Some(Box::new(undo)));
}

fn rows(app: &A, what: Pick, ids: &Rc<Vec<String>>) -> Vec<Row> {
    let s = app.st.borrow();
    let tasks: Vec<&TaskItem> = s.tasks.iter().filter(|t| ids.contains(&t.id)).collect();
    let all = |has: &dyn Fn(&TaskItem) -> bool| !tasks.is_empty() && tasks.iter().all(|t| has(t));
    let own = || (app.clone(), ids.clone());
    match what {
        Pick::Lane => s
            .lanes
            .iter()
            .map(|lane| {
                let ((a, ids), id) = (own(), lane.id.clone());
                let on = all(&|t| t.lane_id == lane.id);
                row(Some(ui::lane_ring(&s.lanes, lane)), &lane.name, on, move || move_to(&a, &ids, &id))
            })
            .collect(),
        Pick::Priority => ui::PRIOS
            .iter()
            .map(|priority| {
                let (a, ids) = own();
                let new = json!({ "priority": priority });
                row(Some(Glyph::Prio(*priority)), ui::prio_title(*priority), all(&|t| t.priority == *priority), {
                    move || change(&a, &ids, &new, |t| json!({ "priority": t.priority }))
                })
            })
            .collect(),
        Pick::Label => s
            .labels
            .iter()
            .map(|label| {
                let ((a, ids), id, name) = (own(), label.id.clone(), label.name.clone());
                let on = all(&|t| t.label_ids.contains(&label.id));
                let dot = Glyph::Dot(ui::label_color(&label.color));
                row(Some(dot), &label.name, on, move || {
                    // The list stays open: what a press does is asked of the tasks as they are now.
                    let on = ids.iter().filter_map(|id| a.task(id)).all(|t| t.label_ids.contains(&id));
                    let names: Vec<(String, String)> =
                        a.st.borrow().labels.iter().map(|l| (l.id.clone(), l.name.clone())).collect();
                    let new = if on { json!({ "remove_labels": [name] }) } else { json!({ "add_labels": [name] }) };
                    change(&a, &ids, &new, |t| {
                        let had = names.iter().filter(|(id, _)| t.label_ids.contains(id)).map(|(_, name)| name);
                        json!({ "labels": had.collect::<Vec<_>>() })
                    });
                })
            })
            .collect(),
        Pick::Module => {
            let names: Rc<Vec<(String, String)>> =
                Rc::new(s.modules.iter().map(|m| (m.id.clone(), m.name.clone())).collect());
            let none = (None, "No module".to_string());
            let some = s.modules.iter().map(|m| (Some(m.id.clone()), m.name.clone()));
            some.chain([none])
                .map(|(id, name)| {
                    let ((a, ids), names) = (own(), names.clone());
                    let new = json!({ "module": if id.is_some() { name.as_str() } else { "" } });
                    row(Some(Glyph::Icon("layers")), &name, all(&|t| t.module_id == id), move || {
                        change(&a, &ids, &new, |t| {
                            let had = names.iter().find(|(id, _)| Some(id) == t.module_id.as_ref());
                            json!({ "module": had.map_or("", |(_, name)| name) })
                        })
                    })
                })
                .collect()
        }
        Pick::Kind => ui::KINDS
            .iter()
            .map(|kind| {
                let ((a, ids), new) = (own(), json!({ "type": kind }));
                row(Some(Glyph::Kind(*kind)), ui::kind_title(*kind), all(&|t| t.kind == *kind), move || {
                    change(&a, &ids, &new, |t| json!({ "type": t.kind }))
                })
            })
            .collect(),
        Pick::Commit => {
            let answer = tavlane_core::ffi::call(&app.store, "recent_commits", &json!({ "project_id": s.pid }));
            let last = answer["ok"].as_array().cloned().unwrap_or_default();
            let had = tasks.iter().any(|t| t.commit_id.is_some());
            let none = had.then(|| (String::new(), "No commit".to_string()));
            last.iter()
                .map(|one| (one["id"].as_str().unwrap_or("").to_string(), one["title"].as_str().unwrap_or("").into()))
                .chain(none)
                .map(|(id, title): (String, String)| {
                    let (a, ids) = own();
                    let short: String = id.chars().take(7).collect();
                    let on = !id.is_empty() && all(&|t| t.commit_id.as_ref() == Some(&id));
                    let new = json!({ "commit_id": id });
                    let line = row(Some(Glyph::Icon("link")), &title, on, move || {
                        change(&a, &ids, &new, |t| json!({ "commit_id": t.commit_id.clone().unwrap_or_default() }))
                    });
                    Row { note: short, ..line }
                })
                .collect()
        }
        Pick::Due | Pick::Start => Vec::new(),
    }
}

/// The values of `what` for tasks of the store.
pub fn of_tasks(app: &A, what: Pick, ids: Vec<String>) -> Source {
    let ids = Rc::new(ids);
    let days: Vec<Option<String>> =
        ids.iter().filter_map(|id| app.task(id)).map(|task| day_of(what, &task).clone()).collect();
    let same = days.first().filter(|first| days.iter().all(|day| day == *first)).cloned();
    let (a, own) = (app.clone(), ids.clone());
    let set: Rc<dyn Fn(&str)> = Rc::new(move |typed| {
        if what == Pick::Commit {
            let new = json!({ "commit_id": typed });
            return change(&a, &own, &new, |t| json!({ "commit_id": t.commit_id.clone().unwrap_or_default() }));
        }
        set_day(&a, what, &own, typed);
    });
    let (a, own) = (app.clone(), ids.clone());
    let label = Rc::new(move |label: &str| {
        for id in own.iter() {
            let Some(mut labels) = a.task(id).map(|task| task.label_ids) else { continue };
            labels.push(label.to_string());
            a.act(a.store.set_task_labels(id.clone(), labels));
        }
    });
    let dates = matches!(what, Pick::Due | Pick::Start);
    let rows = match dates {
        // Tasks with different dates have none ticked, not even No date.
        true if same.is_none() => day_rows(Some("-"), &set),
        true => day_rows(same.clone().flatten().as_deref(), &set),
        false => rows(app, what, &ids),
    };
    Source { rows, day: days.into_iter().next().flatten(), set, label }
}

/// Whether a calendar went to another month, which it reports as if a day had been chosen.
fn turned(old: (i32, i32, i32), new: (i32, i32, i32), last: i32) -> bool {
    (old.0, old.1) != (new.0, new.1) && (old.2 == new.2 || (new.2 < old.2 && new.2 == last))
}

/// What follows a value that was chosen.
type Then = Rc<dyn Fn()>;

fn calendar(source: &Source, pop: &gtk::Popover, then: &Then) -> gtk::Calendar {
    let calendar = gtk::Calendar::new();
    if let Some(day) = source.day.as_deref().and_then(ui::parse_day) {
        calendar.select_day(&day);
    }
    let shown = std::cell::Cell::new(calendar.date().ymd());
    let (set, weak, then) = (source.set.clone(), pop.downgrade(), then.clone());
    calendar.connect_day_selected(move |calendar| {
        let day = calendar.date();
        let last = glib::DateTime::from_local(day.year(), day.month(), 1, 0, 0, 0.0)
            .and_then(|first| first.add_months(1))
            .and_then(|next| next.add_days(-1))
            .map_or(31, |last| last.day_of_month());
        let old = shown.replace(day.ymd());
        if turned(old, day.ymd(), last) {
            return;
        }
        if let Some(pop) = weak.upgrade() {
            ui::shut(&pop);
        }
        let (y, m, d) = day.ymd();
        set(&format!("{y:04}-{m:02}-{d:02}"));
        then();
    });
    calendar
}

/// Opens the list for `what` under `at`, for every task in `ids`.
pub fn show(app: &A, what: Pick, ids: Vec<String>, at: &impl IsA<gtk::Widget>) {
    open(app, what, ids, at, None, Rc::new(|| {}));
}

/// The same, with the first letter typed already, and with what follows a choice. A letter filters the
/// list, or begins a date in words; a line's own digit chooses it.
pub fn open(app: &A, what: Pick, ids: Vec<String>, at: &impl IsA<gtk::Widget>, typed: Option<char>, then: Then) {
    present(app, what, of_tasks(app, what, ids), at, typed, then);
}

/// Shows the list of a source.
pub fn present(app: &A, what: Pick, mut source: Source, at: &impl IsA<gtk::Widget>, typed: Option<char>, then: Then) {
    let pop = ui::popover("ob-pop");
    let body = ui::vbox(2);
    body.set_size_request(168, -1);
    let list = ui::vbox(0);
    let rows = std::mem::take(&mut source.rows);
    let commit = what == Pick::Commit;
    let (many, dates, count) = (rows.len() > 8 || commit, matches!(what, Pick::Due | Pick::Start), rows.len());
    let mut chosen = None;
    let mut lines = Vec::new();
    for (index, one) in rows.into_iter().enumerate() {
        let line = ui::hbox(8);
        if let Some(glyph) = one.glyph {
            line.append(&ui::glyph(glyph, 14));
        }
        let name = ui::lbl(&one.text, "");
        name.set_hexpand(true);
        if commit {
            name.set_ellipsize(gtk::pango::EllipsizeMode::End);
            name.set_width_chars(28);
            name.set_max_width_chars(28);
        }
        line.append(&name);
        if !one.note.is_empty() {
            line.append(&ui::lbl(&one.note, "mono faint"));
        }
        let tick = ui::glyph(Glyph::Icon("check"), 14);
        tick.set_opacity(if one.on { 1.0 } else { 0.0 });
        line.append(&tick);
        // Priority counts up to Urgent, 4; the others count their lines.
        let digit = if what == Pick::Priority { count - 1 - index } else { index + 1 };
        if !dates && !commit && digit < 10 {
            line.append(&ui::lbl(&digit.to_string(), "kbd"));
        }
        let (weak, run, then) = (pop.downgrade(), one.run, then.clone());
        let button = ui::button(&line, "bare menu-item", "", move || {
            if what == Pick::Label {
                tick.set_opacity(1.0 - tick.opacity());
                return run();
            }
            if let Some(pop) = weak.upgrade() {
                ui::shut(&pop);
            }
            run();
            then();
        });
        list.append(&button);
        if one.on && chosen.is_none() {
            chosen = Some(button.clone());
        }
        lines.push((format!("{} {}", one.text, one.note).to_lowercase(), digit, button));
    }
    if what == Pick::Label {
        let (a, put, weak, at) =
            (app.clone(), source.label.clone(), pop.downgrade(), at.clone().upcast::<gtk::Widget>());
        let line = ui::hbox(8);
        line.append(&ui::glyph(Glyph::Icon("plus"), 14));
        line.append(&ui::lbl("New label…", ""));
        let new = ui::button(&line, "bare menu-item", "", move || {
            if let Some(pop) = weak.upgrade() {
                ui::shut(&pop);
            }
            // What it was opened from may have been drawn again.
            let at = if at.is_mapped() { at.clone() } else { a.page.clone().upcast() };
            new_label(&a, put.clone(), &at);
        });
        list.append(&new);
    } else if lines.is_empty() && commit {
        list.append(&ui::lbl("Type a commit's id. Link the project's folder", "faint small"));
        list.append(&ui::lbl("to pick from its last commits.", "faint small"));
    }
    let find = gtk::Entry::new();
    find.set_placeholder_text(Some(match what {
        Pick::Commit => "Find, or a commit's id",
        _ if dates => "today, fri, jan 3",
        _ => "Find",
    }));
    find.set_margin_bottom(4);
    find.set_visible(many || dates);
    body.append(&find);
    let lines = Rc::new(lines);
    let all = lines.clone();
    find.connect_changed(move |find| {
        find.remove_css_class("ob-wrong");
        let words = find.text().to_lowercase();
        all.iter().for_each(|(name, _, button)| button.set_visible(dates || name.contains(&words)));
    });
    let (set, all, weak, after) = (source.set.clone(), lines.clone(), pop.downgrade(), then.clone());
    find.connect_activate(move |find| {
        if !dates {
            if let Some((_, _, first)) = all.iter().find(|(_, _, button)| button.is_visible()) {
                first.emit_clicked();
            } else if commit && !find.text().trim().is_empty() {
                if let Some(pop) = weak.upgrade() {
                    ui::shut(&pop);
                }
                set(find.text().trim());
                after();
            }
            return;
        }
        let day = glib::DateTime::now_local().ok().and_then(|today| spreadsheet::day(&find.text(), &today));
        let Some(day) = day else { return find.add_css_class("ob-wrong") };
        if let Some(pop) = weak.upgrade() {
            ui::shut(&pop);
        }
        set(&day);
        after();
    });
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vscrollbar_policy(if many { gtk::PolicyType::Automatic } else { gtk::PolicyType::Never })
        .max_content_height(320)
        .propagate_natural_height(true)
        .child(&list)
        .build();
    body.append(&scroller);
    if dates {
        body.append(&calendar(&source, &pop, &then));
    }
    let field = find.clone();
    let write = move |letter: char| {
        field.set_visible(true);
        // Not `grab_focus`: it marks the text, and the next letter would take its place.
        field.grab_focus_without_selecting();
        field.set_text(&format!("{}{letter}", field.text()));
        field.set_position(-1);
    };
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (field, begin) = (find.clone(), write.clone());
    keys.connect_key_pressed(move |_, key, _, mods| {
        let held = mods.intersects(gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::ALT_MASK);
        let Some(letter) = key.to_unicode().filter(|letter| letter.is_alphanumeric() && !held) else {
            return glib::Propagation::Proceed;
        };
        if field.delegate().is_some_and(|text| text.has_focus()) {
            return glib::Propagation::Proceed;
        }
        let line = letter.to_digit(10).and_then(|digit| lines.iter().find(|(_, own, _)| *own == digit as usize));
        match line.filter(|_| !dates && !commit) {
            Some((_, _, button)) => button.emit_clicked(),
            None => begin(letter),
        }
        glib::Propagation::Stop
    });
    body.add_controller(keys);
    pop.set_child(Some(&body));
    let (a, back) = (app.clone(), app.st.borrow().focused.clone());
    pop.connect_closed(move |_| {
        // Back to the card or row it was opened for: by its task, since the change may draw it anew.
        let (a, back) = (a.clone(), back.clone());
        glib::timeout_add_local_once(ui::SETTLED, move || {
            // The Table's own cell has it, which may be the next one by now.
            if a.table.borrow().is_none() {
                a.set_focused(back);
            }
            a.refocus();
        });
    });
    ui::show_at(app, &pop, at, 0, at.as_ref().height(), gtk::PositionType::Bottom);
    match (typed, chosen) {
        (Some(letter), _) => write(letter),
        (None, Some(chosen)) if !many => {
            chosen.grab_focus();
        }
        _ => {}
    }
}

/// The list a letter opens on a card or row: S, P, L, M, D, as on Windows.
pub fn of_key(key: gdk::Key) -> Option<Pick> {
    Some(match key.to_lower() {
        gdk::Key::s => Pick::Lane,
        gdk::Key::p => Pick::Priority,
        gdk::Key::l => Pick::Label,
        gdk::Key::m => Pick::Module,
        gdk::Key::d => Pick::Due,
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use super::turned;

    #[test]
    fn another_month_is_not_a_chosen_day() {
        assert!(turned((2026, 12, 15), (2027, 1, 15), 31));
        assert!(turned((2027, 1, 31), (2027, 2, 28), 28));
        assert!(!turned((2026, 12, 15), (2026, 12, 16), 31));
        assert!(!turned((2026, 12, 15), (2027, 1, 2), 31));
    }
}
