//! The facts typed into a new task's title: `!high`, `#Blog`, and a day as its last words or right before
//! another fact. The rules of the Windows app's `TitleFacts` (`NewTask.cs`): change them together.

use gtk4::glib;
use tavlane_core::{Module, Priority, TaskLabel};

use crate::{spreadsheet, ui};

/// The first of a kind counts and another one stays as text, so no word is lost without showing.
#[derive(Default, Clone)]
pub struct Facts {
    /// The title without them.
    pub title: String,
    pub priority: Option<Priority>,
    pub due: Option<String>,
    pub module: Option<Module>,
    pub labels: Vec<TaskLabel>,
    /// Where they are in the text: first character, and one past the last.
    pub words: Vec<(usize, usize)>,
}

/// The facts of a draft that were chosen by hand: words in the title don't change these.
#[derive(Default, Clone, Copy)]
pub struct ByHand {
    pub priority: bool,
    pub due: bool,
    pub module: bool,
    pub labels: bool,
}

fn priority(word: &str) -> Option<Priority> {
    Some(match word.to_lowercase().as_str() {
        "low" => Priority::Low,
        "medium" => Priority::Medium,
        "high" => Priority::High,
        "urgent" => Priority::Urgent,
        _ => return None,
    })
}

/// "sat" and "sun" are words of their own, so those two days are read only when written out.
fn is_day(word: &str) -> bool {
    const DAYS: [&str; 14] = [
        "today",
        "tomorrow",
        "monday",
        "tuesday",
        "wednesday",
        "thursday",
        "friday",
        "saturday",
        "sunday",
        "mon",
        "tue",
        "wed",
        "thu",
        "fri",
    ];
    DAYS.contains(&word.to_lowercase().as_str())
}

/// The day of `jan 3`: a month's name, whole or its first three letters, and a number.
fn is_month_day(month: &str, day: &str) -> bool {
    let month = month.to_lowercase();
    let named = spreadsheet::MONTHS.iter().any(|name| *name == month || name[..3] == month);
    named && (1..=2).contains(&day.len()) && day.chars().all(|c| c.is_ascii_digit())
}

/// Whether `name` stands at a place in the title, as a whole word.
fn is_at(title: &[char], at: usize, name: &str) -> bool {
    let name: Vec<char> = name.chars().collect();
    !name.is_empty()
        && title.len() >= at + name.len()
        && title[at..].iter().zip(&name).all(|(a, b)| a.to_lowercase().eq(b.to_lowercase()))
        && title.get(at + name.len()).is_none_or(|c| c.is_whitespace())
}

impl Facts {
    pub fn plain(title: &str) -> Facts {
        Facts { title: title.into(), ..Facts::default() }
    }

    pub fn read(title: &str, modules: &[Module], labels: &[TaskLabel], today: &glib::DateTime) -> Facts {
        let chars: Vec<char> = title.chars().collect();
        let mut words: Vec<(usize, usize)> = Vec::new();
        for (at, c) in chars.iter().enumerate() {
            match words.last_mut() {
                _ if c.is_whitespace() => {}
                Some(last) if last.1 == at => last.1 = at + 1,
                _ => words.push((at, at + 1)),
            }
        }
        let text = |(from, to): (usize, usize)| chars[from..to].iter().collect::<String>();
        let mut taken = vec![false; words.len()];
        let mut facts = Facts::default();
        let mut index = 0;
        while index < words.len() {
            let word = text(words[index]);
            let mut last = None;
            if let Some(found) = word.strip_prefix('!').and_then(priority).filter(|_| facts.priority.is_none()) {
                facts.priority = Some(found);
                last = Some(index);
            } else if word.starts_with('#') {
                // A name may have spaces in it, so the longest one that is there counts.
                let at = words[index].0 + 1;
                let long = |name: &str| name.chars().count();
                let module = modules.iter().filter(|m| facts.module.is_none() && is_at(&chars, at, &m.name));
                let module = module.max_by_key(|m| long(&m.name));
                let label = labels.iter().filter(|l| is_at(&chars, at, &l.name)).max_by_key(|l| long(&l.name));
                let module = module.filter(|m| label.is_none_or(|l| long(&m.name) >= long(&l.name)));
                if let Some(name) = module.map(|m| &m.name).or(label.map(|l| &l.name)) {
                    let end = at + long(name);
                    let to = words.iter().rposition(|word| word.0 < end).unwrap_or(index);
                    last = Some(to.max(index));
                }
                if module.is_some() {
                    facts.module = module.cloned();
                } else if let Some(label) = label.filter(|l| facts.labels.iter().all(|own| own.id != l.id)) {
                    facts.labels.push(label.clone());
                }
            }
            if let Some(last) = last {
                taken[index..=last].fill(true);
                facts.words.push((words[index].0, words[last].1));
                index = last;
            }
            index += 1;
        }
        for index in (0..words.len()).rev() {
            if taken[index] || taken.get(index + 1) == Some(&false) {
                continue;
            }
            let word = text(words[index]);
            let before = index.checked_sub(1).filter(|at| !taken[*at]).map(|at| text(words[at]));
            let (from, day) = match before {
                Some(month) if is_month_day(&month, &word) => {
                    (index - 1, spreadsheet::day(&format!("{month} {word}"), today))
                }
                _ if is_day(&word) => (index, spreadsheet::day(&word, today)),
                _ => continue,
            };
            if let Some(day) = day {
                facts.due = Some(day);
                taken[from..=index].fill(true);
                facts.words.push((words[from].0, words[index].1));
                break;
            }
        }
        // Nothing but facts is no title: "Today" alone is a task called Today.
        if facts.words.is_empty() || taken.iter().all(|taken| *taken) {
            return Facts::plain(title);
        }
        facts.words.sort_unstable();
        let kept = words.iter().zip(&taken).filter(|(_, taken)| !**taken).map(|(word, _)| text(*word));
        facts.title = kept.collect::<Vec<_>>().join(" ");
        facts
    }

    /// `Read from the title: High, due tomorrow, in Blog.` A fact chosen by hand is left out.
    pub fn says(&self, by_hand: ByHand) -> String {
        let mut parts = Vec::new();
        parts.extend(self.priority.filter(|_| !by_hand.priority).map(|p| ui::prio_title(p).to_string()));
        parts.extend(self.due.as_ref().filter(|_| !by_hand.due).map(|day| {
            let day = ui::due_text(day);
            format!("due {}", if day == "Today" || day == "Tomorrow" { day.to_lowercase() } else { day })
        }));
        parts.extend(self.module.as_ref().filter(|_| !by_hand.module).map(|m| format!("in {}", m.name)));
        if !self.labels.is_empty() && !by_hand.labels {
            let names: Vec<&str> = self.labels.iter().map(|label| label.name.as_str()).collect();
            parts.push(format!("labeled {}", names.join(" and ")));
        }
        match parts.is_empty() {
            true => "These words leave the title. What you chose by hand stays.".into(),
            false => format!("Read from the title: {}.", parts.join(", ")),
        }
    }
}

/// Pasted text as the titles in it, one a line, without the marks of a list.
pub fn lines(text: &str) -> Vec<String> {
    let bare = |line: &str| {
        let mut line = line.trim();
        let digits = line.chars().take_while(char::is_ascii_digit).count();
        let mark = match line.chars().next() {
            Some('-' | '*' | '•') => line.chars().next().map_or(0, char::len_utf8),
            _ if digits > 0 && line[digits..].starts_with(['.', ')']) => digits + 1,
            _ => 0,
        };
        if mark > 0 && line[mark..].starts_with(char::is_whitespace) {
            line = line[mark..].trim_start();
        }
        for mark in ["[]", "[ ]", "[x]", "[X]"] {
            if let Some(rest) = line.strip_prefix(mark).filter(|rest| rest.starts_with(char::is_whitespace)) {
                line = rest.trim_start();
            }
        }
        line.to_string()
    };
    text.lines().map(bare).filter(|line| !line.is_empty()).collect()
}

#[cfg(test)]
mod tests {
    use tavlane_core::ProjectStore;

    use super::*;

    /// The modules and labels of the C# tests, made by a store: their types have no other way in.
    fn names() -> (Vec<Module>, Vec<TaskLabel>) {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let id = store.create_project("Web".into()).unwrap().id;
        for label in store.labels(id.clone()).unwrap() {
            store.delete_label(label.id).unwrap();
        }
        let module = |name: &str| store.create_module(id.clone(), name.into(), String::new()).unwrap();
        let label = |name: &str| store.create_label(id.clone(), name.into(), "blue".into()).unwrap();
        (
            ["Blog", "Design System", "Design"].map(module).to_vec(),
            ["Bug", "Needs review", "Blog posts"].map(label).to_vec(),
        )
    }

    #[test]
    fn reads_the_facts_in_a_title() {
        // Friday, 25 December 2026. Typed, title, priority, due, module, labels.
        type Case = (&'static str, &'static str, &'static str, &'static str, &'static str, &'static str);
        let cases: [Case; 32] = [
            ("", "", "", "", "", ""),
            ("   ", "   ", "", "", "", ""),
            ("Write the post", "Write the post", "", "", "", ""),
            ("Write the post !high", "Write the post", "High", "", "", ""),
            ("!urgent Fix the login", "Fix the login", "Urgent", "", "", ""),
            ("Fix !LOW the login", "Fix the login", "Low", "", "", ""),
            ("Tidy up !medium", "Tidy up", "Medium", "", "", ""),
            ("Buy !important book", "Buy !important book", "", "", "", ""),
            ("Wow!high five", "Wow!high five", "", "", "", ""),
            ("Mind the ! sign", "Mind the ! sign", "", "", "", ""),
            ("Ship it !high !low", "Ship it !low", "High", "", "", ""),
            ("Fix bug #42", "Fix bug #42", "", "", "", ""),
            ("Write a post #blog", "Write a post", "", "", "Blog", ""),
            ("New buttons #Design System", "New buttons", "", "", "Design System", ""),
            ("New buttons #Design tokens", "New buttons tokens", "", "", "Design", ""),
            ("Move it #Blogs", "Move it #Blogs", "", "", "", ""),
            ("Move it #Blog posts", "Move it", "", "", "", "Blog posts"),
            ("Crash on start #Bug #Needs review", "Crash on start", "", "", "", "Bug,Needs review"),
            ("Move it #Blog #Design", "Move it #Design", "", "", "Blog", ""),
            ("Send the invoice tomorrow", "Send the invoice", "", "2026-12-26", "", ""),
            ("Send the invoice today", "Send the invoice", "", "2026-12-25", "", ""),
            ("Send the invoice Monday", "Send the invoice", "", "2026-12-28", "", ""),
            ("Send the invoice fri", "Send the invoice", "", "2027-01-01", "", ""),
            ("Send the invoice jan 3", "Send the invoice", "", "2027-01-03", "", ""),
            ("Send the invoice feb 30", "Send the invoice feb 30", "", "", "", ""),
            ("Go to step 3", "Go to step 3", "", "", "", ""),
            ("Lie in the sun", "Lie in the sun", "", "", "", ""),
            ("Plan tomorrow meeting notes", "Plan tomorrow meeting notes", "", "", "", ""),
            ("Plan tomorrow !high meeting notes", "Plan meeting notes", "High", "2026-12-26", "", ""),
            ("Write the post !high tomorrow #Blog", "Write the post", "High", "2026-12-26", "Blog", ""),
            ("Tomorrow", "Tomorrow", "", "", "", ""),
            ("!high #Blog", "!high #Blog", "", "", "", ""),
        ];
        let (modules, labels) = names();
        let today = glib::DateTime::from_local(2026, 12, 25, 10, 42, 0.0).unwrap();
        for (typed, title, priority, due, module, label) in cases {
            let read = Facts::read(typed, &modules, &labels, &today);
            let own: Vec<&str> = read.labels.iter().map(|label| label.name.as_str()).collect();
            let found = (
                read.title.as_str(),
                read.priority.map_or("", ui::prio_title),
                read.due.as_deref().unwrap_or(""),
                read.module.as_ref().map_or("", |module| module.name.as_str()),
                own.join(","),
            );
            assert_eq!(found, (title, priority, due, module, label.to_string()), "{typed}");
            assert_eq!(!read.words.is_empty(), typed != title, "{typed}");
        }
    }

    #[test]
    fn says_what_it_read_and_where() {
        let (modules, labels) = names();
        let today = glib::DateTime::from_local(2026, 12, 25, 10, 42, 0.0).unwrap();
        let typed = "Écrire !high #Blog #Bug";
        let read = Facts::read(typed, &modules, &labels, &today);
        assert_eq!(read.says(ByHand::default()), "Read from the title: High, in Blog, labeled Bug.");
        let own = ByHand { priority: true, module: true, ..ByHand::default() };
        assert_eq!(read.says(own), "Read from the title: labeled Bug.");
        assert_eq!(read.words, [(7, 12), (13, 18), (19, 23)]);
        assert_eq!(lines("- One\r\n* [ ] Two\r\n\r\n3. Three\n  Four 4.\n"), ["One", "Two", "Three", "Four 4."]);
    }
}
