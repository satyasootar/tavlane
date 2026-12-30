//! Movement: the style sheet has the short ones (a press, a hover, a popover); what is here needs a
//! clock. All of it is off when the desktop's animations are, or the app's own setting is.

use std::cell::Cell;
use std::time::Duration;

use gtk::glib;
use gtk::prelude::*;
use gtk4 as gtk;

thread_local! {
    static ALLOWED: Cell<bool> = const { Cell::new(true) };
}

/// Settings › Appearance › Animations. Off, GTK's own switch goes off for this app, and the style
/// sheet's movements with it; on, the desktop's setting counts again.
pub fn allow(on: bool) {
    ALLOWED.set(on);
    if let Some(settings) = gtk::Settings::default() {
        if on {
            settings.reset_property("gtk-enable-animations");
        } else {
            settings.set_gtk_enable_animations(false);
        }
    }
}

pub fn enabled() -> bool {
    ALLOWED.get() && gtk::Settings::default().is_none_or(|settings| settings.is_gtk_enable_animations())
}

/// Live: the dot of an agent at work breathes, 1.8 s a breath. Ten steps a second instead of the frame
/// clock: an endless animation would redraw at every frame for as long as the agent works. It stops
/// when the dot is gone or the window is minimised.
pub fn live(dot: &impl IsA<gtk::Widget>) {
    let (weak, tick) = (dot.clone().upcast::<gtk::Widget>().downgrade(), Cell::new(0u32));
    glib::timeout_add_local(Duration::from_millis(100), move || {
        let Some(dot) = weak.upgrade().filter(|dot| tick.get() < 3 || dot.root().is_some()) else {
            return glib::ControlFlow::Break;
        };
        tick.set(tick.get() + 1);
        let shown = dot.is_mapped() && dot.native().and_then(|n| n.surface()).is_some_and(|s| s.is_mapped());
        if shown && enabled() {
            let turn = f64::from(tick.get() % 18) / 18.0 * std::f64::consts::TAU;
            dot.set_opacity(0.675 + 0.325 * turn.cos());
        } else if dot.opacity() < 1.0 {
            dot.set_opacity(1.0);
        }
        glib::ControlFlow::Continue
    });
}

/// Runs a short movement of a drawing: `step` gets how much of the way is still to go, from 1 to 0, and
/// says whether to go on. With animations off it is only told 0.
pub fn run(on: &impl IsA<gtk::Widget>, millis: i64, step: impl Fn(f64) -> bool + 'static) {
    if !enabled() {
        step(0.0);
        return;
    }
    let begun = Cell::new(None);
    on.add_tick_callback(move |_, clock| {
        let now = clock.frame_time();
        let start = begun.get().unwrap_or(now);
        begun.set(Some(start));
        let left = (1.0 - (now - start) as f64 / (millis * 1000) as f64).max(0.0).powi(3);
        if step(left) && left > 0.0 { glib::ControlFlow::Continue } else { glib::ControlFlow::Break }
    });
}
