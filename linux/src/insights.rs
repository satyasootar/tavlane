//! Insights, in place of the Tasks page it is opened from: whether work gets finished, what is late, and
//! who did it. The core counts (`project_analytics`); this only draws.

use std::cell::Cell;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{gdk, glib};
use gtk4 as gtk;
use tavlane_core::{Analytics, AnalyticsPeriod, AnalyticsSlice, Lane, TaskStatus};

use crate::gantt::{civil, day_number};
use crate::month::short;
use crate::ui::{self, Rgb};
use crate::{A, Filter, State, View, gantt, motion, overview, pages, toasts, wrap};

/// How high the longest bar is.
const TALLEST: f64 = 139.0;

pub fn open(app: &A) {
    app.st.borrow_mut().view = View::Insights;
    app.refresh();
}

/// Back to the Tasks page, with the filter it had.
pub fn close(app: &A) {
    app.st.borrow_mut().view = View::Items;
    app.refresh();
}

pub fn read(app: &A, s: &State) -> Option<Analytics> {
    let now = glib::DateTime::now_local().ok()?;
    let offset = now.utc_offset().as_minutes() as i32;
    app.store.project_analytics(s.pid.clone(), glib::real_time() / 1000, offset, s.insights_archived).ok()
}

pub fn key(app: &A, s: &State) -> String {
    let looks = (s.insights_months, s.insights_archived, s.insights_more, app.width() < 900);
    format!("{looks:?}{:?}{:?}{:?}", read(app, s), s.lanes, s.labels)
}

fn span_title(months: bool) -> &'static str {
    if months { "Last 12 months" } else { "Last 12 weeks" }
}

pub fn bar(app: &A, s: &State) -> gtk::Box {
    let bar = ui::hbox(4);
    bar.add_css_class("ob-page-head");
    let inside = ui::hbox(6);
    inside.append(&ui::icon("back"));
    inside.append(&ui::lbl("Tasks", ""));
    let a = app.clone();
    let back = ui::button(&inside, "bare", "Back to Tasks (Esc)", move || close(&a));
    back.set_widget_name("analytics-back");
    bar.append(&back);
    let title = ui::lbl("Insights", "strong");
    title.set_margin_start(6);
    bar.append(&title);
    bar.append(&ui::spacer());
    let inside = ui::hbox(4);
    let archived = if s.insights_archived { "with" } else { "without" };
    inside.append(&ui::lbl(&format!("{}, {archived} archived", span_title(s.insights_months)), ""));
    inside.append(&ui::glyph(ui::Glyph::Icon("chevron-down"), 12));
    let period = ui::button(&inside, "bare", "Period", || {});
    period.set_widget_name("analytics-span");
    let a = app.clone();
    period.connect_clicked(move |period| show_period(&a, period));
    bar.append(&period);
    bar
}

fn show_period(app: &A, at: &gtk::Button) {
    let list = ui::vbox(2);
    list.set_size_request(236, -1);
    let s = app.st.borrow();
    list.append(&ui::lbl("Period", "section"));
    let now = usize::from(s.insights_months);
    pages::segments(app, &list, &["12 weeks", "12 months"], now, |s, at| s.insights_months = at == 1);
    let room = ui::hbox(0);
    room.set_margin_top(6);
    list.append(&room);
    pages::check(app, &list, "Count archived tasks", s.insights_archived, |s, on| s.insights_archived = on);
    drop(s);
    let pop = ui::popover("ob-pop");
    pop.set_child(Some(&list));
    ui::show_at(app, &pop, at, at.width(), at.height() + 4, gtk::PositionType::Bottom);
    pop.set_halign(gtk::Align::End);
}

/// The In Progress lanes work is done in: the last of several waits for review.
fn working(lanes: &[Lane]) -> Vec<String> {
    let mut doing: Vec<&Lane> = lanes.iter().filter(|lane| lane.status == TaskStatus::Doing).collect();
    doing.sort_by_key(|lane| lane.sort_order);
    if doing.len() > 1 {
        doing.pop();
    }
    doing.into_iter().map(|lane| lane.id.clone()).collect()
}

/// Under the chart: "Dec 21" for the week from that day, "Dec" for a month ("Jan 2027" in January).
fn brief(period: &AnalyticsPeriod, months: bool) -> String {
    let Some(day) = day_number(&period.start) else { return period.start.clone() };
    let (year, month, _) = civil(day);
    match months {
        false => short(day),
        true if month == 1 => format!("{} {year}", &short(day)[..3]),
        true => short(day)[..3].to_string(),
    }
}

/// In the table and the tooltips: "W52 · Dec 21 - 27, 2026" for a week, "December 2026" for a month.
fn whole(period: &AnalyticsPeriod, months: bool) -> String {
    let Some(day) = day_number(&period.start) else { return period.start.clone() };
    if months {
        return crate::month::title(day, false, 0);
    }
    let ((year, month, _), (last_year, last_month, last)) = (civil(day), civil(day + 6));
    let days = if year != last_year {
        format!("{}, {year} - {}, {last_year}", short(day), short(day + 6))
    } else if month != last_month {
        format!("{} - {}, {year}", short(day), short(day + 6))
    } else {
        format!("{} - {last}, {year}", short(day))
    };
    format!("W{} · {days}", gantt::week(day))
}

/// What was created and finished as text for the clipboard, the newest first.
fn table(periods: &[AnalyticsPeriod], months: bool) -> String {
    let head = format!("{}\tCreated\tFinished", if months { "Month" } else { "Week" });
    let lines = periods.iter().rev().map(|one| format!("{}\t{}\t{}", whole(one, months), one.created, one.done));
    std::iter::once(head).chain(lines).collect::<Vec<_>>().join("\n")
}

/// The bars of a property: what has open tasks, the most first, the tasks without one last.
fn open_first(slices: &[AnalyticsSlice]) -> Vec<&AnalyticsSlice> {
    let mut slices: Vec<&AnalyticsSlice> = slices.iter().filter(|slice| slice.open > 0).collect();
    slices.sort_by_key(|slice| (slice.key.is_empty(), std::cmp::Reverse(slice.open)));
    slices
}

/// `rises` as the page opens: the bars grow once.
pub fn build(app: &A, s: &State, rises: bool) -> gtk::Widget {
    let page = ui::vbox(40);
    page.set_margin_top(36);
    page.set_margin_bottom(48);
    if let Some(numbers) = read(app, s) {
        fill(app, s, &page, &numbers, rises);
    }
    let middle = wrap::column(&page, 920);
    middle.set_margin_start(24);
    middle.set_margin_end(24);
    middle.upcast()
}

fn fill(app: &A, s: &State, page: &gtk::Box, numbers: &Analytics, rises: bool) {
    let months = s.insights_months;
    let periods = if months { &numbers.monthly } else { &numbers.weekly };
    page.append(&four(app, s, numbers));
    if periods.iter().map(|period| period.done).sum::<u32>() < 3 {
        let what = if months { "months" } else { "weeks" };
        page.append(&ui::wrapped(&format!("Finish a few tasks and the {what} show up here."), "dim", 60));
        return;
    }
    let each = if months { "Tasks finished each month" } else { "Tasks finished each week" };
    page.append(&section(each, &chart(periods, months, rises)));

    let lanes: Vec<&Lane> = s.lanes.iter().filter(|lane| lane.status != TaskStatus::Done).collect();
    let open = |lane: &Lane| numbers.by_lane.iter().find(|slice| slice.key == lane.id).map_or(0, |slice| slice.open);
    let status = lanes.iter().map(|lane| {
        let count = open(lane);
        let ink = if lane.status == TaskStatus::Backlog { ui::color("text3") } else { overview::ink(&s.lanes, lane) };
        Bar { name: lane.name.clone(), count, ink, says: format!("{}: {count} open", lane.name) }
    });
    let mut makers: Vec<Bar> = numbers
        .by_maker
        .iter()
        .map(|maker| {
            let count = if months { maker.monthly } else { maker.weekly };
            let ink = match maker.key.as_str() {
                "you" | "cli" => ui::color("text2"),
                "unknown" => ui::color("text3"),
                _ => app.accent(),
            };
            Bar { name: maker.name.clone(), count, ink, says: format!("{}: {count} finished", maker.name) }
        })
        .filter(|bar| bar.count > 0)
        .collect();
    makers.sort_by_key(|bar| std::cmp::Reverse(bar.count));
    let narrow = app.width() < 900;
    page.append(&halves(
        narrow,
        &section("Open by status", &rows(status.collect())),
        &section("Who finished it", &rows(makers)),
    ));

    let more = ui::vbox(28);
    let inside = ui::hbox(6);
    let words = if s.insights_more { "Show less" } else { "Show priority, label, module and type" };
    inside.append(&ui::lbl(words, ""));
    inside.append(&ui::glyph(ui::Glyph::Icon(if s.insights_more { "chevron-up" } else { "chevron-down" }), 12));
    let a = app.clone();
    let button = ui::button(&inside, "bare out", "", move || {
        {
            let mut s = a.st.borrow_mut();
            s.insights_more = !s.insights_more;
        }
        a.refresh();
    });
    button.set_widget_name("analytics-more");
    button.set_halign(gtk::Align::Start);
    more.append(&button);
    if s.insights_more {
        let by = |title: &str, slices: Vec<&AnalyticsSlice>, ink: &dyn Fn(&AnalyticsSlice) -> Rgb| {
            let bars = slices.into_iter().map(|slice| Bar {
                name: slice.name.clone(),
                count: slice.open,
                ink: if matches!(slice.key.as_str(), "" | "none") { ui::color("text3") } else { ink(slice) },
                says: format!("{}: {} open, {} done", slice.name, slice.open, slice.done),
            });
            let bars: Vec<Bar> = bars.collect();
            if bars.is_empty() {
                let none = ui::lbl(&format!("No open task has a {title}."), "dim");
                return section(&format!("Open by {title}"), &none);
            }
            section(&format!("Open by {title}"), &rows(bars))
        };
        let plain = |_: &AnalyticsSlice| ui::color("text2");
        let label = |slice: &AnalyticsSlice| {
            s.labels.iter().find(|label| label.id == slice.key).map_or(plain(slice), |l| ui::label_color(&l.color))
        };
        let late = |slice: &AnalyticsSlice| if slice.key == "urgent" { ui::color("late") } else { plain(slice) };
        more.append(&halves(
            narrow,
            &by("priority", numbers.by_priority.iter().collect(), &late),
            &by("label", open_first(&numbers.by_label), &label),
        ));
        more.append(&halves(
            narrow,
            &by("module", open_first(&numbers.by_module), &plain),
            &by("type", open_first(&numbers.by_type), &plain),
        ));
        let (a, text) = (app.clone(), table(periods, months));
        let copy = ui::text_button("Copy as a table", "pill", move || {
            a.win.clipboard().set_text(&text);
            toasts::show(&a, "Numbers copied as a table", None);
        });
        copy.set_widget_name("analytics-table-copy");
        copy.set_halign(gtk::Align::Start);
        more.append(&copy);
    }
    page.append(&more);
}

/// The four numbers. Each opens the Tasks page with its tasks.
fn four(app: &A, s: &State, numbers: &Analytics) -> gtk::Box {
    let of = |wanted: &dyn Fn(&Lane) -> bool| -> Vec<String> {
        s.lanes.iter().filter(|lane| wanted(lane)).map(|lane| lane.id.clone()).collect()
    };
    let lanes = |ids: Vec<String>| Filter { lanes: ids, ..Filter::default() };
    let doing = working(&s.lanes);
    let worked: u32 = numbers.by_lane.iter().filter(|slice| doing.contains(&slice.key)).map(|slice| slice.open).sum();
    let row = ui::hbox(0);
    row.set_homogeneous(true);
    row.add_css_class("ob-numbers");
    for (name, title, count, filter) in [
        (
            "done",
            "Done this week",
            numbers.weekly.last().map_or(0, |week| week.done),
            lanes(of(&|lane| lane.status == TaskStatus::Done)),
        ),
        ("open", "Open", numbers.total - numbers.done, lanes(of(&|lane| lane.status != TaskStatus::Done))),
        ("overdue", "Late", numbers.overdue, Filter { late: true, ..Filter::default() }),
        ("doing", "In progress", worked, lanes(doing.clone())),
    ] {
        let inside = ui::vbox(2);
        let late = name == "overdue" && count > 0;
        inside.append(&ui::lbl(&count.to_string(), if late { "h1 late" } else { "h1" }));
        inside.append(&ui::lbl(title, "dim"));
        let a = app.clone();
        let button = ui::button(&inside, "bare", "Show in Tasks", move || a.show_items(filter.clone()));
        button.set_widget_name(&format!("analytics-number-{name}"));
        button.update_property(&[gtk::accessible::Property::Label(&format!("{title}: {count}. Show in Tasks"))]);
        row.append(&button);
    }
    row
}

fn section(title: &str, body: &impl IsA<gtk::Widget>) -> gtk::Box {
    let section = ui::vbox(8);
    section.append(&ui::lbl(title, "strong"));
    section.append(body);
    section
}

fn halves(narrow: bool, left: &gtk::Box, right: &gtk::Box) -> gtk::Box {
    let way = if narrow { gtk::Orientation::Vertical } else { gtk::Orientation::Horizontal };
    let both = gtk::Box::new(way, if narrow { 32 } else { 64 });
    both.set_homogeneous(!narrow);
    both.append(left);
    both.append(right);
    both
}

/// Twelve bars, each with its number above it and its first day under it, so there is no axis. The bars
/// are one Tab stop, and Left and Right go along them.
fn chart(periods: &[AnalyticsPeriod], months: bool, rises: bool) -> gtk::Box {
    let most = f64::from(periods.iter().map(|period| period.done).max().unwrap_or(0).max(1));
    let role = |role, way| gtk::Box::builder().accessible_role(role).orientation(way).spacing(6).build();
    let bars = role(gtk::AccessibleRole::List, gtk::Orientation::Horizontal);
    bars.set_spacing(0);
    bars.set_homogeneous(true);
    bars.add_css_class("ob-chart");
    let name = if months { "Created and finished each month" } else { "Created and finished each week" };
    bars.update_property(&[gtk::accessible::Property::Label(name)]);
    let days = ui::hbox(0);
    days.set_homogeneous(true);
    days.set_margin_top(6);
    let grown = Rc::new(Cell::new(if rises { 0.0 } else { 1.0 }));
    let mut drawings = Vec::new();
    for (at, period) in periods.iter().enumerate() {
        let slot = role(gtk::AccessibleRole::ListItem, gtk::Orientation::Vertical);
        slot.add_css_class("ob-bar");
        slot.set_size_request(-1, 190);
        slot.set_focusable(at + 1 == periods.len());
        slot.set_widget_name(&format!("analytics-point-{}", period.start));
        let says = format!("{}: {} created, {} finished", whole(period, months), period.created, period.done);
        slot.set_tooltip_text(Some(&says));
        slot.update_property(&[gtk::accessible::Property::Label(&says)]);
        let count = ui::lbl(&period.done.to_string(), "faint small");
        count.set_halign(gtk::Align::Center);
        count.set_valign(gtk::Align::End);
        count.set_vexpand(true);
        slot.append(&count);
        let high = 3.0 + (TALLEST - 3.0) * f64::from(period.done) / most;
        let bar = gtk::DrawingArea::builder().content_height(high.round() as i32).build();
        let own = grown.clone();
        bar.set_draw_func(move |bar, cr, width, high| {
            // The colour is the style's, so the pointer and the keyboard change it.
            let ink = bar.color();
            let (wide, high) = (f64::from(width - 8).min(44.0), f64::from(high));
            let shown = (high * own.get()).max(1.0);
            cr.rectangle(0.0, 0.0, f64::from(width), high);
            cr.clip();
            cr.set_source_rgb(ink.red().into(), ink.green().into(), ink.blue().into());
            ui::rrect(cr, (f64::from(width) - wide) / 2.0, high - shown, wide, shown + 8.0, 4.0f64.min(shown));
            let _ = cr.fill();
        });
        drawings.push(bar.downgrade());
        slot.append(&bar);
        bars.append(&slot);
        let day = ui::lbl(&brief(period, months), "faint small");
        day.set_xalign(0.5);
        days.append(&day);
    }
    if rises {
        motion::run(&bars, 400, move |left| {
            grown.set(1.0 - left);
            drawings.iter().filter_map(|bar| bar.upgrade()).for_each(|bar| bar.queue_draw());
            true
        });
    }
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let holder = bars.downgrade();
    keys.connect_key_pressed(move |_, key, _, _| {
        let now = holder.upgrade().and_then(|bars| bars.focus_child());
        let next = now.as_ref().and_then(|now| match key {
            gdk::Key::Left => now.prev_sibling(),
            gdk::Key::Right => now.next_sibling(),
            _ => None,
        });
        let Some((now, next)) = now.zip(next) else { return glib::Propagation::Proceed };
        next.set_focusable(true);
        next.grab_focus();
        now.set_focusable(false);
        glib::Propagation::Stop
    });
    bars.add_controller(keys);
    let chart = ui::vbox(0);
    chart.append(&bars);
    chart.append(&days);
    chart
}

struct Bar {
    name: String,
    count: u32,
    ink: Rgb,
    says: String,
}

/// Rows of 32 px: a name, an 8 px bar as long as its share of the longest, and the number.
fn rows(bars: Vec<Bar>) -> gtk::Box {
    let list =
        gtk::Box::builder().orientation(gtk::Orientation::Vertical).accessible_role(gtk::AccessibleRole::List).build();
    let most = f64::from(bars.iter().map(|bar| bar.count).max().unwrap_or(0).max(1));
    for one in bars {
        let row = gtk::Box::builder().spacing(12).accessible_role(gtk::AccessibleRole::ListItem).build();
        row.set_size_request(-1, 32);
        row.update_property(&[gtk::accessible::Property::Label(&one.says)]);
        let name = ui::lbl(&one.name, "");
        name.set_width_chars(11);
        name.set_max_width_chars(11);
        name.set_tooltip_text(Some(&one.name));
        row.append(&name);
        let line = gtk::DrawingArea::builder().hexpand(true).content_height(8).valign(gtk::Align::Center).build();
        let (ink, share) = (one.ink, f64::from(one.count) / most);
        line.set_draw_func(move |_, cr, width, _| {
            let wide = f64::from(width) * share;
            if wide > 0.0 {
                cr.set_source_rgb(ink.0, ink.1, ink.2);
                ui::rrect(cr, 0.0, 0.0, wide.max(4.0), 8.0, 4.0f64.min(wide.max(4.0) / 2.0));
                let _ = cr.fill();
            }
        });
        row.append(&line);
        let count = ui::lbl(&one.count.to_string(), "faint small");
        count.set_size_request(28, -1);
        count.set_xalign(1.0);
        row.append(&count);
        list.append(&row);
    }
    list
}

#[cfg(test)]
mod tests {
    use super::*;

    fn period(start: &str) -> AnalyticsPeriod {
        AnalyticsPeriod { start: start.into(), created: 4, done: 2 }
    }

    #[test]
    fn a_period_is_said_short_and_whole() {
        assert_eq!(brief(&period("2026-12-21"), false), "Dec 21");
        assert_eq!(
            (brief(&period("2026-12-01"), true), brief(&period("2027-01-01"), true)),
            ("Dec".into(), "Jan 2027".into())
        );
        assert_eq!(whole(&period("2026-12-21"), false), "W52 · Dec 21 - 27, 2026");
        assert_eq!(whole(&period("2026-11-30"), false), "W49 · Nov 30 - Dec 6, 2026");
        assert_eq!(whole(&period("2026-12-28"), false), "W53 · Dec 28, 2026 - Jan 3, 2027");
        assert_eq!(whole(&period("2026-12-01"), true), "December 2026");
    }

    #[test]
    fn the_table_has_the_newest_first() {
        let text = table(&[period("2026-11-01"), period("2026-12-01")], true);
        assert_eq!(text, "Month\tCreated\tFinished\nDecember 2026\t4\t2\nNovember 2026\t4\t2");
    }

    #[test]
    fn a_property_lists_what_is_open_and_the_rest_last() {
        let slice = |key: &str, open| AnalyticsSlice { key: key.into(), name: key.into(), open, done: 1 };
        let all = [slice("a", 1), slice("b", 0), slice("c", 3), slice("", 9)];
        let keys: Vec<&str> = open_first(&all).iter().map(|slice| slice.key.as_str()).collect();
        assert_eq!(keys, ["c", "a", ""]);
    }
}
