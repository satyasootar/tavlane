//! Descriptions are Markdown, shown formatted as they are typed: the line with the caret shows its
//! marks, the other lines (all of them once focus leaves) hide them. Headings, lists, checklists with
//! boxes to tick, quotes, fenced and inline code, rules, bold, italic, strikethrough, links that open,
//! and pictures (a line that is only `![](name)`). What is in the field is the text itself.

use std::cell::Cell;
use std::collections::HashMap;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::subclass::prelude::ObjectSubclassIsExt;
use gtk::{gdk, gio, glib, pango};
use gtk4 as gtk;

use crate::{A, syntax, ui};

/// The tallest a picture is drawn in a text.
const PICTURE: i32 = 320;

/// What is drawn over a line in place of its marks.
#[derive(Clone, Debug, PartialEq)]
pub enum Mark {
    Bullet,
    Box(bool),
    Rule,
    Picture(String),
}

mod notes {
    use std::cell::{Cell, RefCell};
    use std::collections::HashMap;

    use gtk::prelude::*;
    use gtk::subclass::prelude::*;
    use gtk::{gdk, glib, graphene, gsk};
    use gtk4 as gtk;

    use super::Mark;
    use crate::ui;

    #[derive(Default)]
    pub struct Notes {
        /// Line, character, and what is drawn there.
        pub marks: RefCell<Vec<(i32, i32, Mark)>>,
        pub pictures: RefCell<HashMap<String, gdk::Texture>>,
        /// How tall the text asked to be the last time it was laid out.
        pub tall: Cell<i32>,
    }

    #[glib::object_subclass]
    impl ObjectSubclass for Notes {
        const NAME: &'static str = "ObNotes";
        type Type = super::Notes;
        type ParentType = gtk::TextView;
    }

    impl ObjectImpl for Notes {}
    impl WidgetImpl for Notes {
        /// The text learns its lines, and so its height, only here, where GTK drops a wish for more room:
        /// it is asked for again right after.
        fn size_allocate(&self, width: i32, height: i32, baseline: i32) {
            self.parent_size_allocate(width, height, baseline);
            let tall = self.parent_measure(gtk::Orientation::Vertical, width).1;
            if self.tall.replace(tall) != tall {
                let view = self.obj().downgrade();
                glib::idle_add_local_once(move || view.upgrade().iter().for_each(|view| view.queue_resize()));
            }
        }
    }
    impl TextViewImpl for Notes {
        fn snapshot_layer(&self, layer: gtk::TextViewLayer, to: gtk::Snapshot) {
            if layer != gtk::TextViewLayer::AboveText {
                return;
            }
            let view = self.obj();
            let seen = view.visible_rect();
            for (line, column, mark) in self.marks.borrow().iter() {
                let Some(iter) = view.buffer().iter_at_line_offset(*line, *column) else { continue };
                let at = view.iter_location(&iter);
                let (x, y, h) = (at.x() as f32, at.y() as f32, at.height() as f32);
                if at.y() > seen.y() + seen.height() || at.y() + at.height() + super::PICTURE < seen.y() {
                    continue;
                }
                match mark {
                    Mark::Bullet => {
                        let dot = graphene::Rect::new(x + 1.0, y + h / 2.0 - 2.0, 5.0, 5.0);
                        to.push_rounded_clip(&gsk::RoundedRect::from_rect(dot, 2.5));
                        to.append_color(&ui::color("text3").rgba(), &dot);
                        to.pop();
                    }
                    Mark::Rule => {
                        let wide = (seen.width() as f32 - 8.0).max(0.0);
                        to.append_color(&ui::color("line").rgba(), &graphene::Rect::new(x, y + h / 2.0, wide, 1.0));
                    }
                    Mark::Box(on) => {
                        let around = graphene::Rect::new(x, y + h / 2.0 - 7.5, 15.0, 15.0);
                        let shape = gsk::RoundedRect::from_rect(around, 4.0);
                        let (ink, page) = (ui::color(if *on { "accent" } else { "strong" }), ui::color("page"));
                        to.push_rounded_clip(&shape);
                        to.append_color(&if *on { ink } else { ui::color("raised") }.rgba(), &around);
                        to.pop();
                        to.append_border(&shape, &[1.0; 4], &[ink.rgba(); 4]);
                        if *on {
                            let cr = to.append_cairo(&around);
                            let (x, y) = (f64::from(around.x()), f64::from(around.y()));
                            ui::draw_at(&cr, &ui::Glyph::Icon("check"), x + 1.0, y + 1.0, 13.0, page);
                        }
                    }
                    Mark::Picture(name) => {
                        if let Some(texture) = self.pictures.borrow().get(name) {
                            let (w, h) = super::size(texture, view.width() - 16);
                            let under = y + at.height() as f32 + 4.0;
                            to.append_texture(texture, &graphene::Rect::new(x, under, w as f32, h as f32));
                        }
                    }
                }
            }
        }
    }
}

glib::wrapper! {
    /// A text field for Markdown.
    pub struct Notes(ObjectSubclass<notes::Notes>)
        @extends gtk::TextView, gtk::Widget,
        @implements gtk::Accessible, gtk::Buildable, gtk::ConstraintTarget, gtk::Scrollable;
}

/// How large a picture is drawn: never larger than it is.
fn size(texture: &gdk::Texture, room: i32) -> (i32, i32) {
    let (w, h) = (f64::from(texture.width().max(1)), f64::from(texture.height().max(1)));
    let scale = (f64::from(room.max(40)) / w).min(f64::from(PICTURE) / h).min(1.0);
    ((w * scale) as i32, (h * scale) as i32)
}

/// The name in a line that is only a picture, `![](name)`.
pub fn picture(line: &str) -> Option<&str> {
    let name = line.trim().strip_prefix("![](")?.strip_suffix(')')?;
    let (stem, end) = name.split_once('.')?;
    let ours =
        stem.len() == 32 && stem.chars().all(|c| c.is_ascii_hexdigit()) && end.chars().all(char::is_alphanumeric);
    ours.then_some(name)
}

/// A line without its marks.
pub fn plain(line: &str) -> String {
    let chars: Vec<char> = line.chars().collect();
    let spans = line_spans(&chars, &mut None);
    let hidden = |at: usize| spans.iter().any(|(from, to, tag)| *tag == "hide" && (*from..*to).contains(&at));
    chars.iter().enumerate().filter(|(at, _)| !hidden(*at)).map(|(_, c)| *c).collect()
}

/// How many boxes a text has, and how many are ticked.
pub fn boxes(text: &str) -> (usize, usize) {
    let is = |line: &str, marks: &[&str]| {
        let line = line.trim_start();
        let rest = line.strip_prefix("- ").or(line.strip_prefix("* ")).or(line.strip_prefix("+ "));
        rest.is_some_and(|rest| marks.iter().any(|mark| rest.starts_with(mark)))
    };
    let ticked = text.lines().filter(|line| is(line, &["[x] ", "[X] "])).count();
    (ticked, ticked + text.lines().filter(|line| is(line, &["[ ] "])).count())
}

/// What Return does at the end of a line of a list: the start of the next one, or `None` in a line that
/// is no list. An empty point ends the list, which is the empty text.
fn next_line(line: &str) -> Option<String> {
    let chars: Vec<char> = line.chars().collect();
    let prefix = list_prefix(&chars)?;
    if chars[prefix..].iter().all(|c| *c == ' ') {
        return Some(String::new());
    }
    let start: String = chars[..prefix].iter().collect();
    let digits: String = start.trim_start().chars().take_while(char::is_ascii_digit).collect();
    let start = match digits.parse::<u64>() {
        Ok(number) => start.replacen(&digits, &(number + 1).to_string(), 1),
        Err(_) => start,
    };
    Some(start.replace("[x]", "[ ]").replace("[X]", "[ ]"))
}

/// The web address under a character of a line: a link's, or one written out.
fn address(line: &[char], at: usize) -> Option<String> {
    let text = |from: usize, to: usize| line[from..to].iter().collect::<String>();
    let mut open = None;
    for i in 0..line.len() {
        match line[i] {
            '[' => open = Some(i),
            ']' if line.get(i + 1) == Some(&'(') => {
                let end = (i + 2..line.len()).find(|j| line[*j] == ')')?;
                if open.is_some_and(|open| (open..=end).contains(&at)) {
                    return Some(text(i + 2, end));
                }
            }
            _ => {}
        }
    }
    let end = |c: &char| c.is_whitespace() || matches!(c, '<' | '>' | ')' | '"');
    let from = line[..at.min(line.len())].iter().rposition(end).map_or(0, |i| i + 1);
    let to = line[from..].iter().position(end).map_or(line.len(), |i| from + i);
    Some(text(from, to).trim_end_matches(['.', ',']).to_string())
}

/// A styled run of one line: first character, one past the last, and the tag's name.
type Span = (usize, usize, &'static str);

/// The spans of one line. `fence` carries the language of a ``` block from line to line.
// shortcut: marks don't nest (bold inside italic stays plain); a real parser if notes need it.
fn line_spans(line: &[char], fence: &mut Option<String>) -> Vec<Span> {
    let n = line.len();
    let indent = line.iter().take_while(|c| **c == ' ').count();
    let rest = &line[indent..];
    let starts = |text: &str| rest.len() >= text.len() && rest.iter().zip(text.chars()).all(|(a, b)| *a == b);
    if starts("```") {
        *fence = match fence {
            Some(_) => None,
            None => Some(rest[3..].iter().collect::<String>().trim().to_lowercase()),
        };
        return vec![(0, n, "code"), (0, n, "dim")];
    }
    if let Some(language) = fence {
        let mut spans = vec![(0, n, "code")];
        spans.extend(syntax::colors(line, language));
        return spans;
    }
    let mut spans = Vec::new();
    let mut from = 0;
    let hashes = line.iter().take_while(|c| **c == '#').count();
    if (1..=6).contains(&hashes) && line.get(hashes) == Some(&' ') {
        spans.push((0, hashes + 1, "hide"));
        spans.push((hashes + 1, n, ["h1", "h2", "h3", "h4", "h5", "h6"][hashes - 1]));
        from = hashes + 1;
    } else if starts("> ") {
        spans.push((indent, indent + 2, "hide"));
        spans.push((indent + 2, n, "quote"));
        from = indent + 2;
    } else if rest.len() >= 3 && rest.iter().all(|c| *c == '-') {
        return vec![(0, n, "dim")];
    } else if starts("- ") || starts("* ") || starts("+ ") {
        spans.push((indent, indent + 1, "dim"));
        from = indent + 2;
        let done = starts("- [x] ") || starts("- [X] ");
        if done || starts("- [ ] ") {
            from = indent + 6;
        }
        if done {
            spans.push((from, n, "strike"));
            spans.push((from, n, "dim"));
        }
    }
    inline(line, from, &mut spans);
    spans
}

/// How many characters of a list line come before its text (indent, bullet or number, checkbox), so
/// wrapped lines can hang under the text. `None` for other lines.
fn list_prefix(line: &[char]) -> Option<usize> {
    let indent = line.iter().take_while(|c| **c == ' ').count();
    let rest = &line[indent..];
    let digits = rest.iter().take_while(|c| c.is_ascii_digit()).count();
    let marker = match rest {
        ['-' | '*' | '+', ' ', ..] => 2,
        _ if digits > 0 && rest.get(digits) == Some(&'.') && rest.get(digits + 1) == Some(&' ') => digits + 2,
        _ => return None,
    };
    let boxed = matches!(rest.get(marker..marker + 4), Some(['[', ' ' | 'x' | 'X', ']', ' ']));
    Some(indent + marker + if boxed { 4 } else { 0 })
}

/// A tag that hangs wrapped lines `width` pixels in, made once per width (a negative indent
/// alone hangs in GTK; a left margin would push the first line in too).
fn hanging_tag(buffer: &gtk::TextBuffer, width: i32) -> String {
    let name = format!("hang-{width}");
    if buffer.tag_table().lookup(&name).is_none() {
        buffer.tag_table().add(&gtk::TextTag::builder().name(&name).indent(-width).build());
    }
    name
}

/// A run between two marks `width` wide; returns where to read on.
fn wrap(spans: &mut Vec<Span>, open: usize, close: usize, width: usize, tag: &'static str) -> usize {
    spans.push((open, open + width, "hide"));
    spans.push((open + width, close, tag));
    spans.push((close, close + width, "hide"));
    close + width
}

/// Code, bold, strikethrough, italic, and links inside a line.
fn inline(line: &[char], from: usize, spans: &mut Vec<Span>) {
    let n = line.len();
    let find = |start: usize, mark: &[char]| {
        (start..n.saturating_sub(mark.len() - 1)).find(|at| line[*at..*at + mark.len()] == *mark)
    };
    let mut i = from;
    while i < n {
        let c = line[i];
        let doubled = line.get(i + 1) == Some(&c);
        let word_before = i > 0 && line[i - 1].is_alphanumeric();
        let next = match c {
            '`' => find(i + 1, &['`']).map(|j| wrap(spans, i, j, 1, "code")),
            '*' | '~' if doubled => find(i + 2, &[c, c])
                .filter(|j| *j > i + 2)
                .map(|j| wrap(spans, i, j, 2, if c == '*' { "bold" } else { "strike" })),
            // An underscore inside a word (snake_case) is not emphasis.
            '*' | '_' if line.get(i + 1).is_some_and(|c| *c != ' ') && !(c == '_' && word_before) => {
                find(i + 1, &[c]).filter(|j| *j > i + 1).map(|j| wrap(spans, i, j, 1, "italic"))
            }
            '[' => find(i + 1, &[']', '(']).and_then(|j| {
                find(j + 2, &[')']).map(|k| {
                    spans.push((i, i + 1, "hide"));
                    spans.push((i + 1, j, "link"));
                    spans.push((j, k + 1, "hide"));
                    k + 1
                })
            }),
            _ => None,
        };
        i = next.unwrap_or(i + 1);
    }
}

/// What is drawn on a line in place of its marks, and at which character.
fn marks(line: &[char]) -> Vec<(usize, usize, Mark)> {
    let text: String = line.iter().collect();
    if let Some(name) = picture(&text) {
        return vec![(0, line.len(), Mark::Picture(name.to_string()))];
    }
    let indent = line.iter().take_while(|c| **c == ' ').count();
    let rest = &line[indent..];
    if rest.len() >= 3 && rest.iter().all(|c| *c == '-') {
        return vec![(0, line.len(), Mark::Rule)];
    }
    match (rest, rest.get(2..6)) {
        (['-' | '*' | '+', ' ', ..], Some(['[', state @ (' ' | 'x' | 'X'), ']', ' '])) => {
            vec![(indent, indent + 5, Mark::Box(*state != ' '))]
        }
        (['-' | '*' | '+', ' ', ..], _) => vec![(indent, indent + 1, Mark::Bullet)],
        _ => Vec::new(),
    }
}

fn line_text(view: &Notes, line: i32) -> Vec<char> {
    let buffer = view.buffer();
    let Some(start) = buffer.iter_at_line(line) else { return Vec::new() };
    let mut end = start;
    if !end.ends_line() {
        end.forward_to_line_end();
    }
    buffer.text(&start, &end, true).chars().collect()
}

fn restyle(view: &Notes, focused: bool) {
    let buffer = view.buffer();
    let (start, end) = buffer.bounds();
    buffer.remove_all_tags(&start, &end);
    let caret = focused.then(|| buffer.iter_at_mark(&buffer.get_insert()).line());
    let mut fence = None;
    let mut drawn = Vec::new();
    let put = |line: i32, from: usize, to: usize, tag: &str| {
        let place = |at: usize| buffer.iter_at_line_offset(line, at as i32);
        if let (Some(from), Some(to)) = (place(from), place(to)) {
            buffer.apply_tag_by_name(tag, &from, &to);
        }
    };
    for (number, line) in buffer.text(&start, &end, true).split('\n').enumerate() {
        let (number, chars) = (number as i32, line.chars().collect::<Vec<char>>());
        let code = fence.is_some() || line.trim_start().starts_with("```");
        if !code && let Some(prefix) = list_prefix(&chars) {
            let text: String = chars[..prefix].iter().collect();
            let layout = view.create_pango_layout(Some(&text));
            put(number, 0, chars.len(), &hanging_tag(&buffer, layout.pixel_size().0));
        }
        for (from, to, tag) in line_spans(&chars, &mut fence) {
            if from < to && !(tag == "hide" && caret == Some(number)) {
                put(number, from, to, tag);
            }
        }
        if code {
            continue;
        }
        for (from, to, mark) in marks(&chars) {
            if let Mark::Picture(name) = &mark {
                // A picture stands under its line, which is as tall as that makes it.
                let high = view.imp().pictures.borrow().get(name).map(|texture| size(texture, view.width() - 16).1);
                let Some(high) = high else { continue };
                put(number, from, to, &below_tag(&buffer, high + 8));
                if caret != Some(number) {
                    put(number, from, to, "small");
                }
            }
            if caret != Some(number) {
                put(number, from, to, "clear");
            }
            if caret != Some(number) || matches!(mark, Mark::Picture(_)) {
                drawn.push((number, from as i32, mark));
            }
        }
    }
    view.imp().marks.replace(drawn);
    view.queue_draw();
}

fn below_tag(buffer: &gtk::TextBuffer, high: i32) -> String {
    let name = format!("below-{high}");
    if buffer.tag_table().lookup(&name).is_none() {
        buffer.tag_table().add(&gtk::TextTag::builder().name(&name).pixels_below_lines(high).build());
    }
    name
}

/// Puts `mark` on both sides of the selection, or takes it off when it is already there.
fn toggle_mark(buffer: &gtk::TextBuffer, mark: &str) {
    let Some((start, end)) = buffer.selection_bounds() else { return };
    let text = buffer.text(&start, &end, true).to_string();
    let inner = text.strip_prefix(mark).and_then(|t| t.strip_suffix(mark));
    replace(buffer, start, end, &inner.map(str::to_string).unwrap_or_else(|| format!("{mark}{text}{mark}")));
}

/// Puts a text in place of another one, as one step to undo, and leaves it selected.
fn replace(buffer: &gtk::TextBuffer, mut start: gtk::TextIter, mut end: gtk::TextIter, text: &str) {
    let from = start.offset();
    buffer.begin_user_action();
    buffer.delete(&mut start, &mut end);
    buffer.insert(&mut start, text);
    buffer.end_user_action();
    buffer.select_range(&buffer.iter_at_offset(from), &buffer.iter_at_offset(from + text.chars().count() as i32));
}

/// Begins every chosen line with `mark`, or takes it off when all of them have it.
fn toggle_lines(buffer: &gtk::TextBuffer, mark: &str) {
    let Some((mut start, mut end)) = buffer.selection_bounds() else { return };
    start.set_line_offset(0);
    if !end.ends_line() {
        end.forward_to_line_end();
    }
    let text = buffer.text(&start, &end, true).to_string();
    let bare = |line: &str| {
        let chars: Vec<char> = line.chars().collect();
        chars[list_prefix(&chars).unwrap_or(0)..].iter().collect::<String>()
    };
    let on = text.lines().filter(|line| !line.is_empty()).all(|line| line.starts_with(mark));
    let lines = text.lines().map(|line| match line {
        "" => String::new(),
        line if on => bare(line),
        line => format!("{mark}{}", bare(line)),
    });
    let text = lines.collect::<Vec<_>>().join("\n");
    replace(buffer, start, end, &text);
}

/// The small bar beside a selected text. It never takes the keyboard.
fn selection_bar(app: &A, view: &Notes) {
    let pop = gtk::Popover::new();
    crate::zoom::popover(&pop);
    pop.add_css_class("ob-pop");
    pop.set_autohide(false);
    pop.set_can_focus(false);
    pop.set_has_arrow(false);
    pop.set_position(gtk::PositionType::Top);
    let row = ui::hbox(2);
    let act = |text: &str, tip: &str, run: Box<dyn Fn(&gtk::TextBuffer)>| {
        let buffer = view.buffer();
        let label = gtk::Label::new(None);
        label.set_markup(text);
        let button = ui::button(&label, "bare", tip, move || run(&buffer));
        button.set_focusable(false);
        button.set_focus_on_click(false);
        row.append(&button);
    };
    act("<b>B</b>", "Bold (Ctrl B)", Box::new(|buffer| toggle_mark(buffer, "**")));
    act("<i>I</i>", "Italic (Ctrl I)", Box::new(|buffer| toggle_mark(buffer, "*")));
    act("<tt>`c`</tt>", "Code", Box::new(|buffer| toggle_mark(buffer, "`")));
    act("Link", "Link", Box::new(link));
    act("List", "List", Box::new(|buffer| toggle_lines(buffer, "- ")));
    act("Checklist", "Checklist", Box::new(|buffer| toggle_lines(buffer, "- [ ] ")));
    pop.set_child(Some(&row));

    let (win, weak, shown) = (app.win.downgrade(), view.downgrade(), pop.clone());
    let turn = Rc::new(Cell::new(0u32));
    let show = move || {
        let (Some(view), Some(content)) = (weak.upgrade(), win.upgrade().and_then(|win| win.child())) else { return };
        let bounds = view.buffer().selection_bounds().filter(|_| view.has_focus() && view.is_mapped());
        let Some((start, _)) = bounds else { return shown.popdown() };
        let at = view.iter_location(&start);
        let (x, y) = view.buffer_to_window_coords(gtk::TextWindowType::Widget, at.x(), at.y());
        let Some(from) = view.compute_point(&content, &gtk::graphene::Point::new(x as f32, y as f32)) else { return };
        if shown.parent().is_none() {
            shown.set_parent(&content);
        }
        shown.set_pointing_to(Some(&gdk::Rectangle::new(from.x() as i32 + 40, from.y() as i32 - 2, 1, 1)));
        shown.popup();
    };
    // After a rest: a selection that is being made doesn't move the bar about.
    let later = move || {
        let mine = turn.get() + 1;
        turn.set(mine);
        let (turn, show) = (turn.clone(), show.clone());
        glib::timeout_add_local_once(std::time::Duration::from_millis(250), move || {
            if turn.get() == mine {
                show();
            }
        });
    };
    let again = later.clone();
    view.buffer().connect_has_selection_notify(move |_| again());
    view.buffer().connect_cursor_position_notify({
        let later = later.clone();
        move |buffer| {
            if buffer.has_selection() {
                later();
            }
        }
    });
    view.connect_has_focus_notify(move |_| later());
    let bar = pop.clone();
    view.connect_unmap(move |_| bar.popdown());
    view.connect_destroy(move |_| {
        if pop.parent().is_some() {
            pop.unparent();
        }
    });
}

/// Makes the selection a link, with the caret where its address goes.
fn link(buffer: &gtk::TextBuffer) {
    let Some((start, end)) = buffer.selection_bounds() else { return };
    let text = buffer.text(&start, &end, true).to_string();
    let from = start.offset();
    if text.starts_with("http") {
        replace(buffer, start, end, &format!("[]({text})"));
        return buffer.place_cursor(&buffer.iter_at_offset(from + 1));
    }
    replace(buffer, start, end, &format!("[{text}]()"));
    buffer.place_cursor(&buffer.iter_at_offset(from + text.chars().count() as i32 + 3));
}

/// Where a press at a place of the field landed: its line and character, when it is on the text.
fn pressed(view: &Notes, x: f64, y: f64) -> Option<(i32, usize, bool)> {
    let (x, y) = view.window_to_buffer_coords(gtk::TextWindowType::Widget, x as i32, y as i32);
    let (top, _) = view.line_at_y(y);
    let on = view.iter_at_location(x, y);
    let at = on.unwrap_or(top);
    Some((at.line(), at.line_offset() as usize, on.is_some()))
}

/// Opens a web or mail address with the program the user has for it. Nothing else opens.
pub fn open_address(app: &A, address: &str) -> bool {
    let known = ["https://", "http://", "mailto:"].iter().any(|start| address.starts_with(start));
    if known {
        gtk::UriLauncher::new(address).launch(Some(&app.win), gio::Cancellable::NONE, |_| {});
    }
    known
}

/// A Markdown field: empty, without an edge, and as tall as its text.
/// The colors of code, by the names `syntax.rs` gives: the Windows app's (`CodeColors` in `Markdown.cs`).
pub fn code_tags(app: &A, buffer: &gtk::TextBuffer) {
    let dark = app.dark();
    for (name, light, night) in [
        ("c-number", "7B5BA8", "C0AEDA"),
        ("c-word", "CE007F", "F498D0"),
        ("c-type", "00767E", "37C7D0"),
        ("c-tag", "006CC0", "80BCEA"),
        ("c-name", "B54909", "FAA06A"),
        ("c-string", "D51020", "F69DA4"),
        ("dim", "", ""),
    ] {
        let color = ui::Rgb::hex(if dark { night } else { light }).unwrap_or(ui::color("text3"));
        buffer.tag_table().add(&gtk::TextTag::builder().name(name).foreground_rgba(&color.rgba()).build());
    }
}

pub fn field(app: &A) -> Notes {
    let view: Notes = glib::Object::new();
    view.set_wrap_mode(gtk::WrapMode::WordChar);
    view.add_css_class("ob-notes");
    view.add_css_class("ob-plain");
    let buffer = view.buffer();
    let tag = |name: &str| gtk::TextTag::builder().name(name);
    let px = |size: f64| (size * f64::from(pango::SCALE)) as i32;
    let ink = |name: &str| ui::color(name).rgba();
    let heading = |name: &str, size: f64| tag(name).size(px(size * 0.75)).weight(600).pixels_above_lines(6);
    let shade = ui::Rgb::hex(if app.dark() { "2B2B29" } else { "EEEEEE" }).unwrap_or(ui::color("sunk"));
    let tags = [
        heading("h1", 20.0),
        heading("h2", 17.0),
        heading("h3", 15.0),
        heading("h4", 14.0),
        heading("h5", 13.0),
        heading("h6", 13.0).foreground_rgba(&ink("text2")),
        tag("bold").weight(600),
        tag("italic").style(pango::Style::Italic),
        tag("strike").strikethrough(true),
        tag("code").family("monospace").size(px(9.0)).background_rgba(&shade.rgba()),
        tag("quote").style(pango::Style::Italic).left_margin(14).foreground_rgba(&ink("text2")),
        tag("link").underline(pango::Underline::Single).foreground_rgba(&app.accent().rgba()),
        tag("small").size(px(1.0)),
        // Not quite 0, which Pango takes for no color at all.
        tag("clear").foreground_rgba(&gdk::RGBA::new(0.0, 0.0, 0.0, 0.0001)),
        tag("hide").invisible(true),
    ];
    for tag in tags {
        buffer.tag_table().add(&tag.build());
    }
    code_tags(app, &buffer);

    let target = view.downgrade();
    let again = move || {
        if let Some(view) = target.upgrade() {
            restyle(&view, view.has_focus());
        }
    };
    let run = again.clone();
    buffer.connect_changed(move |_| run());
    // Moving the caret matters only when it changes line: that line shows its marks.
    let (run, line) = (again.clone(), Cell::new(-1));
    buffer.connect_cursor_position_notify(move |buffer| {
        let now = buffer.iter_at_mark(&buffer.get_insert()).line();
        if line.replace(now) != now {
            run();
        }
    });
    let run = again.clone();
    view.connect_has_focus_notify(move |_| run());

    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let target = view.downgrade();
    keys.connect_key_pressed(move |_, key, _, mods| {
        let Some(view) = target.upgrade() else { return glib::Propagation::Proceed };
        let buffer = view.buffer();
        let held =
            mods & (gdk::ModifierType::CONTROL_MASK | gdk::ModifierType::SHIFT_MASK | gdk::ModifierType::ALT_MASK);
        if held.is_empty() && matches!(key, gdk::Key::Return | gdk::Key::KP_Enter) && !buffer.has_selection() {
            let caret = buffer.iter_at_mark(&buffer.get_insert());
            let line: String = line_text(&view, caret.line()).iter().collect();
            let Some(next) = next_line(&line).filter(|_| caret.ends_line()) else { return glib::Propagation::Proceed };
            buffer.begin_user_action();
            if next.is_empty() {
                let (mut start, mut end) = (caret, caret);
                start.set_line_offset(0);
                buffer.delete(&mut start, &mut end);
            } else {
                buffer.insert_at_cursor(&format!("\n{next}"));
            }
            buffer.end_user_action();
            view.scroll_mark_onscreen(&buffer.get_insert());
            return glib::Propagation::Stop;
        }
        let mark = match key.to_lower() {
            gdk::Key::b => "**",
            gdk::Key::i => "*",
            _ => return glib::Propagation::Proceed,
        };
        if held != gdk::ModifierType::CONTROL_MASK {
            return glib::Propagation::Proceed;
        }
        toggle_mark(&buffer, mark);
        glib::Propagation::Stop
    });
    view.add_controller(keys);

    // A press on a box ticks it, on a link opens it (while the text is edited, with Ctrl), on a picture
    // shows it large: none of them begins to edit.
    let click = gtk::GestureClick::new();
    click.set_button(1);
    click.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, target) = (app.clone(), view.downgrade());
    click.connect_pressed(move |click, _, x, y| {
        let Some(view) = target.upgrade() else { return };
        let Some((line, at, on)) = pressed(&view, x, y) else { return };
        let chars = line_text(&view, line);
        let ctrl = click.current_event_state().contains(gdk::ModifierType::CONTROL_MASK);
        let drawn = view.imp().marks.borrow().iter().find(|(of, _, _)| *of == line).cloned();
        let done = match drawn {
            Some((_, from, Mark::Box(on))) if (from as usize..from as usize + 6).contains(&at) => {
                let buffer = view.buffer();
                if let Some(mut start) = buffer.iter_at_line_offset(line, from + 3) {
                    let mut end = start;
                    end.forward_char();
                    buffer.begin_user_action();
                    buffer.delete(&mut start, &mut end);
                    buffer.insert(&mut start, if on { " " } else { "x" });
                    buffer.end_user_action();
                }
                true
            }
            Some((_, _, Mark::Picture(name))) if !view.has_focus() => {
                let texture = view.imp().pictures.borrow().get(&name).cloned();
                let task = a.st.borrow().selected.clone();
                texture.and(task).inspect(|task| crate::pictures::large(&a, task, &name)).is_some()
            }
            _ if on && (ctrl || !view.has_focus()) => {
                address(&chars, at).is_some_and(|address| open_address(&a, &address))
            }
            _ => false,
        };
        if done {
            click.set_state(gtk::EventSequenceState::Claimed);
        }
    });
    view.add_controller(click);
    selection_bar(app, &view);
    view
}

/// The field in a holder that says what goes in it while it is empty.
pub fn with_hint(view: &Notes, says: &str) -> gtk::Overlay {
    let hint = ui::lbl(says, if view.has_css_class("ob-h2") { "faint hint2" } else { "faint" });
    hint.set_halign(gtk::Align::Start);
    hint.set_valign(gtk::Align::Start);
    hint.set_can_target(false);
    hint.set_visible(view.buffer().char_count() == 0);
    let shown = hint.clone();
    view.buffer().connect_changed(move |buffer| shown.set_visible(buffer.char_count() == 0));
    let over = gtk::Overlay::new();
    over.set_child(Some(view));
    over.add_overlay(&hint);
    over
}

impl Notes {
    pub fn text(&self) -> String {
        let buffer = self.buffer();
        // Hidden characters too: the Markdown marks are in invisible tags and belong to the text.
        buffer.text(&buffer.start_iter(), &buffer.end_iter(), true).to_string()
    }

    /// The pictures its lines can name.
    pub fn set_pictures(&self, pictures: HashMap<String, gdk::Texture>) {
        self.imp().pictures.replace(pictures);
        restyle(self, self.has_focus());
    }

    pub fn picture_named(&self, name: &str) -> Option<gdk::Texture> {
        self.imp().pictures.borrow().get(name).cloned()
    }

    /// Writes a picture's line where the caret is, or at the end, on a line of its own.
    pub fn add_picture(&self, name: &str) {
        let buffer = self.buffer();
        let mut at = if self.has_focus() { buffer.iter_at_mark(&buffer.get_insert()) } else { buffer.end_iter() };
        if !at.ends_line() {
            at.forward_to_line_end();
        }
        let begin = if at.starts_line() { "" } else { "\n" };
        buffer.insert(&mut at, &format!("{begin}![]({name})\n"));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn spans(line: &str) -> Vec<Span> {
        line_spans(&line.chars().collect::<Vec<_>>(), &mut None)
    }

    #[test]
    fn headings_hide_their_marks() {
        assert_eq!(spans("## Plan"), vec![(0, 3, "hide"), (3, 7, "h2")]);
        assert!(spans("#hashtag").is_empty());
    }

    #[test]
    fn inline_marks() {
        assert_eq!(spans("a **b** c"), vec![(2, 4, "hide"), (4, 5, "bold"), (5, 7, "hide")]);
        assert_eq!(spans("`x`"), vec![(0, 1, "hide"), (1, 2, "code"), (2, 3, "hide")]);
        assert_eq!(spans("[a](u)"), vec![(0, 1, "hide"), (1, 2, "link"), (2, 6, "hide")]);
        assert!(spans("snake_case_name and 2 * 3 * 4").is_empty());
        assert!(spans("an open ** mark").is_empty());
    }

    #[test]
    fn list_lines_know_where_their_text_starts() {
        let prefix = |line: &str| list_prefix(&line.chars().collect::<Vec<_>>());
        assert_eq!(prefix("- item"), Some(2));
        assert_eq!(prefix("  - [x] done"), Some(8));
        assert_eq!(prefix("12. step"), Some(4));
        assert_eq!(prefix("-not a list"), None);
        assert_eq!(prefix("plain"), None);
    }

    #[test]
    fn checklists_and_fences() {
        assert_eq!(spans("- [x] done"), vec![(0, 1, "dim"), (6, 10, "strike"), (6, 10, "dim")]);
        let mut fence = None;
        let lines = ["```rust", "let a = *b*;", "```", "*c*"];
        let tags: Vec<Vec<&str>> = lines
            .iter()
            .map(|l| line_spans(&l.chars().collect::<Vec<_>>(), &mut fence).iter().map(|s| s.2).collect())
            .collect();
        assert_eq!(
            tags,
            vec![vec!["code", "dim"], vec!["code", "c-word"], vec!["code", "dim"], vec!["hide", "italic", "hide"]]
        );
    }

    #[test]
    fn return_goes_on_with_a_list() {
        assert_eq!(next_line("- a").as_deref(), Some("- "));
        assert_eq!(next_line("  - [x] done").as_deref(), Some("  - [ ] "));
        assert_eq!(next_line("9. step").as_deref(), Some("10. "));
        assert_eq!(next_line("- [ ] ").as_deref(), Some(""));
        assert_eq!(next_line("plain"), None);
    }

    #[test]
    fn boxes_pictures_and_addresses() {
        assert_eq!(boxes("- [x] a\n  - [ ] b\n- c\n[ ] d"), (1, 2));
        let name = format!("{}.png", "0f".repeat(16));
        assert_eq!(picture(&format!("![]({name})")), Some(name.as_str()));
        assert_eq!((picture("![](../a.png)"), picture("see ![](x.png)")), (None, None));
        let line: Vec<char> = "see [docs](https://a.b/c) or https://d.e.".chars().collect();
        assert_eq!(address(&line, 6).as_deref(), Some("https://a.b/c"));
        assert_eq!(address(&line, 32).as_deref(), Some("https://d.e"));
        assert_eq!(marks(&"- [x] a".chars().collect::<Vec<_>>()), [(0, 5, Mark::Box(true))]);
        assert_eq!(marks(&"- a".chars().collect::<Vec<_>>()), [(0, 1, Mark::Bullet)]);
    }
}
