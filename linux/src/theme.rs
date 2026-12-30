//! The one table of colors, in light and dark, and the stylesheet made from it: named colors in front
//! of `style.css`. A page never writes a color. The table, the accent, and the project theme are the
//! Windows app's (`Theme.cs`, and `SpaceTheme` in `Basics.cs`): change them together.

use gtk4::{gdk, gio, glib, prelude::*};
use tavlane_core::{Project, ThemeMode};

use crate::ui::Rgb;

/// Name, light, dark.
const TONES: [(&str, &str, &str); 19] = [
    ("window", "F6F6F4", "101010"),
    ("page", "FFFFFF", "181817"),
    ("raised", "FFFFFF", "212120"),
    ("sunk", "FAFAF9", "141413"),
    ("hover", "F1F1EF", "222221"),
    ("selected", "E8E8E5", "2B2B29"),
    ("line", "E9E9E6", "292927"),
    ("strong", "D6D6D2", "3B3B38"),
    ("text", "1B1B19", "EDEDEA"),
    ("text2", "585853", "B3B3AD"),
    ("text3", "6D6D67", "94948D"),
    ("late", "C2362F", "FF8A80"),
    ("doing", "B85A12", "F0A063"),
    ("today", "8A5B00", "E5BD62"),
    ("done", "2B7A4B", "74CC95"),
    ("review", "0C7480", "62C6D2"),
    ("blue", "2C5BDB", "8CABFF"),
    ("pink", "B2357C", "EE8DC0"),
    ("violet", "6B4FC0", "B7A3FA"),
];

/// A color of the table.
pub fn tone(name: &str, dark: bool) -> Rgb {
    let hex = TONES.iter().find(|(tone, _, _)| *tone == name).map(|(_, l, d)| if dark { *d } else { *l });
    hex.and_then(Rgb::hex).unwrap_or(Rgb::gray(0.5))
}

/// A label's color, by the name the store keeps.
pub fn label(token: &str, dark: bool) -> Rgb {
    match token {
        "blue" => tone("blue", dark),
        "teal" => tone("review", dark),
        "green" => tone("done", dark),
        "yellow" => tone("today", dark),
        "orange" => tone("doing", dark),
        "red" => tone("late", dark),
        "pink" => tone("pink", dark),
        "purple" | "indigo" => tone("violet", dark),
        other => Rgb::hex(other).unwrap_or(tone("text3", dark)),
    }
}

/// Where a project's theme shows, for all projects.
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub enum Tint {
    #[default]
    Window,
    Sidebar,
    Off,
}

impl Tint {
    pub const ALL: [(Tint, &'static str, &'static str); 3] = [
        (Tint::Window, "window", "Sidebar and window"),
        (Tint::Sidebar, "sidebar", "Sidebar"),
        (Tint::Off, "off", "Off"),
    ];
}

/// How well two colors read on each other, 1 to 21 (WCAG 2; small text needs 4.5).
pub fn contrast(a: Rgb, b: Rgb) -> f64 {
    let light = |c: Rgb| {
        let part = |v: f64| if v <= 0.03928 { v / 12.92 } else { ((v + 0.055) / 1.055).powf(2.4) };
        0.2126 * part(c.0) + 0.7152 * part(c.1) + 0.0722 * part(c.2)
    };
    let (a, b) = (light(a), light(b));
    (a.max(b) + 0.05) / (a.min(b) + 0.05)
}

/// `color` made lighter or darker until it reads at 4.5 to 1 on `ground`.
pub fn readable(mut color: Rgb, ground: Rgb, dark: bool) -> Rgb {
    let toward = Rgb::gray(if dark { 1.0 } else { 0.0 });
    for _ in 0..20 {
        if contrast(color, ground) >= 4.5 {
            break;
        }
        color = color.mix(toward, 0.08);
    }
    color
}

/// A project's theme as it is drawn behind the sidebar: three opaque colors, and the ink that reads on them.
pub struct Backdrop {
    pub stops: [Rgb; 3],
    pub dark: bool,
    /// Whether anything is drawn: without it the sidebar has the table's own colors.
    pub on: bool,
}

impl Backdrop {
    pub fn of(project: Option<&Project>, dark: bool, tint: Tint) -> Backdrop {
        let Some(project) = project.filter(|_| tint != Tint::Off) else {
            return Backdrop { stops: [tone("window", dark); 3], dark, on: false };
        };
        let side_dark = match project.theme_mode {
            ThemeMode::Light => false,
            ThemeMode::Dark => true,
            ThemeMode::Auto => dark,
        };
        let ground = match project.theme_mode {
            ThemeMode::Light => Rgb::hex("F6F6F6").unwrap_or(Rgb::gray(0.96)),
            ThemeMode::Dark => Rgb::hex("212121").unwrap_or(Rgb::gray(0.13)),
            ThemeMode::Auto => tone("window", dark),
        };
        let colors = match crate::ui::theme_colors(project).as_slice() {
            [a] => [*a; 3],
            [a, b] => [*a, a.mix(*b, 0.5), *b],
            [a, b, c, ..] => [*a, *b, *c],
            [] => [Rgb::gray(0.5); 3],
        };
        // Off means off: under 10 the gradient fades to nothing.
        let intensity = project.theme_intensity.clamp(0, 100) as f64 / 100.0;
        let strength =
            (0.25 + 0.55 * intensity) * if side_dark { 0.8 } else { 1.0 } * (intensity / 0.1).min(1.0) * 0.75;
        // Less of it where a color is so strong that full black or white would not read on it.
        let ink = Rgb::gray(if side_dark { 1.0 } else { 0.0 });
        let mut fit = 1.0;
        while fit > 0.0 && colors.iter().any(|c| contrast(ink, ground.mix(*c, strength * fit)) < 4.5) {
            fit -= 0.02;
        }
        Backdrop { stops: colors.map(|c| ground.mix(c, strength * f64::max(fit, 0.0))), dark: side_dark, on: true }
    }

    /// The opacity, `least` or more, at which the ink reads on every one of the colors.
    pub fn ink(&self, least: f64) -> f64 {
        let ink = Rgb::gray(if self.dark { 1.0 } else { 0.0 });
        let mut opacity = least;
        for ground in self.stops {
            while opacity < 1.0 && contrast(ground.mix(ink, opacity), ground) < 4.5 {
                opacity = f64::min(1.0, opacity + 0.01);
            }
        }
        opacity
    }
}

/// Named colors for this project and appearance, then the fixed rules. Every ground is opaque, so the
/// window paints a gradient and flat fills: nothing to blend per frame.
pub fn stylesheet(project: Option<&Project>, dark: bool, accent: Rgb, tint: Tint) -> String {
    let page = tone("page", dark);
    let accent = readable(accent, page, dark);
    let wash = page.mix(accent, if dark { 0.16 } else { 0.10 });
    let mut css: String =
        TONES.iter().map(|(name, _, _)| format!("@define-color {name} {};\n", tone(name, dark).css())).collect();
    css += &format!("@define-color accent {};\n@define-color wash {};\n", accent.css(), wash.css());

    let back = Backdrop::of(project, dark, tint);
    let ink = |least: f64| {
        let v = if back.dark { 255 } else { 0 };
        format!("rgba({v},{v},{v},{least:.2})")
    };
    let side: [(&str, String); 10] = if back.on {
        [
            ("sb_text", ink(back.ink(0.90))),
            ("sb_text2", ink(back.ink(0.68))),
            ("sb_text3", ink(back.ink(0.56))),
            ("sb_hover", ink(0.06)),
            ("sb_selected", ink(0.10)),
            ("sb_line", ink(0.10)),
            ("sb_edge", ink(0.20)),
            ("sb_card", format!("rgba(255,255,255,{})", if back.dark { 0.08 } else { 0.50 })),
            ("sb_accent", readable(accent, back.stops[1], back.dark).css()),
            ("sb_late", readable(tone("late", back.dark), back.stops[1], back.dark).css()),
        ]
    } else {
        let of = |name: &str| tone(name, dark).css();
        [
            ("sb_text", of("text")),
            ("sb_text2", of("text2")),
            ("sb_text3", of("text3")),
            ("sb_hover", of("hover")),
            ("sb_selected", of("selected")),
            ("sb_line", of("line")),
            ("sb_edge", of("strong")),
            ("sb_card", of("raised")),
            ("sb_accent", accent.css()),
            ("sb_late", of("late")),
        ]
    };
    for (name, value) in side {
        css += &format!("@define-color {name} {value};\n");
    }
    css += include_str!("style.css");

    // The theme, and its grain over it, behind the sidebar or the whole window. The page is solid on top.
    if back.on {
        let grain = project.map(|p| p.theme_grain.clamp(0, 100)).unwrap_or(0);
        let place = if tint == Tint::Sidebar { ".ob-side" } else { "window.ob-ob" };
        let gradient = format!("linear-gradient(135deg, {})", back.stops.map(Rgb::css).join(", "));
        css += &match grain_tile(back.dark, grain * 10) {
            Some(uri) => format!(
                "{place} {{ background-image: url(\"{uri}\"), {gradient}; background-repeat: repeat, no-repeat; \
                 background-size: 64px 64px, cover; }}\n"
            ),
            None => format!("{place} {{ background-image: {gradient}; }}\n"),
        };
    }
    css
}

/// The noise tile for a grain strength (in thousandths), written once to the cache folder; its URI.
/// White specks on dark, black on light, and always the same pattern.
fn grain_tile(dark: bool, permille: i64) -> Option<String> {
    if permille == 0 {
        return None;
    }
    let path =
        glib::user_cache_dir().join(format!("Tavlane/grain-{}-{permille}.png", if dark { "dark" } else { "light" }));
    if !path.exists() {
        const SIDE: usize = 128;
        let strength = permille as f64 / 1000.0 * if dark { 0.08 } else { 0.14 };
        let mut state: u64 = 0x9E37_79B9_7F4A_7C15;
        let mut pixels = Vec::with_capacity(SIDE * SIDE * 4);
        for _ in 0..SIDE * SIDE {
            state = state.wrapping_mul(6_364_136_223_846_793_005).wrapping_add(1_442_695_040_888_963_407);
            let noise = (state >> 56) as f64 / 255.0;
            let (shade, amount) = if dark { (255, noise) } else { (0, 1.0 - noise) };
            pixels.extend([shade, shade, shade, (amount * strength * 255.0) as u8]);
        }
        std::fs::create_dir_all(path.parent()?).ok()?;
        let bytes = glib::Bytes::from_owned(pixels);
        gdk::MemoryTexture::new(SIDE as i32, SIDE as i32, gdk::MemoryFormat::R8g8b8a8, &bytes, SIDE * 4)
            .save_to_png(&path)
            .ok()?;
    }
    Some(gio::File::for_path(path).uri().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn stylesheet_defines_every_color_the_rules_use() {
        let css = stylesheet(None, true, tone("blue", true), Tint::Window);
        for line in include_str!("style.css").lines() {
            for name in line.split('@').skip(1) {
                let name: String = name.chars().take_while(|c| c.is_ascii_alphanumeric() || *c == '_').collect();
                assert!(
                    name == "keyframes" || css.contains(&format!("@define-color {name} ")),
                    "{name} is used but never defined"
                );
            }
        }
    }

    #[test]
    fn text_reads_on_every_ground_in_light_and_dark() {
        for dark in [false, true] {
            for ground in ["page", "raised"] {
                for text in ["text", "text2", "text3", "late", "doing", "today", "done", "review", "blue"] {
                    let ratio = contrast(tone(text, dark), tone(ground, dark));
                    assert!(ratio >= 4.5, "{text} on {ground}, dark {dark}: {ratio:.2}");
                }
            }
            for color in ["#FFB900", "#E81123", "#101010", "#FFFFFF"] {
                let accent = readable(Rgb::hex(color).unwrap(), tone("page", dark), dark);
                assert!(contrast(accent, tone("page", dark)) >= 4.5, "{color}, dark {dark}");
            }
        }
    }

    #[test]
    fn a_theme_leaves_its_ink_readable_and_strength_zero_draws_nothing() {
        let mut project = Project {
            id: "p".into(),
            name: "P".into(),
            notes: String::new(),
            archived: false,
            sort_order: 0,
            created_at: 0,
            key: "P".into(),
            icon: String::new(),
            color: "blue".into(),
            theme_colors: vec!["#FFE100".into(), "#E5484D".into(), "#3E63DD".into()],
            theme_mode: ThemeMode::Auto,
            theme_intensity: 100,
            theme_grain: 0,
        };
        for mode in [ThemeMode::Auto, ThemeMode::Light, ThemeMode::Dark] {
            for dark in [false, true] {
                project.theme_mode = mode;
                let back = Backdrop::of(Some(&project), dark, Tint::Window);
                let ink = Rgb::gray(if back.dark { 1.0 } else { 0.0 });
                for ground in back.stops {
                    assert!(contrast(ground.mix(ink, back.ink(0.56)), ground) >= 4.5);
                }
            }
        }
        project.theme_mode = ThemeMode::Auto;
        project.theme_intensity = 0;
        assert!(Backdrop::of(Some(&project), true, Tint::Window).stops == [tone("window", true); 3]);
        assert!(!Backdrop::of(Some(&project), true, Tint::Off).on);
    }
}
