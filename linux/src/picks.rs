//! The lists a value is chosen from: status, priority, label, module, and due date, for one task
//! or several. A change on several is one save (the core's `update_tasks`) and one Undo.

use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use serde_json::{Map, Value, json};
use tavlane_core::{Priority, TaskItem};

use crate::ui::{self, Glyph};
use crate::{A, board, toasts};

#[derive(Clone, Copy, PartialEq)]
pub enum Pick {
    Lane,
    Priority,
    Label,
    Module,
    Due,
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

fn prio_word(priority: Priority) -> &'static str {
    match priority {
        Priority::NoPriority => "none",
        Priority::Low => "low",
        Priority::Medium => "medium",
        Priority::High => "high",
        Priority::Urgent => "urgent",
    }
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

/// Saves the same change on every task. `old` reads what a task has now, for the Undo.
fn change(app: &A, ids: &[String], new: &Value, old: impl Fn(&TaskItem) -> Value) {
    let Some(key) = app.project().map(|p| p.key) else { return };
    let tasks: Vec<TaskItem> = ids.iter().filter_map(|id| app.task(id)).collect();
    let edit = |task: &TaskItem, fields: Value| {
        let mut edit = Map::from_iter([("id".to_string(), json!(format!("{key}-{}", task.number)))]);
        edit.extend(fields.as_object().cloned().unwrap_or_default());
        Value::Object(edit)
    };
    let before: Vec<Value> = tasks.iter().map(|task| edit(task, old(task))).collect();
    let after: Vec<Value> = tasks.iter().map(|task| edit(task, new.clone())).collect();
    if after.is_empty() || !call(app, "update_tasks", &json!({ "tasks": after })) || after.len() == 1 {
        return;
    }
    let a = app.clone();
    let undo = move || {
        call(&a, "update_tasks", &json!({ "tasks": before }));
    };
    toasts::show(app, &format!("{} tasks changed", after.len()), Some(Box::new(undo)));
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

fn set_due(app: &A, ids: &[String], day: Option<String>) {
    let new = json!({ "due": day.unwrap_or_default() });
    change(app, ids, &new, |task| json!({ "due": task.due_date.clone().unwrap_or_default() }));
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
                let new = json!({ "priority": prio_word(*priority) });
                row(Some(Glyph::Prio(*priority)), ui::prio_title(*priority), all(&|t| t.priority == *priority), {
                    move || change(&a, &ids, &new, |t| json!({ "priority": prio_word(t.priority) }))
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
        Pick::Due => [("Today", Some(0)), ("Tomorrow", Some(1)), ("Next week", Some(7)), ("No date", None)]
            .into_iter()
            .map(|(name, days)| {
                let (a, ids) = own();
                let day = days.map(ui::day_from_today);
                let icon = Glyph::Icon(if days.is_some() { "calendar" } else { "close" });
                row(Some(icon), name, all(&|t| t.due_date == day), move || set_due(&a, &ids, day.clone()))
            })
            .collect(),
    }
}

/// Whether a calendar went to another month, which it reports as if a day had been chosen.
fn turned(old: (i32, i32, i32), new: (i32, i32, i32), last: i32) -> bool {
    (old.0, old.1) != (new.0, new.1) && (old.2 == new.2 || (new.2 < old.2 && new.2 == last))
}

fn calendar(app: &A, ids: &Rc<Vec<String>>, pop: &gtk::Popover) -> gtk::Calendar {
    let calendar = gtk::Calendar::new();
    let due = ids.first().and_then(|id| app.task(id)).and_then(|t| t.due_date);
    if let Some(day) = due.as_deref().and_then(ui::parse_day) {
        calendar.select_day(&day);
    }
    let shown = std::cell::Cell::new(calendar.date().ymd());
    let (a, ids, weak) = (app.clone(), ids.clone(), pop.downgrade());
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
        set_due(&a, &ids, Some(format!("{y:04}-{m:02}-{d:02}")));
    });
    calendar
}

/// Opens the list for `what` under `at`, for every task in `ids`.
pub fn show(app: &A, what: Pick, ids: Vec<String>, at: &impl IsA<gtk::Widget>) {
    let ids = Rc::new(ids);
    let pop = ui::popover("ob-pop");
    let body = ui::vbox(2);
    body.set_size_request(200, -1);
    let list = ui::vbox(0);
    let rows = rows(app, what, &ids);
    let many = rows.len() > 8;
    let mut chosen = None;
    let mut lines = Vec::new();
    for one in rows {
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
        let (weak, run) = (pop.downgrade(), one.run);
        let button = ui::button(&line, "bare menu-item", "", move || {
            if what == Pick::Label {
                tick.set_opacity(1.0 - tick.opacity());
            } else if let Some(pop) = weak.upgrade() {
                ui::shut(&pop);
            }
            run();
        });
        list.append(&button);
        if one.on && chosen.is_none() {
            chosen = Some(button.clone());
        }
        lines.push((one.text.to_lowercase(), button));
    }
    if lines.is_empty() {
        list.append(&ui::lbl("This project has no labels yet.", "dim small"));
    }
    if many {
        let find = gtk::Entry::new();
        find.set_placeholder_text(Some("Find"));
        find.set_margin_bottom(4);
        let shown = Rc::new(lines);
        let all = shown.clone();
        find.connect_changed(move |find| {
            let words = find.text().to_lowercase();
            all.iter().for_each(|(name, button)| button.set_visible(name.contains(&words)));
        });
        find.connect_activate(move |_| {
            if let Some((_, first)) = shown.iter().find(|(_, button)| button.is_visible()) {
                first.emit_clicked();
            }
        });
        body.append(&find);
        chosen = None;
        let scroller = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .max_content_height(320)
            .propagate_natural_height(true)
            .child(&list)
            .build();
        body.append(&scroller);
    } else {
        body.append(&list);
    }
    if what == Pick::Due {
        body.append(&calendar(app, &ids, &pop));
    }
    pop.set_child(Some(&body));
    let (a, back) = (app.clone(), app.st.borrow().focused.clone());
    pop.connect_closed(move |_| {
        // Back to the card or row it was opened for: by its task, since the change may draw it anew.
        let (a, back) = (a.clone(), back.clone());
        glib::timeout_add_local_once(ui::SETTLED, move || {
            a.set_focused(back);
            a.refocus();
        });
    });
    ui::show_at(app, &pop, at, 0, at.as_ref().height(), gtk::PositionType::Bottom);
    if let Some(chosen) = chosen {
        chosen.grab_focus();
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
