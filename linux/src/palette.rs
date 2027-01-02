//! Search and commands (Ctrl K): one field that finds tasks, designs, projects, modules, and settings, and
//! runs every command. What is loaded answers with the key press; the core is asked after a short rest for
//! the other projects and long texts, and its answer goes under what shows.

use std::cell::{Cell, RefCell};
use std::rc::Rc;
use std::sync::Arc;
use std::time::Duration;

use gtk::prelude::*;
use gtk::{gdk, gio, glib};
use gtk4 as gtk;
use serde_json::json;
use tavlane_core::{AgentSession, Module, Project, ProjectStore, TaskItem, TaskLabel, TaskStatus};

use crate::canvas::Info;
use crate::picks::{self, Pick};
use crate::ui::{self, Glyph};
use crate::{A, Filter, Layout, State, View, canvas_edit, handoff, layer, menu, new_task, overview, pages, settings};

// ---- the rules, the same as the Windows app's `PaletteSearch.cs` and the core's `search.rs` ----

const EXACT: u8 = 0;
const STARTS: u8 = 1;
const WORD_STARTS: u8 = 2;
const IN_TITLE: u8 = 3;
const ELSEWHERE: u8 = 4;

const PER_GROUP: usize = 5;
const IN_ALL: usize = 12;
const GROUPS: [&str; 6] = ["Tasks", "Design", "Commands", "Projects", "Modules", "Settings"];

/// Where a word begins a word of the title, else where it is at all, and which of the two it is.
fn place(title: &[char], word: &[char]) -> Option<(usize, bool)> {
    let found = |at: &usize| title[*at..].starts_with(word);
    let all: Vec<usize> = (0..title.len()).filter(found).collect();
    let starts = all.iter().find(|at| **at == 0 || !title[**at - 1].is_alphanumeric());
    starts.map(|at| (*at, true)).or(all.first().map(|at| (*at, false)))
}

/// Lowercase, a letter for a letter, so places in it are places in the title.
fn low(text: &str) -> Vec<char> {
    text.chars().map(|c| c.to_lowercase().next().unwrap_or(c)).collect()
}

/// How well a title matches; none when a word is found nowhere. `narrows` is where a word only picks the
/// project: it counts for nothing, and one word has to hit the thing itself.
fn rank(
    text: &str,
    title: &str,
    id: &str,
    narrows: impl Fn(&str) -> bool,
    elsewhere: impl Fn(&str) -> bool,
) -> Option<u8> {
    let (text, id, low_title) = (text.to_lowercase(), id.to_lowercase(), low(title));
    if text.trim().is_empty() {
        return Some(ELSEWHERE);
    }
    if !id.is_empty() && id == text {
        return Some(EXACT);
    }
    if low_title.starts_with(&low(&text)) || text.contains('-') && id.starts_with(&text) {
        return Some(STARTS);
    }
    let mut best = None;
    for word in text.split_whitespace() {
        let own = match place(&low_title, &low(word)) {
            Some((_, true)) => WORD_STARTS,
            Some(_) => IN_TITLE,
            None if word.contains('-') && id.contains(word) || elsewhere(word) => ELSEWHERE,
            None if narrows(word) => continue,
            None => return None,
        };
        best = best.max(Some(own));
    }
    best
}

fn no(_: &str) -> bool {
    false
}

/// The title as markup, the letters the words matched in bold.
fn pieces(title: &str, text: &str) -> String {
    let (letters, low_title) = (title.chars().collect::<Vec<_>>(), low(title));
    let mut marked = vec![false; letters.len()];
    for word in text.split_whitespace().map(low) {
        if let Some((at, _)) = place(&low_title, &word) {
            marked[at..at + word.len()].fill(true);
        }
    }
    let mut markup = String::new();
    let mut from = 0;
    while from < letters.len() {
        let to = (from..letters.len()).find(|at| marked[*at] != marked[from]).unwrap_or(letters.len());
        let piece = glib::markup_escape_text(&letters[from..to].iter().collect::<String>()).to_string();
        markup += &if marked[from] { format!("<b>{piece}</b>") } else { piece };
        from = to;
    }
    markup
}

/// Whether each word begins a word of the text.
pub fn begins(text: &str, words: &str) -> bool {
    let text = text.to_lowercase();
    let own: Vec<&str> = text.split(|c: char| !c.is_alphanumeric()).collect();
    words.to_lowercase().split_whitespace().all(|word| own.iter().any(|one| one.starts_with(word)))
}

/// What a row opens.
#[derive(Clone)]
enum Target {
    Task(Box<TaskItem>),
    /// A design page or a prototype, by the id people see.
    Design(String),
    Project(Project),
    Module(Module),
    Label(TaskLabel),
    Command(Command),
    Choice(Rc<dyn Fn()>),
    Setting(&'static settings::Entry),
    ShowAll,
    Add,
}

#[derive(Clone)]
struct Found {
    id: String,
    group: String,
    title: String,
    fact: String,
    glyph: Glyph,
    target: Target,
    rank: u8,
    done: bool,
    at: i64,
}

/// The best match first; among equals open before done, then the newer change.
fn sort(rows: &mut [Found]) {
    rows.sort_by_key(|row| (row.rank, row.done, std::cmp::Reverse(row.at)));
}

/// So many a group and twelve in all. The groups keep their order; one whose best match is only inside a
/// word, or outside the title, comes after those with a real one. Says which groups were cut, too.
fn grouped(mut rows: Vec<Found>, limit: usize) -> (Vec<Found>, bool) {
    sort(&mut rows);
    let place = |name: &str| GROUPS.iter().position(|group| *group == name).unwrap_or(GROUPS.len());
    let mut groups: Vec<(bool, usize, Vec<Found>)> = Vec::new();
    for row in rows {
        match groups.iter_mut().find(|(_, _, rows)| rows[0].group == row.group) {
            Some((_, _, rows)) => rows.push(row),
            None => groups.push((row.rank > WORD_STARTS, place(&row.group), vec![row])),
        }
    }
    let more = groups.iter().any(|(_, _, rows)| rows[0].group == "Tasks" && rows.len() > limit);
    groups.sort_by_key(|(weak, place, _)| (*weak, *place));
    let rows = groups.into_iter().flat_map(|(_, _, rows)| rows.into_iter().take(limit)).take(IN_ALL);
    (rows.collect(), more)
}

/// The core's answer under what shows: room for some of it whatever is loaded, and the chosen row is
/// never cut.
fn with_far(near: &[Found], far: Vec<Found>, chosen: Option<&str>) -> Vec<Found> {
    let mut rows: Vec<Found> = near.iter().take(IN_ALL).cloned().collect();
    if !far.is_empty() {
        let own = rows.iter().position(|row| Some(row.id.as_str()) == chosen).map_or(0, |at| at + 1);
        let keep = rows.len().min(IN_ALL - far.len().min(3)).max(own);
        rows.truncate(keep);
        let also = far.into_iter().take(PER_GROUP.min(IN_ALL - keep));
        rows.extend(also.map(|row| Found { group: "Also found".into(), ..row }));
    }
    rows
}

// ---- commands ----

#[derive(Clone)]
enum Does {
    Run(Rc<dyn Fn(&A)>),
    /// Asks a second thing in the same window: a value of the open task.
    Ask(Pick),
}

#[derive(Clone)]
struct Command {
    id: String,
    title: String,
    keys: String,
    words: &'static str,
    glyph: Glyph,
    does: Does,
}

/// What a command is called with a project or a task to name, and other words to find it by.
fn known(id: &str) -> (&'static str, &'static str) {
    match id {
        "new-task" => ("", "create add work item issue"),
        "new-project" => ("", "create add space"),
        "import" => ("", "load file json"),
        "export" => ("", "save file json"),
        "all-projects" => ("", "list switch go"),
        "sidebar" => ("", "toggle hide show"),
        "filter" => ("", "show only type priority label module"),
        "fold-done" => ("", "lanes finished hide column"),
        "copy-id" => ("Copy id of {task}", "clipboard"),
        "text-larger" => ("", "font size zoom in bigger increase"),
        "text-smaller" => ("", "font size zoom out decrease"),
        "text-reset" => ("", "font normal default 100%"),
        "insights" => ("Insights for {project}", "analytics charts numbers statistics created finished late progress"),
        "change-icon" => ("Change icon of {project}", "emoji symbol"),
        "edit-theme" => ("Edit theme of {project}", "color colour gradient grain"),
        "project-settings" => ("Project settings of {project}", "key name labels"),
        "new-module" => ("New module in {project}", "create add"),
        "export-project" => ("Export {project}", "save file json"),
        "archive" => ("", "restore archived tasks deleted trash"),
        "open-task" => ("Open {task} as a page", "full"),
        "add-link" => ("Add a link to {task}", "blocks relates evidence"),
        "next-lane" => ("Move {task} to the next column", "status lane"),
        "previous-lane" => ("Move {task} to the previous column", "status lane"),
        "mark-done" => ("Mark {task} as done", "complete finish close"),
        "archive-task" => ("Archive {task}", "hide remove"),
        "delete-task" => ("Delete {task}", "remove"),
        "hand-off" => ("Hand off {thing}", "ai agent claude copy context"),
        "shortcuts" => ("", "help keys"),
        _ => ("", ""),
    }
}

/// Every command that can run now, named for what it acts on, and the ones only this window has.
fn commands(app: &A) -> Vec<Command> {
    let s = app.st.borrow();
    let project = s.projects.iter().find(|p| p.id == s.pid);
    let task = s.current().filter(|_| s.over.is_none());
    let key = project.map_or("", |p| p.key.as_str());
    let id = task.map_or("the task".into(), |task| pages::task_id(key, task));
    let name = project.map_or("", |p| p.name.as_str());
    let open = s.prototype.as_ref().and_then(|id| app.store.prototype(id.clone()).ok()).map(|one| one.name);
    let page = s.pages.iter().find(|page| Some(&page.id) == app.designs.borrow().editor.page.as_ref());
    let design = open.or(page.map(|page| page.name.clone())).filter(|_| s.view == View::Design);
    let thing = task.map(|task| task.title.clone()).or(design).unwrap_or(name.into());
    let mut all: Vec<Command> = menu::COMMANDS
        .iter()
        .filter(|c| !matches!(c.id, "search" | "commands") && menu::can(&s, c))
        .map(|c| {
            let (named, words) = known(c.id);
            let named = named.replace("{project}", name).replace("{task}", &id).replace("{thing}", &thing);
            let run = c.run;
            Command {
                id: c.id.into(),
                title: if named.is_empty() { c.title.into() } else { named },
                keys: menu::keys(c),
                words,
                glyph: Glyph::Icon(menu::icon(c.id)),
                does: Does::Run(Rc::new(run)),
            }
        })
        .collect();
    let mut more = |id: &str, title: String, words, icon, does| {
        all.push(Command { id: id.into(), title, keys: String::new(), words, glyph: Glyph::Icon(icon), does });
    };
    if project.is_some() {
        for (id, title, icon, list) in [
            ("modules-cards", "Modules as cards", "layers", false),
            ("modules-list", "Modules as a list", "list", true),
        ] {
            let run = move |a: &A| {
                a.go(View::Modules);
                a.set_modules_list(list);
            };
            more(id, title.into(), "view show", icon, Does::Run(Rc::new(run)));
        }
    }
    let looks =
        [(2, "dark", "Use dark theme"), (1, "light", "Use light theme"), (0, "system", "Use the system's theme")];
    for (look, id, title) in looks.into_iter().filter(|(look, _, _)| *look != s.appearance) {
        let run = move |a: &A| {
            a.st.borrow_mut().appearance = look;
            a.save_settings();
            a.refresh();
        };
        more(&format!("appearance-{id}"), title.into(), "appearance mode night day", "moon", Does::Run(Rc::new(run)));
    }
    if let Some(task) = task {
        more("change-status", format!("Change status of {id}"), "move lane board", "circle", Does::Ask(Pick::Lane));
        let words = "urgent high medium low important";
        more("set-priority", format!("Set priority of {id}"), words, "arrow-up", Does::Ask(Pick::Priority));
        if !s.modules.is_empty() {
            more("move-to-module", format!("Move {id} to a module"), "change", "layers", Does::Ask(Pick::Module));
        }
        let pinned = s.pins.iter().any(|pin| pin.item_id == task.id);
        let title = if pinned { format!("Unpin {id} from the sidebar") } else { format!("Pin {id} to the sidebar") };
        let own = task.id.clone();
        let run = move |a: &A| a.toggle_pin(tavlane_core::PinKind::Task, &own, pinned);
        more("task-pin", title, "task", "pin", Does::Run(Rc::new(run)));
    }
    all
}

/// The commands offered before anything is typed, best first; the ones that can't run now are passed over.
fn for_page(s: &State) -> &'static [&'static str] {
    if s.current().is_some() && s.over.is_none() {
        return &["hand-off", "change-status", "copy-id", "mark-done", "open-task", "set-priority"];
    }
    match s.view {
        _ if s.pid.is_empty() => &["sample", "import", "settings"],
        View::Home => &["new-task", "new-project", "all-projects", "import", "settings"],
        View::Design if s.prototype.is_some() => {
            &["hand-off", "prototype-comments", "reload-prototype", "new-task", "sidebar"]
        }
        View::Items => &["new-task", "filter", "fold-done", "insights", "hand-off"],
        View::Design => &["add-prototype", "hand-off", "next-page", "previous-page", "new-task", "sidebar"],
        View::Modules => &["new-module", "new-task", "modules-list", "modules-cards", "hand-off"],
        _ => &["new-task", "hand-off", "project-settings", "new-module", "edit-theme"],
    }
}

// ---- rows ----

/// What is looked for, without the prefix, and what it is narrowed to.
struct Asked<'a> {
    text: &'a str,
    scope: char,
}

fn status_title(status: TaskStatus) -> &'static str {
    match status {
        TaskStatus::Backlog => "Backlog",
        TaskStatus::Todo => "To Do",
        TaskStatus::Doing => "In Progress",
        TaskStatus::Done => "Done",
    }
}

fn task_row(s: &State, asked: &Asked, task: &TaskItem, rank: u8) -> Option<Found> {
    let project = s.projects.iter().find(|p| p.id == task.project_id)?;
    let lane = s.lanes.iter().find(|lane| lane.id == task.lane_id);
    let fact = match task.agent_session {
        AgentSession::Blocked => format!("{} needs you", task.agent),
        _ if asked.scope == '@' => task.agent.clone(),
        _ if pages::is_overdue(task, &ui::today()) => "late".into(),
        _ => lane.map_or(status_title(task.status), |lane| lane.name.as_str()).to_string(),
    };
    Some(Found {
        id: format!("t-{}", task.id),
        group: "Tasks".into(),
        title: task.title.clone(),
        fact: format!("{}, {fact}", pages::task_id(&project.key, task)),
        glyph: lane.map_or(Glyph::Status(task.status, false), |lane| ui::lane_ring(&s.lanes, lane)),
        target: Target::Task(Box::new(task.clone())),
        rank,
        done: task.status == TaskStatus::Done,
        // The store keeps no time of the last change on a task: when it was finished, else when it was made.
        at: task.created_at.max(task.completed_at.unwrap_or(0)),
    })
}

fn task_rank(s: &State, asked: &Asked, task: &TaskItem) -> Option<u8> {
    let project = s.projects.iter().find(|p| p.id == task.project_id)?;
    let has = |text: &str, word: &str| text.to_lowercase().contains(word);
    let narrows = |word: &str| has(&project.name, word) || has(&project.key, word);
    let named = |word: &str| {
        s.labels.iter().any(|l| task.label_ids.contains(&l.id) && has(&l.name, word))
            || s.modules.iter().any(|m| Some(&m.id) == task.module_id.as_ref() && has(&m.name, word))
    };
    let elsewhere = |word: &str| {
        asked.scope == '@' && has(&task.agent, word)
            || has(&task.notes, word)
            || has(&task.how_to_test, word)
            || named(word)
    };
    rank(asked.text, &task.title, &pages::task_id(&project.key, task), narrows, elsewhere)
}

/// Which project something is in, when that isn't the open one.
fn of(s: &State, project: &str) -> String {
    let other = s.projects.iter().find(|p| p.id == project && p.id != s.pid);
    other.map_or(String::new(), |p| format!(", {}", p.name))
}

fn page_row(s: &State, asked: &Asked, page: &Info, rank: u8) -> Found {
    let mentions =
        if rank == ELSEWHERE && !asked.text.is_empty() { format!(", mentions {}", asked.text) } else { String::new() };
    Found {
        id: format!("c-{}", page.id),
        group: "Design".into(),
        title: page.name.clone(),
        fact: format!("Diagram{mentions}{}", of(s, &page.project_id)),
        glyph: Glyph::Icon("canvas"),
        target: Target::Design(page.id.clone()),
        rank,
        done: false,
        at: page.updated_at,
    }
}

type Prototype = tavlane_core::Prototype;

fn prototype_id(s: &State, one: &Prototype) -> String {
    let key = s.projects.iter().find(|p| p.id == one.project_id).map_or("", |p| p.key.as_str());
    format!("{key}-P{}", one.number)
}

fn prototype_row(s: &State, one: &Prototype, rank: u8) -> Found {
    let id = prototype_id(s, one);
    let state = match one.state.as_str() {
        "review" => "in review",
        other => other,
    };
    Found {
        id: format!("r-{id}"),
        group: "Design".into(),
        title: one.name.clone(),
        fact: format!("Prototype, {state}{}", of(s, &one.project_id)),
        glyph: Glyph::Icon("play"),
        target: Target::Design(id),
        rank,
        done: false,
        at: one.updated_at,
    }
}

fn plain(id: String, group: &str, title: &str, fact: String, glyph: Glyph, target: Target, rank: u8) -> Found {
    let (group, title) = (group.into(), title.into());
    Found { id, group, title, fact, glyph, target, rank, done: false, at: 0 }
}

fn project_row(s: &State, project: &Project, rank: u8) -> Found {
    let at = s.projects.iter().position(|p| p.id == project.id).filter(|at| *at < 9);
    let fact = at.map_or(project.key.clone(), |at| format!("Alt {}", at + 1));
    let target = Target::Project(project.clone());
    plain(format!("p-{}", project.id), "Projects", &project.name, fact, Glyph::Icon("folder"), target, rank)
}

fn module_row(s: &State, module: &Module, rank: u8) -> Found {
    let fact = format!("Module{}", of(s, &module.project_id));
    let target = Target::Module(module.clone());
    plain(format!("m-{}", module.id), "Modules", &module.name, fact, Glyph::Icon("layers"), target, rank)
}

fn command_row(command: &Command, rank: u8) -> Found {
    let target = Target::Command(command.clone());
    let id = format!("a-{}", command.id);
    plain(id, "Commands", &command.title, command.keys.clone(), command.glyph, target, rank)
}

/// What is loaded and matches: the open project's things, the commands, the projects, and the settings.
fn loaded(app: &A, s: &State, asked: &Asked, commands: &[Command]) -> Vec<Found> {
    let mut rows = Vec::new();
    let Asked { text, scope } = *asked;
    if matches!(scope, ' ' | '@') {
        let tasks = s.tasks.iter().filter(|task| scope != '@' || task.agent_session.holds());
        rows.extend(tasks.filter_map(|task| task_row(s, asked, task, task_rank(s, asked, task)?)));
    }
    if scope == ' ' {
        for one in app.store.prototypes(s.pid.clone(), false).unwrap_or_default() {
            let found = rank(text, &one.name, &prototype_id(s, &one), no, no);
            rows.extend(found.map(|rank| prototype_row(s, &one, rank)));
        }
        for page in &s.pages {
            rows.extend(rank(text, &page.name, &page.id, no, no).map(|rank| page_row(s, asked, page, rank)));
        }
        for project in &s.projects {
            rows.extend(rank(text, &project.name, &project.key, no, no).map(|rank| project_row(s, project, rank)));
        }
        for entry in settings::matching(text) {
            let rank = rank(text, entry.title, "", no, |_| true).unwrap_or(ELSEWHERE);
            let target = Target::Setting(entry);
            let id = format!("s-{}", entry.id);
            rows.push(plain(id, "Settings", entry.title, entry.place(), Glyph::Icon("gear"), target, rank));
        }
    }
    if matches!(scope, ' ' | '>') {
        let found = commands.iter().filter(|c| begins(&format!("{} {}", c.title, c.words), text));
        rows.extend(found.map(|c| command_row(c, rank(text, &c.title, "", no, |_| true).unwrap_or(ELSEWHERE))));
    }
    if matches!(scope, ' ' | '#') {
        for module in &s.modules {
            let said = |word: &str| module.description.to_lowercase().contains(word);
            rows.extend(rank(text, &module.name, "", no, said).map(|rank| module_row(s, module, rank)));
        }
    }
    if scope == '#' {
        for label in &s.labels {
            let glyph = Glyph::Dot(ui::label_color(&label.color));
            let found = rank(text, &label.name, "", no, no);
            rows.extend(found.map(|rank| {
                let target = Target::Label(label.clone());
                plain(format!("l-{}", label.id), "Labels", &label.name, "Label".into(), glyph, target, rank)
            }));
        }
    }
    rows
}

/// One thing that was opened before, as it is now; none when it is gone.
fn recent_row(app: &A, s: &State, commands: &[Command], what: &str) -> Option<Found> {
    let asked = Asked { text: "", scope: ' ' };
    let (kind, id) = what.split_once(':')?;
    match kind {
        "command" => commands.iter().find(|c| c.id == id).map(|c| command_row(c, 0)),
        "task" => {
            let task = app.store.task(id.into()).ok()??;
            task_row(s, &asked, &task, 0).filter(|_| task.archived_at.is_none())
        }
        "prototype" => app.store.prototype(id.into()).ok().map(|one| prototype_row(s, &one, 0)),
        "canvas" => {
            let project = s.projects.iter().find(|p| id.rsplit_once('-').is_some_and(|(key, _)| key == p.key))?;
            let pages = canvas_edit::pages(&app.store, &project.id);
            pages.iter().find(|page| page.id == id).map(|page| page_row(s, &asked, page, 0))
        }
        _ => s.projects.iter().find(|p| p.id == id).map(|p| project_row(s, p, 0)),
    }
}

/// Three tasks, two designs, five commands, and two projects: the last used of each first, then what is
/// next to do, what was changed last, the commands that fit the page, and the other projects.
fn before(app: &A, s: &State, commands: &[Command]) -> Vec<Found> {
    let asked = Asked { text: "", scope: ' ' };
    let here = open_now(app, s);
    let recent: Vec<Found> =
        s.recent.iter().filter(|w| !here.contains(w)).filter_map(|w| recent_row(app, s, commands, w)).collect();
    let of = |group: &str, most: usize, others: Vec<Found>, used: usize| {
        let mut rows: Vec<Found> = Vec::new();
        for row in recent.iter().filter(|row| row.group == group).take(used).cloned().chain(others) {
            if rows.len() < most && rows.iter().all(|other| other.id != row.id) {
                rows.push(row);
            }
        }
        rows
    };
    let open = |id: &str| here.iter().any(|w| w.split_once(':').is_some_and(|(_, own)| own == id));
    let held = s.tasks.iter().filter(|task| task.agent_session.holds());
    let next = held.chain(overview::next(&s.tasks, &ui::today())).filter(|task| !open(&task.id)).take(4);
    let tasks = next.filter_map(|task| task_row(s, &asked, task, 0)).collect();
    let mut designs: Vec<Found> = s.pages.iter().map(|page| page_row(s, &asked, page, 0)).collect();
    designs
        .extend(app.store.prototypes(s.pid.clone(), false).unwrap_or_default().iter().map(|p| prototype_row(s, p, 0)));
    sort(&mut designs);
    let fits = for_page(s).iter().filter_map(|id| commands.iter().find(|c| c.id == *id));
    let projects = s.projects.iter().filter(|p| p.id != s.pid).take(3).map(|p| project_row(s, p, 0));
    let mut rows = of("Tasks", 3, tasks, 3);
    rows.extend(of("Design", 2, designs, 2));
    // Two that were used, so the ones that fit the page always have their place.
    rows.extend(of("Commands", PER_GROUP, fits.map(|c| command_row(c, 0)).collect(), 2));
    rows.extend(of("Projects", 2, projects.collect(), 2));
    rows
}

/// What is open now, as it is noted for later: `task:…`, `prototype:…`, `canvas:WEB-C1`, and the project.
pub fn open_now(app: &A, s: &State) -> Vec<String> {
    let mut now = Vec::new();
    now.extend((s.view != View::Home).then(|| format!("project:{}", s.pid)));
    if s.view == View::Design {
        match &s.prototype {
            Some(id) => now.push(format!("prototype:{id}")),
            None => now.extend(app.designs.borrow().editor.page.as_ref().map(|page| format!("canvas:{page}"))),
        }
    }
    now.extend(s.selected.as_ref().map(|id| format!("task:{id}")));
    now
}

/// Notes what was opened or run last, the newest first.
pub fn note(s: &mut State, what: String) {
    if s.recent.first() != Some(&what) {
        s.recent.retain(|other| *other != what);
        s.recent.insert(0, what);
        s.recent.truncate(30);
    }
}

// ---- the window ----

/// What the core found that isn't loaded.
struct Far {
    tasks: Vec<TaskItem>,
    modules: Vec<Module>,
    pages: Vec<Info>,
    prototypes: Vec<Prototype>,
}

/// Runs on a thread of its own; the store is its own guard.
fn ask(store: &Arc<ProjectStore>, question: &str, projects: &[Project]) -> Far {
    // More than is shown: the open project's own are among them, and are shown already.
    let found = store.search(question.into(), 100).unwrap_or_default();
    let mut far = Far { tasks: found.tasks, modules: found.modules, pages: Vec::new(), prototypes: Vec::new() };
    if !question.starts_with('@') {
        let list = canvas_edit::call(store, "search_canvases", json!({ "query": question, "limit": "8" }));
        far.pages =
            list.unwrap_or_default().as_array().map(|all| all.iter().map(Info::read).collect()).unwrap_or_default();
        for project in projects {
            let all = store.prototypes(project.id.clone(), false).unwrap_or_default().into_iter();
            let id = |number: i64| format!("{}-P{number}", project.key);
            far.prototypes.extend(all.filter(|p| rank(question, &p.name, &id(p.number), no, no).is_some()));
        }
    }
    far
}

#[derive(Default)]
struct Now {
    text: String,
    scope: char,
    /// The command whose second thing is asked.
    step: Option<Command>,
    commands: Vec<Command>,
    near: Vec<Found>,
    rows: Vec<Found>,
    chosen: Option<String>,
    /// The person chose the row: it stays chosen while it is there.
    moved: bool,
    /// The core has not answered for this text yet.
    waits: bool,
    more: bool,
    /// Return was pressed before there was a row: the first that comes is opened.
    opens_next: bool,
}

struct Palette {
    field: gtk::Entry,
    list: gtk::Box,
    scroller: gtk::ScrolledWindow,
    foot: gtk::Box,
    now: RefCell<Now>,
    turn: Cell<u32>,
    asking: Cell<bool>,
    open: Cell<bool>,
}

/// Opens the window; `text` is what stands in the field.
pub fn open(app: &A, text: &str) {
    let field = gtk::Entry::builder().hexpand(true).valign(gtk::Align::Center).build();
    field.add_css_class("ob-plain");
    field.add_css_class("ob-find");
    field.set_widget_name("search-field");
    field.update_property(&[gtk::accessible::Property::Label("Search")]);
    let top = ui::hbox(11);
    top.add_css_class("ob-find-top");
    top.append(&ui::icon("search"));
    top.append(&field);
    let a = app.clone();
    top.append(&ui::button(&ui::icon("close"), "bare", "Close", move || {
        layer::close(&a);
    }));
    let list = gtk::Box::builder()
        .orientation(gtk::Orientation::Vertical)
        .accessible_role(gtk::AccessibleRole::ListBox)
        .build();
    list.add_css_class("ob-find-list");
    list.set_widget_name("search-results");
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .propagate_natural_height(true)
        .max_content_height((app.height() - (app.height() / 6).clamp(16, 132) - 120).max(200))
        .child(&list)
        .build();
    let foot = ui::hbox(16);
    let bottom = ui::hbox(16);
    bottom.add_css_class("ob-find-foot");
    foot.set_hexpand(true);
    bottom.append(&foot);
    bottom.append(&hint("Esc", "Close"));
    let root = layer::frame(640);
    root.set_widget_name("search-palette");
    for part in [top.upcast_ref::<gtk::Widget>(), scroller.upcast_ref(), bottom.upcast_ref()] {
        root.append(part);
    }
    let now = RefCell::new(Now { commands: commands(app), ..Now::default() });
    let (turn, asking, open) = (Cell::new(0), Cell::new(false), Cell::new(true));
    let own = Rc::new(Palette { field, list, scroller, foot, now, turn, asking, open });

    let (a, p) = (app.clone(), own.clone());
    own.field.connect_changed(move |_| p.type_in(&a));
    let keys = gtk::EventControllerKey::new();
    keys.set_propagation_phase(gtk::PropagationPhase::Capture);
    let (a, p) = (app.clone(), own.clone());
    keys.connect_key_pressed(move |_, key, _, mods| p.key(&a, key, mods));
    own.field.add_controller(keys);
    let p = own.clone();
    layer::open(app, &root, move || {
        p.open.set(false);
        p.now.borrow_mut().commands.clear();
        // The rows hold what they open.
        ui::clear(&p.list);
    });
    own.field.set_text(text);
    own.field.grab_focus();
    own.field.set_position(-1);
    own.type_in(app);
}

fn hint(key: &str, does: &str) -> gtk::Box {
    let hint = ui::hbox(6);
    let cap = ui::lbl(key, "kbd");
    cap.set_valign(gtk::Align::Center);
    hint.append(&cap);
    hint.append(&ui::lbl(does, "dim small"));
    hint
}

impl Palette {
    /// Another text: what is loaded shows at once, and the core is asked after a rest.
    fn type_in(self: &Rc<Self>, app: &A) {
        if !self.open.get() {
            return;
        }
        let typed = self.field.text().trim().to_string();
        {
            let mut now = self.now.borrow_mut();
            let scope = typed.chars().next().filter(|c| now.step.is_none() && ">#@".contains(*c)).unwrap_or(' ');
            now.scope = scope;
            now.text = if scope == ' ' { typed } else { typed[1..].trim().into() };
            now.opens_next = false;
        }
        self.look(app);
        self.scroller.vadjustment().set_value(0.0);
        self.ask_soon(app);
    }

    fn look(self: &Rc<Self>, app: &A) {
        {
            let mut now = self.now.borrow_mut();
            let now = &mut *now;
            let s = app.st.borrow();
            let asked = Asked { text: &now.text, scope: now.scope };
            let nothing = now.text.is_empty();
            now.more = false;
            now.waits = now.step.is_none() && now.scope != '>' && (!nothing || now.scope == '@');
            now.near = match &now.step {
                Some(Command { title, does: Does::Ask(pick), .. }) => {
                    let id = s.current().map(|task| task.id.clone());
                    drop(s);
                    choices(app, *pick, id.into_iter().collect(), &now.text, title)
                }
                _ if nothing && now.scope == ' ' => before(app, &s, &now.commands),
                _ => {
                    let limit = if now.scope == ' ' { PER_GROUP } else { IN_ALL };
                    let (rows, more) = grouped(loaded(app, &s, &asked, &now.commands), limit);
                    now.more = more && now.scope == ' ';
                    rows
                }
            };
        }
        self.show(app, Vec::new());
    }

    /// The rows as they are now: the near ones, what the core added, and the ones that end the list.
    fn show(self: &Rc<Self>, app: &A, far: Vec<Found>) {
        {
            let mut now = self.now.borrow_mut();
            let mut rows = with_far(&now.near, far, now.chosen.as_deref());
            let end = |id: &str, title: String, fact: &str, icon, target| {
                plain(id.into(), "", &title, fact.into(), Glyph::Icon(icon), target, ELSEWHERE)
            };
            if now.more {
                rows.push(end("all-tasks", "Show all tasks".into(), "In the List", "list", Target::ShowAll));
            }
            let looked = now.scope == ' ' && !now.text.is_empty() && !now.waits && now.step.is_none();
            if rows.is_empty() && looked && !app.st.borrow().pid.is_empty() {
                let title = format!("Nothing found. Add a task named \"{}\"", now.text);
                rows.push(end("add-task", title, "", "plus", Target::Add));
            }
            if !now.moved || !rows.iter().any(|row| Some(&row.id) == now.chosen.as_ref()) {
                now.chosen = rows.first().map(|row| row.id.clone());
                now.moved = false;
            }
            now.rows = rows;
        }
        self.draw(app);
    }

    fn draw(self: &Rc<Self>, app: &A) {
        ui::clear(&self.list);
        let now = self.now.borrow();
        let words = now.step.as_ref().map(|step| step.title.as_str()).unwrap_or("Search, or type a command");
        self.field.set_placeholder_text(Some(words));
        let mut group = "";
        for found in &now.rows {
            if !found.group.is_empty() && found.group != group {
                self.list.append(&ui::lbl(&found.group, "find-group"));
            }
            group = &found.group;
            let row = gtk::Box::builder().spacing(9).accessible_role(gtk::AccessibleRole::Option).build();
            row.add_css_class("ob-find-row");
            row.set_widget_name(&format!("search-{}", found.id));
            match &found.target {
                Target::Project(project) => row.append(&ui::project_tile(project, 16)),
                _ => row.append(&ui::glyph(found.glyph, 16)),
            }
            let title = layer::cut("", if found.done { "dim" } else { "" });
            // The words of the last rows are no match.
            title.set_markup(&pieces(&found.title, if found.group.is_empty() { "" } else { &now.text }));
            title.set_max_width_chars(1);
            title.set_hexpand(true);
            row.append(&title);
            row.append(&ui::lbl(&found.fact, "faint small"));
            let says =
                if found.fact.is_empty() { found.title.clone() } else { format!("{}, {}", found.title, found.fact) };
            row.update_property(&[gtk::accessible::Property::Label(&says)]);
            let press = gtk::GestureClick::new();
            let (a, p, own) = (app.clone(), self.clone(), found.id.clone());
            press.connect_released(move |_, _, _, _| {
                p.choose(&own);
                p.enter(&a);
            });
            row.add_controller(press);
            // Moved, not entered: a list that changes under a pointer at rest chooses nothing.
            let over = gtk::EventControllerMotion::new();
            let (p, own, last) = (self.clone(), found.id.clone(), Cell::new(None));
            over.connect_motion(move |_, x, y| {
                if last.replace(Some((x, y))).is_some_and(|before| before != (x, y)) {
                    p.choose(&own);
                }
            });
            row.add_controller(over);
            self.list.append(&row);
        }
        if now.rows.is_empty() && !now.waits {
            self.list.append(&ui::lbl("Nothing found", "find-group"));
        }
        self.list.set_visible(self.list.first_child().is_some());
        drop(now);
        self.mark();
    }

    /// The chosen row's fill, the keys at the foot, and what a screen reader is told.
    fn mark(&self) {
        let now = self.now.borrow();
        let name = now.chosen.as_ref().map(|id| format!("search-{id}")).unwrap_or_default();
        let mut next = self.list.first_child();
        while let Some(row) = next {
            next = row.next_sibling();
            let on = !name.is_empty() && row.widget_name() == name;
            if on {
                row.add_css_class("ob-on");
                self.field.update_relation(&[gtk::accessible::Relation::ActiveDescendant(row.upcast_ref())]);
            } else {
                row.remove_css_class("ob-on");
            }
            if row.accessible_role() == gtk::AccessibleRole::Option {
                row.update_state(&[gtk::accessible::State::Selected(Some(on))]);
            }
        }
        ui::clear(&self.foot);
        let row = now.rows.iter().find(|row| Some(&row.id) == now.chosen.as_ref());
        if let Some(row) = row {
            let does = match &row.target {
                Target::Choice(_) | Target::Command(Command { does: Does::Ask(_), .. }) => "Choose",
                Target::Command(_) => "Run",
                Target::Add => "Add",
                Target::ShowAll => "Show",
                _ => "Open",
            };
            self.foot.append(&hint("Enter", does));
            if hands_off(row).is_some() {
                self.foot.append(&hint("Ctrl Enter", "Hand off"));
            }
        }
        if now.step.is_some() {
            self.foot.append(&hint("Backspace", "Back"));
        } else if self.field.text().is_empty() {
            for (key, does) in [(">", "Commands"), ("#", "Labels"), ("@", "Agents")] {
                self.foot.append(&hint(key, does));
            }
        }
    }

    fn choose(&self, id: &str) {
        {
            let mut now = self.now.borrow_mut();
            if now.chosen.as_deref() == Some(id) {
                return;
            }
            (now.chosen, now.moved) = (Some(id.into()), true);
        }
        self.mark();
    }

    fn step_by(&self, by: isize) {
        let id = {
            let now = self.now.borrow();
            let at = now.rows.iter().position(|row| Some(&row.id) == now.chosen.as_ref()).unwrap_or(0);
            let to = at.saturating_add_signed(by).min(now.rows.len().saturating_sub(1));
            now.rows.get(to).map(|row| row.id.clone())
        };
        let Some(id) = id else { return };
        self.choose(&id);
        // The list rarely scrolls: only in a low window.
        let row = ui::find_named(self.list.upcast_ref(), &format!("search-{id}"));
        if let Some(at) = row.and_then(|row| row.compute_bounds(&self.list)) {
            self.scroller.vadjustment().clamp_page(f64::from(at.y()) - 30.0, f64::from(at.y() + at.height()) + 8.0);
        }
    }

    fn key(self: &Rc<Self>, app: &A, key: gdk::Key, mods: gdk::ModifierType) -> glib::Propagation {
        use gdk::Key;
        let shift = mods.contains(gdk::ModifierType::SHIFT_MASK);
        match key {
            Key::Down | Key::KP_Down => self.step_by(1),
            Key::Up | Key::KP_Up => self.step_by(-1),
            Key::Page_Down => self.step_by(5),
            Key::Page_Up => self.step_by(-5),
            // With Shift they choose text in the field, as anywhere.
            Key::Home if !shift => self.step_by(-100),
            Key::End if !shift => self.step_by(100),
            Key::Return | Key::KP_Enter if mods.contains(gdk::ModifierType::CONTROL_MASK) => {
                let id = {
                    let now = self.now.borrow();
                    now.rows.iter().find(|row| Some(&row.id) == now.chosen.as_ref()).and_then(hands_off)
                };
                if let Some(id) = id {
                    layer::close(app);
                    handoff::show_for(app, &id, None, None);
                }
            }
            Key::Return | Key::KP_Enter => self.enter(app),
            Key::BackSpace if self.field.text().is_empty() && self.now.borrow().step.is_some() => {
                let from = self.now.borrow_mut().step.take();
                (self.now.borrow_mut().chosen, self.now.borrow_mut().moved) =
                    (from.map(|command| format!("a-{}", command.id)), true);
                self.type_in(app);
            }
            _ => return glib::Propagation::Proceed,
        }
        glib::Propagation::Stop
    }

    /// Opens the chosen row.
    fn enter(self: &Rc<Self>, app: &A) {
        let (row, text) = {
            let mut now = self.now.borrow_mut();
            let row = now.rows.iter().find(|row| Some(&row.id) == now.chosen.as_ref()).cloned();
            now.opens_next = row.is_none() && now.waits;
            (row, now.text.clone())
        };
        let Some(row) = row else { return };
        if let Target::Command(command) = &row.target {
            note(&mut app.st.borrow_mut(), format!("command:{}", command.id));
            if matches!(command.does, Does::Ask(_)) {
                {
                    let mut now = self.now.borrow_mut();
                    now.step = Some(command.clone());
                    (now.chosen, now.moved) = (None, false);
                }
                // Its text is of the list before: the choice starts with an empty field.
                if self.field.text().is_empty() {
                    self.type_in(app)
                } else {
                    self.field.set_text("")
                }
                return;
            }
        }
        layer::close(app);
        match row.target {
            Target::Task(task) => app.open_task(&task),
            Target::Design(id) => app.open_design(&id),
            Target::Project(project) => app.open_project(&project.id),
            Target::Module(module) => {
                app.open_project(&module.project_id);
                app.show_items(Filter::module(&module.id));
            }
            Target::Label(label) => app.show_items(Filter::label(&label.id)),
            Target::Command(Command { does: Does::Run(run), .. }) => run(app),
            Target::Command(_) => {}
            Target::Choice(run) => run(),
            Target::Setting(entry) => settings::reveal(app, entry),
            Target::ShowAll => {
                app.set_layout(Layout::List);
                app.show_items(Filter { text, ..Filter::default() });
            }
            Target::Add => new_task::named(app, &text),
        }
    }

    // ---- the core's answer ----

    fn ask_soon(self: &Rc<Self>, app: &A) {
        self.turn.set(self.turn.get() + 1);
        if !self.now.borrow().waits {
            return;
        }
        let (a, p, turn) = (app.clone(), self.clone(), self.turn.get());
        glib::timeout_add_local_once(Duration::from_millis(40), move || {
            if p.turn.get() == turn {
                p.ask(&a);
            }
        });
    }

    fn question(&self) -> Option<String> {
        let now = self.now.borrow();
        let at = if now.scope == '@' { "@" } else { "" };
        (now.waits && self.open.get()).then(|| format!("{at}{}", now.text))
    }

    /// One question at a time: the core answers them one after the other, and only the last text counts.
    fn ask(self: &Rc<Self>, app: &A) {
        let Some(question) = self.question().filter(|_| !self.asking.replace(true)) else { return };
        let (a, p) = (app.clone(), self.clone());
        glib::spawn_future_local(async move {
            let (store, projects) = (a.store.clone(), a.st.borrow().projects.clone());
            let text = question.clone();
            let answer = gio::spawn_blocking(move || ask(&store, &text, &projects)).await.ok();
            p.asking.set(false);
            if p.question().is_none_or(|now| now != question) {
                return p.ask(&a);
            }
            p.now.borrow_mut().waits = false;
            let far = answer.map(|far| p.far(&a, far)).unwrap_or_default();
            p.show(&a, far);
            if p.now.borrow().opens_next {
                p.enter(&a);
            }
        });
    }

    /// The rows of an answer that don't show yet. With nothing found so far they are the list itself.
    fn far(&self, app: &A, far: Far) -> Vec<Found> {
        let mut now = self.now.borrow_mut();
        let s = app.st.borrow();
        let asked = Asked { text: &now.text, scope: now.scope };
        let mut rows = Vec::new();
        if asked.scope != '#' {
            let own = |task: &&TaskItem| !(now.more && task.project_id == s.pid);
            let ranked = |task: &TaskItem| task_rank(&s, &asked, task).unwrap_or(ELSEWHERE);
            rows.extend(far.tasks.iter().filter(own).filter_map(|task| task_row(&s, &asked, task, ranked(task))));
            for page in &far.pages {
                let rank = rank(asked.text, &page.name, &page.id, no, no).unwrap_or(ELSEWHERE);
                rows.push(page_row(&s, &asked, page, rank));
            }
            let ranked = |one: &Prototype| rank(asked.text, &one.name, &prototype_id(&s, one), no, no);
            rows.extend(far.prototypes.iter().map(|p| prototype_row(&s, p, ranked(p).unwrap_or(ELSEWHERE))));
        }
        if asked.scope != '@' {
            let ranked = |module: &Module| rank(asked.text, &module.name, "", no, no).unwrap_or(ELSEWHERE);
            rows.extend(far.modules.iter().map(|module| module_row(&s, module, ranked(module))));
        }
        rows.retain(|row| now.near.iter().all(|near| near.id != row.id));
        sort(&mut rows);
        if now.near.is_empty() {
            now.near = grouped(rows, if now.scope == ' ' { PER_GROUP } else { IN_ALL }).0;
            return Vec::new();
        }
        rows
    }
}

/// The values a command offers for the open task, without the one it has.
fn choices(app: &A, pick: Pick, ids: Vec<String>, text: &str, group: &str) -> Vec<Found> {
    let rows = picks::of_tasks(app, pick, ids).rows.into_iter().filter(|row| !row.on).enumerate();
    let mut found: Vec<Found> = rows
        .filter_map(|(at, row)| {
            let rank = rank(text, &row.text, "", no, no)?;
            let glyph = row.glyph.unwrap_or(Glyph::Icon("layers"));
            let target = Target::Choice(Rc::from(row.run));
            Some(plain(format!("a-choice-{at}"), group, &row.text, String::new(), glyph, target, rank))
        })
        .collect();
    found.sort_by_key(|row| row.rank);
    found
}

/// What Ctrl Enter hands off for a row: a task's, a design's, or a project's id.
fn hands_off(row: &Found) -> Option<String> {
    match &row.target {
        Target::Task(_) => row.fact.split_once(',').map(|(id, _)| id.to_string()),
        Target::Design(id) => Some(id.clone()),
        Target::Project(project) => Some(project.key.clone()),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn row(id: &str, group: &str, rank: u8) -> Found {
        plain(id.into(), group, id, String::new(), Glyph::Icon("list"), Target::Add, rank)
    }

    fn ids(rows: &[Found]) -> Vec<&str> {
        rows.iter().map(|row| row.id.as_str()).collect()
    }

    #[test]
    fn an_exact_id_is_first_then_the_start_of_the_title_then_of_a_word() {
        let of = |text: &str, title: &str| rank(text, title, "WEB-12", |w| "website".contains(w), |w| w == "notes");
        assert_eq!(of("web-12", "Header"), Some(EXACT));
        assert_eq!(of("web-1", "Header"), Some(STARTS));
        assert_eq!(of("HEAD", "Header bug"), Some(STARTS));
        assert_eq!(of("bug", "Header bug"), Some(WORD_STARTS));
        assert_eq!(of("ader", "Header bug"), Some(IN_TITLE));
        assert_eq!(of("header notes", "Header bug"), Some(ELSEWHERE));
        // A word that only picks the project counts for nothing, and isn't enough by itself.
        assert_eq!(of("website bug", "Header bug"), Some(WORD_STARTS));
        assert_eq!(of("website", "Header bug"), None);
        assert_eq!(of("bug missing", "Header bug"), None);
        assert_eq!(of("शीर्ष", "नया शीर्षक"), Some(WORD_STARTS));
        assert_eq!(of("größe", "Die Größe"), Some(WORD_STARTS));
    }

    #[test]
    fn the_matched_letters_are_marked_where_a_word_begins() {
        assert_eq!(pieces("Rebuild the build", "BUILD"), "Rebuild the <b>build</b>");
        assert_eq!(pieces("Rebuild & go", "build"), "Re<b>build</b> &amp; go");
        assert_eq!(pieces("İstanbul", "stan"), "İ<b>stan</b>bul");
        assert_eq!(pieces("Plain", ""), "Plain");
    }

    #[test]
    fn groups_keep_their_order_but_a_weak_match_comes_last() {
        let mut rows: Vec<Found> = (0..7).map(|at| row(&format!("t{at}"), "Tasks", IN_TITLE)).collect();
        rows.push(row("c", "Commands", STARTS));
        rows.push(row("s", "Settings", ELSEWHERE));
        rows.push(row("p", "Projects", WORD_STARTS));
        let (rows, more) = grouped(rows, PER_GROUP);
        assert_eq!(ids(&rows), ["c", "p", "t0", "t1", "t2", "t3", "t4", "s"]);
        assert!(more);
    }

    #[test]
    fn what_the_core_adds_never_cuts_the_chosen_row() {
        let near: Vec<Found> = (0..12).map(|at| row(&format!("n{at}"), "Tasks", STARTS)).collect();
        let far = || (0..8).map(|at| row(&format!("f{at}"), "Tasks", STARTS)).collect::<Vec<_>>();
        let rows = with_far(&near, far(), Some("n2"));
        assert_eq!((rows.len(), rows[8].id.as_str(), rows[9].group.as_str()), (12, "n8", "Also found"));
        let rows = with_far(&near, far(), Some("n10"));
        assert_eq!(ids(&rows[10..]), ["n10", "f0"]);
        assert_eq!(with_far(&near[..2], far(), None).len(), 7);
    }

    #[test]
    fn a_command_is_found_by_the_start_of_its_words() {
        assert!(begins("Insights for Web analytics charts", "chart ins"));
        assert!(!begins("Insights for Web", "sights"));
    }
}
