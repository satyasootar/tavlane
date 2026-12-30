//! What the views that are one drawing share (Calendar, Timeline, and the table's rows): the widget that
//! is drawn, the pen that draws on it, and the voices that have its keyboard.

use std::cell::Cell;

use gtk::prelude::*;
use gtk::subclass::prelude::ObjectSubclassIsExt;
use gtk::{gdk, glib, graphene, gsk, pango};
use gtk4 as gtk;

use crate::ui::{self, Glyph, Rgb};

pub mod line {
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
    /// One drawing, whole: a widget a cell or a day would be many times as many.
    pub struct Line(ObjectSubclass<line::Line>)
        @extends gtk::Widget,
        @implements gtk::Accessible, gtk::Buildable, gtk::ConstraintTarget;
}

impl Line {
    /// A drawing at least `size` big. It draws nothing outside of itself.
    pub fn new(size: (i32, i32), draw: impl Fn(&Line, &gtk::Snapshot) + 'static) -> Line {
        let line: Line = glib::Object::new();
        line.imp().size.set(size);
        let _ = line.imp().draw.set(Box::new(draw));
        line.set_overflow(gtk::Overflow::Hidden);
        line
    }

    pub fn resize(&self, size: (i32, i32)) {
        if self.imp().size.replace(size) != size {
            self.queue_resize();
        }
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Rect {
    pub x: f64,
    pub y: f64,
    pub w: f64,
    pub h: f64,
}

impl Rect {
    pub fn new(x: f64, y: f64, w: f64, h: f64) -> Rect {
        Rect { x, y, w, h }
    }

    pub fn has(&self, x: f64, y: f64) -> bool {
        x >= self.x && x < self.x + self.w && y >= self.y && y < self.y + self.h
    }

    pub fn graphene(&self) -> graphene::Rect {
        graphene::Rect::new(self.x as f32, self.y as f32, self.w as f32, self.h as f32)
    }
}

/// Draws on a widget, with the colors of the table in `theme.rs` by their names.
pub struct Pen<'a> {
    pub at: &'a gtk::Widget,
    pub to: &'a gtk::Snapshot,
}

pub const NORMAL: pango::Weight = pango::Weight::Normal;
pub const MEDIUM: pango::Weight = pango::Weight::Medium;
pub const STRONG: pango::Weight = pango::Weight::Semibold;

/// Text of one line, or of as many as `lines`, cut with an ellipsis at `room`.
pub fn layout(
    at: &impl IsA<gtk::Widget>,
    text: &str,
    room: f64,
    lines: i32,
    size: i32,
    weight: pango::Weight,
) -> pango::Layout {
    let layout = at.create_pango_layout(Some(text));
    let mut font = layout.context().font_description().unwrap_or_default();
    font.set_absolute_size(f64::from(size * pango::SCALE));
    font.set_weight(weight);
    layout.set_font_description(Some(&font));
    layout.set_width((room.max(1.0) * f64::from(pango::SCALE)) as i32);
    layout.set_ellipsize(pango::EllipsizeMode::End);
    if lines > 1 {
        layout.set_wrap(pango::WrapMode::WordChar);
        layout.set_height(-lines);
    } else {
        layout.set_single_paragraph_mode(true);
    }
    layout
}

impl Pen<'_> {
    pub fn fill(&self, name: &str, x: f64, y: f64, w: f64, h: f64) {
        self.to.append_color(&ui::color(name).rgba(), &Rect::new(x, y, w, h).graphene());
    }

    /// A rounded box with an edge.
    pub fn card(&self, at: Rect, round: f64, fill: &str, edge: &str) {
        self.corners(at, [round; 4], ui::color(fill), Some((ui::color(edge), 1.0)));
    }

    /// The same with each corner its own (from the top left, clockwise), and the edge optional.
    pub fn corners(&self, at: Rect, round: [f64; 4], fill: Rgb, edge: Option<(Rgb, f64)>) {
        let [a, b, c, d] = round.map(|r| graphene::Size::new(r as f32, r as f32));
        let shape = gsk::RoundedRect::new(at.graphene(), a, b, c, d);
        self.to.push_rounded_clip(&shape);
        self.to.append_color(&fill.rgba(), &at.graphene());
        self.to.pop();
        if let Some((edge, width)) = edge {
            self.to.append_border(&shape, &[width as f32; 4], &[edge.rgba(); 4]);
        }
    }

    pub fn write(&self, layout: &pango::Layout, x: f64, y: f64, tone: Rgb) {
        self.to.save();
        self.to.translate(&graphene::Point::new(x as f32, y as f32));
        self.to.append_layout(layout, &tone.rgba());
        self.to.restore();
    }

    /// One line of text in the middle of a band from `y` on, `h` high; its width.
    #[allow(clippy::too_many_arguments)]
    pub fn text(
        &self,
        text: &str,
        x: f64,
        y: f64,
        room: f64,
        h: f64,
        size: i32,
        weight: pango::Weight,
        tone: &str,
    ) -> f64 {
        if text.is_empty() || room < 8.0 {
            return 0.0;
        }
        let line = layout(self.at, text, room, 1, size, weight);
        let (width, height) = line.pixel_size();
        self.write(&line, x, (y + (h - f64::from(height)) / 2.0).round(), ui::color(tone));
        f64::from(width)
    }

    pub fn glyph(&self, glyph: &Glyph, x: f64, y: f64, size: f64, tone: &str) {
        let cr = self.to.append_cairo(&Rect::new(x - 1.0, y - 1.0, size + 2.0, size + 2.0).graphene());
        ui::draw_at(&cr, glyph, x, y, size, ui::color(tone));
    }

    /// The edge around what has the keyboard.
    pub fn ring(&self, at: Rect, round: f64) {
        let shape = gsk::RoundedRect::from_rect(at.graphene(), round as f32);
        self.to.append_border(&shape, &[2.0; 4], &[ui::color("accent").rgba(); 4]);
    }
}

/// Two boxes without a size that have a drawing's keyboard in turn, so that a screen reader reads each
/// place the arrows go to. Together they are one stop for Tab.
pub struct Voices {
    pub root: gtk::Box,
    each: [gtk::Box; 2],
    at: Cell<usize>,
}

impl Voices {
    pub fn new(
        name: &str,
        key: impl Fn(gdk::Key, gdk::ModifierType) -> glib::Propagation + Clone + 'static,
        turned: impl Fn(bool) + Clone + 'static,
    ) -> Voices {
        let voice = |on| gtk::Box::builder().accessible_role(gtk::AccessibleRole::GridCell).focusable(on).build();
        let root = gtk::Box::builder().accessible_role(gtk::AccessibleRole::Grid).build();
        root.update_property(&[gtk::accessible::Property::Label(name)]);
        let each = [voice(true), voice(false)];
        for voice in &each {
            voice.update_property(&[gtk::accessible::Property::Label(name)]);
            let keys = gtk::EventControllerKey::new();
            let key = key.clone();
            keys.connect_key_pressed(move |_, pressed, _, mods| key(pressed, mods));
            voice.add_controller(keys);
            let turned = turned.clone();
            voice.connect_has_focus_notify(move |voice| turned(voice.has_focus()));
            root.append(voice);
        }
        Voices { root, each, at: Cell::new(0) }
    }

    /// Says where the keyboard is now.
    pub fn say(&self, text: &str) {
        let next = 1 - self.at.replace(1 - self.at.get());
        let (new, old) = (&self.each[next], &self.each[1 - next]);
        new.update_property(&[gtk::accessible::Property::Label(text)]);
        new.set_focusable(true);
        new.grab_focus();
        old.set_focusable(false);
    }

    pub fn grab(&self) {
        self.each[self.at.get()].grab_focus();
    }

    pub fn have_it(&self) -> bool {
        self.each.iter().any(|voice| voice.has_focus())
    }
}
