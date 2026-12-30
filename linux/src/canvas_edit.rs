//! Editing a design page. Every edit is one `update_canvas` call with operations by id, the same call an
//! agent makes, so an edit here and an agent's edit of another node are both kept. The call that takes an
//! edit back is kept for Undo. What a gesture has to know (what a press lands on, what lines up, where the
//! next step goes) is here too, without a control. The rules are the Windows app's (`CanvasEdit.cs`):
//! change them together.

use std::collections::HashMap;
use std::sync::Arc;

use serde_json::{Value, json};
use tavlane_core::ProjectStore;

use crate::canvas::{self, Area, Board, Edge, Info, Node, Point, Row, TABLE_HEAD, TABLE_ROW, at};

const MIN_WIDTH: f64 = 40.0;
const MIN_HEIGHT: f64 = 24.0;
/// The room a diagram's frame keeps around what is in it.
const INSET: f64 = 24.0;
/// A step of a flow.
const STEP: (f64, f64) = (164.0, 64.0);
const NOTE: (f64, f64) = (160.0, 104.0);

pub const SIDES: [&str; 4] = ["top", "right", "bottom", "left"];

/// A thin line that shows what a dragged node lines up with: upright at an x, or level at a y.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Guide {
    pub upright: bool,
    pub at: f64,
    pub from: f64,
    pub to: f64,
}

/// The handle a point is on, within `reach` of the middle of its side.
pub fn handle(area: Area, p: Point, reach: f64) -> Option<&'static str> {
    SIDES.into_iter().find(|side| {
        let on = canvas::anchor(area, side);
        (p.x - on.x).abs() <= reach && (p.y - on.y).abs() <= reach
    })
}

/// Whether a point is on the resize corner of a box: its bottom right.
pub fn corner(area: Area, p: Point, reach: f64) -> bool {
    (p.x - area.right()).abs() <= reach && (p.y - area.bottom()).abs() <= reach
}

/// What a flow's steps are: they have an arrow at each side that adds the next one.
pub fn has_next(node: &Node) -> bool {
    matches!(node.kind.as_str(), "shape" | "task" | "text" | "table")
}

/// Where the arrow that adds the next step is, `away` from the middle of a side.
pub fn next_at(area: Area, side: &str, away: f64) -> Point {
    let on = canvas::anchor(area, side);
    match side {
        "top" => at(on.x, on.y - away),
        "bottom" => at(on.x, on.y + away),
        "left" => at(on.x - away, on.y),
        _ => at(on.x + away, on.y),
    }
}

/// An arrow between two steps of a flow has corners; between tables, and to a frame or a picture, it is a curve.
fn line_between(from: &Node, to: &Node) -> &'static str {
    let step = |node: &Node| matches!(node.kind.as_str(), "shape" | "task");
    if step(from) && step(to) { "elbow" } else { "" }
}

/// The row of a table at a height on the page; none on its head and past its last row.
pub fn row_at(node: &Node, y: f64) -> Option<usize> {
    let row = ((y - node.y - TABLE_HEAD) / TABLE_ROW).floor();
    let there = node.kind == "table" && row >= 0.0 && row < node.rows.len() as f64 && y < node.area().bottom();
    there.then_some(row as usize)
}

/// Where a relation leaves a table's row: the middle of the row's end at a side.
pub fn row_anchor(node: &Node, row: usize, side: &str) -> Point {
    let x = if side == "left" { node.x } else { node.area().right() };
    at(x, node.y + TABLE_HEAD + (row as f64 + 0.5) * TABLE_ROW)
}

/// The end of a table's row a point is on: a relation is drawn from it.
pub fn row_handle(node: &Node, p: Point, reach: f64) -> Option<(usize, &'static str)> {
    let row = row_at(node, p.y)?;
    if (p.x - node.x).abs() <= reach {
        return Some((row, "left"));
    }
    ((p.x - node.area().right()).abs() <= reach).then_some((row, "right"))
}

/// The ends of an arrow drawn from one node to another. Between tables it is a relation: a key row is the
/// one of it, another column the many; without rows to tell, one to many.
pub fn ends(from: &Node, from_row: Option<usize>, to: &Node, to_row: Option<usize>) -> (&'static str, &'static str) {
    if from.kind != "table" || to.kind != "table" {
        return ("", "");
    }
    let key = |table: &Node, row: Option<usize>| row.and_then(|row| table.rows.get(row)).map(|row| row.1);
    match (key(from, from_row), key(to, to_row)) {
        (Some(true), Some(true)) => ("one", "one"),
        (Some(false), None | Some(true)) => ("many", "one"),
        _ => ("one", "many"),
    }
}

/// A box with its bottom right corner dragged to a point; never smaller than a node can be.
pub fn resized(area: Area, p: Point) -> Area {
    Area { width: (p.x - area.x).round().max(MIN_WIDTH), height: (p.y - area.y).round().max(MIN_HEIGHT), ..area }
}

/// A shape's box as another shape: a diamond and an ellipse have less room for words, so it grows about its
/// middle to the size the core gives a new one with these words, never smaller than it is.
pub fn room_for(node: &Node, shape: &str) -> Area {
    if !matches!(shape, "diamond" | "ellipse") {
        return node.area();
    }
    let lengths = || node.text.split('\n').map(|line| line.chars().count());
    let longest = lengths().max().unwrap_or(0).min(28) as f64;
    let count = lengths().map(|long| long.div_ceil(28).max(1)).sum::<usize>() as f64;
    let (width, height) = match shape {
        "diamond" => ((longest * 9.0 + 90.0).clamp(150.0, 340.0), (count * 20.0 + 60.0).max(90.0)),
        _ => ((longest * 8.0 + 64.0).clamp(130.0, 300.0), (count * 20.0 + 40.0).max(64.0)),
    };
    let (width, height) = (width.max(node.width), height.max(node.height));
    let area = node.area();
    Area::new((area.mid_x() - width / 2.0).round(), (area.mid_y() - height / 2.0).round(), width, height)
}

/// The nodes a dragged box selects: those it touches, and a group only when it is wholly inside.
pub fn marquee<'a>(nodes: impl Iterator<Item = &'a Node>, area: Area) -> Vec<String> {
    let inside =
        |one: Area| one.x >= area.x && one.y >= area.y && one.right() <= area.right() && one.bottom() <= area.bottom();
    nodes
        .filter(|node| if node.kind == "group" { inside(node.area()) } else { node.area().touches(&area) })
        .map(|node| node.id.clone())
        .collect()
}

/// How far a dragged box moves so that an edge or its middle lines up with one of the others', when one is
/// within `within`: the nearest across and the nearest up and down, each with its guide.
pub fn snap(area: Area, others: &[Area], within: f64) -> (f64, f64, Vec<Guide>) {
    // How far, the line it goes to, and whose it is.
    type Best = Option<(f64, f64, Area)>;
    let nearer = |best: &mut Best, by: f64, line: f64, other: &Area| {
        if by.abs() <= best.map_or(within, |best| within.min(best.0.abs() - 0.01)) {
            *best = Some((by, line, *other));
        }
    };
    let (mut across, mut along): (Best, Best) = (None, None);
    for other in others {
        for to in [other.x, other.mid_x(), other.right()] {
            for from in [area.x, area.mid_x(), area.right()] {
                nearer(&mut across, to - from, to, other);
            }
        }
        for to in [other.y, other.mid_y(), other.bottom()] {
            for from in [area.y, area.mid_y(), area.bottom()] {
                nearer(&mut along, to - from, to, other);
            }
        }
    }
    let (dx, dy) = (across.map_or(0.0, |best| best.0), along.map_or(0.0, |best| best.0));
    let now = area.moved(dx, dy);
    let mut guides = Vec::new();
    if let Some((_, line, other)) = across {
        let (from, to) = (now.y.min(other.y), now.bottom().max(other.bottom()));
        guides.push(Guide { upright: true, at: line, from, to });
    }
    if let Some((_, line, other)) = along {
        let (from, to) = (now.x.min(other.x), now.right().max(other.right()));
        guides.push(Guide { upright: false, at: line, from, to });
    }
    (dx, dy, guides)
}

/// The diagram a dropped shape joins: the innermost group under the middle of its box, "" for none.
pub fn joining(board: &Board, area: Area, held: &[String]) -> String {
    let mut groups =
        board.draw_order().into_iter().rev().filter(|node| node.kind == "group" && !held.contains(&node.id));
    groups.find(|group| group.area().holds(area.mid_x(), area.mid_y())).map(|g| g.id.clone()).unwrap_or_default()
}

/// Whether text is Mermaid of a kind that isn't read here (a sequence chart, a pie): by its first word, on a
/// first line with nothing else but what such a line can have.
pub fn is_unread_mermaid(text: &str) -> bool {
    const KINDS: [&str; 23] = [
        "sequenceDiagram",
        "classDiagram",
        "stateDiagram",
        "gantt",
        "pie",
        "journey",
        "gitGraph",
        "mindmap",
        "timeline",
        "quadrantChart",
        "requirementDiagram",
        "C4Context",
        "C4Container",
        "C4Component",
        "C4Dynamic",
        "C4Deployment",
        "sankey-beta",
        "xychart-beta",
        "block-beta",
        "packet-beta",
        "kanban",
        "architecture-beta",
        "zenuml",
    ];
    let mut lines = text.lines().map(str::trim).filter(|line| !line.is_empty() && !line.starts_with("%%"));
    let word = lines.next().and_then(|line| line.split([' ', ':']).next()).unwrap_or("");
    lines.next().is_some() && KINDS.contains(&word.strip_suffix("-v2").unwrap_or(word))
}

/// Whether pasted text is a web page: a prototype.
pub fn is_html(text: &str) -> bool {
    let start: String = text.trim_start().chars().take(14).collect::<String>().to_lowercase();
    start.starts_with("<!doctype html") || start.starts_with("<html")
}

/// The first of `prefix1`, `prefix2`, … that no node or arrow has, and none of `more` either.
fn fresh_id(board: &Board, prefix: &str, more: &[String]) -> String {
    (1..)
        .map(|number| format!("{prefix}{number}"))
        .find(|id| board.node(id).is_none() && board.edge(id).is_none() && !more.contains(id))
        .unwrap_or_default()
}

/// Where each node goes when they are aligned: on the outermost edge of them all, or on the middle.
pub fn aligned(nodes: &[Node], how: &str) -> Vec<(String, Point)> {
    let Some(all) = canvas::bounds(nodes) else { return Vec::new() };
    let to = |node: &Node| match how {
        "left" => at(all.x, node.y),
        "right" => at(all.right() - node.width, node.y),
        "center" => at((all.mid_x() - node.width / 2.0).round(), node.y),
        "top" => at(node.x, all.y),
        "bottom" => at(node.x, all.bottom() - node.height),
        _ => at(node.x, (all.mid_y() - node.height / 2.0).round()),
    };
    let moved = nodes.iter().map(|node| (node, to(node))).filter(|(node, p)| *p != at(node.x, node.y));
    moved.map(|(node, p)| (node.id.clone(), p)).collect()
}

/// A node's words as one text to edit: a shape's or a text's text, a group's or an image's label, and a table
/// as its name on the first line and a column a line after it, `id uuid pk`. A row that doesn't read back
/// that way has its cells parted by ` | `, and `* ` in front when it is a key row. A task and a prototype
/// have none: they show the thing itself.
pub fn text_of(node: &Node) -> Option<String> {
    Some(match node.kind.as_str() {
        "text" | "shape" => node.text.clone(),
        "group" | "image" => node.label.clone(),
        "table" => {
            let rows = node.rows.iter().map(|(cells, key)| row_text(cells, *key));
            std::iter::once(node.label.clone()).chain(rows).collect::<Vec<_>>().join("\n")
        }
        _ => return None,
    })
}

fn row_text(cells: &[String], key: bool) -> String {
    let marks = cells.iter().skip(2).map(|cell| cell.to_lowercase());
    let parts = cells.iter().take(2).cloned().chain(key.then(|| "pk".to_string())).chain(marks);
    let line = parts.filter(|part| !part.is_empty()).collect::<Vec<_>>().join(" ");
    if read_row(&line) == (cells.to_vec(), key) {
        return line;
    }
    let end = if cells.len() == 1 { " |" } else { "" };
    format!("{}{}{end}", if key { "* " } else { "" }, cells.join(" | "))
}

/// A line of an edited table as its cells: `id uuid pk`, or cells parted by `|`.
fn read_row(line: &str) -> Row {
    let line = line.trim();
    let starred = line.strip_prefix("* ");
    if starred.is_some() || line.contains('|') {
        let mut cells: Vec<String> = starred.unwrap_or(line).split('|').map(|cell| cell.trim().to_string()).collect();
        while cells.len() > 1 && cells.last().is_some_and(String::is_empty) {
            cells.pop();
        }
        return (cells, starred.is_some());
    }
    let mut words: Vec<&str> = line.split_whitespace().collect();
    let mut marks: Vec<String> = Vec::new();
    while words.len() > 1 {
        let mark = words[words.len() - 1].trim_matches(',').to_uppercase();
        if !matches!(mark.as_str(), "PK" | "FK" | "UK") {
            break;
        }
        marks.insert(0, mark);
        words.pop();
    }
    let key = marks.iter().position(|mark| mark == "PK").map(|at| marks.remove(at)).is_some();
    let mut parts = vec![words.first().unwrap_or(&"").to_string()];
    if words.len() > 1 || !marks.is_empty() {
        parts.push(words.get(1..).unwrap_or_default().join(" "));
    }
    if !marks.is_empty() {
        parts.push(marks.join(", "));
    }
    (parts, key)
}

fn row_value((cells, key): &Row) -> Value {
    if *key { json!({ "cells": cells, "key": true }) } else { json!(cells) }
}

/// The fields an edited text sets on its node, for `update_nodes`.
fn text_fields(node: &Node, text: &str) -> Value {
    let text = text.replace("\r\n", "\n").replace('\r', "\n");
    let text = text.trim();
    match node.kind.as_str() {
        "text" | "shape" => json!({ "id": node.id, "text": text }),
        "table" => {
            let mut lines = text.split('\n');
            let name = lines.next().unwrap_or("").trim().to_string();
            let rows: Vec<Value> =
                lines.filter(|line| !line.trim().is_empty()).map(|line| row_value(&read_row(line))).collect();
            json!({ "id": node.id, "label": name, "rows": rows })
        }
        _ => json!({ "id": node.id, "label": text }),
    }
}

/// The core keeps places and sizes as whole numbers.
fn whole(value: f64) -> i64 {
    value.round() as i64
}

fn placed(id: &str, area: Area) -> Value {
    json!({ "id": id, "x": whole(area.x), "y": whole(area.y), "width": whole(area.width), "height": whole(area.height) })
}

fn put(fields: &mut Value, key: &str, value: &str) {
    if !value.is_empty() {
        fields[key] = json!(value);
    }
}

/// A node as `add_nodes` takes it, to put a removed node back as it was.
fn node_fields(node: &Node) -> Value {
    let mut fields = placed(&node.id, node.area());
    fields["type"] = json!(node.kind);
    let texts = [
        ("text", &node.text),
        ("label", &node.label),
        ("color", &node.color),
        ("shape", &node.shape),
        ("image", &node.image),
        ("task", &node.task),
        ("prototype", &node.prototype),
        ("option", &node.option),
        ("mermaid", &node.mermaid),
        ("group", &node.group),
    ];
    texts.iter().for_each(|(key, value)| put(&mut fields, key, value));
    if !node.rows.is_empty() {
        fields["rows"] = node.rows.iter().map(row_value).collect();
    }
    fields
}

/// An arrow as `add_edges` takes it.
fn edge_fields(edge: &Edge) -> Value {
    let mut fields = json!({ "id": edge.id, "fromNode": edge.from, "toNode": edge.to });
    let texts = [
        ("fromSide", &edge.from_side),
        ("toSide", &edge.to_side),
        ("fromEnd", &edge.from_end),
        ("toEnd", &edge.to_end),
        ("label", &edge.label),
        ("color", &edge.color),
        ("line", &edge.line),
    ];
    texts.iter().for_each(|(key, value)| put(&mut fields, key, value));
    fields
}

/// What a shape or a text is: a shape's name, or `text`.
pub fn shape_of(node: &Node) -> &str {
    match (node.kind.as_str(), node.shape.as_str()) {
        ("text", _) => "text",
        (_, "") => "rectangle",
        (_, shape) => shape,
    }
}

/// Asks the core for one of the canvas calls agents have.
pub fn call(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Result<Value, String> {
    let mut answer = tavlane_core::ffi::call(store, "canvas", &json!({ "tool": tool, "args": args }));
    match answer.get_mut("ok") {
        Some(value) => Ok(value.take()),
        None => Err(answer["error"]["message"].as_str().unwrap_or("This can't be done.").to_string()),
    }
}

/// The project's pages in their own order.
pub fn pages(store: &Arc<ProjectStore>, project: &str) -> Vec<Info> {
    let list = call(store, "list_canvases", json!({ "project": project })).unwrap_or_default();
    list.as_array().map(|all| all.iter().map(Info::read).collect()).unwrap_or_default()
}

/// A new, empty page in a project: `Page 2`, by the first number that is free.
pub fn new_page(store: &Arc<ProjectStore>, project: &str) -> Result<String, String> {
    let taken: Vec<String> = pages(store, project).into_iter().map(|page| page.name).collect();
    let name = (1..).map(|number| format!("Page {number}")).find(|name| !taken.contains(name));
    let made = call(store, "create_canvas", json!({ "project": project, "name": name }))?;
    Ok(made["id"].as_str().unwrap_or("").to_string())
}

/// One edit: the call that takes it back and the call that makes it again. `moves` when the calls are
/// `move_canvas_nodes`, which name both pages themselves; the others are for the open one.
struct Step {
    name: String,
    undo: Value,
    redo: Value,
    moves: bool,
}

/// What `move_canvas_nodes` answers with: the nodes on their new page, and the call that puts them back.
#[derive(Clone)]
pub struct Moved {
    pub page: String,
    pub nodes: Vec<String>,
    undo: Value,
}

/// The open page with what is chosen on it, its edits, and Undo. A call that is refused leaves everything
/// as it is and says why in `refused`.
#[derive(Default)]
pub struct Editor {
    pub project: String,
    pub page: Option<String>,
    pub board: Board,
    pub chosen: Vec<String>,
    /// The chosen arrow: an arrow is chosen alone.
    pub edge: Option<String>,
    pub refused: Option<String>,
    done: Vec<Step>,
    undone: Vec<Step>,
    /// What Ctrl+X took: it stays where it is until it is pasted on another page.
    cut: Option<(String, Vec<String>)>,
}

fn ids(value: &Value) -> Vec<String> {
    let text = |id: &Value| id.as_str().map(str::to_string);
    value.as_array().map(|all| all.iter().filter_map(text).collect()).unwrap_or_default()
}

impl Editor {
    /// Opens a page: Undo belongs to one, so another starts over with nothing chosen.
    pub fn open(&mut self, store: &Arc<ProjectStore>, project: &str, page: Option<String>) {
        if self.page != page || self.project != project {
            (self.done, self.undone, self.chosen, self.edge) = Default::default();
        }
        (self.project, self.page) = (project.to_string(), page);
        self.reload(store);
    }

    /// Reads the page again. False when it is gone: deleted, or archived by an agent.
    pub fn reload(&mut self, store: &Arc<ProjectStore>) -> bool {
        let read = self.page.as_ref().and_then(|page| call(store, "get_canvas", json!({ "canvas": page })).ok());
        self.board = read.as_ref().map(Board::read).filter(|board| !board.archived).unwrap_or_default();
        if self.board.id.is_empty() {
            self.page = None;
        }
        self.keep();
        self.page.is_some()
    }

    /// What is chosen is what of it is still there.
    fn keep(&mut self) {
        let board = &self.board;
        self.chosen.retain(|id| board.node(id).is_some());
        self.edge.take_if(|id| board.edge(id).is_none());
    }

    pub fn select(&mut self, ids: impl IntoIterator<Item = String>) {
        (self.chosen, self.edge) = (ids.into_iter().collect(), None);
    }

    pub fn selected(&self) -> Vec<Node> {
        self.board.nodes.iter().filter(|node| self.chosen.contains(&node.id)).cloned().collect()
    }

    /// The one chosen node.
    pub fn only(&self) -> Option<&Node> {
        if let [id] = self.chosen.as_slice() { self.board.node(id) } else { None }
    }

    pub fn arrow(&self) -> Option<&Edge> {
        self.edge.as_ref().and_then(|id| self.board.edge(id))
    }

    pub fn undo_name(&self) -> Option<&str> {
        self.done.last().map(|step| step.name.as_str())
    }

    pub fn redo_name(&self) -> Option<&str> {
        self.undone.last().map(|step| step.name.as_str())
    }

    fn ask(&mut self, store: &Arc<ProjectStore>, tool: &str, args: Value) -> Option<Value> {
        match call(store, tool, args) {
            Ok(answer) => Some(answer),
            Err(why) => {
                self.refused = Some(why);
                None
            }
        }
    }

    fn send(&mut self, store: &Arc<ProjectStore>, call: &Value) -> Option<Value> {
        let mut args = call.clone();
        args["canvas"] = json!(self.page.as_ref()?);
        let written = self.ask(store, "update_canvas", args)?;
        self.reload(store);
        Some(written)
    }

    fn transfer(&mut self, store: &Arc<ProjectStore>, args: Value) -> Option<Moved> {
        let moved = self.ask(store, "move_canvas_nodes", args)?;
        self.reload(store);
        let page = moved["canvas"].as_str().unwrap_or("").to_string();
        Some(Moved { page, nodes: ids(&moved["nodes"]), undo: moved["undo"].clone() })
    }

    fn did(&mut self, step: Step) {
        self.done.push(step);
        if self.done.len() > 100 {
            self.done.remove(0);
        }
        self.undone.clear();
    }

    fn act(
        &mut self,
        store: &Arc<ProjectStore>,
        name: &str,
        redo: Value,
        undo: impl FnOnce(&Value) -> Value,
    ) -> Option<Value> {
        // The first thing drawn in a project without a page makes its first page.
        if self.page.is_none() {
            match new_page(store, &self.project) {
                Ok(page) => self.page = Some(page),
                Err(why) => {
                    self.refused = Some(why);
                    return None;
                }
            }
        }
        let written = self.send(store, &redo)?;
        self.did(Step { name: name.into(), undo: undo(&written), redo, moves: false });
        Some(written)
    }

    /// Takes the last edit back; false when there is none, or it is refused: such a step is dropped.
    pub fn undo(&mut self, store: &Arc<ProjectStore>) -> bool {
        let Some(mut step) = self.done.pop() else { return false };
        if step.moves {
            let Some(back) = self.transfer(store, step.undo.clone()) else { return false };
            // What takes this back is the move again.
            step.redo = back.undo;
        } else if self.send(store, &step.undo).is_none() {
            return false;
        }
        self.undone.push(step);
        true
    }

    pub fn redo(&mut self, store: &Arc<ProjectStore>) -> bool {
        let Some(mut step) = self.undone.pop() else { return false };
        if step.moves {
            let Some(again) = self.transfer(store, step.redo.clone()) else { return false };
            step.undo = again.undo;
        } else if self.send(store, &step.redo).is_none() {
            return false;
        }
        self.done.push(step);
        true
    }

    /// Adds nodes and chooses them. They are given as `add_nodes` takes them, without ids; `frames` are the
    /// frames that grow to hold them, and how they were.
    fn add(&mut self, store: &Arc<ProjectStore>, name: &str, nodes: Vec<Value>, frames: Frames) -> Vec<String> {
        let mut redo = json!({ "add_nodes": nodes });
        let mut back = json!({});
        frames.into_calls(&mut redo, &mut back);
        let grown = redo.get("update_nodes").cloned();
        let written = self.act(store, name, redo, |made| {
            back["remove_nodes"] = made["added_nodes"].clone();
            back
        });
        let Some(written) = written else { return Vec::new() };
        let made = ids(&written["added_nodes"]);
        // To make it again, add the nodes as the core saved them: with their ids, sizes, and picture.
        let saved: Vec<Value> = self.board.nodes.iter().filter(|n| made.contains(&n.id)).map(node_fields).collect();
        if let Some(step) = self.done.last_mut().filter(|_| !saved.is_empty()) {
            step.redo = json!({ "add_nodes": saved });
            if let Some(grown) = grown {
                step.redo["update_nodes"] = grown;
            }
        }
        self.select(made.clone());
        made
    }

    /// The frames that have to grow so that each box is inside its group with room to spare. A group that
    /// moves itself (`held`) stays as it is.
    fn grow(&self, inside: impl IntoIterator<Item = (String, Area)>, held: &[String]) -> Frames {
        let mut frames: Vec<(String, Area)> = Vec::new();
        for (mut group, mut inner) in inside {
            for _ in 0..64 {
                let Some(frame) = self.board.node(&group).filter(|_| !group.is_empty() && !held.contains(&group))
                else {
                    break;
                };
                let known = frames.iter().position(|(id, _)| *id == group);
                let now = known.map_or(frame.area(), |at| frames[at].1);
                let grown = now.with(&inner.grown(INSET));
                if grown == now {
                    break;
                }
                match known {
                    Some(at) => frames[at].1 = grown,
                    None => frames.push((group.clone(), grown)),
                }
                (inner, group) = (grown, frame.group.clone());
            }
        }
        let was = |id: &str| self.board.node(id).map(Node::area).unwrap_or_default();
        Frames {
            to: frames.iter().map(|(id, area)| placed(id, *area)).collect(),
            back: frames.iter().map(|(id, _)| placed(id, was(id))).collect(),
        }
    }

    /// A new node of a kind with its top left at a point; in a diagram when `group` names one, whose frame
    /// grows if it has to. `shape` is a shape's name, `note`, or a diagram's name.
    pub fn add_at(
        &mut self,
        store: &Arc<ProjectStore>,
        kind: &str,
        shape: &str,
        p: Point,
        size: Option<(f64, f64)>,
        group: &str,
    ) -> Option<String> {
        let mut node = json!({ "type": kind, "x": whole(p.x), "y": whole(p.y) });
        let size = match (kind, shape) {
            ("shape", _) => {
                node["text"] = json!("");
                put(&mut node, "shape", shape);
                size.or(Some(if shape == "diamond" { (STEP.0, 96.0) } else { STEP }))
            }
            ("text", "note") => {
                (node["text"], node["color"]) = (json!(""), json!("yellow"));
                size.or(Some(NOTE))
            }
            ("table", _) => {
                node["label"] = json!("table");
                node["rows"] = json!([{ "cells": ["id", "uuid"], "key": true }]);
                size
            }
            ("group", _) => {
                node["label"] = json!(if shape.is_empty() { "Diagram" } else { shape });
                size.or(Some((480.0, 250.0)))
            }
            _ => {
                node["text"] = json!("Text");
                size
            }
        };
        if let Some((width, height)) = size {
            (node["width"], node["height"]) =
                (json!(whole(width.max(MIN_WIDTH))), json!(whole(height.max(MIN_HEIGHT))));
        }
        put(&mut node, "group", group);
        let (width, height) = size.unwrap_or_default();
        let frames = self.grow([(group.to_string(), Area::new(p.x, p.y, width, height))], &[]);
        let name = match (kind, shape) {
            ("group", _) => "Add diagram".to_string(),
            (_, "note") => "Add note".to_string(),
            _ => format!("Add {kind}"),
        };
        self.add(store, &name, vec![node], frames).into_iter().next()
    }

    /// A picture from a file, as an image node.
    pub fn add_image(&mut self, store: &Arc<ProjectStore>, file: &str, p: Point, group: &str) -> Option<String> {
        let mut node = json!({ "type": "image", "file": file, "x": whole(p.x), "y": whole(p.y) });
        put(&mut node, "group", group);
        self.add(store, "Add image", vec![node], Frames::default()).into_iter().next()
    }

    /// Pasted text as a note without a color; the core gives it the size of its words.
    pub fn add_text(&mut self, store: &Arc<ProjectStore>, text: &str, p: Point, group: &str) -> Option<String> {
        let mut node = json!({ "type": "text", "text": text, "x": whole(p.x), "y": whole(p.y) });
        put(&mut node, "group", group);
        self.add(store, "Paste", vec![node], Frames::default()).into_iter().next()
    }

    /// A prototype (`WEB-P3`) as a frame. The same one may be on several pages.
    pub fn add_prototype(&mut self, store: &Arc<ProjectStore>, prototype: &str, p: Point) -> Option<String> {
        let node = json!({ "type": "prototype", "prototype": prototype, "x": whole(p.x), "y": whole(p.y) });
        self.add(store, "Add prototype", vec![node], Frames::default()).into_iter().next()
    }

    /// Mermaid text as nodes and arrows, placed by the core inside one group, which is chosen. With `into`,
    /// an empty diagram, the drawing takes its place.
    pub fn add_mermaid(&mut self, store: &Arc<ProjectStore>, text: &str, into: Option<&str>) -> bool {
        let empty = into.and_then(|id| self.board.node(id)).cloned();
        let mut call = json!({ "mermaid": text });
        if let Some(empty) = &empty {
            call["remove_nodes"] = json!([empty.id]);
        }
        let was = empty.clone();
        let written = self.act(store, "Paste diagram", call, |made| {
            let mut back = json!({ "remove_nodes": made["added_nodes"] });
            if let Some(empty) = &was {
                back["add_nodes"] = json!([node_fields(empty)]);
            }
            back
        });
        let Some(written) = written else { return false };
        let made = ids(&written["added_nodes"]);
        self.select(made.first().cloned());
        let Some((empty, drawn)) = empty.zip(self.only().cloned()) else { return true };
        // The core put it where there was room; it goes to where the empty one was, in the same step.
        if self.nudge(store, empty.x - drawn.x, empty.y - drawn.y) {
            self.done.pop();
            let nodes: Vec<Value> =
                self.board.nodes.iter().filter(|node| made.contains(&node.id)).map(node_fields).collect();
            let edges: Vec<Value> =
                self.board.edges.iter().filter(|edge| made.contains(&edge.from)).map(edge_fields).collect();
            if let Some(step) = self.done.last_mut() {
                step.redo = json!({ "remove_nodes": [empty.id], "add_nodes": nodes, "add_edges": edges });
            }
        }
        true
    }

    /// Moves nodes to new places, and with `join` into another group ("" is out of the one they are in). A
    /// diagram's frame grows when a shape in it goes past its edge.
    pub fn move_all(
        &mut self,
        store: &Arc<ProjectStore>,
        to: &[(String, Point)],
        join: &HashMap<String, String>,
        name: &str,
    ) -> bool {
        let moved: Vec<(&Node, Point, String)> = to
            .iter()
            .filter_map(|(id, p)| {
                let node = self.board.node(id)?;
                let group = join.get(id).unwrap_or(&node.group).clone();
                let same = whole(p.x) == whole(node.x) && whole(p.y) == whole(node.y) && group == node.group;
                (!same).then_some((node, *p, group))
            })
            .collect();
        if moved.is_empty() {
            return false;
        }
        let place = |node: &Node, p: Point, group: &str, joins: bool| {
            let mut fields = json!({ "id": node.id, "x": whole(p.x), "y": whole(p.y) });
            if joins {
                fields["group"] = json!(group);
            }
            fields
        };
        let held: Vec<String> = to.iter().map(|(id, _)| id.clone()).collect();
        let boxes = moved.iter().map(|(node, p, group)| (group.clone(), Area { x: p.x, y: p.y, ..node.area() }));
        let frames = self.grow(boxes, &held);
        let there = moved.iter().map(|(node, p, group)| place(node, *p, group, *group != node.group));
        let back =
            moved.iter().map(|(node, _, group)| place(node, at(node.x, node.y), &node.group, *group != node.group));
        let redo = json!({ "update_nodes": there.chain(frames.to).collect::<Vec<_>>() });
        let undo = json!({ "update_nodes": back.chain(frames.back).collect::<Vec<_>>() });
        self.act(store, name, redo, |_| undo).is_some()
    }

    /// Moves what is chosen, and what is inside its groups, by a step.
    pub fn nudge(&mut self, store: &Arc<ProjectStore>, dx: f64, dy: f64) -> bool {
        let ids = self.board.with_inside(&self.chosen);
        let nodes = self.board.nodes.iter().filter(|node| ids.contains(&node.id));
        let to: Vec<_> = nodes.map(|node| (node.id.clone(), at(node.x + dx, node.y + dy))).collect();
        self.move_all(store, &to, &HashMap::new(), "Move")
    }

    pub fn align(&mut self, store: &Arc<ProjectStore>, how: &str) -> bool {
        // What is in a group goes along with it.
        let to = aligned(&self.selected(), how);
        let mut all = Vec::new();
        for (id, p) in to {
            let Some(node) = self.board.node(&id) else { continue };
            let (dx, dy) = (p.x - node.x, p.y - node.y);
            for inside in self.board.with_inside(&[id]) {
                all.extend(self.board.node(&inside).map(|node| (inside.clone(), at(node.x + dx, node.y + dy))));
            }
        }
        self.move_all(store, &all, &HashMap::new(), "Align")
    }

    /// Moves nodes, what is inside them, their comments, and the arrows between them to another page, right
    /// of what is on it. An arrow to a node that stays goes.
    pub fn move_to(&mut self, store: &Arc<ProjectStore>, page: &str, nodes: Vec<String>) -> Option<Moved> {
        let from = self.page.clone().filter(|from| from != page && !nodes.is_empty())?;
        let count = nodes.len();
        let moved = self.transfer(store, json!({ "canvas": from, "to": page, "nodes": nodes }))?;
        let name = if count == 1 { "Move to page".into() } else { format!("Move {count} items to page") };
        self.did(Step { name, undo: moved.undo.clone(), redo: moved.undo.clone(), moves: true });
        Some(moved)
    }

    /// Takes one move to another page back, whatever page is open now (the Undo of its message).
    pub fn take_back(&mut self, store: &Arc<ProjectStore>, moved: &Moved) -> bool {
        match self.done.iter().position(|step| step.moves && step.undo == moved.undo) {
            Some(own) if own + 1 == self.done.len() => return self.undo(store),
            Some(own) => drop(self.done.remove(own)),
            None => {}
        }
        self.transfer(store, moved.undo.clone()).is_some()
    }

    pub fn cut(&mut self) -> bool {
        let Some(page) = self.page.clone().filter(|_| !self.chosen.is_empty()) else { return false };
        self.cut = Some((page, self.chosen.clone()));
        true
    }

    /// Moves what was cut to the open page, at a point; false when nothing is, or it is on this page.
    pub fn paste_cut(&mut self, store: &Arc<ProjectStore>, p: Point) -> bool {
        let Some(page) = self.page.clone() else { return false };
        let Some((from, nodes)) = self.cut.take_if(|(from, _)| *from != page) else { return false };
        let args = json!({ "canvas": from, "to": page, "nodes": nodes, "x": whole(p.x), "y": whole(p.y) });
        let Some(moved) = self.transfer(store, args) else { return false };
        self.did(Step { name: "Paste".into(), undo: moved.undo.clone(), redo: moved.undo, moves: true });
        self.select(moved.nodes);
        true
    }

    pub fn resize(&mut self, store: &Arc<ProjectStore>, id: &str, area: Area) -> bool {
        let Some(node) = self.board.node(id) else { return false };
        let size =
            |to: Area| json!({ "update_nodes": [{ "id": id, "width": whole(to.width), "height": whole(to.height) }] });
        let (redo, undo) = (size(area), size(node.area()));
        redo != undo && self.act(store, "Resize", redo, |_| undo).is_some()
    }

    /// Sets a node's words from its edited text (see `text_of`).
    pub fn set_text(&mut self, store: &Arc<ProjectStore>, id: &str, text: &str) -> bool {
        let Some(node) = self.board.node(id).cloned() else { return false };
        let Some(was) = text_of(&node) else { return false };
        let (mut to, mut back) = (text_fields(&node, text), text_fields(&node, &was));
        if to == back {
            return false;
        }
        let mut frames = Frames::default();
        if node.kind == "table" {
            // A table is as tall as its rows, and never narrower than they need: 8 px a character, as the
            // core counts.
            let longest = text.lines().map(|line| line.trim().chars().count()).max().unwrap_or(0) as f64;
            let rows = to["rows"].as_array().map_or(0, Vec::len).max(1) as f64;
            let area = Area {
                width: node.width.max((longest * 8.0 + 56.0).min(480.0)),
                height: TABLE_HEAD + rows * TABLE_ROW,
                ..node.area()
            };
            (to["width"], to["height"]) = (json!(whole(area.width)), json!(whole(area.height)));
            (back["width"], back["height"]) = (json!(whole(node.width)), json!(whole(node.height)));
            frames = self.grow([(node.group.clone(), area)], &[]);
        }
        let redo = json!({ "update_nodes": std::iter::once(to).chain(frames.to).collect::<Vec<_>>() });
        let undo = json!({ "update_nodes": std::iter::once(back).chain(frames.back).collect::<Vec<_>>() });
        self.act(store, "Edit text", redo, |_| undo).is_some()
    }

    /// Sets the color of the chosen nodes, or of the chosen arrow; "" is none.
    pub fn set_color(&mut self, store: &Arc<ProjectStore>, color: &str) -> bool {
        if self.edge.is_some() {
            return self.set_edge(store, "Color", |edge| Edge { color: color.into(), ..edge.clone() });
        }
        let nodes: Vec<Node> = self.selected().into_iter().filter(|node| node.color != color).collect();
        let of = |color: &dyn Fn(&Node) -> String| {
            let all = nodes.iter().map(|node| json!({ "id": node.id, "color": color(node) }));
            json!({ "update_nodes": all.collect::<Vec<_>>() })
        };
        let undo = of(&|node| node.color.clone());
        !nodes.is_empty() && self.act(store, "Color", of(&|_| color.to_string()), |_| undo).is_some()
    }

    /// Changes the chosen arrow.
    pub fn set_edge(&mut self, store: &Arc<ProjectStore>, name: &str, change: impl FnOnce(&Edge) -> Edge) -> bool {
        let Some(was) = self.arrow().cloned() else { return false };
        self.change_edge(store, name, &was, &change(&was))
    }

    fn change_edge(&mut self, store: &Arc<ProjectStore>, name: &str, was: &Edge, now: &Edge) -> bool {
        if was == now {
            return false;
        }
        let of = |edge: &Edge, other: &Edge| {
            let mut fields = json!({ "id": edge.id });
            let pairs = [
                ("fromNode", &edge.from, &other.from),
                ("toNode", &edge.to, &other.to),
                ("fromSide", &edge.from_side, &other.from_side),
                ("toSide", &edge.to_side, &other.to_side),
                ("fromEnd", &edge.from_end, &other.from_end),
                ("toEnd", &edge.to_end, &other.to_end),
                ("label", &edge.label, &other.label),
                ("color", &edge.color, &other.color),
                ("line", &edge.line, &other.line),
            ];
            for (key, value, _) in pairs.iter().filter(|(_, value, other)| value != other) {
                fields[*key] = json!(value);
            }
            json!({ "update_edges": [fields] })
        };
        let undo = of(was, now);
        self.act(store, name, of(now, was), |_| undo).is_some()
    }

    /// Joins an end of an arrow to another node, or to another side of the same one.
    pub fn reconnect(&mut self, store: &Arc<ProjectStore>, edge: &str, start: bool, node: &str, side: &str) -> bool {
        let Some(was) = self.board.edge(edge).cloned() else { return false };
        if node == if start { &was.to } else { &was.from } {
            return false;
        }
        let mut now = was.clone();
        let (end, of) = if start { (&mut now.from, &mut now.from_side) } else { (&mut now.to, &mut now.to_side) };
        (*end, *of) = (node.into(), side.into());
        self.change_edge(store, "Move arrow", &was, &now)
    }

    /// Makes a shape or a text the task it stands for: the node then shows the task as it is now. Its place,
    /// size, color, and arrows stay; Undo brings the words back.
    pub fn link_task(&mut self, store: &Arc<ProjectStore>, id: &str, task: &str) -> bool {
        let Some(node) = self.board.node(id) else { return false };
        if node.task == task || !matches!(node.kind.as_str(), "shape" | "text" | "task") {
            return false;
        }
        let or_null = |text: &str| if text.is_empty() { Value::Null } else { json!(text) };
        let back = match node.kind.as_str() {
            "task" => json!({ "id": id, "type": "task", "task": node.task }),
            kind => json!({ "id": id, "type": kind, "text": node.text, "shape": or_null(&node.shape), "task": null }),
        };
        let to = json!({ "id": id, "type": "task", "text": null, "shape": null, "task": task });
        self.act(store, "Link task", json!({ "update_nodes": [to] }), |_| json!({ "update_nodes": [back] })).is_some()
    }

    /// Makes the chosen shapes and texts another shape, or plain text. Words, place, and arrows stay.
    pub fn set_shape(&mut self, store: &Arc<ProjectStore>, shape: &str) -> bool {
        let takes = |node: &Node| matches!(node.kind.as_str(), "shape" | "text") && shape_of(node) != shape;
        let nodes: Vec<Node> = self.selected().into_iter().filter(takes).collect();
        if nodes.is_empty() {
            return false;
        }
        let of = |node: &Node, to: &str, area: Area| {
            let mut fields = placed(&node.id, area);
            fields["type"] = json!(if to == "text" { "text" } else { "shape" });
            fields["shape"] = if to == "text" { Value::Null } else { json!(to) };
            fields
        };
        // A diagram grows with a shape that no longer fits in it.
        let frames = self.grow(nodes.iter().map(|node| (node.group.clone(), room_for(node, shape))), &[]);
        let to = nodes.iter().map(|node| of(node, shape, room_for(node, shape))).chain(frames.to);
        let back = nodes.iter().map(|node| of(node, shape_of(node), node.area())).chain(frames.back);
        let (redo, undo) = (to.collect::<Vec<_>>(), back.collect::<Vec<_>>());
        self.act(store, "Shape", json!({ "update_nodes": redo }), |_| json!({ "update_nodes": undo })).is_some()
    }

    /// A new node at a point, already joined by an arrow from another: a note beside frames, a box in a
    /// diagram. One step to take back. It is chosen, and answers with its id.
    pub fn connect_new(
        &mut self,
        store: &Arc<ProjectStore>,
        from: &str,
        side: &str,
        p: Point,
        group: &str,
    ) -> Option<String> {
        // Beside a frame it is a note about it; from a step it is the next step, in a diagram or not.
        let step = self.board.node(from).is_some_and(|node| matches!(node.kind.as_str(), "shape" | "task"));
        let note = group.is_empty() && !step;
        let (width, height) = if note { NOTE } else { STEP };
        // The arrow arrives at the side it was drawn to: the point is the middle of that side.
        let (x, y) = match side {
            "left" => (p.x - width, p.y - height / 2.0),
            "top" => (p.x - width / 2.0, p.y - height),
            "bottom" => (p.x - width / 2.0, p.y),
            _ => (p.x, p.y - height / 2.0),
        };
        self.add_joined(store, from, side, Area::new(x, y, width, height), group, note)
    }

    /// Where the next step of a flow goes: at a side of a shape, as large as the step before, past what is
    /// there already.
    pub fn next_box(&self, from: &str, side: &str) -> Option<Area> {
        const GAP: f64 = 24.0;
        let node = self.board.node(from)?;
        let as_large = node.kind == "shape" && matches!(shape_of(node), "rectangle" | "rounded");
        let (width, height) = if as_large { (node.width, node.height) } else { STEP };
        let area = node.area();
        let (x, y) = match side {
            "left" => (area.x - 80.0 - width, (area.mid_y() - height / 2.0).round()),
            "top" => ((area.mid_x() - width / 2.0).round(), area.y - 56.0 - height),
            "bottom" => ((area.mid_x() - width / 2.0).round(), area.bottom() + 56.0),
            _ => (area.right() + 80.0, (area.mid_y() - height / 2.0).round()),
        };
        let mut to = Area::new(x, y, width, height);
        let there = || self.board.nodes.iter().filter(|other| other.group == node.group && other.kind != "group");
        while let Some(taken) = there().map(Node::area).find(|other| other.grown(GAP / 2.0).touches(&to)) {
            match side {
                "top" | "bottom" => to.x = taken.right() + GAP,
                _ => to.y = taken.bottom() + GAP,
            }
        }
        Some(to)
    }

    /// The next step of a flow, joined by an arrow from a side.
    pub fn add_next(&mut self, store: &Arc<ProjectStore>, from: &str, side: &str) -> Option<String> {
        let area = self.next_box(from, side)?;
        let group = self.board.node(from)?.group.clone();
        self.add_joined(store, from, side, area, &group, false)
    }

    fn add_joined(
        &mut self,
        store: &Arc<ProjectStore>,
        from: &str,
        side: &str,
        area: Area,
        group: &str,
        note: bool,
    ) -> Option<String> {
        let id = fresh_id(&self.board, "n", &[]);
        let mut node = placed(&id, area);
        (node["type"], node["text"]) = (json!(if note { "text" } else { "shape" }), json!(""));
        put(&mut node, "group", group);
        put(&mut node, "color", if note { "yellow" } else { "" });
        let mut arrow =
            json!({ "id": fresh_id(&self.board, "e", &[]), "fromNode": from, "toNode": id, "fromSide": side });
        // A flow's arrows have corners.
        let step = self.board.node(from).is_some_and(|node| matches!(node.kind.as_str(), "shape" | "task"));
        put(&mut arrow, "line", if !note && step { "elbow" } else { "" });
        let (mut redo, mut undo) =
            (json!({ "add_nodes": [node], "add_edges": [arrow] }), json!({ "remove_nodes": [id] }));
        self.grow([(group.to_string(), area)], &[]).into_calls(&mut redo, &mut undo);
        self.act(store, "Connect", redo, |_| undo)?;
        self.select([id.clone()]);
        Some(id)
    }

    /// Puts a step into an arrow: the arrow ends at it, and a new one goes on to where it went. `node` is a
    /// shape let go on the arrow, at its new place; without one a new step is made. What follows moves on
    /// when there is no room between. One step to take back; answers with the step's id.
    pub fn insert(&mut self, store: &Arc<ProjectStore>, edge: &str, node: Option<(&str, Point)>) -> Option<String> {
        const ROOM: f64 = 40.0;
        let arrow = self.board.edge(edge)?.clone();
        let (from, to) = self.board.ends(&arrow).map(|(from, to)| (from.clone(), to.clone()))?;
        let given = match node {
            Some((id, _)) if id == from.id || id == to.id => return None,
            Some((id, _)) => Some(self.board.node(id)?.clone()),
            None => None,
        };
        let (leave, _) = canvas::sides(&arrow, from.area(), to.area());
        let middle = canvas::middle(&canvas::route(&arrow, from.area(), to.area()));
        let (width, height) = given.as_ref().map_or(STEP, |node| (node.width, node.height));
        let corner = at((middle.x - width / 2.0).round(), (middle.y - height / 2.0).round());
        let corner = node.map_or(corner, |(_, p)| p);
        let mut area = Area::new(corner.x, corner.y, width, height);
        let id = given.as_ref().map_or_else(|| fresh_id(&self.board, "n", &[]), |node| node.id.clone());
        // Room for the step with an arrow at each side of it: else what comes after it moves on.
        let (mut by_x, mut by_y) = (0.0, 0.0);
        let (a, b) = (from.area(), to.area());
        if leave == "right" && b.x >= a.right() && b.x - a.right() < width + 2.0 * ROOM {
            area.x = a.right() + ROOM;
            by_x = (area.right() + ROOM - b.x).round();
        } else if leave == "bottom" && b.y >= a.bottom() && b.y - a.bottom() < height + 2.0 * ROOM {
            area.y = a.bottom() + ROOM;
            by_y = (area.bottom() + ROOM - b.y).round();
        }
        let mut after: Vec<String> = Vec::new();
        let mut waiting = if by_x != 0.0 || by_y != 0.0 { vec![to.id.clone()] } else { Vec::new() };
        while let Some(next) = waiting.pop() {
            if next == from.id || next == id || after.contains(&next) {
                continue;
            }
            // Only what lies further on: an arrow back to an earlier step doesn't take that along.
            for edge in self.board.edges.iter().filter(|edge| edge.from == next) {
                let on = self.board.node(&edge.to).is_some_and(|n| if by_x != 0.0 { n.x >= to.x } else { n.y >= to.y });
                waiting.extend(on.then(|| edge.to.clone()));
            }
            after.push(next);
        }
        let put_at = |id: &str, x: f64, y: f64| json!({ "id": id, "x": whole(x), "y": whole(y) });
        let moving: Vec<&Node> = after.iter().filter_map(|id| self.board.node(id)).collect();
        let mut places: Vec<Value> = moving.iter().map(|n| put_at(&n.id, n.x + by_x, n.y + by_y)).collect();
        let mut were: Vec<Value> = moving.iter().map(|n| put_at(&n.id, n.x, n.y)).collect();
        let boxes = moving.iter().map(|n| (n.group.clone(), n.area().moved(by_x, by_y)));
        let frames = self.grow(boxes.chain([(from.group.clone(), area)]), &after);
        let onward = json!({
            "id": fresh_id(&self.board, "e", &[]), "fromNode": id, "toNode": arrow.to, "line": arrow.line,
            "color": arrow.color, "toSide": arrow.to_side, "toEnd": arrow.to_end,
        });
        let mut redo = json!({
            "add_edges": [onward],
            "update_edges": [{ "id": arrow.id, "toNode": id, "toSide": null, "toEnd": null }],
        });
        let mut undo = json!({
            "update_edges": [{ "id": arrow.id, "toNode": arrow.to, "toSide": arrow.to_side, "toEnd": arrow.to_end }],
        });
        match &given {
            None => {
                let mut made = placed(&id, area);
                (made["type"], made["text"]) = (json!("shape"), json!(""));
                put(&mut made, "group", &from.group);
                redo["add_nodes"] = json!([made]);
                undo["remove_nodes"] = json!([id]);
            }
            Some(node) => {
                undo["remove_edges"] = json!([onward["id"]]);
                let (mut now, mut was) = (put_at(&id, area.x, area.y), put_at(&id, node.x, node.y));
                if node.group != from.group {
                    (now["group"], was["group"]) = (json!(from.group), json!(node.group));
                }
                places.push(now);
                were.push(was);
            }
        }
        places.extend(frames.to);
        were.extend(frames.back);
        if !places.is_empty() {
            (redo["update_nodes"], undo["update_nodes"]) = (json!(places), json!(were));
        }
        self.act(store, "Add a step", redo, |_| undo)?;
        self.select([id.clone()]);
        Some(id)
    }

    /// Draws an arrow between two nodes and chooses it. `from` and `to` are a node, the side the arrow is at
    /// ("" for the one that faces the other), and the row of a table, which says a relation's ends.
    pub fn connect(&mut self, store: &Arc<ProjectStore>, from: End, to: End) -> Option<String> {
        let (start, end) = (self.board.node(&from.node)?, self.board.node(&to.node)?);
        if start.id == end.id {
            return None;
        }
        let mut arrow = json!({ "fromNode": start.id, "toNode": end.id });
        let (from_end, to_end) = ends(start, from.row, end, to.row);
        let line = line_between(start, end);
        let parts =
            [("fromEnd", from_end), ("toEnd", to_end), ("line", line), ("fromSide", &from.side), ("toSide", &to.side)];
        parts.iter().for_each(|(key, value)| put(&mut arrow, key, value));
        let written = self.act(
            store,
            "Add arrow",
            json!({ "add_edges": [arrow] }),
            |made| json!({ "remove_edges": made["added_edges"] }),
        )?;
        let id = ids(&written["added_edges"]).into_iter().next()?;
        // Made again after an Undo, it keeps its id.
        arrow["id"] = json!(id);
        if let Some(step) = self.done.last_mut() {
            step.redo = json!({ "add_edges": [arrow] });
        }
        self.chosen.clear();
        self.edge = Some(id.clone());
        Some(id)
    }

    /// Removes the chosen nodes, what is inside them, and their arrows, or the chosen arrow. Undo puts all of
    /// it back. A prototype only leaves the page.
    pub fn delete(&mut self, store: &Arc<ProjectStore>) -> bool {
        if let Some(arrow) = self.arrow().cloned() {
            let back = json!({ "add_edges": [edge_fields(&arrow)] });
            return self.act(store, "Delete arrow", json!({ "remove_edges": [arrow.id] }), |_| back).is_some();
        }
        if self.chosen.is_empty() {
            return false;
        }
        let ids = self.board.with_inside(&self.chosen);
        let nodes: Vec<&Node> = self.board.nodes.iter().filter(|node| ids.contains(&node.id)).collect();
        let edges = self.board.edges.iter().filter(|edge| ids.contains(&edge.from) || ids.contains(&edge.to));
        let back = json!({
            "add_nodes": nodes.iter().map(|node| node_fields(node)).collect::<Vec<_>>(),
            "add_edges": edges.map(edge_fields).collect::<Vec<_>>(),
        });
        let gone = json!({ "remove_nodes": nodes.iter().map(|node| &node.id).collect::<Vec<_>>() });
        let name = if self.chosen.len() == 1 { "Delete".into() } else { format!("Delete {} items", self.chosen.len()) };
        self.act(store, &name, gone, |_| back).is_some()
    }

    /// Takes the chosen groups away and leaves what was in them where it is, chosen.
    pub fn ungroup(&mut self, store: &Arc<ProjectStore>) -> bool {
        let groups: Vec<Node> = self.selected().into_iter().filter(|node| node.kind == "group").collect();
        if groups.is_empty() {
            return false;
        }
        let outer = |id: &str| groups.iter().find(|group| group.id == id);
        let out = |mut group: String| {
            while let Some(next) = outer(&group) {
                group = next.group.clone();
            }
            group
        };
        let inside: Vec<&Node> =
            self.board.nodes.iter().filter(|node| outer(&node.group).is_some() && outer(&node.id).is_none()).collect();
        let edges = self.board.edges.iter().filter(|edge| outer(&edge.from).is_some() || outer(&edge.to).is_some());
        let within = |node: &Node, group: String| json!({ "id": node.id, "group": group });
        let back = json!({
            "add_nodes": groups.iter().map(node_fields).collect::<Vec<_>>(),
            "add_edges": edges.map(edge_fields).collect::<Vec<_>>(),
            "update_nodes": inside.iter().map(|node| within(node, node.group.clone())).collect::<Vec<_>>(),
        });
        let redo = json!({
            "update_nodes": inside.iter().map(|node| within(node, out(node.group.clone()))).collect::<Vec<_>>(),
            "remove_nodes": groups.iter().map(|group| &group.id).collect::<Vec<_>>(),
        });
        let left: Vec<String> = inside.iter().map(|node| node.id.clone()).collect();
        let done = self.act(store, "Ungroup", redo, |_| back).is_some();
        if done {
            self.select(left);
        }
        done
    }

    /// Copies the chosen nodes with what is inside them and the arrows between them, a step down and right,
    /// and chooses the copies.
    pub fn duplicate(&mut self, store: &Arc<ProjectStore>) -> bool {
        const BY: f64 = 32.0;
        let ids = self.board.with_inside(&self.chosen);
        let mut copies: Vec<(String, String)> = Vec::new();
        let mut made: Vec<String> = Vec::new();
        for node in self.board.nodes.iter().filter(|node| ids.contains(&node.id)) {
            let copy = fresh_id(&self.board, if node.kind == "group" { "g" } else { "n" }, &made);
            made.push(copy.clone());
            copies.push((node.id.clone(), copy));
        }
        if copies.is_empty() {
            return false;
        }
        let copy = |id: &str| copies.iter().find(|(own, _)| own == id).map(|(_, copy)| copy.clone());
        let nodes = self.board.nodes.iter().filter_map(|node| {
            let group = copy(&node.group).unwrap_or(node.group.clone());
            Some(node_fields(&Node { id: copy(&node.id)?, x: node.x + BY, y: node.y + BY, group, ..node.clone() }))
        });
        let nodes: Vec<Value> = nodes.collect();
        let mut arrows: Vec<String> = Vec::new();
        let mut edges: Vec<Value> = Vec::new();
        for edge in &self.board.edges {
            let Some((from, to)) = copy(&edge.from).zip(copy(&edge.to)) else { continue };
            let id = fresh_id(&self.board, "e", &arrows);
            arrows.push(id.clone());
            edges.push(edge_fields(&Edge { id, from, to, ..edge.clone() }));
        }
        let chosen: Vec<String> = self.chosen.iter().filter_map(|id| copy(id)).collect();
        let redo = json!({ "add_nodes": nodes, "add_edges": edges });
        let done = self.act(store, "Duplicate", redo, |_| json!({ "remove_nodes": made })).is_some();
        if done {
            self.select(chosen);
        }
        done
    }

    /// Puts a new group around the chosen nodes. A prototype and a diagram are frames of their own: only
    /// shapes go into one.
    pub fn group(&mut self, store: &Arc<ProjectStore>) -> bool {
        let nodes = self.selected();
        let Some(all) = canvas::bounds(&nodes).filter(|_| !nodes.iter().any(Node::is_frame)) else { return false };
        let id = fresh_id(&self.board, "g", &[]);
        let mut group = placed(&id, Area::new(all.x - 24.0, all.y - 48.0, all.width + 48.0, all.height + 72.0));
        (group["type"], group["label"]) = (json!("group"), json!("Diagram"));
        // The new group takes the place of the nodes in the group they shared, if they did.
        if nodes.iter().all(|node| node.group == nodes[0].group) {
            put(&mut group, "group", &nodes[0].group);
        }
        // Only the outermost of what is chosen join it: what is inside a chosen group stays there.
        let outer: Vec<&Node> = nodes.iter().filter(|node| !self.chosen.contains(&node.group)).collect();
        let to = |group: &dyn Fn(&Node) -> String| {
            outer.iter().map(|node| json!({ "id": node.id, "group": group(node) })).collect::<Vec<_>>()
        };
        let back = json!({ "update_nodes": to(&|node| node.group.clone()), "remove_nodes": [id] });
        let redo = json!({ "add_nodes": [group], "update_nodes": to(&|_| id.clone()) });
        let done = self.act(store, "Group", redo, |_| back).is_some();
        if done {
            self.select([id]);
        }
        done
    }
}

/// An end of an arrow that is drawn.
#[derive(Clone, Default, Debug, PartialEq)]
pub struct End {
    pub node: String,
    pub side: String,
    pub row: Option<usize>,
}

impl End {
    pub fn new(node: &str, side: &str, row: Option<usize>) -> End {
        End { node: node.into(), side: side.into(), row }
    }
}

/// Frames that grow with an edit, as `update_nodes` takes them, and how they were.
#[derive(Default)]
struct Frames {
    to: Vec<Value>,
    back: Vec<Value>,
}

impl Frames {
    fn into_calls(self, redo: &mut Value, undo: &mut Value) {
        if !self.to.is_empty() {
            (redo["update_nodes"], undo["update_nodes"]) = (json!(self.to), json!(self.back));
        }
    }
}

#[cfg(test)]
mod tests {

    use super::*;
    use crate::canvas::tests::node;

    fn editor() -> (Arc<ProjectStore>, Editor) {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let mut editor = Editor::default();
        editor.open(&store, &project.id, None);
        (store, editor)
    }

    fn places(editor: &Editor) -> Vec<(String, f64, f64)> {
        editor.board.nodes.iter().map(|node| (node.id.clone(), node.x, node.y)).collect()
    }

    #[test]
    fn a_press_a_drag_and_a_row_know_what_they_are_on() {
        let area = Area::new(0.0, 0.0, 100.0, 50.0);
        assert_eq!([handle(area, at(98.0, 26.0), 6.0), handle(area, at(50.0, 2.0), 6.0)], [Some("right"), Some("top")]);
        assert!(corner(area, at(103.0, 47.0), 6.0) && !corner(area, at(80.0, 47.0), 6.0));
        assert_eq!(resized(area, at(10.0, 10.0)), Area::new(0.0, 0.0, 40.0, 24.0));
        let others = [Area::new(300.0, 4.0, 100.0, 50.0)];
        let (dx, dy, guides) = snap(area.moved(195.0, 0.0), &others, 6.0);
        assert_eq!((dx, dy, guides.len()), (5.0, 4.0, 2));
        assert_eq!(snap(area, &others, 3.0), (0.0, 0.0, Vec::new()));

        let nodes = [
            node("g", (0.0, 0.0, 300.0, 300.0), "group", "", ""),
            node("a", (10.0, 10.0, 50.0, 50.0), "shape", "", "g"),
        ];
        assert_eq!(marquee(nodes.iter(), Area::new(0.0, 0.0, 40.0, 40.0)), ["a"]);
        let board = Board { nodes: nodes.to_vec(), ..Board::default() };
        assert_eq!(joining(&board, Area::new(100.0, 100.0, 50.0, 50.0), &[]), "g");
        assert_eq!(joining(&board, Area::new(280.0, 100.0, 50.0, 50.0), &[]), "");

        let rows =
            vec![(vec!["id".to_string(), "uuid".to_string()], true), (vec!["user_id".into(), "uuid".into()], false)];
        let table = Node { rows, ..node("t", (0.0, 0.0, 200.0, 88.0), "table", "", "") };
        assert_eq!([row_at(&table, 20.0), row_at(&table, 40.0), row_at(&table, 70.0)], [None, Some(0), Some(1)]);
        assert_eq!(row_handle(&table, at(199.0, 70.0), 6.0), Some((1, "right")));
        assert_eq!(ends(&table, Some(1), &table, Some(0)), ("many", "one"));
        assert_eq!(ends(&table, None, &table, None), ("one", "many"));
    }

    #[test]
    fn a_table_is_edited_as_lines_and_reads_back() {
        let cells = |all: &[&str]| all.iter().map(|cell| cell.to_string()).collect::<Vec<_>>();
        let rows = vec![
            (cells(&["id", "uuid"]), true),
            (cells(&["user_id", "uuid", "FK"]), false),
            (cells(&["a b", "x"]), false),
        ];
        let table = Node { label: "orders".into(), rows, ..node("t", (0.0, 0.0, 10.0, 10.0), "table", "", "") };
        let text = text_of(&table).unwrap();
        assert_eq!(text, "orders\nid uuid pk\nuser_id uuid fk\na b | x");
        let read = text_fields(&table, &text);
        assert_eq!(
            read["rows"],
            json!([{ "cells": ["id", "uuid"], "key": true }, ["user_id", "uuid", "FK"], ["a b", "x"]])
        );
        assert!(is_unread_mermaid("sequenceDiagram\n A->>B: hi") && !is_unread_mermaid("timeline of the project"));
        assert!(is_html("  <!DOCTYPE html><p>") && !is_html("<p>hi</p>"));
    }

    #[test]
    fn edits_are_calls_by_id_that_undo_takes_back() {
        let (store, mut edit) = editor();
        // The first thing drawn makes the first page.
        let diagram = edit.add_at(&store, "group", "Checkout", at(0.0, 0.0), None, "").unwrap();
        assert_eq!((edit.page.as_deref(), edit.board.name.as_str()), (Some("WEB-C1"), "Page 1"));
        let cart = edit.add_at(&store, "shape", "", at(40.0, 40.0), None, &diagram).unwrap();
        assert!(edit.set_text(&store, &cart, "Cart"));
        // The next step goes right of it, joined with corners; the frame grows to hold it.
        let pay = edit.add_next(&store, &cart, "right").unwrap();
        let next = edit.board.node(&pay).unwrap().area();
        assert_eq!(next, Area::new(284.0, 40.0, 164.0, 64.0));
        assert_eq!(edit.board.edges[0].line, "elbow");
        let more = edit.add_next(&store, &pay, "right").unwrap();
        assert!(edit.board.node(&diagram).unwrap().width >= edit.board.node(&more).unwrap().area().right() + 24.0);
        // A step put into an arrow moves what follows on.
        let before = places(&edit);
        let arrow = edit.board.edges[0].id.clone();
        let between = edit.insert(&store, &arrow, None).unwrap();
        assert_eq!(edit.board.edges.len(), 3);
        assert!(edit.board.node(&pay).unwrap().x > edit.board.node(&between).unwrap().area().right());
        assert!(edit.undo(&store));
        assert_eq!(places(&edit), before);
        assert!(edit.redo(&store) && edit.board.node(&between).is_some());
        assert!(edit.undo(&store));

        // An agent's edit of another node is kept by an Undo here.
        let agent = json!({ "canvas": "WEB-C1", "update_nodes": [{ "id": pay, "text": "Pay" }] });
        edit.select([cart.clone()]);
        assert!(edit.nudge(&store, 0.0, 4.0));
        call(&store, "update_canvas", agent).unwrap();
        assert!(edit.undo(&store));
        assert_eq!((edit.board.node(&cart).unwrap().y, edit.board.node(&pay).unwrap().text.as_str()), (40.0, "Pay"));

        edit.select([diagram.clone()]);
        assert!(edit.duplicate(&store) && edit.board.nodes.len() == 8 && edit.board.edges.len() == 4);
        assert!(edit.delete(&store) && edit.board.nodes.len() == 4 && edit.board.edges.len() == 2);
        assert!(edit.undo(&store) && edit.board.nodes.len() == 8);
        assert!(edit.undo(&store) && edit.undo_name() == Some("Connect"));

        edit.select([diagram]);
        assert!(edit.ungroup(&store) && edit.chosen.len() == 3);
        assert!(edit.group(&store) && edit.board.nodes.len() == 4);
        assert!(edit.set_color(&store, "teal") && edit.only().unwrap().color == "teal");
        edit.edge = Some(edit.board.edges[0].id.clone());
        assert!(edit.set_edge(&store, "Edit label", |edge| Edge { label: "yes".into(), ..edge.clone() }));
        assert!(edit.undo(&store) && edit.board.edges[0].label.is_empty());
        assert_eq!(edit.refused, None);
    }

    #[test]
    fn a_frame_goes_to_another_page_and_back_and_mermaid_fills_an_empty_one() {
        let (store, mut edit) = editor();
        let empty = edit.add_at(&store, "group", "Orders", at(100.0, 100.0), None, "").unwrap();
        assert!(edit.add_mermaid(
            &store,
            "erDiagram\n users ||--o{ orders : has\n users {\n uuid id PK\n }",
            Some(&empty)
        ));
        let drawn = edit.only().unwrap().clone();
        assert_eq!((drawn.x, drawn.y, edit.board.diagram_facts(&drawn)), (100.0, 100.0, "ER, 2 tables".to_string()));
        assert_eq!((edit.board.edges[0].from_end.as_str(), edit.board.edges[0].to_end.as_str()), ("one", "many"));

        let project = edit.project.clone();
        let ideas = new_page(&store, &project).unwrap();
        assert_eq!(
            pages(&store, &project).iter().map(|page| page.name.clone()).collect::<Vec<_>>(),
            ["Page 1", "Page 2"]
        );
        let moved = edit.move_to(&store, &ideas, vec![drawn.id.clone()]).unwrap();
        assert_eq!((edit.board.nodes.len(), moved.page.as_str()), (0, ideas.as_str()));
        assert!(edit.take_back(&store, &moved) && edit.board.nodes.len() == 3);
        assert!(edit.undo(&store) && edit.board.node(&empty).is_some());

        edit.select([empty]);
        assert!(edit.cut());
        edit.open(&store, &project, Some(ideas));
        assert!(edit.paste_cut(&store, at(10.0, 20.0)) && edit.board.nodes.len() == 1);
        assert!(!edit.paste_cut(&store, at(10.0, 20.0)));
        assert_eq!(edit.refused, None);
    }
}
