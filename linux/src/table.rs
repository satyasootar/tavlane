//! The Table: a line a task and a column a field, for changing many of them by keyboard. The rows are two
//! `gtk::ListView`s that share one way down, the first column and the others, so only the ones near the view
//! exist. A row is one drawing that asks for its task by its place, so a sort or a change only draws again.
//! The active cell is state: an edge laid over the rows shows it, and `voices` have the keyboard.
//! `spreadsheet.rs` has the rules.

use std::cell::{Cell, OnceCell, RefCell};
use std::rc::Rc;

use gtk::prelude::*;
use gtk::subclass::prelude::ObjectSubclassIsExt;
use gtk::{gdk, gio, glib, graphene, pango};
use gtk4 as gtk;
use tavlane_core::{Priority, TaskItem, TaskStatus};

use crate::picks::Pick;
use crate::spreadsheet::{self, Choices, Column, Names};
use crate::ui::{self, Glyph};
use crate::{A, State, board, motion, pages, picks, toasts};

const HEAD: i32 = 34;
/// Behind the last column: the header's plus, and the scroll bar.
const TAIL: i32 = 34;
/// Where the first column's text and its title begin.
const LEFT: i32 = 24;
const TITLE: i32 = LEFT + 59;
/// A header's edge that changes its width.
const GRIP: f64 = 7.0;
const GLIDE: f64 = 80_000.0;

mod line {
    use std::cell::{Cell, OnceCell};

    use gtk::glib;
    use gtk::subclass::prelude::*;
    use gtk4 as gtk;

    type Draw = Box<dyn Fn(&super::Line, &gtk::Snapshot)>;

    #[derive(Default)]
    pub struct Line {
        pub size: Cell<(i32, i32)>,
        pub draw: OnceCell<Draw>,
    }

    #[glib::object_subclass]
    impl ObjectSubclass for Line {
        const NAME: &'static str = "ObTableLine";
        type Type = super::Line;
        type ParentType = gtk::Widget;
    }

    impl ObjectImpl for Line {}
    impl WidgetImpl for Line {
        fn measure(&self, orientation: gtk::Orientation, _: i32) -> (i32, i32, i32, i32) {
            let (w, h) = self.size.get();
            let size = if orientation == gtk::Orientation::Horizontal { w } else { h };
            (size, size, -1, -1)
        }

        fn snapshot(&self, snapshot: &gtk::Snapshot) {
            if let Some(draw) = self.draw.get() {
                draw(&self.obj(), snapshot);
            }
        }
    }
}

glib::wrapper! {
    /// Half a row, drawn whole: a widget a cell would be ten times as many.
    pub struct Line(ObjectSubclass<line::Line>)
        @extends gtk::Widget,
        @implements gtk::Accessible, gtk::Buildable, gtk::ConstraintTarget;
}

/// What the one text field is open for.
#[derive(Clone, PartialEq)]
enum Editing {
    Title(String),
    New,
}

/// One of the two halves of the rows: the first column, or the others.
struct Half {
    over: gtk::Overlay,
    scroller: gtk::ScrolledWindow,
    edge: gtk::Box,
}

pub struct Table {
    root: gtk::Box,
    head: gtk::Box,
    first: Half,
    others: Half,
    /// Both halves' rows: only their number counts.
    model: gtk::StringList,
    slots: RefCell<Vec<(gtk::ListItem, Line, bool)>>,
    /// The tasks in the order shown, by their places in `State::tasks`.
    rows: RefCell<Vec<usize>>,
    /// The columns after the first, with their width and where they begin.
    columns: RefCell<Vec<(Column, i32, i32)>>,
    choices: RefCell<Choices>,
    row_height: Cell<i32>,
    active: RefCell<Option<(String, Column)>>,
    /// Where choosing rows with Shift began.
    anchor: RefCell<Option<String>>,
    hover: Cell<Option<usize>>,
    /// The keyboard goes from one to the other with each move, so that a screen reader reads the cell.
    voices: [gtk::Box; 2],
    voice: Cell<usize>,
    /// How far the edge still is from its cell.
    away: Cell<(f64, f64)>,
    field: gtk::Entry,
    editing: RefCell<Option<Editing>>,
    count: gtk::Label,
    late: gtk::Label,
    head_key: RefCell<String>,
    /// Where a header lands that is being dragged.
    mark: OnceCell<gtk::Box>,
}

/// A cell as it is shown: its picture, its words, and their color.
fn cell(s: &State, task: &TaskItem, column: Column) -> (Option<Glyph>, String, &'static str) {
    let names = names(s);
    let day = |millis: i64| ui::long_day(glib::DateTime::from_unix_local(millis / 1000).ok());
    match column {
        Column::Title => (None, task.title.clone(), if task.status == TaskStatus::Done { "text2" } else { "text" }),
        Column::Status => names.lane_of(task).map_or((None, String::new(), "text"), |lane| {
            (Some(ui::lane_ring(&s.lanes, lane)), lane.name.clone(), "text")
        }),
        // The one empty value that says so.
        Column::Priority if task.priority == Priority::NoPriority => (None, "None".into(), "text3"),
        Column::Priority => (Some(Glyph::Prio(task.priority)), ui::prio_title(task.priority).into(), "text"),
        Column::Labels => match names.labels_of(task).as_slice() {
            [] => (None, String::new(), "text"),
            [one] => (Some(Glyph::Dot(ui::label_color(&one.color))), one.name.clone(), "text"),
            [one, more @ ..] => {
                (Some(Glyph::Dot(ui::label_color(&one.color))), format!("{} +{}", one.name, more.len()), "text")
            }
        },
        Column::Module => (None, names.module_of(task).into(), "text"),
        Column::Due => {
            let today = ui::today();
            let tone = match &task.due_date {
                _ if pages::is_overdue(task, &today) => "late",
                Some(due) if *due == today && task.status != TaskStatus::Done => "today",
                _ => "text",
            };
            (None, task.due_date.as_deref().map_or(String::new(), ui::due_text), tone)
        }
        Column::Start => (None, task.start_date.as_deref().map_or(String::new(), ui::due_text), "text"),
        Column::Type => (Some(Glyph::Kind(task.kind)), ui::kind_title(task.kind).into(), "text"),
        Column::Created => (None, day(task.created_at), "text2"),
        Column::Completed => (None, task.completed_at.map_or(String::new(), day), "text2"),
        Column::Commit => {
            let hash = task.commit_id.as_deref().map_or("", |id| id.get(..7).unwrap_or(id));
            let made = ui::long_day(spreadsheet::commit_time(task).and_then(|at| at.to_local().ok()));
            (None, if made.is_empty() { hash.into() } else { format!("{hash} · {made}") }, "text2")
        }
    }
}

fn names(s: &State) -> Names<'_> {
    Names { lanes: &s.lanes, labels: &s.labels, modules: &s.modules }
}

/// One line of text, ready to draw or to measure.
fn layout(at: &impl IsA<gtk::Widget>, text: &str, size: i32, weight: pango::Weight) -> pango::Layout {
    let layout = at.create_pango_layout(Some(text));
    let mut font = layout.context().font_description().unwrap_or_default();
    font.set_absolute_size(f64::from(size * pango::SCALE));
    font.set_weight(weight);
    layout.set_font_description(Some(&font));
    layout.set_ellipsize(pango::EllipsizeMode::End);
    layout.set_single_paragraph_mode(true);
    layout
}

impl Half {
    fn new(app: &A, list: &gtk::ListView, across: gtk::PolicyType) -> Half {
        list.add_css_class("ob-sheet-rows");
        // The keyboard is the voices' alone.
        list.set_can_focus(false);
        let scroller = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(across)
            .vscrollbar_policy(gtk::PolicyType::External)
            .vadjustment(&app.adjustment("table"))
            .child(list)
            .build();
        let edge = ui::hbox(0);
        edge.add_css_class("ob-edge");
        edge.set_can_target(false);
        edge.set_visible(false);
        let over = gtk::Overlay::new();
        over.set_child(Some(&scroller));
        over.add_overlay(&edge);
        over.set_clip_overlay(&edge, true);
        Half { over, scroller, edge }
    }
}

impl Table {
    fn row_of(&self, s: &State, id: &str) -> Option<usize> {
        self.rows.borrow().iter().position(|at| s.tasks.get(*at).is_some_and(|task| task.id == id))
    }

    fn id_at(&self, s: &State, row: usize) -> Option<String> {
        self.rows.borrow().get(row).and_then(|at| s.tasks.get(*at)).map(|task| task.id.clone())
    }

    /// Every column that shows, the first one too.
    fn all(&self) -> Vec<Column> {
        [Column::Title].into_iter().chain(self.columns.borrow().iter().map(|(column, _, _)| *column)).collect()
    }

    /// The active cell as its row and the place of its column.
    fn place(&self, s: &State) -> Option<(usize, usize)> {
        let (id, column) = self.active.borrow().clone()?;
        Some((self.row_of(s, &id)?, self.all().iter().position(|other| *other == column)?))
    }

    fn down(&self) -> gtk::Adjustment {
        self.first.scroller.vadjustment()
    }

    fn across(&self) -> gtk::Adjustment {
        self.others.scroller.hadjustment()
    }

    fn draw(&self, app: &A, area: &Line, to: &gtk::Snapshot, row: usize, first: bool) {
        let Ok(s) = app.st.try_borrow() else { return };
        let (w, h) = (f64::from(area.width()), f64::from(area.height()));
        let fill = |name: &str, x: f64, y: f64, w: f64, h: f64| {
            to.append_color(&ui::color(name).rgba(), &graphene::Rect::new(x as f32, y as f32, w as f32, h as f32));
        };
        let write = |text: &str, x: f64, room: f64, size: i32, weight: pango::Weight, tone: &str| {
            if text.is_empty() || room < 8.0 {
                return;
            }
            let line = layout(area, text, size, weight);
            line.set_width((room * f64::from(pango::SCALE)) as i32);
            let y = ((h - 1.0 - f64::from(line.pixel_size().1)) / 2.0).round();
            to.save();
            to.translate(&graphene::Point::new(x as f32, y as f32));
            to.append_layout(&line, &ui::color(tone).rgba());
            to.restore();
        };
        let picture = |glyph: &Glyph, x: f64, size: f64, tone: &str| {
            let y = ((h - 1.0 - size) / 2.0).floor();
            let cr = to.append_cairo(&graphene::Rect::new(x as f32, y as f32, size as f32, size as f32));
            ui::draw_at(&cr, glyph, x, y, size, ui::color(tone));
        };
        let task = self.rows.borrow().get(row).and_then(|at| s.tasks.get(*at));
        let chosen = task.is_some_and(|task| s.chosen.contains(&task.id) || s.selected.as_ref() == Some(&task.id));
        if chosen || self.hover.get() == Some(row) {
            fill(if chosen { "selected" } else { "hover" }, 0.0, 0.0, w, h);
        }
        fill("line", 0.0, h - 1.0, w, 1.0);
        let Some(task) = task else {
            if first {
                picture(&Glyph::Icon("plus"), f64::from(LEFT), 16.0, "text3");
                write("New task", f64::from(LEFT + 24), w, 13, pango::Weight::Normal, "text3");
            }
            return;
        };
        if first {
            let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
            write(&pages::task_id(key, task), f64::from(LEFT), 55.0, 12, pango::Weight::Normal, "text3");
            let (_, title, tone) = cell(&s, task, Column::Title);
            write(&title, f64::from(TITLE), w - f64::from(TITLE) - 10.0, 13, pango::Weight::Medium, tone);
            return fill("line", w - 1.0, 0.0, 1.0, h);
        }
        for (column, width, left) in self.columns.borrow().iter() {
            let (width, mut x) = (f64::from(*width), f64::from(*left) + 10.0);
            let end = f64::from(*left) + width;
            let (glyph, text, tone) = cell(&s, task, *column);
            if let Some(glyph) = glyph {
                let size = if *column == Column::Status { 16.0 } else { 14.0 };
                picture(&glyph, x, size, "text");
                x += size + 7.0;
            }
            write(&text, x, end - x - 8.0, 13, pango::Weight::Normal, tone);
            fill("line", end - 1.0, 0.0, 1.0, h);
        }
    }

    /// Draws the rows that exist again, and tells a screen reader what is in them.
    fn redraw(&self, s: &State) {
        let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
        for (item, area, first) in self.slots.borrow().iter() {
            self.tell(s, key, item, *first);
            area.queue_draw();
        }
    }

    fn tell(&self, s: &State, key: &str, item: &gtk::ListItem, first: bool) {
        let task = self.rows.borrow().get(item.position() as usize).and_then(|at| s.tasks.get(*at));
        let says = match task {
            Some(task) if first => pages::says(s, key, task),
            Some(task) => {
                let columns = self.columns.borrow();
                let said = columns.iter().map(|(column, _, _)| (column.title(), cell(s, task, *column).1));
                said.filter(|(_, value)| !value.is_empty())
                    .map(|(name, value)| format!("{name} {value}"))
                    .collect::<Vec<_>>()
                    .join(", ")
            }
            None => "New task".into(),
        };
        item.set_accessible_label(&says);
    }

    fn size(&self, area: &Line, first: bool) {
        let size = (if first { 0 } else { self.wide() }, self.row_height.get());
        if area.imp().size.replace(size) != size {
            area.queue_resize();
        }
    }

    /// The columns after the first and what is behind them.
    fn wide(&self) -> i32 {
        self.columns.borrow().last().map_or(0, |(_, width, left)| left + width) + TAIL
    }

    /// Lays the columns out from the choices, and gives the header and the rows their widths.
    fn lay_out(&self) {
        let mut left = 0;
        let choices = self.choices.borrow();
        let columns = choices.shown().map(|column| {
            let width = choices.width(column);
            left += width;
            (column, width, left - width)
        });
        let columns: Vec<_> = columns.collect();
        self.columns.replace(columns);
        let least = choices.width(Column::Title);
        self.first.over.set_size_request(least, -1);
        for (_, area, first) in self.slots.borrow().iter() {
            self.size(area, *first);
        }
        let mut child = self.head.first_child();
        // The first header is beside the others, which are in a row of their own.
        if let Some(first) = child.take() {
            first.set_size_request(least, HEAD);
        }
        for (column, width, _) in self.columns.borrow().iter() {
            if let Some(cell) = find(self.head.upcast_ref(), &format!("sheet-cell-{}", column.key())) {
                cell.set_size_request(*width, HEAD);
            }
        }
        self.place_edge();
    }

    /// Where the active cell is on the screen, in its half: x, y, width, and height.
    fn edge_at(&self, app: &A, first: bool) -> Option<gdk::Rectangle> {
        let s = app.st.try_borrow().ok()?;
        let (id, column) = self.active.borrow().clone()?;
        let row = self.row_of(&s, &id)? as i32;
        let (x, width) = if first {
            (0, self.first.scroller.width())
        } else {
            let columns = self.columns.borrow();
            let (_, width, left) = columns.iter().find(|(other, _, _)| *other == column)?;
            (left - self.across().value() as i32, *width)
        };
        let (dx, dy) = self.away.get();
        let (h, y) = (self.row_height.get(), row * self.row_height.get() - self.down().value() as i32);
        Some(gdk::Rectangle::new(x + dx as i32, y + dy as i32, width - 1, h - 1))
    }

    fn field_at(&self, app: &A) -> Option<gdk::Rectangle> {
        let s = app.st.try_borrow().ok()?;
        let (row, left) = match self.editing.borrow().as_ref()? {
            Editing::Title(id) => (self.row_of(&s, id)?, TITLE),
            Editing::New => (self.rows.borrow().len(), LEFT + 24),
        };
        let (h, own) = (self.row_height.get(), self.field.measure(gtk::Orientation::Vertical, -1).1);
        // Its text stands where the title's does: 1 px of edge and 5 of room in front of it.
        let (x, y) = (left - 6, row as i32 * h - self.down().value() as i32 + (h - 1 - own) / 2);
        Some(gdk::Rectangle::new(x, y, (self.first.scroller.width() - x - 4).max(60), own))
    }

    /// Shows the edge in the half that has the active cell, and puts it and the field in place.
    fn place_edge(&self) {
        let active = self.active.borrow().as_ref().map(|(_, column)| *column);
        self.first.edge.set_visible(active == Some(Column::Title));
        self.others.edge.set_visible(active.is_some_and(|column| column != Column::Title));
        self.first.over.queue_allocate();
        self.others.over.queue_allocate();
    }

    /// Makes a cell the active one. With `extend` the rows from where the choosing began are chosen.
    fn activate(self: &Rc<Self>, app: &A, id: String, column: Column, extend: bool, glide: bool) {
        let old = self.active.replace(Some((id.clone(), column)));
        self.away.set((0.0, 0.0));
        let half = |column: Column| column == Column::Title;
        let from = old.as_ref().filter(|(_, was)| glide && half(*was) == half(column) && motion::enabled());
        let far = from.and_then(|(was, at)| {
            let s = app.st.borrow();
            let left = |of: Column| self.columns.borrow().iter().find(|(c, _, _)| *c == of).map_or(0, |(_, _, x)| *x);
            let rows = self.row_of(&s, was)? as i32 - self.row_of(&s, &id)? as i32;
            Some((f64::from(left(*at) - left(column)), f64::from(rows * self.row_height.get())))
        });
        let chose = !app.st.borrow().chosen.is_empty();
        if extend {
            let begun = self.anchor.borrow().clone().or(old.map(|(was, _)| was)).unwrap_or(id.clone());
            let ids = {
                let s = app.st.borrow();
                let ends = self.row_of(&s, &begun).zip(self.row_of(&s, &id));
                ends.map_or(Vec::new(), |(a, b)| (a.min(b)..=a.max(b)).filter_map(|row| self.id_at(&s, row)).collect())
            };
            self.anchor.replace(Some(begun));
            app.st.borrow_mut().chosen = ids;
        } else {
            self.anchor.replace(None);
            app.st.borrow_mut().chosen.clear();
        }
        if chose || extend {
            self.redraw(&app.st.borrow());
        }
        self.keep_in_view(app);
        self.place_edge();
        if let Some(far) = far {
            self.glide(far);
        }
        self.speak(app);
    }

    /// The edge goes to a neighbour in 80 ms.
    fn glide(self: &Rc<Self>, far: (f64, f64)) {
        self.away.set(far);
        let (own, begun, last) = (Rc::downgrade(self), Cell::new(None), Cell::new(far));
        self.root.add_tick_callback(move |_, clock| {
            let Some(table) = own.upgrade() else { return glib::ControlFlow::Break };
            // Another move began since: that one has the edge now.
            if table.away.get() != last.get() {
                return glib::ControlFlow::Break;
            }
            let now = clock.frame_time();
            let start = begun.get().unwrap_or(now);
            begun.set(Some(start));
            let left = (1.0 - (now - start) as f64 / GLIDE).max(0.0).powi(3);
            last.set((far.0 * left, far.1 * left));
            table.away.set(last.get());
            table.first.over.queue_allocate();
            table.others.over.queue_allocate();
            if left == 0.0 { glib::ControlFlow::Break } else { glib::ControlFlow::Continue }
        });
    }

    /// Gives the keyboard to the other voice, which says the active cell: its column, value, and task.
    fn speak(&self, app: &A) {
        let says = {
            let s = app.st.borrow();
            let Some((id, column)) = self.active.borrow().clone() else { return };
            let Some(task) = s.tasks.iter().find(|task| task.id == id) else { return };
            let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
            let name = format!("{} {}", pages::task_id(key, task), task.title);
            match cell(&s, task, column).1 {
                _ if column == Column::Title => name,
                none if none.is_empty() => format!("{}: none, {name}", column.title()),
                value => format!("{}: {value}, {name}", column.title()),
            }
        };
        let next = 1 - self.voice.replace(1 - self.voice.get());
        let (new, old) = (&self.voices[next], &self.voices[1 - next]);
        new.update_property(&[gtk::accessible::Property::Label(&says)]);
        new.set_focusable(true);
        new.grab_focus();
        // One of them at a time, so the Table is one stop for Tab.
        old.set_focusable(false);
    }

    /// The task whose cell has the keyboard.
    pub fn focused(&self) -> Option<String> {
        let on = self.voices.iter().any(|voice| voice.has_focus()) || self.field.focus_child().is_some();
        self.active.borrow().as_ref().filter(|_| on).map(|(id, _)| id.clone())
    }

    pub fn focus(&self) {
        self.voices[self.voice.get()].grab_focus();
    }

    /// Scrolls just enough to show the active cell.
    fn keep_in_view(&self, app: &A) {
        let s = app.st.borrow();
        let Some((id, column)) = self.active.borrow().clone() else { return };
        let Some(row) = self.row_of(&s, &id) else { return };
        let h = f64::from(self.row_height.get());
        let top = row as f64 * h;
        self.down().clamp_page(top, top + h);
        if let Some((_, width, left)) = self.columns.borrow().iter().find(|(other, _, _)| *other == column) {
            self.across().clamp_page(f64::from(*left), f64::from(left + width));
        }
    }

    /// To a row and a column by their places, kept inside the table.
    fn go(self: &Rc<Self>, app: &A, row: i64, column: i64, extend: bool, glide: bool) {
        let columns = self.all();
        let last = self.rows.borrow().len() as i64 - 1;
        if last < 0 {
            return;
        }
        let id = self.id_at(&app.st.borrow(), row.clamp(0, last) as usize);
        let column = columns[column.clamp(0, columns.len() as i64 - 1) as usize];
        if let Some(id) = id {
            self.activate(app, id, column, extend, glide);
        }
    }

    fn on_key(self: &Rc<Self>, app: &A, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        let (ctrl, shift) =
            (mods.contains(gdk::ModifierType::CONTROL_MASK), mods.contains(gdk::ModifierType::SHIFT_MASK));
        if mods.contains(gdk::ModifierType::ALT_MASK) {
            return glib::Propagation::Proceed;
        }
        let place = self.place(&app.st.borrow());
        let Some((row, column)) = place else {
            if matches!(key, Key::Up | Key::Down | Key::Left | Key::Right | Key::Return) {
                self.go(app, 0, 0, false, false);
                return glib::Propagation::Stop;
            }
            return glib::Propagation::Proceed;
        };
        let (row, column, last) = (row as i64, column as i64, self.rows.borrow().len() as i64 - 1);
        let page = (self.down().page_size() as i64 / i64::from(self.row_height.get()) - 1).max(1);
        match key {
            Key::Up if !ctrl => self.go(app, row - 1, column, shift, true),
            Key::Down if !ctrl => self.go(app, row + 1, column, shift, true),
            Key::Left if !ctrl && !shift => self.go(app, row, column - 1, false, true),
            Key::Right if !ctrl && !shift => self.go(app, row, column + 1, false, true),
            Key::Home if ctrl => self.go(app, 0, column, shift, false),
            Key::End if ctrl => self.go(app, last, column, shift, false),
            Key::Home => self.go(app, row, 0, false, false),
            Key::End => self.go(app, row, i64::MAX, false, false),
            Key::Page_Up => self.go(app, row - page, column, shift, false),
            Key::Page_Down => self.go(app, row + page, column, shift, false),
            Key::Return | Key::KP_Enter if !ctrl => self.edit(app, None),
            Key::F2 => self.edit(app, None),
            Key::space if !ctrl => {
                let id = self.active.borrow().as_ref().map(|(id, _)| id.clone());
                app.select(id);
            }
            Key::Delete => self.empty(app),
            Key::c if ctrl && !shift => self.copy(app),
            Key::v if ctrl && !shift => self.paste(app),
            _ => {
                let typed = key.to_unicode().filter(|letter| !ctrl && !letter.is_control() && !letter.is_whitespace());
                let Some(letter) = typed else { return glib::Propagation::Proceed };
                // A number on a cell with a list opens the list, where it chooses a line.
                let lists = self.active.borrow().as_ref().is_some_and(|(_, column)| {
                    use Column::*;
                    matches!(column, Status | Priority | Labels | Module | Type)
                });
                self.edit(app, Some(letter).filter(|letter| !(lists && letter.is_ascii_digit())));
            }
        }
        glib::Propagation::Stop
    }

    /// Opens the active cell's editor, with the first letter when one was typed: the title in its field,
    /// a value in a list under the cell. A value that was chosen goes on to the cell below.
    fn edit(self: &Rc<Self>, app: &A, typed: Option<char>) {
        let Some((id, column)) = self.active.borrow().clone() else { return };
        let what = match column {
            Column::Title => return self.write(app, Editing::Title(id), typed),
            Column::Status => Pick::Lane,
            Column::Priority => Pick::Priority,
            Column::Labels => Pick::Label,
            Column::Module => Pick::Module,
            Column::Due => Pick::Due,
            Column::Start => Pick::Start,
            Column::Type => Pick::Kind,
            Column::Created | Column::Completed | Column::Commit => return,
        };
        self.keep_in_view(app);
        let below = self.below(app, &id);
        let (a, own) = (app.clone(), Rc::downgrade(self));
        let then = move || {
            if let (Some(table), Some(below)) = (own.upgrade(), below.clone()) {
                table.activate(&a, below, column, false, true);
            }
        };
        picks::open(app, what, vec![id], &self.others.edge, typed, Rc::new(then));
    }

    /// The task under this one now: after the change a sort may have put it elsewhere.
    fn below(&self, app: &A, id: &str) -> Option<String> {
        let s = app.st.borrow();
        self.id_at(&s, self.row_of(&s, id)? + 1)
    }

    /// Opens the one text field over a title, or in the last row for a new task.
    fn write(&self, app: &A, what: Editing, typed: Option<char>) {
        let title = match &what {
            Editing::Title(id) => app.task(id).map_or(String::new(), |task| task.title),
            Editing::New => String::new(),
        };
        if what == Editing::New {
            let end = self.down().upper();
            self.down().clamp_page(end - f64::from(self.row_height.get()), end);
        } else {
            self.keep_in_view(app);
        }
        let says = if what == Editing::New { "New task" } else { "Title" };
        self.field.update_property(&[gtk::accessible::Property::Label(says)]);
        self.field.set_placeholder_text((what == Editing::New).then_some("Task title"));
        self.editing.replace(Some(what));
        self.field.set_text(&typed.map_or(title, String::from));
        self.field.set_visible(true);
        self.field.grab_focus();
        if typed.is_some() {
            self.field.set_position(-1);
        }
        self.first.over.queue_allocate();
    }

    /// Closes the field. A title that was written is saved; an empty one leaves the task its own.
    fn close(self: &Rc<Self>, app: &A, save: bool) {
        let Some(was) = self.editing.take() else { return };
        let text = self.field.text().trim().to_string();
        self.field.set_visible(false);
        if !save || text.is_empty() {
            return;
        }
        match was {
            Editing::Title(id) => {
                let old = app.task(&id).map_or(String::new(), |task| task.title);
                if old != text {
                    let (new, old) = (serde_json::json!({ "title": text }), serde_json::json!({ "title": old }));
                    picks::save(app, vec![(id, new, old)], None);
                }
            }
            Editing::New => {
                self.create(app, text);
            }
        }
    }

    /// Adds a task to the first To Do column, at its end, where the line it was written in is.
    fn create(&self, app: &A, title: String) -> bool {
        let lane = {
            let s = app.st.borrow();
            let lane = s.lanes.iter().find(|lane| lane.status == TaskStatus::Todo).or(s.lanes.first());
            lane.map(|lane| lane.id.clone())
        };
        lane.is_some_and(|lane| app.act(app.store.create_task(lane, title, false)).is_some())
    }

    /// The rows a change is for: the chosen ones, else the active cell's.
    fn aimed(&self, app: &A) -> Vec<String> {
        let chosen = app.st.borrow().chosen.clone();
        if chosen.is_empty() { self.active.borrow().iter().map(|(id, _)| id.clone()).collect() } else { chosen }
    }

    /// The cell, or every chosen row with all its columns, as tab-separated text.
    fn copy(&self, app: &A) {
        let s = app.st.borrow();
        let Some((id, column)) = self.active.borrow().clone() else { return };
        let columns = if s.chosen.is_empty() { vec![column] } else { self.all() };
        let ids = if s.chosen.is_empty() { vec![id] } else { s.chosen.clone() };
        let line = |id: &String| {
            let task = s.tasks.iter().find(|task| task.id == *id)?;
            let cells = columns.iter().map(|column| spreadsheet::text(*column, task, &names(&s)));
            Some(cells.map(|text| text.replace(['\t', '\r', '\n'], " ")).collect::<Vec<_>>().join("\t"))
        };
        app.win.clipboard().set_text(&ids.iter().filter_map(line).collect::<Vec<_>>().join("\n"));
    }

    /// The clipboard's rows and columns go in from the active cell, right and down; one value goes into
    /// that column of every chosen row.
    fn paste(self: &Rc<Self>, app: &A) {
        let (a, own) = (app.clone(), Rc::downgrade(self));
        app.win.clipboard().read_text_async(gio::Cancellable::NONE, move |text| {
            let (Some(table), Ok(Some(text))) = (own.upgrade(), text) else { return };
            match table.pasted(&a, &spreadsheet::block(&text)) {
                Ok(cells) => table.save(&a, cells, "pasted"),
                Err(why) => toasts::show(&a, &format!("Nothing was changed. {why}"), None),
            }
        });
    }

    fn pasted(&self, app: &A, block: &[Vec<String>]) -> Result<Vec<(String, Column, String)>, String> {
        let s = app.st.borrow();
        let Some((row, at)) = self.place(&s) else { return Ok(Vec::new()) };
        let columns = &self.all()[at..];
        if let ([line], true) = (block, s.chosen.len() > 1)
            && let [one] = line.as_slice()
        {
            return Ok(s.chosen.iter().map(|id| (id.clone(), columns[0], one.clone())).collect());
        }
        let (down, wide) = (self.rows.borrow().len() - row, block.iter().map(Vec::len).max().unwrap_or(0));
        if block.len() > down || wide > columns.len() {
            let (rows, room) = (block.len(), columns.len());
            return Err(format!("It is {rows} rows by {wide} columns, and from this cell there are {down} by {room}."));
        }
        let cells = block.iter().enumerate().flat_map(|(line, cells)| {
            let id = self.id_at(&s, row + line).unwrap_or_default();
            cells.iter().zip(columns).map(move |(text, column)| (id.clone(), *column, text.clone()))
        });
        Ok(cells.collect())
    }

    /// Delete empties a field that may be empty.
    fn empty(&self, app: &A) {
        let Some((_, column)) = self.active.borrow().clone() else { return };
        if column.optional() {
            let cells = self.aimed(app).into_iter().map(|id| (id, column, String::new())).collect();
            self.save(app, cells, "cleared");
        }
    }

    /// Texts into cells: all of them, in one save, or none when one doesn't fit its column.
    // ponytail: Undo of a pasted status puts a task at the top of its old column, not at its old place.
    fn save(&self, app: &A, cells: Vec<(String, Column, String)>, what: &str) {
        let Ok(today) = glib::DateTime::now_local() else { return };
        let mut edits: Vec<(String, serde_json::Value, serde_json::Value)> = Vec::new();
        let mut changed = 0;
        let read = || -> Result<(), String> {
            let s = app.st.borrow();
            let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
            for (id, column, text) in &cells {
                let Some(task) = s.tasks.iter().find(|task| task.id == *id) else { continue };
                let read = |text: &str| spreadsheet::edit(*column, text, &names(&s), &today);
                let refused = |why| format!("{}, {}: {why}.", pages::task_id(key, task), column.title());
                let (field, new) = read(text).map_err(refused)?;
                let (_, old) = read(&spreadsheet::text(*column, task, &names(&s))).map_err(refused)?;
                if new == old {
                    continue;
                }
                changed += 1;
                if edits.last().is_none_or(|(last, _, _)| last != id) {
                    edits.push((id.clone(), serde_json::json!({}), serde_json::json!({})));
                }
                if let Some((_, after, before)) = edits.last_mut() {
                    after[field] = new;
                    before[field] = old;
                }
            }
            Ok(())
        };
        if let Err(why) = { read }() {
            return toasts::show(app, &format!("Nothing was changed. {why}"), None);
        }
        if !edits.is_empty() {
            picks::save(app, edits, (changed > 1).then(|| format!("{changed} cells {what}")));
        }
    }

    /// The row and the column at a place of a half.
    fn at(&self, first: bool, x: f64, y: f64) -> (usize, Option<Column>) {
        let row = ((y + self.down().value()) / f64::from(self.row_height.get())) as usize;
        let x = (x + self.across().value()) as i32;
        let columns = self.columns.borrow();
        let on = columns.iter().find(|(_, width, left)| x >= *left && x < left + width).map(|(column, _, _)| *column);
        (row, if first { Some(Column::Title) } else { on })
    }

    /// The first click makes a cell the active one, the second opens its editor.
    fn click(self: &Rc<Self>, app: &A, first: bool, x: f64, y: f64, shift: bool) {
        let (row, column) = self.at(first, x, y);
        let id = self.id_at(&app.st.borrow(), row);
        let Some(id) = id else {
            if row == self.rows.borrow().len() {
                self.write(app, Editing::New, None);
            }
            return;
        };
        let Some(column) = column else { return };
        let again = !shift && *self.active.borrow() == Some((id.clone(), column));
        self.activate(app, id, column, shift, false);
        if again {
            self.edit(app, None);
        }
    }

    fn point(&self, row: Option<usize>) {
        let old = self.hover.replace(row);
        if old != row {
            for (item, area, _) in self.slots.borrow().iter() {
                let at = Some(item.position() as usize);
                if at == old || at == row {
                    area.queue_draw();
                }
            }
        }
    }

    /// As wide as its name and the values of the rows in view.
    fn fit(&self, app: &A, column: Column) {
        let s = app.st.borrow();
        let wide = |text: &str, size, weight| layout(&self.root, text, size, weight).pixel_size().0;
        let (first, h) = (column == Column::Title, f64::from(self.row_height.get()));
        let mut width = wide(column.title(), 12, pango::Weight::Semibold) + if first { LEFT } else { 10 } + 44;
        let (top, seen) = ((self.down().value() / h) as usize, (self.down().page_size() / h) as usize + 1);
        for task in self.rows.borrow().iter().skip(top).take(seen).filter_map(|at| s.tasks.get(*at)) {
            let (glyph, text, _) = cell(&s, task, column);
            let weight = if first { pango::Weight::Medium } else { pango::Weight::Normal };
            let before = if first { TITLE } else { 10 + if glyph.is_some() { 23 } else { 0 } };
            width = width.max(before + wide(&text, 13, weight) + 12);
        }
        drop(s);
        choose(app, |choices| choices.set_width(column, width));
    }

    /// Opens the drawn states for a test's pictures (`tools/snap.sh`).
    pub fn test_state(self: &Rc<Self>, app: &A, cell: bool) {
        if cell {
            self.go(app, 4, 2, false, false);
            let (a, own) = (app.clone(), self.clone());
            glib::timeout_add_local_once(ui::SETTLED, move || own.edit(&a, None));
        } else if let Some(plus) = find(self.head.upcast_ref(), "sheet-columns") {
            show_columns(app, &plus);
        }
    }
}

fn find(at: &gtk::Widget, name: &str) -> Option<gtk::Widget> {
    if at.widget_name() == name {
        return Some(at.clone());
    }
    let mut child = at.first_child();
    while let Some(widget) = child {
        if let Some(found) = find(&widget, name) {
            return Some(found);
        }
        child = widget.next_sibling();
    }
    None
}

/// Changes what the project's Table shows, and keeps it.
fn choose(app: &A, change: impl FnOnce(&mut Choices)) {
    {
        let mut s = app.st.borrow_mut();
        let pid = s.pid.clone();
        change(s.sheets.entry(pid).or_default());
    }
    app.save_settings();
    app.refresh();
}

/// A checkbox a column but the first: in the header's plus and the Display popover.
pub fn column_checks(app: &A, s: &State, list: &gtk::Box) {
    let choices = s.sheets.get(&s.pid).cloned().unwrap_or_default();
    for column in &choices.order {
        let column = *column;
        pages::check(app, list, column.title(), !choices.hidden.contains(&column), move |s, on| {
            let pid = s.pid.clone();
            s.sheets.entry(pid).or_default().show(column, on);
        });
    }
}

fn show_columns(app: &A, at: &gtk::Widget) {
    let list = ui::vbox(2);
    list.set_size_request(168, -1);
    list.append(&ui::lbl("Columns", "section"));
    column_checks(app, &app.st.borrow(), &list);
    let pop = ui::popover("ob-pop");
    pop.set_child(Some(&list));
    // Its right edge under the plus, which is at the page's own.
    ui::show_at(app, &pop, at, at.width() - 180, at.height(), gtk::PositionType::Bottom);
}

/// What a press on a header does as it goes on: it is a click until it moves.
#[derive(Clone, Copy, PartialEq)]
enum Pull {
    No,
    /// The width it had, and where the pointer was in the Table.
    Edge(i32, f64),
    /// The column it lands in front of.
    Whole(Option<Column>),
}

/// A place of a header in the window: the header itself moves as its column gets wider.
fn across(at: &gtk::Overlay, x: f64) -> f64 {
    let root = at.root().and_upcast::<gtk::Widget>();
    let place = root.and_then(|root| at.compute_point(&root, &graphene::Point::new(x as f32, 0.0)));
    place.map_or(x, |place| f64::from(place.x()))
}

fn header(app: &A, table: &Rc<Table>, column: Column) -> gtk::Overlay {
    let sort = table.choices.borrow().sort.filter(|(sorted, _)| *sorted == column);
    let inside = ui::hbox(6);
    inside.append(&ui::lbl(column.title(), ""));
    if let Some((_, down)) = sort {
        inside.append(&ui::glyph(Glyph::Icon(if down { "chevron-down" } else { "chevron-up" }), 12));
    }
    let a = app.clone();
    let press = ui::button(&inside, "sheet-head", "", move || choose(&a, |choices| choices.click(column)));
    press.set_valign(gtk::Align::Fill);
    press.set_widget_name(&format!("sheet-header-{}", column.key()));
    let sorted = match sort {
        Some((_, true)) => ", sorted down",
        Some(_) => ", sorted up",
        None => "",
    };
    press.update_property(&[gtk::accessible::Property::Label(&format!("{}{sorted}", column.title()))]);
    if column == Column::Title {
        press.add_css_class("ob-first");
    }
    let over = gtk::Overlay::new();
    over.set_child(Some(&press));
    over.set_widget_name(&format!("sheet-cell-{}", column.key()));
    over.add_css_class("ob-sheet-cell");

    let (a, own) = (app.clone(), Rc::downgrade(table));
    let items = move || {
        let mut items = Vec::new();
        for (words, way) in [("Sort up", Some(false)), ("Sort down", Some(true)), ("Board order", None)] {
            let a = a.clone();
            items.push(ui::item(words, move || {
                choose(&a, |choices| choices.sort = way.map(|down| (column, down)));
            }));
        }
        let (b, own) = (a.clone(), own.clone());
        items.push(ui::item("Fit", move || {
            if let Some(table) = own.upgrade() {
                table.fit(&b, column);
            }
        }));
        if column != Column::Title {
            let a = a.clone();
            items.push(ui::item("Hide", move || choose(&a, |choices| choices.show(column, false))));
        }
        items
    };
    let more = ui::button(&ui::glyph(Glyph::Icon("chevron-down"), 12), "bare ghost", "Column menu", || {});
    // The keyboard has the same menu on the header itself (Shift F10, Menu).
    more.set_focusable(false);
    more.set_halign(gtk::Align::End);
    more.set_margin_end(8);
    let (a, make) = (app.clone(), items.clone());
    more.connect_clicked(move |more| {
        ui::show_at(&a, &ui::menu(make()), more, 0, more.height(), gtk::PositionType::Bottom)
    });
    // The sorted column's arrow stands there.
    over.add_overlay(&more);
    let (make, at) = (items.clone(), over.downgrade());
    ui::on_right_click(&over, move |x, y| {
        if let Some(at) = at.upgrade() {
            ui::context_menu(&at, x, y, make());
        }
    });
    let keys = gtk::EventControllerKey::new();
    let (a, at) = (app.clone(), over.downgrade());
    keys.connect_key_pressed(move |_, key, _, mods| {
        let menu = key == gdk::Key::Menu || (key == gdk::Key::F10 && mods.contains(gdk::ModifierType::SHIFT_MASK));
        match at.upgrade().filter(|_| menu) {
            Some(at) => {
                ui::show_at(&a, &ui::menu(items()), &at, 0, at.height(), gtk::PositionType::Bottom);
                glib::Propagation::Stop
            }
            None => glib::Propagation::Proceed,
        }
    });
    press.add_controller(keys);

    let pull = Rc::new(Cell::new(Pull::No));
    let drag = gtk::GestureDrag::new();
    drag.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (state, at) = (pull.clone(), over.downgrade());
    drag.connect_drag_begin(move |drag, x, _| {
        state.set(Pull::No);
        if let Some(at) = at.upgrade().filter(|at| x >= f64::from(at.width()) - GRIP) {
            state.set(Pull::Edge(at.width(), across(&at, x)));
            drag.set_state(gtk::EventSequenceState::Claimed);
        }
    });
    let (state, own, at) = (pull.clone(), Rc::downgrade(table), over.downgrade());
    drag.connect_drag_update(move |drag, dx, _| {
        let (Some(table), Some(at)) = (own.upgrade(), at.upgrade()) else { return };
        match state.get() {
            Pull::Edge(width, from) => {
                let x = across(&at, drag.start_point().map_or(0.0, |(x, _)| x) + dx);
                table.choices.borrow_mut().set_width(column, width + (x - from) as i32);
                table.lay_out();
            }
            Pull::No if dx.abs() < 6.0 || column == Column::Title => {}
            Pull::No | Pull::Whole(_) => {
                // The button under it takes it for no click any more.
                drag.set_state(gtk::EventSequenceState::Claimed);
                let columns = table.columns.borrow();
                let Some((_, _, left)) = columns.iter().find(|(other, _, _)| *other == column) else { return };
                let x = f64::from(*left) + drag.start_point().map_or(0.0, |(x, _)| x) + dx;
                // In front of the first column whose middle is right of the pointer.
                let next = columns.iter().find(|(other, w, l)| *other != column && f64::from(l + w / 2) > x);
                state.set(Pull::Whole(next.map(|(other, _, _)| *other)));
                at.add_css_class("ob-carried");
                if let Some(mark) = table.mark.get() {
                    let end = columns.last().map_or(0, |(_, w, l)| l + w);
                    mark.set_margin_start((next.map_or(end, |(_, _, l)| *l) - 1).max(0));
                    mark.set_visible(true);
                }
            }
        }
    });
    let (a, state, own, at) = (app.clone(), pull.clone(), Rc::downgrade(table), over.downgrade());
    drag.connect_drag_end(move |_, dx, _| {
        if let Some(at) = at.upgrade() {
            at.remove_css_class("ob-carried");
        }
        if let Some(mark) = own.upgrade().as_ref().and_then(|table| table.mark.get()) {
            mark.set_visible(false);
        }
        match state.replace(Pull::No) {
            Pull::Edge(..) if dx != 0.0 => {
                let width = own.upgrade().map(|table| table.choices.borrow().width(column));
                choose(&a, |choices| choices.set_width(column, width.unwrap_or(column.width())));
            }
            Pull::Whole(before) => choose(&a, |choices| choices.put(column, before)),
            _ => {}
        }
    });
    over.add_controller(drag.clone());
    let twice = gtk::GestureClick::new();
    twice.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, own, at) = (app.clone(), Rc::downgrade(table), over.downgrade());
    twice.connect_pressed(move |_, times, x, _| {
        let on = at.upgrade().is_some_and(|at| x >= f64::from(at.width()) - GRIP);
        if let Some(table) = own.upgrade().filter(|_| on && times == 2) {
            table.fit(&a, column);
        }
    });
    over.add_controller(twice.clone());
    // A press on the edge is the drag's: together, that doesn't take it from the double click.
    twice.group_with(&drag);
    let over_edge = gtk::EventControllerMotion::new();
    let at = over.downgrade();
    over_edge.connect_motion(move |_, x, _| {
        if let Some(at) = at.upgrade() {
            at.set_cursor_from_name((x >= f64::from(at.width()) - GRIP).then_some("col-resize"));
        }
    });
    over.add_controller(over_edge);
    over
}

fn build_head(app: &A, table: &Rc<Table>) {
    let focused = gtk::prelude::RootExt::focus(&app.win)
        .filter(|widget| widget.is_ancestor(&table.head))
        .map(|widget| widget.widget_name().to_string());
    app.let_go(&table.head);
    ui::clear(&table.head);
    let first = header(app, table, Column::Title);
    first.set_hexpand(true);
    table.head.append(&first);
    let row = ui::hbox(0);
    for (column, _, _) in table.columns.borrow().iter() {
        row.append(&header(app, table, *column));
    }
    let plus = ui::button(&ui::icon("plus"), "bare", "Columns", || {});
    plus.set_widget_name("sheet-columns");
    let a = app.clone();
    plus.connect_clicked(move |plus| show_columns(&a, plus.upcast_ref()));
    let tail = ui::hbox(0);
    tail.set_size_request(TAIL, HEAD);
    plus.set_hexpand(true);
    plus.set_halign(gtk::Align::Center);
    tail.append(&plus);
    row.append(&tail);
    let over = gtk::Overlay::new();
    over.set_child(Some(&row));
    if let Some(mark) = table.mark.get() {
        mark.unparent();
        over.add_overlay(mark);
    }
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::External)
        .vscrollbar_policy(gtk::PolicyType::Never)
        .hadjustment(&table.across())
        .propagate_natural_width(true)
        .min_content_width(120)
        .child(&over)
        // The plus is centered by expanding, which would take room from the first column.
        .hexpand(false)
        .build();
    table.head.append(&scroller);
    if let Some(name) = focused.filter(|name| !name.is_empty()) {
        ui::focus_named(table.head.upcast_ref(), &name);
    }
}

pub fn build(app: &A) -> (gtk::Widget, Rc<Table>) {
    let model = gtk::StringList::new(&[]);
    let list = || gtk::ListView::new(Some(gtk::NoSelection::new(Some(model.clone()))), None::<gtk::ListItemFactory>);
    let lists = [list(), list()];
    let first = Half::new(app, &lists[0], gtk::PolicyType::Never);
    let others = Half::new(app, &lists[1], gtk::PolicyType::External);
    others.scroller.set_propagate_natural_width(true);
    others.scroller.set_min_content_width(120);
    first.over.set_hexpand(true);
    let voice = |on: bool| gtk::Box::builder().accessible_role(gtk::AccessibleRole::GridCell).focusable(on).build();
    let table = Rc::new(Table {
        root: gtk::Box::builder()
            .orientation(gtk::Orientation::Vertical)
            .accessible_role(gtk::AccessibleRole::Grid)
            .build(),
        head: ui::hbox(0),
        first,
        others,
        model,
        slots: RefCell::default(),
        rows: RefCell::default(),
        columns: RefCell::default(),
        choices: RefCell::default(),
        row_height: Cell::new(36),
        active: RefCell::default(),
        anchor: RefCell::default(),
        hover: Cell::default(),
        voices: [voice(true), voice(false)],
        voice: Cell::new(0),
        away: Cell::default(),
        field: gtk::Entry::new(),
        editing: RefCell::default(),
        count: ui::lbl("", ""),
        late: ui::lbl("", ""),
        head_key: RefCell::default(),
        mark: OnceCell::new(),
    });
    table.root.update_property(&[gtk::accessible::Property::Label("Tasks")]);
    table.root.add_css_class("ob-sheet");
    table.head.add_css_class("ob-sheet-bar");
    let mark = ui::hbox(0);
    mark.add_css_class("ob-mark");
    mark.set_halign(gtk::Align::Start);
    mark.set_can_target(false);
    mark.set_visible(false);
    let _ = table.mark.set(mark);

    for (list, first) in lists.iter().zip([true, false]) {
        let factory = gtk::SignalListItemFactory::new();
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        factory.connect_setup(move |_, item| {
            let (Some(item), Some(table)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) else { return };
            let area: Line = glib::Object::new();
            table.size(&area, first);
            let (a, own, of) = (a.clone(), Rc::downgrade(&table), item.downgrade());
            let _ = area.imp().draw.set(Box::new(move |area, to| {
                if let (Some(table), Some(item)) = (own.upgrade(), of.upgrade()) {
                    table.draw(&a, area, to, item.position() as usize, first);
                }
            }));
            item.set_child(Some(&area));
            item.set_focusable(false);
            table.slots.borrow_mut().push((item.clone(), area, first));
        });
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        factory.connect_bind(move |_, item| {
            let (Some(item), Some(table)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) else { return };
            if let Ok(s) = a.st.try_borrow() {
                let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
                table.tell(&s, key, item, first);
            }
            if let Some(area) = item.child() {
                area.queue_draw();
            }
        });
        let own = Rc::downgrade(&table);
        factory.connect_teardown(move |_, item| {
            if let (Some(item), Some(table)) = (item.downcast_ref::<gtk::ListItem>(), own.upgrade()) {
                table.slots.borrow_mut().retain(|(other, _, _)| other != item);
            }
        });
        list.set_factory(Some(&factory));

        let half = if first { &table.first } else { &table.others };
        let click = gtk::GestureClick::new();
        click.set_button(1);
        click.set_propagation_phase(gtk::PropagationPhase::Capture);
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        click.connect_released(move |click, _, x, y| {
            if let Some(table) = own.upgrade() {
                let shift = click.current_event_state().contains(gdk::ModifierType::SHIFT_MASK);
                table.click(&a, first, x, y, shift);
            }
        });
        half.scroller.add_controller(click);
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        ui::on_right_click(&half.scroller, move |x, y| {
            let Some(table) = own.upgrade() else { return };
            let (row, column) = table.at(first, x, y);
            let id = table.id_at(&a.st.borrow(), row);
            if let Some(task) = id.and_then(|id| a.task(&id)) {
                table.activate(&a, task.id.clone(), column.unwrap_or(Column::Title), false, false);
                let half = if first { &table.first } else { &table.others };
                ui::context_menu(&half.over, x, y, pages::task_items(&a, &task));
            }
        });
        let motion = gtk::EventControllerMotion::new();
        let own = Rc::downgrade(&table);
        motion.connect_motion(move |_, x, y| {
            if let Some(table) = own.upgrade() {
                table.point(Some(table.at(first, x, y).0));
            }
        });
        let own = Rc::downgrade(&table);
        motion.connect_leave(move |_| {
            if let Some(table) = own.upgrade() {
                table.point(None);
            }
        });
        half.scroller.add_controller(motion);
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        half.over.connect_get_child_position(move |_, child| {
            let table = own.upgrade()?;
            if child == table.field.upcast_ref::<gtk::Widget>() {
                return table.field_at(&a);
            }
            // The scroll bar has a place of its own.
            child.has_css_class("ob-edge").then(|| table.edge_at(&a, first)).flatten()
        });
    }

    let table_ = &table;
    table_.field.add_css_class("ob-sheet-field");
    table_.field.set_visible(false);
    table_.first.over.add_overlay(&table_.field);
    table_.first.over.set_clip_overlay(&table_.field, true);
    let (a, own) = (app.clone(), Rc::downgrade(&table));
    table.field.connect_activate(move |field| {
        let Some(table) = own.upgrade() else { return };
        let was = table.editing.borrow().clone();
        match was {
            Some(Editing::New) => {
                // It stays for the next one.
                let title = field.text().trim().to_string();
                if !title.is_empty() && table.create(&a, title) {
                    field.set_text("");
                }
            }
            Some(Editing::Title(id)) => {
                let next = table.below(&a, &id).unwrap_or(id);
                table.close(&a, true);
                table.activate(&a, next, Column::Title, false, true);
            }
            None => {}
        }
    });
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, own) = (app.clone(), Rc::downgrade(&table));
    keys.connect_key_pressed(move |_, key, _, _| {
        let Some(table) = own.upgrade().filter(|_| key == gdk::Key::Tab) else { return glib::Propagation::Proceed };
        let was = table.editing.borrow().clone();
        let Some(Editing::Title(id)) = was else { return glib::Propagation::Proceed };
        table.close(&a, true);
        let next = table.all().get(1).copied().unwrap_or(Column::Title);
        table.activate(&a, id, next, false, false);
        glib::Propagation::Stop
    });
    table.field.add_controller(keys);
    let (a, own) = (app.clone(), Rc::downgrade(&table));
    board::leaves(&table.field, move |escaped| {
        if let Some(table) = own.upgrade() {
            table.close(&a, !escaped);
            if escaped {
                table.focus();
            }
        }
    });

    let voices = ui::hbox(0);
    for voice in &table.voices {
        voices.append(voice);
        let keys = gtk::EventControllerKey::new();
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        keys.connect_key_pressed(move |_, key, _, mods| {
            own.upgrade().map_or(glib::Propagation::Proceed, |table| table.on_key(&a, key, mods))
        });
        voice.add_controller(keys);
        let (a, own) = (app.clone(), Rc::downgrade(&table));
        voice.connect_has_focus_notify(move |voice| {
            let Some(table) = own.upgrade().filter(|table| voice.has_focus() && table.active.borrow().is_none()) else {
                return;
            };
            // Tab came here before any cell was active.
            let a = a.clone();
            glib::idle_add_local_once(move || table.go(&a, 0, 0, false, false));
        });
    }

    let bar = |way, along: &gtk::Adjustment| {
        let bar = gtk::Scrollbar::new(way, Some(along));
        let weak = bar.downgrade();
        let needed = move |along: &gtk::Adjustment| {
            let (weak, needed) = (weak.clone(), along.upper() > along.page_size() + 0.5);
            // Not while the page is being laid out, which is when it is known.
            glib::idle_add_local_once(move || {
                if let Some(bar) = weak.upgrade() {
                    bar.set_visible(needed);
                }
            });
        };
        needed(along);
        along.connect_changed(needed);
        bar
    };
    let down = bar(gtk::Orientation::Vertical, &table.down());
    down.set_halign(gtk::Align::End);
    table.others.over.add_overlay(&down);
    let own = Rc::downgrade(&table);
    table.down().connect_changed(move |down| {
        // The line a new task is written in goes on being the last one.
        if own.upgrade().is_some_and(|table| *table.editing.borrow() == Some(Editing::New)) {
            let (down, end) = (down.clone(), down.upper());
            glib::idle_add_local_once(move || down.set_value(end));
        }
    });
    for along in [table.down(), table.across()] {
        let own = Rc::downgrade(&table);
        along.connect_value_changed(move |_| {
            if let Some(table) = own.upgrade() {
                table.first.over.queue_allocate();
                table.others.over.queue_allocate();
            }
        });
    }

    let body = ui::hbox(0);
    body.set_vexpand(true);
    body.append(&table.first.over);
    body.append(&table.others.over);
    let foot = ui::hbox(18);
    foot.add_css_class("ob-sheet-foot");
    foot.append(&table.count);
    foot.append(&table.late);
    foot.append(&ui::spacer());
    for (key, says) in [("Enter", "Edit cell"), ("Space", "Open task")] {
        let hint = ui::hbox(6);
        let key = ui::lbl(key, "kbd");
        key.set_valign(gtk::Align::Center);
        hint.append(&key);
        hint.append(&ui::lbl(says, ""));
        foot.append(&hint);
    }
    table.root.append(&table.head);
    table.root.append(&voices);
    table.root.append(&body);
    table.root.append(&bar(gtk::Orientation::Horizontal, &table.across()));
    table.root.append(&foot);
    (table.root.clone().upcast(), table)
}

/// Brings the Table to what the store has.
pub fn fill(app: &A, s: &State, table: &Rc<Table>) {
    let choices = s.sheets.get(&s.pid).cloned().unwrap_or_default();
    let mut tasks: Vec<&TaskItem> = s.lanes.iter().flat_map(|lane| pages::shown(s, lane)).collect();
    spreadsheet::sort(&mut tasks, choices.sort, &names(s));
    let places: std::collections::HashMap<&str, usize> =
        s.tasks.iter().enumerate().map(|(at, task)| (task.id.as_str(), at)).collect();
    table.rows.replace(tasks.iter().filter_map(|task| places.get(task.id.as_str()).copied()).collect());
    table.row_height.set(if s.dense { 30 } else { 36 });
    if s.chosen.is_empty() {
        table.anchor.replace(None);
    }

    let shown: Vec<Column> = choices.shown().collect();
    let key = format!("{shown:?}{:?}", choices.sort);
    table.choices.replace(choices);
    // Its columns first: the header is built from them.
    table.lay_out();
    if *table.head_key.borrow() != key {
        table.head_key.replace(key);
        build_head(app, table);
        table.lay_out();
    }

    let (had, need) = (table.model.n_items(), tasks.len() as u32 + 1);
    if need > had {
        table.model.splice(had, 0, &vec![""; (need - had) as usize]);
    } else if need < had {
        table.model.splice(need, had - need, &[]);
    }
    table.redraw(s);

    // The active cell goes with its task; one whose task or column is gone takes it along.
    let active = table.active.borrow().clone();
    if let Some((id, column)) = active {
        if table.row_of(s, &id).is_none() {
            table.active.replace(None);
        } else if column != Column::Title && !shown.contains(&column) {
            table.active.replace(Some((id, Column::Title)));
        }
    }
    let gone = matches!(&*table.editing.borrow(), Some(Editing::Title(id)) if table.row_of(s, id).is_none());
    if gone {
        table.editing.replace(None);
        table.field.set_visible(false);
    }
    table.place_edge();

    let today = ui::today();
    let late = tasks.iter().filter(|task| pages::is_overdue(task, &today)).count();
    table.count.set_text(&if tasks.len() == 1 { "1 task".to_string() } else { format!("{} tasks", tasks.len()) });
    table.late.set_text(&if late == 0 { String::new() } else { format!("{late} late") });
    app.toasts.host.set_margin_bottom(54);
}
