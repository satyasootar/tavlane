//! Adjust and the widths of a prototype, without a control: the knobs of its `tweaks.json`, their values,
//! and how a page lies on the stage. The rules are the Windows app's (`PrototypeTweaks` and `PrototypeFit`
//! in `Prototypes.cs`): change them together.

use serde_json::{Map, Value, json};

/// One knob: a value the user can move while the page runs.
#[derive(Clone, Debug, PartialEq)]
pub struct Knob {
    pub name: String,
    /// `number`, `color`, `switch`, or `choice`.
    pub kind: String,
    variable: String,
    pub min: f64,
    pub max: f64,
    pub step: f64,
    unit: String,
    on: String,
    off: String,
    /// The words of a choice; the colors a color offers.
    pub options: Vec<String>,
    /// Where the file starts it.
    start: Value,
}

/// A short value for a CSS variable: nothing that ends a declaration or opens a function or an address.
fn is_css(text: &str) -> bool {
    (1..=60).contains(&text.len()) && text.chars().all(|c| c.is_ascii_alphanumeric() || " .,#%-_/".contains(c))
}

fn is_variable(name: &str) -> bool {
    let rest = name.strip_prefix("--").unwrap_or("");
    (1..=62).contains(&rest.len()) && rest.chars().all(|c| c.is_ascii_alphanumeric() || matches!(c, '-' | '_'))
}

/// `#rgb` or `#rrggbb`.
pub fn is_color(word: &str) -> bool {
    word.strip_prefix('#').is_some_and(|hex| matches!(hex.len(), 3 | 6) && hex.chars().all(|c| c.is_ascii_hexdigit()))
}

/// `#abc` as `#aabbcc`.
pub fn six_digits(hex: &str) -> String {
    let digits = hex.trim_start_matches('#');
    if digits.len() != 3 {
        return hex.to_ascii_lowercase();
    }
    format!("#{}", digits.chars().flat_map(|c| [c, c]).collect::<String>().to_ascii_lowercase())
}

/// The knobs of a `tweaks.json`. One that doesn't read is left out, not an error.
pub fn read(text: &str) -> Vec<Knob> {
    let mut knobs: Vec<Knob> = Vec::new();
    let all: Value = serde_json::from_str(text).unwrap_or_default();
    for item in all.as_array().into_iter().flatten().take(24) {
        let word = |key: &str| item[key].as_str().unwrap_or("").trim().to_string();
        let css = |key: &str, other: &str| Some(word(key)).filter(|text| is_css(text)).unwrap_or(other.into());
        let (name, kind, variable) = (word("name"), word("kind"), word("var"));
        let known = matches!(kind.as_str(), "number" | "color" | "switch" | "choice");
        let fits = !name.is_empty() && name.chars().count() <= 40 && is_variable(&variable) && known;
        if !fits || knobs.iter().any(|knob| knob.name.to_lowercase() == name.to_lowercase()) {
            continue;
        }
        let options = item["options"].as_array().into_iter().flatten().filter_map(Value::as_str);
        let options: Vec<String> = options.filter(|text| is_css(text)).take(12).map(str::to_string).collect();
        let (min, max) = (item["min"].as_f64().unwrap_or(0.0), item["max"].as_f64().unwrap_or(1.0));
        if (kind == "number" && min >= max) || (kind == "choice" && options.is_empty()) {
            continue;
        }
        let unit = Some(word("unit"))
            .filter(|unit| unit.len() <= 8 && unit.chars().all(|c| c.is_ascii_alphabetic() || c == '%'));
        knobs.push(Knob {
            name,
            kind,
            variable,
            min,
            max,
            step: item["step"].as_f64().filter(|step| *step > 0.0).unwrap_or(1.0),
            unit: unit.unwrap_or_default(),
            on: css("on", "1"),
            off: css("off", "0"),
            options,
            start: item["value"].clone(),
        });
    }
    knobs
}

impl Knob {
    /// The value when the knob allows it: a number is brought between its ends, on a step.
    fn allowed(&self, value: &Value) -> Option<Value> {
        match self.kind.as_str() {
            "number" => {
                let steps = ((value.as_f64()? - self.min) / self.step).round();
                let number = ((self.min + steps * self.step) * 1e6).round() / 1e6;
                Some(json!(number.clamp(self.min, self.max)))
            }
            "switch" => value.as_bool().map(Value::from),
            "choice" => value.as_str().filter(|word| self.options.iter().any(|o| o == word)).map(Value::from),
            _ => value.as_str().filter(|word| is_color(word)).map(|word| json!(word.to_ascii_lowercase())),
        }
    }

    /// What it is at: what the user left it at, else where the file starts it, else the kind's own start.
    pub fn value(&self, saved: &Map<String, Value>) -> Value {
        let saved = saved.get(&self.name).and_then(|value| self.allowed(value));
        saved.or_else(|| self.allowed(&self.start)).unwrap_or_else(|| match self.kind.as_str() {
            "number" => json!(self.min),
            "switch" => json!(false),
            "choice" => json!(self.options[0]),
            _ => json!("#000000"),
        })
    }

    fn css(&self, value: &Value) -> String {
        match self.allowed(value) {
            Some(Value::Bool(on)) => if on { &self.on } else { &self.off }.clone(),
            Some(Value::String(word)) => word,
            Some(number) => format!("{}{}", (number.as_f64().unwrap_or(0.0) * 1e4).round() / 1e4, self.unit),
            None => String::new(),
        }
    }

    /// A value for people: "44 px", where the page gets `44px`.
    pub fn says(&self, value: &Value) -> String {
        let css = self.css(value);
        match css.strip_suffix(&self.unit) {
            Some(number) if self.kind == "number" && self.unit.starts_with(|c: char| c.is_alphabetic()) => {
                format!("{number} {}", self.unit)
            }
            _ => css,
        }
    }

    /// The colors to offer: the file's own, where it starts, and the one it is at.
    pub fn colors(&self, now: &str) -> Vec<String> {
        let mut colors: Vec<String> = Vec::new();
        for color in self.options.iter().map(String::as_str).chain(self.start.as_str()).filter(|c| is_color(c)) {
            let color = six_digits(color);
            if colors.len() < 8 && !colors.contains(&color) {
                colors.push(color);
            }
        }
        if !colors.iter().any(|color| color == now) {
            colors.push(now.to_string());
        }
        colors
    }
}

/// Every knob's CSS variable and its text, for the page.
pub fn variables(knobs: &[Knob], saved: &Map<String, Value>) -> Map<String, Value> {
    knobs.iter().map(|knob| (knob.variable.clone(), json!(knob.css(&knob.value(saved))))).collect()
}

/// The widths a page is shown at: its name, its icon, and the pixels; the first fills the stage.
pub const WIDTHS: [(&str, &str, Option<f64>); 3] =
    [("Desktop", "desktop", None), ("Tablet", "tablet", Some(768.0)), ("Phone", "phone", Some(375.0))];

/// How a page lies on the stage: laid out at its real width, and drawn smaller when there is less room.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Fit {
    pub width: f64,
    pub scale: f64,
}

impl Fit {
    /// A desktop page is never laid out narrower than this, or a small window would show the tablet's layout.
    const DESKTOP: f64 = 1280.0;

    pub fn of(width: usize, room: f64) -> Fit {
        let page = WIDTHS[width].2.unwrap_or(room.max(Fit::DESKTOP));
        Fit { width: page, scale: (room / page).min(1.0) }
    }

    /// "768 px", or "1280 px at 66%" when it is drawn smaller.
    pub fn says(&self) -> String {
        let at = if self.scale < 1.0 { format!(" at {}%", (self.scale * 100.0).round()) } else { String::new() };
        format!("{} px{at}", self.width.round())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn saved(values: Value) -> Map<String, Value> {
        values.as_object().cloned().unwrap_or_default()
    }

    #[test]
    fn a_page_is_laid_out_at_its_real_width() {
        assert_eq!(Fit::of(0, 1500.0), Fit { width: 1500.0, scale: 1.0 });
        assert_eq!(Fit::of(0, 845.0).says(), "1280 px at 66%");
        assert_eq!(Fit::of(1, 900.0).says(), "768 px");
        assert_eq!(Fit::of(2, 300.0).says(), "375 px at 80%");
    }

    #[test]
    fn knobs_are_read_and_bad_ones_left_out() {
        let knobs = read(
            r##"[{"name":"Spacing","kind":"number","var":"--space","min":4,"max":32,"step":2,"unit":"px","value":12},
                {"name":"spacing","kind":"number","var":"--b"},
                {"name":"Accent","kind":"color","var":"--accent","options":["#f00","red;}","#00FF00"],"value":"#F00"},
                {"name":"Shadow","kind":"switch","var":"--shadow","on":"0 2px 8px #0003","off":"none"},
                {"name":"Look","kind":"choice","var":"--look","options":["calm","loud"]},
                {"name":"None","kind":"choice","var":"--none"},
                {"name":"Turned","kind":"number","var":"--t","min":5,"max":1},
                {"name":"Bad","kind":"number","var":"color"},
                {"name":"Odd","kind":"script","var":"--x"}, 3]"##,
        );
        let names: Vec<&str> = knobs.iter().map(|knob| knob.name.as_str()).collect();
        assert_eq!(names, ["Spacing", "Accent", "Shadow", "Look"]);
        assert_eq!(knobs[1].options, ["#f00", "#00FF00"]);
        assert_eq!(knobs[1].colors("#0000ff"), ["#ff0000", "#00ff00", "#0000ff"]);
        assert_eq!((read("{}"), read("no")), (vec![], vec![]));
        let start = variables(&knobs, &Map::new());
        assert_eq!(
            Value::Object(start),
            json!({ "--space": "12px", "--accent": "#f00", "--shadow": "none", "--look": "calm" })
        );
        let moved = saved(json!({ "Spacing": 14.9, "Accent": "url(x)", "Shadow": true, "Look": "LOUD" }));
        let moved = variables(&knobs, &moved);
        assert_eq!((&moved["--space"], &moved["--accent"]), (&json!("14px"), &json!("#f00")));
        assert_eq!((&moved["--shadow"], &moved["--look"]), (&json!("0 2px 8px #0003"), &json!("calm")));
        assert_eq!(knobs[0].value(&saved(json!({ "Spacing": 900 }))), json!(32.0));
        assert_eq!(knobs[0].says(&json!(20)), "20 px");
    }

    #[test]
    fn steps_have_no_long_tail() {
        let knob = &read(r#"[{"name":"A","kind":"number","var":"--a","min":0,"max":1,"step":0.1,"unit":"rem"}]"#)[0];
        assert_eq!(knob.css(&json!(0.30000000000000004)), "0.3rem");
    }
}
