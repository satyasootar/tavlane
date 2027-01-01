//! The Timeline: a bar a task from its start to its due date, by module. Names, days, and bars are one
//! drawing with its own scroll bars, so they never drift apart, and only what is in view is drawn.
//! `gantt.rs` has the rules. The line with the keyboard is state, and `Voices` say it.

use std::cell::{Cell, OnceCell, RefCell};
use std::collections::HashSet;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib, graphene};
use gtk4 as gtk;
use tavlane_core::{ItemLink, LinkKind, TaskItem, TaskStatus};

use crate::calendar::{ring, set_dates, today};
use crate::gantt::{self, civil, weekday};
use crate::pen::{self, Line, NORMAL, Pen, Rect, STRONG, Voices};
use crate::picks::Pick;
use crate::ui::{self, Glyph};
use crate::{A, State, month, motion, pages, picks};

const HEAD: f64 = 44.0;
const ROW: f64 = 40.0;
/// An end of a bar that changes one date.
const GRIP: f64 = 8.0;
/// The scales, and how wide a day is in each.
pub const SCALES: [&str; 3] = ["Days", "Weeks", "Months"];
const WIDTHS: [f64; 3] = [88.0, 44.0, 15.0];

#[derive(Clone, PartialEq)]
enum Row {
    /// A module's line: its id (empty without one), name, done of total, first and last day.
    Module {
        id: String,
        name: String,
        done: usize,
        total: usize,
        from: i64,
        to: i64,
    },
    Task {
        at: usize,
        start: i64,
        end: i64,
    },
    /// The line that says how many tasks have no dates.
    Loose(usize),
    Undated(usize),
}

#[derive(Clone, Copy, PartialEq)]
enum Hold {
    Whole,
    Start,
    Due,
    /// A task without dates, on its way to a day.
    New,
}

struct Drag {
    task: TaskItem,
    hold: Hold,
    /// The day under the pointer as it was taken.
    from: i64,
    x: f64,
    y: f64,
}

pub struct Timeline {
    root: gtk::Overlay,
    area: Line,
    month: gtk::Label,
    scale_name: gtk::Label,
    down: gtk::Adjustment,
    across: gtk::Adjustment,
    voices: OnceCell<Voices>,
    tasks: RefCell<Vec<TaskItem>>,
    links: RefCell<Vec<ItemLink>>,
    rows: RefCell<Vec<Row>>,
    /// The timeline's first and last day.
    from: Cell<i64>,
    to: Cell<i64>,
    /// The day at the left edge, with its part: a resize or another scale stays on it.
    left: Cell<Option<f64>>,
    day: Cell<f64>,
    names: Cell<f64>,
    hover: Cell<Option<usize>>,
    active: RefCell<Option<String>>,
    drag: RefCell<Option<Drag>>,
    folded: RefCell<HashSet<String>>,
    open: Cell<bool>,
    /// A bar still on its way to its place, in pixels.
    glide: RefCell<Option<(String, f64)>>,
    turn: Cell<u32>,
}

impl Timeline {
    /// What a line is called: it finds the line again after a change.
    fn name(&self, row: &Row) -> String {
        match row {
            Row::Module { id, .. } => format!("m:{id}"),
            Row::Loose(_) => "loose".into(),
            Row::Task { at, .. } | Row::Undated(at) => self.tasks.borrow()[*at].id.clone(),
        }
    }

    fn row_named(&self, name: &str) -> Option<usize> {
        self.rows.borrow().iter().position(|row| self.name(row) == name)
    }

    fn active_row(&self) -> Option<usize> {
        self.active.borrow().as_ref().and_then(|name| self.row_named(name))
    }

    fn task(&self, row: usize) -> Option<TaskItem> {
        match self.rows.borrow().get(row)? {
            Row::Task { at, .. } | Row::Undated(at) => self.tasks.borrow().get(*at).cloned(),
            _ => None,
        }
    }

    /// Where a day begins, from the drawing's left.
    fn x(&self, day: i64) -> f64 {
        self.names.get() + (day - self.from.get()) as f64 * self.day.get() - self.across.value()
    }

    fn day_at(&self, x: f64) -> i64 {
        self.from.get() + ((x - self.names.get() + self.across.value()) / self.day.get()).floor() as i64
    }

    fn y(&self, row: usize) -> f64 {
        HEAD + row as f64 * ROW - self.down.value()
    }

    fn row_at(&self, y: f64) -> Option<usize> {
        let row = (y - HEAD + self.down.value()) / ROW;
        (y >= HEAD && row >= 0.0 && (row as usize) < self.rows.borrow().len()).then_some(row as usize)
    }

    /// The room for the days, right of the names.
    fn room(&self) -> f64 {
        (f64::from(self.area.width()) - self.names.get()).max(1.0)
    }

    /// The days a bar shows: where it is dragged to, while it is in the air.
    fn ends(&self, task: &TaskItem, start: i64, end: i64) -> (i64, i64) {
        match self.drag.borrow().as_ref().filter(|drag| drag.task.id == task.id) {
            Some(drag) => self.moved(drag).unwrap_or((start, end)),
            None => (start, end),
        }
    }

    fn moved(&self, drag: &Drag) -> Option<(i64, i64)> {
        let day = self.day_at(drag.x);
        let by = day - drag.from;
        if drag.hold == Hold::New {
            return (drag.x > self.names.get() && drag.y > HEAD).then_some((day, day));
        }
        let (start, end) = gantt::span(&drag.task)?;
        Some(match drag.hold {
            Hold::Start => month::resize(start, end, true, start + by),
            Hold::Due => month::resize(start, end, false, end + by),
            _ => (start + by, end + by),
        })
    }

    fn bar(&self, row: usize, start: i64, end: i64) -> Rect {
        let wide = (end - start + 1) as f64 * self.day.get();
        Rect::new(self.x(start) + 2.0, self.y(row) + 5.0, (wide - 4.0).max(8.0), 30.0)
    }

    fn draw(&self, app: &A, area: &Line, to: &gtk::Snapshot) {
        let Ok(s) = app.st.try_borrow() else { return };
        let pen = Pen { at: area.upcast_ref(), to };
        let (w, h, names, day) = (f64::from(area.width()), f64::from(area.height()), self.names.get(), self.day.get());
        let (now, day_text) = (today(), ui::today());
        let clip = |x: f64, y: f64, w: f64, h: f64| {
            to.push_clip(&graphene::Rect::new(x as f32, y as f32, w.max(0.0) as f32, h.max(0.0) as f32));
        };
        let first = self.day_at(names);
        let last = self.day_at(w) + 1;
        clip(names, 0.0, w - names, h);
        for at in first..=last {
            if weekday(at) >= 5 {
                pen.fill("sunk", self.x(at), 0.0, day, h);
            }
        }
        for at in first..=last {
            // A narrow day has no room for its number: then only Mondays say theirs.
            if day < 24.0 && weekday(at) != 0 && at != now {
                continue;
            }
            if day < 24.0 && at != now && (at - now).abs() < 2 {
                continue;
            }
            let (_, _, of_month) = civil(at);
            let text = if day >= 80.0 {
                format!("{} {of_month}", &month::DAYS[weekday(at) as usize][..3])
            } else {
                of_month.to_string()
            };
            let line = pen::layout(area, &text, 80.0, 1, 12, if at == now { STRONG } else { NORMAL });
            let (tw, th) = line.pixel_size();
            let tone = ui::color(if at == now { "accent" } else { "text3" });
            pen.write(
                &line,
                (self.x(at) + (day - f64::from(tw)) / 2.0).round(),
                ((HEAD - f64::from(th)) / 2.0).round(),
                tone,
            );
        }
        to.pop();
        let rows = self.rows.borrow();
        let tasks = self.tasks.borrow();
        let active = self.active_row().filter(|_| self.voices.get().is_some_and(Voices::have_it));
        let begin = (self.down.value() / ROW) as usize;
        let count = ((h - HEAD) / ROW) as usize + 2;
        clip(0.0, HEAD, w, h - HEAD);
        for (at, row) in rows.iter().enumerate().skip(begin).take(count) {
            let task = match row {
                Row::Task { at, .. } | Row::Undated(at) => Some(&tasks[*at]),
                _ => None,
            };
            let chosen = task.is_some_and(|task| s.selected.as_ref() == Some(&task.id));
            if chosen || self.hover.get() == Some(at) {
                pen.fill(if chosen { "selected" } else { "hover" }, 0.0, self.y(at), w, ROW);
            }
        }
        to.pop();

        // Today, behind the bars.
        clip(names, 0.0, w - names, h);
        pen.fill("accent", self.x(now) + day / 2.0 - 0.75, HEAD - 8.0, 1.5, h);
        to.pop();
        clip(names, HEAD, w - names, h - HEAD);
        for (at, row) in rows.iter().enumerate().skip(begin).take(count) {
            match row {
                Row::Module { from, to, .. } => {
                    let bar = self.bar(at, *from, *to);
                    pen.corners(Rect::new(bar.x, self.y(at) + 18.0, bar.w, 4.0), [2.0; 4], ui::color("strong"), None);
                }
                Row::Task { at: index, start, end } => {
                    let task = &tasks[*index];
                    let (start, end) = self.ends(task, *start, *end);
                    let mut bar = self.bar(at, start, end);
                    if let Some((_, far)) = self.glide.borrow().as_ref().filter(|(id, _)| *id == task.id) {
                        bar.x += far;
                    }
                    self.draw_bar(&pen, &s, task, bar, end, &day_text, active == Some(at));
                }
                _ => {}
            }
        }
        self.draw_links(app, to, &rows, &tasks, active);
        self.draw_tag(&pen, &rows, &tasks);
        to.pop();

        clip(0.0, HEAD, names, h - HEAD);
        let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
        for (at, row) in rows.iter().enumerate().skip(begin).take(count) {
            let y = self.y(at);
            match row {
                Row::Module { id, name, done, total, .. } => {
                    pen.glyph(&Glyph::Icon("layers"), 20.0, y + 12.0, 16.0, "text");
                    let count = format!("{done} of {total}");
                    let wide = f64::from(pen::layout(area, &count, 80.0, 1, 12, NORMAL).pixel_size().0);
                    pen.text(&count, names - 16.0 - wide, y, 80.0, ROW, 12, NORMAL, "text3");
                    let used = pen.text(name, 44.0, y, names - 90.0 - wide, ROW, 13, STRONG, "text");
                    let folded = self.folded.borrow().contains(id);
                    if folded || self.hover.get() == Some(at) {
                        let icon = if folded { "chevron" } else { "chevron-down" };
                        pen.glyph(&Glyph::Icon(icon), 48.0 + used, y + 14.0, 12.0, "text3");
                    }
                }
                Row::Task { at: index, start, end } => {
                    let task = &tasks[*index];
                    let own =
                        self.hover.get() == Some(at) || s.selected.as_ref() == Some(&task.id) || active == Some(at);
                    let says = if own { gantt::duration(*start, *end) } else { String::new() };
                    self.draw_name(&pen, key, task, y, &says);
                }
                Row::Undated(index) => {
                    let says = if self.hover.get() == Some(at) || active == Some(at) { "Set date" } else { "" };
                    self.draw_name(&pen, key, &tasks[*index], y, says);
                }
                Row::Loose(count) => {
                    let says =
                        if *count == 1 { "1 task has no dates".into() } else { format!("{count} tasks have no dates") };
                    let used = pen.text(&says, 20.0, y, names - 50.0, ROW, 13, NORMAL, "text2");
                    let icon = if self.open.get() { "chevron-down" } else { "chevron" };
                    pen.glyph(&Glyph::Icon(icon), 26.0 + used, y + 14.0, 12.0, "text3");
                }
            }
            if active == Some(at) {
                pen.ring(Rect::new(2.0, y + 2.0, names - 5.0, ROW - 4.0), 6.0);
            }
        }
        to.pop();
        pen.fill("line", names - 1.0, 0.0, 1.0, h);
        pen.fill("line", 0.0, HEAD - 1.0, w, 1.0);
    }

    fn draw_name(&self, pen: &Pen, key: &str, task: &TaskItem, y: f64, says: &str) {
        let names = self.names.get();
        let wide = if says.is_empty() {
            0.0
        } else {
            f64::from(pen::layout(pen.at, says, 90.0, 1, 12, NORMAL).pixel_size().0)
        };
        pen.text(&pages::task_id(key, task), 28.0, y, 56.0, ROW, 12, NORMAL, "text3");
        let tone = if task.status == TaskStatus::Done { "text2" } else { "text" };
        pen.text(
            &task.title,
            88.0,
            y,
            names - 88.0 - 16.0 - if wide > 0.0 { wide + 10.0 } else { 0.0 },
            ROW,
            13,
            NORMAL,
            tone,
        );
        pen.text(says, names - 16.0 - wide, y, 90.0, ROW, 12, NORMAL, "text3");
    }

    #[allow(clippy::too_many_arguments)]
    fn draw_bar(&self, pen: &Pen, s: &State, task: &TaskItem, bar: Rect, end: i64, today: &str, active: bool) {
        let (names, right) = (self.names.get(), f64::from(self.area.width()));
        // A bar out of view: an arrow at that side goes to it.
        if bar.x + bar.w <= names {
            return pen.glyph(&Glyph::Icon("back"), names + 6.0, bar.y + 7.0, 16.0, "text3");
        }
        if bar.x >= right {
            return pen.glyph(&Glyph::Icon("chevron"), right - 30.0, bar.y + 7.0, 16.0, "text3");
        }
        let edge = match () {
            _ if s.selected.as_ref() == Some(&task.id) => "accent",
            _ if pages::is_overdue(task, today) => "late",
            _ => "strong",
        };
        pen.card(bar, 7.0, "raised", edge);
        // The ring and the date stay in view while the bar begins before it.
        let x = bar.x.max(names) + 9.0;
        let room = bar.x + bar.w - x - 6.0;
        if room > 14.0 {
            pen.glyph(&ring(s, task), x, bar.y + 8.0, 14.0, "text3");
            let tone = if task.status == TaskStatus::Done { "text3" } else { "text2" };
            let line = pen::layout(pen.at, &month::short(end), 80.0, 1, 12, NORMAL);
            let (wide, high) = line.pixel_size();
            if f64::from(wide) + 21.0 <= room {
                pen.write(&line, x + 21.0, bar.y + ((30.0 - f64::from(high)) / 2.0).round(), ui::color(tone));
            }
        }
        if active {
            pen.ring(Rect::new(bar.x - 2.0, bar.y - 2.0, bar.w + 4.0, bar.h + 4.0), 8.0);
        }
    }

    /// `blocks` links as curves, only for the task under the pointer or with the keyboard. Late: it starts
    /// before the open one that blocks it ends.
    fn draw_links(&self, app: &A, to: &gtk::Snapshot, rows: &[Row], tasks: &[TaskItem], active: Option<usize>) {
        if self.drag.borrow().is_some() {
            return;
        }
        let Some(Row::Task { at, .. }) = self.hover.get().or(active).and_then(|row| rows.get(row)) else { return };
        let id = &tasks[*at].id;
        let place = |id: &str| {
            rows.iter().enumerate().find_map(|(row, one)| match one {
                Row::Task { at, start, end } if tasks[*at].id == id => Some((row, &tasks[*at], *start, *end)),
                _ => None,
            })
        };
        let links = self.links.borrow();
        let own = links.iter().filter(|link| link.source_item == *id || link.target_item.as_ref() == Some(id));
        for link in own {
            let ends = place(&link.source_item).zip(link.target_item.as_deref().and_then(place));
            let Some(((a, blocks, a0, a1), (b, _, b0, b1))) = ends else { continue };
            let (from, to_) = (self.bar(a, a0, a1), self.bar(b, b0, b1));
            let late = blocks.status != TaskStatus::Done && b0 <= a1;
            let cr =
                to.append_cairo(&graphene::Rect::new(0.0, 0.0, self.area.width() as f32, self.area.height() as f32));
            let tone = if late { ui::color("late") } else { app.accent() };
            cr.set_source_rgba(tone.0, tone.1, tone.2, 1.0);
            cr.set_line_width(1.5);
            let (x1, y1, x2, y2) = (from.x + from.w, from.y + 15.0, to_.x, to_.y + 15.0);
            let bend = ((x2 - x1).abs() / 2.0).clamp(24.0, 80.0);
            cr.move_to(x1, y1);
            cr.curve_to(x1 + bend, y1, x2 - bend, y2, x2 - 1.0, y2);
            let _ = cr.stroke();
            cr.move_to(x2 - 6.0, y2 - 4.0);
            cr.line_to(x2 - 1.0, y2);
            cr.line_to(x2 - 6.0, y2 + 4.0);
            let _ = cr.stroke();
        }
    }

    /// The dates of the bar in the air, over it.
    fn draw_tag(&self, pen: &Pen, rows: &[Row], tasks: &[TaskItem]) {
        let drag = self.drag.borrow();
        let Some((drag, (start, end))) = drag.as_ref().and_then(|drag| Some((drag, self.moved(drag)?))) else { return };
        let row = rows.iter().position(|row| matches!(row, Row::Task { at, .. } if tasks[*at].id == drag.task.id));
        let mut bar = self.bar(row.unwrap_or(0), start, end);
        if row.is_none() {
            bar.y = drag.y - 15.0;
            pen.card(bar, 7.0, "raised", "accent");
        }
        let says =
            if start == end { month::short(end) } else { format!("{} - {}", month::short(start), month::short(end)) };
        let line = pen::layout(pen.at, &says, 200.0, 1, 12, STRONG);
        let (wide, high) = line.pixel_size();
        let x = bar.x.max(self.names.get() + 4.0);
        let y = if bar.y - 26.0 < HEAD { bar.y + 34.0 } else { bar.y - 26.0 };
        pen.corners(Rect::new(x, y, f64::from(wide) + 16.0, 22.0), [6.0; 4], ui::color("text"), None);
        pen.write(&line, x + 8.0, y + ((22.0 - f64::from(high)) / 2.0).round(), ui::color("page"));
    }

    /// Fits the scroll bars to what there is, with the left edge on the day it was on.
    fn measure(&self) {
        if self.area.width() == 0 {
            return;
        }
        let (room, day) = (self.room(), self.day.get());
        // It opens with today two fifths in.
        let left = self.left.get().unwrap_or_else(|| today() as f64 + 0.5 - room * 0.4 / day);
        let at = ((left - self.from.get() as f64) * day).max(0.0);
        let wide = ((self.to.get() - self.from.get() + 1) as f64 * day).max(at + room);
        self.across.configure(at.round(), 0.0, wide, day, room, room);
        self.left.set(Some(left));
        let high = f64::from(self.area.height()) - HEAD;
        let rows = self.rows.borrow().len() as f64 * ROW + 24.0;
        self.down.configure(self.down.value().min((rows - high).max(0.0)), 0.0, rows.max(high), ROW, high, high);
        self.name_month();
        self.area.queue_draw();
    }

    fn name_month(&self) {
        let (year, month, _) = civil(self.day_at(self.names.get()));
        self.month.set_text(&format!("{} {year}", month::MONTHS[month as usize - 1]));
    }

    /// Brings a day to two fifths from the left, in 240 ms.
    fn show_day(self: &Rc<Self>, day: i64) {
        let far = ((day - self.from.get()) as f64 + 0.5) * self.day.get() - self.room() * 0.4;
        let (from, turn, own) = (self.across.value(), self.turn.get() + 1, Rc::downgrade(self));
        self.turn.set(turn);
        motion::run(&self.area, 240, move |left| {
            let Some(own) = own.upgrade().filter(|own| own.turn.get() == turn) else { return false };
            own.across.set_value((far + (from - far) * left).round());
            true
        });
    }

    /// Another scale, with the day at `x` staying where it is.
    fn zoom(&self, app: &A, scale: usize, x: Option<f64>) {
        let scale = scale.min(2);
        if app.st.borrow().timeline_scale == scale {
            return;
        }
        let x = x.filter(|x| *x > self.names.get()).unwrap_or(self.names.get() + self.room() * 0.4) - self.names.get();
        let day = self.from.get() as f64 + (x + self.across.value()) / self.day.get();
        app.st.borrow_mut().timeline_scale = scale;
        app.save_settings();
        self.day.set(WIDTHS[scale]);
        self.scale_name.set_text(SCALES[scale]);
        self.left.set(Some(day - x / WIDTHS[scale]));
        self.measure();
    }

    /// Gives the keyboard to a line, and brings it into view.
    fn activate(self: &Rc<Self>, app: &A, row: usize) {
        let Some(line) = self.rows.borrow().get(row).cloned() else { return };
        self.active.replace(Some(self.name(&line)));
        let top = row as f64 * ROW;
        self.down.clamp_page(top, top + ROW);
        self.say(app, &line);
        self.area.queue_draw();
    }

    fn say(&self, app: &A, line: &Row) {
        let task = |at: usize| {
            let s = app.st.borrow();
            let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
            pages::says(&s, key, &self.tasks.borrow()[at])
        };
        let says = match line {
            Row::Module { name, done, total, from, to, .. } => {
                format!("{name}, {done} of {total} done, {} to {}", month::short(*from), month::short(*to))
            }
            Row::Task { at, start, end } => {
                format!(
                    "{}, {} to {}, {}",
                    task(*at),
                    month::short(*start),
                    month::short(*end),
                    gantt::duration(*start, *end)
                )
            }
            Row::Loose(count) => format!("{count} tasks have no dates"),
            Row::Undated(at) => format!("{}, no date", task(*at)),
        };
        if let Some(voices) = self.voices.get() {
            voices.say(&says);
        }
    }

    pub fn focus(&self) {
        if let Some(voices) = self.voices.get() {
            voices.grab();
        }
    }

    pub fn focused(&self) -> Option<String> {
        self.voices.get().filter(|voices| voices.have_it())?;
        self.task(self.active_row()?).map(|task| task.id)
    }

    /// Folds or opens what a line stands over, or opens its task.
    fn press(self: &Rc<Self>, app: &A, row: usize) {
        match self.rows.borrow().get(row).cloned() {
            Some(Row::Module { id, .. }) => {
                let mut folded = self.folded.borrow_mut();
                if !folded.remove(&id) {
                    folded.insert(id);
                }
            }
            Some(Row::Loose(_)) => self.open.set(!self.open.get()),
            Some(_) => return app.select(self.task(row).map(|task| task.id)),
            None => return,
        }
        self.lay_out(&app.st.borrow());
    }

    /// The date list of a task without dates, under its line.
    fn set_day(&self, app: &A, row: usize) {
        let Some(task) = self.task(row) else { return };
        let at = Rect::new(self.names.get() - 80.0, self.y(row), 1.0, ROW);
        let mark = ui::hbox(0);
        mark.set_can_target(false);
        mark.set_halign(gtk::Align::Start);
        mark.set_valign(gtk::Align::Start);
        mark.set_margin_start(at.x.max(0.0) as i32);
        mark.set_margin_top(at.y.max(0.0) as i32);
        mark.set_size_request(1, ROW as i32);
        self.root.add_overlay(&mark);
        let (a, root) = (app.clone(), self.root.clone());
        glib::idle_add_local_once(move || {
            picks::show(&a, Pick::Due, vec![task.id], &mark);
            root.remove_overlay(&mark);
        });
    }

    fn on_key(self: &Rc<Self>, app: &A, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        if mods.contains(gdk::ModifierType::CONTROL_MASK) {
            return glib::Propagation::Proceed;
        }
        let (row, last) = (self.active_row(), self.rows.borrow().len().saturating_sub(1));
        let by = i64::from(key == Key::Right) - i64::from(key == Key::Left);
        if mods.contains(gdk::ModifierType::ALT_MASK) {
            let Some(row) = row.filter(|_| by != 0) else { return glib::Propagation::Proceed };
            if let Some(task) = self.task(row)
                && let Some((start, end)) = gantt::span(&task)
            {
                let only = mods.contains(gdk::ModifierType::SHIFT_MASK);
                let (start, end) =
                    if only { month::resize(start, end, false, end + by) } else { (start + by, end + by) };
                self.save(app, &task, start, end);
                if !only {
                    self.slide(task.id, -by as f64 * self.day.get());
                }
            }
            return glib::Propagation::Stop;
        }
        match key {
            Key::Up => self.activate(app, row.map_or(0, |row| row.saturating_sub(1))),
            Key::Down => self.activate(app, row.map_or(0, |row| (row + 1).min(last))),
            Key::Home => self.activate(app, 0),
            Key::End => self.activate(app, last),
            Key::Page_Up => self.activate(app, row.unwrap_or(0).saturating_sub(10)),
            Key::Page_Down => self.activate(app, (row.unwrap_or(0) + 10).min(last)),
            Key::Left | Key::Right => self.across.set_value(self.across.value() + by as f64 * self.day.get().max(44.0)),
            Key::Return | Key::KP_Enter | Key::space => {
                if let Some(row) = row {
                    self.press(app, row);
                }
            }
            Key::t | Key::T => self.show_day(today()),
            Key::d | Key::D => {
                if let Some(row) = row {
                    self.set_day(app, row);
                }
            }
            _ => return glib::Propagation::Proceed,
        }
        glib::Propagation::Stop
    }

    /// Writes only the dates a task has: one with a due date alone keeps no start, until an end is pulled.
    fn save(&self, app: &A, task: &TaskItem, start: i64, end: i64) {
        let both = task.start_date.is_some() && task.due_date.is_some() || start != end;
        let (start, due) = match () {
            _ if both => (Some(start), Some(end)),
            _ if task.due_date.is_none() && task.start_date.is_some() => (Some(start), None),
            _ => (None, Some(end)),
        };
        set_dates(app, task, start, due);
    }

    fn slide(self: &Rc<Self>, id: String, far: f64) {
        let own = Rc::downgrade(self);
        motion::run(&self.area, 180, move |left| {
            let Some(own) = own.upgrade() else { return false };
            own.glide.replace((left > 0.0).then(|| (id.clone(), far * left)));
            own.area.queue_draw();
            true
        });
    }

    /// The bar under a place, and how it is held there.
    fn bar_at(&self, x: f64, y: f64) -> Option<(TaskItem, Hold)> {
        let row = self.row_at(y)?;
        let task = self.task(row)?;
        match self.rows.borrow()[row] {
            Row::Undated(_) => (x < self.names.get()).then_some((task, Hold::New)),
            Row::Task { start, end, .. } if x > self.names.get() => {
                let bar = self.bar(row, start, end);
                bar.has(x, y).then(|| {
                    let grip = GRIP.min(bar.w / 3.0);
                    let hold = match x - bar.x {
                        left if left < grip => Hold::Start,
                        left if left >= bar.w - grip => Hold::Due,
                        _ => Hold::Whole,
                    };
                    (task, hold)
                })
            }
            _ => None,
        }
    }

    fn click(self: &Rc<Self>, app: &A, x: f64, y: f64) {
        let Some(row) = self.row_at(y) else { return };
        let line = self.rows.borrow()[row].clone();
        self.activate(app, row);
        match line {
            Row::Task { start, end, .. } if x > self.names.get() => {
                let bar = self.bar(row, start, end);
                let (names, right) = (self.names.get(), f64::from(self.area.width()));
                let arrow = bar.x + bar.w <= names && x < names + 28.0 || bar.x >= right && x > right - 36.0;
                if arrow {
                    self.show_day(start);
                } else if bar.has(x, y) {
                    self.press(app, row);
                }
            }
            Row::Undated(_) if x > self.names.get() - 74.0 && x < self.names.get() => self.set_day(app, row),
            _ if x < self.names.get() => self.press(app, row),
            _ => {}
        }
    }

    fn lay_out(&self, s: &State) {
        let tasks = self.tasks.borrow();
        let chart = gantt::plan(&tasks.iter().collect::<Vec<_>>(), &s.modules, today());
        let at = |task: &TaskItem| tasks.iter().position(|one| one.id == task.id).unwrap_or(0);
        let mut rows = Vec::new();
        for group in &chart.groups {
            let id = group.module.map_or(String::new(), |module| module.id.clone());
            let folded = self.folded.borrow().contains(&id);
            rows.push(Row::Module {
                name: group.module.map_or("No module".into(), |module| module.name.clone()),
                done: group.done,
                total: group.total,
                from: group.bars.iter().map(|bar| bar.start).min().unwrap_or(0),
                to: group.bars.iter().map(|bar| bar.end).max().unwrap_or(0),
                id,
            });
            if !folded {
                rows.extend(group.bars.iter().map(|bar| Row::Task {
                    at: at(bar.task),
                    start: bar.start,
                    end: bar.end,
                }));
            }
        }
        if !chart.unscheduled.is_empty() {
            rows.push(Row::Loose(chart.unscheduled.len()));
            if self.open.get() {
                rows.extend(chart.unscheduled.iter().map(|task| Row::Undated(at(task))));
            }
        }
        self.from.set(chart.from);
        self.to.set(chart.to);
        self.rows.replace(rows);
        drop(tasks);
        self.measure();
    }

    /// What a test run shows (`TAVLANE_PAGE`): a bar in the air, or the tasks without dates.
    pub fn test_state(self: &Rc<Self>, app: &A, dragging: bool) {
        if !dragging {
            self.open.set(true);
            return self.lay_out(&app.st.borrow());
        }
        let row = self.rows.borrow().iter().position(|row| matches!(row, Row::Task { .. }));
        let Some((row, task)) = row.and_then(|row| Some((row, self.task(row)?))) else { return };
        let Some((start, _)) = gantt::span(&task) else { return };
        self.left.set(Some(start as f64 - 2.0));
        self.measure();
        let (x, y) = (self.x(start + 3), self.y(row));
        self.drag.replace(Some(Drag { task, hold: Hold::Whole, from: start, x, y }));
        self.area.queue_draw();
    }
}

pub fn build(app: &A) -> (gtk::Widget, Rc<Timeline>) {
    let (scale, compact) = {
        let s = app.st.borrow();
        (s.timeline_scale.min(2), s.compact)
    };
    let timeline = Rc::new_cyclic(|own: &std::rc::Weak<Timeline>| {
        let (a, own) = (app.clone(), own.clone());
        Timeline {
            root: gtk::Overlay::new(),
            area: Line::new((0, 0), move |area, to| {
                if let Some(own) = own.upgrade() {
                    own.draw(&a, area, to);
                }
            }),
            month: ui::lbl("", "strong"),
            scale_name: ui::lbl(SCALES[scale], ""),
            down: gtk::Adjustment::default(),
            across: gtk::Adjustment::default(),
            voices: OnceCell::new(),
            tasks: RefCell::default(),
            links: RefCell::default(),
            rows: RefCell::default(),
            from: Cell::default(),
            to: Cell::default(),
            left: Cell::default(),
            day: Cell::new(WIDTHS[scale]),
            names: Cell::new(if compact { 260.0 } else { 336.0 }),
            hover: Cell::default(),
            active: RefCell::default(),
            drag: RefCell::default(),
            folded: RefCell::default(),
            open: Cell::default(),
            glide: RefCell::default(),
            turn: Cell::default(),
        }
    });
    let names = timeline.names.get();

    let (a, own) = (app.clone(), Rc::downgrade(&timeline));
    let key = move |key, mods| own.upgrade().map_or(glib::Propagation::Proceed, |own| own.on_key(&a, key, mods));
    let own = Rc::downgrade(&timeline);
    let turned = move |on| {
        let Some(own) = own.upgrade() else { return };
        if on && own.active_row().is_none() {
            let first = own.rows.borrow().first().map(|row| own.name(row));
            own.active.replace(first);
        }
        own.area.queue_draw();
    };
    let voices = Voices::new("Timeline", key, turned);
    let whole = ui::vbox(0);
    whole.append(&voices.root);
    let _ = timeline.voices.set(voices);
    timeline.area.set_vexpand(true);
    timeline.area.set_hexpand(true);
    whole.append(&timeline.area);
    timeline.root.set_child(Some(&whole));
    // Tells the size as it changes: the drawing has no scroller that would.
    let sizes = gtk::DrawingArea::new();
    sizes.set_can_target(false);
    let own = Rc::downgrade(&timeline);
    sizes.connect_resize(move |_, _, _| {
        let own = own.clone();
        glib::idle_add_local_once(move || {
            own.upgrade().inspect(|own| own.measure());
        });
    });
    timeline.root.add_overlay(&sizes);

    let head = ui::hbox(4);
    head.set_halign(gtk::Align::Start);
    head.set_valign(gtk::Align::Start);
    head.set_size_request(names as i32 - 2, HEAD as i32 - 2);
    timeline.month.set_margin_start(20);
    timeline.month.set_hexpand(true);
    head.append(&timeline.month);
    let own = Rc::downgrade(&timeline);
    head.append(&ui::text_button("Today", "bare", move || {
        own.upgrade().inspect(|own| own.show_day(today()));
    }));
    let inside = ui::hbox(4);
    inside.append(&timeline.scale_name);
    inside.append(&ui::glyph(Glyph::Icon("chevron-down"), 12));
    let button = ui::button(&inside, "bare", "Scale", || {});
    let (a, own) = (app.clone(), Rc::downgrade(&timeline));
    button.connect_clicked(move |button| {
        let items = SCALES.iter().enumerate().map(|(scale, name)| {
            let (a, own) = (a.clone(), own.clone());
            ui::item(name, move || {
                own.upgrade().inspect(|own| own.zoom(&a, scale, None));
            })
        });
        ui::show_at(&a, &ui::menu(items.collect()), button, 0, button.height(), gtk::PositionType::Bottom);
    });
    button.set_margin_end(8);
    head.append(&button);
    timeline.root.add_overlay(&head);

    let bar = |orientation, adjustment: &gtk::Adjustment| {
        let bar = gtk::Scrollbar::new(orientation, Some(adjustment));
        bar.add_css_class("ob-thin");
        bar
    };
    let across = bar(gtk::Orientation::Horizontal, &timeline.across);
    across.set_valign(gtk::Align::End);
    across.set_margin_start(names as i32);
    timeline.root.add_overlay(&across);
    let down = bar(gtk::Orientation::Vertical, &timeline.down);
    down.set_halign(gtk::Align::End);
    down.set_margin_top(HEAD as i32);
    timeline.root.add_overlay(&down);
    let own = Rc::downgrade(&timeline);
    timeline.across.connect_value_changed(move |across| {
        let Some(own) = own.upgrade() else { return };
        own.left.set(Some(own.from.get() as f64 + across.value() / own.day.get()));
        own.name_month();
        own.area.queue_draw();
    });
    let own = Rc::downgrade(&timeline);
    timeline.down.connect_value_changed(move |_| {
        own.upgrade().inspect(|own| own.area.queue_draw());
    });
    let shows = |bar: &gtk::Scrollbar| {
        let bar = bar.clone();
        move |of: &gtk::Adjustment| bar.set_visible(of.upper() > of.page_size() + 1.0)
    };
    timeline.down.connect_changed(shows(&down));
    timeline.across.connect_changed(shows(&across));

    point(app, &timeline);
    carry(app, &timeline);
    (timeline.root.clone().upcast(), timeline)
}

/// Clicks, the wheel, and what is under the pointer.
fn point(app: &A, timeline: &Rc<Timeline>) {
    let click = gtk::GestureClick::new();
    click.set_button(1);
    let (a, own) = (app.clone(), Rc::downgrade(timeline));
    click.connect_released(move |_, _, x, y| {
        own.upgrade().inspect(|own| own.click(&a, x, y));
    });
    timeline.area.add_controller(click);
    let (a, own) = (app.clone(), Rc::downgrade(timeline));
    ui::on_right_click(&timeline.area, move |x, y| {
        let Some(own) = own.upgrade() else { return };
        if let Some(task) = own.row_at(y).and_then(|row| own.task(row)) {
            ui::context_menu(&own.root, x, y, pages::task_items(&a, &task));
        }
    });
    let motion = gtk::EventControllerMotion::new();
    let pointer = Rc::new(Cell::new(0.0));
    let (own, at) = (Rc::downgrade(timeline), pointer.clone());
    motion.connect_motion(move |_, x, y| {
        let Some(own) = own.upgrade() else { return };
        at.set(x);
        let row = own.row_at(y);
        if own.hover.replace(row) != row {
            own.area.queue_draw();
        }
        let cursor = match own.bar_at(x, y) {
            Some((_, Hold::Start | Hold::Due)) => Some("ew-resize"),
            Some(_) => Some("pointer"),
            None if x < own.names.get() && row.is_some() => Some("pointer"),
            None => None,
        };
        own.area.set_cursor_from_name(cursor);
    });
    let own = Rc::downgrade(timeline);
    motion.connect_leave(move |_| {
        let Some(own) = own.upgrade() else { return };
        own.hover.set(None);
        own.area.queue_draw();
    });
    timeline.area.add_controller(motion);
    let wheel = gtk::EventControllerScroll::new(gtk::EventControllerScrollFlags::BOTH_AXES);
    let (a, own, turned) = (app.clone(), Rc::downgrade(timeline), Cell::new(0.0));
    wheel.connect_scroll(move |wheel, dx, dy| {
        let Some(own) = own.upgrade() else { return glib::Propagation::Proceed };
        let mods = wheel.current_event_state();
        if mods.contains(gdk::ModifierType::CONTROL_MASK) {
            // A touchpad sends many small steps for one of a wheel.
            turned.set(turned.get() + dy);
            if turned.get().abs() >= 1.0 {
                let now = a.st.borrow().timeline_scale;
                own.zoom(&a, if turned.get() > 0.0 { now + 1 } else { now.saturating_sub(1) }, Some(pointer.get()));
                turned.set(0.0);
            }
            return glib::Propagation::Stop;
        }
        let step = if wheel.unit() == gdk::ScrollUnit::Surface { 1.0 } else { 60.0 };
        let (dx, dy) = if mods.contains(gdk::ModifierType::SHIFT_MASK) && dx == 0.0 { (dy, 0.0) } else { (dx, dy) };
        own.across.set_value(own.across.value() + dx * step);
        own.down.set_value(own.down.value() + dy * step);
        glib::Propagation::Stop
    });
    timeline.area.add_controller(wheel);
}

fn carry(app: &A, timeline: &Rc<Timeline>) {
    let drag = gtk::GestureDrag::new();
    let held: Rc<RefCell<Option<(TaskItem, Hold)>>> = Rc::default();
    let (own, takes) = (Rc::downgrade(timeline), held.clone());
    drag.connect_drag_begin(move |gesture, x, y| {
        let Some(own) = own.upgrade() else { return };
        takes.replace(own.bar_at(x, y));
        if takes.borrow().is_none() {
            gesture.set_state(gtk::EventSequenceState::Denied);
        }
    });
    let (own, takes) = (Rc::downgrade(timeline), held);
    drag.connect_drag_update(move |gesture, dx, dy| {
        let (Some(own), Some((x, y))) = (own.upgrade(), gesture.start_point()) else { return };
        if own.drag.borrow().is_none() {
            let Some((task, hold)) = takes.borrow_mut().take_if(|_| dx.hypot(dy) > 5.0) else { return };
            gesture.set_state(gtk::EventSequenceState::Claimed);
            let from = own.day_at(x);
            own.drag.replace(Some(Drag { task, hold, from, x, y }));
        }
        if let Some(drag) = own.drag.borrow_mut().as_mut() {
            (drag.x, drag.y) = (x + dx, y + dy);
        }
        own.area.queue_draw();
    });
    let end = {
        let (a, own) = (app.clone(), Rc::downgrade(timeline));
        move |save: bool| {
            let Some(own) = own.upgrade() else { return };
            let Some(drag) = own.drag.take() else { return };
            if let Some((start, end)) = own.moved(&drag).filter(|_| save) {
                own.save(&a, &drag.task, start, end);
            }
            // The bar has the keyboard afterwards, so Alt and an arrow go on from there.
            let count = own.rows.borrow().len();
            let row = (0..count).find(|row| own.task(*row).is_some_and(|task| task.id == drag.task.id));
            row.inspect(|row| own.activate(&a, *row));
            own.area.queue_draw();
        }
    };
    let drop = end.clone();
    drag.connect_drag_end(move |_, _, _| drop(true));
    drag.connect_cancel(move |_, _| end(false));
    timeline.area.add_controller(drag.clone());
    let own = Rc::downgrade(timeline);
    ui::on_escape(&app.win, &timeline.root, move || {
        let Some(own) = own.upgrade() else { return false };
        let had = own.drag.take().is_some();
        if had {
            drag.set_state(gtk::EventSequenceState::Denied);
            own.area.queue_draw();
        }
        had
    });
}

/// Brings the bars up to date with the tasks as they are.
pub fn fill(app: &A, s: &State, timeline: &Rc<Timeline>) {
    let tasks: Vec<TaskItem> = s.lanes.iter().flat_map(|lane| pages::shown(s, lane)).cloned().collect();
    timeline.tasks.replace(tasks);
    let links = app.store.item_links(None).unwrap_or_default();
    timeline.links.replace(links.into_iter().filter(|link| link.kind == LinkKind::Blocks).collect());
    timeline.lay_out(s);
}
