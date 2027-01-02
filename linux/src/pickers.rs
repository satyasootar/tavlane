//! The two popovers taken from the Mac app: the project icon picker (`IconPicker.swift`) and the
//! theme editor (`ThemeEditor.swift`). Both apply every change at once and stay open over it.

use std::cell::{Cell, RefCell};
use std::f64::consts::PI;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{cairo, gdk, gio, glib};
use gtk4 as gtk;
use tavlane_core::{Project, ThemeMode};

use crate::icons;
use crate::theme::Tint;
use crate::ui::{self, Glyph, Hsb, Rgb};

/// A popover beside `anchor`. Its parent is the window's content, not the anchor: the page under it
/// is rebuilt after each change, and the popover has to outlive that.
fn popover(anchor: &impl IsA<gtk::Widget>, side: gtk::PositionType, child: &impl IsA<gtk::Widget>) -> gtk::Popover {
    let pop = gtk::Popover::new();
    crate::zoom::popover(&pop);
    pop.set_child(Some(child));
    pop.set_position(side);
    let content = anchor.root().and_downcast::<gtk::Window>().and_then(|window| window.child());
    if let Some(content) = content
        && let Some(bounds) = anchor.compute_bounds(&content)
    {
        pop.set_parent(&content);
        let (x, y, w, h) = (bounds.x() as i32, bounds.y() as i32, bounds.width() as i32, bounds.height() as i32);
        pop.set_pointing_to(Some(&gdk::Rectangle::new(x, y, w.max(1), h.max(1))));
    }
    pop.connect_closed(|pop| {
        let pop = pop.clone();
        glib::idle_add_local_once(move || pop.unparent());
    });
    pop
}

// ---- icon picker ----

/// Shows other items in a grid.
type Show = Rc<dyn Fn(&[&str])>;

struct Emoji {
    text: String,
    /// The name and keywords, lowercased, for search.
    words: String,
    /// The place of its category in `CATEGORIES`.
    category: usize,
}

/// The category bar, in the Mac app's order: name, icon, and the groups of GTK's emoji data in it.
const CATEGORIES: [(&str, &str, &[u32]); 8] = [
    ("Smileys & People", "face.smiling", &[0, 1]),
    ("Animals & Nature", "sun.max.fill", &[3]),
    ("Food & Drink", "cup.and.saucer.fill", &[4]),
    ("Activity", "medal", &[6]),
    ("Travel & Places", "car.fill", &[5]),
    ("Objects", "gift.fill", &[7]),
    ("Symbols", "heart.fill", &[8]),
    ("Flags", "flag.fill", &[9]),
];

/// Every emoji, category after category, from the data GTK carries for its own emoji chooser: no
/// table of ours to keep up with Unicode. Empty if a later GTK changes the data's shape.
fn emoji_catalog() -> Vec<Emoji> {
    let Ok(bytes) = gio::resources_lookup_data("/org/gtk/libgtk/emoji/en.data", gio::ResourceLookupFlags::NONE) else {
        return Vec::new();
    };
    let Ok(shape) = glib::VariantType::new("a(aussasu)") else { return Vec::new() };
    let data = glib::Variant::from_bytes_with_type(&bytes, &shape);
    if !data.is_normal_form() {
        return Vec::new();
    }
    let mut all: Vec<Emoji> = data
        .iter()
        .filter_map(|entry| {
            let codes: Vec<u32> = entry.child_value(0).get()?;
            let name: String = entry.child_value(1).get()?;
            let keywords: Vec<String> = entry.child_value(3).get()?;
            let group: u32 = entry.child_value(4).get()?;
            let category = CATEGORIES.iter().position(|(_, _, groups)| groups.contains(&group))?;
            // A zero marks where a skin tone would go; without it the emoji is the plain one.
            let text: String =
                codes.iter().filter(|code| **code != 0).filter_map(|code| char::from_u32(*code)).collect();
            Some(Emoji { text, words: format!("{name} {}", keywords.join(" ")).to_lowercase(), category })
        })
        .collect();
    all.sort_by_key(|emoji| emoji.category);
    all
}

/// A grid of picks, eight a row; only the rows in view have widgets. Returns it with a function
/// that shows other items. A click on a cell runs `pick`.
fn grid(cell: fn(&str) -> gtk::Widget, current: Rc<RefCell<String>>, pick: Rc<dyn Fn(&str)>) -> (gtk::GridView, Show) {
    let selection = gtk::SingleSelection::new(None::<gtk::StringList>);
    selection.set_autoselect(false);
    selection.set_can_unselect(true);
    let factory = gtk::SignalListItemFactory::new();
    factory.connect_bind(move |_, item| {
        let Some(item) = item.downcast_ref::<gtk::ListItem>() else { return };
        let text = item.item().and_downcast::<gtk::StringObject>().map(|s| s.string()).unwrap_or_default();
        item.set_child(Some(&cell(&text)));
    });
    let view = gtk::GridView::new(Some(selection.clone()), Some(factory));
    view.set_min_columns(8);
    view.set_max_columns(8);
    view.add_css_class("ob-grid");

    // Showing other items moves the selection too; only a click is a pick.
    let quiet = Rc::new(Cell::new(false));
    let silenced = quiet.clone();
    selection.connect_selected_item_notify(move |selection| {
        if silenced.get() {
            return;
        }
        if let Some(picked) = selection.selected_item().and_downcast::<gtk::StringObject>() {
            pick(&picked.string());
        }
    });
    let show: Show = Rc::new(move |items: &[&str]| {
        quiet.set(true);
        selection.set_model(Some(&gtk::StringList::new(items)));
        let at = items.iter().position(|item| *item == current.borrow().as_str());
        selection.set_selected(at.map(|at| at as u32).unwrap_or(gtk::INVALID_LIST_POSITION));
        quiet.set(false);
    });
    (view, show)
}

fn scrolled(child: &impl IsA<gtk::Widget>) -> gtk::ScrolledWindow {
    gtk::ScrolledWindow::builder().hscrollbar_policy(gtk::PolicyType::Never).vexpand(true).child(child).build()
}

/// A project's icon, picked like a space icon in Arc: Emoji or Icon, and a trash button that clears
/// it. `pick` gets an emoji, an SF Symbol name, or nothing.
pub fn icon_picker(anchor: &impl IsA<gtk::Widget>, side: gtk::PositionType, icon: &str, pick: impl Fn(&str) + 'static) {
    let current = Rc::new(RefCell::new(icon.to_string()));
    let (held, pick) = (current.clone(), Rc::new(pick));
    let pick: Rc<dyn Fn(&str)> = Rc::new(move |icon: &str| {
        if *held.borrow() != icon {
            held.replace(icon.to_string());
            pick(icon);
        }
    });

    let body = ui::vbox(10);
    body.set_size_request(280, 330);
    body.set_margin_top(6);
    body.set_margin_bottom(6);
    body.set_margin_start(6);
    body.set_margin_end(6);

    let emoji = emoji_catalog();
    let (emoji_view, show_emoji) = grid(
        |text| {
            let label = gtk::Label::new(Some(text));
            label.add_css_class("ob-emoji");
            label.upcast()
        },
        current.clone(),
        pick.clone(),
    );
    let all: Rc<Vec<Emoji>> = Rc::new(emoji);
    let texts: Vec<&str> = all.iter().map(|e| e.text.as_str()).collect();
    show_emoji(&texts);
    let (symbol_view, show_symbols) =
        grid(|name| ui::glyph(Glyph::Symbol(ui::symbol(name)), 20).upcast(), current.clone(), pick.clone());
    let names: Vec<&str> = icons::SYMBOLS[..icons::PICKER].iter().map(|(name, _)| *name).collect();
    show_symbols(&names);

    // Emoji: search, the grid, and the categories, which jump to their first emoji.
    let emoji_tab = ui::vbox(8);
    let search = gtk::SearchEntry::new();
    search.set_placeholder_text(Some("Search"));
    search.add_css_class("ob-search");
    emoji_tab.append(&search);
    let emoji_scroll = scrolled(&emoji_view);
    emoji_tab.append(&emoji_scroll);
    emoji_tab.append(&gtk::Separator::new(gtk::Orientation::Horizontal));
    let (catalog, show) = (all.clone(), show_emoji.clone());
    search.connect_search_changed(move |search| {
        let query = search.text().to_lowercase();
        let words: Vec<&str> = query.split_whitespace().collect();
        let found: Vec<&str> =
            catalog.iter().filter(|e| words.iter().all(|w| e.words.contains(w))).map(|e| e.text.as_str()).collect();
        show(&found);
    });
    let categories = ui::hbox(0);
    categories.set_homogeneous(true);
    for (index, (name, symbol, _)) in CATEGORIES.iter().enumerate() {
        let (catalog, search, scroll) = (all.clone(), search.clone(), emoji_scroll.clone());
        let jump = ui::button(&ui::glyph(Glyph::Symbol(ui::symbol(symbol)), 16), "bare dim", name, move || {
            search.set_text("");
            let first = catalog.iter().position(|e| e.category == index).unwrap_or(0);
            let (row, rows) = ((first / 8) as f64, catalog.len().div_ceil(8).max(1) as f64);
            // After the grid has every emoji again and has measured itself.
            let scroll = scroll.clone();
            glib::timeout_add_local_once(std::time::Duration::from_millis(200), move || {
                let adjustment = scroll.vadjustment();
                adjustment.set_value(adjustment.upper() * row / rows);
            });
        });
        categories.append(&jump);
    }
    emoji_tab.append(&categories);

    let stack = gtk::Stack::new();
    stack.add_named(&emoji_tab, Some("emoji"));
    stack.add_named(&scrolled(&symbol_view), Some("icon"));
    stack.set_vexpand(true);

    // Emoji and Icon on a capsule, the chosen one on the accent; the trash beside them.
    let head = ui::hbox(8);
    head.set_halign(gtk::Align::Center);
    let tabs = ui::hbox(0);
    tabs.add_css_class("ob-tabs");
    tabs.set_homogeneous(true);
    tabs.set_size_request(150, -1);
    let buttons: Vec<gtk::Button> = ["Emoji", "Icon"].iter().map(|title| gtk::Button::with_label(title)).collect();
    let choose = {
        let (stack, buttons) = (stack.clone(), buttons.clone());
        Rc::new(move |tab: usize| {
            stack.set_visible_child_name(["emoji", "icon"][tab]);
            for (index, button) in buttons.iter().enumerate() {
                if index == tab { button.add_css_class("ob-on") } else { button.remove_css_class("ob-on") }
            }
        })
    };
    for (index, button) in buttons.iter().enumerate() {
        let choose = choose.clone();
        button.connect_clicked(move |_| choose(index));
        tabs.append(button);
    }
    head.append(&tabs);
    let (clear, emoji_shown, symbols_shown, catalog) = (pick.clone(), show_emoji, show_symbols, all.clone());
    head.append(&ui::button(
        &ui::glyph(Glyph::Symbol(ui::symbol("trash")), 14),
        "bare round",
        "Remove the icon",
        move || {
            clear("");
            // Shown again so neither grid keeps a highlight.
            emoji_shown(&catalog.iter().map(|e| e.text.as_str()).collect::<Vec<_>>());
            symbols_shown(&icons::SYMBOLS[..icons::PICKER].iter().map(|(name, _)| *name).collect::<Vec<_>>());
        },
    ));
    body.append(&head);
    body.append(&stack);
    choose(if ui::is_emoji(icon) { 0 } else { 1 });
    popover(anchor, side, &body).popup();
}

// ---- theme editor ----

/// The preset colors, nine at a time: vivid, pastel, and neutral.
const PRESETS: [&[&str]; 3] = [
    &["#E5484D", "#F76B15", "#FFC53D", "#46A758", "#12A594", "#0090FF", "#3E63DD", "#8E4EC6", "#D6409F"],
    &["#F4C2C2", "#F8D5B5", "#F6E7A8", "#C8E6C0", "#B8E3DC", "#BBD8F2", "#C9C8F2", "#DCC6EE", "#F1C4DD"],
    &["#FFFFFF", "#E4E4E4", "#C4C4C4", "#9C9C9C", "#747474", "#4E4E4E", "#2C2C2C", "#000000"],
];
const PAGE_NAMES: [&str; 3] = ["Bright", "Soft", "Gray"];

struct Draft {
    project: Project,
    /// The theme colors as the field's handles; the first is the big one.
    handles: Vec<Hsb>,
    selected: usize,
    page: usize,
}

/// The field's center and the radius at which a color is fully saturated.
fn field_frame(w: f64, h: f64) -> (f64, f64, f64) {
    (w / 2.0, h / 2.0, w.min(h) / 2.0 - 18.0)
}

/// The angle around the center picks the hue, the distance from it the saturation.
fn hue_and_saturation(x: f64, y: f64, (cx, cy, radius): (f64, f64, f64)) -> (f64, f64) {
    let (dx, dy) = (x - cx, cy - y);
    (dy.atan2(dx).rem_euclid(2.0 * PI) / (2.0 * PI), (dx.hypot(dy) / radius).min(1.0))
}

fn handle_point(handle: Hsb, (cx, cy, radius): (f64, f64, f64)) -> (f64, f64) {
    let (angle, distance) = (handle.0 * 2.0 * PI, handle.1 * radius);
    (cx + angle.cos() * distance, cy - angle.sin() * distance)
}

/// Moves handle `index` to a point of the field. The big handle turns the whole set, so the colors
/// stay in harmony; the small ones move alone.
fn move_handle(handles: &mut [Hsb], index: usize, hue: f64, saturation: f64) {
    if index > 0 {
        if let Some(handle) = handles.get_mut(index) {
            (handle.0, handle.1) = (hue, saturation);
        }
        return;
    }
    let Some(&first) = handles.first() else { return };
    let (turn, reach) = (hue - first.0, saturation - first.1);
    for (at, handle) in handles.iter_mut().enumerate() {
        *handle = if at == 0 {
            Hsb(hue, saturation, handle.2)
        } else {
            Hsb((handle.0 + turn).rem_euclid(1.0), (handle.1 + reach).clamp(0.0, 1.0), handle.2)
        };
    }
}

/// Moves the first handle to `swatch` and turns the others with it, keeping their spacing. A neutral
/// swatch makes every handle that gray.
fn recolor(handles: &mut [Hsb], swatch: Hsb) {
    let Some(&first) = handles.first() else { return };
    for handle in handles.iter_mut() {
        *handle = if swatch.1 < 0.05 {
            Hsb(handle.0, 0.0, swatch.2)
        } else {
            Hsb(
                (swatch.0 + handle.0 - first.0).rem_euclid(1.0),
                (swatch.1 + handle.1 - first.1).clamp(0.15, 1.0),
                swatch.2,
            )
        };
    }
    handles[0] = swatch;
}

/// A drawing area that reports where a press or drag is, in its own coordinates.
fn dragged(area: &gtk::DrawingArea, f: impl Fn(f64, f64, bool) + 'static) {
    let drag = gtk::GestureDrag::new();
    let f = Rc::new(f);
    let begin = f.clone();
    drag.connect_drag_begin(move |_, x, y| begin(x, y, true));
    drag.connect_drag_update(move |drag, dx, dy| {
        if let Some((x, y)) = drag.start_point() {
            f(x + dx, y + dy, false);
        }
    });
    area.add_controller(drag);
}

fn source(cr: &cairo::Context, color: gdk::RGBA, alpha: f64) {
    cr.set_source_rgba(color.red() as f64, color.green() as f64, color.blue() as f64, alpha);
}

/// A preset color as a 24 px disc, ringed when it is the current one; `None` is the dashed ring
/// that turns the tint off.
fn swatch(color: Option<Rgb>, current: bool) -> gtk::DrawingArea {
    let area = gtk::DrawingArea::new();
    area.set_content_width(30);
    area.set_content_height(30);
    area.set_draw_func(move |area, cr, _, _| {
        let fg = area.color();
        ui::circle(cr, 15.0, 15.0, 11.5);
        match color {
            Some(color) => {
                cr.set_source_rgb(color.0, color.1, color.2);
                let _ = cr.fill_preserve();
                source(cr, fg, 0.15);
                cr.set_line_width(1.0);
            }
            None => {
                source(cr, fg, 0.6);
                cr.set_line_width(1.5);
                cr.set_dash(&[3.0, 2.0], 0.0);
            }
        }
        let _ = cr.stroke();
        if current {
            cr.set_dash(&[], 0.0);
            source(cr, fg, 0.8);
            cr.set_line_width(2.0);
            ui::circle(cr, 15.0, 15.0, 14.0);
            let _ = cr.stroke();
        }
    });
    area
}

/// Changes where themes show, for all projects.
pub type SetTint = Rc<dyn Fn(Tint)>;

/// The theme panel beside `anchor`, 296 px: the sidebar's tone, a field where up to three colors are
/// dragged, three palettes, Strength and Grain, and where themes show. `changed` runs on every
/// change, for a live preview; `closed` once: with the result, or with nothing when nothing changed.
pub fn theme_editor(
    anchor: &impl IsA<gtk::Widget>,
    side: gtk::PositionType,
    project: Project,
    scope: Option<(Tint, SetTint)>,
    changed: impl Fn(&Project) + 'static,
    closed: impl Fn(Option<&Project>) + 'static,
) {
    let handles = ui::theme_colors(&project).into_iter().take(3).map(Hsb::of).collect();
    let title = if project.name.is_empty() { "Theme".to_string() } else { format!("Theme of {}", project.name) };
    // The field starts with the stored colors; one without any keeps having none until it is changed.
    let draft = Rc::new(RefCell::new(Draft { project, handles, selected: 0, page: 0 }));
    // What runs after every change. It is set once the widgets it redraws exist, and they call it.
    let update: Rc<RefCell<Rc<dyn Fn()>>> = Rc::new(RefCell::new(Rc::new(|| {})));
    let run: Rc<dyn Fn()> = {
        let update = update.clone();
        Rc::new(move || {
            let update = update.borrow().clone();
            update();
        })
    };

    let body = ui::vbox(12);
    body.set_size_request(264, -1);
    body.set_margin_top(8);
    body.set_margin_bottom(8);
    body.set_margin_start(10);
    body.set_margin_end(10);
    let heading = ui::lbl(&title, "strong");
    heading.set_max_width_chars(30);
    body.append(&heading);

    // The sidebar's tone in words; the page keeps the app's.
    let modes = tabs(
        &[("Match app", ThemeMode::Auto), ("Light", ThemeMode::Light), ("Dark", ThemeMode::Dark)],
        &draft,
        &run,
        |d, mode| d.project.theme_mode = mode,
    );
    body.append(&modes.0);

    // The dotted field: each dot shows the color under it, faintly.
    let field = gtk::DrawingArea::new();
    field.set_content_height(176);
    field.set_hexpand(true);
    field.add_css_class("ob-field");
    field.set_focusable(true);
    field.set_tooltip_text(Some("Arrow keys change the color, 1 to 3 choose one"));
    let d = draft.clone();
    field.set_draw_func(move |_, cr, w, h| {
        let (d, frame) = (d.borrow(), field_frame(w as f64, h as f64));
        let mut y = 5.5;
        while y < h as f64 {
            let mut x = 5.5;
            while x < w as f64 {
                let (hue, saturation) = hue_and_saturation(x, y, frame);
                let color = Hsb(hue, saturation, 0.9).rgb();
                cr.set_source_rgba(color.0, color.1, color.2, 0.55);
                ui::circle(cr, x, y, 1.0);
                let _ = cr.fill();
                x += 11.0;
            }
            y += 11.0;
        }
        // A thin dashed line joins the colors in their order.
        cr.set_source_rgba(0.5, 0.5, 0.5, 0.8);
        cr.set_line_width(1.0);
        cr.set_dash(&[3.0, 3.0], 0.0);
        for handle in &d.handles {
            let (x, y) = handle_point(*handle, frame);
            cr.line_to(x, y);
        }
        let _ = cr.stroke();
        cr.set_dash(&[], 0.0);
        for (index, handle) in d.handles.iter().enumerate() {
            let ((x, y), color) = (handle_point(*handle, frame), handle.rgb());
            let radius = if index == d.selected { 12.5 } else { 10.0 };
            cr.set_source_rgba(0.0, 0.0, 0.0, 0.25);
            ui::circle(cr, x, y + 1.0, radius + 1.0);
            let _ = cr.fill();
            cr.set_source_rgb(1.0, 1.0, 1.0);
            ui::circle(cr, x, y, radius);
            let _ = cr.fill();
            cr.set_source_rgb(color.0, color.1, color.2);
            ui::circle(cr, x, y, radius - 2.5);
            let _ = cr.fill();
        }
    });
    let (d, run_drag, area, dragging) = (draft.clone(), run.clone(), field.clone(), Cell::new(0));
    dragged(&field, move |x, y, began| {
        let frame = field_frame(area.width() as f64, area.height() as f64);
        {
            let mut d = d.borrow_mut();
            if began {
                area.grab_focus();
                // The handle under the pointer, or the selected one from anywhere else.
                let near = |handle: &Hsb| {
                    let (hx, hy) = handle_point(*handle, frame);
                    (hx - x).hypot(hy - y)
                };
                let nearest = (0..d.handles.len()).filter(|i| near(&d.handles[*i]) < 20.0);
                let nearest = nearest.min_by(|a, b| near(&d.handles[*a]).total_cmp(&near(&d.handles[*b])));
                d.selected = nearest.unwrap_or(d.selected);
                dragging.set(d.selected);
            }
            let (hue, saturation) = hue_and_saturation(x, y, frame);
            move_handle(&mut d.handles, dragging.get(), hue, saturation);
            strengthen(&mut d.project);
        }
        run_drag();
    });
    let keys = gtk::EventControllerKey::new();
    let (d, run_keys) = (draft.clone(), run.clone());
    keys.connect_key_pressed(move |_, key, _, _| {
        {
            let mut d = d.borrow_mut();
            let at = d.selected;
            let Hsb(hue, saturation, _) = d.handles[at];
            let (hue, saturation) = match key {
                gdk::Key::Left => (hue - 1.0 / 72.0, saturation),
                gdk::Key::Right => (hue + 1.0 / 72.0, saturation),
                gdk::Key::Up => (hue, saturation + 0.04),
                gdk::Key::Down => (hue, saturation - 0.04),
                gdk::Key::_1 | gdk::Key::_2 | gdk::Key::_3 => {
                    let wanted = if key == gdk::Key::_1 {
                        0
                    } else if key == gdk::Key::_2 {
                        1
                    } else {
                        2
                    };
                    d.selected = wanted.min(d.handles.len() - 1);
                    (hue, saturation)
                }
                _ => return glib::Propagation::Proceed,
            };
            if d.selected == at {
                move_handle(&mut d.handles, at, hue.rem_euclid(1.0), saturation.clamp(0.0, 1.0));
                strengthen(&mut d.project);
            }
        }
        run_keys();
        glib::Propagation::Stop
    });
    field.add_controller(keys);
    body.append(&field);

    let counts = ui::hbox(4);
    let says = ui::lbl("", "dim small");
    says.set_hexpand(true);
    counts.append(&says);
    let (d, run_less) = (draft.clone(), run.clone());
    let less = ui::button(&ui::icon("minus"), "bare", "Remove the chosen color", move || {
        {
            let mut d = d.borrow_mut();
            if d.handles.len() > 1 {
                let at = d.selected.min(d.handles.len() - 1);
                d.handles.remove(at);
                d.selected = d.selected.min(d.handles.len() - 1);
            }
        }
        run_less();
    });
    let (d, run_more) = (draft.clone(), run.clone());
    let more = ui::button(&ui::icon("plus"), "bare", "Add a color", move || {
        {
            let mut d = d.borrow_mut();
            if let Some(&last) = d.handles.last()
                && d.handles.len() < 3
            {
                d.handles.push(Hsb((last.0 + 65.0 / 360.0).rem_euclid(1.0), last.1.max(0.35), last.2));
                d.selected = d.handles.len() - 1;
            }
        }
        run_more();
    });
    counts.append(&less);
    counts.append(&more);
    body.append(&counts);

    let palettes =
        tabs(&[(PAGE_NAMES[0], 0), (PAGE_NAMES[1], 1), (PAGE_NAMES[2], 2)], &draft, &run, |d, page| d.page = page);
    body.append(&palettes.0);
    let swatches = ui::hbox(0);
    body.append(&swatches);

    let (strength_row, strength, strength_says) = slider("Strength", &draft, &run, |p| &mut p.theme_intensity);
    let (grain_row, grain, grain_says) = slider("Grain", &draft, &run, |p| &mut p.theme_grain);
    body.append(&strength_row);
    body.append(&grain_row);
    if let Some((tint, show)) = scope {
        let head = ui::hbox(6);
        head.append(&ui::lbl("Show in", ""));
        head.append(&ui::lbl("all projects", "faint small"));
        body.append(&head);
        let row = ui::hbox(0);
        row.add_css_class("ob-tabs");
        let buttons: Rc<RefCell<Vec<(Tint, gtk::Button)>>> = Rc::default();
        for (to, _, title) in Tint::ALL {
            let (show, all) = (show.clone(), buttons.clone());
            let button = ui::text_button(title, if to == tint { "on" } else { "" }, move || {
                show(to);
                all.borrow().iter().for_each(|(tint, button)| mark(button, *tint == to));
            });
            button.set_hexpand(true);
            row.append(&button);
            buttons.borrow_mut().push((to, button));
        }
        body.append(&row);
    }
    let foot = ui::hbox(8);
    let (d, run_reset) = (draft.clone(), run.clone());
    foot.append(&ui::text_button("Reset", "bare", move || {
        {
            // The look without a theme: no strength, tone, or grain of its own.
            let mut d = d.borrow_mut();
            d.project.theme_intensity = 0;
            d.project.theme_grain = 0;
            d.project.theme_mode = ThemeMode::Auto;
        }
        run_reset();
    }));
    foot.append(&ui::spacer());
    let pop = popover(anchor, side, &body);
    let weak = pop.downgrade();
    foot.append(&ui::text_button("Done", "pill primary", move || {
        if let Some(pop) = weak.upgrade() {
            pop.popdown();
        }
    }));
    body.append(&foot);

    let changed = Rc::new(changed);
    let (d, run_swatch) = (draft.clone(), run.clone());
    update.replace(Rc::new(move || {
        let (project, page) = {
            let mut d = d.borrow_mut();
            d.project.theme_colors = d.handles.iter().map(|handle| handle.rgb().css()).collect();
            (d.project.clone(), d.page)
        };
        modes.1.iter().for_each(|(mode, button)| mark(button, *mode == project.theme_mode));
        palettes.1.iter().for_each(|(at, button)| mark(button, *at == page));
        let many = project.theme_colors.len();
        says.set_text(&if many == 1 { "1 color".to_string() } else { format!("{many} colors") });
        less.set_sensitive(many > 1);
        more.set_sensitive(many < 3);
        field.queue_draw();
        for (scale, says, value) in
            [(&strength, &strength_says, project.theme_intensity), (&grain, &grain_says, project.theme_grain)]
        {
            if scale.value() as i64 != value {
                scale.set_value(value as f64);
            }
            says.set_text(&if value == 0 { "Off".to_string() } else { format!("{value}%") });
        }

        let off = project.theme_intensity == 0;
        ui::clear(&swatches);
        let d_none = d.clone();
        let run = run_swatch.clone();
        swatches.append(&ui::button(&swatch(None, off), "bare", "No color", move || {
            d_none.borrow_mut().project.theme_intensity = 0;
            run();
        }));
        let first = project.theme_colors.first().cloned().unwrap_or_default();
        for hex in PRESETS[page] {
            let Some(color) = Rgb::hex(hex) else { continue };
            let (d, run) = (d.clone(), run_swatch.clone());
            swatches.append(&ui::button(&swatch(Some(color), !off && first == *hex), "bare", hex, move || {
                {
                    let mut d = d.borrow_mut();
                    strengthen(&mut d.project);
                    recolor(&mut d.handles, Hsb::of(color));
                }
                run();
            }));
        }
        changed(&project);
    }));
    run();
    // As it opened: the colors are written as the handles have them, which is not yet a change.
    let opened = draft.borrow().project.clone();

    pop.connect_closed(move |_| {
        // The update holds the widgets and they hold it: let go, or the editor stays in memory.
        update.replace(Rc::new(|| {}));
        let project = draft.borrow().project.clone();
        closed(Some(&project).filter(|project| **project != opened));
    });
    pop.popup();
}

/// A color chosen while the theme is off turns it on, half strong.
fn strengthen(project: &mut Project) {
    if project.theme_intensity == 0 {
        project.theme_intensity = 50;
    }
}

fn mark(button: &gtk::Button, on: bool) {
    if on { button.add_css_class("ob-on") } else { button.remove_css_class("ob-on") }
}

/// A row of words of which one is chosen, with what each stands for.
fn tabs<T: Copy + 'static>(
    choices: &[(&str, T)],
    draft: &Rc<RefCell<Draft>>,
    run: &Rc<dyn Fn()>,
    set: fn(&mut Draft, T),
) -> (gtk::Box, Vec<(T, gtk::Button)>) {
    let row = ui::hbox(0);
    row.add_css_class("ob-tabs");
    let buttons = choices
        .iter()
        .map(|(title, value)| {
            let (d, run, value) = (draft.clone(), run.clone(), *value);
            let button = ui::text_button(title, "", move || {
                set(&mut d.borrow_mut(), value);
                run();
            });
            button.set_hexpand(true);
            row.append(&button);
            (value, button)
        })
        .collect();
    (row, buttons)
}

/// Strength or Grain, 0 to 100: its name, its value in words, and a slider under them.
fn slider(
    title: &str,
    draft: &Rc<RefCell<Draft>>,
    run: &Rc<dyn Fn()>,
    of: fn(&mut Project) -> &mut i64,
) -> (gtk::Box, gtk::Scale, gtk::Label) {
    let body = ui::vbox(2);
    let head = ui::hbox(8);
    let name = ui::lbl(title, "");
    name.set_hexpand(true);
    head.append(&name);
    let says = ui::lbl("", "dim small");
    head.append(&says);
    body.append(&head);
    let scale = gtk::Scale::with_range(gtk::Orientation::Horizontal, 0.0, 100.0, 1.0);
    scale.set_increments(1.0, 10.0);
    scale.set_draw_value(false);
    scale.set_value(*of(&mut draft.borrow_mut().project) as f64);
    scale.update_property(&[gtk::accessible::Property::Label(title)]);
    let (d, run) = (draft.clone(), run.clone());
    scale.connect_value_changed(move |scale| {
        let value = scale.value().round() as i64;
        let new = std::mem::replace(of(&mut d.borrow_mut().project), value) != value;
        if new {
            run();
        }
    });
    body.append(&scale);
    (body, scale, says)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn hexes(handles: &[Hsb]) -> Vec<String> {
        handles.iter().map(|handle| handle.rgb().css()).collect()
    }

    #[test]
    fn a_point_of_the_field_and_its_color_agree() {
        let frame = field_frame(312.0, 230.0);
        for handle in [Hsb(0.0, 1.0, 0.9), Hsb(0.3, 0.5, 0.9), Hsb(0.75, 0.2, 0.9)] {
            let (x, y) = handle_point(handle, frame);
            let (hue, saturation) = hue_and_saturation(x, y, frame);
            assert!((hue - handle.0).abs() < 1e-9 && (saturation - handle.1).abs() < 1e-9);
        }
        // Past the edge the color is fully saturated, not more.
        assert_eq!(hue_and_saturation(10_000.0, 115.0, frame).1, 1.0);
    }

    #[test]
    fn the_big_handle_turns_the_set_and_a_small_one_moves_alone() {
        let mut handles = vec![Hsb(0.1, 0.5, 0.9), Hsb(0.3, 0.6, 0.8)];
        move_handle(&mut handles, 0, 0.9, 0.7);
        assert!((handles[1].0 - 0.1).abs() < 1e-9 && (handles[1].1 - 0.8).abs() < 1e-9 && handles[1].2 == 0.8);
        move_handle(&mut handles, 1, 0.5, 0.2);
        assert!(handles[0] == Hsb(0.9, 0.7, 0.9) && handles[1] == Hsb(0.5, 0.2, 0.8));
    }

    #[test]
    fn a_swatch_recolors_every_handle_and_keeps_their_spacing() {
        let blue = Hsb::of(Rgb::hex("#0090FF").unwrap());
        let mut handles = vec![Hsb(0.0, 0.8, 0.9), Hsb(0.25, 0.8, 0.9)];
        recolor(&mut handles, blue);
        assert_eq!(hexes(&handles)[0], "#0090FF");
        assert!((handles[1].0 - (blue.0 + 0.25)).abs() < 1e-9);
        // A gray swatch makes every handle that gray.
        recolor(&mut handles, Hsb::of(Rgb::hex("#747474").unwrap()));
        assert_eq!(hexes(&handles), ["#747474", "#747474"]);
    }
}
