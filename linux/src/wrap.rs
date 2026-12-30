//! Two ways to lay out that GTK has none for: a row that goes on in the next line where the room ends,
//! and a column in the middle that is never wider than its most.

use std::cell::Cell;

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
    pub struct Column(pub Cell<i32>);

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
                gtk::Orientation::Vertical if size >= 0 => child.measure(way, size.min(self.0.get())),
                _ => child.measure(way, -1),
            };
            if way == gtk::Orientation::Vertical {
                (least, natural, -1, -1)
            } else {
                (least, natural.min(self.0.get()).max(least), -1, -1)
            }
        }

        fn allocate(&self, widget: &gtk::Widget, width: i32, height: i32, _: i32) {
            let Some(child) = widget.first_child() else { return };
            let wide = width.min(self.0.get()).max(child.measure(gtk::Orientation::Horizontal, -1).0);
            child.size_allocate(&gtk::Allocation::new((width - wide).max(0) / 2, 0, wide, height), -1);
        }
    }
}

glib::wrapper! {
    pub struct Column(ObjectSubclass<imp::Column>) @extends gtk::LayoutManager;
}

/// A child in the middle, at most `most` wide.
pub fn column(child: &impl IsA<gtk::Widget>, most: i32) -> gtk::Box {
    let layout: Column = glib::Object::new();
    layout.imp().0.set(most);
    let holder = crate::ui::hbox(0);
    holder.set_layout_manager(Some(layout));
    holder.append(child);
    holder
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
