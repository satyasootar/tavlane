//! Messages at the bottom of the page, one at a time: what was just done, with its Undo, for five seconds;
//! an agent's news, which waits its turn; an error, which stays until it is closed. A message never takes
//! the keyboard (F6 goes to it, Escape closes it), and its clock stands still under the pointer. The rules
//! are those of the Windows app's `Toasts.cs`.

use std::cell::{Cell, RefCell};
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use tavlane_core::TaskStatus;

use crate::ui::{self, Glyph};
use crate::{A, motion};

#[derive(Clone, Copy, PartialEq, Default, Debug)]
pub enum Look {
    #[default]
    Done,
    Agent,
    Error,
}

pub struct Toast {
    /// One with the id of a message that shows or waits takes its place.
    pub id: &'static str,
    pub look: Look,
    pub text: String,
    /// The technical text, or what was typed, behind Details.
    pub details: String,
    pub actions: Vec<(String, Box<dyn Fn()>)>,
    /// In seconds; 0 stays until it is closed.
    pub stays: u32,
    /// Runs when the message goes and none of its actions was chosen.
    pub gone: Option<Box<dyn Fn()>>,
}

impl Default for Toast {
    fn default() -> Toast {
        let look = Look::Done;
        Toast { id: "", look, text: String::new(), details: String::new(), actions: Vec::new(), stays: 5, gone: None }
    }
}

struct Shown {
    toast: Toast,
    /// Quarters of a second.
    left: Cell<u32>,
}

type Over = (gtk::EventControllerMotion, gtk::EventControllerFocus);

pub struct Toasts {
    pub host: gtk::Box,
    /// The first one shows.
    queue: RefCell<Vec<Rc<Shown>>>,
    over: RefCell<Option<Over>>,
    ticks: Cell<bool>,
}

impl Toasts {
    pub fn new() -> Toasts {
        let host = ui::vbox(0);
        host.set_halign(gtk::Align::Center);
        host.set_valign(gtk::Align::End);
        host.set_margin_bottom(20);
        host.set_visible(false);
        Toasts { host, queue: RefCell::default(), over: RefCell::default(), ticks: Cell::new(false) }
    }
}

pub fn show(app: &A, text: &str, undo: Option<Box<dyn Fn()>>) {
    offer(app, text, undo.map(|undo| ("Undo", undo)));
}

/// A message with something else to do than Undo, or beside it.
pub fn offer<'a>(app: &A, text: &str, actions: impl IntoIterator<Item = (&'a str, Box<dyn Fn()>)>) {
    let actions = actions.into_iter().map(|(name, run)| (name.to_string(), run)).collect();
    say(app, Toast { text: text.into(), actions, ..Toast::default() });
}

/// Where a new message goes, and which one it takes the place of. `queue` has each one's id, look, and time.
fn place(queue: &[(&str, Look, u32)], id: &str, look: Look) -> (usize, Option<usize>) {
    let same = queue.iter().position(|(own, ..)| !id.is_empty() && *own == id);
    if look == Look::Agent && !queue.is_empty() {
        return (same.unwrap_or(queue.len()), same);
    }
    // One that stays longer steps back, and is there again after this one.
    let brief = queue.first().is_some_and(|(_, look, stays)| *look != Look::Error && (1..=5).contains(stays));
    (0, same.or(brief.then_some(0)))
}

pub fn say(app: &A, toast: Toast) {
    let out = {
        let mut queue = app.toasts.queue.borrow_mut();
        let now: Vec<_> = queue.iter().map(|one| (one.toast.id, one.toast.look, one.toast.stays)).collect();
        let (at, out) = place(&now, toast.id, toast.look);
        let out = out.map(|out| queue.remove(out));
        let left = Cell::new(toast.stays * 4);
        queue.insert(at, Rc::new(Shown { toast, left }));
        out
    };
    draw(app);
    out.inspect(|out| end(out));
}

fn end(shown: &Shown) {
    shown.toast.gone.as_ref().inspect(|gone| gone());
}

/// Whether a message shows or waits.
pub fn has(app: &A, id: &str) -> bool {
    app.toasts.queue.borrow().iter().any(|one| one.toast.id == id)
}

pub fn dismiss(app: &A, id: &str) {
    let at = app.toasts.queue.borrow().iter().position(|one| one.toast.id == id);
    at.inspect(|at| close(app, *at));
}

fn close(app: &A, at: usize) {
    let out = app.toasts.queue.borrow_mut().remove(at);
    draw(app);
    end(&out);
}

/// Ends all of them, as the window closes.
pub fn finish(app: &A) {
    for one in app.toasts.queue.take() {
        end(&one);
    }
}

/// The keyboard goes to the message, for F6.
pub fn focus(app: &A) -> bool {
    app.toasts.host.is_visible() && app.toasts.host.child_focus(gtk::DirectionType::TabForward)
}

fn draw(app: &A) {
    let own = &app.toasts;
    let had = gtk::prelude::RootExt::focus(&app.win).is_some_and(|now| now.is_ancestor(&own.host));
    app.let_go(&own.host);
    ui::clear(&own.host);
    own.over.take();
    let first = own.queue.borrow().first().cloned();
    own.host.set_visible(first.is_some());
    if had && first.is_none() {
        app.refocus();
    }
    let Some(shown) = first else { return };
    own.host.append(&card(app, &shown));
    // Over the tools of a design page.
    let chosen = !app.st.try_borrow().map_or(true, |s| s.chosen.is_empty());
    own.host.set_margin_bottom(if app.design.borrow().is_some() || chosen { 74 } else { 20 });
    if own.ticks.replace(true) {
        return;
    }
    let a = app.clone();
    glib::timeout_add_local(Duration::from_millis(250), move || {
        let own = &a.toasts;
        let Some(first) = own.queue.borrow().first().cloned() else {
            own.ticks.set(false);
            return glib::ControlFlow::Break;
        };
        let held = own.over.borrow().as_ref().is_some_and(|over| over.0.contains_pointer() || over.1.contains_focus());
        if first.toast.stays > 0 && !held {
            first.left.set(first.left.get().saturating_sub(1));
            if first.left.get() == 0 {
                close(&a, 0);
            }
        }
        glib::ControlFlow::Continue
    });
}

fn card(app: &A, shown: &Rc<Shown>) -> gtk::Box {
    let toast = &shown.toast;
    // The role makes a screen reader say it.
    let role = if toast.look == Look::Error { gtk::AccessibleRole::Alert } else { gtk::AccessibleRole::Status };
    let card = gtk::Box::builder().orientation(gtk::Orientation::Vertical).spacing(8).accessible_role(role).build();
    card.add_css_class("ob-toast");
    card.set_widget_name(toast.id);
    let line = ui::hbox(10);
    let mark: gtk::Widget = match toast.look {
        Look::Done => ui::glyph(Glyph::Status(TaskStatus::Done, false), 16).upcast(),
        Look::Error => {
            let icon = ui::hbox(0);
            icon.add_css_class("ob-late");
            icon.append(&ui::icon("alert"));
            icon.upcast()
        }
        Look::Agent => {
            let dot = ui::hbox(0);
            dot.add_css_class("ob-dot-live");
            dot.upcast()
        }
    };
    mark.set_valign(gtk::Align::Center);
    line.append(&mark);
    let text = ui::wrapped(&toast.text, "", 44);
    text.set_hexpand(true);
    text.set_valign(gtk::Align::Center);
    line.append(&text);
    let button = |text: &str, run: Box<dyn Fn()>| {
        let button = ui::text_button(text, "bare", run);
        button.set_valign(gtk::Align::Center);
        line.append(&button);
    };
    if !toast.details.is_empty() {
        let more = ui::vbox(6);
        let words = ui::wrapped(&toast.details, "dim small", 52);
        words.set_selectable(true);
        words.set_focusable(false);
        let room = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .propagate_natural_height(true)
            .max_content_height(160)
            .child(&words)
            .build();
        more.append(&room);
        let (a, details) = (app.clone(), toast.details.clone());
        let copy = ui::text_button("Copy", "pill", move || a.win.clipboard().set_text(&details));
        copy.set_halign(gtk::Align::Start);
        more.append(&copy);
        more.set_visible(false);
        card.append(&more);
        button("Details", Box::new(move || more.set_visible(!more.is_visible())));
    }
    for (at, (name, _)) in toast.actions.iter().enumerate() {
        let (a, own) = (app.clone(), Rc::downgrade(shown));
        button(
            name,
            Box::new(move || {
                let Some(own) = own.upgrade() else { return };
                // Gone first: what it does may have a message of its own.
                a.toasts.queue.borrow_mut().retain(|one| !Rc::ptr_eq(one, &own));
                draw(&a);
                (own.toast.actions[at].1)();
            }),
        );
    }
    if toast.stays == 0 {
        let a = app.clone();
        let cross = ui::button(&ui::icon("close"), "bare", "Close", move || close(&a, 0));
        cross.set_widget_name("toast-close");
        cross.set_valign(gtk::Align::Center);
        line.append(&cross);
    }
    card.prepend(&line);
    if !motion::enabled() {
        card.add_css_class("ob-still");
    }
    let over = (gtk::EventControllerMotion::new(), gtk::EventControllerFocus::new());
    card.add_controller(over.0.clone());
    card.add_controller(over.1.clone());
    app.toasts.over.replace(Some(over));
    let keys = gtk::EventControllerKey::new();
    let a = app.clone();
    keys.connect_key_pressed(move |_, key, _, _| {
        if key != gdk::Key::Escape {
            return glib::Propagation::Proceed;
        }
        close(&a, 0);
        glib::Propagation::Stop
    });
    card.add_controller(keys);
    card
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn what_was_just_done_shows_at_once_and_news_waits() {
        let undo = ("", Look::Done, 5);
        let (error, delete) = (("error", Look::Error, 0), ("task-deleted", Look::Done, 10));
        assert_eq!(place(&[], "", Look::Agent), (0, None));
        assert_eq!(place(&[undo], "", Look::Done), (0, Some(0)));
        // An error, and one with a longer Undo, are there again afterwards.
        assert_eq!(place(&[error], "", Look::Done), (0, None));
        assert_eq!(place(&[delete], "", Look::Done), (0, None));
        assert_eq!(place(&[undo, delete], "task-deleted", Look::Done), (0, Some(1)));
        assert_eq!(place(&[undo], "news", Look::Agent), (1, None));
        assert_eq!(place(&[undo, ("news", Look::Agent, 5)], "news", Look::Agent), (1, Some(1)));
    }
}
