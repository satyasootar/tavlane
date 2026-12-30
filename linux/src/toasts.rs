//! One message at a time at the bottom of the page: what just happened, with its Undo, for five seconds.

use std::cell::{Cell, RefCell};
use std::rc::Rc;
use std::time::Duration;

use gtk::glib;
use gtk::prelude::*;
use gtk4 as gtk;

use crate::{A, ui};

pub struct Toasts {
    pub host: gtk::Box,
    timer: RefCell<Option<glib::SourceId>>,
}

impl Toasts {
    pub fn new() -> Toasts {
        let host = ui::vbox(0);
        host.set_halign(gtk::Align::Center);
        host.set_valign(gtk::Align::End);
        host.set_margin_bottom(20);
        host.set_visible(false);
        Toasts { host, timer: RefCell::default() }
    }
}

pub fn hide(app: &A) {
    if let Some(timer) = app.toasts.timer.take() {
        timer.remove();
    }
    ui::clear(&app.toasts.host);
    app.toasts.host.set_visible(false);
}

pub fn show(app: &A, text: &str, undo: Option<Box<dyn Fn()>>) {
    offer(app, text, undo.map(|undo| ("Undo", undo)));
}

/// What a message's button says and does.
type Action<'a> = (&'a str, Box<dyn Fn()>);

/// A message with something else to do than Undo, or beside it.
pub fn offer<'a>(app: &A, text: &str, actions: impl IntoIterator<Item = Action<'a>>) {
    hide(app);
    // The role makes a screen reader say it.
    let card = gtk::Box::builder().spacing(12).accessible_role(gtk::AccessibleRole::Status).build();
    card.add_css_class("ob-toast");
    card.append(&ui::lbl(text, ""));
    for (name, undo) in actions {
        let a = app.clone();
        card.append(&ui::text_button(name, "pill", move || {
            // Hidden first: what it does may have a message of its own.
            hide(&a);
            undo();
        }));
    }
    // The clock stands still while the pointer or the keyboard is on the message.
    let over = Rc::new((gtk::EventControllerMotion::new(), gtk::EventControllerFocus::new()));
    card.add_controller(over.0.clone());
    card.add_controller(over.1.clone());
    app.toasts.host.append(&card);
    // Over the tools of a design page.
    app.toasts.host.set_margin_bottom(if app.design.borrow().is_some() { 74 } else { 20 });
    app.toasts.host.set_visible(true);
    let (a, left) = (app.clone(), Cell::new(20));
    let timer = glib::timeout_add_local(Duration::from_millis(250), move || {
        if !over.0.contains_pointer() && !over.1.contains_focus() {
            left.set(left.get() - 1);
        }
        if left.get() > 0 {
            return glib::ControlFlow::Continue;
        }
        // Breaking removes the timer: `hide` must not do it again.
        a.toasts.timer.replace(None);
        hide(&a);
        glib::ControlFlow::Break
    });
    app.toasts.timer.replace(Some(timer));
}
