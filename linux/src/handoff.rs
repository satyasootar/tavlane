//! Hand off: one popover that gives any AI what it needs about a task, a project, a diagram, or a
//! prototype, as one Markdown text. The core writes the text (`handoff.rs` there, the call the command and
//! MCP make too) and says which parts it has. Nothing is sent anywhere: copying is all it does.

use std::cell::{Cell, RefCell};
use std::collections::BTreeSet;
use std::rc::Rc;
use std::time::Duration;

use gtk::glib;
use gtk::prelude::*;
use gtk4 as gtk;
use serde_json::{Value, json};

use crate::ui::{self, Glyph};
use crate::{A, View, board, history, links, prototype};

/// The core's answer for whatever people call by this id: its text, its parts, and how long it is.
pub fn read(app: &A, id: &str, except: &BTreeSet<String>, full: bool, group: Option<&str>) -> Value {
    let mut args = json!({ "id": id });
    if !except.is_empty() {
        args["except"] = json!(except);
    }
    if full {
        args["full"] = json!(true);
    }
    if let Some(group) = group {
        args["group"] = json!(group);
    }
    links::read(app, "handoff", &json!({ "args": args }))
}

/// The command that prints this very text.
fn command(id: &str, except: &BTreeSet<String>, full: bool, group: Option<&str>) -> String {
    let mut text = format!("tavlane handoff {id}");
    if let Some(group) = group {
        text += &format!(" --group {group}");
    }
    if !except.is_empty() {
        text += &format!(" --except {}", except.iter().cloned().collect::<Vec<_>>().join(","));
    }
    if full {
        text += " --full";
    }
    text
}

/// What Ctrl+Shift+H hands off: the open task or the one with the keyboard, else the open prototype or design page,
/// else the project.
pub fn selection(app: &A) -> Option<String> {
    let task = app.st.borrow().current().map(|task| task.id.clone());
    let page = || app.designs.borrow().editor.page.clone().filter(|_| app.st.borrow().view == View::Design);
    let prototype = || prototype::open_id(app).filter(|_| app.st.borrow().view == View::Design);
    task.map(|id| board::name(app, &id))
        .or_else(prototype)
        .or_else(page)
        .or_else(|| app.project().map(|project| project.key))
}

/// Opens the popover for a task, by its id in the store.
pub fn show(app: &A, id: &str) {
    show_for(app, &board::name(app, id), None, None);
}

/// Opens it for whatever people call by this id. It hangs under `at`, else under the Hand off button on
/// screen, else at the page's top.
pub fn show_for(app: &A, id: &str, group: Option<String>, at: Option<&gtk::Widget>) {
    // What was just typed belongs in the text.
    app.save_texts();
    let first = read(app, id, &BTreeSet::new(), false, group.as_deref());
    if first["markdown"].is_null() {
        return app.error(&format!("{id} can't be handed off."));
    }
    let kind = first["kind"].as_str().unwrap_or("task").to_string();
    let except: BTreeSet<String> = {
        let s = app.st.borrow();
        let off = s.hand_off_off.get(&kind).cloned().unwrap_or_default();
        off.split(',').filter(|part| !part.is_empty()).map(str::to_string).collect()
    };
    let except = Rc::new(RefCell::new(except));
    // The designs, asked for again after the core left them out for length.
    let full = Rc::new(Cell::new(false));
    let shown = Rc::new(RefCell::new(first));

    let pop = ui::popover("ob-pop");
    pop.add_css_class("ob-flush");
    let body = ui::vbox(0);
    body.set_size_request(380, -1);
    let head = ui::hbox(8);
    head.add_css_class("ob-hand-head");
    let title = ui::lbl(&format!("Hand off {id}"), "title");
    title.set_hexpand(true);
    head.append(&title);
    let weak = pop.downgrade();
    head.append(&ui::button(&ui::icon("close"), "bare", "Close (Esc)", move || {
        weak.upgrade().iter().for_each(ui::shut);
    }));
    body.append(&head);
    let about = ui::lbl("Everything an AI needs to start, as one Markdown text.", "dim");
    about.set_margin_start(16);
    about.set_margin_bottom(8);
    body.append(&about);
    let parts = ui::vbox(0);
    parts.set_margin_start(16);
    parts.set_margin_end(16);
    body.append(&parts);
    let note = ui::lbl("Linked designs left out to keep it short", "dim small");
    note.set_margin_start(16);
    note.set_margin_top(4);
    body.append(&note);

    let words = ui::lbl("", "dim small");
    words.set_hexpand(true);
    let label = |icon: &'static str, text: &str| {
        let row = ui::hbox(6);
        row.set_halign(gtk::Align::Center);
        row.append(&ui::glyph(Glyph::Icon(icon), 14));
        row.append(&ui::lbl(text, ""));
        row
    };
    let foot = ui::vbox(0);
    foot.add_css_class("ob-hand-foot");
    let preview = ui::vbox(0);
    let said = ui::hbox(8);
    said.append(&ui::glyph(Glyph::Icon("check"), 14));
    let says = ui::lbl("", "");
    said.append(&says);
    said.set_visible(false);
    foot.append(&preview);
    foot.append(&said);

    let fill: Rc<dyn Fn()> = {
        let (a, id, except, full, shown) = (app.clone(), id.to_string(), except.clone(), full.clone(), shown.clone());
        let (words, preview, note, group) = (words.clone(), preview.clone(), note.clone(), group.clone());
        Rc::new(move || {
            let now = read(&a, &id, &except.borrow(), full.get(), group.as_deref());
            words.set_text(&history::counted(now["words"].as_i64().unwrap_or(0), "word"));
            note.set_visible(now["left_out"].as_array().is_some_and(|left| !left.is_empty()));
            ui::clear(&preview);
            let text = now["markdown"].as_str().unwrap_or("");
            for line in text.lines().filter(|line| !line.is_empty()).take(3) {
                preview.append(&crate::layer::cut(line, "mono dim"));
            }
            shown.replace(now);
        })
    };
    fill();
    let all = shown.borrow()["parts"].as_array().cloned().unwrap_or_default();
    for part in all {
        let key = part["key"].as_str().unwrap_or("").to_string();
        let line = ui::hbox(8);
        line.set_height_request(34);
        let check = gtk::CheckButton::with_label(part["name"].as_str().unwrap_or(""));
        check.set_hexpand(true);
        check.set_active(part["on"].as_bool().unwrap_or(true));
        line.append(&check);
        line.append(&ui::lbl(&history::counted(part["words"].as_i64().unwrap_or(0), "word"), "faint small"));
        let (a, except, full, fill, kind) = (app.clone(), except.clone(), full.clone(), fill.clone(), kind.clone());
        check.connect_toggled(move |check| {
            let on = check.is_active();
            if on {
                except.borrow_mut().remove(&key);
            } else {
                except.borrow_mut().insert(key.clone());
            }
            if key == "designs" {
                full.set(on);
            }
            let off = except.borrow().iter().cloned().collect::<Vec<_>>().join(",");
            a.st.borrow_mut().hand_off_off.insert(kind.clone(), off);
            a.save_settings();
            fill();
        });
        parts.append(&line);
    }

    let actions = ui::hbox(8);
    actions.add_css_class("ob-hand-actions");
    actions.append(&words);
    // Copy answers in the button and under it for a while; the popover stays, so it can be copied again.
    let turn = Rc::new(Cell::new(0u32));
    let copy =
        |icon: &'static str, text: &'static str, class: &str, get: Rc<dyn Fn() -> String>, done: &'static str| {
            let button = ui::button(&label(icon, text), class, "", || {});
            let (a, turn, says, said, preview) =
                (app.clone(), turn.clone(), says.clone(), said.clone(), preview.clone());
            let (rest, copied) = (label(icon, text), label("check", "Copied"));
            button.connect_clicked(move |button| {
                a.win.clipboard().set_text(&get());
                button.set_size_request(button.width(), -1);
                button.set_child(Some(&copied));
                says.set_text(done);
                preview.set_visible(false);
                said.set_visible(true);
                let mine = turn.get() + 1;
                turn.set(mine);
                let (turn, said, preview) = (turn.clone(), said.clone(), preview.clone());
                let (button, rest) = (button.clone(), rest.clone());
                glib::timeout_add_local_once(Duration::from_millis(2400), move || {
                    button.set_child(Some(&rest));
                    if turn.get() == mine {
                        said.set_visible(false);
                        preview.set_visible(true);
                    }
                });
            });
            button
        };
    let (name, own, whole, one) = (id.to_string(), except.clone(), full.clone(), group.clone());
    let line = Rc::new(move || command(&name, &own.borrow(), whole.get(), one.as_deref()));
    actions.append(&copy("terminal", "Copy command", "pill", line, "Command copied. Run it in your terminal."));
    let text = Rc::new(move || shown.borrow()["markdown"].as_str().unwrap_or("").to_string());
    let context = copy("copy", "Copy context", "pill primary", text, "Context copied. Paste it into any AI.");
    actions.append(&context);
    body.append(&actions);
    body.append(&foot);
    pop.set_child(Some(&body));

    let named = |name: &str| ui::find_named(app.layer.over.upcast_ref(), name).filter(|found| found.is_mapped());
    let button = at.cloned().or_else(|| named("panel-hand-off")).or_else(|| named("task-hand-off"));
    match button {
        Some(at) => {
            ui::show_at(app, &pop, &at, at.width(), at.height() + 4, gtk::PositionType::Bottom);
            pop.set_halign(gtk::Align::End);
        }
        None => ui::show_at(app, &pop, &app.page, app.page.width() - 400, 8, gtk::PositionType::Bottom),
    }
    // Ctrl+Shift+H, then Return, is all it takes.
    context.grab_focus();
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_command_prints_the_same_text() {
        let off = |parts: &[&str]| parts.iter().map(|part| part.to_string()).collect::<BTreeSet<_>>();
        assert_eq!(command("WEB-7", &off(&[]), false, None), "tavlane handoff WEB-7");
        assert_eq!(
            command("WEB-C1", &off(&["test", "brief"]), true, Some("g1")),
            "tavlane handoff WEB-C1 --group g1 --except brief,test --full"
        );
    }
}
