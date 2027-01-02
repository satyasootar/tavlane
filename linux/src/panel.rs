//! The open task, over the right of the page, so the page keeps its size and stays in use. It is built
//! the first time a task opens and kept.

use std::cell::{Cell, RefCell};
use std::rc::Rc;

use gtk::prelude::*;
use gtk4 as gtk;

use crate::task_view::{self, TaskView};
use crate::ui;
use crate::{A, handoff, pages};

pub const WIDTH: i32 = 400;

pub struct Panel {
    view: Rc<TaskView>,
    bar: gtk::Box,
    /// The theme and accent it was built for: the colors in a text are the field's own.
    look: String,
    id: RefCell<String>,
    wide: Cell<i32>,
}

fn make(app: &A, look: String) -> Rc<Panel> {
    let view = TaskView::new(app, false);
    let bar = ui::hbox(2);
    bar.add_css_class("ob-panel-bar");
    let body = ui::vbox(0);
    body.set_hexpand(true);
    body.append(&bar);
    view.root.add_css_class("ob-panel-body");
    body.append(&view.scrolls(app, None));

    let grip = ui::hbox(0);
    grip.set_size_request(6, -1);
    grip.set_halign(gtk::Align::Start);
    grip.set_cursor_from_name(Some("ew-resize"));
    grip.set_tooltip_text(Some("Drag to change the width"));
    let drag = gtk::GestureDrag::new();
    let (a, own) = (app.clone(), grip.downgrade());
    drag.connect_drag_update(move |drag, dx, _| {
        // Against the window: the edge under the pointer moves with it.
        let from = drag.start_point().map_or(0.0, |(x, _)| x);
        let at = gtk::graphene::Point::new((from + dx) as f32, 0.0);
        let Some(at) = own.upgrade().and_then(|grip| grip.compute_point(&crate::zoom::content(&grip)?, &at)) else {
            return;
        };
        a.st.borrow_mut().panel_width = (a.width() - at.x() as i32).clamp(340, 640);
        size(&a);
    });
    let a = app.clone();
    drag.connect_drag_end(move |_, _, _| a.save_settings());
    grip.add_controller(drag);

    let over = gtk::Overlay::new();
    over.set_child(Some(&body));
    over.add_overlay(&grip);
    ui::clear(&app.panel);
    app.panel.append(&over);
    Rc::new(Panel { view, bar, look, id: RefCell::default(), wide: Cell::new(0) })
}

/// The panel's width, never wider than the page, and the page's room to scroll out from under it.
fn size(app: &A) {
    let room = app.width().max(560) - if app.st.borrow().sidebar_shown() { 224 } else { 52 };
    let wide = app.st.borrow().panel_width.min(room);
    app.panel.set_size_request(wide, -1);
    if let Some(board) = app.board.borrow().as_ref() {
        board.cover(if app.panel.is_visible() { wide } else { 0 });
    }
}

fn fill_bar(app: &A, bar: &gtk::Box, id: &str) {
    ui::clear(bar);
    let (a, own) = (app.clone(), id.to_string());
    let name = ui::lbl(&crate::board::name(app, id), "faint small");
    let copy = ui::button(&name, "bare", "Copy the id", move || task_view::copy_id(&a, &own));
    copy.set_widget_name("panel-copy-id");
    copy.add_css_class("ob-out");
    bar.append(&copy);
    bar.append(&ui::spacer());
    let hand = ui::hbox(6);
    hand.append(&ui::glyph(ui::Glyph::Icon("hand-off"), 14));
    hand.append(&ui::lbl("Hand off", ""));
    let (a, own) = (app.clone(), id.to_string());
    let hand = ui::button(&hand, "bare", "Give it to an AI (Ctrl Shift H)", move || handoff::show(&a, &own));
    hand.set_widget_name("panel-hand-off");
    bar.append(&hand);
    let (a, own) = (app.clone(), id.to_string());
    let more = ui::button(&ui::icon("dots"), "bare", "More", || {});
    more.set_widget_name("panel-more");
    more.connect_clicked(move |more| {
        if let Some(task) = a.task(&own) {
            let menu = ui::menu(pages::task_items(&a, &task));
            ui::show_at(&a, &menu, more, 0, more.height(), gtk::PositionType::Bottom);
        }
    });
    bar.append(&more);
    let (a, own) = (app.clone(), id.to_string());
    let expand = ui::button(&ui::icon("expand"), "bare", "Open full page (Ctrl O)", move || a.open_page(&own));
    expand.set_widget_name("panel-expand");
    bar.append(&expand);
    let a = app.clone();
    let close = ui::button(&ui::icon("close"), "bare", "Close (Esc)", move || a.select(None));
    close.set_widget_name("panel-close");
    bar.append(&close);
}

pub fn build(app: &A) {
    let task = {
        let s = app.st.borrow();
        let id = s.selected.as_ref().filter(|_| !s.full);
        id.and_then(|id| s.tasks.iter().find(|task| &task.id == id)).cloned()
    };
    let kept = app.task_panel.borrow().clone();
    let Some(task) = task else {
        app.scrim.set_visible(false);
        if let Some(panel) = kept.filter(|_| app.panel.is_visible()) {
            panel.view.close(app);
            let id = panel.id.take();
            let had = app.panel.focus_child().is_some();
            app.let_go(&app.panel);
            app.panel.set_visible(false);
            size(app);
            // The keyboard goes back to the task's card or row.
            if had {
                app.set_focused(Some(id));
                app.refocus();
            }
        }
        return;
    };
    let look = format!("{}{}", app.dark(), app.accent().css());
    let panel = match kept.filter(|panel| panel.look == look) {
        Some(panel) => panel,
        None => {
            app.let_go(&app.panel);
            if let Some(old) = app.task_panel.take() {
                old.view.save(app);
            }
            let panel = make(app, look);
            app.task_panel.replace(Some(panel.clone()));
            panel
        }
    };
    let opens = !app.panel.is_visible();
    let other = *panel.id.borrow() != task.id;
    if other {
        panel.id.replace(task.id.clone());
        fill_bar(app, &panel.bar, &task.id);
    }
    panel.view.show(app, &task, true);
    app.panel.set_visible(true);
    app.scrim.set_visible(app.width() < 1000);
    let wide = app.st.borrow().panel_width;
    if opens || panel.wide.replace(wide) != wide {
        size(app);
    }
    size(app);
    if (opens || other)
        && let Some(board) = app.board.borrow().as_ref()
    {
        board.bring_out(app, &task.id);
    }
}

pub fn save(app: &A) {
    if let Some(panel) = app.task_panel.borrow().clone() {
        panel.view.save(app);
    }
}

pub fn add_link(app: &A) {
    if let Some(panel) = app.task_panel.borrow().clone() {
        panel.view.add_link(app, panel.bar.upcast_ref());
    }
}
