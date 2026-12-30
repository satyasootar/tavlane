//! What lies over the whole window, one at a time: New task and Search. The window under it is dimmed and
//! takes no keyboard until it closes, and gets the keyboard back then.

use std::cell::{Cell, RefCell};

use gtk::prelude::*;
use gtk::{gdk, glib, pango};
use gtk4 as gtk;

use crate::A;
use crate::{menu, ui};

pub struct Layer {
    pub over: gtk::Overlay,
    root: gtk::Box,
    scrim: gtk::Box,
    open: RefCell<Option<Open>>,
    /// What is open wants an answer: Escape and a press beside it don't close it.
    firm: Cell<bool>,
}

struct Open {
    shown: gtk::Widget,
    closed: Box<dyn Fn()>,
    before: Option<glib::WeakRef<gtk::Widget>>,
}

impl Layer {
    pub fn new(root: gtk::Box) -> Layer {
        let over = gtk::Overlay::new();
        over.set_child(Some(&root));
        let scrim = ui::hbox(0);
        scrim.add_css_class("ob-scrim");
        scrim.set_visible(false);
        over.add_overlay(&scrim);
        Layer { over, root, scrim, open: RefCell::default(), firm: Cell::new(false) }
    }
}

/// A press beside what is open closes it.
pub fn listen(app: &A) {
    let press = gtk::GestureClick::new();
    let a = app.clone();
    press.connect_pressed(move |_, _, _, _| {
        if !is_firm(&a) {
            close(&a);
        }
    });
    app.layer.scrim.add_controller(press);
    // Escape, once a field or a list in it had the key.
    let keys = gtk::EventControllerKey::new();
    let a = app.clone();
    keys.connect_key_pressed(move |_, key, _, _| {
        if key == gdk::Key::Escape && (is_firm(&a) || close(&a)) {
            glib::Propagation::Stop
        } else {
            glib::Propagation::Proceed
        }
    });
    app.layer.over.add_controller(keys);
}

pub fn is_open(app: &A) -> bool {
    app.layer.open.borrow().is_some()
}

pub fn is_firm(app: &A) -> bool {
    app.layer.firm.get()
}

/// The same for a question that has to be answered.
pub fn ask(app: &A, shown: &impl IsA<gtk::Widget>, closed: impl Fn() + 'static) {
    open(app, shown, closed);
    app.layer.firm.set(true);
    menu::update(app);
}

/// Shows a widget over the window, in place of the one that is open. `closed` runs when it goes.
pub fn open(app: &A, shown: &impl IsA<gtk::Widget>, closed: impl Fn() + 'static) {
    close(app);
    let shown = shown.as_ref();
    app.layer.over.add_overlay(shown);
    let before = gtk::prelude::RootExt::focus(&app.win).map(|now| now.downgrade());
    app.let_go(&app.layer.root);
    app.layer.root.set_can_focus(false);
    app.layer.scrim.set_visible(true);
    // Lower in a tall window, near the top in a low one.
    shown.set_margin_top((app.height() / 6).clamp(16, 132));
    app.layer.open.replace(Some(Open { shown: shown.clone(), closed: Box::new(closed), before }));
    menu::update(app);
}

/// Closes what is open, and says whether something was.
pub fn close(app: &A) -> bool {
    let Some(open) = app.layer.open.take() else { return false };
    app.layer.firm.set(false);
    app.let_go(&open.shown);
    app.layer.root.set_can_focus(true);
    app.layer.scrim.set_visible(false);
    (open.closed)();
    app.layer.over.remove_overlay(&open.shown);
    menu::update(app);
    match open.before.and_then(|w| w.upgrade()).filter(|w| w.is_mapped()) {
        Some(before) => {
            before.grab_focus();
        }
        None => app.refocus(),
    }
    true
}

/// The frame of a window over the page.
pub fn frame(width: i32) -> gtk::Box {
    let frame = ui::vbox(0);
    frame.add_css_class("ob-window");
    frame.set_size_request(width, -1);
    frame.set_halign(gtk::Align::Center);
    frame.set_valign(gtk::Align::Start);
    frame.set_margin_bottom(16);
    frame
}

/// A label cut at its end where the room ends.
pub fn cut(text: &str, class: &str) -> gtk::Label {
    let label = ui::lbl(text, class);
    label.set_ellipsize(pango::EllipsizeMode::End);
    label
}
