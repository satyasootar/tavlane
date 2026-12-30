//! The open task as a page of its own: a comfortable place to write it well enough that an AI can do it
//! without asking. It lies over the page it was opened from, which is as it was on the way back.

use std::cell::{Cell, RefCell};
use std::rc::Rc;

use gtk::prelude::*;
use gtk4 as gtk;
use tavlane_core::PinKind;

use crate::task_view::TaskView;
use crate::ui::{self, Glyph};
use crate::{A, State, View, handoff, pages};

pub struct Page {
    view: Rc<TaskView>,
    bar: gtk::Box,
    scroller: gtk::ScrolledWindow,
    look: String,
    id: RefCell<String>,
    pinned: Cell<Option<bool>>,
}

pub fn page_name(s: &State) -> &'static str {
    match s.view {
        View::Home => "Home",
        View::Overview => "Overview",
        View::Items => "Tasks",
        View::Design => "Design",
        View::Modules => "Modules",
        View::Labels => "Labels",
        View::Archived => "Archive",
        View::Insights => "Insights",
    }
}

fn make(app: &A, look: String) -> Rc<Page> {
    let view = TaskView::new(app, true);
    let bar = ui::hbox(2);
    bar.add_css_class("ob-page-head");
    let scroller = view.scrolls(app, Some(640));
    view.root.add_css_class("ob-task-column");
    scroller.set_hexpand(true);
    view.side.add_css_class("ob-task-side");
    let side = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .width_request(288)
        .child(&view.side)
        .build();
    side.set_hexpand(false);
    view.side.bind_property("visible", &side, "visible").sync_create().build();
    let row = ui::hbox(0);
    row.set_vexpand(true);
    row.append(&scroller);
    row.append(&side);
    let page = ui::vbox(0);
    page.add_css_class("ob-page");
    page.append(&bar);
    page.append(&row);
    ui::clear(&app.full_page);
    app.full_page.append(&page);
    Rc::new(Page { view, bar, scroller, look, id: RefCell::default(), pinned: Cell::default() })
}

fn fill_bar(app: &A, page: &Page, id: &str, pinned: bool) {
    let bar = &page.bar;
    if page.view.saved.parent().is_some() {
        bar.remove(&page.view.saved);
    }
    ui::clear(bar);
    let back = ui::hbox(6);
    back.append(&ui::glyph(Glyph::Icon("back"), 14));
    back.append(&ui::lbl(page_name(&app.st.borrow()), ""));
    let a = app.clone();
    let back = ui::button(&back, "bare", "Go back (Alt Left)", move || a.close_page());
    back.set_widget_name("task-back");
    bar.append(&back);
    bar.append(&ui::spacer());
    page.view.saved.set_margin_end(8);
    bar.append(&page.view.saved);
    let (a, own) = (app.clone(), id.to_string());
    let tip = if pinned { "Unpin from the sidebar" } else { "Pin to the sidebar" };
    let class = if pinned { "bare on" } else { "bare" };
    bar.append(&ui::button(&ui::icon("pin"), class, tip, move || a.toggle_pin(PinKind::Task, &own, pinned)));
    let (a, own) = (app.clone(), id.to_string());
    let more = ui::button(&ui::icon("dots"), "bare", "More", || {});
    more.connect_clicked(move |more| {
        if let Some(task) = a.task(&own) {
            let menu = ui::menu(pages::task_items(&a, &task));
            ui::show_at(&a, &menu, more, 0, more.height(), gtk::PositionType::Bottom);
        }
    });
    bar.append(&more);
    let hand = ui::hbox(6);
    hand.append(&ui::glyph(Glyph::Icon("hand-off"), 14));
    hand.append(&ui::lbl("Hand off", ""));
    let (a, own) = (app.clone(), id.to_string());
    let hand = ui::button(&hand, "pill primary", "Give it to an AI (Ctrl Shift H)", move || handoff::show(&a, &own));
    hand.set_margin_start(6);
    hand.set_widget_name("task-hand-off");
    bar.append(&hand);
}

pub fn build(app: &A) {
    let (task, pinned) = {
        let s = app.st.borrow();
        let id = s.selected.as_ref().filter(|_| s.full);
        let task = id.and_then(|id| s.tasks.iter().find(|task| &task.id == id)).cloned();
        let pinned = |id: &str| s.pins.iter().any(|pin| pin.kind == PinKind::Task && pin.item_id == id);
        let pinned = task.as_ref().is_some_and(|task| pinned(&task.id));
        (task, pinned)
    };
    let kept = app.task_page.borrow().clone();
    let Some(task) = task else {
        if let Some(page) = kept.filter(|_| app.full_page.is_visible()) {
            page.view.close(app);
            let id = page.id.take();
            app.let_go(&app.full_page);
            app.full_page.set_visible(false);
            app.page.set_visible(true);
            app.set_focused(Some(id));
            app.refocus();
        }
        return;
    };
    let look = format!("{}{}", app.dark(), app.accent().css());
    let page = match kept.filter(|page| page.look == look) {
        Some(page) => page,
        None => {
            app.let_go(&app.full_page);
            if let Some(old) = app.task_page.take() {
                old.view.save(app);
            }
            let page = make(app, look);
            app.task_page.replace(Some(page.clone()));
            page
        }
    };
    let opens = !app.full_page.is_visible();
    if opens {
        app.let_go(&app.page);
        app.page.set_visible(false);
        app.full_page.set_visible(true);
        page.pinned.take();
    }
    let other = *page.id.borrow() != task.id;
    if other || page.pinned.get() != Some(pinned) {
        page.id.replace(task.id.clone());
        page.pinned.set(Some(pinned));
        fill_bar(app, &page, &task.id, pinned);
    }
    let sidebar = if app.st.borrow().sidebar_shown() { 224 } else { 52 };
    page.view.show(app, &task, app.width() - sidebar < 1000);
    if other {
        page.scroller.vadjustment().set_value(0.0);
    }
    if opens {
        ui::focus_named(page.bar.upcast_ref(), "task-back");
    }
}

pub fn save(app: &A) {
    if let Some(page) = app.task_page.borrow().clone() {
        page.view.save(app);
    }
}

pub fn add_link(app: &A) {
    if let Some(page) = app.task_page.borrow().clone() {
        page.view.add_link(app, page.bar.upcast_ref());
    }
}
