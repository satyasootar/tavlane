//! Hand off: a work item, a project, or a diagram as one Markdown text an AI can start from, in any
//! tool. `get_handoff` is the one call behind the app's Hand off button, the command (`tavlane
//! handoff`), and MCP, so all three give the same text.
//!
//! The text is made of parts a caller can leave out (`only`); a part with nothing in it is not
//! listed. Linked designs are left out by themselves when the text would pass `LIMIT` words, unless
//! `full` asks for them. Links are followed one step and no further, so a circle of links ends.
//!
//! The text is made to be pasted into other programs: nothing here names the store's file or a
//! connector's settings, and a repository under the home folder is written from `~`.

use std::fmt::Write as _;

use serde_json::{Map, Value, json};

use crate::canvas;
use crate::error::CoreError;
use crate::model::{LinkKind, Priority, Project, TaskItem, TaskKind, TaskStatus};
use crate::prototype::{self, Prototype};
use crate::store::ProjectStore;

/// Above this many words the linked designs are left out, unless `full` asks for them.
const LIMIT: usize = 6000;

/// How many To Do items a project's text lists before it says how many more there are.
const LISTED: usize = 30;

/// The parts of each kind of text, in the order the app lists them, with their names there.
const TASK_PARTS: &[(&str, &str)] = &[
    ("task", "Task and checklist"),
    ("brief", "Project brief"),
    ("test", "How to test"),
    ("comments", "Open comments on designs"),
    ("designs", "Linked designs"),
    ("repo", "Repository and commit"),
];
const PROJECT_PARTS: &[(&str, &str)] = &[
    ("brief", "Project brief"),
    ("tasks", "Open tasks"),
    ("comments", "Open comments on designs"),
    ("designs", "Designs"),
    ("repo", "Repository"),
];
const DIAGRAM_PARTS: &[(&str, &str)] =
    &[("diagram", "Diagram"), ("comments", "Open comments"), ("brief", "Project brief")];
const PROTOTYPE_PARTS: &[(&str, &str)] =
    &[("prototype", "Prototype"), ("comments", "Open comments"), ("brief", "Project brief")];

/// Some lines of the text: the part they belong to (`""` is always there), the heading they go
/// under (`""` for none), and the lines.
struct Piece {
    part: &'static str,
    section: &'static str,
    text: String,
}

fn piece(part: &'static str, section: &'static str, text: impl Into<String>) -> Piece {
    Piece { part, section, text: text.into() }
}

/// A design a text names: its line in a list, its own section, and its open comments.
struct Design {
    line: String,
    heading: String,
    body: String,
    comments: Vec<String>,
}

fn words(text: &str) -> usize {
    text.split_whitespace().count()
}

/// Text on one line.
fn line(text: &str) -> String {
    text.split_whitespace().collect::<Vec<_>>().join(" ")
}

fn capital(word: &str) -> String {
    let mut letters = word.chars();
    letters.next().map(|first| first.to_uppercase().chain(letters).collect()).unwrap_or_default()
}

/// A path under the home folder, from `~`: the text is pasted elsewhere, and the user's name is in it.
fn short_path(path: &str) -> String {
    let home = std::env::var("USERPROFILE").or_else(|_| std::env::var("HOME")).unwrap_or_default();
    match path.get(..home.len()) {
        Some(start)
            if !home.is_empty() && start.eq_ignore_ascii_case(&home) && path[home.len()..].starts_with(['/', '\\']) =>
        {
            format!("~{}", &path[home.len()..])
        }
        _ => path.to_string(),
    }
}

/// `text` without the section under `heading`, and that section's lines.
fn cut(text: &str, heading: &str) -> (String, String) {
    let Some(start) = text.find(&format!("\n{heading}\n")) else { return (text.to_string(), String::new()) };
    let after = start + heading.len() + 2;
    let end = text[after..].find("\n## ").map_or(text.len(), |at| after + at);
    (format!("{}{}", &text[..start], &text[end..]), text[after..end].to_string())
}

/// Every heading one level down, for a text that goes under a heading of ours. Lines of a code
/// block are left as they are.
fn demote(text: &str) -> String {
    let mut fenced = false;
    let mut lower = String::with_capacity(text.len() + 16);
    for row in text.lines() {
        if row.trim_start().starts_with("```") {
            fenced = !fenced;
        } else if !fenced && row.starts_with('#') {
            lower.push('#');
        }
        lower.push_str(row);
        lower.push('\n');
    }
    lower
}

fn numbered(lines: &[String]) -> String {
    lines.iter().enumerate().fold(String::new(), |mut text, (index, row)| {
        let _ = writeln!(text, "{}. {row}", index + 1);
        text
    })
}

/// The pieces of the parts that are on, each heading written once.
fn write(pieces: &[Piece], on: &dyn Fn(&str) -> bool) -> String {
    let mut text = String::new();
    let mut section = "";
    let shown = |piece: &&Piece| !piece.text.trim().is_empty() && (piece.part.is_empty() || on(piece.part));
    for piece in pieces.iter().filter(shown) {
        if !piece.section.is_empty() && piece.section != section {
            let _ = writeln!(text, "\n## {}", piece.section);
        }
        section = piece.section;
        text.push_str(piece.text.trim_end());
        text.push('\n');
    }
    text
}

/// The answer: the text of the parts asked for, its size, and every part that has something in it
/// with its own size and whether it is in the text.
fn answer(
    id: &str,
    kind: &str,
    parts: &[(&'static str, &'static str)],
    pieces: &[Piece],
    args: &Map<String, Value>,
) -> Result<Value, CoreError> {
    // `only` names the parts to keep and `except` the ones to leave out; both are checked.
    let named = |argument: &str| -> Result<Option<Vec<String>>, CoreError> {
        let keys: Vec<String> = match args.get(argument) {
            None | Some(Value::Null) => return Ok(None),
            Some(Value::Array(items)) => items.iter().filter_map(Value::as_str).map(str::to_string).collect(),
            Some(Value::String(text)) => text.split(',').map(str::to_string).collect(),
            Some(_) => {
                return Err(CoreError::invalid(format!("'{argument}' takes part names, like task,brief,test.")));
            }
        };
        let keys: Vec<String> =
            keys.iter().map(|key| key.trim().to_lowercase()).filter(|key| !key.is_empty()).collect();
        if let Some(unknown) = keys.iter().find(|key| !parts.iter().any(|(known, _)| *known == key.as_str())) {
            let known: Vec<&str> = parts.iter().map(|(key, _)| *key).collect();
            return Err(CoreError::invalid(format!(
                "A {kind}'s hand-off has no part '{unknown}'. Its parts: {}.",
                known.join(", ")
            )));
        }
        Ok(Some(keys))
    };
    let only = named("only")?;
    let except = named("except")?.unwrap_or_default();
    let chosen = |key: &str| {
        only.as_ref().is_none_or(|only| only.iter().any(|named| named == key))
            && !except.iter().any(|named| named == key)
    };
    let full = args.get("full").and_then(Value::as_bool).unwrap_or(false);
    let mut markdown = write(pieces, &chosen);
    let mut left_out: Vec<&str> = Vec::new();
    let has_designs = pieces.iter().any(|piece| piece.part == "designs" && !piece.text.trim().is_empty());
    if !full && has_designs && chosen("designs") && words(&markdown) > LIMIT {
        left_out.push("designs");
        markdown = write(pieces, &|key: &str| key != "designs" && chosen(key));
    }
    let listed: Vec<Value> = parts
        .iter()
        .filter_map(|(key, name)| {
            let size: usize = pieces.iter().filter(|piece| piece.part == *key).map(|piece| words(&piece.text)).sum();
            (size > 0).then(
                || json!({ "key": key, "name": name, "words": size, "on": chosen(key) && !left_out.contains(key) }),
            )
        })
        .collect();
    let mut value = json!({ "id": id, "kind": kind, "markdown": markdown, "words": words(&markdown), "parts": listed });
    if !left_out.is_empty() {
        value["left_out"] = json!(left_out);
    }
    Ok(value)
}

// MARK: Designs

/// A diagram by its id (`WEB-C1`, or its id in the store), or one group of it: the canvas's own
/// hand-off, with its open comments taken out to go with the others.
fn diagram(store: &ProjectStore, wanted: &str, group: Option<&str>) -> Result<Design, CoreError> {
    let mut args = Map::new();
    args.insert("canvas".into(), json!(wanted));
    if let Some(group) = group {
        args.insert("group".into(), json!(group));
    }
    let read = canvas::tools::call(store, "canvas_handoff", &args)?;
    let key = read["canvas"].as_str().unwrap_or_default();
    let (text, comments) = cut(read["handoff"].as_str().unwrap_or_default(), "## Open comments");
    // `# Checkout flow (WEB-C1)`: its name, or the group's and its own.
    let title = text.lines().next().unwrap_or_default().trim_start_matches("# ");
    let name = line(title.strip_suffix(&format!(" ({key})")).unwrap_or(title));
    // Its first line is its title, which is ours to write.
    let body = text.split_once('\n').map_or("", |(_, rest)| rest).to_string();
    Ok(Design {
        line: format!("Diagram {key} {name}"),
        heading: format!("Diagram {key} {name}"),
        body,
        comments: comments.lines().filter_map(|row| row.strip_prefix("- ")).map(|row| format!("{key} {row}")).collect(),
    })
}

/// A prototype: its newest version, its state, its files by name, and its open comments.
fn prototype_design(store: &ProjectStore, project: &Project, found: &Prototype) -> Result<Design, CoreError> {
    let key = prototype::key_of(project, found);
    let name = line(&found.name);
    let versions = store.prototype_versions(found.id.clone())?;
    let newest = versions.iter().map(|version| version.number).max().unwrap_or(0);
    let shown = versions
        .iter()
        .filter(|version| version.number == newest)
        .max_by_key(|version| version.variant == found.variant);
    let mut body = String::new();
    if !found.description.trim().is_empty() {
        let _ = writeln!(body, "{}\n", found.description.trim());
    }
    if let Some(version) = shown {
        let files: Vec<&str> = version.files.iter().map(|file| file.path.as_str()).collect();
        let _ = writeln!(body, "Files: {}", files.join(", "));
        let first = files.iter().find(|path| **path == "index.html").or(files.first()).copied().unwrap_or("index.html");
        let _ = writeln!(body, "Read one with: tavlane prototype {key} --file {first}");
    }
    let comments = store
        .prototype_comments(found.id.clone())?
        .iter()
        .filter(|comment| comment.state == "open")
        .map(|comment| {
            let on = match (line(&comment.element_text), comment.selector.trim()) {
                (said, _) if !said.is_empty() => format!(" on \"{said}\""),
                (_, "") => String::new(),
                (_, selector) => format!(" on `{selector}`"),
            };
            format!("{key} #{}{on}: {}", comment.number, line(&comment.text))
        })
        .collect();
    Ok(Design {
        line: format!(
            "Prototype {key} {name}, version {newest}, {}",
            prototype::state_name(&found.state).to_lowercase()
        ),
        heading: format!("Prototype {key} {name}"),
        body,
        comments,
    })
}

/// The designs' own sections, each under a heading of ours.
fn sections(designs: &[Design]) -> String {
    designs.iter().filter(|design| !design.body.trim().is_empty()).fold(String::new(), |mut text, design| {
        let _ = write!(text, "\n## {}\n{}", design.heading, demote(design.body.trim_end()));
        text
    })
}

fn lines(designs: &[Design]) -> String {
    designs.iter().fold(String::new(), |mut text, design| {
        let _ = writeln!(text, "- {}", design.line);
        text
    })
}

fn comments(designs: &[Design]) -> String {
    numbered(&designs.iter().flat_map(|design| design.comments.iter().cloned()).collect::<Vec<_>>())
}

// MARK: A work item

/// Another work item on one line: its id, title, and lane.
fn task_line(store: &ProjectStore, id: &str) -> Result<String, CoreError> {
    let Ok(task) = crate::db::task(&store.connection(), id) else { return Ok("a work item deleted since".into()) };
    let project = crate::db::project(&store.connection(), &task.project_id)?;
    let lane = store.lanes(task.project_id.clone())?.into_iter().find(|lane| lane.id == task.lane_id);
    let place = lane.map_or(task.status.as_str().to_string(), |lane| lane.name);
    Ok(format!("{}-{} {} ({place})", project.key, task.number, line(&task.title)))
}

/// The ids of the diagrams a work item is on: those its evidence links name, then those that show it
/// as a node.
fn diagrams_of(store: &ProjectStore, task: &TaskItem, named: &[String]) -> Result<Vec<String>, CoreError> {
    let conn = store.connection();
    let mut ids: Vec<String> = named.to_vec();
    let mut statement = conn.prepare_cached(
        "SELECT id FROM canvas WHERE project_id = ?1 AND archived_at IS NULL AND instr(document, ?2) > 0 \
         ORDER BY number",
    )?;
    for id in statement.query_map([&task.project_id, &task.id], |row| row.get::<_, String>(0))? {
        let id = id?;
        if !ids.contains(&id) {
            ids.push(id);
        }
    }
    Ok(ids)
}

fn task(store: &ProjectStore, id: &str, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let task = crate::agent::task_by_key(store, id)?;
    let project = crate::db::project(&store.connection(), &task.project_id)?;
    let key = format!("{}-{}", project.key, task.number);
    let lanes = store.lanes(project.id.clone())?;
    let lane = lanes.iter().find(|lane| lane.id == task.lane_id);

    let mut head = format!("# {key} {}\nProject: {} ({})\n", line(&task.title), line(&project.name), project.key);
    let mut facts = vec![format!("Status: {}.", lane.map_or(task.status.as_str(), |lane| lane.name.as_str()))];
    if task.priority != Priority::NoPriority {
        facts.push(format!("Priority: {}.", capital(task.priority.as_str())));
    }
    if task.kind != TaskKind::Task {
        facts.push(format!("Type: {}.", capital(task.kind.as_str())));
    }
    if let Some(start) = &task.start_date {
        facts.push(format!("Start: {start}."));
    }
    if let Some(due) = &task.due_date {
        facts.push(format!("Due: {due}."));
    }
    let _ = writeln!(head, "{}", facts.join(" "));
    let mut more = Vec::new();
    let modules = store.modules(project.id.clone())?;
    if let Some(module) = modules.iter().find(|module| Some(&module.id) == task.module_id.as_ref()) {
        more.push(format!("Module: {}.", module.name));
    }
    let labels = store.labels(project.id.clone())?;
    let named: Vec<&str> =
        labels.iter().filter(|label| task.label_ids.contains(&label.id)).map(|label| label.name.as_str()).collect();
    if !named.is_empty() {
        more.push(format!("Labels: {}.", named.join(", ")));
    }
    if !more.is_empty() {
        let _ = writeln!(head, "{}", more.join(" "));
    }

    let mut repo = String::new();
    if let Some(path) = store.project_repository(project.id.clone())?.filter(|path| !path.trim().is_empty()) {
        let _ = writeln!(repo, "Repository: {}", short_path(&path));
    }
    if let Some(commit) = &task.commit_id {
        let date = task.commit_date.as_ref().map(|date| format!(" ({date})")).unwrap_or_default();
        let _ = writeln!(repo, "Commit: {commit}{date}");
    }

    let mut body = task.notes.trim().to_string();
    let pictures = store.attachments(task.id.clone())?;
    if !pictures.is_empty() {
        if !body.is_empty() {
            body.push_str("\n\n");
        }
        body.push_str("Pictures:\n");
        for picture in &pictures {
            let _ = writeln!(body, "- {}", picture.path);
        }
    }

    // Links, one step from this item: what is on the other end is named, and its own links are not read.
    let mut linked = String::new();
    let mut named_diagrams: Vec<String> = Vec::new();
    for link in store.item_links(Some(task.id.clone()))? {
        let outgoing = link.source_item == task.id;
        if link.kind == LinkKind::Evidence {
            let target = link.target_ref.clone().unwrap_or_default();
            let found = canvas::tools::find(&store.connection(), &target).ok();
            match found.filter(|(canvas, _)| canvas.archived_at.is_none()) {
                Some((canvas, _)) => named_diagrams.push(canvas.id),
                None => {
                    let _ = writeln!(linked, "- Evidence: {}", line(&target));
                }
            }
            continue;
        }
        let other = if outgoing { link.target_item.clone().unwrap_or_default() } else { link.source_item.clone() };
        if other.is_empty() || other == task.id {
            continue;
        }
        let relation = match (link.kind, outgoing) {
            (LinkKind::Blocks, true) => "Blocks",
            (LinkKind::Blocks, false) => "Blocked by",
            _ => "Relates to",
        };
        let _ = writeln!(linked, "- {relation} {}", task_line(store, &other)?);
    }

    let mut designs = Vec::new();
    for canvas in diagrams_of(store, &task, &named_diagrams)? {
        designs.push(diagram(store, &canvas, None)?);
    }
    for found in store.prototypes(project.id.clone(), false)? {
        if found.task_id.as_deref() == Some(task.id.as_str()) {
            designs.push(prototype_design(store, &project, &found)?);
        }
    }

    // Finished work goes to the lane where it is looked at: the last In Progress lane, when the
    // project has one after its first. Otherwise, and from that lane, it is done.
    let review = lanes.iter().filter(|lane| lane.status == TaskStatus::Doing).skip(1).last();
    let finish = match review {
        _ if task.status == TaskStatus::Done => String::new(),
        Some(lane) if lane.id != task.lane_id => {
            format!("Move the task to {0} with: tavlane move {key} \"{0}\"", lane.name)
        }
        _ => format!("Move the task to Done with: tavlane done {key}"),
    };

    let pieces = [
        piece("", "", head),
        piece("repo", "", repo),
        piece("task", "Task", body),
        piece("test", "How to test", task.how_to_test.trim()),
        piece("brief", "Project brief", project.notes.trim()),
        piece("task", "Linked", linked),
        piece("designs", "Linked", lines(&designs)),
        piece("designs", "", sections(&designs)),
        piece("comments", "Open comments", comments(&designs)),
        piece("task", "When you finish", finish),
    ];
    answer(&key, "task", TASK_PARTS, &pieces, args)
}

// MARK: A project

fn project(store: &ProjectStore, id: &str, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let project = crate::agent::project_by_key(store, id)?;
    let lanes = store.lanes(project.id.clone())?;
    let mut tasks = store.tasks(project.id.clone())?;
    // With `module`, the same text about that one part of the project.
    let module = match args.get("module").and_then(Value::as_str).map(str::trim).filter(|name| !name.is_empty()) {
        None => None,
        Some(name) => {
            let modules = store.modules(project.id.clone())?;
            let found = modules.iter().find(|module| module.name.eq_ignore_ascii_case(name)).cloned();
            Some(found.ok_or_else(|| {
                let known: Vec<&str> = modules.iter().map(|module| module.name.as_str()).collect();
                CoreError::invalid(format!(
                    "No module '{name}' in {}. Modules: {}.",
                    project.key,
                    if known.is_empty() { "none yet".to_string() } else { known.join(", ") }
                ))
            })?)
        }
    };
    if let Some(module) = &module {
        tasks.retain(|task| task.module_id.as_deref() == Some(module.id.as_str()));
    }
    let title = match &module {
        Some(module) => format!("{}, a part of {}", line(&module.name), line(&project.name)),
        None => line(&project.name),
    };
    let only = module.as_ref().map_or(String::new(), |module| format!(" --module \"{}\"", line(&module.name)));
    let count = |status: TaskStatus| tasks.iter().filter(|task| task.status == status).count();
    let head = format!(
        "# {} ({})\nTasks: {} in progress, {} to do, {} in the backlog, {} done.\n",
        title,
        project.key,
        count(TaskStatus::Doing),
        count(TaskStatus::Todo),
        count(TaskStatus::Backlog),
        count(TaskStatus::Done)
    );
    let repo = match store.project_repository(project.id.clone())?.filter(|path| !path.trim().is_empty()) {
        Some(path) => format!("Repository: {}\n", short_path(&path)),
        None => String::new(),
    };

    // Open work in board order: every item being worked on, and the first of To Do.
    let row = |task: &TaskItem, lane: Option<&str>| {
        let mut about: Vec<String> = lane.map(str::to_string).into_iter().collect();
        if task.priority != Priority::NoPriority {
            about.push(capital(task.priority.as_str()));
        }
        if let Some(due) = &task.due_date {
            about.push(format!("due {due}"));
        }
        if !task.agent.is_empty() && !task.agent_session.as_str().is_empty() {
            about.push(format!("{} is {}", task.agent, task.agent_session.as_str()));
        }
        let about = if about.is_empty() { String::new() } else { format!(" ({})", about.join(", ")) };
        format!("- {}-{} {}{about}\n", project.key, task.number, line(&task.title))
    };
    let in_lanes = |status: TaskStatus| {
        let mut found = Vec::new();
        for lane in lanes.iter().filter(|lane| lane.status == status) {
            found.extend(tasks.iter().filter(|task| task.lane_id == lane.id).map(|task| (task, lane.name.as_str())));
        }
        found
    };
    let doing: String = in_lanes(TaskStatus::Doing).into_iter().map(|(task, lane)| row(task, Some(lane))).collect();
    let waiting = count(TaskStatus::Todo);
    let mut todo: String =
        in_lanes(TaskStatus::Todo).into_iter().take(LISTED).map(|(task, _)| row(task, None)).collect();
    if waiting > LISTED {
        let _ = writeln!(todo, "- and {} more: tavlane tasks {} --status todo{only}", waiting - LISTED, project.key);
    }
    let start = match waiting {
        0 => String::new(),
        _ => format!("Take the top task with: tavlane claim {}{only} --agent <your name>", project.key),
    };

    // Designs are named, not written out: a project may have many. Their open comments are read.
    let mut designs = Vec::new();
    let canvases = canvas::list(&store.connection(), &project.id, false)?;
    for found in &canvases {
        let mut design = match found.open_comments {
            0 => Design { line: String::new(), heading: String::new(), body: String::new(), comments: Vec::new() },
            _ => diagram(store, &found.id, None)?,
        };
        design.line = format!("Diagram {}-C{} {}, {} nodes", project.key, found.number, line(&found.name), found.nodes);
        designs.push(design);
    }
    for found in store.prototypes(project.id.clone(), false)? {
        designs.push(prototype_design(store, &project, &found)?);
    }

    let pieces = [
        piece("", "", head),
        piece("repo", "", repo),
        piece("brief", "", module.as_ref().map_or("", |module| module.description.trim())),
        piece("brief", "Project brief", project.notes.trim()),
        piece("tasks", "In progress", doing),
        piece("tasks", "To do", todo),
        piece("designs", "Designs", lines(&designs)),
        piece("comments", "Open comments", comments(&designs)),
        piece("tasks", "When you start", start),
    ];
    answer(&project.key, "project", PROJECT_PARTS, &pieces, args)
}

// MARK: A diagram

fn diagram_handoff(store: &ProjectStore, id: &str, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let (found, project) = canvas::tools::find(&store.connection(), id)?;
    let group = args.get("group").and_then(Value::as_str).map(str::trim).filter(|group| !group.is_empty());
    let design = diagram(store, &found.id, group)?;
    let pieces = [
        piece("", "", format!("# {}\nProject: {} ({})\n", design.heading, line(&project.name), project.key)),
        piece("diagram", "", design.body.as_str()),
        piece("comments", "Open comments", numbered(&design.comments)),
        piece("brief", "Project brief", project.notes.trim()),
    ];
    answer(&canvas::tools::canvas_key(&project, &found), "diagram", DIAGRAM_PARTS, &pieces, args)
}

// MARK: A prototype

/// What to change on a prototype, or, once it is approved, what to build from it.
fn prototype_handoff(store: &ProjectStore, id: &str, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let (project, found) = prototype::find(store, id)?;
    let key = prototype::key_of(&project, &found);
    let design = prototype_design(store, &project, &found)?;
    let mut state = format!("Version {}", found.version);
    if !found.variant.is_empty() {
        let _ = write!(state, ", option {}", found.variant);
    }
    let mut body = design.body.trim_end().to_string();
    let values = prototype::tweaks_in_words(&found.tweaks);
    if !values.is_empty() {
        let _ = write!(body, "\n\nValues set by hand: {values}. Keep them.");
    }
    if let Some(task) = &found.task_id {
        let _ = write!(body, "\n\nIt is for {}", task_line(store, task)?);
    }
    let finish = match found.state.as_str() {
        "approved" => format!("It is approved. Everything to build it from: tavlane prototype-handoff {key}"),
        _ => format!(
            "Save what you changed as a new version: tavlane prototype-save {key} --folder <folder>\n\
             Then answer each comment: tavlane prototype-resolve {key} <number> --reply \"what you did\""
        ),
    };
    let head = format!(
        "# {}\nProject: {} ({})\n{state}, {}.\n",
        design.heading,
        line(&project.name),
        project.key,
        prototype::state_name(&found.state).to_lowercase()
    );
    let pieces = [
        piece("", "", head),
        piece("prototype", "Prototype", body),
        piece("comments", "Open comments", comments(std::slice::from_ref(&design))),
        piece("brief", "Project brief", project.notes.trim()),
        piece("prototype", "When you finish", finish),
    ];
    answer(&key, "prototype", PROTOTYPE_PARTS, &pieces, args)
}

/// `get_handoff`: the text for a work item (`WEB-12`), a project (`WEB`), a diagram (`WEB-C1`), or
/// a prototype (`WEB-P3`).
pub(crate) fn call(store: &ProjectStore, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let id = args.get("id").and_then(Value::as_str).map(str::trim).filter(|id| !id.is_empty()).ok_or_else(|| {
        CoreError::invalid(
            "'id' is required: a work item (WEB-12), a project (WEB), a diagram (WEB-C1), or a prototype (WEB-P3).",
        )
    })?;
    let tail = id.rsplit_once('-').map_or("", |(_, tail)| tail);
    let digits = |text: &str| !text.is_empty() && text.bytes().all(|byte| byte.is_ascii_digit());
    if args.get("module").is_some_and(|module| !module.is_null())
        && tail != id
        && (digits(tail) || tail.len() > 1 && digits(&tail[1..]))
    {
        return Err(CoreError::invalid("'module' goes with a project (WEB), not with one item in it."));
    }
    let lettered = |letters: [char; 2]| tail.strip_prefix(letters).is_some_and(digits);
    if args.get("group").is_some_and(|group| !group.is_null()) && !lettered(['C', 'c']) {
        return Err(CoreError::invalid("'group' goes with a diagram (WEB-C1): one group node of it."));
    }
    if digits(tail) {
        task(store, id, args)
    } else if lettered(['C', 'c']) {
        diagram_handoff(store, id, args)
    } else if lettered(['P', 'p']) {
        prototype_handoff(store, id, args)
    } else {
        project(store, id, args)
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use super::*;
    use crate::agent;
    use crate::store::IN_MEMORY;

    fn store() -> Arc<ProjectStore> {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        store.update_project(Project { key: "WEB".into(), notes: "A site about me.".into(), ..project }).unwrap();
        store
    }

    fn run(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Value {
        agent::call(store, tool, &args).unwrap()
    }

    fn text(store: &Arc<ProjectStore>, args: Value) -> String {
        run(store, "get_handoff", args)["markdown"].as_str().unwrap().to_string()
    }

    #[test]
    fn an_empty_task_is_its_head_and_what_to_do_when_done() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Write the About page" }));
        let read = run(&store, "get_handoff", json!({ "id": "WEB-1", "only": ["task"] }));
        assert_eq!(
            read["markdown"],
            "# WEB-1 Write the About page\nProject: Website (WEB)\nStatus: To Do.\n\n## When you finish\nMove the \
             task to Done with: tavlane done WEB-1\n"
        );
        // Parts with nothing in them are not listed: no test steps, no designs, no repository.
        let keys: Vec<&str> =
            read["parts"].as_array().unwrap().iter().map(|part| part["key"].as_str().unwrap()).collect();
        assert_eq!(keys, ["task", "brief"]);
        assert_eq!(read["words"], words(read["markdown"].as_str().unwrap()));
    }

    #[test]
    fn each_part_alone_and_all_of_them_in_order() {
        let store = store();
        run(
            &store,
            "create_task",
            json!({ "project": "WEB", "title": "About", "notes": "Say who I am.\n\n- [ ] Photo", "priority": "high",
                    "how_to_test": "- [ ] Open /about", "due": "2026-12-24" }),
        );
        let all = text(&store, json!({ "id": "WEB-1" }));
        let order = [
            "# WEB-1 About",
            "Status: To Do. Priority: High. Due: 2026-12-24.",
            "## Task",
            "## How to test",
            "## Project brief",
            "## When you finish",
        ];
        let places: Vec<usize> =
            order.iter().map(|part| all.find(part).unwrap_or_else(|| panic!("{part}: {all}"))).collect();
        assert!(places.windows(2).all(|pair| pair[0] < pair[1]), "{all}");

        let task = text(&store, json!({ "id": "WEB-1", "only": "task" }));
        assert!(task.contains("- [ ] Photo") && !task.contains("## How to test") && !task.contains("A site about me"));
        let test = text(&store, json!({ "id": "WEB-1", "only": "test" }));
        assert!(test.contains("- [ ] Open /about") && !test.contains("## Task") && !test.contains("When you finish"));
        let brief = text(&store, json!({ "id": "WEB-1", "only": ["brief"] }));
        assert!(brief.contains("## Project brief\nA site about me.") && !brief.contains("Photo"));
        // The head is always there, and a part that isn't one is refused with the real ones.
        assert!(brief.starts_with("# WEB-1 About\nProject: Website (WEB)\n"));
        let error = agent::call(&store, "get_handoff", &json!({ "id": "WEB-1", "only": "notes" })).unwrap_err();
        assert!(error.to_string().contains("task, brief, test"), "{error}");
    }

    #[test]
    fn a_circle_of_links_is_followed_one_step() {
        let store = store();
        for title in ["One", "Two", "Three"] {
            run(&store, "create_task", json!({ "project": "WEB", "title": title }));
        }
        run(&store, "link_task", json!({ "id": "WEB-1", "kind": "blocks", "target": "WEB-2" }));
        run(&store, "link_task", json!({ "id": "WEB-2", "kind": "blocks", "target": "WEB-3" }));
        // The store refuses a circle of blocks, so the way back is another kind.
        run(&store, "link_task", json!({ "id": "WEB-3", "kind": "relates", "target": "WEB-1" }));
        run(&store, "link_task", json!({ "id": "WEB-1", "kind": "evidence", "target": "https://example.com/brief" }));
        let one = text(&store, json!({ "id": "WEB-1" }));
        assert!(one.contains("## Linked\n- Blocks WEB-2 Two (To Do)\n"), "{one}");
        assert!(
            one.contains("- Relates to WEB-3 Three (To Do)\n")
                && one.contains("- Evidence: https://example.com/brief\n")
        );
        // What WEB-2 blocks is WEB-2's to say.
        assert_eq!(one.matches("WEB-3").count(), 1, "{one}");
    }

    #[test]
    fn code_blocks_in_the_text_stay_as_written() {
        let store = store();
        let notes = "Run it:\n\n```sh\n# not a heading\n## When you finish\ncargo test\n```";
        run(&store, "create_task", json!({ "project": "WEB", "title": "Fences", "notes": notes }));
        let all = text(&store, json!({ "id": "WEB-1" }));
        assert!(all.contains(&format!("## Task\n{notes}\n")), "{all}");
        assert!(all.ends_with("tavlane done WEB-1\n"));
        assert_eq!(demote("## A\n```\n# b\n```\ntext\n"), "### A\n```\n# b\n```\ntext\n");
        assert_eq!(
            cut("# T\n\n## A\n\none\n\n## B\n\ntwo\n", "## A"),
            ("# T\n\n## B\n\ntwo\n".into(), "\none\n".into())
        );
    }

    #[test]
    fn a_diagram_the_task_is_on_is_written_out_and_left_out_when_long() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "About" }));
        run(
            &store,
            "create_canvas",
            json!({ "project": "WEB", "name": "Flow", "nodes": [
                { "id": "start", "type": "shape", "text": "Start" }, { "id": "item", "type": "task", "task": "WEB-1" }] }),
        );
        run(&store, "add_canvas_comment", json!({ "canvas": "WEB-C1", "text": "Shorter.", "on": "start" }));
        let read = run(&store, "get_handoff", json!({ "id": "WEB-1" }));
        let all = read["markdown"].as_str().unwrap();
        assert!(all.contains("## Linked\n- Diagram WEB-C1 Flow\n\n## Diagram WEB-C1 Flow\n\n### Outline\n"), "{all}");
        assert!(all.contains("## Open comments\n1. WEB-C1 #1 on `start` (Start), by "), "{all}");
        assert_eq!(all.matches("Shorter.").count(), 1, "{all}");
        let without = text(&store, json!({ "id": "WEB-1", "only": "task,comments" }));
        assert!(!without.contains("Diagram WEB-C1") && without.contains("Shorter."), "{without}");
        assert_eq!(text(&store, json!({ "id": "WEB-1", "except": ["designs", "brief"] })), without);

        // The diagram's own text has the same parts.
        let diagram = run(&store, "get_handoff", json!({ "id": "WEB-C1" }));
        assert!(
            diagram["markdown"]
                .as_str()
                .unwrap()
                .starts_with("# Diagram WEB-C1 Flow\nProject: Website (WEB)\n\n## Outline\n")
        );
        assert_eq!(diagram["kind"], "diagram");

        // Past the limit the designs go first, and the answer says so; `full` keeps them.
        let nodes: Vec<Value> = (0..1300)
            .map(|index| json!({ "id": format!("n{index}"), "type": "shape", "text": "one two three four five" }))
            .chain([json!({ "id": "item", "type": "task", "task": "WEB-1" })])
            .collect();
        run(&store, "create_canvas", json!({ "project": "WEB", "name": "Big", "nodes": nodes }));
        let short = run(&store, "get_handoff", json!({ "id": "WEB-1" }));
        assert_eq!(short["left_out"], json!(["designs"]));
        assert!(short["words"].as_u64().unwrap() < 200, "{}", short["words"]);
        let designs = short["parts"].as_array().unwrap().iter().find(|part| part["key"] == "designs").unwrap();
        assert!(designs["on"] == false && designs["words"].as_u64().unwrap() > LIMIT as u64);
        let whole = run(&store, "get_handoff", json!({ "id": "WEB-1", "full": true }));
        assert!(whole.get("left_out").is_none() && whole["words"].as_u64().unwrap() > LIMIT as u64);
    }

    #[test]
    fn a_project_with_500_tasks_stays_short() {
        let store = store();
        let tasks: Vec<Value> =
            (0..500).map(|index| json!({ "title": format!("Task number {index}"), "status": "todo" })).collect();
        run(&store, "create_tasks", json!({ "project": "WEB", "tasks": tasks }));
        run(&store, "update_task", json!({ "id": "WEB-2", "status": "doing", "priority": "urgent" }));
        let read = run(&store, "get_handoff", json!({ "id": "WEB" }));
        let all = read["markdown"].as_str().unwrap();
        assert!(
            all.starts_with("# Website (WEB)\nTasks: 1 in progress, 499 to do, 0 in the backlog, 0 done.\n"),
            "{all}"
        );
        assert!(all.contains("## In progress\n- WEB-2 Task number 1 (In Progress, Urgent)\n"), "{all}");
        assert!(all.contains("- and 469 more: tavlane tasks WEB --status todo\n"), "{all}");
        assert!(all.ends_with("tavlane claim WEB --agent <your name>\n"));
        assert!(read["words"].as_u64().unwrap() < 400, "{}", read["words"]);
        // One module: its description, its own tasks, and a claim that stays in it.
        run(
            &store,
            "create_module",
            json!({ "project": "WEB", "name": "Launch", "description": "What must be true." }),
        );
        run(&store, "update_task", json!({ "id": "WEB-3", "module": "Launch" }));
        let part = text(&store, json!({ "id": "WEB", "module": "launch" }));
        assert!(part.starts_with("# Launch, a part of Website (WEB)\nTasks: 0 in progress, 1 to do,"), "{part}");
        assert!(
            part.contains("What must be true.") && part.contains("- WEB-3 ") && !part.contains("- WEB-4 "),
            "{part}"
        );
        assert!(part.ends_with("tavlane claim WEB --module \"Launch\" --agent <your name>\n"), "{part}");
        for wrong in [json!({ "id": "WEB", "module": "Blog" }), json!({ "id": "WEB-3", "module": "Launch" })] {
            assert!(agent::call(&store, "get_handoff", &wrong).is_err());
        }
        // The command takes the same call, and its parts by name.
        let words: Vec<String> = ["handoff", "WEB", "--only", "brief"].iter().map(|word| word.to_string()).collect();
        let agent::Command::Tool(tool, args) = agent::parse_command(&words).unwrap() else { panic!("not a tool") };
        assert_eq!(
            run(&store, tool, args)["markdown"],
            "# Website (WEB)\nTasks: 1 in progress, 499 to do, 0 in the backlog, 0 done.\n\n## Project brief\nA site about me.\n"
        );
    }
}
