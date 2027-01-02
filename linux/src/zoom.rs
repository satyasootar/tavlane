//! Text size: everything in a window drawn larger or smaller. A `Zoom` lays its one child out in the
//! room it would have at 100% and GTK draws it scaled, so no page asks for the size. A popover is a
//! surface of its own, so its content gets a `Zoom` too; the app menu and tooltips, which are GTK's
//! own, get their size from `style`.

use std::cell::{Cell, RefCell};
use std::sync::atomic::{AtomicU32, Ordering};

use gtk::prelude::*;
use gtk::subclass::prelude::*;
use gtk::{gdk, glib, gsk};
use gtk4 as gtk;

use crate::toasts::{self, Toast};
use crate::{A, Layout, View};

/// In percent, the same as the Windows app's `TextSize`.
pub const STEPS: [u32; 6] = [80, 90, 100, 110, 125, 150];

static NOW: AtomicU32 = AtomicU32::new(100);

pub fn now() -> f64 {
    f64::from(NOW.load(Ordering::Relaxed)) / 100.0
}

/// A length of the screen in the units the pages are laid out in.
pub fn inside(length: i32) -> i32 {
    (f64::from(length) / now()).round() as i32
}

/// The step nearest to what is stored: a file edited by hand can say anything.
pub fn nearest(size: u32) -> u32 {
    STEPS.into_iter().min_by_key(|step| step.abs_diff(size)).unwrap_or(100)
}

/// The next larger (1) or smaller (-1) size; the last one stays.
fn next(size: u32, by: isize) -> u32 {
    let at = STEPS.iter().position(|step| *step == size).unwrap_or(2);
    STEPS[at.saturating_add_signed(by).min(STEPS.len() - 1)]
}

/// The size a start begins with.
pub fn begin(size: u32) {
    NOW.store(size, Ordering::Relaxed);
}

pub fn step(app: &A, by: isize) {
    let size = app.st.borrow().text_size;
    set(app, next(size, by));
}

pub fn set(app: &A, size: u32) {
    if app.st.borrow().text_size != size {
        begin(size);
        app.st.borrow_mut().text_size = size;
        app.save_settings();
        app.win.child().and_downcast::<Zoom>().inspect(Zoom::follow);
        app.st.borrow_mut().compact = app.width() < 1100;
        app.restyle();
        app.refresh();
    }
    let back: Box<dyn Fn()> = {
        let app = app.clone();
        Box::new(move || set(&app, 100))
    };
    let actions = if size == 100 { Vec::new() } else { vec![("Back to 100%".to_string(), back)] };
    toasts::say(app, Toast { id: "text-size", text: format!("Text size {size}%"), actions, ..Toast::default() });
}

/// Ctrl and the wheel, but over the Timeline and Design, where it zooms what is under the pointer.
pub fn listen(app: &A) {
    let over_page = gtk::EventControllerMotion::new();
    app.page.add_controller(over_page.clone());
    let wheel = gtk::EventControllerScroll::new(gtk::EventControllerScrollFlags::VERTICAL);
    wheel.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, turned) = (app.clone(), Cell::new(0.0));
    wheel.connect_scroll(move |wheel, _, dy| {
        if !wheel.current_event_state().contains(gdk::ModifierType::CONTROL_MASK) {
            return glib::Propagation::Proceed;
        }
        let zooms = {
            let s = a.st.borrow();
            let view = s.view == View::Design || s.view == View::Items && s.layout == Layout::Gantt;
            view && s.over.is_none() && !s.full
        };
        if zooms && over_page.contains_pointer() && !crate::layer::is_open(&a) {
            return glib::Propagation::Proceed;
        }
        // A touchpad sends many small steps for one of a wheel.
        let notch = if wheel.unit() == gdk::ScrollUnit::Surface { 40.0 } else { 1.0 };
        turned.set(turned.get() + dy / notch);
        if turned.get().abs() >= 1.0 {
            step(&a, if turned.get() > 0.0 { -1 } else { 1 });
            turned.set(0.0);
        }
        glib::Propagation::Stop
    });
    app.win.add_controller(wheel);
}

/// The size of what GTK draws itself: nothing at 100%.
pub fn style() -> String {
    let now = now();
    if now == 1.0 {
        return String::new();
    }
    format!(
        "tooltip label {{ font-size: {:.1}px; }}\npopover.menu contents modelbutton {{ font-size: {:.1}px; min-height: {:.0}px; }}\n",
        12.0 * now,
        13.0 * now,
        28.0 * now
    )
}

/// What is put in this popover from now on follows the text size.
pub fn popover(pop: &gtk::Popover) {
    pop.connect_child_notify(|pop| {
        let Some(child) = pop.child().filter(|child| now() != 1.0 && !child.is::<Zoom>()) else { return };
        pop.set_child(gtk::Widget::NONE);
        pop.set_child(Some(&Zoom::new(&child)));
    });
}

/// The content of a widget's window before it is scaled: the place to measure in the page's units.
pub fn content(widget: &impl IsA<gtk::Widget>) -> Option<gtk::Widget> {
    let child = widget.root().and_downcast::<gtk::Window>()?.child()?;
    child.downcast_ref::<Zoom>().map_or(Some(child.clone()), |zoom| zoom.imp().child.borrow().clone())
}

mod imp {
    use super::*;

    pub struct Zoom {
        pub child: RefCell<Option<gtk::Widget>>,
        pub scale: Cell<f64>,
    }

    impl Default for Zoom {
        fn default() -> Zoom {
            Zoom { child: RefCell::default(), scale: Cell::new(1.0) }
        }
    }

    #[glib::object_subclass]
    impl ObjectSubclass for Zoom {
        const NAME: &'static str = "ObZoom";
        type Type = super::Zoom;
        type ParentType = gtk::Widget;
    }

    impl ObjectImpl for Zoom {
        fn dispose(&self) {
            self.child.take();
            while let Some(child) = self.obj().first_child() {
                child.unparent();
            }
        }
    }

    impl WidgetImpl for Zoom {
        fn request_mode(&self) -> gtk::SizeRequestMode {
            self.child.borrow().as_ref().map_or(gtk::SizeRequestMode::ConstantSize, |child| child.request_mode())
        }

        fn measure(&self, orientation: gtk::Orientation, for_size: i32) -> (i32, i32, i32, i32) {
            let child = self.child.borrow();
            let Some(child) = child.as_ref().filter(|child| child.should_layout()) else { return (0, 0, -1, -1) };
            let scale = self.scale.get();
            let for_size = if for_size < 0 { -1 } else { (f64::from(for_size) / scale).ceil() as i32 };
            let (least, natural, _, _) = child.measure(orientation, for_size);
            let scaled = |size: i32| (f64::from(size) * scale).ceil() as i32;
            (scaled(least), scaled(natural), -1, -1)
        }

        fn size_allocate(&self, width: i32, height: i32, _baseline: i32) {
            let scale = self.scale.get();
            if let Some(child) = self.child.borrow().as_ref().filter(|child| child.should_layout()) {
                let room = |size: i32| (f64::from(size) / scale).ceil() as i32;
                let scaled = gsk::Transform::new().scale(scale as f32, scale as f32);
                child.allocate(room(width), room(height), -1, Some(scaled));
            }
            // Popovers shown at a place of the window are its children too, and ask for this.
            let mut next = self.obj().first_child();
            while let Some(child) = next {
                next = child.next_sibling();
                if let Some(pop) = child.downcast_ref::<gtk::Popover>() {
                    pop.present();
                }
            }
        }
    }
}

glib::wrapper! {
    pub struct Zoom(ObjectSubclass<imp::Zoom>)
        @extends gtk::Widget,
        @implements gtk::Accessible, gtk::Buildable, gtk::ConstraintTarget;
}

impl Zoom {
    pub fn new(child: &impl IsA<gtk::Widget>) -> Zoom {
        let zoom: Zoom = glib::Object::new();
        child.set_parent(&zoom);
        zoom.imp().child.replace(Some(child.clone().upcast()));
        zoom.imp().scale.set(now());
        zoom
    }

    fn follow(&self) {
        self.imp().scale.set(now());
        self.queue_resize();
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn goes_step_by_step_and_stops_at_both_ends() {
        assert_eq!((next(100, 1), next(110, 1), next(150, 1)), (110, 125, 150));
        assert_eq!((next(100, -1), next(80, -1)), (90, 80));
        assert_eq!((nearest(0), nearest(104), nearest(118), nearest(900)), (80, 100, 125, 150));
    }
}
