//! What a task is linked to, and the list a link is picked from, for the task panel and the full page.
//! The same as the Windows app's `TaskLinks`.

use std::cell::Cell;
use std::rc::Rc;

use gtk::prelude::*;
use gtk4 as gtk;
use serde_json::{Value, json};
use tavlane_core::{ItemLink, LinkKind, TaskItem, TaskStatus, ffi};

use crate::ui::{self, Glyph};
use crate::{A, history, markdown, pages, picks, toasts};

/// One linked thing. `state` is what it is to the task; `late` marks an open task this one waits for.
pub struct Linked {
    pub glyph: Glyph,
    pub name: String,
    pub state: String,
    pub late: bool,
    pub to: To,
    /// A prototype has none: that link is the prototype's own.
    pub link: Option<ItemLink>,
}

pub enum To {
    Task(Box<TaskItem>),
    Web(String),
    /// A diagram page or a prototype, by the id people see.
    Design(String),
    Nothing,
}

/// The answer of a call of the C ABI's table, or null when it was refused.
pub fn read(app: &A, method: &str, arguments: &Value) -> Value {
    ffi::call(&app.store, method, arguments)["ok"].take()
}

fn prototypes(app: &A, project: &str) -> Vec<Value> {
    let all = read(app, "prototypes", &json!({ "project_id": project }));
    all.as_array().cloned().unwrap_or_default()
}

fn canvases(app: &A) -> Vec<Value> {
    let Some(key) = app.project().map(|p| p.key) else { return Vec::new() };
    let all = read(app, "canvas", &json!({ "tool": "list_canvases", "args": { "project": key } }));
    all.as_array().cloned().unwrap_or_default()
}

fn words(value: &Value) -> String {
    value.as_str().unwrap_or_default().to_string()
}

pub fn of(app: &A, task: &TaskItem) -> Vec<Linked> {
    let key = app.project().map(|p| p.key).unwrap_or_default();
    let mut all: Vec<Linked> = prototypes(app, &task.project_id)
        .iter()
        .filter(|one| one["task_id"] == json!(task.id))
        .map(|one| Linked {
            glyph: Glyph::Icon("prototypes"),
            name: words(&one["name"]),
            state: format!(
                "Prototype, {}",
                if one["state"] == "review" { "in review".into() } else { words(&one["state"]) }
            ),
            late: false,
            to: To::Design(format!("{key}-P{}", one["number"])),
            link: None,
        })
        .collect();
    let links = app.store.item_links(Some(task.id.clone())).unwrap_or_default();
    let pages = if links.iter().any(|link| link.kind == LinkKind::Evidence) { canvases(app) } else { Vec::new() };
    for link in links {
        if link.kind == LinkKind::Evidence {
            let target = link.target_ref.clone().unwrap_or_default();
            // A diagram is linked by its id (`WEB-C1`) as the link's text.
            let page = pages.iter().find(|page| page["id"] == json!(target));
            all.push(match page {
                Some(page) => Linked {
                    glyph: Glyph::Icon("canvas"),
                    name: words(&page["name"]),
                    state: match page["items"].as_i64().or(page["nodes"].as_i64()).unwrap_or(0) {
                        0 => "Diagram".into(),
                        count => format!("Diagram, {}", history::counted(count, "shape")),
                    },
                    late: false,
                    to: To::Design(target),
                    link: Some(link),
                },
                None => Linked {
                    glyph: Glyph::Icon("globe"),
                    name: target.clone(),
                    state: "Link".into(),
                    late: false,
                    to: To::Web(target),
                    link: Some(link),
                },
            });
            continue;
        }
        let out = link.source_item == task.id;
        let other = if out { link.target_item.clone().unwrap_or_default() } else { link.source_item.clone() };
        let found = app.task(&other).or_else(|| app.store.task(other.clone()).ok().flatten());
        let waits = link.kind == LinkKind::Blocks && !out;
        let state = match link.kind {
            LinkKind::Relates => "Relates to",
            _ if waits => "Blocked by",
            _ => "Blocks",
        };
        let s = app.st.borrow();
        let ring = found.as_ref().map(|other| {
            let lane = s.lanes.iter().find(|lane| lane.id == other.lane_id);
            lane.map_or(Glyph::Status(other.status, false), |lane| ui::lane_ring(&s.lanes, lane))
        });
        all.push(Linked {
            glyph: ring.unwrap_or(Glyph::Icon("link")),
            name: found.as_ref().map_or(other, |other| {
                let key = s.projects.iter().find(|p| p.id == other.project_id).map_or("", |p| p.key.as_str());
                format!("{} {}", pages::task_id(key, other), other.title)
            }),
            state: state.into(),
            late: waits && found.as_ref().is_some_and(|other| other.status != TaskStatus::Done),
            to: found.map_or(To::Nothing, |other| To::Task(Box::new(other))),
            link: Some(link),
        });
    }
    all
}

/// Takes a link away, with Undo.
pub fn remove(app: &A, link: ItemLink) {
    if app.act(app.store.delete_item_link(link.id.clone())).is_none() {
        return;
    }
    let a = app.clone();
    let undo = move || {
        let link = link.clone();
        a.act(a.store.create_item_link(link.source_item, link.kind, link.target_item, link.target_ref));
    };
    toasts::show(app, "Link removed", Some(Box::new(undo)));
}

/// Links a task to another one or to a text, with Undo.
pub fn add(app: &A, from: &str, kind: LinkKind, to: Option<String>, text: Option<String>, says: &str) {
    let Some(link) = app.act(app.store.create_item_link(from.to_string(), kind, to, text)) else { return };
    let a = app.clone();
    toasts::show(
        app,
        says,
        Some(Box::new(move || {
            a.act(a.store.delete_item_link(link.id.clone()));
        })),
    );
}

/// A typed web address, with `https://` where it was left out.
fn web(words: &str) -> Option<String> {
    let words = words.trim();
    let whole = words.starts_with("https://") || words.starts_with("http://");
    let bare = words.split_once('.').is_some_and(|(name, rest)| !name.is_empty() && rest.len() > 1);
    match () {
        _ if words.contains(char::is_whitespace) => None,
        _ if whole => Some(words.to_string()),
        _ if bare => Some(format!("https://{words}")),
        _ => None,
    }
}

/// The project's other tasks, its prototypes, and its diagrams, found by name or id: a pick links them
/// at once. The words at the top say what the link is; a web address is typed or pasted.
pub fn pick(app: &A, id: &str, at: &impl IsA<gtk::Widget>, then: Rc<dyn Fn()>) {
    let Some((task, project)) = app.task(id).zip(app.project()) else { return };
    let links = app.store.item_links(Some(task.id.clone())).unwrap_or_default();
    let taken: Vec<String> = links
        .into_iter()
        .flat_map(|link| [Some(link.source_item), link.target_item, link.target_ref])
        .flatten()
        .collect();
    let kind = Rc::new(Cell::new(0));
    let head = ui::hbox(2);
    let ways: Vec<gtk::Button> = ["Relates to", "Blocks", "Waits for"]
        .into_iter()
        .map(|name| ui::text_button(name, "pill tab", || {}))
        .collect();
    for (index, way) in ways.iter().enumerate() {
        let (kind, all) = (kind.clone(), ways.clone());
        way.connect_clicked(move |_| {
            kind.set(index);
            all.iter().enumerate().for_each(|(at, way)| match at == index {
                true => way.add_css_class("ob-on"),
                false => way.remove_css_class("ob-on"),
            });
        });
        head.append(way);
    }
    ways[0].add_css_class("ob-on");

    let mut rows = Vec::new();
    let mut others: Vec<TaskItem> = app.st.borrow().tasks.clone();
    others.retain(|other| other.id != task.id && !taken.contains(&other.id));
    // Open tasks first: a finished one is seldom what is meant.
    others.sort_by_key(|other| other.status == TaskStatus::Done);
    for other in others {
        let (a, own, kind) = (app.clone(), task.id.clone(), kind.clone());
        let (name, to) = (pages::task_id(&project.key, &other), other.id.clone());
        let glyph = {
            let s = app.st.borrow();
            let lane = s.lanes.iter().find(|lane| lane.id == other.lane_id);
            lane.map_or(Glyph::Status(other.status, false), |lane| ui::lane_ring(&s.lanes, lane))
        };
        rows.push(picks::Row::new(glyph, &other.title, &name.clone(), move || match kind.get() {
            1 => add(&a, &own, LinkKind::Blocks, Some(to.clone()), None, &format!("{name} now waits for this task")),
            2 => add(&a, &to, LinkKind::Blocks, Some(own.clone()), None, &format!("This task now waits for {name}")),
            _ => add(&a, &own, LinkKind::Relates, Some(to.clone()), None, &format!("Linked to {name}")),
        }));
    }
    for one in prototypes(app, &project.id).into_iter().filter(|one| one["task_id"] != json!(task.id)) {
        let (a, own, name) = (app.clone(), task.id.clone(), words(&one["name"]));
        rows.push(picks::Row::new(Glyph::Icon("prototypes"), &name.clone(), "Prototype", move || {
            let set = |task: &Value| json!({ "id": one["id"], "task_id": task });
            if picks::call(&a, "set_prototype_task", &set(&json!(own))) {
                let (b, back) = (a.clone(), set(&one["task_id"]));
                let undo = move || {
                    picks::call(&b, "set_prototype_task", &back);
                };
                toasts::show(&a, &format!("Linked to {name}"), Some(Box::new(undo)));
            }
        }));
    }
    for page in canvases(app).into_iter().filter(|page| !taken.contains(&words(&page["id"]))) {
        let (a, own, name) = (app.clone(), task.id.clone(), words(&page["name"]));
        rows.push(picks::Row::new(Glyph::Icon("canvas"), &name.clone(), "Diagram", move || {
            add(&a, &own, LinkKind::Evidence, None, Some(words(&page["id"])), &format!("Linked to {name}"));
        }));
    }
    let (a, own) = (app.clone(), task.id.clone());
    let other = move |typed: &str| {
        let address = web(typed)?;
        let (a, own) = (a.clone(), own.clone());
        Some(picks::Row::new(Glyph::Icon("globe"), &format!("Link {address}"), "", move || {
            add(&a, &own, LinkKind::Evidence, None, Some(address.clone()), "Link added");
        }))
    };
    picks::list(app, at, "Find, or paste a web address", Some(head.upcast()), rows, other, then);
}

/// Opens what a link leads to.
pub fn open(app: &A, to: &To, full: bool) {
    match to {
        To::Task(task) if full => app.open_page(&task.id),
        To::Task(task) => app.open_task(task),
        To::Web(address) => {
            markdown::open_address(app, address);
        }
        To::Design(id) => app.open_design(id),
        To::Nothing => {}
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_web_address_is_typed_as_it_is_said() {
        assert_eq!(super::web(" example.com/page ").as_deref(), Some("https://example.com/page"));
        assert_eq!(super::web("http://a").as_deref(), Some("http://a"));
        assert_eq!((super::web("fix the header."), super::web("WEB-12"), super::web(".x")), (None, None, None));
    }
}
