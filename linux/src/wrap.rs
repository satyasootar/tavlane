//! Two ways to lay out that GTK has none for: a row that goes on in the next line where the room ends,
//! and a column in the middle that is never wider than its most.

use std::cell::{Cell, RefCell};
use std::rc::Rc;

use gtk::glib;
use gtk::prelude::*;
use gtk::subclass::prelude::*;
use gtk4 as gtk;

mod imp {
    use super::*;

    #[derive(Default)]
    pub struct Wrap(pub Cell<i32>);

    #[glib::object_subclass]
    impl ObjectSubclass for Wrap {
        const NAME: &'static str = "ObWrap";
        type Type = super::Wrap;
        type ParentType = gtk::LayoutManager;
    }

    impl ObjectImpl for Wrap {}

    impl Wrap {
        /// Where each child goes in a width, and how tall that is.
        fn places(&self, widget: &gtk::Widget, width: i32) -> (Vec<(gtk::Widget, [i32; 4])>, i32) {
            let gap = self.0.get();
            let (mut x, mut y, mut tall) = (0, 0, 0);
            let mut places = Vec::new();
            let mut next = widget.first_child();
            while let Some(child) = next {
                next = child.next_sibling();
                if !child.should_layout() {
                    continue;
                }
                let (least, natural, _, _) = child.measure(gtk::Orientation::Horizontal, -1);
                let w = natural.min(width).max(least);
                if x > 0 && x + w > width {
                    (x, y, tall) = (0, y + tall + gap, 0);
                }
                let h = child.measure(gtk::Orientation::Vertical, w).1;
                places.push((child, [x, y, w, h]));
                x += w + gap;
                tall = tall.max(h);
            }
            (places, y + tall)
        }
    }

    impl LayoutManagerImpl for Wrap {
        fn request_mode(&self, _: &gtk::Widget) -> gtk::SizeRequestMode {
            gtk::SizeRequestMode::HeightForWidth
        }

        fn measure(&self, widget: &gtk::Widget, way: gtk::Orientation, size: i32) -> (i32, i32, i32, i32) {
            if way == gtk::Orientation::Vertical {
                let tall = self.places(widget, if size < 0 { i32::MAX / 2 } else { size }).1;
                return (tall, tall, -1, -1);
            }
            let (mut least, mut all) = (0, 0);
            let mut next = widget.first_child();
            while let Some(child) = next {
                if child.should_layout() {
                    let (own, natural, _, _) = child.measure(way, -1);
                    least = least.max(own);
                    all += natural + if all > 0 { self.0.get() } else { 0 };
                }
                next = child.next_sibling();
            }
            (least, all.max(least), -1, -1)
        }

        fn allocate(&self, widget: &gtk::Widget, width: i32, _: i32, _: i32) {
            for (child, [x, y, w, h]) in self.places(widget, width).0 {
                child.size_allocate(&gtk::Allocation::new(x, y, w, h), -1);
            }
        }
    }

    #[derive(Default)]
    pub struct Columns(pub Cell<bool>);

    #[glib::object_subclass]
    impl ObjectSubclass for Columns {
        const NAME: &'static str = "ObColumns";
        type Type = super::Columns;
        type ParentType = gtk::LayoutManager;
    }

    impl ObjectImpl for Columns {}

    impl Columns {
        const GAP: i32 = 16;

        fn places(&self, widget: &gtk::Widget, width: i32) -> (Vec<(gtk::Widget, [i32; 4])>, i32) {
            // The page is 48 px wider than its cards.
            let count = if width < 812 { 1 } else { 2 + i32::from(width > 1452) };
            let wide = (width - Self::GAP * (count - 1)) / count;
            let mut tall = vec![0; count as usize];
            let (mut places, mut pushed) = (Vec::new(), 0);
            let children = std::iter::successors(widget.first_child(), |child| child.next_sibling());
            for (at, child) in children.filter(|child| child.should_layout()).enumerate() {
                let own = wide.max(child.measure(gtk::Orientation::Horizontal, -1).0);
                let high = child.measure(gtk::Orientation::Vertical, own).1;
                if at == 0 && self.0.get() {
                    places.push((child, [0, 0, own, high]));
                    pushed = high + Self::GAP;
                    continue;
                }
                let least = (0..tall.len()).min_by_key(|column| tall[*column]).unwrap_or(0);
                let y = tall[least] + if least == 0 { pushed } else { 0 };
                places.push((child, [least as i32 * (wide + Self::GAP), y, own, high]));
                tall[least] += high + Self::GAP;
            }
            tall[0] += pushed;
            (places, tall.into_iter().max().unwrap_or(0).max(Self::GAP) - Self::GAP)
        }
    }

    impl LayoutManagerImpl for Columns {
        fn request_mode(&self, _: &gtk::Widget) -> gtk::SizeRequestMode {
            gtk::SizeRequestMode::HeightForWidth
        }

        fn measure(&self, widget: &gtk::Widget, way: gtk::Orientation, size: i32) -> (i32, i32, i32, i32) {
            if way == gtk::Orientation::Vertical {
                let tall = self.places(widget, if size < 0 { 900 } else { size }).1;
                return (tall, tall, -1, -1);
            }
            let children = std::iter::successors(widget.first_child(), |child| child.next_sibling());
            let least = children.map(|child| child.measure(way, -1).0).max().unwrap_or(0);
            (least, least.max(900), -1, -1)
        }

        fn allocate(&self, widget: &gtk::Widget, width: i32, _: i32, _: i32) {
            for (child, [x, y, w, h]) in self.places(widget, width).0 {
                child.size_allocate(&gtk::Allocation::new(x, y, w, h), -1);
            }
        }
    }

    type Told = Rc<dyn Fn(bool)>;

    /// The most it is wide, whether it stays at the left, and what `fold` set.
    #[derive(Default)]
    pub struct Column {
        pub most: Cell<i32>,
        pub left: Cell<bool>,
        pub fold: Cell<i32>,
        pub folded: Cell<bool>,
        pub long: Cell<Option<bool>>,
        pub told: RefCell<Option<Told>>,
    }

    impl Column {
        fn long(&self, tall: i32) -> bool {
            self.fold.get() > 0 && tall > self.fold.get() + 24
        }
    }

    #[glib::object_subclass]
    impl ObjectSubclass for Column {
        const NAME: &'static str = "ObColumn";
        type Type = super::Column;
        type ParentType = gtk::LayoutManager;
    }

    impl ObjectImpl for Column {}
    impl LayoutManagerImpl for Column {
        fn request_mode(&self, _: &gtk::Widget) -> gtk::SizeRequestMode {
            gtk::SizeRequestMode::HeightForWidth
        }

        fn measure(&self, widget: &gtk::Widget, way: gtk::Orientation, size: i32) -> (i32, i32, i32, i32) {
            let Some(child) = widget.first_child() else { return (0, 0, -1, -1) };
            let (least, natural, _, _) = match way {
                gtk::Orientation::Vertical if size >= 0 => child.measure(way, size.min(self.most.get())),
                _ => child.measure(way, -1),
            };
            if way == gtk::Orientation::Vertical {
                if self.folded.get() && self.long(natural) {
                    return (self.fold.get(), self.fold.get(), -1, -1);
                }
                (least, natural, -1, -1)
            } else {
                (least, natural.min(self.most.get()).max(least), -1, -1)
            }
        }

        fn allocate(&self, widget: &gtk::Widget, width: i32, height: i32, _: i32) {
            let Some(child) = widget.first_child() else { return };
            let wide = width.min(self.most.get()).max(child.measure(gtk::Orientation::Horizontal, -1).0);
            let from = if self.left.get() { 0 } else { (width - wide).max(0) / 2 };
            let whole = child.measure(gtk::Orientation::Vertical, wide).1;
            let long = self.long(whole);
            // What is under the fold is laid out too, and cut off by the holder.
            let height = if long { whole.max(height) } else { height };
            child.size_allocate(&gtk::Allocation::new(from, 0, wide, height), -1);
            if self.long.replace(Some(long)) != Some(long)
                && let Some(told) = self.told.borrow().clone()
            {
                glib::idle_add_local_once(move || told(long));
            }
        }
    }
}

glib::wrapper! {
    pub struct Column(ObjectSubclass<imp::Column>) @extends gtk::LayoutManager;
}

glib::wrapper! {
    pub struct Columns(ObjectSubclass<imp::Columns>) @extends gtk::LayoutManager;
}

/// Cards of their own heights in one to three columns, 16 px apart: each goes under the shortest column so
/// far. They keep their order, so Tab and a screen reader go by it.
pub fn columns() -> gtk::Box {
    let layout: Columns = glib::Object::new();
    let holder = crate::ui::vbox(0);
    holder.set_layout_manager(Some(layout));
    holder
}

/// Whether the first card stands on top of the first column and moves only what is under it.
pub fn first_apart(holder: &gtk::Box, on: bool) {
    if let Some(layout) = holder.layout_manager().and_downcast::<Columns>() {
        layout.imp().0.set(on);
        layout.layout_changed();
    }
}

/// A child in the middle, at most `most` wide.
pub fn column(child: &impl IsA<gtk::Widget>, most: i32) -> gtk::Box {
    let layout: Column = glib::Object::new();
    layout.imp().most.set(most);
    let holder = crate::ui::hbox(0);
    holder.set_layout_manager(Some(layout));
    holder.append(child);
    holder
}

/// A child at the left, at most `most` wide.
pub fn at_left(child: &impl IsA<gtk::Widget>, most: i32) -> gtk::Box {
    let holder = column(child, most);
    if let Some(layout) = holder.layout_manager().and_downcast::<Column>() {
        layout.imp().left.set(true);
    }
    holder
}

/// A child at the left, at most `most` wide, that can be cut at `fold` high (`fold`). `told` hears whether
/// it is longer than that; a line more or less isn't.
pub fn folding(child: &impl IsA<gtk::Widget>, most: i32, fold: i32, told: impl Fn(bool) + 'static) -> gtk::Box {
    let holder = column(child, most);
    if let Some(layout) = holder.layout_manager().and_downcast::<Column>() {
        layout.imp().left.set(true);
        layout.imp().fold.set(fold);
        layout.imp().told.replace(Some(Rc::new(told)));
    }
    holder
}

pub fn fold(holder: &gtk::Box, on: bool) {
    holder.set_overflow(if on { gtk::Overflow::Hidden } else { gtk::Overflow::Visible });
    if let Some(layout) = holder.layout_manager().and_downcast::<Column>()
        && layout.imp().folded.replace(on) != on
    {
        layout.layout_changed();
    }
}

glib::wrapper! {
    pub struct Wrap(ObjectSubclass<imp::Wrap>) @extends gtk::LayoutManager;
}

/// A box whose children wrap, `gap` apart.
pub fn row(gap: i32) -> gtk::Box {
    let layout: Wrap = glib::Object::new();
    layout.imp().0.set(gap);
    let row = crate::ui::hbox(0);
    row.set_layout_manager(Some(layout));
    row
}
