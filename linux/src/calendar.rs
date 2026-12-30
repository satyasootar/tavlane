//! The Calendar: a month or one week of days, with the open tasks that have no date beside it. The days
//! are one drawing that finds what is under the pointer itself; `month.rs` has the rules. The day with
//! the keyboard is state, and `Voices` say it.

use std::cell::{Cell, OnceCell, RefCell};
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib, graphene};
use gtk4 as gtk;
use serde_json::json;
use tavlane_core::{TaskItem, TaskStatus};

use crate::gantt::{day_number, iso, span, weekday};
use crate::pen::{self, Line, NORMAL, Pen, Rect, STRONG, Voices};
use crate::ui::{self, Glyph};
use crate::{A, State, month, motion, new_task, pages, picks};

/// Where a day's tasks begin, under its number.
const TOP: f64 = 34.0;
/// A line of bars: 24 px and a gap.
const LINE: f64 = 28.0;
/// Room for "2 more".
const MORE: f64 = 20.0;
const LEAST: i32 = 98;
/// A card without a date, with the gap under it.
const CARD: f64 = 67.0;
const SIDE: i32 = 248;

#[derive(Clone, Debug, PartialEq)]
enum What {
    /// A task's piece in a week: its place in `tasks`, and whether it goes on before and after.
    Task {
        at: usize,
        ranged: bool,
        before: bool,
        after: bool,
    },
    More {
        day: i64,
        count: usize,
    },
}

#[derive(Clone, Debug)]
struct Spot {
    what: What,
    at: Rect,
}

#[derive(Clone, Copy, PartialEq)]
enum Over {
    Nothing,
    Day(i64),
    Side,
}

#[derive(Clone, Copy, PartialEq)]
enum Hold {
    /// The whole task, by one of its days when it has a due date.
    Whole(Option<i64>),
    Start,
    Due,
}

struct Drag {
    task: TaskItem,
    hold: Hold,
    over: Over,
    x: f64,
    y: f64,
}

type Placed = ((i32, i32), Rc<Vec<Spot>>);

pub struct Calendar {
    root: gtk::Overlay,
    title: gtk::Label,
    names: Line,
    grid: Line,
    side: gtk::Box,
    strip: gtk::Button,
    count: gtk::Label,
    cards: Line,
    cards_scroll: gtk::ScrolledWindow,
    /// What is in the air, over everything.
    air: Line,
    voices: OnceCell<Voices>,
    plan: RefCell<month::Plan>,
    tasks: RefCell<Vec<TaskItem>>,
    placed: RefCell<Option<Placed>>,
    active: Cell<Option<i64>>,
    hover: Cell<Option<i64>>,
    drag: RefCell<Option<Drag>>,
    field: gtk::Entry,
    adding: Cell<Option<i64>>,
    /// How far the days still are from their place after another month came, and which movement counts.
    slide: Cell<f64>,
    turn: Cell<u32>,
    /// The project the No date list was opened for in a narrow window: that isn't kept.
    opened: Cell<bool>,
}

pub fn today() -> i64 {
    day_number(&ui::today()).unwrap_or(0)
}

/// The first weekday the system has, 0 for Monday. `locale` says it the way GTK's own calendar reads it.
fn system_first() -> i64 {
    thread_local!(static FIRST: OnceCell<i64> = const { OnceCell::new() });
    FIRST.with(|first| {
        *first.get_or_init(|| {
            let said = std::process::Command::new("locale").args(["first_weekday", "week-1stday"]).output().ok();
            let text = said.map(|said| String::from_utf8_lossy(&said.stdout).into_owned()).unwrap_or_default();
            let numbers: Vec<i64> = text.lines().filter_map(|line| line.trim_matches('"').parse().ok()).collect();
            match numbers.as_slice() {
                // The week the numbers count from begins on a Sunday (19971130) or a Monday (19971201).
                [day, 19971130] => (day - 2).rem_euclid(7),
                [day, 19971201] => (day - 1).rem_euclid(7),
                _ => 0,
            }
        })
    })
}

/// The first weekday, 0 for Monday: the setting, or the system's.
pub fn first_day(s: &State) -> i64 {
    match s.first_day {
        1 => 0,
        2 => 6,
        3 => 5,
        _ => system_first(),
    }
}

/// Saves a task's dates, as one change with its Undo, and says them.
pub fn set_dates(app: &A, task: &TaskItem, start: Option<i64>, due: Option<i64>) -> bool {
    let (new_start, new_due) = (month::text(start), month::text(due));
    let (old_start, old_due) = (task.start_date.clone().unwrap_or_default(), task.due_date.clone().unwrap_or_default());
    if (&new_start, &new_due) == (&old_start, &old_due) {
        return false;
    }
    let key = app.project().map(|p| p.key).unwrap_or_default();
    let name = pages::task_id(&key, task);
    let says = match (start, due) {
        (Some(start), Some(due)) if start < due => format!("{name}: {} - {}", month::short(start), month::short(due)),
        (_, Some(due)) => format!("{name} is due {}", month::short(due)),
        _ => format!("{name} has no due date"),
    };
    let edit =
        (task.id.clone(), json!({ "start": new_start, "due": new_due }), json!({ "start": old_start, "due": old_due }));
    picks::save(app, vec![edit], Some(says))
}

fn first_lane(app: &A) -> Option<String> {
    let s = app.st.borrow();
    let lane = s.lanes.iter().find(|lane| lane.status == TaskStatus::Todo).or(s.lanes.first());
    lane.map(|lane| lane.id.clone())
}

/// A new task in the first To Do lane, due on a day.
fn add(app: &A, title: &str, day: i64) -> bool {
    let made = first_lane(app).and_then(|lane| app.act(app.store.create_task(lane, title.into(), false)));
    made.and_then(|task| app.act(app.store.update_task(TaskItem { due_date: Some(iso(day)), ..task }))).is_some()
}

impl Calendar {
    fn week(&self, app: &A) -> bool {
        app.st.borrow().calendar_week
    }

    /// The day that says which month or week shows.
    fn anchor(&self, s: &State) -> i64 {
        s.calendar_day.unwrap_or_else(today)
    }

    fn rows(&self) -> usize {
        self.plan.borrow().weeks.len().max(1)
    }

    fn cell(&self, w: i32, h: i32) -> (f64, f64) {
        (f64::from(w) / 7.0, f64::from(h) / self.rows() as f64)
    }

    /// Where a day is in the grid; `None` when it isn't shown.
    fn cell_of(&self, day: i64) -> Option<Rect> {
        let plan = self.plan.borrow();
        let row = plan.weeks.iter().position(|week| (week.first..week.first + 7).contains(&day))?;
        let (w, h) = self.cell(self.grid.width(), self.grid.height());
        let column = day - plan.weeks[row].first;
        Some(Rect::new((column as f64 * w).round(), (row as f64 * h).round(), w.round(), h.round()))
    }

    fn day_at(&self, x: f64, y: f64) -> Option<i64> {
        let (w, h) = self.cell(self.grid.width(), self.grid.height());
        if x < 0.0 || y < 0.0 || x >= f64::from(self.grid.width()) || y >= f64::from(self.grid.height()) {
            return None;
        }
        let plan = self.plan.borrow();
        plan.weeks.get((y / h) as usize).map(|week| week.first + ((x / w) as i64).min(6))
    }

    /// What a week has room for: the upper lines of bars, then each day's own tasks, and "2 more" for the
    /// rest. Worked out once for a size and the tasks as they are.
    fn spots(&self) -> Rc<Vec<Spot>> {
        let size = (self.grid.width(), self.grid.height());
        if let Some((_, spots)) = self.placed.borrow().as_ref().filter(|(of, _)| *of == size) {
            return spots.clone();
        }
        let (w, h) = self.cell(size.0, size.1);
        let (plan, tasks) = (self.plan.borrow(), self.tasks.borrow());
        let mut spots = Vec::new();
        for (row, week) in plan.weeks.iter().enumerate() {
            let (y, room) = (row as f64 * h, h - TOP - 6.0);
            let lines = (0..7).map(|column| week.bar_lines(column)).max().unwrap_or(0);
            let tight = lines as f64 * LINE - 4.0 > room
                || (0..7).any(|c| !week.singles(c).is_empty() && week.bar_lines(c) as f64 * LINE + 24.0 > room);
            let limit = if tight { (((room - MORE + 4.0) / LINE) as usize).max(1) } else { lines };
            for bar in week.bars.iter().filter(|bar| bar.ranged && bar.line < limit) {
                let (left, right) = (if bar.before { 0.0 } else { 6.0 }, if bar.after { 0.0 } else { 6.0 });
                let x = (bar.column as f64 * w).round() + left;
                let end = ((bar.column + bar.span) as f64 * w).round() - 1.0 - right;
                let what = What::Task { at: bar.task, ranged: true, before: bar.before, after: bar.after };
                spots.push(Spot { what, at: Rect::new(x, (y + TOP + bar.line as f64 * LINE).round(), end - x, 24.0) });
            }
            for column in 0..7 {
                let (own, singles) = (week.bar_lines(column), week.singles(column));
                let hidden = week.on(column).iter().filter(|bar| bar.ranged && bar.line >= limit).count();
                let (x, wide) = ((column as f64 * w).round() + 6.0, w.round() - 13.0);
                let mut top = TOP + own.min(limit) as f64 * LINE;
                let left = TOP + room - top;
                let tall = |lines: i32| -> Vec<f64> {
                    let one = |at: usize| pen::layout(&self.grid, &tasks[at].title, wide - 35.0, lines, 12, NORMAL);
                    singles.iter().map(|bar| f64::from(one(bar.task).pixel_size().1).max(16.0) + 12.0).collect()
                };
                let fits =
                    |sizes: &[f64], room: f64| sizes.iter().sum::<f64>() + 4.0 * sizes.len() as f64 - 4.0 <= room;
                let mut sizes = tall(2);
                if hidden > 0 || !fits(&sizes, left) {
                    sizes = tall(1);
                }
                let mut count = sizes.len();
                if hidden > 0 || !fits(&sizes, left) {
                    while count > 0 && !fits(&sizes[..count], left - MORE - 2.0) {
                        count -= 1;
                    }
                }
                for (bar, size) in singles.iter().zip(&sizes).take(count) {
                    let what = What::Task { at: bar.task, ranged: false, before: false, after: false };
                    spots.push(Spot { what, at: Rect::new(x, (y + top).round(), wide, *size) });
                    top += size + 4.0;
                }
                let more = hidden + singles.len() - count;
                if more > 0 {
                    let what = What::More { day: week.first + column, count: more };
                    spots.push(Spot { what, at: Rect::new(x, (y + top).round(), wide, MORE - 2.0) });
                }
            }
        }
        let spots = Rc::new(spots);
        drop((plan, tasks));
        self.placed.replace(Some((size, spots.clone())));
        spots
    }

    fn draw(&self, app: &A, area: &Line, to: &gtk::Snapshot) {
        let Ok(s) = app.st.try_borrow() else { return };
        let pen = Pen { at: area.upcast_ref(), to };
        let (now, day_text, anchor) = (today(), ui::today(), self.anchor(&s));
        let shown = crate::gantt::civil(anchor).1;
        let (target, carried) = match self.drag.borrow().as_ref() {
            Some(drag) => (Some(drag.over), Some(drag.task.id.clone())),
            None => (None, None),
        };
        to.translate(&graphene::Point::new(self.slide.get() as f32, 0.0));
        let plan = self.plan.borrow();
        for (day, week) in plan.weeks.iter().flat_map(|week| (week.first..week.first + 7).map(move |day| (day, week))) {
            let Some(at) = self.cell_of(day) else { continue };
            if target == Some(Over::Day(day)) {
                pen.fill("selected", at.x, at.y, at.w, at.h);
            } else if weekday(day) >= 5 {
                pen.fill("sunk", at.x, at.y, at.w, at.h);
            }
            pen.fill("line", at.x + at.w - 1.0, at.y, 1.0, at.h);
            pen.fill("line", at.x, at.y + at.h - 1.0, at.w, 1.0);
            let text = month::label(day);
            if day == now {
                let accent = ui::color("accent");
                pen.corners(Rect::new(at.x + 6.0, at.y + 6.0, 24.0, 24.0), [12.0; 4], accent, None);
                let number = crate::gantt::civil(day).2.to_string();
                let line = pen::layout(area, &number, 40.0, 1, 12, STRONG);
                let (tw, th) = line.pixel_size();
                pen.write(
                    &line,
                    at.x + 18.0 - f64::from(tw) / 2.0,
                    at.y + 18.0 - f64::from(th) / 2.0,
                    ui::color("page"),
                );
            } else {
                let tone = if s.calendar_week || crate::gantt::civil(day).1 == shown { "text2" } else { "text3" };
                pen.text(&text, at.x + 12.0, at.y + 6.0, at.w - 40.0, 24.0, 12, NORMAL, tone);
            }
            if day == week.first && at.w > 90.0 {
                pen.text(&format!("W{}", week.number()), at.x + 44.0, at.y + 6.0, 40.0, 24.0, 11, NORMAL, "text3");
            }
            let keyed = self.active.get() == Some(day) && self.voices.get().is_some_and(Voices::have_it);
            if (self.hover.get() == Some(day) || keyed) && target.is_none() {
                pen.glyph(&Glyph::Icon("plus"), at.x + at.w - 25.0, at.y + 10.0, 16.0, "text2");
            }
        }
        let tasks = self.tasks.borrow();
        for spot in self.spots().iter() {
            let at = spot.at;
            match spot.what {
                What::More { count, .. } => {
                    pen.text(&format!("{count} more"), at.x + 7.0, at.y, at.w, at.h, 12, NORMAL, "text2");
                }
                What::Task { at: index, ranged, before, after } => {
                    let Some(task) = tasks.get(index) else { continue };
                    let gone = carried.as_ref() == Some(&task.id);
                    if gone {
                        to.push_opacity(0.45);
                    }
                    let (left, right) = (if before { 0.0 } else { 8.0 }, if after { 0.0 } else { 8.0 });
                    let chosen = s.selected.as_ref() == Some(&task.id);
                    let edge = if chosen { "accent" } else { "line" };
                    pen.corners(at, [left, right, right, left], ui::color("raised"), Some((ui::color(edge), 1.0)));
                    chip(&pen, &s, task, at, if ranged { 1 } else { 2 }, &day_text);
                    if gone {
                        to.pop();
                    }
                }
            }
        }
        if let Some(at) = self
            .active
            .get()
            .filter(|_| self.voices.get().is_some_and(Voices::have_it))
            .and_then(|day| self.cell_of(day))
        {
            pen.ring(Rect::new(at.x, at.y, at.w - 1.0, at.h - 1.0), 0.0);
        }
    }

    fn draw_cards(&self, app: &A, area: &Line, to: &gtk::Snapshot) {
        let Ok(s) = app.st.try_borrow() else { return };
        let pen = Pen { at: area.upcast_ref(), to };
        let key = s.projects.iter().find(|p| p.id == s.pid).map_or("", |p| p.key.as_str());
        let (down, tasks, plan) = (self.cards_scroll.vadjustment(), self.tasks.borrow(), self.plan.borrow());
        let first = (down.value() / CARD) as usize;
        let count = (down.page_size() / CARD) as usize + 2;
        let carried = self.drag.borrow().as_ref().map(|drag| drag.task.id.clone());
        for (row, task) in plan.loose.iter().enumerate().skip(first).take(count) {
            let Some(task) = tasks.get(*task) else { continue };
            let at = Rect::new(12.0, row as f64 * CARD, f64::from(area.width()) - 24.0, CARD - 8.0);
            let gone = carried.as_ref() == Some(&task.id);
            if gone {
                to.push_opacity(0.45);
            }
            let chosen = s.selected.as_ref() == Some(&task.id);
            pen.card(at, 8.0, "raised", if chosen { "accent" } else { "line" });
            pen.glyph(&ring(&s, task), at.x + 11.0, at.y + 11.0, 14.0, "text3");
            pen.text(&pages::task_id(key, task), at.x + 32.0, at.y + 9.0, at.w - 40.0, 18.0, 12, NORMAL, "text3");
            pen.text(&task.title, at.x + 12.0, at.y + 30.0, at.w - 24.0, 20.0, 13, pen::MEDIUM, "text");
            if gone {
                to.pop();
            }
        }
    }

    fn draw_air(&self, app: &A, area: &Line, to: &gtk::Snapshot) {
        let drag = self.drag.borrow();
        let (Some(drag), Ok(s)) = (drag.as_ref(), app.st.try_borrow()) else { return };
        let pen = Pen { at: area.upcast_ref(), to };
        let at = Rect::new(drag.x + 10.0, drag.y + 8.0, 190.0, 28.0);
        pen.card(at, 8.0, "raised", "strong");
        chip(&pen, &s, &drag.task, at, 1, &ui::today());
        let says = match self.dates(drag) {
            Some((Some(start), Some(due))) if start < due => format!("{} - {}", month::short(start), month::short(due)),
            Some((_, Some(due))) => format!("Due {}", month::short(due)),
            Some((_, None)) => "No date".into(),
            None => return,
        };
        let line = pen::layout(area, &says, 200.0, 1, 12, STRONG);
        let wide = f64::from(line.pixel_size().0);
        pen.corners(Rect::new(at.x, at.y + 32.0, wide + 16.0, 22.0), [6.0; 4], ui::color("text"), None);
        pen.write(&line, at.x + 8.0, at.y + 35.0, ui::color("page"));
    }

    /// The dates the task in the air gets where it is now.
    fn dates(&self, drag: &Drag) -> Option<(Option<i64>, Option<i64>)> {
        let ends = span(&drag.task);
        match (drag.over, drag.hold) {
            (Over::Nothing, _) => None,
            (Over::Side, Hold::Whole(Some(_))) => Some((drag.task.start_date.as_deref().and_then(day_number), None)),
            (Over::Side, _) => None,
            (Over::Day(day), Hold::Whole(grabbed)) => {
                let (start, due) = month::drop(&drag.task, grabbed, day);
                Some((start, Some(due)))
            }
            (Over::Day(day), hold) => ends.map(|(from, due)| {
                let (start, due) = month::resize(from, due, hold == Hold::Start, day);
                (Some(start), Some(due))
            }),
        }
    }

    fn redraw(&self) {
        self.placed.replace(None);
        self.names.queue_draw();
        self.grid.queue_draw();
        self.cards.queue_draw();
    }

    /// Shows another month or week, which comes in from its side.
    fn go(self: &Rc<Self>, app: &A, day: i64) {
        let old = self.anchor(&app.st.borrow());
        app.st.borrow_mut().calendar_day = Some(day);
        self.close(app);
        let was = self.plan.borrow().weeks.first().map(|week| week.first);
        self.lay_out(&app.st.borrow());
        if was == self.plan.borrow().weeks.first().map(|week| week.first) {
            return;
        }
        let from = if day > old { 12.0 } else { -12.0 };
        let (own, turn) = (Rc::downgrade(self), self.turn.get() + 1);
        self.turn.set(turn);
        motion::run(&self.grid, 180, move |left| {
            let Some(own) = own.upgrade().filter(|own| own.turn.get() == turn) else { return false };
            own.slide.set((from * left).round());
            own.grid.set_opacity(1.0 - 0.6 * left);
            own.grid.queue_draw();
            true
        });
    }

    fn step(self: &Rc<Self>, app: &A, by: i64) {
        let day = month::step(self.anchor(&app.st.borrow()), self.week(app), by);
        self.go(app, day);
    }

    fn lay_out(&self, s: &State) {
        let first = first_day(s);
        let anchor = self.anchor(s);
        let tasks = self.tasks.borrow();
        self.plan.replace(month::plan(&tasks.iter().collect::<Vec<_>>(), anchor, s.calendar_week, first));
        drop(tasks);
        self.title.set_text(&month::title(anchor, s.calendar_week, first));
        self.grid.resize((0, LEAST * self.rows() as i32));
        let loose = self.plan.borrow().loose.len();
        self.count.set_text(&loose.to_string());
        self.cards.resize((0, (loose as f64 * CARD) as i32));
        let folded = if s.compact || s.selected.is_some() && self.root.width() < 900 {
            !self.opened.get()
        } else {
            s.no_date_folded
        };
        self.side.set_visible(!folded);
        self.strip.set_visible(folded);
        self.redraw();
    }

    fn fold(&self, app: &A, on: bool) {
        self.opened.set(!on);
        if !app.st.borrow().compact {
            app.st.borrow_mut().no_date_folded = on;
            app.save_settings();
        }
        self.lay_out(&app.st.borrow());
    }

    /// The task under a place of the grid, or of the No date list, and how it is held there.
    fn task_at(&self, grid: Option<(f64, f64)>, cards: Option<(f64, f64)>) -> Option<(TaskItem, Hold)> {
        let tasks = self.tasks.borrow();
        if let Some((x, y)) = grid {
            let spots = self.spots();
            let spot = spots.iter().find(|spot| spot.at.has(x, y))?;
            let What::Task { at, ranged, before, after } = spot.what else { return None };
            let hold = if ranged && !before && x < spot.at.x + 7.0 {
                Hold::Start
            } else if ranged && !after && x >= spot.at.x + spot.at.w - 7.0 {
                Hold::Due
            } else {
                Hold::Whole(self.day_at(x, y))
            };
            return tasks.get(at).map(|task| (task.clone(), hold));
        }
        let (x, y) = cards?;
        let row = (y >= 0.0).then_some((y / CARD) as usize)?;
        let inside = x >= 12.0 && x < f64::from(self.cards.width()) - 12.0 && y % CARD < CARD - 8.0;
        let at = *self.plan.borrow().loose.get(row).filter(|_| inside)?;
        tasks.get(at).map(|task| (task.clone(), Hold::Whole(None)))
    }

    /// A place of the whole view in the grid's or the list's own coordinates, when it is over them.
    fn inside(&self, on: &impl IsA<gtk::Widget>, x: f64, y: f64) -> Option<(f64, f64)> {
        let shown = on.is_mapped().then(|| on.parent()).flatten()?;
        let to = |widget: &gtk::Widget| self.root.compute_point(widget, &graphene::Point::new(x as f32, y as f32));
        let port = to(&shown)?;
        let seen =
            port.x() >= 0.0 && port.y() >= 0.0 && port.x() < shown.width() as f32 && port.y() < shown.height() as f32;
        to(on.as_ref()).filter(|_| seen).map(|at| (f64::from(at.x()), f64::from(at.y())))
    }

    fn over(&self, x: f64, y: f64) -> Over {
        if let Some((x, y)) = self.inside(&self.grid, x, y) {
            return self.day_at(x, y).map_or(Over::Nothing, Over::Day);
        }
        let side = if self.side.is_visible() { self.side.upcast_ref::<gtk::Widget>() } else { self.strip.upcast_ref() };
        let on = side
            .compute_bounds(&self.root)
            .is_some_and(|b| b.contains_point(&graphene::Point::new(x as f32, y as f32)));
        if on { Over::Side } else { Over::Nothing }
    }

    /// The open tasks of a day, then the done ones: the one its keys work on comes first.
    fn on_day(&self, day: i64) -> Vec<TaskItem> {
        let (plan, tasks) = (self.plan.borrow(), self.tasks.borrow());
        let Some(week) = plan.weeks.iter().find(|week| (week.first..week.first + 7).contains(&day)) else {
            return Vec::new();
        };
        let mut on: Vec<TaskItem> = week.on(day - week.first).iter().map(|bar| tasks[bar.task].clone()).collect();
        on.sort_by_key(|task| task.status == TaskStatus::Done);
        on
    }

    /// Moves the keyboard to a day, into another month when it isn't shown.
    fn activate(self: &Rc<Self>, app: &A, day: i64) {
        self.active.set(Some(day));
        if self.cell_of(day).is_none() {
            self.go(app, day);
        }
        let on = self.on_day(day);
        let names: Vec<&str> = on.iter().map(|task| task.title.as_str()).collect();
        let says = match names.len() {
            0 => format!("{}, no tasks", month::long(day)),
            1 => format!("{}, {}", month::long(day), names[0]),
            count => format!("{}, {count} tasks: {}", month::long(day), names.join(", ")),
        };
        if let Some(voices) = self.voices.get() {
            voices.say(&says);
        }
        self.grid.queue_draw();
    }

    pub fn focus(&self) {
        if let Some(voices) = self.voices.get() {
            voices.grab();
        }
    }

    /// The task the keyboard is on: the first of its day.
    pub fn focused(&self) -> Option<String> {
        self.voices.get().filter(|voices| voices.have_it())?;
        self.on_day(self.active.get()?).first().map(|task| task.id.clone())
    }

    fn open_day(&self, app: &A, day: i64) {
        match self.on_day(day).as_slice() {
            [] => {}
            [one] => app.select(Some(one.id.clone())),
            _ => self.list(app, day),
        }
    }

    /// A day's full list.
    fn list(&self, app: &A, day: i64) {
        let pop = ui::popover("ob-pop");
        let body = ui::vbox(2);
        body.set_size_request(230, -1);
        body.append(&ui::lbl(&month::long(day), "section"));
        for task in self.on_day(day) {
            let line = ui::hbox(8);
            line.append(&ui::glyph(ring(&app.st.borrow(), &task), 14));
            let title = ui::lbl(&task.title, if pages::is_overdue(&task, &ui::today()) { "late" } else { "" });
            title.set_max_width_chars(32);
            line.append(&title);
            let (a, id, weak) = (app.clone(), task.id.clone(), pop.downgrade());
            body.append(&ui::button(&line, "bare menu-item", "", move || {
                if let Some(pop) = weak.upgrade() {
                    ui::shut(&pop);
                }
                a.select(Some(id.clone()));
            }));
        }
        let scroller = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .max_content_height(360)
            .propagate_natural_height(true)
            .child(&body)
            .build();
        pop.set_child(Some(&scroller));
        if let Some(at) = self.cell_of(day) {
            ui::show_at(app, &pop, &self.grid, at.x as i32 + 6, (at.y + 30.0) as i32, gtk::PositionType::Bottom);
        }
    }

    /// Opens the field for a new task in a day.
    fn write(&self, day: i64) {
        self.adding.set(Some(day));
        self.field.set_text("");
        self.field.set_visible(true);
        self.field.update_property(&[gtk::accessible::Property::Label(&format!("New task due {}", month::long(day)))]);
        self.field.grab_focus();
        self.root.queue_allocate();
    }

    fn close(&self, app: &A) {
        if self.adding.take().is_none() {
            return;
        }
        if self.field.has_focus() || self.field.focus_child().is_some() {
            app.let_go(&self.field);
            self.focus();
        }
        self.field.set_visible(false);
    }

    fn on_key(self: &Rc<Self>, app: &A, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        if mods.intersects(gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::SHIFT_MASK) {
            return glib::Propagation::Proceed;
        }
        let day = self.active.get().unwrap_or_else(today);
        let by = match key {
            Key::Left => -1,
            Key::Right => 1,
            Key::Up => -7,
            Key::Down => 7,
            _ => 0,
        };
        if by != 0 && mods.contains(gdk::ModifierType::ALT_MASK) {
            if let Some(task) = self.on_day(day).first() {
                let (start, due) = month::drop(task, Some(day), day + by);
                if set_dates(app, task, start, Some(due)) {
                    self.active.set(Some(day + by));
                    let voices = self.voices.get();
                    voices.inspect(|voices| voices.say(&format!("{}, due {}", task.title, month::long(due))));
                }
            }
            return glib::Propagation::Stop;
        }
        match key {
            _ if by != 0 => self.activate(app, day + by),
            Key::Page_Up | Key::Page_Down => {
                let next = month::step(day, false, if key == Key::Page_Up { -1 } else { 1 });
                let (of, last) = (crate::gantt::civil(day).2, month::step(next, false, 1) - 1);
                self.activate(app, (next + of - 1).min(last));
            }
            Key::Home => self.activate(app, today()),
            Key::Return | Key::KP_Enter | Key::space => self.open_day(app, day),
            Key::n | Key::N => {
                self.activate(app, day);
                self.write(day);
            }
            _ => return glib::Propagation::Proceed,
        }
        glib::Propagation::Stop
    }

    fn click(self: &Rc<Self>, app: &A, x: f64, y: f64, twice: bool) {
        let Some((x, y)) = self.inside(&self.grid, x, y) else {
            let cards = self.inside(&self.cards, x, y);
            if let Some((task, _)) = self.task_at(None, cards) {
                app.select(Some(task.id));
            }
            return;
        };
        if let Some((task, _)) = self.task_at(Some((x, y)), None) {
            return app.select(Some(task.id));
        }
        let more = self.spots().iter().find(|spot| spot.at.has(x, y)).map(|spot| spot.what.clone());
        if let Some(What::More { day, .. }) = more {
            return self.list(app, day);
        }
        let Some((day, at)) = self.day_at(x, y).and_then(|day| Some((day, self.cell_of(day)?))) else { return };
        self.activate(app, day);
        if twice || (x > at.x + at.w - 32.0 && y < at.y + 32.0) {
            self.write(day);
        }
    }

    /// What a test run shows (`TAVLANE_PAGE`): a drag, or the field in a day.
    pub fn test_state(self: &Rc<Self>, field: bool) {
        let day = today() + 1;
        if field {
            self.active.set(Some(day));
            return self.write(day);
        }
        let task = self.plan.borrow().loose.first().and_then(|at| self.tasks.borrow().get(*at).cloned());
        let Some((task, at)) = task.zip(self.cell_of(day)) else { return };
        self.drag.replace(Some(Drag {
            task,
            hold: Hold::Whole(None),
            over: Over::Day(day),
            x: at.x + 30.0,
            y: at.y + 130.0,
        }));
        self.redraw();
        self.air.queue_draw();
    }
}

pub fn ring(s: &State, task: &TaskItem) -> Glyph {
    let lane = s.lanes.iter().find(|lane| lane.id == task.lane_id);
    lane.map_or(Glyph::Status(task.status, false), |lane| ui::lane_ring(&s.lanes, lane))
}

/// A task in a day: its ring and its title.
fn chip(pen: &Pen, s: &State, task: &TaskItem, at: Rect, lines: i32, today: &str) {
    let tone = match () {
        _ if task.status == TaskStatus::Done => "text3",
        _ if pages::is_overdue(task, today) => "late",
        _ => "text",
    };
    let weight = if tone == "late" { STRONG } else { NORMAL };
    let room = at.w - 35.0;
    if room < 8.0 {
        return;
    }
    let one = at.h < 40.0;
    let line = pen::layout(pen.at, &task.title, room, if one { 1 } else { lines }, 12, weight);
    let y = if one { at.y + (at.h - 14.0) / 2.0 } else { at.y + 7.0 };
    pen.glyph(&ring(s, task), at.x + 7.0, y, 14.0, "text3");
    let high = f64::from(line.pixel_size().1);
    pen.write(&line, at.x + 28.0, (at.y + (at.h - high) / 2.0).round(), ui::color(tone));
}

pub fn build(app: &A) -> (gtk::Widget, Rc<Calendar>) {
    let calendar = Rc::new_cyclic(|own: &std::rc::Weak<Calendar>| {
        let line = |size, draw: fn(&Calendar, &A, &Line, &gtk::Snapshot)| {
            let (a, own) = (app.clone(), own.clone());
            Line::new(size, move |area, to| {
                if let Some(own) = own.upgrade() {
                    draw(&own, &a, area, to);
                }
            })
        };
        let names = |_: &Calendar, app: &A, area: &Line, to: &gtk::Snapshot| {
            let Ok(s) = app.st.try_borrow() else { return };
            let pen = Pen { at: area.upcast_ref(), to };
            let (wide, first) = (f64::from(area.width()) / 7.0, first_day(&s));
            for column in 0..7 {
                let name = &month::DAYS[((first + column) % 7) as usize][..3];
                pen.text(name, (column as f64 * wide).round() + 12.0, 0.0, wide - 16.0, 27.0, 12, NORMAL, "text3");
            }
            pen.fill("line", 0.0, 27.0, f64::from(area.width()), 1.0);
        };
        let (a, weak) = (app.clone(), own.clone());
        let strip = ui::button(&ui::glyph(Glyph::Icon("calendar"), 16), "bare", "Tasks without a date", move || {
            if let Some(own) = weak.upgrade() {
                own.fold(&a, false);
            }
        });
        let cards = line((0, 0), Calendar::draw_cards);
        let cards_scroll = gtk::ScrolledWindow::builder()
            .hscrollbar_policy(gtk::PolicyType::Never)
            .vexpand(true)
            .child(&cards)
            .build();
        Calendar {
            root: gtk::Overlay::new(),
            title: ui::lbl("", "h2"),
            names: line((0, 28), names),
            grid: line((0, 0), Calendar::draw),
            side: ui::vbox(0),
            strip,
            count: ui::lbl("", "count"),
            cards,
            cards_scroll,
            air: line((0, 0), Calendar::draw_air),
            voices: OnceCell::new(),
            plan: RefCell::default(),
            tasks: RefCell::default(),
            placed: RefCell::default(),
            active: Cell::default(),
            hover: Cell::default(),
            drag: RefCell::default(),
            field: gtk::Entry::new(),
            adding: Cell::default(),
            slide: Cell::default(),
            turn: Cell::default(),
            opened: Cell::default(),
        }
    });

    let head = ui::hbox(4);
    head.add_css_class("ob-calendar-head");
    calendar.title.set_hexpand(true);
    head.append(&calendar.title);
    let act = |run: fn(&Rc<Calendar>, &A)| {
        let (a, own) = (app.clone(), Rc::downgrade(&calendar));
        move || {
            if let Some(own) = own.upgrade() {
                run(&own, &a);
            }
        }
    };
    head.append(&ui::button(&ui::icon("back"), "bare", "Previous", act(|own, a| own.step(a, -1))));
    head.append(&ui::text_button("Today", "pill", act(|own, a| own.go(a, today()))));
    head.append(&ui::button(&ui::icon("chevron"), "bare", "Next", act(|own, a| own.step(a, 1))));

    let grid_scroll = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment("calendar"))
        .vexpand(true)
        .child(&calendar.grid)
        .build();
    let left = ui::vbox(0);
    left.set_hexpand(true);
    left.append(&head);
    left.append(&calendar.names);
    left.append(&grid_scroll);

    calendar.side.add_css_class("ob-calendar-side");
    calendar.side.set_size_request(SIDE, -1);
    // Its name expands inside of it, not the column.
    calendar.side.set_hexpand(false);
    let top = ui::hbox(6);
    top.set_margin_start(16);
    top.set_margin_end(8);
    top.set_margin_top(10);
    let name = ui::lbl("No date", "strong");
    name.set_hexpand(true);
    top.append(&name);
    top.append(&calendar.count);
    top.append(&ui::button(&ui::icon("chevron"), "bare", "Fold", act(|own, a| own.fold(a, true))));
    calendar.side.append(&top);
    let hint = ui::lbl("Drag onto a day to plan it.", "faint small");
    hint.set_margin_start(16);
    hint.set_margin_bottom(10);
    calendar.side.append(&hint);
    calendar.side.append(&calendar.cards_scroll);
    let own = Rc::downgrade(&calendar);
    calendar.cards_scroll.vadjustment().connect_value_changed(move |_| {
        if let Some(own) = own.upgrade() {
            own.cards.queue_draw();
        }
    });
    calendar.strip.add_css_class("ob-calendar-strip");
    calendar.strip.set_size_request(40, -1);

    let body = ui::hbox(0);
    body.append(&left);
    body.append(&calendar.side);
    body.append(&calendar.strip);
    let whole = ui::vbox(0);
    let (a, own) = (app.clone(), Rc::downgrade(&calendar));
    let key = move |key, mods| own.upgrade().map_or(glib::Propagation::Proceed, |own| own.on_key(&a, key, mods));
    let own = Rc::downgrade(&calendar);
    let turned = move |on| {
        let Some(own) = own.upgrade() else { return };
        if on && own.active.get().is_none() {
            own.active.set(Some(today()));
        }
        own.grid.queue_draw();
    };
    let voices = Voices::new("Calendar", key, turned);
    whole.append(&voices.root);
    let _ = calendar.voices.set(voices);
    body.set_vexpand(true);
    whole.append(&body);
    calendar.root.set_child(Some(&whole));

    let field = &calendar.field;
    field.add_css_class("ob-sheet-field");
    field.set_placeholder_text(Some("Task title"));
    field.set_visible(false);
    calendar.root.add_overlay(field);
    let (a, own) = (app.clone(), Rc::downgrade(&calendar));
    field.connect_activate(move |field| {
        let Some(own) = own.upgrade() else { return };
        let title = field.text().trim().to_string();
        match own.adding.get() {
            Some(day) if !title.is_empty() => {
                if add(&a, &title, day) {
                    own.close(&a);
                }
            }
            _ => own.close(&a),
        }
    });
    let keys = gtk::EventControllerKey::new();
    let (a, own) = (app.clone(), Rc::downgrade(&calendar));
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    keys.connect_key_pressed(move |_, key, _, mods| {
        // Shift+Return goes on in the New task window.
        let more = matches!(key, gdk::Key::Return | gdk::Key::KP_Enter) && mods.contains(gdk::ModifierType::SHIFT_MASK);
        let Some(own) = own.upgrade().filter(|_| more || key == gdk::Key::Escape) else {
            return glib::Propagation::Proceed;
        };
        let begun = own.adding.get().filter(|_| more).zip(first_lane(&a));
        let title = own.field.text().trim().to_string();
        own.close(&a);
        if let Some((day, lane)) = begun {
            let draft = new_task::on_day(&a, lane, title, iso(day));
            new_task::begin(&a, draft);
        }
        glib::Propagation::Stop
    });
    field.add_controller(keys);
    calendar.air.set_can_target(false);
    calendar.root.add_overlay(&calendar.air);
    let own = Rc::downgrade(&calendar);
    calendar.root.connect_get_child_position(move |root, child| {
        let own = own.upgrade()?;
        if child != own.field.upcast_ref::<gtk::Widget>() {
            return Some(gdk::Rectangle::new(0, 0, root.width(), root.height()));
        }
        let at = own.cell_of(own.adding.get()?)?;
        let from = own.grid.compute_point(root, &graphene::Point::new(at.x as f32, at.y as f32))?;
        Some(gdk::Rectangle::new(
            from.x() as i32 + 5,
            from.y() as i32 + 32,
            at.w as i32 - 11,
            own.field.measure(gtk::Orientation::Vertical, -1).1,
        ))
    });

    let click = gtk::GestureClick::new();
    click.set_button(1);
    let (a, own) = (app.clone(), Rc::downgrade(&calendar));
    click.connect_released(move |_, times, x, y| {
        if let Some(own) = own.upgrade() {
            own.click(&a, x, y, times == 2);
        }
    });
    calendar.root.add_controller(click);
    let (a, own) = (app.clone(), Rc::downgrade(&calendar));
    ui::on_right_click(&calendar.root, move |x, y| {
        let Some(own) = own.upgrade() else { return };
        let task = own.task_at(own.inside(&own.grid, x, y), own.inside(&own.cards, x, y));
        if let Some((task, _)) = task {
            ui::context_menu(&own.root, x, y, pages::task_items(&a, &task));
        }
    });
    let motion = gtk::EventControllerMotion::new();
    let own = Rc::downgrade(&calendar);
    motion.connect_motion(move |_, x, y| {
        let Some(own) = own.upgrade() else { return };
        let grid = own.inside(&own.grid, x, y);
        let day = grid.and_then(|(x, y)| own.day_at(x, y));
        if own.hover.replace(day) != day {
            own.grid.queue_draw();
        }
        let held = own.task_at(grid, own.inside(&own.cards, x, y));
        let cursor = held.map(|(_, hold)| if matches!(hold, Hold::Whole(_)) { "pointer" } else { "ew-resize" });
        own.root.set_cursor_from_name(cursor);
    });
    let own = Rc::downgrade(&calendar);
    motion.connect_leave(move |_| {
        if let Some(own) = own.upgrade() {
            own.hover.set(None);
            own.grid.queue_draw();
        }
    });
    calendar.root.add_controller(motion);
    carry(app, &calendar);
    (calendar.root.clone().upcast(), calendar)
}

/// Dragging a task by the pointer: over the days, and to and from the No date list.
fn carry(app: &A, calendar: &Rc<Calendar>) {
    let drag = gtk::GestureDrag::new();
    let held: Rc<RefCell<Option<(TaskItem, Hold)>>> = Rc::default();
    let (own, takes) = (Rc::downgrade(calendar), held.clone());
    drag.connect_drag_begin(move |gesture, x, y| {
        let Some(own) = own.upgrade() else { return };
        takes.replace(own.task_at(own.inside(&own.grid, x, y), own.inside(&own.cards, x, y)));
        if takes.borrow().is_none() {
            gesture.set_state(gtk::EventSequenceState::Denied);
        }
    });
    let (own, takes) = (Rc::downgrade(calendar), held.clone());
    drag.connect_drag_update(move |gesture, dx, dy| {
        let (Some(own), Some((x, y))) = (own.upgrade(), gesture.start_point()) else { return };
        if own.drag.borrow().is_none() {
            let Some((task, hold)) = takes.borrow_mut().take_if(|_| dx.hypot(dy) > 5.0) else { return };
            gesture.set_state(gtk::EventSequenceState::Claimed);
            own.drag.replace(Some(Drag { task, hold, over: Over::Nothing, x, y }));
        }
        let over = own.over(x + dx, y + dy);
        if let Some(drag) = own.drag.borrow_mut().as_mut() {
            (drag.x, drag.y) = (x + dx, y + dy);
            if drag.over != over {
                drag.over = over;
                own.grid.queue_draw();
                own.cards.queue_draw();
            }
        }
        own.air.queue_draw();
    });
    let end = {
        let (a, own) = (app.clone(), Rc::downgrade(calendar));
        move |save: bool| {
            let Some(own) = own.upgrade() else { return };
            let Some(drag) = own.drag.take() else { return };
            if let Some((start, due)) = own.dates(&drag).filter(|_| save) {
                set_dates(&a, &drag.task, start, due);
            }
            own.redraw();
            own.air.queue_draw();
        }
    };
    let drop = end.clone();
    drag.connect_drag_end(move |_, _, _| drop(true));
    drag.connect_cancel(move |_, _| end(false));
    calendar.root.add_controller(drag.clone());
    let own = Rc::downgrade(calendar);
    ui::on_escape(&app.win, &calendar.root, move || {
        let Some(own) = own.upgrade() else { return false };
        let had = own.drag.take().is_some();
        if had {
            drag.set_state(gtk::EventSequenceState::Denied);
            own.redraw();
            own.air.queue_draw();
        }
        had
    });
}

/// Brings the days up to date with the tasks as they are.
pub fn fill(_: &A, s: &State, calendar: &Rc<Calendar>) {
    let tasks: Vec<TaskItem> = s.lanes.iter().flat_map(|lane| pages::shown(s, lane)).cloned().collect();
    calendar.tasks.replace(tasks);
    calendar.lay_out(s);
}
