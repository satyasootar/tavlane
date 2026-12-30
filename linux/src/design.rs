//! Design: a project's pages, on which diagrams and prototypes lie side by side as frames. This is what is
//! around the sheet of `diagram.rs`: the bar with the page button and its menu, the tools, the zoom, the bar
//! and the menu of what is chosen, comments, what can be added, and the empty page. A page is a canvas of the
//! core; which one is open and where it is looked at is kept here (`Designs`) until the app closes.

use std::cell::{Cell, OnceCell, RefCell};
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, gio, glib, pango};
use gtk4 as gtk;
use serde_json::{Value, json};
use tavlane_core::{LinkKind, Project, TaskStatus};

use crate::canvas::{self, Board, Comment, Info, Node, Point, View as Place, at};
use crate::canvas_edit::{self as rules, Editor, Moved};
use crate::diagram::{self, Sheet, TOOLS, Tool};
use crate::ui::{self, Glyph};
use crate::{A, State, View, board, handoff, layer, links, picks, pictures, toasts};

/// What is kept of Design while the app is open.
#[derive(Default)]
pub struct Designs {
    pub editor: Editor,
    /// Where each page is looked at.
    pub views: HashMap<String, Place>,
    /// The page each project was on.
    pub open: HashMap<String, String>,
    /// The diagrams added as an ER diagram, so an empty one goes on saying so under another name.
    er: HashSet<String>,
    pub comments: Vec<Comment>,
    comments_open: bool,
    show_resolved: bool,
    /// The spot the next comment is on.
    spot: Option<Point>,
    /// Nodes to choose and bring into view once their page is open.
    go: Option<Vec<String>>,
}

pub struct Design {
    pub sheet: Rc<Sheet>,
    page: gtk::Button,
    count: gtk::Label,
    name: gtk::Label,
    id: gtk::Label,
    undo: gtk::Button,
    redo: gtk::Button,
    comments: gtk::Button,
    open_comments: gtk::Label,
    /// What only an open page has.
    of_page: [gtk::Widget; 3],
    tools: Vec<(Tool, gtk::Button)>,
    tip: gtk::Label,
    zoom: gtk::Label,
    empty: gtk::Box,
    side: gtk::Box,
    list: gtk::Box,
    field: gtk::TextView,
    hint: gtk::Label,
    /// The pages under a frame that is dragged to one, and the chip that follows it.
    drop: RefCell<Option<DropMenu>>,
    waits: Cell<Option<Point>>,
    turn: Cell<u32>,
    own: OnceCell<std::rc::Weak<Design>>,
}

struct DropMenu {
    menu: gtk::Box,
    chip: gtk::Label,
    rows: Vec<(gtk::Box, String)>,
    over: Option<String>,
}

fn design(app: &A) -> Option<Rc<Design>> {
    app.design.borrow().clone()
}

pub fn sheet(app: &A) -> Option<Rc<Sheet>> {
    design(app).map(|design| design.sheet.clone())
}

// Lists of things to do

/// Draws the page menu again, with the name of a page open to change.
type Again = Rc<dyn Fn(Option<&str>)>;
/// What a button of the bar beside what is chosen does.
type Press = Rc<dyn Fn(&A, &gtk::Button)>;
/// What Add offers: its icon, its name, what it is, and how it is added.
type Addable = (&'static str, &'static str, &'static str, fn(&A));

/// A line of a menu; none is a line between two groups.
pub struct Do {
    icon: Option<&'static str>,
    text: String,
    /// Said in a fainter ink at its end.
    note: String,
    on: bool,
    run: Box<dyn Fn()>,
}

impl Do {
    pub fn noted(self, note: &str) -> Do {
        Do { note: note.into(), ..self }
    }
}

pub fn act(icon: &'static str, text: &str, run: impl Fn() + 'static) -> Option<Do> {
    Some(Do { icon: Some(icon), text: text.into(), note: String::new(), on: false, run: Box::new(run) })
}

/// One of a choice: ticked when it is the one there is.
pub fn pick(icon: Option<&'static str>, text: &str, on: bool, run: impl Fn() + 'static) -> Option<Do> {
    Some(Do { icon, text: text.into(), note: String::new(), on, run: Box::new(run) })
}

fn show_menu(app: &A, at: &impl IsA<gtk::Widget>, x: i32, y: i32, side: gtk::PositionType, lines: Vec<Option<Do>>) {
    let pop = ui::popover("ob-menu");
    let list = ui::vbox(0);
    for line in lines {
        let Some(line) = line else {
            let rule = gtk::Separator::new(gtk::Orientation::Horizontal);
            rule.add_css_class("ob-menu-rule");
            list.append(&rule);
            continue;
        };
        let row = ui::hbox(8);
        if let Some(icon) = line.icon {
            row.append(&ui::icon(icon));
        }
        let name = ui::lbl(&line.text, "");
        name.set_hexpand(true);
        row.append(&name);
        if !line.note.is_empty() {
            row.append(&ui::lbl(&line.note, "faint small"));
        }
        if line.on {
            row.append(&ui::icon("check"));
        }
        let weak = pop.downgrade();
        list.append(&ui::button(&row, "bare menu-item", "", move || {
            weak.upgrade().iter().for_each(ui::shut);
            (line.run)();
        }));
    }
    pop.set_child(Some(&list));
    ui::show_at(app, &pop, at, x, y, side);
}

pub fn under(app: &A, button: &gtk::Button, lines: Vec<Option<Do>>) {
    show_menu(app, button, 0, button.height() + 4, gtk::PositionType::Bottom, lines);
}

// The open page

/// Notes which page the project is on.
pub fn opened(app: &A, page: Option<&str>) {
    let pid = app.st.borrow().pid.clone();
    let mut designs = app.designs.borrow_mut();
    match page {
        Some(page) => drop(designs.open.insert(pid, page.to_string())),
        None => drop(designs.open.remove(&pid)),
    }
}

pub fn open_page(app: &A, page: &str, choose: Option<Vec<String>>) {
    opened(app, Some(page));
    app.designs.borrow_mut().go = choose;
    {
        let mut s = app.st.borrow_mut();
        s.over = None;
        s.view = View::Design;
    }
    app.refresh();
}

/// The page before or after the open one.
pub fn step_page(app: &A, by: isize) {
    let next = {
        let s = app.st.borrow();
        let designs = app.designs.borrow();
        let at = s.pages.iter().position(|page| Some(&page.id) == designs.editor.page.as_ref());
        at.and_then(|at| at.checked_add_signed(by)).and_then(|at| s.pages.get(at)).map(|page| page.id.clone())
    };
    next.inspect(|page| open_page(app, page, None));
}

/// Asks the core for a canvas call, and says why when it can't be done.
fn ask(app: &A, tool: &str, args: Value) -> Option<Value> {
    rules::call(&app.store, tool, args).map_err(|why| app.error(&why)).ok()
}

/// Brings the page up to date with the store: the open canvas, its comments, and what is around it.
pub fn fill(app: &A, s: &State, design: &Design) {
    let known = {
        let mut designs = app.designs.borrow_mut();
        let designs = &mut *designs;
        let wanted = designs.open.get(&s.pid).filter(|id| s.pages.iter().any(|page| page.id == **id));
        let page = wanted.or(s.pages.first().map(|page| &page.id)).cloned();
        let same = designs.editor.page == page && designs.editor.project == s.pid;
        let known: Option<Vec<String>> =
            same.then(|| designs.editor.board.nodes.iter().map(|node| node.id.clone()).collect());
        designs.editor.open(&app.store, &s.pid, page.clone());
        if !same {
            designs.spot = None;
        }
        let read = page.map(|page| json!({ "canvas": page, "resolved": true }));
        let read = read.and_then(|args| rules::call(&app.store, "list_canvas_comments", args).ok());
        designs.comments = read.as_ref().map(canvas::comments).unwrap_or_default();
        known
    };
    design.count.set_text(&s.pages.len().to_string());
    if let Some(known) = &known {
        tell_new(app, known);
    }
    design.sheet.fill(known);
    let go = app.designs.borrow_mut().go.take();
    if let Some(ids) = go {
        let own = design.sheet.clone();
        glib::idle_add_local_once(move || {
            own.level.borrow_mut().clear();
            own.edit(|e| e.select(ids));
            if let Some(area) = own.see(|e| canvas::bounds(&e.selected())) {
                own.show_area(area);
            }
        });
    }
    fill_comments(app, design);
}

/// Says what an agent added to the open page. The view never moves by itself.
fn tell_new(app: &A, known: &[String]) {
    let (page, new, what) = {
        let designs = app.designs.borrow();
        let board = &designs.editor.board;
        let new: Vec<&Node> = board.nodes.iter().filter(|node| !known.contains(&node.id)).collect();
        // What came with a new group is said by its name.
        let own = |node: &&&Node| !new.iter().any(|other| other.id == node.group);
        let outer: Vec<&Node> = new.iter().filter(own).copied().collect();
        let what = match outer.as_slice() {
            [] => return,
            [one] => one.short(28),
            all => format!("{} items", all.len()),
        };
        (board.id.clone(), outer.iter().map(|node| node.id.clone()).collect::<Vec<_>>(), what)
    };
    let history =
        rules::call(&app.store, "get_canvas", json!({ "canvas": page, "view": "history" })).unwrap_or_default();
    let actor = history["history"][0]["actor"].as_str().unwrap_or("").to_string();
    if actor.is_empty() {
        return;
    }
    let a = app.clone();
    let show: Box<dyn Fn()> = Box::new(move || open_page(&a, &page, Some(new.clone())));
    toasts::offer(app, &format!("{actor} added {what}"), Some(("Show", show)));
}

/// After an edit or another choice: what the bar says, and what the next comment is on.
pub fn changed(app: &A) {
    let Some(design) = design(app) else { return };
    let designs = app.designs.borrow();
    let editor = &designs.editor;
    let board = &editor.board;
    design.name.set_text(if board.id.is_empty() { "Design" } else { &board.name });
    design.id.set_text(&board.id);
    design.of_page.iter().for_each(|widget| widget.set_visible(!board.id.is_empty()));
    let says = |button: &gtk::Button, name: &str, step: Option<&str>, keys: &str| {
        button.set_sensitive(step.is_some());
        let what = step.map_or(String::new(), |step| format!(" {}", step.to_lowercase()));
        button.set_tooltip_text(Some(&format!("{name}{what} ({keys})")));
    };
    says(&design.undo, "Undo", editor.undo_name(), "Ctrl Z");
    says(&design.redo, "Redo", editor.redo_name(), "Ctrl Y");
    design.empty.set_visible(board.nodes.is_empty());
    let open = designs.comments.iter().filter(|comment| !comment.resolved).count();
    design.open_comments.set_text(&open.to_string());
    design.hint.set_text(&comment_on(&designs).1);
}

pub fn zoomed(app: &A, scale: f64) {
    if let Some(design) = design(app) {
        design.zoom.set_text(&format!("{}%", (scale * 100.0).round()));
    }
}

pub fn show_tool(app: &A) {
    let Some(design) = design(app) else { return };
    let now = design.sheet.tool.get();
    for (tool, button) in &design.tools {
        if *tool == now { button.add_css_class("ob-on") } else { button.remove_css_class("ob-on") }
    }
    let says = TOOLS.iter().find(|(tool, ..)| *tool == now).map_or("", |(_, _, _, says, _)| says);
    design.tip.set_text(if design.sheet.arrow_started() { "Now click where the arrow ends" } else { says });
    design.tip.set_visible(!says.is_empty());
}

pub fn is_er(app: &A, diagram: &Node) -> bool {
    diagram.label.split(' ').any(|word| word == "ER")
        || app.designs.borrow().er.contains(&format!("{}/{}", app.designs.borrow().editor.board.id, diagram.id))
}

pub fn unspot(app: &A) {
    app.designs.borrow_mut().spot = None;
}

// The page

pub fn build(app: &A) -> (gtk::Widget, Rc<Design>) {
    let sheet = diagram::build(app);
    let on = |run: fn(&Rc<Sheet>)| {
        let own = Rc::downgrade(&sheet);
        move || {
            own.upgrade().inspect(run);
        }
    };

    // The bar.
    let count = ui::lbl("0", "keycap");
    let name = layer::cut("Design", "strong");
    name.set_max_width_chars(36);
    let inside = ui::hbox(8);
    inside.append(&count);
    inside.append(&name);
    inside.append(&ui::glyph(Glyph::Icon("chevron-down"), 14));
    let a = app.clone();
    let page = ui::button(&inside, "bare", "Pages", move || page_menu(&a));
    page.set_widget_name("canvas-title");
    let id = ui::lbl("", "faint small");
    let undo = ui::button(&ui::icon("undo"), "bare", "Undo (Ctrl Z)", on(|own| own.step(true)));
    let redo = ui::button(&ui::icon("redo"), "bare", "Redo (Ctrl Y)", on(|own| own.step(false)));
    let inside = ui::hbox(6);
    inside.append(&ui::icon("comment"));
    inside.append(&ui::lbl("Comments", ""));
    let open_comments = ui::lbl("0", "faint");
    inside.append(&open_comments);
    let a = app.clone();
    let comments = ui::button(&inside, "bare", "Comments on this page", move || toggle_comments(&a));
    comments.set_widget_name("canvas-comments-toggle");
    let more = ui::button(&ui::icon("dots"), "bare", "More", || {});
    let a = app.clone();
    more.connect_clicked(move |button| more_menu(&a, button));
    let inside = ui::hbox(6);
    inside.append(&ui::icon("hand-off"));
    inside.append(&ui::lbl("Hand off", ""));
    let a = app.clone();
    let hand = ui::button(&inside, "pill primary", "Hand off this page (Ctrl Shift H)", move || {
        handoff::selection(&a).inspect(|id| handoff::show_for(&a, id, None, None));
    });
    hand.set_widget_name("handoff-button");
    hand.set_margin_start(6);
    let bar = ui::hbox(4);
    bar.add_css_class("ob-page-head");
    bar.append(&page);
    bar.append(&id);
    bar.append(&ui::spacer());
    for widget in [&undo, &redo, &comments, &more, &hand] {
        bar.append(widget);
    }

    // The tools, over the sheet.
    let row = ui::hbox(2);
    row.add_css_class("ob-float");
    row.set_widget_name("canvas-tools");
    let mut tools = Vec::new();
    for (tool, icon, tip, _, _) in TOOLS {
        let own = Rc::downgrade(&sheet);
        let button = ui::button(&ui::icon(icon), "tool", tip, move || {
            own.upgrade().inspect(|own| own.pick_tool(tool, false));
        });
        let own = Rc::downgrade(&sheet);
        ui::on_double_click(&button, move || {
            own.upgrade().inspect(|own| own.pick_tool(tool, true));
        });
        row.append(&button);
        tools.push((tool, button));
    }
    let a = app.clone();
    row.append(&ui::button(&ui::icon("image"), "tool", "Image (I)", move || pick_image(&a)));
    row.append(&gtk::Separator::new(gtk::Orientation::Vertical));
    let inside = ui::hbox(6);
    inside.append(&ui::icon("plus"));
    inside.append(&ui::lbl("Add", ""));
    let add = ui::button(&inside, "tool", "Add a prototype, a diagram, or a note", || {});
    let a = app.clone();
    add.connect_clicked(move |button| add_menu(&a, button));
    add.set_widget_name("design-add");
    row.append(&add);
    let place = |widget: &gtk::Widget, across: gtk::Align, bottom: i32| {
        widget.set_halign(across);
        widget.set_valign(gtk::Align::End);
        widget.set_margin_bottom(bottom);
        sheet.root.add_overlay(widget);
    };
    place(row.upcast_ref(), gtk::Align::Center, 20);
    let tip = ui::lbl("", "float");
    tip.add_css_class("ob-tool-tip");
    tip.set_visible(false);
    tip.set_can_target(false);
    place(tip.upcast_ref(), gtk::Align::Center, 74);

    let zooms = ui::hbox(0);
    zooms.add_css_class("ob-float");
    zooms.append(&ui::button(&ui::icon("minus"), "tool", "Zoom out (-)", on(|own| own.zoom(1.0 / Place::STEP))));
    let zoom = ui::lbl("100%", "small dim");
    zoom.set_width_chars(5);
    zoom.set_xalign(0.5);
    let level = ui::button(&zoom, "tool", "Zoom level", || {});
    let (a, own) = (app.clone(), Rc::downgrade(&sheet));
    level.connect_clicked(move |button| {
        let to = |scale: f64| {
            let own = own.clone();
            move || {
                own.upgrade().inspect(|own| own.zoom(scale / own.scale()));
            }
        };
        let fits = own.clone();
        let mut lines = vec![
            pick(None, "Fit", false, move || {
                fits.upgrade().inspect(|own| own.fit());
            }),
            None,
        ];
        lines.extend(
            [(0.5, "50%"), (1.0, "100%"), (2.0, "200%")].map(|(scale, name)| pick(None, name, false, to(scale))),
        );
        show_menu(&a, button, 0, -4, gtk::PositionType::Top, lines);
    });
    zooms.append(&level);
    zooms.append(&ui::button(&ui::icon("plus"), "tool", "Zoom in (+)", on(|own| own.zoom(Place::STEP))));
    zooms.set_margin_end(20);
    place(zooms.upcast_ref(), gtk::Align::End, 20);

    let empty = empty_page(app);
    sheet.root.add_overlay(&empty);

    // The comments.
    let side = ui::vbox(8);
    side.add_css_class("ob-design-side");
    side.set_size_request(300, -1);
    side.set_hexpand(false);
    let head = ui::hbox(8);
    let title = ui::lbl("Comments", "title");
    title.set_hexpand(true);
    head.append(&title);
    let a = app.clone();
    head.append(&ui::button(&ui::icon("close"), "bare", "Close comments", move || toggle_comments(&a)));
    side.append(&head);
    let field = gtk::TextView::new();
    field.add_css_class("ob-notes");
    field.add_css_class("ob-comment");
    field.set_wrap_mode(gtk::WrapMode::WordChar);
    field.set_accepts_tab(false);
    field.set_widget_name("canvas-comment-text");
    field.update_property(&[gtk::accessible::Property::Label("Comment")]);
    let hint = layer::cut("", "faint");
    hint.set_halign(gtk::Align::Start);
    hint.set_valign(gtk::Align::Start);
    hint.set_margin_start(11);
    hint.set_margin_top(9);
    hint.set_can_target(false);
    let over = gtk::Overlay::new();
    over.set_child(Some(&field));
    over.add_overlay(&hint);
    let shown = hint.clone();
    field.buffer().connect_changed(move |buffer| shown.set_visible(buffer.char_count() == 0));
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let a = app.clone();
    keys.connect_key_pressed(move |_, key, _, mods| {
        let enter = matches!(key, gdk::Key::Return | gdk::Key::KP_Enter);
        if !enter || mods.contains(gdk::ModifierType::SHIFT_MASK) {
            return glib::Propagation::Proceed;
        }
        add_comment(&a);
        glib::Propagation::Stop
    });
    field.add_controller(keys);
    side.append(&over);
    let a = app.clone();
    let add = ui::text_button("Add comment", "pill", move || add_comment(&a));
    add.set_hexpand(true);
    side.append(&add);
    let list = ui::vbox(2);
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vexpand(true)
        .margin_top(8)
        .child(&list)
        .build();
    side.append(&scroller);
    let shown = app.designs.borrow().comments_open;
    side.set_visible(shown);
    if shown {
        comments.add_css_class("ob-on");
    }

    let body = ui::hbox(0);
    body.append(&sheet.root);
    body.append(&side);
    body.set_vexpand(true);
    let whole = ui::vbox(0);
    whole.append(&bar);
    whole.append(&body);
    let design = Rc::new(Design {
        sheet,
        page,
        count,
        name,
        id,
        undo,
        redo,
        of_page: [comments.clone().upcast(), more.upcast(), hand.upcast()],
        comments,
        open_comments,
        tools,
        tip,
        zoom,
        empty,
        side,
        list,
        field,
        hint,
        drop: RefCell::default(),
        waits: Cell::default(),
        turn: Cell::default(),
        own: OnceCell::new(),
    });
    let _ = design.own.set(Rc::downgrade(&design));
    design.tools[0].1.add_css_class("ob-on");
    (whole.upcast(), design)
}

fn empty_page(app: &A) -> gtk::Box {
    let body = ui::vbox(14);
    body.set_halign(gtk::Align::Center);
    body.set_valign(gtk::Align::Center);
    body.set_margin_bottom(70);
    let line = ui::lbl("Draw, or let your AI add a design here", "title");
    line.set_halign(gtk::Align::Center);
    body.append(&line);
    let row = ui::hbox(8);
    row.set_halign(gtk::Align::Center);
    let button = |icon: &'static str, text: &str, class: &str, run: Box<dyn Fn()>| {
        let inside = ui::hbox(6);
        inside.append(&ui::icon(icon));
        inside.append(&ui::lbl(text, ""));
        row.append(&ui::button(&inside, class, "", run));
    };
    let a = app.clone();
    button("prototypes", "Prototype", "pill primary", Box::new(move || add_prototype(&a)));
    let a = app.clone();
    button("canvas", "Flow diagram", "pill", Box::new(move || add_diagram(&a, "New flow")));
    let a = app.clone();
    button("table", "ER diagram", "pill", Box::new(move || add_diagram(&a, "New ER diagram")));
    let a = app.clone();
    button("copy", "Copy instructions", "bare", Box::new(move || copy_request(&a, false, "Instructions copied")));
    body.append(&row);
    body.set_visible(false);
    body
}

pub fn copy(app: &A, text: &str, says: &str) {
    app.win.clipboard().set_text(text);
    toasts::show(app, says, None);
}

fn copy_request(app: &A, prototype: bool, says: &str) {
    let Some(project) = app.project() else { return };
    let page = app.designs.borrow().editor.page.clone();
    copy(app, &canvas::request(prototype, &project.name, &project.key, page.as_deref()), says);
}

// The menus of pages

/// The project's pages: a click opens one, a double click or F2 renames it, a drag puts it in another place, a
/// right-click has the rest.
fn page_menu(app: &A) {
    let Some(design) = design(app) else { return };
    let pop = ui::popover("ob-pop");
    let list = ui::vbox(0);
    list.set_size_request(268, -1);
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .propagate_natural_height(true)
        .max_content_height(440)
        .child(&list)
        .build();
    pop.set_child(Some(&scroller));
    fill_page_menu(app, &pop, &list, None);
    ui::show_at(app, &pop, &design.page, 0, design.page.height() + 4, gtk::PositionType::Bottom);
}

fn fill_page_menu(app: &A, pop: &gtk::Popover, list: &gtk::Box, renaming: Option<&str>) {
    app.let_go(list);
    ui::clear(list);
    let pid = app.st.borrow().pid.clone();
    let pages = rules::pages(&app.store, &pid);
    let open = app.designs.borrow().editor.page.clone();
    // Draws the list again after what it was asked to do.
    let again = {
        let (a, pop, list) = (app.clone(), pop.downgrade(), list.downgrade());
        Rc::new(move |renaming: Option<&str>| {
            a.refresh();
            if let Some((pop, list)) = pop.upgrade().zip(list.upgrade()) {
                fill_page_menu(&a, &pop, &list, renaming);
            }
        })
    };
    let closes = {
        let pop = pop.downgrade();
        move || pop.upgrade().iter().for_each(ui::shut)
    };
    let mut first: Option<gtk::Widget> = None;
    for (index, page) in pages.iter().enumerate() {
        if renaming == Some(&page.id) {
            let field = gtk::Entry::new();
            field.set_text(&page.name);
            let (a, again, page) = (app.clone(), again.clone(), page.clone());
            let done = Rc::new(Cell::new(false));
            let end = Rc::new(move |save: bool, name: String| {
                if done.replace(true) {
                    return;
                }
                if save && !name.trim().is_empty() && name.trim() != page.name {
                    ask(&a, "update_canvas", json!({ "canvas": page.id, "name": name.trim() }));
                }
                let again = again.clone();
                glib::idle_add_local_once(move || again(None));
            });
            let saves = end.clone();
            field.connect_activate(move |field| saves(true, field.text().into()));
            let keys = gtk::EventControllerKey::new();
            keys.set_propagation_phase(gtk::PropagationPhase::Capture);
            keys.connect_key_pressed(move |_, key, _, _| {
                if key == gdk::Key::Escape {
                    end(false, String::new());
                }
                if key == gdk::Key::Escape { glib::Propagation::Stop } else { glib::Propagation::Proceed }
            });
            field.add_controller(keys);
            list.append(&field);
            first = Some(field.upcast());
            continue;
        }
        let chosen = open.as_ref() == Some(&page.id);
        let inside = page_row(page, chosen);
        let (a, id, closes) = (app.clone(), page.id.clone(), closes.clone());
        let row = ui::button(&inside, "bare menu-item", "", || {});
        // A moment later, so that a double click can still rename.
        let twice = Rc::new(Cell::new(false));
        let renames = twice.clone();
        row.connect_clicked(move |_| {
            open_page(&a, &id, None);
            let (closes, renames) = (closes.clone(), renames.clone());
            glib::timeout_add_local_once(std::time::Duration::from_millis(300), move || {
                if !renames.get() {
                    closes();
                }
            });
        });
        let (next, id) = (again.clone(), page.id.clone());
        ui::on_double_click(&row, move || {
            twice.set(true);
            next(Some(&id));
        });
        let keys = gtk::EventControllerKey::new();
        let (next, a, id) = (again.clone(), app.clone(), page.id.clone());
        keys.connect_key_pressed(move |_, key, _, mods| {
            let alt = mods.contains(gdk::ModifierType::ALT_MASK);
            match key {
                gdk::Key::F2 => next(Some(&id)),
                gdk::Key::Up | gdk::Key::Down if alt => {
                    let to = if key == gdk::Key::Up { index.saturating_sub(1) } else { index + 1 };
                    ask(&a, "move_canvas", json!({ "canvas": id, "index": to }));
                    next(None);
                }
                _ => return glib::Propagation::Proceed,
            }
            glib::Propagation::Stop
        });
        row.add_controller(keys);
        let (a, page_, next, holder) = (app.clone(), page.clone(), again.clone(), list.clone());
        let (own, last, closes) = (row.downgrade(), pages.len() - 1, {
            let pop = pop.downgrade();
            move || pop.upgrade().iter().for_each(ui::shut)
        });
        ui::on_right_click(&row, move |x, y| {
            let Some(row) = own.upgrade() else { return };
            let from = row.compute_point(&holder, &gtk::graphene::Point::new(x as f32, y as f32));
            let (x, y) = from.map_or((x, y), |p| (f64::from(p.x()), f64::from(p.y())));
            let items = page_items(&a, &page_, index, last, next.clone(), closes.clone());
            ui::context_menu(&holder, x, y, items);
        });
        // Dragged to another place.
        let source = gtk::DragSource::new();
        source.set_actions(gdk::DragAction::MOVE);
        source.set_content(Some(&gdk::ContentProvider::for_value(&format!("page:{}", page.id).to_value())));
        row.add_controller(source);
        let target = gtk::DropTarget::new(glib::Type::STRING, gdk::DragAction::MOVE);
        let (a, next) = (app.clone(), again.clone());
        target.connect_drop(move |_, value, _, _| {
            let text = value.get::<String>().unwrap_or_default();
            let Some(id) = text.strip_prefix("page:") else { return false };
            ask(&a, "move_canvas", json!({ "canvas": id, "index": index }));
            let next = next.clone();
            glib::idle_add_local_once(move || next(None));
            true
        });
        row.add_controller(target);
        if chosen {
            first = Some(row.clone().upcast());
        }
        list.append(&row);
    }
    if !pages.is_empty() {
        let rule = gtk::Separator::new(gtk::Orientation::Horizontal);
        rule.add_css_class("ob-menu-rule");
        list.append(&rule);
    }
    let mut row = |icon: &'static str, text: &str, run: Box<dyn Fn()>| {
        let inside = ui::hbox(9);
        inside.append(&ui::icon(icon));
        inside.append(&ui::lbl(text, ""));
        let closes = closes.clone();
        let button = ui::button(&inside, "bare menu-item", "", move || {
            closes();
            run();
        });
        list.append(&button);
        first.get_or_insert(button.upcast());
    };
    let a = app.clone();
    row("plus", "New page", Box::new(move || new_page(&a)));
    let a = app.clone();
    row("archive", "Archived pages", Box::new(move || a.go(View::Archived)));
    if let Some(first) = first {
        glib::idle_add_local_once(move || {
            first.grab_focus();
        });
    }
}

fn page_row(page: &Info, chosen: bool) -> gtk::Box {
    let row = ui::hbox(9);
    let name = layer::cut(&page.name, "");
    name.set_hexpand(true);
    row.append(&name);
    row.append(&ui::lbl(&page.count.to_string(), "faint small"));
    let tick = ui::icon("check");
    tick.set_opacity(f64::from(u8::from(chosen)));
    row.append(&tick);
    row.set_tooltip_text(Some(&page.counts()));
    row
}

fn page_items(
    app: &A,
    page: &Info,
    index: usize,
    last: usize,
    again: Again,
    closes: impl Fn() + 'static,
) -> Vec<ui::Item> {
    let id = || page.id.clone();
    let (next, own) = (again.clone(), id());
    let mut items = vec![ui::item("Rename", move || next(Some(&own)))];
    let (a, next, own) = (app.clone(), again.clone(), id());
    items.push(ui::item("Duplicate", move || {
        ask(&a, "duplicate_canvas", json!({ "canvas": own }));
        next(None);
    }));
    let (a, own) = (app.clone(), id());
    items.push(ui::item("Hand off", move || {
        closes();
        handoff::show_for(&a, &own, None, None);
    }));
    for (name, to, can) in [("Move up", index.wrapping_sub(1), index > 0), ("Move down", index + 1, index < last)] {
        if can {
            let (a, next, own) = (app.clone(), again.clone(), id());
            items.push(ui::item(name, move || {
                ask(&a, "move_canvas", json!({ "canvas": own, "index": to }));
                next(None);
            }));
        }
    }
    let (a, page) = (app.clone(), page.clone());
    items.push(ui::item("Archive", move || {
        archive(&a, &page.id, &page.name);
        again(None);
    }));
    items
}

pub fn new_page(app: &A) {
    let pid = app.st.borrow().pid.clone();
    match rules::new_page(&app.store, &pid) {
        Ok(page) => open_page(app, &page, None),
        Err(why) => app.error(&why),
    }
}

fn archive(app: &A, page: &str, name: &str) {
    if ask(app, "archive_canvas", json!({ "canvas": page })).is_none() {
        return;
    }
    app.refresh();
    let (a, page) = (app.clone(), page.to_string());
    let undo = move || {
        ask(&a, "restore_canvas", json!({ "canvas": page }));
        open_page(&a, &page, None);
    };
    toasts::show(app, &format!("{name} is archived"), Some(Box::new(undo)));
}

/// The three dots: what there is to do with the whole page.
fn more_menu(app: &A, button: &gtk::Button) {
    let (page, name, has) = {
        let designs = app.designs.borrow();
        let board = &designs.editor.board;
        (board.id.clone(), board.name.clone(), !board.nodes.is_empty())
    };
    let mut lines = Vec::new();
    if has {
        let a = app.clone();
        lines.push(act("copy", "Copy as Mermaid", move || copy_mermaid(&a, "")));
        let a = app.clone();
        lines.push(act("image", "Save as a picture", move || save_picture(&a)));
    }
    let pinned = app.st.borrow().pinned_designs.contains(&page);
    let (a, own) = (app.clone(), page.clone());
    lines.push(act("pin", if pinned { "Unpin from sidebar" } else { "Pin to sidebar" }, move || pin(&a, &own)));
    let (a, own, at) = (app.clone(), page.clone(), button.clone());
    lines.push(act("link", "Link to a task", move || link_page(&a, &own, &at)));
    lines.push(None);
    let a = app.clone();
    lines.push(act("archive", "Archive", move || archive(&a, &page, &name)));
    under(app, button, lines);
}

/// Pins a page or a prototype to the sidebar, or takes the pin away.
pub fn pin(app: &A, id: &str) {
    {
        let mut s = app.st.borrow_mut();
        match s.pinned_designs.iter().position(|one| one == id) {
            Some(at) => drop(s.pinned_designs.remove(at)),
            None => s.pinned_designs.push(id.to_string()),
        }
    }
    app.save_settings();
    app.refresh();
}

/// The project's open tasks, the finished ones last, as lines to choose from.
pub fn task_rows(app: &A, on: impl Fn(&str) -> bool, run: impl Fn(&str) + 'static) -> Vec<picks::Row> {
    let s = app.st.borrow();
    let mut tasks: Vec<_> = s.tasks.iter().collect();
    tasks.sort_by_key(|task| task.status == TaskStatus::Done);
    let run = Rc::new(run);
    let row = |task: &tavlane_core::TaskItem| {
        let lane = s.lanes.iter().find(|lane| lane.id == task.lane_id);
        let ring = lane.map_or(Glyph::Status(task.status, false), |lane| ui::lane_ring(&s.lanes, lane));
        let (run, id) = (run.clone(), task.id.clone());
        let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
        let mut row = picks::Row::new(ring, &task.title, &format!("{key}-{}", task.number), move || run(&id));
        row.on = on(&task.id);
        row
    };
    tasks.into_iter().map(row).collect()
}

/// Picks the task this page belongs to: the page is then among the task's links.
fn link_page(app: &A, page: &str, at: &gtk::Button) {
    let linked = app.store.item_links(None).unwrap_or_default();
    let has =
        |task: &str| linked.iter().any(|link| link.source_item == task && link.target_ref.as_deref() == Some(page));
    let (a, page_) = (app.clone(), page.to_string());
    let rows = task_rows(app, has, move |task| {
        let says = format!("Linked to {}", board::name(&a, task));
        links::add(&a, task, LinkKind::Evidence, None, Some(page_.clone()), &says);
    });
    let a = app.clone();
    picks::list(app, at, "Link to a task", None, rows, |_| None, Rc::new(move || focus(&a)));
}

fn focus(app: &A) {
    if let Some(sheet) = sheet(app) {
        sheet.focus();
    }
}

fn copy_mermaid(app: &A, group: &str) {
    let page = app.designs.borrow().editor.board.id.clone();
    let Some(text) = ask(app, "canvas_mermaid", json!({ "canvas": page, "group": group })) else { return };
    let text = text.as_str().unwrap_or("");
    // One Mermaid text is a flowchart or an ER diagram: a page with both goes out as its flowchart.
    let tables = app.designs.borrow().editor.board.nodes.iter().any(|node| node.kind == "table");
    let without = group.is_empty() && tables && !text.starts_with("erDiagram");
    copy(app, text, if without { "Mermaid text copied, without the tables" } else { "Mermaid text copied" });
}

fn save_picture(app: &A) {
    let Some(picture) = sheet(app).and_then(|sheet| sheet.picture()) else { return };
    let name: String = {
        let designs = app.designs.borrow();
        designs.editor.board.name.chars().map(|c| if c == '/' || c.is_control() { '-' } else { c }).collect()
    };
    let folder = glib::user_special_dir(glib::UserDirectory::Pictures).unwrap_or(glib::home_dir());
    let free =
        |count: usize| folder.join(if count == 1 { format!("{name}.png") } else { format!("{name} {count}.png") });
    let Some(path) = (1..1000).map(free).find(|path| !path.exists()) else { return };
    let app = app.clone();
    glib::spawn_future_local(async move {
        let to = path.clone();
        let _ = std::fs::create_dir_all(&folder);
        match gio::spawn_blocking(move || picture.save_to_png(to).map_err(|why| why.to_string())).await {
            Ok(Ok(())) => {
                let a = app.clone();
                let file = gio::File::for_path(&path);
                let open: Box<dyn Fn()> = Box::new(move || {
                    let launcher = gtk::FileLauncher::new(Some(&file));
                    launcher.open_containing_folder(Some(&a.win), gio::Cancellable::NONE, |_| {});
                });
                toasts::offer(&app, "Picture saved in Pictures", Some(("Show", open)));
            }
            Ok(Err(why)) => app.error(&why),
            Err(_) => app.error("The picture could not be saved."),
        }
    });
}

// To another page

/// Sends what is chosen to another page, with a message that takes it back or goes there.
pub fn move_to(app: &A, page: &str) {
    let Some(sheet) = sheet(app) else { return };
    let store = app.store.clone();
    let nodes = sheet.see(|e| e.chosen.clone());
    let Some(moved) = sheet.edit(|e| e.move_to(&store, page, nodes)) else { return };
    let name = app.st.borrow().pages.iter().find(|one| one.id == page).map_or(page.to_string(), |one| one.name.clone());
    app.refresh();
    let (a, own): (A, Moved) = (app.clone(), moved.clone());
    let undo: Box<dyn Fn()> = Box::new(move || {
        let store = a.store.clone();
        a.designs.borrow_mut().editor.take_back(&store, &own);
        a.refresh();
    });
    let a = app.clone();
    let show: Box<dyn Fn()> = Box::new(move || open_page(&a, &moved.page, Some(moved.nodes.clone())));
    toasts::offer(app, &format!("Moved to {name}"), [("Undo", undo), ("Show", show)]);
}

/// Follows a drag over the page button: after a moment the pages show under it, as rows to let go on. They
/// are drawn on the page and not in a popover, which would take the pointer from the drag.
pub fn over_pages(app: &A, p: Point) {
    let Some(design) = design(app) else { return };
    let area = &design.sheet.area;
    let Some(says) = design.sheet.carried() else { return };
    let holds = |widget: &gtk::Widget, more: f64| {
        widget.compute_bounds(area).is_some_and(|b| {
            let (x, y) = (f64::from(b.x()), f64::from(b.y()));
            p.x >= x - more
                && p.x <= x + f64::from(b.width()) + more
                && p.y >= y - more
                && p.y <= y + f64::from(b.height()) + more
        })
    };
    let button = holds(design.page.upcast_ref(), 0.0);
    let mut open = design.drop.borrow_mut();
    let Some(menu) = open.as_mut() else {
        let waited = design.waits.replace(button.then_some(p)).is_some();
        if button && !waited {
            let (own, turn) = (design.own.get().cloned().unwrap_or_default(), design.turn.get() + 1);
            design.turn.set(turn);
            let a = app.clone();
            glib::timeout_add_local_once(diagram::WAITS, move || {
                let Some(design) = own.upgrade().filter(|own| own.turn.get() == turn) else { return };
                if let Some(p) = design.waits.get() {
                    open_drop_menu(&a, &design, &says);
                    over_pages(&a, p);
                }
            });
        }
        return;
    };
    // Back over the page the frame is a frame again.
    if !button && p.y > 0.0 && !holds(menu.menu.upcast_ref(), 24.0) {
        drop(open);
        end_over_pages(app);
        return;
    }
    let here = app.designs.borrow().editor.page.clone();
    menu.over = None;
    for (row, page) in &menu.rows {
        if here.as_ref() != Some(page) && holds(row.upcast_ref(), 0.0) {
            row.add_css_class("ob-over-row");
            menu.over = Some(page.clone());
        } else {
            row.remove_css_class("ob-over-row");
        }
    }
    menu.chip.set_margin_start((p.x + 12.0).max(0.0) as i32);
    menu.chip.set_margin_top((p.y + 12.0).max(0.0) as i32);
}

fn open_drop_menu(app: &A, design: &Design, says: &str) {
    let menu = ui::vbox(0);
    menu.add_css_class("ob-float");
    menu.set_size_request(280, -1);
    let here = app.designs.borrow().editor.page.clone();
    let mut rows = Vec::new();
    for page in &app.st.borrow().pages {
        let row = page_row(page, here.as_ref() == Some(&page.id));
        row.add_css_class("ob-drop-row");
        menu.append(&row);
        rows.push((row, page.id.clone()));
    }
    let chip = ui::lbl(says, "float");
    chip.add_css_class("ob-tool-tip");
    for widget in [menu.upcast_ref::<gtk::Widget>(), chip.upcast_ref()] {
        widget.set_halign(gtk::Align::Start);
        widget.set_valign(gtk::Align::Start);
        widget.set_can_target(false);
        design.sheet.root.add_overlay(widget);
    }
    menu.set_margin_start(10);
    menu.set_margin_top(4);
    design.sheet.fade_held(true);
    design.drop.replace(Some(DropMenu { menu, chip, rows, over: None }));
}

/// Takes the pages away again. Some when they showed, with the page the pointer was on.
pub fn end_over_pages(app: &A) -> Option<Option<String>> {
    let design = design(app)?;
    design.waits.set(None);
    design.turn.set(design.turn.get() + 1);
    let menu = design.drop.take()?;
    design.sheet.root.remove_overlay(&menu.menu);
    design.sheet.root.remove_overlay(&menu.chip);
    design.sheet.fade_held(false);
    Some(menu.over)
}

// What is chosen

/// The bar beside what is chosen: a frame's, an arrow's, or that of shapes.
pub fn choice_bar(app: &A) -> gtk::Box {
    let row = ui::hbox(0);
    let Some(sheet) = sheet(app) else { return row };
    let (nodes, arrow) = sheet.see(|e| (e.selected(), e.arrow().cloned()));
    let add = |icon: &'static str, tip: &str, run: Press| {
        let button = ui::button(&ui::icon(icon), "tool", tip, || {});
        let a = app.clone();
        button.connect_clicked(move |button| run(&a, button));
        row.append(&button);
    };
    let edit =
        |icon: &'static str, tip: &str, run: fn(&mut Editor, &std::sync::Arc<tavlane_core::ProjectStore>) -> bool| {
            add(icon, tip, Rc::new(move |a, _| edited(a, run)));
        };
    if let [frame] = nodes.as_slice()
        && frame.is_frame()
    {
        let prototype = frame.kind == "prototype";
        let inside = ui::hbox(6);
        inside.append(&ui::icon(if prototype { "play" } else { "compose" }));
        inside.append(&ui::lbl(if prototype { "Open" } else { "Edit" }, ""));
        let (a, node) = (app.clone(), frame.clone());
        row.append(&ui::button(&inside, "tool", "Enter", move || open_node(&a, &node)));
        add("comment", "Comment", Rc::new(|a, _| comment_here(a, None)));
        edit("copy", "Duplicate (Ctrl D)", Editor::duplicate);
        let node = frame.clone();
        add("hand-off", "Hand off", Rc::new(move |a, button| hand_off(a, &node, Some(button.upcast_ref()))));
        edit("trash", if prototype { "Remove from page (Del)" } else { "Delete (Del)" }, Editor::delete);
        return row;
    }
    // Five colors, the chosen one ringed: what it changes is a shape's edge, an arrow's line, a note's paper.
    if arrow.is_some() || nodes.iter().all(|node| !matches!(node.kind.as_str(), "prototype" | "image")) {
        let now = match &arrow {
            Some(arrow) => Some(arrow.color.clone()),
            None => nodes.first().map(|n| n.color.clone()).filter(|c| nodes.iter().all(|node| node.color == *c)),
        };
        for (name, title) in
            [("", "Grey"), ("blue", "Blue"), ("teal", "Teal"), ("orange", "Orange"), ("purple", "Violet")]
        {
            let ink = if name.is_empty() { ui::color("strong") } else { ui::label_color(name) };
            let dot = ui::glyph(Glyph::Dot(ink), 22);
            let current = now.as_deref() == Some(name);
            let a = app.clone();
            let class = if current { "tool swatch on" } else { "tool swatch" };
            row.append(&ui::button(&dot, class, title, move || {
                edited(&a, move |e, store| e.set_color(store, name));
            }));
        }
        row.append(&gtk::Separator::new(gtk::Orientation::Vertical));
    }
    if let Some(arrow) = arrow {
        let steps = sheet.see(|e| e.board.ends(&arrow).is_some_and(|(a, b)| !a.is_frame() && !b.is_frame()));
        if steps {
            let id = arrow.id.clone();
            add(
                "plus",
                "Add a step here",
                Rc::new(move |a, _| {
                    if let Some(sheet) = crate::design::sheet(a) {
                        sheet.insert(&id);
                    }
                }),
            );
        }
        let line = arrow.line.clone();
        add(
            "return",
            "Line",
            Rc::new(move |a, button| {
                let kind = |name: &str, to: &'static str| {
                    let a = a.clone();
                    pick(None, name, line == to, move || {
                        edited(&a, |e, store| {
                            e.set_edge(store, "Line", |edge| canvas::Edge { line: to.into(), ..edge.clone() })
                        });
                    })
                };
                under(a, button, vec![kind("Corners", "elbow"), kind("Curve", "")]);
            }),
        );
        let id = arrow.id.clone();
        add(
            "text-tool",
            "Label (Enter)",
            Rc::new(move |a, _| {
                if let Some(sheet) = crate::design::sheet(a) {
                    sheet.begin_label(&id);
                }
            }),
        );
        let or = |end: &str, other: &str| if end.is_empty() { other.to_string() } else { end.to_string() };
        let now = (or(&arrow.from_end, "none"), or(&arrow.to_end, "arrow"));
        add(
            "arrow",
            "Ends",
            Rc::new(move |a, button| {
                let kinds = [
                    ("Arrow", "none", "arrow"),
                    ("Arrow at both ends", "arrow", "arrow"),
                    ("Line", "none", "none"),
                    ("One to one", "one", "one"),
                    ("One to many", "one", "many"),
                    ("Many to one", "many", "one"),
                    ("Many to many", "many", "many"),
                ];
                let lines = kinds.map(|(name, from, to)| {
                    let a = a.clone();
                    pick(None, name, now.0 == from && now.1 == to, move || {
                        let change = |edge: &canvas::Edge| canvas::Edge {
                            from_end: if from == "none" { String::new() } else { from.into() },
                            to_end: if to == "arrow" { String::new() } else { to.into() },
                            ..edge.clone()
                        };
                        edited(&a, |e, store| e.set_edge(store, "Ends", change));
                    })
                });
                under(a, button, lines.into());
            }),
        );
        edit("trash", "Delete (Del)", Editor::delete);
        return row;
    }
    let several = nodes.len() > 1;
    if let Some(node) = nodes.first().filter(|node| !several && rules::text_of(node).is_some()) {
        let id = node.id.clone();
        add(
            "compose",
            "Change the text (Enter)",
            Rc::new(move |a, _| {
                if let Some(sheet) = crate::design::sheet(a) {
                    sheet.begin_text(&id, None);
                }
            }),
        );
    }
    let shapes: Vec<String> = nodes
        .iter()
        .filter(|node| matches!(node.kind.as_str(), "shape" | "text"))
        .map(|node| rules::shape_of(node).to_string())
        .collect();
    if !shapes.is_empty() {
        add(
            "diamond",
            "Kind of shape",
            Rc::new(move |a, button| {
                let kinds = [
                    ("rectangle", "Step", "rectangle"),
                    ("diamond", "Choice", "diamond"),
                    ("pill", "Start or end", "rounded"),
                    ("circle", "Circle", "ellipse"),
                    ("text-tool", "Text", "text"),
                ];
                let lines = kinds.map(|(icon, name, shape)| {
                    let a = a.clone();
                    pick(Some(icon), name, shapes.iter().all(|one| one == shape), move || {
                        edited(&a, |e, store| e.set_shape(store, shape));
                    })
                });
                under(a, button, lines.into());
            }),
        );
    }
    if let Some(node) = nodes.first().filter(|n| !several && matches!(n.kind.as_str(), "shape" | "text" | "task")) {
        let node = node.clone();
        let tip = if node.kind == "task" { "Show another task" } else { "Link to a task" };
        add("link", tip, Rc::new(move |a, button| link_task(a, &node, button)));
    }
    if several {
        add(
            "columns",
            "Align",
            Rc::new(|a, button| {
                let lines = ["Left", "Center", "Right", "Top", "Middle", "Bottom"].map(|name| {
                    let a = a.clone();
                    pick(None, name, false, move || {
                        edited(&a, |e, store| e.align(store, &name.to_lowercase()));
                    })
                });
                under(a, button, lines.into());
            }),
        );
        if nodes.iter().all(|node| !node.is_frame()) {
            edit("frame", "Group (Ctrl G)", Editor::group);
        }
    }
    edit("copy", "Duplicate (Ctrl D)", Editor::duplicate);
    edit("trash", "Delete (Del)", Editor::delete);
    row
}

/// Runs an edit from a button or a menu, and gives the keyboard back to the sheet.
fn edited(app: &A, run: impl FnOnce(&mut Editor, &std::sync::Arc<tavlane_core::ProjectStore>) -> bool) {
    let Some(sheet) = sheet(app) else { return };
    let store = app.store.clone();
    // First: what is pressed goes with the bar that is built again.
    sheet.focus();
    sheet.edit(|e| run(e, &store));
}

fn open_node(app: &A, node: &Node) {
    if let Some(sheet) = sheet(app) {
        sheet.focus();
        sheet.open(node);
    }
}

/// Picks the task a shape stands for: the shape then shows it as it is now.
fn link_task(app: &A, node: &Node, at: &gtk::Button) {
    let (a, id) = (app.clone(), node.id.clone());
    let own = node.task_id.clone();
    let rows = task_rows(
        app,
        |task| task == own,
        move |task| {
            let name = board::name(&a, task);
            edited(&a, |e, store| e.link_task(store, &id, &name));
        },
    );
    let a = app.clone();
    picks::list(app, at, "Link to a task", None, rows, |_| None, Rc::new(move || focus(&a)));
}

fn hand_off(app: &A, node: &Node, at: Option<&gtk::Widget>) {
    if node.kind == "prototype" {
        return handoff::show_for(app, &node.prototype, None, at);
    }
    let page = app.designs.borrow().editor.board.id.clone();
    handoff::show_for(app, &page, Some(node.id.clone()), at);
}

/// The menu of what is under the pointer, or of what is chosen when a key asked for it.
pub fn menu(app: &A, p: Option<Point>) {
    let Some(sheet) = sheet(app) else { return };
    let spot = p.map(|p| sheet.choose_at(p));
    let (one, any, has) = sheet.see(|e| (e.only().cloned(), !e.chosen.is_empty(), e.page.is_some()));
    let mut lines: Vec<Option<Do>> = Vec::new();
    let edit =
        |icon: &'static str, text: &str, run: fn(&mut Editor, &std::sync::Arc<tavlane_core::ProjectStore>) -> bool| {
            let a = app.clone();
            act(icon, text, move || edited(&a, run))
        };
    if any {
        if let Some(node) = &one {
            let (icon, text) = match node.kind.as_str() {
                "prototype" | "task" => ("play", "Open"),
                "group" => ("compose", "Edit"),
                _ => ("compose", "Edit text"),
            };
            if node.kind != "image" {
                let (a, own) = (app.clone(), node.clone());
                lines.push(act(icon, text, move || open_node(&a, &own)));
            }
            if node.kind == "group" {
                let (own, id) = (sheet.clone(), node.id.clone());
                lines.push(act("text-tool", "Rename", move || own.begin_text(&id, None)));
            }
            let a = app.clone();
            lines.push(act("comment", "Comment", move || comment_here(&a, None)));
        }
        lines.push(edit("copy", "Duplicate", Editor::duplicate));
        if let Some(node) = one.clone().filter(Node::is_frame) {
            let a = app.clone();
            lines.push(act("hand-off", "Hand off", move || hand_off(&a, &node, None)));
        }
        if let Some(node) = one.clone().filter(|node| node.kind == "group") {
            let a = app.clone();
            lines.push(act("code", "Copy as Mermaid", move || copy_mermaid(&a, &node.id)));
        }
        // A shape inside a diagram belongs to it: what goes to another page is a frame, or a loose node.
        if sheet.level.borrow().is_empty() {
            let here = sheet.see(|e| e.page.clone());
            let others: Vec<Info> =
                app.st.borrow().pages.iter().filter(|page| Some(&page.id) != here.as_ref()).cloned().collect();
            if !others.is_empty() {
                let (a, own, at) = (app.clone(), sheet.clone(), p.unwrap_or(at(40.0, 40.0)));
                lines.push(act("canvas", "Move to page\u{2026}", move || {
                    let to = others.iter().map(|page| {
                        let (a, id) = (a.clone(), page.id.clone());
                        pick(None, &page.name, false, move || move_to(&a, &id))
                    });
                    show_menu(&a, &own.area, at.x as i32, at.y as i32, gtk::PositionType::Bottom, to.collect());
                }));
            }
            lines.push(edit("minus", "Cut", |e, _| e.cut()));
        }
        if sheet.see(|e| e.selected().iter().any(|node| node.kind == "group")) {
            lines.push(edit("frame", "Ungroup", Editor::ungroup));
        }
        lines.push(None);
        let prototype = one.is_some_and(|node| node.kind == "prototype");
        lines.push(edit("trash", if prototype { "Remove from page" } else { "Delete" }, Editor::delete));
    } else {
        let (a, own) = (app.clone(), spot);
        lines.push(act("copy", "Paste", move || paste(&a, own)));
        if has {
            let a = app.clone();
            lines.push(act("comment", "Comment here", move || comment_here(&a, spot)));
        }
        lines.push(None);
        let a = app.clone();
        lines.push(act("prototypes", "Add prototype", move || add_prototype(&a)));
        let own = sheet.clone();
        lines.push(act("maximize", "Fit", move || own.fit()));
    }
    let at = p.unwrap_or(at(f64::from(sheet.area.width()) / 2.0, f64::from(sheet.area.height()) / 2.0));
    show_menu(app, &sheet.area, at.x as i32, at.y as i32, gtk::PositionType::Bottom, lines);
}

// Adding

fn add_menu(app: &A, button: &gtk::Button) {
    let pop = ui::popover("ob-pop");
    let list = ui::vbox(0);
    list.set_size_request(288, -1);
    let rows: [Addable; 4] = [
        ("prototypes", "Prototype", "A working page made from HTML", add_prototype),
        ("canvas", "Flow diagram", "Steps, choices and arrows", |a| add_diagram(a, "New flow")),
        ("database", "ER diagram", "Tables, keys and how they relate", |a| add_diagram(a, "New ER diagram")),
        ("comment", "Note", "A thought next to the work", |a| {
            if let Some(sheet) = sheet(a) {
                sheet.level.borrow_mut().clear();
                sheet.add_new("text", "note", None, None);
            }
        }),
    ];
    for (icon, title, about, run) in rows {
        let row = ui::hbox(11);
        let tile = ui::hbox(0);
        tile.add_css_class("ob-add-tile");
        let glyph = ui::glyph(Glyph::Icon(icon), 18);
        glyph.set_halign(gtk::Align::Center);
        glyph.set_hexpand(true);
        tile.append(&glyph);
        tile.set_size_request(36, 36);
        tile.set_hexpand(false);
        row.append(&tile);
        let words = ui::vbox(0);
        words.set_valign(gtk::Align::Center);
        words.append(&ui::lbl(title, "strong"));
        words.append(&ui::lbl(about, "dim small"));
        row.append(&words);
        let (a, weak) = (app.clone(), pop.downgrade());
        list.append(&ui::button(&row, "bare add-row", "", move || {
            weak.upgrade().iter().for_each(ui::shut);
            run(&a);
        }));
    }
    pop.set_child(Some(&list));
    ui::show_at(app, &pop, button, 0, -8, gtk::PositionType::Top);
}

/// An empty diagram in the middle of the view, chosen, with its name ready to type.
fn add_diagram(app: &A, name: &str) {
    let Some(sheet) = sheet(app) else { return };
    sheet.level.borrow_mut().clear();
    let p = sheet.free_spot(480.0, 250.0);
    let store = app.store.clone();
    let Some(id) = sheet.edit(|e| e.add_at(&store, "group", name, p, None, "")) else { return };
    if name.contains("ER") {
        let page = app.designs.borrow().editor.board.id.clone();
        app.designs.borrow_mut().er.insert(format!("{page}/{id}"));
    }
    sheet.show_chosen();
    sheet.begin_text(&id, None);
}

/// Puts a prototype on the page as a frame, chosen and in view.
fn put_prototype(app: &A, prototype: &str, p: Option<Point>) {
    let Some(sheet) = sheet(app) else { return };
    sheet.level.borrow_mut().clear();
    let p = p.unwrap_or_else(|| sheet.free_spot(480.0, 300.0));
    let store = app.store.clone();
    if sheet.edit(|e| e.add_prototype(&store, prototype, p)).is_some() {
        sheet.show_chosen();
    }
}

/// Makes a prototype from a file or a folder, and puts it on the page. The core checks what it is given.
fn new_prototype(app: &A, name: &str, mut what: Value, p: Option<Point>) {
    let Some(project) = app.project() else { return };
    (what["project_id"], what["name"]) = (json!(project.id), json!(name));
    let answer = tavlane_core::ffi::call(&app.store, "create_prototype", &what);
    match answer["ok"]["number"].as_i64() {
        Some(number) => put_prototype(app, &format!("{}-P{number}", project.key), p),
        None => app.error(answer["error"]["message"].as_str().unwrap_or("This page can't be taken.")),
    }
}

/// A web page's own title, for the prototype made from it.
fn title_of(html: &str) -> String {
    let low = html.to_ascii_lowercase();
    let title = low.find("<title").and_then(|at| {
        let from = at + low[at..].find('>')? + 1;
        Some(html[from..from + low[from..].find("</title")?].trim().to_string())
    });
    title.filter(|title| (1..=200).contains(&title.chars().count())).unwrap_or("Pasted page".into())
}

pub fn pick_image(app: &A) {
    let a = app.clone();
    pictures::choose(app, move |path| take_files(&a, vec![PathBuf::from(path)], None));
}

/// Files dropped or pasted on the page: a folder or an HTML file is a prototype, a Mermaid file a diagram, a
/// picture an image. Anything else is named in one message.
pub fn take_files(app: &A, files: Vec<PathBuf>, mut p: Option<Point>) {
    let Some(sheet) = sheet(app) else { return };
    let mut refused = Vec::new();
    for path in files {
        let name = path.file_stem().unwrap_or_default().to_string_lossy().into_owned();
        let end = path.extension().unwrap_or_default().to_string_lossy().to_lowercase();
        let full = path.to_string_lossy().into_owned();
        match end.as_str() {
            _ if path.is_dir() => new_prototype(app, &name, json!({ "folder": full }), p),
            "html" | "htm" => {
                new_prototype(app, &name, json!({ "files": [{ "path": "index.html", "source": full }] }), p);
            }
            "mmd" | "mermaid" => match std::fs::read_to_string(&path) {
                Ok(text) => take_text(app, &text, p),
                Err(why) => app.error(&why.to_string()),
            },
            "png" | "jpg" | "jpeg" | "gif" | "webp" => {
                let spot = p.unwrap_or_else(|| sheet.free_spot(320.0, 200.0));
                let (store, level) = (app.store.clone(), sheet.level.borrow().clone());
                if sheet.edit(|e| e.add_image(&store, &full, spot, &level)).is_some() {
                    sheet.show_chosen();
                }
            }
            _ => refused.push(path.file_name().unwrap_or_default().to_string_lossy().into_owned()),
        }
        // The next one goes beside it.
        p = p.map(|p| at(p.x + 560.0, p.y));
    }
    if !refused.is_empty() {
        app.error(&format!(
            "{}: a page takes a folder or an HTML file, a Mermaid file (.mmd), and pictures.",
            refused.join(", ")
        ));
    }
}

fn take_text(app: &A, given: &str, p: Option<Point>) {
    let (Some(sheet), text) = (sheet(app), given.trim()) else { return };
    if text.is_empty() {
        return;
    }
    if rules::is_html(text) {
        let files = json!({ "files": [{ "path": "index.html", "text": text }] });
        return new_prototype(app, &title_of(text), files, p);
    }
    let store = app.store.clone();
    if rules::call(&store, "is_mermaid", json!({ "text": text })).is_ok_and(|is| is == json!(true)) {
        // Into the diagram that is open or chosen, while it is empty; else as a diagram of its own.
        let level = sheet.level.take();
        let into = sheet.see(|e| {
            let id = if level.is_empty() { e.only()?.id.clone() } else { level };
            let group = e.board.node(&id).filter(|node| node.kind == "group")?;
            (!e.board.nodes.iter().any(|node| node.group == group.id)).then_some(id)
        });
        sheet.edit(|e| e.add_mermaid(&store, text, into.as_deref()));
    } else {
        let (p, level) = (p.unwrap_or_else(|| sheet.free_spot(320.0, 160.0)), sheet.level.borrow().clone());
        sheet.edit(|e| e.add_text(&store, text, p, &level));
        if rules::is_unread_mermaid(text) {
            toasts::show(app, "This kind of Mermaid text is not supported yet. It is kept in a note.", None);
        }
    }
    sheet.show_chosen();
}

/// Ctrl+V: what was cut on another page comes here; files, a picture, a web page's HTML, and Mermaid text
/// become what they are; other text is a note.
pub fn paste(app: &A, p: Option<Point>) {
    let Some(sheet) = sheet(app) else { return };
    let (store, spot) = (app.store.clone(), p.unwrap_or_else(|| sheet.free_spot(480.0, 300.0)));
    if sheet.edit(|e| e.paste_cut(&store, spot)) {
        app.refresh();
        return sheet.show_chosen();
    }
    let clipboard = app.win.clipboard();
    let formats = clipboard.formats();
    let app = app.clone();
    glib::spawn_future_local(async move {
        if formats.contains_type(gdk::FileList::static_type()) {
            let files = clipboard.read_value_future(gdk::FileList::static_type(), glib::Priority::DEFAULT).await;
            if let Ok(files) = files.map(|value| value.get::<gdk::FileList>().map(|list| list.files())) {
                take_files(&app, files.iter().flatten().filter_map(|file| file.path()).collect(), p);
            }
        } else if formats.contains_type(gdk::Texture::static_type()) && !formats.contains_type(glib::Type::STRING) {
            let a = app.clone();
            pictures::pasted(&clipboard, move |path| take_files(&a, vec![PathBuf::from(path)], p)).await;
        } else if let Ok(Some(text)) = clipboard.read_text_future().await {
            take_text(&app, &text, p);
        }
    });
}

/// Add prototype (Ctrl+6): choose one of the project's, the ones on no page first; copy a request for the AI
/// that makes one; or take a folder or the HTML on the clipboard.
pub fn add_prototype(app: &A) {
    let Some(project) = app.project() else { return };
    let frame = layer::frame(480);
    frame.add_css_class("ob-add-window");
    let head = ui::hbox(8);
    let title = ui::lbl("Add prototype", "title");
    title.set_hexpand(true);
    head.append(&title);
    let a = app.clone();
    head.append(&ui::button(&ui::icon("close"), "bare", "Close (Esc)", move || {
        layer::close(&a);
    }));
    frame.append(&head);
    frame.append(&ui::lbl("In this project", "faint small strong"));
    let list = prototype_rows(app, &project);
    match list {
        Some(list) => frame.append(&list),
        None => {
            frame.append(&ui::wrapped("No prototypes yet. Ask your AI for one, or bring a page you have.", "dim", 60));
        }
    }
    frame.append(&gtk::Separator::new(gtk::Orientation::Horizontal));
    let problem = ui::wrapped("", "late", 60);
    problem.set_visible(false);
    let row = ui::hbox(8);
    let button = |icon: &'static str, text: &str, class: &str, run: Box<dyn Fn()>| {
        let inside = ui::hbox(6);
        inside.append(&ui::icon(icon));
        inside.append(&ui::lbl(text, ""));
        let button = ui::button(&inside, class, "", run);
        row.append(&button);
        button
    };
    let a = app.clone();
    let request = button(
        "copy",
        "Copy a request for your AI",
        "pill primary",
        Box::new(move || {
            layer::close(&a);
            copy_request(&a, true, "Request copied. Paste it into your AI, and say what it should show.");
        }),
    );
    let a = app.clone();
    button(
        "folder",
        "Choose a folder",
        "pill",
        Box::new(move || {
            let dialog = gtk::FileDialog::builder().title("A folder with index.html").build();
            let b = a.clone();
            dialog.select_folder(Some(&a.win), gio::Cancellable::NONE, move |folder| {
                if let Some(path) = folder.ok().and_then(|folder| folder.path()) {
                    layer::close(&b);
                    take_files(&b, vec![path], None);
                }
            });
        }),
    );
    let (a, says) = (app.clone(), problem.clone());
    button(
        "code",
        "Paste HTML",
        "pill",
        Box::new(move || {
            let (a, says) = (a.clone(), says.clone());
            glib::spawn_future_local(async move {
                let text = a.win.clipboard().read_text_future().await.ok().flatten().unwrap_or_default();
                if rules::is_html(&text) {
                    layer::close(&a);
                    return take_text(&a, &text, None);
                }
                says.set_text(
                    "There is no HTML page on the clipboard. Copy all of one, from its first line, and try again.",
                );
                says.set_visible(true);
            });
        }),
    );
    frame.append(&row);
    frame.append(&problem);
    layer::open(app, &frame, || {});
    let first = ui::find_named(frame.upcast_ref(), "prototype-row").unwrap_or(request.upcast());
    first.grab_focus();
}

/// The project's prototypes to choose from, those on no page first.
fn prototype_rows(app: &A, project: &Project) -> Option<gtk::ScrolledWindow> {
    let mut all = app.store.prototypes(project.id.clone(), false).unwrap_or_default();
    let placed: HashSet<String> = {
        let boards = app.st.borrow().pages.iter().map(|page| page.id.clone()).collect::<Vec<_>>();
        let read = |page: String| rules::call(&app.store, "get_canvas", json!({ "canvas": page })).ok();
        let nodes = boards.into_iter().filter_map(read).flat_map(|value| Board::read(&value).nodes);
        nodes.map(|node| node.prototype_id).filter(|id| !id.is_empty()).collect()
    };
    if all.is_empty() {
        return None;
    }
    all.sort_by_key(|one| placed.contains(&one.id));
    let list = ui::vbox(0);
    for one in all {
        let row = ui::hbox(9);
        row.append(&ui::icon("prototypes"));
        let name = layer::cut(&one.name, "");
        name.set_hexpand(true);
        row.append(&name);
        row.append(&ui::lbl(if placed.contains(&one.id) { "On a page" } else { "Not on a page" }, "faint small"));
        let state = match one.state.as_str() {
            "approved" => "Approved",
            "review" => "In review",
            _ => "Draft",
        };
        row.append(&ui::lbl(state, "dim small"));
        let (a, id) = (app.clone(), format!("{}-P{}", project.key, one.number));
        let button = ui::button(&row, "bare menu-item", "", move || {
            layer::close(&a);
            put_prototype(&a, &id, None);
        });
        button.set_widget_name("prototype-row");
        list.append(&button);
    }
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .propagate_natural_height(true)
        .max_content_height(228)
        .child(&list)
        .build();
    Some(scroller)
}

/// Opens Design with the window that adds a prototype (Ctrl+6).
pub fn go_add_prototype(app: &A) {
    app.go(View::Design);
    let a = app.clone();
    // Once the page is there.
    glib::timeout_add_local_once(ui::SETTLED, move || add_prototype(&a));
}

// Comments

fn toggle_comments(app: &A) {
    let Some(design) = design(app) else { return };
    let on = {
        let mut designs = app.designs.borrow_mut();
        designs.comments_open = !designs.comments_open;
        designs.comments_open
    };
    if !on {
        app.let_go(&design.side);
    }
    design.side.set_visible(on);
    if on {
        design.comments.add_css_class("ob-on")
    } else {
        design.comments.remove_css_class("ob-on")
    }
    if on {
        design.field.grab_focus();
        // What is chosen may lie under the comments now.
        let own = design.sheet.clone();
        glib::timeout_add_local_once(ui::SETTLED, move || own.show_chosen());
    } else {
        design.sheet.focus();
    }
}

/// What the next comment is on, as the core takes it and in words.
fn comment_on(designs: &Designs) -> (Value, String) {
    if let Some(p) = designs.spot {
        return (json!({ "x": p.x, "y": p.y }), "Comment on the spot you picked".into());
    }
    match designs.editor.only() {
        Some(node) if node.says().trim().is_empty() => {
            (json!({ "on": node.id }), format!("Comment on this {}", node.kind_name().to_lowercase()))
        }
        Some(node) => (json!({ "on": node.id }), format!("Comment on {}", node.short(24))),
        None => (json!({}), "Comment on this page".into()),
    }
}

/// Opens the comments with the keyboard in the field: about what is chosen, or about a spot.
fn comment_here(app: &A, spot: Option<Point>) {
    app.designs.borrow_mut().spot = spot.map(|p| at(p.x.round(), p.y.round()));
    if !app.designs.borrow().comments_open {
        toggle_comments(app);
    }
    changed(app);
    if let Some(design) = design(app) {
        design.field.grab_focus();
    }
}

fn add_comment(app: &A) {
    let Some(design) = design(app) else { return };
    let buffer = design.field.buffer();
    let text = buffer.text(&buffer.start_iter(), &buffer.end_iter(), false).trim().to_string();
    if text.is_empty() {
        design.field.grab_focus();
        return;
    }
    let args = {
        let designs = app.designs.borrow();
        let mut args = comment_on(&designs).0;
        (args["canvas"], args["text"]) = (json!(designs.editor.board.id), json!(text));
        args
    };
    if ask(app, "add_canvas_comment", args).is_some() {
        buffer.set_text("");
        unspot(app);
        app.refresh();
    }
}

fn resolve(app: &A, id: i64, reopen: bool) -> bool {
    let page = app.designs.borrow().editor.board.id.clone();
    let done = ask(app, "resolve_canvas_comment", json!({ "canvas": page, "comment": id, "reopen": reopen })).is_some();
    app.refresh();
    done
}

/// The list of the panel. Its field is not touched, so what is typed stays.
fn fill_comments(app: &A, design: &Design) {
    let designs = app.designs.borrow();
    if !designs.comments_open {
        return;
    }
    app.let_go(&design.list);
    ui::clear(&design.list);
    let (done, open): (Vec<&Comment>, Vec<&Comment>) = designs.comments.iter().partition(|comment| comment.resolved);
    if open.is_empty() {
        design.list.append(&ui::wrapped("No open comments on this page.", "faint", 34));
    }
    open.iter().for_each(|comment| design.list.append(&comment_line(app, comment, &designs.editor.board)));
    if done.is_empty() {
        return;
    }
    let shown = designs.show_resolved;
    let says = if shown { "Hide resolved".into() } else { format!("Show {} resolved", done.len()) };
    let a = app.clone();
    let toggle = ui::text_button(&says, "bare", move || {
        a.designs.borrow_mut().show_resolved = !shown;
        a.refresh();
    });
    toggle.set_halign(gtk::Align::Start);
    design.list.append(&toggle);
    if shown {
        done.iter().for_each(|comment| design.list.append(&comment_line(app, comment, &designs.editor.board)));
    }
}

/// A comment: what it is on, who wrote it and when, and its words. A click brings what it is on into view.
fn comment_line(app: &A, comment: &Comment, board: &Board) -> gtk::Box {
    let who = if comment.author.is_empty() { "You" } else { &comment.author };
    let words = ui::vbox(3);
    let head = ui::hbox(6);
    let about = format!("{}, {who}, {}", board.place(comment), crate::history::ago(comment.created_at));
    let about = layer::cut(&about, "dim small");
    about.set_hexpand(true);
    about.set_max_width_chars(1);
    head.append(&about);
    let (a, id, done) = (app.clone(), comment.id, comment.resolved);
    let button = ui::text_button(if done { "Reopen" } else { "Resolve" }, "bare small", move || {
        if resolve(&a, id, done) && !done {
            let b = a.clone();
            toasts::show(
                &a,
                "Comment resolved",
                Some(Box::new(move || {
                    resolve(&b, id, true);
                })),
            );
        }
    });
    head.append(&button);
    words.append(&head);
    let says = |text: &str, class: &str| {
        let label = ui::wrapped(text, class, 34);
        label.set_wrap_mode(pango::WrapMode::WordChar);
        words.append(&label);
    };
    says(&comment.text, if done { "dim" } else { "" });
    if !comment.reply.is_empty() {
        says(&comment.reply, "faint");
    }
    words.add_css_class("ob-comment-line");
    let (a, own) = (app.clone(), comment.clone());
    ui::on_click(&words, move || show_comment(&a, &own));
    words
}

fn show_comment(app: &A, comment: &Comment) {
    let Some(sheet) = sheet(app) else { return };
    let (area, group, node) = sheet.see(|e| {
        let node = e.board.node(&comment.on);
        let area = node.map(Node::area).or(e.board.marker(comment).map(|p| canvas::Area::new(p.x, p.y, 0.0, 0.0)));
        (area, node.map_or(String::new(), |node| node.group.clone()), node.map(|node| node.id.clone()))
    });
    sheet.level.replace(group);
    unspot(app);
    sheet.edit(|e| e.select(node));
    match area {
        Some(area) => sheet.show_area(area),
        None => sheet.fit(),
    }
}

/// What a test run shows (`TAVLANE_PAGE`).
pub fn test_state(app: &A, state: &str) {
    let Some(design) = design(app) else { return };
    match state {
        "design-pages" => page_menu(app),
        "design-add" => {
            if let Some(button) = ui::find_named(design.sheet.root.upcast_ref(), "design-add") {
                button.activate();
            }
        }
        "design-comments" => toggle_comments(app),
        "design-prototype" => add_prototype(app),
        "design-tool" => design.sheet.pick_tool(Tool::Step, false),
        "design-empty" => step_page(app, 1),
        "design-to-page" => {
            design.sheet.test_state("design-drag");
            if let Some(says) = design.sheet.carried() {
                design.waits.set(Some(at(40.0, 30.0)));
                open_drop_menu(app, &design, &says);
                let a = app.clone();
                glib::timeout_add_local_once(ui::SETTLED * 4, move || over_pages(&a, at(60.0, 56.0)));
            }
        }
        state => design.sheet.test_state(state),
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_pasted_page_is_named_by_its_title() {
        assert_eq!(super::title_of("<html><HEAD><Title lang=en> Shop </title>"), "Shop");
        assert_eq!(super::title_of("<html><title></title>"), "Pasted page");
        assert_eq!(super::title_of("<html>"), "Pasted page");
    }
}
