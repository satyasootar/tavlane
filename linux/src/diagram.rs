//! The sheet of a design page: frames, diagrams, shapes, tables, and arrows as one drawing under one
//! scale, with the pointer and the keys that edit them. What a page has and what an edit does is in
//! `canvas.rs` and `canvas_edit.rs`; the bar, the menus, and the comments around the sheet in `design.rs`.

use std::cell::{Cell, OnceCell, RefCell};
use std::collections::HashMap;
use std::path::PathBuf;
use std::rc::Rc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{cairo, gdk, gio, glib, graphene, gsk, pango};
use gtk4 as gtk;
use tavlane_core::TaskStatus;

use crate::canvas::{self, Area, Board, Edge, Node, Point, TABLE_HEAD, TABLE_ROW, View, at};
use crate::canvas_edit::{self as rules, Editor, End, Guide};
use crate::pen::{self, Line, NORMAL, Pen, Rect, STRONG, Voices};
use crate::ui::{self, Glyph, Rgb};
use crate::{A, design, motion};

/// How far outside a shape the arrows are that add the next step, and how large what takes the pointer is.
const NEXT_AWAY: f64 = 24.0;
const NEXT_REACH: f64 = 11.0;
/// Under this scale a node is its box, without its words.
const WORDS: f64 = 0.4;

#[derive(Clone, Copy, PartialEq, Default, Debug)]
pub enum Tool {
    #[default]
    Select,
    Step,
    Choice,
    Text,
    Arrow,
    Table,
}

pub const TOOLS: [(Tool, &str, &str, &str, gdk::Key); 6] = [
    (Tool::Select, "pointer", "Select (V)", "", gdk::Key::v),
    (Tool::Step, "rectangle", "Step (R)", "Click where the step goes", gdk::Key::r),
    (Tool::Choice, "diamond", "Choice (D)", "Click where the choice goes", gdk::Key::d),
    (Tool::Text, "text-tool", "Text (T)", "Click where the text goes", gdk::Key::t),
    (Tool::Arrow, "arrow", "Arrow (A)", "Click where the arrow starts", gdk::Key::a),
    (Tool::Table, "table", "Table (E)", "Click where the table goes", gdk::Key::e),
];

enum Hold {
    Pan,
    Move {
        ids: Vec<String>,
        around: Area,
        by: Point,
        guides: Vec<Guide>,
        join: String,
        /// The arrow it would go into.
        into: Option<String>,
    },
    Resize {
        id: String,
        area: Area,
    },
    /// `next` when a click without a drag adds the next step.
    Connect {
        from: End,
        next: bool,
    },
    Reconnect {
        edge: String,
        start: bool,
    },
    Marquee(Area),
    Draw(Area),
    /// A press that was all it was: Shift and a click, or an arrow.
    Done,
}

struct Drag {
    hold: Hold,
    start: Point,
    /// The pointer on the page, now.
    now: Point,
    view: View,
    moved: bool,
    /// What was pressed and chosen already.
    pressed: Option<String>,
}

#[derive(Clone, Default, PartialEq)]
struct Hover {
    id: Option<String>,
    row: Option<usize>,
    next: Option<&'static str>,
}

pub struct Sheet {
    app: A,
    pub root: gtk::Overlay,
    pub area: Line,
    voices: OnceCell<Voices>,
    /// The bar beside what is chosen.
    bar: gtk::Box,
    bar_key: RefCell<String>,
    field: gtk::TextView,
    /// The node or arrow (true) whose text is open.
    editing: RefCell<Option<(String, bool)>>,
    view: Cell<View>,
    /// The page whose place `view` is; empty until it fits.
    placed: RefCell<String>,
    /// The diagram that is open in place; "" while a press means whole frames.
    pub level: RefCell<String>,
    pub tool: Cell<Tool>,
    pub held: Cell<bool>,
    arrow_from: RefCell<Option<String>>,
    hover: RefCell<Hover>,
    drag: RefCell<Option<Drag>>,
    space: Cell<bool>,
    /// What is in the air is over the pages.
    faded: Cell<bool>,
    pointer: Cell<Point>,
    clicked: Cell<(i64, Point)>,
    entered: Cell<i64>,
    turn: Cell<u32>,
    /// What Undo moves is still this far off, times how much is left.
    glide: RefCell<(HashMap<String, Point>, f64)>,
    arriving: RefCell<(Vec<String>, f64)>,
    pictures: RefCell<HashMap<PathBuf, Option<gdk::Texture>>>,
}

fn stop(yes: bool) -> glib::Propagation {
    if yes { glib::Propagation::Stop } else { glib::Propagation::Proceed }
}

/// The color a node or an arrow has, by its label color's name or as `#rrggbb`.
fn own_color(color: &str) -> Rgb {
    if color.starts_with('#') { Rgb::hex(color).unwrap_or(ui::color("strong")) } else { ui::label_color(color) }
}

/// The picture taken of a prototype's first screen, when there is one.
pub fn picture_file(prototype: &str) -> PathBuf {
    glib::user_cache_dir().join("Tavlane").join("Prototypes").join(format!("{prototype}.png"))
}

/// The side a point is on, seen from the middle of a box.
fn facing(area: Area, p: Point) -> &'static str {
    let (dx, dy) = (p.x - area.mid_x(), p.y - area.mid_y());
    match dx.abs() * area.height >= dy.abs() * area.width {
        true if dx >= 0.0 => "right",
        true => "left",
        false if dy >= 0.0 => "bottom",
        false => "top",
    }
}

fn opposite(side: &str) -> &'static str {
    match side {
        "left" => "right",
        "right" => "left",
        "top" => "bottom",
        _ => "top",
    }
}

fn set_ink(cr: &cairo::Context, ink: Rgb, alpha: f64) {
    cr.set_source_rgba(ink.0, ink.1, ink.2, alpha);
}

/// Cairo in the page's own units, inside a snapshot that is scaled to them: GTK puts a Cairo node of a
/// scaled snapshot in the wrong place, so the scale is undone for the node and made again in it.
fn on_page(to: &gtk::Snapshot, view: View, area: Area) -> cairo::Context {
    let from = view.to_screen(area.x, area.y);
    to.save();
    to.translate(&graphene::Point::new(view.x as f32, view.y as f32));
    to.scale((1.0 / view.scale) as f32, (1.0 / view.scale) as f32);
    let place = Rect::new(from.x, from.y, area.width * view.scale, area.height * view.scale);
    let cr = to.append_cairo(&place.graphene());
    to.restore();
    cr.scale(view.scale, view.scale);
    cr.translate(-view.x, -view.y);
    cr
}

/// An icon on the page.
fn icon(to: &gtk::Snapshot, view: View, glyph: &Glyph, p: Point, size: f64, tone: &str) {
    let cr = on_page(to, view, Area::new(p.x - 1.0, p.y - 1.0, size + 2.0, size + 2.0));
    ui::draw_at(&cr, glyph, p.x, p.y, size, ui::color(tone));
}

fn follow(cr: &cairo::Context, route: &[Point]) {
    for (at, p) in route.iter().enumerate() {
        if at == 0 { cr.move_to(p.x, p.y) } else { cr.line_to(p.x, p.y) }
    }
}

impl Sheet {
    // What is there

    fn size(&self) -> (f64, f64) {
        (f64::from(self.area.width()), f64::from(self.area.height()))
    }

    /// Reads the open page and what is chosen on it.
    pub fn see<T>(&self, read: impl FnOnce(&Editor) -> T) -> T {
        read(&self.app.designs.borrow().editor)
    }

    /// Changes the page through its editor, then shows it as it is.
    pub fn edit<T>(&self, change: impl FnOnce(&mut Editor) -> T) -> T {
        let had = self.see(|e| e.page.clone());
        let known: Vec<String> = self.see(|e| e.board.nodes.iter().map(|node| node.id.clone()).collect());
        let (done, refused, page) = {
            let mut designs = self.app.designs.borrow_mut();
            let done = change(&mut designs.editor);
            (done, designs.editor.refused.take(), designs.editor.page.clone())
        };
        if let Some(why) = refused {
            self.app.error(&why);
        }
        if had != page {
            // The first thing drawn made the first page.
            design::opened(&self.app, page.as_deref());
            if had.is_none() {
                self.placed.replace(page.unwrap_or_default());
            }
            self.app.refresh();
        } else {
            self.arrive(&known);
        }
        self.show();
        done
    }

    /// Undo or Redo: what it moves glides back.
    pub fn step(&self, back: bool) {
        let before: HashMap<String, Point> =
            self.see(|e| e.board.nodes.iter().map(|node| (node.id.clone(), at(node.x, node.y))).collect());
        let store = self.app.store.clone();
        self.edit(|e| if back { e.undo(&store) } else { e.redo(&store) });
        let far: HashMap<String, Point> = self.see(|e| {
            let moved = e.board.nodes.iter().filter_map(|node| {
                let was = before.get(&node.id)?;
                (*was != at(node.x, node.y)).then(|| (node.id.clone(), at(was.x - node.x, was.y - node.y)))
            });
            moved.collect()
        });
        if far.is_empty() {
            return;
        }
        self.glide.replace((far, 1.0));
        let Some(own) = design::sheet(&self.app) else { return };
        let own = Rc::downgrade(&own);
        motion::run(&self.area, 160, move |left| {
            let Some(own) = own.upgrade() else { return false };
            own.glide.borrow_mut().1 = left;
            own.area.queue_draw();
            true
        });
    }

    /// Fades in what was not there before.
    fn arrive(&self, known: &[String]) {
        let new: Vec<String> = self.see(|e| {
            e.board.nodes.iter().filter(|node| !known.contains(&node.id)).map(|node| node.id.clone()).collect()
        });
        if new.is_empty() || known.is_empty() {
            return;
        }
        self.arriving.replace((new, 1.0));
        let Some(own) = design::sheet(&self.app) else { return };
        let own = Rc::downgrade(&own);
        motion::run(&self.area, 140, move |left| {
            let Some(own) = own.upgrade() else { return false };
            own.arriving.borrow_mut().1 = left;
            own.area.queue_draw();
            true
        });
    }

    /// Draws the page as it is now, with everything around it that says what is chosen.
    pub fn show(&self) {
        let gone = {
            let level = self.level.borrow();
            !level.is_empty() && self.see(|e| e.board.node(&level).is_none())
        };
        if gone {
            self.level.borrow_mut().clear();
        }
        self.read_pictures();
        self.refresh_bar();
        design::changed(&self.app);
        self.area.queue_draw();
    }

    /// Brings the sheet up to date with a page that was read again. `known` are the nodes it had.
    pub fn fill(&self, known: Option<Vec<String>>) {
        let page = self.see(|e| e.page.clone()).unwrap_or_default();
        if *self.placed.borrow() != page {
            self.end_text(false);
            self.level.borrow_mut().clear();
            self.drag.take();
            self.hover.take();
        } else if let Some(known) = known {
            self.arrive(&known);
        }
        self.place();
        self.show();
    }

    /// Gives a page that was just opened its place: the one it was left at, or all of it.
    fn place(&self) {
        let page = self.see(|e| e.page.clone()).unwrap_or_default();
        let (width, height) = self.size();
        if *self.placed.borrow() == page || width < 1.0 {
            return;
        }
        let kept = self.app.designs.borrow().views.get(&page).copied();
        let all = self.see(|e| canvas::bounds(&e.board.nodes));
        self.placed.replace(page);
        self.set_view(kept.unwrap_or(View::fit(all, width, height, 1.0)));
    }

    // The view

    fn look(&self, view: View) {
        self.turn.set(self.turn.get() + 1);
        self.set_view(view);
    }

    fn set_view(&self, view: View) {
        self.view.set(view);
        let page = self.placed.borrow().clone();
        self.app.designs.borrow_mut().views.insert(page, view);
        self.place_bar();
        self.place_field();
        design::zoomed(&self.app, view.scale);
        self.area.queue_draw();
    }

    pub fn scale(&self) -> f64 {
        self.view.get().scale
    }

    fn glide_to(&self, to: View) {
        let Some(own) = design::sheet(&self.app) else { return self.look(to) };
        let (from, turn, (width, height)) = (self.view.get(), self.turn.get() + 1, self.size());
        self.turn.set(turn);
        let own = Rc::downgrade(&own);
        motion::run(&self.area, 240, move |left| {
            let Some(own) = own.upgrade().filter(|own| own.turn.get() == turn) else { return false };
            own.set_view(from.toward(to, 1.0 - left, width, height));
            true
        });
    }

    pub fn fit(&self) {
        let (width, height) = self.size();
        self.glide_to(View::fit(self.see(|e| canvas::bounds(&e.board.nodes)), width, height, 1.0));
    }

    /// Zooms about the middle of the page.
    pub fn zoom(&self, factor: f64) {
        let (width, height) = self.size();
        self.glide_to(self.view.get().zoomed_at(width / 2.0, height / 2.0, factor));
    }

    fn bring_out(&self, area: Area) {
        let (width, height) = self.size();
        let shown = self.view.get().shown(width, height);
        if area.x < shown.x || area.y < shown.y || area.right() > shown.right() || area.bottom() > shown.bottom() {
            self.glide_to(self.view.get().centered_on(area, width, height));
        }
    }

    pub fn show_area(&self, area: Area) {
        let (width, height) = self.size();
        self.glide_to(self.view.get().centered_on(area, width, height));
    }

    pub fn show_chosen(&self) {
        if let Some(area) = self.see(|e| canvas::bounds(&e.selected())) {
            self.bring_out(area);
        }
    }

    // Drawing

    /// A node's box as it is drawn now: where a drag has it, or Undo's glide.
    fn area_now(&self, node: &Node) -> Area {
        if let Some(drag) = self.drag.borrow().as_ref().filter(|drag| drag.moved) {
            match &drag.hold {
                Hold::Move { ids, by, .. } if ids.contains(&node.id) => return node.area().moved(by.x, by.y),
                Hold::Resize { id, area } if *id == node.id => return *area,
                _ => {}
            }
        }
        let (far, left) = &*self.glide.borrow();
        match far.get(&node.id).filter(|_| *left > 0.0) {
            Some(far) => node.area().moved(far.x * left, far.y * left),
            None => node.area(),
        }
    }

    fn draw(&self, to: &gtk::Snapshot) {
        let Ok(designs) = self.app.designs.try_borrow() else { return };
        let editor = &designs.editor;
        let board = &editor.board;
        let view = self.view.get();
        let (width, height) = self.size();
        self.draw_ground(to, view, width, height);
        self.draw_page(to, board, &editor.chosen, view, width, height);
        self.draw_marks(to, board, &designs.comments, view);
        self.draw_choice(to, editor, view);
        let pen = Pen { at: self.area.upcast_ref(), to };
        let keyboard = self.voices.get().is_some_and(Voices::have_it) && self.app.win.gets_focus_visible();
        if keyboard && editor.chosen.is_empty() && editor.edge.is_none() {
            pen.ring(Rect::new(3.0, 3.0, width - 6.0, height - 6.0), 6.0);
        }
    }

    fn draw_ground(&self, to: &gtk::Snapshot, view: View, width: f64, height: f64) {
        let pen = Pen { at: self.area.upcast_ref(), to };
        pen.fill("sunk", 0.0, 0.0, width, height);
        let alpha = ((view.scale - 0.3) / 0.2).clamp(0.0, 1.0);
        if alpha == 0.0 {
            return;
        }
        let gap = 20.0 * view.scale;
        let cr = to.append_cairo(&graphene::Rect::new(0.0, 0.0, width as f32, height as f32));
        set_ink(&cr, ui::color("strong"), alpha);
        cr.set_line_width(1.2);
        cr.set_dash(&[1.2, gap - 1.2], (view.x * view.scale).rem_euclid(gap));
        let mut y = gap - (view.y * view.scale).rem_euclid(gap);
        while y < height {
            cr.move_to(0.0, y);
            cr.line_to(width, y);
            y += gap;
        }
        let _ = cr.stroke();
    }

    /// The page itself, without anything that is only on screen: for the picture of it too.
    fn draw_page(&self, to: &gtk::Snapshot, board: &Board, chosen: &[String], view: View, width: f64, height: f64) {
        let shown = view.shown(width, height).grown(40.0 / view.scale);
        let words = view.scale >= WORDS;
        to.save();
        to.scale(view.scale as f32, view.scale as f32);
        to.translate(&graphene::Point::new(-view.x as f32, -view.y as f32));
        let order: Vec<(&Node, Area)> =
            board.draw_order().into_iter().map(|node| (node, self.area_now(node))).collect();
        let arriving = self.arriving.borrow();
        let held = match self.drag.borrow().as_ref().map(|drag| &drag.hold) {
            Some(Hold::Move { ids, .. }) if self.faded.get() => ids.clone(),
            _ => Vec::new(),
        };
        let node = |node: &Node, area: Area| {
            if !area.touches(&shown) {
                return;
            }
            let new = arriving.1 > 0.0 && arriving.0.contains(&node.id);
            let fades = new || held.contains(&node.id);
            if fades {
                to.push_opacity(if new { 1.0 - arriving.1 } else { 0.35 });
            }
            self.draw_node(to, board, node, area, view);
            if fades {
                to.pop();
            }
        };
        order.iter().filter(|(one, _)| one.kind == "group").for_each(|(one, area)| node(one, *area));
        self.draw_edges(to, board, chosen, shown, view);
        order.iter().filter(|(one, _)| one.kind != "group").for_each(|(one, area)| node(one, *area));
        if words {
            self.draw_labels(to, board, shown);
        }
        to.restore();
        for (node, area) in order.iter().filter(|(node, area)| node.is_frame() && area.grown(30.0).touches(&shown)) {
            self.draw_name(to, board, node, *area, chosen.contains(&node.id), view);
        }
    }

    fn draw_node(&self, to: &gtk::Snapshot, board: &Board, node: &Node, area: Area, view: View) {
        let words = view.scale >= WORDS;
        let pen = Pen { at: self.area.upcast_ref(), to };
        let rect = Rect::new(area.x, area.y, area.width, area.height);
        let own = (!node.color.is_empty()).then(|| own_color(&node.color));
        let edge = own.unwrap_or(ui::color("strong"));
        let raised = ui::color("raised");
        match node.kind.as_str() {
            "group" if node.is_diagram() => {
                pen.corners(rect, [8.0; 4], raised, Some((edge, 1.0)));
                if words && !board.nodes.iter().any(|one| one.group == node.id) {
                    let (first, other) = if design::is_er(&self.app, node) {
                        ("Press E to add the first table", "Or paste a Mermaid erDiagram. Your AI can draw it too.")
                    } else {
                        ("Double click to add the first step", "Or paste a Mermaid flowchart. Your AI can draw it too.")
                    };
                    self.center(&pen, area, &[(first, 13, STRONG, "text"), (other, 12, NORMAL, "text2")], 24.0);
                }
            }
            "group" => {
                let tint = if own.is_some() { 0.07 } else { 0.03 };
                let fill = raised.mix(own.unwrap_or(ui::color("text")), tint);
                pen.corners(rect, [8.0; 4], fill, Some((own.unwrap_or(ui::color("line")), 1.0)));
                if words {
                    pen.text(&node.label, area.x + 12.0, area.y + 6.0, area.width - 24.0, 20.0, 12, STRONG, "text2");
                }
            }
            "table" => self.draw_table(&pen, node, area, edge, words),
            "image" | "prototype" => {
                pen.corners(rect, [8.0; 4], raised, Some((ui::color("strong"), 1.0)));
                let file = self.file_of(board, node);
                let pictures = self.pictures.borrow();
                if let Some(picture) = file.and_then(|file| pictures.get(&file)).and_then(Option::as_ref) {
                    let shape = gsk::RoundedRect::from_rect(rect.graphene(), 8.0);
                    to.push_rounded_clip(&shape);
                    let (wide, high) = (f64::from(picture.width()), f64::from(picture.height()));
                    let (x, y) = (area.width / wide, area.height / high);
                    // A picture is shown whole, a prototype fills its frame from the top.
                    let by = if node.kind == "image" { x.min(y) } else { x.max(y) };
                    let left = area.x + (area.width - wide * by) / 2.0;
                    let top = if node.kind == "image" { area.y + (area.height - high * by) / 2.0 } else { area.y };
                    let place = Rect::new(left, top, wide * by, high * by);
                    to.append_scaled_texture(picture, gsk::ScalingFilter::Trilinear, &place.graphene());
                    to.pop();
                    to.append_border(&shape, &[1.0; 4], &[ui::color("strong").rgba(); 4]);
                } else if words {
                    let (name, says) = match node.kind.as_str() {
                        "image" if node.label.is_empty() => ("image", "Picture not found".to_string()),
                        "image" => ("image", node.label.clone()),
                        _ => ("prototypes", node.says()),
                    };
                    icon(to, view, &Glyph::Icon(name), at(area.mid_x() - 12.0, area.mid_y() - 26.0), 24.0, "text3");
                    let low = Area::new(area.x, area.mid_y() + 4.0, area.width, 24.0);
                    self.center(&pen, low, &[(&says, 13, NORMAL, "text2")], 12.0);
                }
            }
            "task" => {
                pen.corners(rect, [8.0; 4], raised, Some((edge, 1.5)));
                if words && node.missing {
                    self.center(&pen, area, &[("Task not found", 13, NORMAL, "text3")], 12.0);
                } else if words {
                    // The live task: its ring, its id, and its title.
                    let status = match node.status.as_str() {
                        "todo" => TaskStatus::Todo,
                        "doing" => TaskStatus::Doing,
                        "done" => TaskStatus::Done,
                        _ => TaskStatus::Backlog,
                    };
                    let lines = if area.height < 80.0 { 1 } else { 2 };
                    let title = pen::layout(&self.area, &node.title, area.width - 24.0, lines, 13, STRONG);
                    let y = area.mid_y() - f64::from(title.pixel_size().1 + 20) / 2.0;
                    icon(to, view, &Glyph::Status(status, false), at(area.x + 12.0, y + 1.0), 14.0, "text3");
                    pen.text(&node.task, area.x + 32.0, y, area.width - 44.0, 16.0, 12, NORMAL, "text3");
                    pen.write(&title, area.x + 12.0, y + 20.0, ui::color("text"));
                }
            }
            "text" => {
                let inset = if let Some(own) = own {
                    // A note: paper in its color.
                    let paper = ui::color("sunk").mix(own, 0.16);
                    pen.corners(rect, [8.0; 4], paper, Some((own, 1.0)));
                    (14.0, 12.0)
                } else {
                    (4.0, 4.0)
                };
                if !words {
                    return;
                }
                let mut y = area.y + inset.1;
                for (text, heading) in canvas::text_lines(&node.text) {
                    let left = area.bottom() - y;
                    if left < 14.0 {
                        break;
                    }
                    let (size, weight) = if heading { (14, STRONG) } else { (13, NORMAL) };
                    let line =
                        pen::layout(&self.area, &text, area.width - 2.0 * inset.0, (left / 17.0) as i32, size, weight);
                    pen.write(&line, area.x + inset.0, y, ui::color("text"));
                    y += f64::from(line.pixel_size().1.max(17)) + 2.0;
                }
            }
            _ => {
                match node.shape.as_str() {
                    shape @ ("ellipse" | "diamond") => {
                        let cr = on_page(to, view, area.grown(1.0));
                        if shape == "ellipse" {
                            let _ = cr.save();
                            cr.translate(area.mid_x(), area.mid_y());
                            cr.scale(area.width / 2.0, area.height / 2.0);
                            cr.arc(0.0, 0.0, 1.0, 0.0, std::f64::consts::TAU);
                            let _ = cr.restore();
                        } else {
                            follow(&cr, &["top", "right", "bottom", "left"].map(|side| canvas::anchor(area, side)));
                            cr.close_path();
                        }
                        set_ink(&cr, raised, 1.0);
                        let _ = cr.fill_preserve();
                        set_ink(&cr, edge, 1.0);
                        cr.set_line_width(1.5);
                        cr.set_line_join(cairo::LineJoin::Round);
                        let _ = cr.stroke();
                    }
                    shape => {
                        let round = if shape == "rounded" { (area.height / 2.0).min(32.0) } else { 8.0 };
                        pen.corners(rect, [round; 4], raised, Some((edge, 1.5)));
                    }
                }
                if words && !node.text.is_empty() {
                    // The words keep to the middle, where a circle and a diamond are widest.
                    let inset =
                        if node.shape == "ellipse" || node.shape == "diamond" { area.width * 0.16 } else { 10.0 };
                    let (first, more) = node.text.split_once('\n').unwrap_or((&node.text, ""));
                    let lines = [(first.trim(), 13, STRONG, "text"), (more.trim(), 12, NORMAL, "text3")];
                    let count = if more.trim().is_empty() { 1 } else { 2 };
                    self.center(&pen, area, &lines[..count], inset);
                }
            }
        }
    }

    /// Texts under each other in the middle of a box, wrapped, as many lines as it has room for.
    fn center(&self, pen: &Pen, area: Area, texts: &[(&str, i32, pango::Weight, &str)], inset: f64) {
        let most = ((area.height - 6.0) / 17.0 / texts.len() as f64).floor().max(1.0) as i32;
        let lines: Vec<_> = texts
            .iter()
            .map(|(text, size, weight, tone)| {
                // More than one line, or it is cut without a middle.
                let line = pen::layout(&self.area, text, area.width - 2.0 * inset, most.max(2), *size, *weight);
                line.set_height(-most);
                line.set_alignment(pango::Alignment::Center);
                (line, *tone)
            })
            .collect();
        let high: i32 = lines.iter().map(|(line, _)| line.pixel_size().1 + 2).sum();
        let mut y = area.mid_y() - f64::from(high - 2) / 2.0;
        for (line, tone) in lines {
            pen.write(&line, area.x + inset, y, ui::color(tone));
            y += f64::from(line.pixel_size().1 + 2);
        }
    }

    /// A table: its name on a head, and a row a line. An entity's rows are a key mark, the column's name, and
    /// its type at the right; any other table's are its cells side by side.
    fn draw_table(&self, pen: &Pen, node: &Node, area: Area, edge: Rgb, words: bool) {
        let rect = Rect::new(area.x, area.y, area.width, area.height);
        pen.corners(rect, [8.0; 4], ui::color("raised"), None);
        let head = Rect::new(area.x, area.y, area.width, TABLE_HEAD.min(area.height));
        pen.corners(head, [8.0, 8.0, 0.0, 0.0], ui::color("hover"), None);
        pen.fill("line", area.x, area.y + TABLE_HEAD - 1.0, area.width, 1.0);
        let (x, room) = (area.x + 10.0, area.width - 20.0);
        if words {
            pen.text(&node.label, x, area.y, room, TABLE_HEAD, 13, STRONG, "text");
            let entity = canvas::is_entity(&node.rows);
            for (at, (cells, key)) in node.rows.iter().enumerate() {
                let y = area.y + TABLE_HEAD + at as f64 * TABLE_ROW;
                if y + TABLE_ROW > area.bottom() + 1.0 {
                    break;
                }
                let bold = if *key { STRONG } else { NORMAL };
                let cell = |at: usize| cells.get(at).map_or("", String::as_str);
                if entity {
                    let marks = format!("{}{}", if *key { "PK " } else { "" }, cell(2));
                    let tone = if *key { "today" } else { "text3" };
                    let mark = pen.text(marks.trim(), x, y, room, TABLE_ROW, 12, STRONG, tone).max(22.0) + 8.0;
                    let kind = pen::layout(&self.area, cell(1), room * 0.5, 1, 12, NORMAL);
                    let mut font = kind.font_description().unwrap_or_default();
                    font.set_family("monospace");
                    kind.set_font_description(Some(&font));
                    let (wide, high) = kind.pixel_size();
                    let left = room - f64::from(wide);
                    pen.write(&kind, x + left, y + ((TABLE_ROW - f64::from(high)) / 2.0).round(), ui::color("text3"));
                    pen.text(cell(0), x + mark, y, left - mark - 8.0, TABLE_ROW, 13, bold, "text");
                } else {
                    let each = (room + 8.0) / cells.len().max(1) as f64;
                    for (at, text) in cells.iter().enumerate() {
                        let tone = if at == 0 { "text" } else { "text2" };
                        pen.text(text, x + at as f64 * each, y, each - 8.0, TABLE_ROW, 12, bold, tone);
                    }
                }
            }
        }
        let shape = gsk::RoundedRect::from_rect(rect.graphene(), 8.0);
        pen.to.append_border(&shape, &[1.5; 4], &[edge.rgba(); 4]);
    }

    fn draw_edges(&self, to: &gtk::Snapshot, board: &Board, chosen: &[String], shown: Area, view: View) {
        let words = view.scale >= WORDS;
        // One drawing for them all: a thousand arrows are a thousand paths, not a thousand layers.
        let cr = on_page(to, view, shown);
        cr.set_line_width(1.5);
        cr.set_line_join(cairo::LineJoin::Round);
        for edge in &board.edges {
            let Some(route) = self.route(board, edge).filter(|route| canvas::around(route).touches(&shown)) else {
                continue;
            };
            let held = chosen.contains(&edge.from) || chosen.contains(&edge.to);
            let ink = match () {
                _ if !edge.color.is_empty() => own_color(&edge.color),
                _ if held => ui::color("accent"),
                _ => ui::color("text3"),
            };
            set_ink(&cr, ink, 1.0);
            follow(&cr, &route);
            if words {
                let last = route.len() - 1;
                for (kind, before, tip) in
                    [(edge.to_end.as_str(), route[last - 1], route[last]), (edge.from_end.as_str(), route[1], route[0])]
                {
                    let first = tip == route[0];
                    if kind == "arrow" || (kind.is_empty() && !first) {
                        let [tip, one, two] = canvas::head(before, tip, 9.0);
                        follow(&cr, &[one, tip, two]);
                    }
                    for (one, two) in canvas::relation(kind, before, tip, 12.0) {
                        follow(&cr, &[one, two]);
                    }
                }
            }
            let _ = cr.stroke();
        }
    }

    fn route(&self, board: &Board, edge: &Edge) -> Option<Vec<Point>> {
        let (from, to) = board.ends(edge)?;
        Some(canvas::route(edge, self.area_now(from), self.area_now(to)))
    }

    fn draw_labels(&self, to: &gtk::Snapshot, board: &Board, shown: Area) {
        let pen = Pen { at: self.area.upcast_ref(), to };
        for edge in board.edges.iter().filter(|edge| !edge.label.is_empty()) {
            let Some(route) = self.route(board, edge) else { continue };
            let middle = canvas::middle(&route);
            if !shown.holds(middle.x, middle.y) {
                continue;
            }
            let line = pen::layout(&self.area, &edge.label, 240.0, 1, 12, NORMAL);
            let (wide, high) = line.pixel_size();
            let (wide, high) = (f64::from(wide), f64::from(high));
            // The ground it lies on, so that the line doesn't cross the words.
            let inside = board.ends(edge).is_some_and(|(a, b)| !a.group.is_empty() && a.group == b.group);
            let ground = ui::color(if inside { "raised" } else { "sunk" });
            let place = Rect::new(middle.x - wide / 2.0 - 5.0, middle.y - high / 2.0 - 1.0, wide + 10.0, high + 3.0);
            pen.corners(place, [4.0; 4], ground, None);
            pen.write(&line, place.x + 5.0, place.y + 1.0, ui::color("text2"));
        }
    }

    /// The line over a frame, at one size at any zoom: its name, then a prototype's version and state, or
    /// what kind of diagram it is.
    fn draw_name(&self, to: &gtk::Snapshot, board: &Board, node: &Node, area: Area, chosen: bool, view: View) {
        let pen = Pen { at: self.area.upcast_ref(), to };
        let corner = view.to_screen(area.x, area.y);
        let (x, y, room) = (corner.x, corner.y - 24.0, (area.width * view.scale).max(72.0));
        let tone = if chosen { "accent" } else { "text2" };
        let prototype = node.kind == "prototype";
        pen.glyph(&Glyph::Icon(if prototype { "prototypes" } else { "canvas" }), x, y + 3.0, 14.0, tone);
        let (facts, state) = match () {
            _ if node.is_diagram() => (board.diagram_facts(node), None),
            _ if node.missing => (String::new(), None),
            _ => (format!("Version {}", node.version), Some(node.state_title())),
        };
        let wide = |text: &str| f64::from(pen::layout(&self.area, text, 200.0, 1, 12, NORMAL).pixel_size().0);
        let needs = if facts.is_empty() { 0.0 } else { wide(&facts) + 7.0 + state.map_or(0.0, |s| wide(s) + 20.0) };
        // The name gives way to the facts, but over a narrow frame it stands alone.
        let fits = room - 21.0 - needs >= 90.0;
        let says = Some(node.says()).filter(|says| !says.is_empty()).unwrap_or(node.kind_name().to_string());
        let used = pen.text(&says, x + 21.0, y, room - 21.0 - if fits { needs } else { 0.0 }, 20.0, 12, STRONG, tone);
        if !fits || facts.is_empty() {
            return;
        }
        let mut x = x + 28.0 + used;
        x += pen.text(&facts, x, y, 200.0, 20.0, 12, NORMAL, "text3") + 7.0;
        if let Some(state) = state {
            let tone = match node.status.as_str() {
                "approved" => "done",
                "review" => "doing",
                _ => "text3",
            };
            pen.corners(Rect::new(x, y + 7.0, 6.0, 6.0), [3.0; 4], ui::color(tone), None);
            pen.text(state, x + 11.0, y, 100.0, 20.0, 12, NORMAL, tone);
        }
    }

    /// The markers of open comments: how many there are at a place.
    fn draw_marks(&self, to: &gtk::Snapshot, board: &Board, comments: &[canvas::Comment], view: View) {
        let pen = Pen { at: self.area.upcast_ref(), to };
        let mut places: Vec<(Point, usize)> = Vec::new();
        for place in comments.iter().filter(|c| !c.resolved).filter_map(|comment| board.marker(comment)) {
            match places.iter_mut().find(|(at, _)| *at == place) {
                Some((_, count)) => *count += 1,
                None => places.push((place, 1)),
            }
        }
        for (place, count) in places {
            let p = view.to_screen(place.x, place.y);
            let dot = Rect::new(p.x - 11.0, p.y - 11.0, 22.0, 22.0);
            pen.corners(dot, [11.0; 4], ui::color("accent"), Some((ui::color("sunk"), 1.5)));
            let line = pen::layout(&self.area, &count.to_string(), 22.0, 1, 11, STRONG);
            let (wide, high) = line.pixel_size();
            pen.write(&line, p.x - f64::from(wide) / 2.0, p.y - f64::from(high) / 2.0, ui::color("page"));
        }
    }

    /// The rings around what is chosen and under the pointer, their handles, and what a drag is drawing: all
    /// in pixels, whatever the zoom.
    fn draw_choice(&self, to: &gtk::Snapshot, editor: &Editor, view: View) {
        let board = &editor.board;
        let pen = Pen { at: self.area.upcast_ref(), to };
        let screen = |area: Area| {
            let p = view.to_screen(area.x, area.y);
            Rect::new(p.x, p.y, area.width * view.scale, area.height * view.scale)
        };
        let ring = |area: Area, tone: &str, width: f64| {
            let r = screen(area);
            let around = Rect::new(r.x - width, r.y - width, r.w + 2.0 * width, r.h + 2.0 * width);
            let shape = gsk::RoundedRect::from_rect(around.graphene(), (8.0 * view.scale + width) as f32);
            to.append_border(&shape, &[width as f32; 4], &[ui::color(tone).rgba(); 4]);
        };
        let dot = |p: Point, fill: &str, edge: &str| {
            let p = view.to_screen(p.x, p.y);
            let round = Rect::new(p.x - 5.5, p.y - 5.5, 11.0, 11.0);
            pen.corners(round, [5.5; 4], ui::color(fill), Some((ui::color(edge), 2.0)));
        };
        let hover = self.hover.borrow().clone();
        let drag = self.drag.borrow();
        let drag = drag.as_ref().filter(|drag| drag.moved);
        let handles = |node: &Node, area: Area| {
            let row = hover.row.filter(|_| drag.is_none() && hover.id.as_ref() == Some(&node.id));
            for side in rules::SIDES {
                // A table's row under the pointer has its own two.
                let place = match row.filter(|_| matches!(side, "left" | "right")) {
                    Some(row) => rules::row_anchor(node, row, side),
                    None => canvas::anchor(area, side),
                };
                dot(place, "raised", "accent");
            }
        };
        // An arrow at each side, a little outside: a click adds the next step there.
        let next = |node: &Node, area: Area| {
            if self.tool.get() != Tool::Select || drag.is_some() || view.scale < WORDS || !rules::has_next(node) {
                return;
            }
            for side in rules::SIDES {
                let on = hover.id.as_ref() == Some(&node.id) && hover.next == Some(side);
                let p = rules::next_at(area, side, NEXT_AWAY / view.scale);
                let p = view.to_screen(p.x, p.y);
                let (fill, edge, ink) = if on { ("accent", "accent", "page") } else { ("raised", "strong", "text2") };
                pen.card(Rect::new(p.x - 10.0, p.y - 10.0, 20.0, 20.0), 10.0, fill, edge);
                let icon = match side {
                    "left" => "back",
                    "top" => "chevron-up",
                    "bottom" => "chevron-down",
                    _ => "chevron",
                };
                pen.glyph(&Glyph::Icon(icon), p.x - 6.0, p.y - 6.0, 12.0, ink);
                if let Some(ghost) = editor.next_box(&node.id, side).filter(|_| on) {
                    let r = screen(ghost);
                    let cr = to.append_cairo(&Rect::new(r.x - 2.0, r.y - 2.0, r.w + 4.0, r.h + 4.0).graphene());
                    set_ink(&cr, ui::color("accent"), 0.7);
                    cr.set_line_width(1.5);
                    cr.set_dash(&[6.0, 4.5], 0.0);
                    ui::rrect(&cr, r.x, r.y, r.w, r.h, 8.0 * view.scale);
                    let _ = cr.stroke();
                }
            }
        };
        let line = |route: &[Point], width: f64, alpha: f64, dashed: bool| {
            let route: Vec<Point> = route.iter().map(|p| view.to_screen(p.x, p.y)).collect();
            let all = canvas::around(&route);
            let cr = to.append_cairo(&Rect::new(all.x, all.y, all.width, all.height).graphene());
            set_ink(&cr, ui::color("accent"), alpha);
            cr.set_line_width(width);
            cr.set_line_join(cairo::LineJoin::Round);
            if dashed {
                cr.set_dash(&[8.0, 6.0], 0.0);
            }
            follow(&cr, &route);
            let _ = cr.stroke();
        };
        let target = |p: Point| self.target_at(board, p);

        if let Some(open) = board.node(&self.level.borrow()) {
            ring(self.area_now(open), "text3", 1.0);
        }
        let over = hover.id.as_ref().filter(|id| drag.is_none() && !editor.chosen.contains(id));
        if let Some(node) = over.and_then(|id| board.node(id)) {
            ring(self.area_now(node), "text3", 1.0);
            if self.tool.get() == Tool::Select {
                handles(node, node.area());
            }
            next(node, node.area());
        }
        for id in &editor.chosen {
            if let Some(node) = board.node(id) {
                ring(self.area_now(node), "accent", 2.0);
            }
        }
        let carried = drag.is_some_and(|drag| matches!(drag.hold, Hold::Move { .. }));
        if let Some(node) = editor.only().filter(|_| !carried) {
            let area = self.area_now(node);
            handles(node, area);
            next(node, area);
            // The corner that resizes.
            let p = view.to_screen(area.right(), area.bottom());
            let corner = Rect::new(p.x - 5.0, p.y - 5.0, 10.0, 10.0);
            pen.corners(corner, [2.0; 4], ui::color("accent"), Some((ui::color("raised"), 1.5)));
        }
        if let Some(route) = editor.arrow().and_then(|edge| self.route(board, edge)) {
            line(&route, 4.0, 0.55, false);
            // Its two ends can be dragged to another shape.
            [route[0], route[route.len() - 1]].into_iter().for_each(|end| dot(end, "accent", "raised"));
        }
        let Some(drag) = drag else { return };
        match &drag.hold {
            Hold::Connect { from, .. } => {
                let Some(node) = board.node(&from.node) else { return };
                let side = if from.side.is_empty() { facing(node.area(), drag.now) } else { &from.side };
                let start = match from.row {
                    Some(row) => rules::row_anchor(node, row, side),
                    None => canvas::anchor(node.area(), side),
                };
                line(&canvas::route_between(start, side, drag.now, opposite(side), None), 2.0, 1.0, false);
                if let Some(to) = target(drag.now).filter(|to| to.id != node.id) {
                    ring(to.area(), "accent", 2.0);
                    if !to.is_frame() {
                        handles(to, to.area());
                    }
                }
            }
            Hold::Reconnect { edge, start } => {
                let Some(route) = board.edge(edge).and_then(|edge| self.route(board, edge)) else { return };
                let still = if *start { route[route.len() - 1] } else { route[0] };
                line(&[still, drag.now], 2.0, 1.0, true);
                if let Some(to) = target(drag.now) {
                    ring(to.area(), "accent", 2.0);
                }
            }
            Hold::Move { guides, join, into, .. } => {
                if let Some(group) = board.node(join) {
                    ring(group.area(), "accent", 2.0);
                }
                let into = into.as_ref().and_then(|id| board.edge(id));
                if let Some(route) = into.and_then(|edge| self.route(board, edge)) {
                    line(&route, 3.0, 1.0, false);
                }
                for guide in guides {
                    let (a, b) = match guide.upright {
                        true => (at(guide.at, guide.from), at(guide.at, guide.to)),
                        false => (at(guide.from, guide.at), at(guide.to, guide.at)),
                    };
                    let (a, b) = (view.to_screen(a.x, a.y), view.to_screen(b.x, b.y));
                    pen.fill("accent", a.x, a.y, (b.x - a.x).max(1.0), (b.y - a.y).max(1.0));
                }
            }
            Hold::Marquee(area) | Hold::Draw(area) => {
                let r = screen(*area);
                let wash = Rgb(ui::color("accent").0, ui::color("accent").1, ui::color("accent").2);
                to.push_opacity(0.12);
                pen.corners(r, [0.0; 4], wash, None);
                to.pop();
                to.append_border(&gsk::RoundedRect::from_rect(r.graphene(), 0.0), &[1.0; 4], &[wash.rgba(); 4]);
            }
            _ => {}
        }
    }

    // Pictures

    fn file_of(&self, board: &Board, node: &Node) -> Option<PathBuf> {
        match node.kind.as_str() {
            "image" if !node.image.is_empty() && !board.images.is_empty() => {
                Some(PathBuf::from(&board.images).join(&node.image))
            }
            "prototype" if !node.missing => Some(picture_file(&node.prototype_id)),
            _ => None,
        }
    }

    /// Reads the pictures of the page that aren't here yet, off the main thread.
    fn read_pictures(&self) {
        let files: Vec<PathBuf> =
            self.see(|e| e.board.nodes.iter().filter_map(|node| self.file_of(&e.board, node)).collect());
        // ponytail: the pictures of one page stay read while it is open; drop the far ones if a page of
        // many large ones takes too much memory.
        self.pictures.borrow_mut().retain(|file, _| files.contains(file));
        for file in files {
            if self.pictures.borrow().contains_key(&file) {
                continue;
            }
            self.pictures.borrow_mut().insert(file.clone(), None);
            let app = self.app.clone();
            glib::spawn_future_local(async move {
                let path = file.clone();
                let read = gio::spawn_blocking(move || gdk::Texture::from_filename(path).ok()).await;
                let (Ok(Some(picture)), Some(own)) = (read, design::sheet(&app)) else { return };
                if let Some(place) = own.pictures.borrow_mut().get_mut(&file) {
                    *place = Some(picture);
                }
                own.area.queue_draw();
            });
        }
    }

    /// A prototype's picture was taken anew.
    pub fn forget_picture(&self, prototype: &str) {
        self.pictures.borrow_mut().remove(&picture_file(prototype));
        self.read_pictures();
    }

    /// The whole page as a picture, twice as large as it is at 100 percent, less for a very large page.
    pub fn picture(&self) -> Option<gdk::Texture> {
        let designs = self.app.designs.borrow();
        let board = &designs.editor.board;
        let all = canvas::bounds(&board.nodes)?.grown(48.0);
        let scale = (6000.0 / all.width.max(all.height)).min(2.0);
        let (width, height) = (all.width * scale, all.height * scale);
        let to = gtk::Snapshot::new();
        let pen = Pen { at: self.area.upcast_ref(), to: &to };
        pen.fill("sunk", 0.0, 0.0, width, height);
        self.draw_page(&to, board, &[], View { scale, x: all.x, y: all.y }, width, height);
        let whole = Rect::new(0.0, 0.0, width, height).graphene();
        Some(self.area.native()?.renderer()?.render_texture(to.to_node()?, Some(&whole)))
    }

    // What is under the pointer

    /// What a press at a point means: a frame while no diagram is open, inside the open one the shape there.
    /// The open diagram's own ground is nothing.
    fn target_at<'a>(&self, board: &'a Board, p: Point) -> Option<&'a Node> {
        let level = self.level.borrow();
        board.hit(p.x, p.y).filter(|node| node.id != *level).map(|node| board.at_level(node, &level))
    }

    fn set_hover(&self, hover: Hover) {
        if *self.hover.borrow() != hover {
            self.hover.replace(hover);
            self.area.queue_draw();
        }
    }

    fn point(&self, screen: Point) {
        self.pointer.set(screen);
        if self.drag.borrow().is_some() || self.editing.borrow().is_some() {
            return;
        }
        let view = self.view.get();
        let p = view.to_canvas(screen.x, screen.y);
        let px = 1.0 / view.scale;
        let (hover, cursor) = self.see(|e| {
            let board = &e.board;
            let pointed = self.target_at(board, p);
            let last = self.hover.borrow().clone();
            // What the chosen shape and the one under the pointer show beside them: on the way out to an
            // arrow the shape stays the one.
            let near = [e.only().map(|node| node.id.clone()), last.id.clone()];
            if self.tool.get() == Tool::Select && view.scale >= WORDS {
                for id in near.iter().flatten() {
                    let Some(node) = board.node(id).filter(|node| rules::has_next(node)) else { continue };
                    let side = rules::SIDES.into_iter().find(|side| {
                        let on = rules::next_at(node.area(), side, NEXT_AWAY * px);
                        (p.x - on.x).hypot(p.y - on.y) <= NEXT_REACH * px
                    });
                    if side.is_some() {
                        return (Hover { id: Some(id.clone()), row: None, next: side }, Some("pointer"));
                    }
                    let around = node.area().grown((NEXT_AWAY + NEXT_REACH) * px);
                    if last.id.as_ref() == Some(id) && pointed.is_none() && around.holds(p.x, p.y) {
                        return (Hover { id: Some(id.clone()), ..Hover::default() }, None);
                    }
                }
            }
            if let Some(was) = last.id.as_ref().and_then(|id| board.node(id))
                && (rules::handle(was.area(), p, 10.0 * px).is_some()
                    || rules::row_handle(was, p, 10.0 * px).is_some_and(|(row, _)| last.row == Some(row)))
            {
                return (last, Some("crosshair"));
            }
            let row = pointed.and_then(|node| rules::row_at(node, p.y));
            let hover = Hover { id: pointed.map(|node| node.id.clone()), row, next: None };
            let corner = e.only().is_some_and(|node| rules::corner(node.area(), p, 8.0 * px));
            let cursor = match () {
                _ if corner => Some("nwse-resize"),
                _ if self.space.get() => Some("grab"),
                _ if self.tool.get() != Tool::Select => Some("crosshair"),
                _ => pointed.map(|_| "pointer"),
            };
            (hover, cursor)
        });
        self.set_hover(hover);
        self.area.set_cursor_from_name(cursor);
    }

    // The pointer

    fn press(&self, screen: Point, button: u32, mods: gdk::ModifierType) {
        self.end_text(true);
        self.focus();
        self.turn.set(self.turn.get() + 1);
        let view = self.view.get();
        let p = view.to_canvas(screen.x, screen.y);
        let (hold, pressed) = self.hold_at(p, button, mods, view);
        self.drag.replace(Some(Drag { hold, start: screen, now: p, view, moved: false, pressed }));
        design::unspot(&self.app);
        self.show();
    }

    /// What a press takes hold of, and what of the chosen things it was on.
    fn hold_at(&self, p: Point, button: u32, mods: gdk::ModifierType, view: View) -> (Hold, Option<String>) {
        // The middle button, and any drag while Space is held, pans wherever it is pressed.
        if button == 2 || self.space.get() {
            return (Hold::Pan, None);
        }
        let tool = self.tool.get();
        if !matches!(tool, Tool::Select | Tool::Arrow) {
            return (Hold::Draw(Area::between(p, p)), None);
        }
        let (px, shift) = (1.0 / view.scale, mods.contains(gdk::ModifierType::SHIFT_MASK));
        let mut designs = self.app.designs.borrow_mut();
        let editor = &mut designs.editor;
        let reach = 8.0 * px;
        if !shift && tool == Tool::Select {
            if let Some(node) = editor.only().filter(|node| rules::corner(node.area(), p, reach)) {
                return (Hold::Resize { id: node.id.clone(), area: node.area() }, None);
            }
            if let Some((edge, route)) = editor.arrow().and_then(|e| Some((e, self.route(&editor.board, e)?))) {
                for (start, end) in [(true, route[0]), (false, route[route.len() - 1])] {
                    if (end.x - p.x).abs() <= reach && (end.y - p.y).abs() <= reach {
                        return (Hold::Reconnect { edge: edge.id.clone(), start }, None);
                    }
                }
            }
            let hover = self.hover.borrow().id.clone();
            for node in [editor.only(), hover.and_then(|id| editor.board.node(&id))].into_iter().flatten() {
                let steps = rules::has_next(node);
                let on = rules::SIDES.into_iter().find(|side| {
                    let on = rules::next_at(node.area(), side, NEXT_AWAY * px);
                    steps && view.scale >= WORDS && (p.x - on.x).hypot(p.y - on.y) <= NEXT_REACH * px
                });
                if let Some(side) = on {
                    return (Hold::Connect { from: End::new(&node.id, side, None), next: true }, None);
                }
                if let Some((row, side)) = rules::row_handle(node, p, reach) {
                    return (Hold::Connect { from: End::new(&node.id, side, Some(row)), next: false }, None);
                }
                if let Some(side) = rules::handle(node.area(), p, reach) {
                    return (Hold::Connect { from: End::new(&node.id, side, None), next: steps }, None);
                }
            }
        }
        // A press outside the open diagram leaves it.
        let outside = editor.board.node(&self.level.borrow()).is_some_and(|open| !open.area().holds(p.x, p.y));
        if outside {
            self.level.borrow_mut().clear();
        }
        let pressed = self.target_at(&editor.board, p).map(|node| node.id.clone());
        match pressed {
            Some(id) if tool == Tool::Arrow => (Hold::Connect { from: End::new(&id, "", None), next: false }, None),
            None if tool == Tool::Arrow => (Hold::Done, None),
            Some(id) if shift => {
                editor.edge = None;
                match editor.chosen.iter().position(|one| *one == id) {
                    Some(at) => drop(editor.chosen.remove(at)),
                    None => editor.chosen.push(id),
                }
                (Hold::Done, None)
            }
            Some(id) => {
                let had = editor.chosen.contains(&id);
                if !had {
                    editor.select([id.clone()]);
                }
                editor.edge = None;
                let ids = editor.board.with_inside(&editor.chosen);
                let around = canvas::bounds(&editor.selected()).unwrap_or_default();
                let hold =
                    Hold::Move { ids, around, by: at(0.0, 0.0), guides: Vec::new(), join: String::new(), into: None };
                (hold, had.then_some(id))
            }
            None => {
                let edge = editor.board.edge_at(p.x, p.y, 6.0 * px).map(|edge| edge.id.clone());
                if edge.is_some() {
                    editor.select([]);
                    editor.edge = edge;
                    return (Hold::Done, None);
                }
                (Hold::Marquee(Area::between(p, p)), None)
            }
        }
    }

    fn drag_to(&self, screen: Point, mods: gdk::ModifierType) {
        self.pointer.set(screen);
        let mut held = self.drag.borrow_mut();
        let Some(drag) = held.as_mut() else { return };
        let (dx, dy) = (screen.x - drag.start.x, screen.y - drag.start.y);
        // A press that barely moves is a click, not a drag.
        if !drag.moved && dx.abs() < 4.0 && dy.abs() < 4.0 {
            return;
        }
        let begins = !drag.moved;
        drag.moved = true;
        let view = self.view.get();
        let p = view.to_canvas(screen.x, screen.y);
        drag.now = p;
        let start = drag.view.to_canvas(drag.start.x, drag.start.y);
        match &mut drag.hold {
            Hold::Pan => {
                let to = drag.view.moved(dx, dy);
                drop(held);
                return self.set_view(to);
            }
            Hold::Move { ids, around, by, guides, join, into } => {
                let designs = self.app.designs.borrow();
                let free = mods.contains(gdk::ModifierType::ALT_MASK);
                let to = at(p.x - start.x, p.y - start.y);
                (*by, *guides) = self.lined_up(&designs.editor.board, ids, *around, to, free);
                let editor = &designs.editor;
                let loose = self.level.borrow().is_empty() && editor.selected().iter().all(Node::joins);
                let held = around.moved(by.x, by.y);
                *join = if loose { rules::joining(&editor.board, held, ids) } else { String::new() };
                // One step that no arrow touches yet, held with its middle on an arrow, goes into it.
                let step = editor
                    .only()
                    .filter(|node| matches!(node.kind.as_str(), "shape" | "task"))
                    .filter(|node| editor.board.edges.iter().all(|edge| edge.from != node.id && edge.to != node.id));
                *into = step
                    .and_then(|_| editor.board.edge_at(held.mid_x(), held.mid_y(), 14.0 / view.scale))
                    .map(|edge| edge.id.clone());
            }
            Hold::Resize { id, area } => {
                let designs = self.app.designs.borrow();
                if let Some(node) = designs.editor.board.node(id) {
                    *area = rules::resized(node.area(), p);
                }
            }
            Hold::Marquee(area) | Hold::Draw(area) => *area = Area::between(start, p),
            _ => {}
        }
        if begins {
            self.bar.set_visible(false);
        }
        self.area.queue_draw();
    }

    /// How far a drag has its nodes: lined up with others, unless Alt is held.
    fn lined_up(&self, board: &Board, ids: &[String], around: Area, by: Point, free: bool) -> (Point, Vec<Guide>) {
        let round = |p: Point| at(p.x.round(), p.y.round());
        if free {
            return (round(by), Vec::new());
        }
        let (view, level) = (self.view.get(), self.level.borrow());
        let (width, height) = self.size();
        let shown = view.shown(width, height);
        let near = |node: &&Node| node.group == *level && !ids.contains(&node.id) && node.area().touches(&shown);
        let others: Vec<Area> = board.nodes.iter().filter(near).map(Node::area).collect();
        let held = around.moved(by.x, by.y);
        let within = if level.is_empty() { 6.0 } else { 5.0 } / view.scale;
        let (mut x, mut y, guides) = rules::snap(held, &others, within);
        // Inside a diagram what lines up with nothing keeps to steps of 4.
        if !level.is_empty() {
            if !guides.iter().any(|guide| guide.upright) {
                x = (held.x / 4.0).round() * 4.0 - held.x;
            }
            if !guides.iter().any(|guide| !guide.upright) {
                y = (held.y / 4.0).round() * 4.0 - held.y;
            }
        }
        (round(at(by.x + x, by.y + y)), guides)
    }

    /// Whether frames are in the air, for the page button: their names in a few words.
    pub fn carried(&self) -> Option<String> {
        let drag = self.drag.borrow();
        drag.as_ref().filter(|drag| drag.moved && matches!(drag.hold, Hold::Move { .. }))?;
        self.see(|e| match e.chosen.len() {
            1 => e.only().map(|node| node.short(28)),
            count => Some(format!("{count} items")),
        })
    }

    pub fn fade_held(&self, on: bool) {
        self.faded.set(on);
        self.area.queue_draw();
    }

    /// Chooses what is under a place of the sheet for its menu, unless it is chosen already; where that is
    /// on the page.
    pub fn choose_at(&self, screen: Point) -> Point {
        let p = self.view.get().to_canvas(screen.x, screen.y);
        let id = self.see(|e| self.target_at(&e.board, p).map(|node| node.id.clone()));
        if !id.as_ref().is_some_and(|id| self.see(|e| e.chosen.contains(id))) {
            self.edit(|e| e.select(id));
        }
        p
    }

    pub fn cancel(&self) -> bool {
        let had = self.drag.take().is_some();
        if had {
            self.show();
        }
        had
    }

    fn release(&self, mods: gdk::ModifierType) {
        let Some(drag) = self.drag.take() else { return };
        let store = self.app.store.clone();
        if !drag.moved {
            self.click(drag);
            return self.show();
        }
        match drag.hold {
            Hold::Pan | Hold::Done => {}
            Hold::Draw(area) => self.use_tool(None, Some(area)),
            Hold::Move { into: Some(edge), ids, by, .. } => {
                let to = self.see(|e| e.board.node(&ids[0]).map(|node| at(node.x + by.x, node.y + by.y)));
                if let Some(to) = to {
                    self.edit(|e| e.insert(&store, &edge, Some((&ids[0], to))));
                }
            }
            Hold::Move { ids, by, join, .. } => {
                self.edit(|e| {
                    let to: Vec<(String, Point)> = e
                        .board
                        .nodes
                        .iter()
                        .filter(|node| ids.contains(&node.id))
                        .map(|node| (node.id.clone(), at(node.x + by.x, node.y + by.y)))
                        .collect();
                    let joins = e.chosen.iter().filter(|_| !join.is_empty()).map(|id| (id.clone(), join.clone()));
                    let joins = joins.collect();
                    e.move_all(&store, &to, &joins, "Move")
                });
            }
            Hold::Resize { id, area } => {
                self.edit(|e| e.resize(&store, &id, area));
            }
            Hold::Reconnect { edge, start } => {
                let to = self.end_at(drag.now);
                if let Some(to) = to {
                    self.edit(|e| e.reconnect(&store, &edge, start, &to.node, &to.side));
                }
            }
            Hold::Connect { from, .. } => self.drop_arrow(from, drag.now),
            Hold::Marquee(area) => {
                let mut designs = self.app.designs.borrow_mut();
                let editor = &mut designs.editor;
                let level = self.level.borrow().clone();
                let mut inside = rules::marquee(editor.board.nodes.iter().filter(|node| node.group == level), area);
                if mods.contains(gdk::ModifierType::SHIFT_MASK) {
                    inside.extend(editor.chosen.iter().filter(|id| !inside.contains(id)).cloned().collect::<Vec<_>>());
                }
                editor.select(inside);
            }
        }
        self.show();
    }

    /// What an arrow let go at a point joins: the node, and the dot of its side or the row under it.
    fn end_at(&self, p: Point) -> Option<End> {
        let reach = 14.0 / self.view.get().scale;
        self.see(|e| {
            let node = self.target_at(&e.board, p)?;
            let side = rules::handle(node.area(), p, reach).filter(|_| !node.is_frame()).unwrap_or("");
            Some(End::new(&node.id, side, rules::row_at(node, p.y)))
        })
    }

    /// An arrow let go on a node joins it; on empty space it makes the next one there, open for typing.
    fn drop_arrow(&self, from: End, p: Point) {
        let store = self.app.store.clone();
        let to = self.end_at(p);
        self.used();
        if let Some(to) = to {
            if to.node != from.node {
                self.edit(|e| e.connect(&store, from, to));
            }
            return;
        }
        let made = self.edit(|e| {
            let node = e.board.node(&from.node)?;
            let side = if from.side.is_empty() { facing(node.area(), p).to_string() } else { from.side.clone() };
            let group = node.group.clone();
            e.connect_new(&store, &from.node, &side, p, &group)
        });
        if let Some(made) = made {
            self.begin_text(&made, None);
        }
    }

    fn click(&self, drag: Drag) {
        let now = glib::monotonic_time();
        let (then, place) = self.clicked.replace((now, drag.start));
        let near = (drag.start.x - place.x).hypot(drag.start.y - place.y) < 6.0;
        let twice = gtk::Settings::default().map_or(400, |settings| settings.gtk_double_click_time());
        let double = near && now - then < i64::from(twice) * 1000;
        match &drag.hold {
            Hold::Pan => return,
            Hold::Draw(_) => return self.use_tool(Some(drag.now), None),
            Hold::Connect { from, next: true } => return self.add_next(&from.node.clone(), &from.side.clone()),
            _ => {}
        }
        if double && self.tool.get() == Tool::Select && !matches!(drag.hold, Hold::Resize { .. }) {
            self.clicked.set((0, drag.start));
            return self.double_click(drag.now);
        }
        // A click on a diagram that is chosen already opens it, at the shape under the pointer.
        let opens = drag
            .pressed
            .as_ref()
            .filter(|id| self.see(|e| e.chosen.len() == 1 && e.board.node(id).is_some_and(Node::is_diagram)));
        if let Some(id) = opens {
            self.level.replace(id.clone());
            self.entered.set(now);
            let inside = self.see(|e| self.target_at(&e.board, drag.now).map(|node| node.id.clone()));
            self.app.designs.borrow_mut().editor.select(inside);
            return self.say("Editing the diagram. The arrows beside a step add the next one. Escape leaves it.");
        }
        let mut designs = self.app.designs.borrow_mut();
        if let Some(id) = drag.pressed {
            designs.editor.select([id]);
        } else if matches!(drag.hold, Hold::Marquee(_)) {
            designs.editor.select([]);
        }
    }

    /// Opens what it is on: a prototype's page, a diagram in place, a task, a shape's text, an arrow's label.
    /// On empty space it adds a text there.
    fn double_click(&self, p: Point) {
        let level = self.level.borrow().clone();
        let (node, blank, edge) = self.see(|e| {
            let node = self.target_at(&e.board, p);
            let frame = node.filter(|node| node.is_diagram()).or(e.board.node(&level));
            let blank = frame
                .filter(|frame| frame.area().holds(p.x, p.y) && !e.board.nodes.iter().any(|one| one.group == frame.id));
            let edge = e.board.edge_at(p.x, p.y, 6.0 / self.view.get().scale);
            (node.cloned(), blank.cloned(), edge.map(|edge| edge.id.clone()))
        });
        // The first step, or table, of a diagram with nothing in it.
        if let Some(blank) = blank {
            let kind = if design::is_er(&self.app, &blank) { "table" } else { "shape" };
            self.level.replace(blank.id);
            self.add_new(kind, "", Some(p), None);
        } else if let Some(node) = node {
            self.open(&node);
        } else if let Some(edge) = edge {
            self.begin_label(&edge);
        } else if glib::monotonic_time() - self.entered.get() > 700_000 {
            self.add_new("text", "", Some(p), None);
        }
    }

    pub fn open(&self, node: &Node) {
        match node.kind.as_str() {
            "prototype" if !node.missing => self.app.open_design(&node.prototype),
            "group" => self.enter(node),
            "task" if !node.missing => self.app.select(Some(node.task_id.clone())),
            "prototype" | "task" => {}
            _ => self.begin_text(&node.id, None),
        }
    }

    /// Opens a diagram in place: the view glides to it, and a press means the shapes in it.
    fn enter(&self, group: &Node) {
        self.level.replace(group.id.clone());
        self.app.designs.borrow_mut().editor.select([]);
        let (width, height) = self.size();
        self.glide_to(View::fit(Some(group.area()), width, height, 1.0));
        self.show();
        self.say(&format!("Editing {}. Escape leaves it.", group.short(60)));
    }

    // Adding

    /// Where a new node of this size goes without a place of its own: the middle of the view, right of what is
    /// there already.
    pub fn free_spot(&self, width: f64, height: f64) -> Point {
        let (wide, high) = self.size();
        let middle = self.view.get().to_canvas(wide / 2.0, high / 2.0);
        let mut to = Area::new((middle.x - width / 2.0).round(), (middle.y - height / 2.0).round(), width, height);
        let level = self.level.borrow().clone();
        self.see(|e| {
            if let Some(open) = e.board.node(&level) {
                let (left, top) = (open.x + 24.0, open.y + 24.0);
                to.x = to.x.clamp(left, (open.area().right() - 24.0 - width).max(left));
                to.y = to.y.clamp(top, (open.area().bottom() - 24.0 - height).max(top));
            }
            let gap = if level.is_empty() { 80.0 } else { 24.0 };
            let taken = |to: &Area| {
                let there = e.board.nodes.iter().filter(|node| node.group == level).map(Node::area);
                there.into_iter().find(|area| area.grown(8.0).touches(to))
            };
            while let Some(area) = taken(&to) {
                to.x = area.right() + gap;
            }
        });
        at(to.x, to.y)
    }

    /// A new shape, text, table, or note: at a point (its middle), as large as a dragged box, or where there is
    /// room. Over a diagram it goes into it, and the diagram is open from then on.
    pub fn add_new(&self, kind: &str, shape: &str, middle: Option<Point>, drawn: Option<Area>) {
        let (width, height) = match (kind, shape) {
            ("table", _) => (220.0, 120.0),
            ("text", "note") => (160.0, 104.0),
            ("text", _) => (120.0, 32.0),
            (_, "diamond") => (164.0, 96.0),
            _ => (164.0, 64.0),
        };
        let place = match (drawn, middle) {
            (Some(area), _) => at(area.x, area.y),
            (_, Some(p)) => at((p.x - width / 2.0).round(), (p.y - height / 2.0).round()),
            _ => self.free_spot(width, height),
        };
        let area = drawn.unwrap_or(Area::new(place.x, place.y, width, height));
        let level = self.level.borrow().clone();
        let group = match () {
            _ if !level.is_empty() => level,
            _ if shape == "note" => String::new(),
            _ => self.see(|e| rules::joining(&e.board, area, &[])),
        };
        let (store, size) = (self.app.store.clone(), drawn.map(|area| (area.width, area.height)));
        let Some(id) = self.edit(|e| e.add_at(&store, kind, shape, place, size, &group)) else { return };
        self.level.replace(group);
        self.show_chosen();
        self.begin_text(&id, None);
    }

    /// The next step of a flow, open for typing.
    fn add_next(&self, from: &str, side: &str) {
        self.hover.borrow_mut().next = None;
        let store = self.app.store.clone();
        let Some(id) = self.edit(|e| e.add_next(&store, from, side)) else { return };
        self.show_chosen();
        self.begin_text(&id, None);
    }

    /// A step in the middle of an arrow, open for typing.
    pub fn insert(&self, edge: &str) {
        let store = self.app.store.clone();
        let Some(id) = self.edit(|e| e.insert(&store, edge, None)) else { return };
        self.show_chosen();
        self.begin_text(&id, None);
    }

    pub fn pick_tool(&self, tool: Tool, held: bool) {
        self.tool.set(tool);
        self.held.set(held && tool != Tool::Select);
        self.arrow_from.take();
        design::show_tool(&self.app);
        self.focus();
        if let Some((_, _, name, _, _)) = TOOLS.iter().find(|(one, ..)| *one == tool && tool != Tool::Select) {
            let name = name.split(' ').next().unwrap_or("");
            self.say(&match tool {
                Tool::Arrow => "Arrow. Choose what it starts from and press Enter.".to_string(),
                _ => format!("{name}. Press Enter to add it, or click where it goes."),
            });
        }
        self.area.queue_draw();
    }

    /// After one use the tool is Select again, unless it was held.
    fn used(&self) {
        self.arrow_from.take();
        if !self.held.get() {
            self.tool.set(Tool::Select);
            design::show_tool(&self.app);
        }
    }

    pub fn arrow_started(&self) -> bool {
        self.arrow_from.borrow().is_some()
    }

    fn use_tool(&self, p: Option<Point>, drawn: Option<Area>) {
        let tool = self.tool.get();
        // With the keyboard, into the diagram that is chosen.
        if p.is_none() && drawn.is_none() && self.level.borrow().is_empty() {
            let chosen = self.see(|e| e.only().filter(|node| node.is_diagram()).map(|node| node.id.clone()));
            self.level.replace(chosen.unwrap_or_default());
        }
        self.used();
        let (kind, shape) = match tool {
            Tool::Table => ("table", ""),
            Tool::Text => ("text", ""),
            Tool::Choice => ("shape", "diamond"),
            _ => ("shape", ""),
        };
        self.add_new(kind, shape, p, drawn);
    }

    // The text over a node

    pub fn begin_text(&self, id: &str, typed: Option<char>) {
        let Some((node, text)) = self.see(|e| {
            let node = e.board.node(id)?;
            Some((node.clone(), rules::text_of(node)?))
        }) else {
            return;
        };
        self.open_text((id.to_string(), false), &text, typed.filter(|_| !node.is_diagram()));
        if node.kind == "table" {
            self.field
                .set_tooltip_text(Some("The table's name, then a line for each column: name, type, and pk or fk"));
        }
    }

    pub fn begin_label(&self, edge: &str) {
        if let Some(text) = self.see(|e| e.board.edge(edge).map(|edge| edge.label.clone())) {
            self.open_text((edge.to_string(), true), &text, None);
        }
    }

    fn open_text(&self, what: (String, bool), text: &str, typed: Option<char>) {
        self.end_text(true);
        self.editing.replace(Some(what));
        let buffer = self.field.buffer();
        buffer.set_text(&typed.map_or(text.to_string(), String::from));
        self.field.set_tooltip_text(None);
        self.bar.set_visible(false);
        self.place_field();
        self.field.set_visible(true);
        self.field.grab_focus();
        if typed.is_none() {
            buffer.select_range(&buffer.start_iter(), &buffer.end_iter());
        } else {
            buffer.place_cursor(&buffer.end_iter());
        }
        self.area.queue_draw();
    }

    /// Where the open text belongs: over its node, over a diagram's name, or on an arrow's middle.
    fn place_field(&self) {
        let editing = self.editing.borrow();
        let Some((id, arrow)) = editing.as_ref() else { return };
        let (view, (wide, high)) = (self.view.get(), self.size());
        let place = self.see(|e| {
            if *arrow {
                let middle = canvas::middle(&self.route(&e.board, e.board.edge(id)?)?);
                let p = view.to_screen(middle.x, middle.y);
                return Some((p.x - 90.0, p.y - 18.0, 180.0, 36.0));
            }
            let node = e.board.node(id)?;
            let p = view.to_screen(node.x, node.y);
            if node.is_diagram() {
                return Some((p.x, p.y - 34.0, 220.0, 32.0));
            }
            let least = if node.kind == "table" { (260.0, 140.0) } else { (220.0, 64.0) };
            Some((p.x, p.y, (node.width * view.scale).max(least.0), (node.height * view.scale).max(least.1)))
        });
        let Some((x, y, width, height)) = place else { return };
        let width = width.min((wide - 16.0).max(120.0));
        self.field.set_size_request(width as i32, height.min(320.0) as i32);
        self.field.set_margin_start(x.clamp(8.0, (wide - width - 8.0).max(8.0)) as i32);
        self.field.set_margin_top(y.clamp(8.0, (high - height - 8.0).max(8.0)) as i32);
    }

    /// Closes the open text, saved or as it was.
    pub fn end_text(&self, save: bool) {
        let Some((id, arrow)) = self.editing.take() else { return };
        let buffer = self.field.buffer();
        let text = buffer.text(&buffer.start_iter(), &buffer.end_iter(), false).to_string();
        self.app.let_go(&self.field);
        self.field.set_visible(false);
        if !save {
            return self.show();
        }
        let store = self.app.store.clone();
        self.edit(|e| {
            if arrow {
                e.select([]);
                e.edge = Some(id);
                let label = text.trim().to_string();
                e.set_edge(&store, "Edit label", |edge| Edge { label, ..edge.clone() })
            } else {
                e.set_text(&store, &id, &text)
            }
        });
    }

    /// The keys of the open text. In a box Enter saves and Shift+Enter is a new line; Ctrl+Enter goes on with
    /// the next box to the right, and Tab with one below. A longer text saves with Ctrl+Enter.
    fn text_key(&self, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        let Some((id, arrow)) = self.editing.borrow().clone() else { return glib::Propagation::Proceed };
        let (ctrl, shift) =
            (mods.contains(gdk::ModifierType::CONTROL_MASK), mods.contains(gdk::ModifierType::SHIFT_MASK));
        let kind = self.see(|e| e.board.node(&id).map(|node| node.kind.clone())).unwrap_or_default();
        let enter = matches!(key, Key::Return | Key::KP_Enter);
        let step = !arrow && kind == "shape";
        let next = step && ((enter && ctrl) || (key == Key::Tab && !shift));
        // An arrow's label and a diagram's name are one line.
        let line = arrow || step || kind == "group";
        let saves = next || (enter && !shift && (ctrl || line));
        if !saves && key != Key::Escape {
            return glib::Propagation::Proceed;
        }
        self.end_text(saves);
        self.focus();
        if next {
            self.add_next(&id, if key == Key::Tab { "bottom" } else { "right" });
        }
        glib::Propagation::Stop
    }

    // The bar of what is chosen

    /// Builds the bar again when the choice or its looks changed, and puts it at it.
    fn refresh_bar(&self) {
        let moving = self.drag.borrow().as_ref().is_some_and(|drag| drag.moved);
        let (key, none) = self.see(|e| {
            let looks: Vec<_> =
                e.selected().iter().map(|n| (n.id.clone(), n.kind.clone(), n.shape.clone(), n.color.clone())).collect();
            (format!("{looks:?}{:?}", e.arrow()), looks.is_empty() && e.edge.is_none())
        });
        if none || moving || self.editing.borrow().is_some() {
            self.app.let_go(&self.bar);
            return self.bar.set_visible(false);
        }
        if *self.bar_key.borrow() != key {
            self.app.let_go(&self.bar);
            ui::clear(&self.bar);
            self.bar.append(&design::choice_bar(&self.app));
            self.bar_key.replace(key);
        }
        self.bar.set_visible(true);
        self.place_bar();
    }

    fn place_bar(&self) {
        if !self.bar.is_visible() {
            return;
        }
        const TOOLS: f64 = 66.0;
        let place = self.see(|e| {
            let nodes = e.selected();
            let area = canvas::bounds(&nodes).or_else(|| {
                let middle = canvas::middle(&self.route(&e.board, e.arrow()?)?);
                Some(Area::new(middle.x, middle.y, 0.0, 0.0))
            })?;
            let frame = nodes.iter().any(Node::is_frame);
            Some((area, frame, nodes.len() == 1, nodes.len() == 1 && rules::has_next(&nodes[0])))
        });
        let Some((area, frame, one, steps)) = place else { return };
        let ((width, height), view) = (self.size(), self.view.get());
        let (_, wide, _, _) = self.bar.measure(gtk::Orientation::Horizontal, -1);
        let (_, high, _, _) = self.bar.measure(gtk::Orientation::Vertical, -1);
        // Its margins are where it is: they are not its size.
        let wide = f64::from(wide - self.bar.margin_start());
        let high = f64::from(high - self.bar.margin_top());
        let (top, bottom) = (view.to_screen(area.x, area.y), view.to_screen(area.right(), area.bottom()));
        // Past the arrows that add the next step; over a frame its name comes first.
        let under = bottom.y + if steps { NEXT_AWAY + 18.0 } else { 8.0 };
        let over = top.y
            - high
            - if frame {
                30.0
            } else if steps {
                NEXT_AWAY + 20.0
            } else {
                10.0
            };
        let y = match frame && one {
            true if under + high <= height - TOOLS => under,
            true => over,
            false if over >= 8.0 => over,
            false => under,
        };
        let x = ((top.x + bottom.x - wide) / 2.0).clamp(8.0, (width - wide - 8.0).max(8.0));
        self.bar.set_margin_start(x as i32);
        self.bar.set_margin_top(y.clamp(8.0, (height - TOOLS - high).max(8.0)) as i32);
    }

    // The keyboard

    pub fn focus(&self) {
        if let Some(voices) = self.voices.get().filter(|voices| !voices.have_it()) {
            voices.grab();
        }
    }

    fn say(&self, words: &str) {
        if let Some(voices) = self.voices.get() {
            voices.say(words);
        }
    }

    /// Whether a letter is text: one shape or note is chosen. Else a letter picks a tool.
    fn takes_letters(&self) -> bool {
        self.tool.get() == Tool::Select
            && self.see(|e| e.only().is_some_and(|node| matches!(node.kind.as_str(), "shape" | "text")))
    }

    fn on_key(&self, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        let ctrl = mods.contains(gdk::ModifierType::CONTROL_MASK);
        let shift = mods.contains(gdk::ModifierType::SHIFT_MASK);
        if mods.contains(gdk::ModifierType::ALT_MASK) {
            return glib::Propagation::Proceed;
        }
        let store = self.app.store.clone();
        let (has, edge) = self.see(|e| (!e.chosen.is_empty(), e.edge.clone()));
        let only = self.see(|e| e.only().cloned());
        let side = match key {
            Key::Left => Some(("left", -1.0, 0.0)),
            Key::Right => Some(("right", 1.0, 0.0)),
            Key::Up => Some(("top", 0.0, -1.0)),
            Key::Down => Some(("bottom", 0.0, 1.0)),
            _ => None,
        };
        if let Some((side, x, y)) = side {
            // Ctrl with an arrow key adds the next step that way.
            if let Some(node) = only.filter(|node| ctrl && rules::has_next(node)) {
                self.add_next(&node.id, side);
            } else if ctrl {
                return glib::Propagation::Proceed;
            } else if has {
                let by = if shift { 20.0 } else { 4.0 };
                self.edit(|e| e.nudge(&store, x * by, y * by));
            } else {
                self.look(self.view.get().moved(-x * 80.0, -y * 80.0));
            }
            return glib::Propagation::Stop;
        }
        if ctrl {
            match key.to_lower() {
                Key::z => self.step(!shift),
                Key::y => self.step(false),
                Key::d => drop(self.edit(|e| e.duplicate(&store))),
                Key::g if shift => drop(self.edit(|e| e.ungroup(&store))),
                Key::g => drop(self.edit(|e| e.group(&store))),
                Key::x if has => {
                    self.app.designs.borrow_mut().editor.cut();
                    self.say("Cut. Paste it on another page.");
                }
                Key::v => design::paste(&self.app, None),
                Key::a => {
                    let level = self.level.borrow().clone();
                    self.edit(|e| {
                        let all = e.board.nodes.iter().filter(|node| node.group == level).map(|node| node.id.clone());
                        let all: Vec<String> = all.collect();
                        e.select(all);
                    });
                }
                _ => return glib::Propagation::Proceed,
            }
            return glib::Propagation::Stop;
        }
        match key {
            Key::space => {
                self.space.set(true);
                self.area.set_cursor_from_name(Some("grab"));
            }
            Key::Delete | Key::BackSpace if has || edge.is_some() => drop(self.edit(|e| e.delete(&store))),
            // One step out at a time: the drag, the tool, what is chosen, the open diagram.
            Key::Escape => {
                if self.cancel() {
                } else if self.tool.get() != Tool::Select {
                    self.pick_tool(Tool::Select, false);
                } else if has || edge.is_some() {
                    self.edit(|e| e.select([]));
                } else if !self.level.borrow().is_empty() {
                    let left = self.level.take();
                    let outer = self.see(|e| e.board.node(&left).map(|node| node.group.clone()));
                    self.level.replace(outer.unwrap_or_default());
                    self.edit(|e| e.select([left]));
                } else {
                    return glib::Propagation::Proceed;
                }
            }
            Key::Return | Key::KP_Enter if self.tool.get() == Tool::Arrow => {
                let Some(node) = only else { return glib::Propagation::Stop };
                let from = self.arrow_from.borrow().clone().filter(|from| *from != node.id);
                match from {
                    None => {
                        self.arrow_from.replace(Some(node.id));
                        design::show_tool(&self.app);
                        self.say("Now choose what it points to and press Enter.");
                    }
                    Some(from) => {
                        self.edit(|e| e.connect(&store, End::new(&from, "", None), End::new(&node.id, "", None)));
                        self.used();
                    }
                }
            }
            Key::Return | Key::KP_Enter if self.tool.get() != Tool::Select => self.use_tool(None, None),
            Key::F2 if only.is_some() => self.begin_text(&only.map(|node| node.id).unwrap_or_default(), None),
            Key::Return | Key::KP_Enter | Key::F2 => match (only, edge) {
                (Some(node), _) => self.open(&node),
                (_, Some(edge)) => self.begin_label(&edge),
                _ => return glib::Propagation::Proceed,
            },
            Key::plus | Key::equal | Key::KP_Add => self.zoom(View::STEP),
            Key::minus | Key::underscore | Key::KP_Subtract => self.zoom(1.0 / View::STEP),
            Key::Home | Key::exclam => self.fit(),
            Key::Menu => design::menu(&self.app, None),
            Key::Tab | Key::ISO_Left_Tab => return stop(self.tab(shift || key == Key::ISO_Left_Tab)),
            _ if self.takes_letters() => {
                let Some(letter) = key.to_unicode().filter(|letter| !letter.is_control() && !letter.is_whitespace())
                else {
                    return glib::Propagation::Proceed;
                };
                self.begin_text(&only.map(|node| node.id).unwrap_or_default(), Some(letter));
            }
            Key::_1 => self.zoom(1.0 / self.scale()),
            Key::i | Key::I => design::pick_image(&self.app),
            _ => match TOOLS.iter().find(|(.., own)| *own == key.to_lower()) {
                Some((tool, ..)) => self.pick_tool(*tool, false),
                None => return glib::Propagation::Proceed,
            },
        }
        glib::Propagation::Stop
    }

    /// Tab goes through the frames in reading order, or through what is in the open diagram; past the last one
    /// it leaves the canvas.
    fn tab(&self, back: bool) -> bool {
        let level = self.level.borrow().clone();
        let next = self.see(|e| {
            let selected = e.chosen.first().map(String::as_str);
            let node = e.board.next(selected, if back { -1 } else { 1 }, &level)?;
            Some((node.id.clone(), node.area(), e.board.reads(node)))
        });
        self.app.designs.borrow_mut().editor.select(next.as_ref().map(|(id, ..)| id.clone()));
        if let Some((_, area, reads)) = &next {
            self.bring_out(*area);
            self.say(reads);
        }
        self.show();
        next.is_some()
    }

    /// What a test run shows (`TAVLANE_PAGE`): a frame chosen, or one in the air beside another.
    pub fn test_state(&self, state: &str) {
        let frames: Vec<Node> = self.see(|e| e.board.nodes.iter().filter(|node| node.is_frame()).cloned().collect());
        let Some(frame) = frames.last() else { return };
        self.app.designs.borrow_mut().editor.select([frame.id.clone()]);
        if state == "design-drag" {
            let other = &frames[0];
            let by = at(24.0, other.y - frame.y);
            let guide = Guide { upright: false, at: other.y, from: other.x, to: frame.area().right() + 24.0 };
            let ids = self.see(|e| e.board.with_inside(&e.chosen));
            let hold =
                Hold::Move { ids, around: frame.area(), by, guides: vec![guide], join: String::new(), into: None };
            let view = self.view.get();
            let start = at(0.0, 0.0);
            self.drag.replace(Some(Drag { hold, start, now: start, view, moved: true, pressed: None }));
        }
        if state == "diagram" || state == "diagram-text" {
            let flow = frames.iter().find(|node| node.is_diagram()).unwrap_or(frame).clone();
            self.enter(&flow);
            let step = self.see(|e| e.board.nodes.iter().filter(|n| n.group == flow.id).nth(1).map(|n| n.id.clone()));
            self.app.designs.borrow_mut().editor.select(step.clone());
            if let Some(step) = step.filter(|_| state == "diagram-text") {
                self.show();
                return self.begin_text(&step, None);
            }
        }
        self.show();
    }
}

pub fn build(app: &A) -> Rc<Sheet> {
    let sheet = Rc::new_cyclic(|own: &std::rc::Weak<Sheet>| {
        let own = own.clone();
        Sheet {
            app: app.clone(),
            root: gtk::Overlay::new(),
            area: Line::new((0, 0), move |_, to| {
                own.upgrade().inspect(|own| own.draw(to));
            }),
            voices: OnceCell::new(),
            bar: ui::hbox(0),
            bar_key: RefCell::default(),
            field: gtk::TextView::new(),
            editing: RefCell::default(),
            view: Cell::new(View { scale: 1.0, x: 0.0, y: 0.0 }),
            placed: RefCell::new("-".into()),
            level: RefCell::default(),
            tool: Cell::default(),
            held: Cell::default(),
            arrow_from: RefCell::default(),
            hover: RefCell::default(),
            drag: RefCell::default(),
            space: Cell::default(),
            faded: Cell::default(),
            pointer: Cell::default(),
            clicked: Cell::default(),
            entered: Cell::default(),
            turn: Cell::default(),
            glide: RefCell::default(),
            arriving: RefCell::default(),
            pictures: RefCell::default(),
        }
    });
    let own = Rc::downgrade(&sheet);
    let key = move |key, mods| own.upgrade().map_or(glib::Propagation::Proceed, |own| own.on_key(key, mods));
    let own = Rc::downgrade(&sheet);
    let voices = Voices::new("Design page", key, move |_| {
        own.upgrade().inspect(|own| own.area.queue_draw());
    });
    let up = gtk::EventControllerKey::new();
    let own = Rc::downgrade(&sheet);
    up.connect_key_released(move |_, key, _, _| {
        if let Some(own) = own.upgrade().filter(|_| key == gdk::Key::space) {
            own.space.set(false);
            own.point(own.pointer.get());
        }
    });
    voices.root.add_controller(up);
    let whole = ui::vbox(0);
    whole.append(&voices.root);
    let _ = sheet.voices.set(voices);
    sheet.area.set_hexpand(true);
    sheet.area.set_vexpand(true);
    whole.append(&sheet.area);
    sheet.root.set_child(Some(&whole));
    // Tells the size as it changes: the drawing has no scroller that would.
    let sizes = gtk::DrawingArea::new();
    sizes.set_can_target(false);
    let own = Rc::downgrade(&sheet);
    sizes.connect_resize(move |_, _, _| {
        let own = own.clone();
        glib::idle_add_local_once(move || {
            if let Some(own) = own.upgrade() {
                own.place();
                own.set_view(own.view.get());
            }
        });
    });
    sheet.root.add_overlay(&sizes);

    sheet.bar.add_css_class("ob-float");
    sheet.bar.set_halign(gtk::Align::Start);
    sheet.bar.set_valign(gtk::Align::Start);
    sheet.bar.set_visible(false);
    sheet.root.add_overlay(&sheet.bar);

    let field = &sheet.field;
    field.add_css_class("ob-notes");
    field.add_css_class("ob-canvas-text");
    field.set_wrap_mode(gtk::WrapMode::WordChar);
    field.set_accepts_tab(false);
    field.set_halign(gtk::Align::Start);
    field.set_valign(gtk::Align::Start);
    field.set_visible(false);
    field.update_property(&[gtk::accessible::Property::Label("Text")]);
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let own = Rc::downgrade(&sheet);
    keys.connect_key_pressed(move |_, key, _, mods| {
        own.upgrade().map_or(glib::Propagation::Proceed, |own| own.text_key(key, mods))
    });
    field.add_controller(keys);
    let left = gtk::EventControllerFocus::new();
    let own = Rc::downgrade(&sheet);
    left.connect_leave(move |_| {
        // Not when the window lost the keyboard: the caret comes back with it.
        if let Some(own) = own.upgrade().filter(|own| own.app.win.is_active()) {
            own.end_text(true);
        }
    });
    field.add_controller(left);
    sheet.root.add_overlay(field);
    point(&sheet);
    sheet
}

fn point(sheet: &Rc<Sheet>) {
    let drag = gtk::GestureDrag::new();
    drag.set_button(0);
    let own = Rc::downgrade(sheet);
    drag.connect_drag_begin(move |gesture, x, y| {
        let Some(own) = own.upgrade() else { return };
        let button = gesture.current_button();
        if button > 2 {
            gesture.set_state(gtk::EventSequenceState::Denied);
            return;
        }
        gesture.set_state(gtk::EventSequenceState::Claimed);
        own.press(at(x, y), button, gesture.current_event_state());
    });
    let own = Rc::downgrade(sheet);
    drag.connect_drag_update(move |gesture, dx, dy| {
        let (Some(own), Some((x, y))) = (own.upgrade(), gesture.start_point()) else { return };
        own.drag_to(at(x + dx, y + dy), gesture.current_event_state());
        design::over_pages(&own.app, at(x + dx, y + dy));
    });
    let own = Rc::downgrade(sheet);
    drag.connect_drag_end(move |gesture, _, _| {
        let Some(own) = own.upgrade() else { return };
        // Let go over the pages: on one it goes there, beside them it stays.
        match design::end_over_pages(&own.app) {
            Some(page) => {
                own.cancel();
                if let Some(page) = page {
                    design::move_to(&own.app, &page);
                }
            }
            None => own.release(gesture.current_event_state()),
        }
    });
    let own = Rc::downgrade(sheet);
    drag.connect_cancel(move |_, _| {
        if let Some(own) = own.upgrade() {
            design::end_over_pages(&own.app);
            own.cancel();
        }
    });
    sheet.area.add_controller(drag);
    // Escape puts back what is in the air, wherever the keyboard is.
    let own = Rc::downgrade(sheet);
    ui::on_escape(&sheet.app.win, &sheet.root, move || {
        let Some(own) = own.upgrade() else { return false };
        design::end_over_pages(&own.app);
        own.cancel()
    });

    let motion = gtk::EventControllerMotion::new();
    let own = Rc::downgrade(sheet);
    motion.connect_motion(move |_, x, y| {
        own.upgrade().inspect(|own| own.point(at(x, y)));
    });
    let own = Rc::downgrade(sheet);
    motion.connect_leave(move |_| {
        own.upgrade().inspect(|own| own.set_hover(Hover::default()));
    });
    sheet.area.add_controller(motion);
    let own = Rc::downgrade(sheet);
    ui::on_right_click(&sheet.area, move |x, y| {
        let Some(own) = own.upgrade() else { return };
        own.end_text(true);
        own.focus();
        design::menu(&own.app, Some(at(x, y)));
    });

    let wheel = gtk::EventControllerScroll::new(gtk::EventControllerScrollFlags::BOTH_AXES);
    let own = Rc::downgrade(sheet);
    wheel.connect_scroll(move |wheel, dx, dy| {
        let Some(own) = own.upgrade() else { return glib::Propagation::Proceed };
        let mods = wheel.current_event_state();
        let smooth = wheel.unit() == gdk::ScrollUnit::Surface;
        if mods.contains(gdk::ModifierType::CONTROL_MASK) {
            let p = own.pointer.get();
            let by = if smooth { dy / 40.0 } else { dy };
            own.look(own.view.get().zoomed_at(p.x, p.y, View::STEP.powf(-by)));
            return glib::Propagation::Stop;
        }
        let step = if smooth { 1.0 } else { 60.0 };
        let (dx, dy) = if mods.contains(gdk::ModifierType::SHIFT_MASK) && dx == 0.0 { (dy, 0.0) } else { (dx, dy) };
        own.look(own.view.get().moved(-dx * step, -dy * step));
        glib::Propagation::Stop
    });
    sheet.area.add_controller(wheel);
    let pinch = gtk::GestureZoom::new();
    let from = Rc::new(Cell::new(None));
    let (own, begins) = (Rc::downgrade(sheet), from.clone());
    pinch.connect_begin(move |_, _| {
        own.upgrade().inspect(|own| begins.set(Some(own.view.get())));
    });
    let own = Rc::downgrade(sheet);
    pinch.connect_scale_changed(move |pinch, scale| {
        let (Some(own), Some(view), Some((x, y))) = (own.upgrade(), from.get(), pinch.bounding_box_center()) else {
            return;
        };
        own.look(view.zoomed_at(x, y, scale));
    });
    sheet.area.add_controller(pinch);

    let drop = gtk::DropTarget::new(gdk::FileList::static_type(), gdk::DragAction::COPY);
    let own = Rc::downgrade(sheet);
    drop.connect_drop(move |_, value, x, y| {
        let (Ok(files), Some(own)) = (value.get::<gdk::FileList>(), own.upgrade()) else { return false };
        let p = own.view.get().to_canvas(x, y);
        let files = files.files().iter().filter_map(|file| file.path()).collect();
        design::take_files(&own.app, files, Some(at(p.x.round(), p.y.round())));
        true
    });
    sheet.area.add_controller(drop);
}

/// How long a frame waits over the page button before the pages show.
pub const WAITS: Duration = Duration::from_millis(250);
