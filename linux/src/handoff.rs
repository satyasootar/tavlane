//! Hand off: everything an AI needs to start, as the core writes it (`handoff.rs` there).

use gtk::prelude::*;
use gtk4 as gtk;
use serde_json::json;

use crate::{A, board, links, toasts};

/// Copies a task's hand-off text.
pub fn show(app: &A, id: &str) {
    app.save_texts();
    let name = board::name(app, id);
    let answer = links::read(app, "handoff", &json!({ "args": { "id": name } }));
    if let Some(text) = answer["markdown"].as_str() {
        app.win.clipboard().set_text(text);
        toasts::show(app, &format!("{name} copied for an AI"), None);
    }
}
