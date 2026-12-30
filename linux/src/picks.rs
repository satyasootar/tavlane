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
}

struct Row {
    glyph: Option<Glyph>,
    text: String,
    on: bool,
    run: Box<dyn Fn()>,
}

fn row(glyph: Option<Glyph>, text: &str, on: bool, run: impl Fn() + 'static) -> Row {
    Row { glyph, text: text.to_string(), on, run: Box::new(run) }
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
        Pick::Due | Pick::Start => {
            [("Today", Some(0)), ("Tomorrow", Some(1)), ("Next week", Some(7)), ("No date", None)]
                .into_iter()
                .map(|(name, days)| {
                    let (a, ids) = own();
                    let day = days.map(ui::day_from_today);
                    let icon = Glyph::Icon(if days.is_some() { "calendar" } else { "close" });
                    row(Some(icon), name, all(&|t| *day_of(what, t) == day), move || {
                        set_day(&a, what, &ids, day.as_deref().unwrap_or(""))
                    })
                })
                .collect()
        }
    }
}

/// Whether a calendar went to another month, which it reports as if a day had been chosen.
fn turned(old: (i32, i32, i32), new: (i32, i32, i32), last: i32) -> bool {
    (old.0, old.1) != (new.0, new.1) && (old.2 == new.2 || (new.2 < old.2 && new.2 == last))
}

/// What follows a value that was chosen.
type Then = Rc<dyn Fn()>;

fn calendar(app: &A, what: Pick, ids: &Rc<Vec<String>>, pop: &gtk::Popover, then: &Then) -> gtk::Calendar {
    let calendar = gtk::Calendar::new();
    let due = ids.first().and_then(|id| app.task(id)).and_then(|t| day_of(what, &t).clone());
    if let Some(day) = due.as_deref().and_then(ui::parse_day) {
        calendar.select_day(&day);
    }
    let shown = std::cell::Cell::new(calendar.date().ymd());
    let (a, ids, weak, then) = (app.clone(), ids.clone(), pop.downgrade(), then.clone());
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
        set_day(&a, what, &ids, &format!("{y:04}-{m:02}-{d:02}"));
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
    let ids = Rc::new(ids);
    let pop = ui::popover("ob-pop");
    let body = ui::vbox(2);
    body.set_size_request(168, -1);
    let list = ui::vbox(0);
    let rows = rows(app, what, &ids);
    let (many, dates, count) = (rows.len() > 8, matches!(what, Pick::Due | Pick::Start), rows.len());
    let mut chosen = None;
    let mut lines = Vec::new();
    for (index, one) in rows.into_iter().enumerate() {
        let line = ui::hbox(8);
        if let Some(glyph) = one.glyph {
            line.append(&ui::glyph(glyph, 14));
        }
        let name = ui::lbl(&one.text, "");
        name.set_hexpand(true);
        line.append(&name);
        let tick = ui::glyph(Glyph::Icon("check"), 14);
        tick.set_opacity(if one.on { 1.0 } else { 0.0 });
        line.append(&tick);
        // Priority counts up to Urgent, 4; the others count their lines.
        let digit = if what == Pick::Priority { count - 1 - index } else { index + 1 };
        if !dates && digit < 10 {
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
        lines.push((one.text.to_lowercase(), digit, button));
    }
    if lines.is_empty() {
        list.append(&ui::lbl("This project has no labels yet.", "dim small"));
    }
    let find = gtk::Entry::new();
    find.set_placeholder_text(Some(if dates { "today, fri, jan 3" } else { "Find" }));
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
    let (a, own, all, weak, after) = (app.clone(), ids.clone(), lines.clone(), pop.downgrade(), then.clone());
    find.connect_activate(move |find| {
        if !dates {
            if let Some((_, _, first)) = all.iter().find(|(_, _, button)| button.is_visible()) {
                first.emit_clicked();
            }
            return;
        }
        let day = glib::DateTime::now_local().ok().and_then(|today| spreadsheet::day(&find.text(), &today));
        let Some(day) = day else { return find.add_css_class("ob-wrong") };
        if let Some(pop) = weak.upgrade() {
            ui::shut(&pop);
        }
        set_day(&a, what, &own, &day);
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
        body.append(&calendar(app, what, &ids, &pop, &then));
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
        match line.filter(|_| !dates) {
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
