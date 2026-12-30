//! What a design page knows without a control: a page of Design is a canvas of the core. The records are the
//! core's answers (`core/src/canvas/tools.rs`), the rest is the geometry the page draws by. The rules are
//! the Windows app's (`Canvas.cs`): change them together. What an edit does is in `canvas_edit.rs`.

use std::collections::{BinaryHeap, HashMap};

use serde_json::Value;

/// A canvas as lists show it: no document.
#[derive(Clone, Default, Debug, PartialEq)]
pub struct Info {
    /// Its name for people and agents: `WEB-C1`.
    pub id: String,
    pub name: String,
    /// What a page says it has: a diagram is one item, however many shapes are in it.
    pub count: i64,
    pub project_id: String,
    pub updated_at: i64,
}

impl Info {
    pub fn read(value: &Value) -> Info {
        Info {
            id: text(value, "id"),
            name: text(value, "name"),
            count: value["items"].as_i64().or(value["nodes"].as_i64()).unwrap_or(0),
            project_id: text(value, "project_id"),
            updated_at: value["updated_at"].as_i64().unwrap_or(0),
        }
    }

    /// `3 items` for a page.
    pub fn counts(&self) -> String {
        crate::history::counted(self.count, "item")
    }
}

/// A table's row: its cells, and whether it is a key row.
pub type Row = (Vec<String>, bool);

#[derive(Clone, Default, Debug, PartialEq)]
pub struct Node {
    pub id: String,
    pub kind: String,
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
    pub text: String,
    pub label: String,
    pub color: String,
    pub shape: String,
    pub rows: Vec<Row>,
    pub image: String,
    /// A task node's work item as people name it (`WEB-12`); `title` and `status` are read for it.
    pub task: String,
    pub task_id: String,
    pub title: String,
    pub status: String,
    pub missing: bool,
    /// A prototype node's prototype as people name it (`WEB-P3`), its id in the store, its version, and the
    /// option it shows ("" is the picked one); `title` and `status` are its name and state.
    pub prototype: String,
    pub prototype_id: String,
    pub option: String,
    pub version: i64,
    /// The Mermaid text a group was made from.
    pub mermaid: String,
    /// The id of the group node it is in.
    pub group: String,
}

#[derive(Clone, Default, Debug, PartialEq)]
pub struct Edge {
    pub id: String,
    pub from: String,
    pub to: String,
    pub from_side: String,
    pub to_side: String,
    /// "" is no head at the start; `arrow` is one; `one` and `many` are the ends of a relation.
    pub from_end: String,
    /// "" is an arrow head at the end; `none` is a plain line.
    pub to_end: String,
    pub label: String,
    pub color: String,
    /// "" is a curve; `elbow` runs along the axes.
    pub line: String,
}

/// A comment on a canvas: what a person asks an agent to change, open until resolved.
#[derive(Clone, Default, Debug, PartialEq)]
pub struct Comment {
    pub id: i64,
    pub text: String,
    /// Who wrote it: an agent's name, or "" for the app.
    pub author: String,
    pub created_at: i64,
    /// The id of the node or arrow it is pinned to; "" for a spot or the whole canvas.
    pub on: String,
    pub spot: Option<Point>,
    pub resolved: bool,
    pub reply: String,
}

/// One canvas with its document.
#[derive(Clone, Default, Debug, PartialEq)]
pub struct Board {
    pub id: String,
    pub name: String,
    pub updated_at: i64,
    pub archived: bool,
    pub nodes: Vec<Node>,
    pub edges: Vec<Edge>,
    /// Where the pictures of its image nodes are, when it has any.
    pub images: String,
}

fn text(value: &Value, key: &str) -> String {
    value[key].as_str().unwrap_or("").to_string()
}

fn row(value: &Value) -> Option<Row> {
    let cells = value.get("cells").unwrap_or(value).as_array()?;
    let words = cells.iter().map(|cell| cell.as_str().map_or_else(|| cell.to_string(), str::to_string));
    Some((words.collect(), value["key"].as_bool().unwrap_or(false)))
}

impl Node {
    fn read(value: &Value) -> Node {
        let number = |key: &str| value[key].as_f64().unwrap_or(0.0);
        let on = |key: &str| value[key].as_bool().unwrap_or(false);
        Node {
            id: text(value, "id"),
            kind: text(value, "type"),
            x: number("x"),
            y: number("y"),
            width: number("width"),
            height: number("height"),
            text: text(value, "text"),
            label: text(value, "label"),
            color: text(value, "color"),
            shape: text(value, "shape"),
            rows: value["rows"].as_array().map(|rows| rows.iter().filter_map(row).collect()).unwrap_or_default(),
            image: text(value, "image"),
            task: text(value, "task"),
            task_id: text(value, "task_id"),
            title: text(value, "title"),
            status: text(value, "status"),
            missing: on("missing"),
            prototype: text(value, "prototype"),
            prototype_id: text(value, "prototype_id"),
            option: text(value, "option"),
            version: value["version"].as_i64().unwrap_or(0),
            mermaid: text(value, "mermaid"),
            group: text(value, "group"),
        }
    }

    pub fn area(&self) -> Area {
        Area { x: self.x, y: self.y, width: self.width, height: self.height }
    }

    /// A diagram is a group that is in no other.
    pub fn is_diagram(&self) -> bool {
        self.kind == "group" && self.group.is_empty()
    }

    /// A frame has its name above it: a prototype, and a diagram.
    pub fn is_frame(&self) -> bool {
        self.kind == "prototype" || self.is_diagram()
    }

    /// What can be put into a diagram by dropping it there. Frames never join one.
    pub fn joins(&self) -> bool {
        !matches!(self.kind.as_str(), "group" | "prototype")
    }

    pub fn state_title(&self) -> &'static str {
        match self.status.as_str() {
            "approved" => "Approved",
            "review" => "In review",
            _ => "Draft",
        }
    }

    /// The node's kind in a word, as a person would name it.
    pub fn kind_name(&self) -> &str {
        match (self.kind.as_str(), self.shape.as_str()) {
            ("shape", "diamond") => "Diamond",
            ("shape", "ellipse") => "Ellipse",
            ("shape", "rounded") => "Rounded box",
            ("shape", _) => "Box",
            ("text", _) => "Note",
            ("table", _) => "Table",
            ("image", _) => "Picture",
            ("group", _) if self.is_diagram() => "Diagram",
            ("group", _) => "Group",
            ("task", _) => "Task",
            ("prototype", _) => "Prototype",
            (other, _) => other,
        }
    }

    /// What the node shows as its one line.
    pub fn says(&self) -> String {
        match self.kind.as_str() {
            "text" | "shape" => self.text.clone(),
            "task" if self.missing => "Task not found".into(),
            "task" => format!("{} {}", self.task, self.title),
            "prototype" if self.missing => "Prototype not found".into(),
            "prototype" => self.title.clone(),
            _ => self.label.clone(),
        }
    }

    /// Its first words, short enough to stand in a line with others; its kind when it has none.
    pub fn short(&self, most: usize) -> String {
        let says = self.says();
        let first = says.trim().lines().next().unwrap_or("").trim().to_string();
        match first.chars().count() {
            0 => self.kind_name().to_string(),
            count if count <= most => first,
            _ => {
                let cut: String = first.chars().take(most - 1).collect();
                format!("{}\u{2026}", cut.trim_end_matches([' ', '.', ',']))
            }
        }
    }

    /// Whether a point is on the node's shape: an ellipse and a diamond leave their corners free.
    pub fn holds(&self, x: f64, y: f64) -> bool {
        let area = self.area();
        if !area.holds(x, y) || area.width <= 0.0 || area.height <= 0.0 {
            return false;
        }
        let dx = (x - area.mid_x()) / (area.width / 2.0);
        let dy = (y - area.mid_y()) / (area.height / 2.0);
        match self.shape.as_str() {
            "ellipse" => dx * dx + dy * dy <= 1.0,
            "diamond" => dx.abs() + dy.abs() <= 1.0,
            _ => true,
        }
    }
}

impl Board {
    pub fn read(value: &Value) -> Board {
        let list = |key: &str| value[key].as_array().cloned().unwrap_or_default();
        let edge = |value: &Value| Edge {
            id: text(value, "id"),
            from: text(value, "fromNode"),
            to: text(value, "toNode"),
            from_side: text(value, "fromSide"),
            to_side: text(value, "toSide"),
            from_end: text(value, "fromEnd"),
            to_end: text(value, "toEnd"),
            label: text(value, "label"),
            color: text(value, "color"),
            line: text(value, "line"),
        };
        Board {
            id: text(value, "id"),
            name: text(value, "name"),
            updated_at: value["updated_at"].as_i64().unwrap_or(0),
            archived: value["archived"].as_bool().unwrap_or(false),
            nodes: list("nodes").iter().map(Node::read).collect(),
            edges: list("edges").iter().map(edge).collect(),
            images: text(value, "image_folder"),
        }
    }

    pub fn node(&self, id: &str) -> Option<&Node> {
        self.nodes.iter().find(|node| node.id == id)
    }

    pub fn edge(&self, id: &str) -> Option<&Edge> {
        self.edges.iter().find(|edge| edge.id == id)
    }

    pub fn ends(&self, edge: &Edge) -> Option<(&Node, &Node)> {
        self.node(&edge.from).zip(self.node(&edge.to))
    }

    /// How deep a node sits in groups: 0 at the top.
    pub fn depth(&self, node: &Node) -> usize {
        let mut depth = 0;
        let mut at = node;
        while let Some(group) = self.node(&at.group).filter(|_| !at.group.is_empty() && depth < 64) {
            depth += 1;
            at = group;
        }
        depth
    }

    /// Back to front: groups first, the outer ones under the ones in them, then every other node in the
    /// document's order.
    pub fn draw_order(&self) -> Vec<&Node> {
        let (mut groups, others): (Vec<&Node>, Vec<&Node>) = self.nodes.iter().partition(|node| node.kind == "group");
        groups.sort_by_key(|group| self.depth(group));
        groups.into_iter().chain(others).collect()
    }

    /// The node under a point: the one drawn last there, a group only when nothing in it is.
    pub fn hit(&self, x: f64, y: f64) -> Option<&Node> {
        self.draw_order().into_iter().rev().find(|node| node.holds(x, y))
    }

    /// The node a press on `node` means at a level: the frame it is in while no diagram is open (`level` is
    /// ""), and inside the open diagram the node itself, or the group in it that has it.
    pub fn at_level<'a>(&'a self, node: &'a Node, level: &str) -> &'a Node {
        let mut at = node;
        for _ in 0..64 {
            if at.group == level || at.group.is_empty() {
                break;
            }
            let Some(group) = self.node(&at.group) else { break };
            at = group;
        }
        at
    }

    /// The node Tab goes to from the selected one (Shift+Tab is step -1): in reading order through the
    /// frames, or through what is in the open diagram. None past either end, where Tab leaves the canvas.
    pub fn next(&self, selected: Option<&str>, step: isize, level: &str) -> Option<&Node> {
        let order = reading_order(self.nodes.iter().filter(|node| node.group == level).collect());
        let at = selected.and_then(|id| order.iter().position(|node| node.id == id));
        let next = match at {
            Some(at) => at.checked_add_signed(step)?,
            None if step > 0 => 0,
            None => order.len().checked_sub(1)?,
        };
        order.get(next).copied()
    }

    /// What a screen reader says for a node: `About, box, connected to Home and Contact`.
    pub fn reads(&self, node: &Node) -> String {
        let line = |of: &Node| {
            let words = of.says().split_whitespace().collect::<Vec<_>>().join(" ");
            match words.chars().count() > 120 {
                true => words.chars().take(119).chain(['\u{2026}']).collect(),
                false => words,
            }
        };
        let says = line(node);
        let mut says = match says.is_empty() {
            true => node.kind_name().to_string(),
            false => format!("{says}, {}", node.kind_name().to_lowercase()),
        };
        if node.kind == "prototype" && !node.missing {
            says += &format!(", version {}, {}", node.version, node.state_title().to_lowercase());
        }
        let mut names: Vec<String> = Vec::new();
        for edge in &self.edges {
            let other = if edge.from == node.id {
                &edge.to
            } else if edge.to == node.id {
                &edge.from
            } else {
                continue;
            };
            let Some(other) = self.node(other) else { continue };
            let name = Some(line(other)).filter(|n| !n.is_empty()).unwrap_or(other.kind_name().to_lowercase());
            if !names.contains(&name) {
                names.push(name);
            }
        }
        if names.len() > 4 {
            let more = names.len() - 3;
            names.truncate(3);
            names.push(format!("{more} more"));
        }
        match names.split_last() {
            None => says,
            Some((last, [])) => format!("{says}, connected to {last}"),
            Some((last, first)) => format!("{says}, connected to {} and {last}", first.join(", ")),
        }
    }

    /// The word beside a diagram's name: `ER, 3 tables`, `Flow`, or `New` while nothing is in it.
    pub fn diagram_facts(&self, diagram: &Node) -> String {
        let inside = self.with_inside(std::slice::from_ref(&diagram.id));
        let tables = self.nodes.iter().filter(|node| node.kind == "table" && inside.contains(&node.id)).count();
        match (inside.len(), tables) {
            (..=1, _) => "New".into(),
            (_, 0) => "Flow".into(),
            (_, 1) => "ER, 1 table".into(),
            (_, tables) => format!("ER, {tables} tables"),
        }
    }

    /// The ids given and every node inside one of them, however deep: what moves with a group.
    pub fn with_inside(&self, ids: &[String]) -> Vec<String> {
        let mut all = ids.to_vec();
        // A node's group is before it in no particular order, so go around until nothing is added.
        loop {
            let count = all.len();
            for node in self.nodes.iter().filter(|node| !node.group.is_empty()) {
                if all.contains(&node.group) && !all.contains(&node.id) {
                    all.push(node.id.clone());
                }
            }
            if all.len() == count {
                return all;
            }
        }
    }

    /// Where a comment's marker sits: the top right corner of its node, the middle of its arrow, or its
    /// spot. None for one on the whole canvas and for one whose node or arrow is gone.
    pub fn marker(&self, comment: &Comment) -> Option<Point> {
        if comment.on.is_empty() {
            return comment.spot;
        }
        if let Some(node) = self.node(&comment.on) {
            return Some(Point { x: node.area().right(), y: node.y });
        }
        let edge = self.edge(&comment.on)?;
        let (from, to) = self.ends(edge)?;
        Some(middle(&route(edge, from.area(), to.area())))
    }

    /// What a comment is on, in a few words for its line in the list.
    pub fn place(&self, comment: &Comment) -> String {
        match (self.node(&comment.on), comment.spot) {
            (Some(node), _) => node.short(24),
            _ if self.edge(&comment.on).is_some() => "Arrow".into(),
            _ if !comment.on.is_empty() => "Removed".into(),
            (_, Some(_)) => "Spot".into(),
            _ => "Page".into(),
        }
    }

    /// The arrow a point is on, within `reach` of its line. The last drawn wins.
    pub fn edge_at(&self, x: f64, y: f64, reach: f64) -> Option<&Edge> {
        self.edges.iter().rev().find(|edge| {
            let Some((from, to)) = self.ends(edge) else { return false };
            route(edge, from.area(), to.area()).windows(2).any(|part| away(part[0], part[1], x, y) <= reach)
        })
    }
}

pub fn comments(value: &Value) -> Vec<Comment> {
    let read = |value: &Value| Comment {
        id: value["id"].as_i64().unwrap_or(0),
        text: text(value, "text"),
        author: text(value, "author"),
        created_at: value["created_at"].as_i64().unwrap_or(0),
        on: text(value, "on"),
        spot: value["x"].as_f64().zip(value["y"].as_f64()).map(|(x, y)| Point { x, y }),
        resolved: value["resolved"].as_bool().unwrap_or(false),
        reply: text(value, "reply"),
    };
    value["comments"].as_array().map(|all| all.iter().map(read).collect()).unwrap_or_default()
}

/// The nodes in reading order: rows from the top, each from the left. A node that starts above the middle of
/// the first one of a row is in that row.
fn reading_order(mut nodes: Vec<&Node>) -> Vec<&Node> {
    nodes.sort_by(|a, b| a.y.total_cmp(&b.y).then(a.x.total_cmp(&b.x)));
    let mut order: Vec<&Node> = Vec::new();
    let mut row: Vec<&Node> = Vec::new();
    for node in nodes {
        if row.first().is_some_and(|first| node.y >= first.area().mid_y()) {
            row.sort_by(|a, b| a.x.total_cmp(&b.x));
            order.append(&mut row);
        }
        row.push(node);
    }
    row.sort_by(|a, b| a.x.total_cmp(&b.x));
    order.append(&mut row);
    order
}

#[derive(Clone, Copy, Default, Debug, PartialEq)]
pub struct Point {
    pub x: f64,
    pub y: f64,
}

pub fn at(x: f64, y: f64) -> Point {
    Point { x, y }
}

#[derive(Clone, Copy, Default, Debug, PartialEq)]
pub struct Area {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

impl Area {
    pub fn new(x: f64, y: f64, width: f64, height: f64) -> Area {
        Area { x, y, width, height }
    }
    pub fn right(&self) -> f64 {
        self.x + self.width
    }
    pub fn bottom(&self) -> f64 {
        self.y + self.height
    }
    pub fn mid_x(&self) -> f64 {
        self.x + self.width / 2.0
    }
    pub fn mid_y(&self) -> f64 {
        self.y + self.height / 2.0
    }
    pub fn touches(&self, other: &Area) -> bool {
        self.x < other.right() && other.x < self.right() && self.y < other.bottom() && other.y < self.bottom()
    }
    pub fn holds(&self, x: f64, y: f64) -> bool {
        x >= self.x && x <= self.right() && y >= self.y && y <= self.bottom()
    }
    pub fn grown(&self, by: f64) -> Area {
        Area::new(self.x - by, self.y - by, self.width + 2.0 * by, self.height + 2.0 * by)
    }
    pub fn moved(&self, dx: f64, dy: f64) -> Area {
        Area { x: self.x + dx, y: self.y + dy, ..*self }
    }
    pub fn with(&self, other: &Area) -> Area {
        let (x, y) = (self.x.min(other.x), self.y.min(other.y));
        Area::new(x, y, self.right().max(other.right()) - x, self.bottom().max(other.bottom()) - y)
    }
    /// The box between two points.
    pub fn between(a: Point, b: Point) -> Area {
        Area::new(a.x.min(b.x), a.y.min(b.y), (a.x - b.x).abs(), (a.y - b.y).abs())
    }
}

pub fn bounds<'a>(nodes: impl IntoIterator<Item = &'a Node>) -> Option<Area> {
    nodes.into_iter().map(Node::area).reduce(|all, one| all.with(&one))
}

/// The part of a canvas the page shows: `scale` screen pixels for one canvas unit, and the canvas point at
/// the page's top left corner.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct View {
    pub scale: f64,
    pub x: f64,
    pub y: f64,
}

impl View {
    pub const SMALLEST: f64 = 0.1;
    pub const LARGEST: f64 = 4.0;
    /// One press of zoom in or out, and one notch of the wheel.
    pub const STEP: f64 = 1.2;

    pub fn to_screen(self, x: f64, y: f64) -> Point {
        at((x - self.x) * self.scale, (y - self.y) * self.scale)
    }
    pub fn to_canvas(self, x: f64, y: f64) -> Point {
        at(self.x + x / self.scale, self.y + y / self.scale)
    }
    /// The canvas units a page of this size shows.
    pub fn shown(self, width: f64, height: f64) -> Area {
        Area::new(self.x, self.y, width / self.scale, height / self.scale)
    }
    /// Dragged by this many screen pixels: the content follows the pointer.
    pub fn moved(self, dx: f64, dy: f64) -> View {
        View { x: self.x - dx / self.scale, y: self.y - dy / self.scale, ..self }
    }
    /// Zoomed by `factor` with the canvas point under a screen point staying under it.
    pub fn zoomed_at(self, x: f64, y: f64, factor: f64) -> View {
        // Fit may show a very large page smaller than a hand zooms out: from there it only goes in.
        let scale = (self.scale * factor).clamp(self.scale.min(View::SMALLEST), View::LARGEST);
        let held = self.to_canvas(x, y);
        View { scale, x: held.x - x / scale, y: held.y - y / scale }
    }
    /// The same scale with a box in the middle of a page of this size.
    pub fn centered_on(self, area: Area, width: f64, height: f64) -> View {
        View { x: area.mid_x() - width / self.scale / 2.0, y: area.mid_y() - height / self.scale / 2.0, ..self }
    }
    /// Part of the way to another view: the scale goes by equal factors, so the zoom looks even, and the
    /// middle of the page goes straight there.
    pub fn toward(self, other: View, progress: f64, width: f64, height: f64) -> View {
        if progress >= 1.0 {
            return other;
        }
        let scale = self.scale * (other.scale / self.scale).powf(progress);
        let (from, to) = (self.to_canvas(width / 2.0, height / 2.0), other.to_canvas(width / 2.0, height / 2.0));
        View {
            scale,
            x: from.x + (to.x - from.x) * progress - width / scale / 2.0,
            y: from.y + (to.y - from.y) * progress - height / scale / 2.0,
        }
    }
    /// The whole content in a page of this size, centered, never larger than `largest`.
    pub fn fit(content: Option<Area>, width: f64, height: f64, largest: f64) -> View {
        const MARGIN: f64 = 48.0;
        let Some(area) = content.filter(|_| width > 0.0 && height > 0.0) else {
            return View { scale: 1.0, x: 0.0, y: 0.0 };
        };
        let room = |size: f64| (size - 2.0 * MARGIN).max(1.0);
        let scale = (room(width) / area.width.max(1.0)).min(room(height) / area.height.max(1.0)).clamp(0.02, largest);
        View { scale, x: area.mid_x() - width / scale / 2.0, y: area.mid_y() - height / scale / 2.0 }
    }
}

/// The middle of a side of a box. Every shape touches its box there.
pub fn anchor(area: Area, side: &str) -> Point {
    match side {
        "top" => at(area.mid_x(), area.y),
        "bottom" => at(area.mid_x(), area.bottom()),
        "left" => at(area.x, area.mid_y()),
        _ => at(area.right(), area.mid_y()),
    }
}

/// The sides an arrow leaves and arrives at: the ones it names, else the pair that face each other along the
/// longer way between the two boxes.
pub fn sides<'a>(edge: &'a Edge, from: Area, to: Area) -> (&'a str, &'a str) {
    let (dx, dy) = (to.mid_x() - from.mid_x(), to.mid_y() - from.mid_y());
    // Boxes that overlap along one axis are joined along the other, whatever their centers say.
    let apart_x = (to.x - from.right()).max(from.x - to.right());
    let apart_y = (to.y - from.bottom()).max(from.y - to.bottom());
    let across = if apart_x >= 0.0 || apart_y >= 0.0 { apart_x >= apart_y } else { dx.abs() >= dy.abs() };
    let (leave, arrive) = match across {
        true if dx >= 0.0 => ("right", "left"),
        true => ("left", "right"),
        false if dy >= 0.0 => ("bottom", "top"),
        false => ("top", "bottom"),
    };
    let or = |named: &'a str, else_: &'static str| if named.is_empty() { else_ } else { named };
    (or(&edge.from_side, leave), or(&edge.to_side, arrive))
}

fn sideways(side: &str) -> bool {
    matches!(side, "left" | "right")
}

fn out(side: &str) -> (f64, f64) {
    match side {
        "left" => (-1.0, 0.0),
        "top" => (0.0, -1.0),
        "bottom" => (0.0, 1.0),
        _ => (1.0, 0.0),
    }
}

/// How far an arrow with corners goes straight out of a shape before it turns.
const STUB: f64 = 20.0;

/// The points an arrow runs through, from its start to its end: an elbow's corners, or a curve in short
/// straight parts. A curve leaves and arrives square to its sides, half the way between the ends long.
pub fn route(edge: &Edge, from: Area, to: Area) -> Vec<Point> {
    let (leave, arrive) = sides(edge, from, to);
    route_between(anchor(from, leave), leave, anchor(to, arrive), arrive, (edge.line == "elbow").then_some((from, to)))
}

/// The same from one point to another: with the two boxes it goes round them with corners.
pub fn route_between(a: Point, leave: &str, b: Point, arrive: &str, around: Option<(Area, Area)>) -> Vec<Point> {
    let Some((from, to)) = around else {
        const PARTS: usize = 16;
        let control = |p: Point, side: &str| {
            let reach = (if sideways(side) { b.x - a.x } else { b.y - a.y }.abs() / 2.0).max(24.0);
            let (x, y) = out(side);
            at(p.x + x * reach, p.y + y * reach)
        };
        let (c1, c2) = (control(a, leave), control(b, arrive));
        let on = |part: usize| {
            let t = part as f64 / PARTS as f64;
            let u = 1.0 - t;
            let mix = |a: f64, b: f64, c: f64, d: f64| {
                u * u * u * a + 3.0 * u * u * t * b + 3.0 * u * t * t * c + t * t * t * d
            };
            at(mix(a.x, c1.x, c2.x, b.x), mix(a.y, c1.y, c2.y, b.y))
        };
        return (0..=PARTS).map(on).collect();
    };
    // Straight ahead, or with one step across half way.
    let ((out_x, out_y), (in_x, in_y)) = (out(leave), out(arrive));
    if out_x == -in_x && out_y == -in_y && (b.x - a.x) * out_x + (b.y - a.y) * out_y > 0.0 {
        return match sideways(leave) {
            true if a.y == b.y => vec![a, b],
            false if a.x == b.x => vec![a, b],
            true => {
                let middle = (a.x + b.x) / 2.0;
                vec![a, at(middle, a.y), at(middle, b.y), b]
            }
            false => {
                let half = (a.y + b.y) / 2.0;
                vec![a, at(a.x, half), at(b.x, half), b]
            }
        };
    }
    // One turn, when that goes on the way it leaves and comes in from outside.
    if sideways(leave) != sideways(arrive) {
        let turn = if sideways(leave) { at(b.x, a.y) } else { at(a.x, b.y) };
        if (turn.x - a.x) * out_x + (turn.y - a.y) * out_y >= STUB
            && (turn.x - b.x) * in_x + (turn.y - b.y) * in_y >= STUB
        {
            return vec![a, turn, b];
        }
    }
    way_round(a, leave, b, arrive, from, to)
}

/// The way round for an arrow that can't go straight there, such as one back to an earlier step: the shortest
/// with the fewest corners, along lines beside and between the two boxes and never through them.
fn way_round(a: Point, leave: &str, b: Point, arrive: &str, from: Area, to: Area) -> Vec<Point> {
    let (first, last) = (out(leave), out(arrive));
    let start = at(a.x + first.0 * STUB, a.y + first.1 * STUB);
    let end = at(b.x + last.0 * STUB, b.y + last.1 * STUB);
    // Lines between two boxes that are close lie half way, so the arrow isn't drawn along an edge.
    let lines = |mut all: Vec<f64>| {
        all.sort_by(f64::total_cmp);
        all.dedup();
        all
    };
    let xs = lines(vec![
        start.x,
        end.x,
        from.x - STUB,
        from.right() + STUB,
        to.x - STUB,
        to.right() + STUB,
        (from.right() + to.x) / 2.0,
        (to.right() + from.x) / 2.0,
    ]);
    let ys = lines(vec![
        start.y,
        end.y,
        from.y - STUB,
        from.bottom() + STUB,
        to.y - STUB,
        to.bottom() + STUB,
        (from.bottom() + to.y) / 2.0,
        (to.bottom() + from.y) / 2.0,
    ]);
    let crosses = |area: &Area, a: Point, b: Point| {
        a.x.max(b.x) > area.x && a.x.min(b.x) < area.right() && a.y.max(b.y) > area.y && a.y.min(b.y) < area.bottom()
    };
    const WAYS: [(isize, isize); 4] = [(1, 0), (-1, 0), (0, 1), (0, -1)];
    type Place = (usize, usize, usize);
    // Dijkstra over the crossings of these lines, with the way it came in, since a corner has a price.
    let mut best: HashMap<Place, f64> = HashMap::new();
    let mut before: HashMap<Place, Place> = HashMap::new();
    let mut queue: BinaryHeap<(std::cmp::Reverse<u64>, Place)> = BinaryHeap::new();
    let find = |all: &[f64], value: f64| all.iter().position(|one| *one == value).unwrap_or(0);
    let way = WAYS.iter().position(|way| (way.0 as f64, way.1 as f64) == first).unwrap_or(0);
    let begins = (find(&xs, start.x), find(&ys, start.y), way);
    // Costs as whole hundredths, which have an order.
    let price = |cost: f64| std::cmp::Reverse((cost * 100.0) as u64);
    best.insert(begins, 0.0);
    queue.push((price(0.0), begins));
    while let Some((cost, place)) = queue.pop() {
        let now = best[&place];
        if cost.0 > price(now).0 {
            continue;
        }
        let here = at(xs[place.0], ys[place.1]);
        if here == end {
            let mut points = vec![b, end];
            let mut step = place;
            loop {
                points.push(at(xs[step.0], ys[step.1]));
                match before.get(&step) {
                    Some(earlier) => step = *earlier,
                    None => break,
                }
            }
            points.push(a);
            points.reverse();
            return straightened(points);
        }
        for (way, (dx, dy)) in WAYS.iter().enumerate() {
            // Never back the way it came.
            if (-dx, -dy) == WAYS[place.2] {
                continue;
            }
            let next = place.0.checked_add_signed(*dx).zip(place.1.checked_add_signed(*dy));
            let Some((x, y)) = next.filter(|(x, y)| *x < xs.len() && *y < ys.len()) else { continue };
            let there = at(xs[x], ys[y]);
            if crosses(&from, here, there) || crosses(&to, here, there) {
                continue;
            }
            let turns = there == end && (*dx as f64, *dy as f64) != (-last.0, -last.1);
            let corner = |yes: bool| if yes { 40.0 } else { 0.0 };
            let cost =
                now + (there.x - here.x).abs() + (there.y - here.y).abs() + corner(way != place.2) + corner(turns);
            if best.get(&(x, y, way)).is_some_and(|known| *known <= cost) {
                continue;
            }
            best.insert((x, y, way), cost);
            before.insert((x, y, way), place);
            queue.push((price(cost), (x, y, way)));
        }
    }
    // The boxes overlap so that nothing is free: straight there.
    straightened(if sideways(leave) { vec![a, at(b.x, a.y), b] } else { vec![a, at(a.x, b.y), b] })
}

/// Without the points that lie on a straight part.
fn straightened(points: Vec<Point>) -> Vec<Point> {
    let mut kept: Vec<Point> = Vec::new();
    for point in points {
        match kept.as_mut_slice() {
            [.., last] if *last == point => {}
            [.., one, last] if (last.x == point.x && one.x == point.x) || (last.y == point.y && one.y == point.y) => {
                *last = point;
            }
            _ => kept.push(point),
        }
    }
    kept
}

fn length(a: Point, b: Point) -> f64 {
    (b.x - a.x).hypot(b.y - a.y)
}

/// The three corners of the head of an arrow that ends at `tip` coming from `before`.
pub fn head(before: Point, tip: Point, size: f64) -> [Point; 3] {
    let far = length(before, tip);
    if far < 0.001 {
        return [tip; 3];
    }
    let (dx, dy) = ((tip.x - before.x) / far, (tip.y - before.y) / far);
    let back = at(tip.x - dx * size, tip.y - dy * size);
    let half = size * 0.45;
    [tip, at(back.x - dy * half, back.y + dx * half), at(back.x + dy * half, back.y - dx * half)]
}

/// The strokes at the end of a relation's line that arrives at `tip` from `before`: a crow's foot for many,
/// a bar across for one.
pub fn relation(end: &str, before: Point, tip: Point, size: f64) -> Vec<(Point, Point)> {
    let far = length(before, tip);
    if far < 0.001 {
        return Vec::new();
    }
    let (dx, dy) = ((tip.x - before.x) / far, (tip.y - before.y) / far);
    let half = size / 2.0;
    let back = at(tip.x - dx * size, tip.y - dy * size);
    let beside = |p: Point, by: f64| at(p.x - dy * by, p.y + dx * by);
    match end {
        "many" => vec![(back, beside(tip, half)), (back, beside(tip, -half))],
        "one" => vec![(beside(back, half), beside(back, -half))],
        _ => Vec::new(),
    }
}

/// The point half way along a route: where the arrow's label sits.
pub fn middle(route: &[Point]) -> Point {
    let mut left = route.windows(2).map(|part| length(part[0], part[1])).sum::<f64>() / 2.0;
    for part in route.windows(2) {
        let long = length(part[0], part[1]);
        if long >= left && long > 0.0 {
            let t = left / long;
            return at(part[0].x + (part[1].x - part[0].x) * t, part[0].y + (part[1].y - part[0].y) * t);
        }
        left -= long;
    }
    route.first().copied().unwrap_or_default()
}

/// The box an arrow's route lies in, for telling whether it is in view.
pub fn around(route: &[Point]) -> Area {
    let first = route.first().copied().unwrap_or_default();
    let all =
        route.iter().fold(Area::new(first.x, first.y, 0.0, 0.0), |all, p| all.with(&Area::new(p.x, p.y, 0.0, 0.0)));
    all.grown(12.0)
}

/// How far a point is from a line between two points.
pub fn away(a: Point, b: Point, x: f64, y: f64) -> f64 {
    let (dx, dy) = (b.x - a.x, b.y - a.y);
    let long = dx * dx + dy * dy;
    let along = if long == 0.0 { 0.0 } else { (((x - a.x) * dx + (y - a.y) * dy) / long).clamp(0.0, 1.0) };
    (x - (a.x + along * dx)).hypot(y - (a.y + along * dy))
}

/// How tall a table's head and each of its rows are; the core sizes a table by the same.
pub const TABLE_HEAD: f64 = 36.0;
pub const TABLE_ROW: f64 = 26.0;

/// Whether a table is an entity's: every row a column's name, its type, and its keys (FK, UK).
pub fn is_entity(rows: &[Row]) -> bool {
    let marks = |cell: &str| cell.split([',', ' ']).all(|mark| matches!(mark, "" | "FK" | "UK"));
    !rows.is_empty()
        && rows.iter().all(|(cells, _)| (1..=3).contains(&cells.len()) && cells.get(2).is_none_or(|cell| marks(cell)))
        && rows.iter().any(|(cells, key)| *key || cells.len() == 3)
}

/// A text node's lines: a line that starts with `#` is a heading, shown without its marks.
pub fn text_lines(text: &str) -> Vec<(String, bool)> {
    text.lines()
        .map(|line| {
            let rest = line.trim_start_matches('#');
            let marks = line.len() - rest.len();
            match (1..=6).contains(&marks) && rest.starts_with(' ') {
                true => (rest.trim().to_string(), true),
                false => (line.to_string(), false),
            }
        })
        .collect()
}

/// The text a person gives an agent so that it makes a prototype, or any design, on a page.
pub fn request(prototype: bool, project: &str, key: &str, page: Option<&str>) -> String {
    let on = page.map_or("its first design page".to_string(), |page| format!("its design page {page}"));
    let put = page.map_or(String::new(), |page| format!(" --canvas {page}"));
    if prototype {
        return format!(
            "Make a prototype for the project \"{project}\" ({key}) in Tavlane, and put it on {on}.\n\
             Read the project first: tavlane handoff {key}\n\
             A prototype is one folder of plain HTML, CSS and JavaScript with index.html first: no build step, nothing from the network, sample data inline, and every button does something.\n\
             Save it with: tavlane prototype-add {key} \"<name>\" --folder <folder>{put}\n\
             What it should show: "
        );
    }
    let draw = page.map_or(format!("canvas-add {key} \"Page 1\""), |page| format!("canvas-edit {page}"));
    format!(
        "Add a design for the project \"{project}\" ({key}) in Tavlane to {on}.\n\
         Read the project first: tavlane handoff {key}\n\
         A flow or an ER diagram is Mermaid text (flowchart or erDiagram): tavlane {draw} --mermaid @diagram.mmd\n\
         A page to click through is a folder with index.html: tavlane prototype-add {key} \"<name>\" --folder <folder>{put}\n\
         What it should show: "
    )
}

#[cfg(test)]
pub mod tests {
    use super::*;

    pub fn node(id: &str, area: (f64, f64, f64, f64), kind: &str, shape: &str, group: &str) -> Node {
        Node {
            id: id.into(),
            kind: kind.into(),
            x: area.0,
            y: area.1,
            width: area.2,
            height: area.3,
            shape: shape.into(),
            group: group.into(),
            text: id.into(),
            ..Node::default()
        }
    }

    fn nested() -> Board {
        let nodes = vec![
            node("inner", (60.0, 60.0, 300.0, 200.0), "group", "", "outer"),
            node("outer", (0.0, 0.0, 600.0, 400.0), "group", "", ""),
            node("a", (100.0, 100.0, 100.0, 50.0), "shape", "", "inner"),
            node("b", (150.0, 120.0, 100.0, 50.0), "shape", "", ""),
            node("round", (400.0, 100.0, 100.0, 100.0), "shape", "ellipse", ""),
            node("turn", (400.0, 250.0, 100.0, 100.0), "shape", "diamond", ""),
        ];
        Board { nodes, ..Board::default() }
    }

    #[test]
    fn a_diagram_says_what_it_is_and_a_comment_what_it_is_on() {
        let named = |id: &str, kind: &str, group: &str, label: &str| Node {
            text: String::new(),
            label: label.into(),
            ..node(id, (0.0, 0.0, 10.0, 10.0), kind, "", group)
        };
        let nodes = vec![
            named("f", "group", "", ""),
            named("e", "group", "", "Content model"),
            named("b", "group", "", ""),
            named("s", "shape", "f", ""),
            named("t", "table", "e", ""),
        ];
        let board = Board { nodes, edges: vec![Edge { id: "a".into(), ..Edge::default() }], ..Board::default() };
        let facts: Vec<String> = board.nodes[..3].iter().map(|one| board.diagram_facts(one)).collect();
        assert_eq!(facts, ["Flow", "ER, 1 table", "New"]);
        let on = |on: &str, spot: Option<Point>| board.place(&Comment { on: on.into(), spot, ..Comment::default() });
        let places =
            [on("e", None), on("f", None), on("a", None), on("gone", None), on("", None), on("", Some(at(1.0, 2.0)))];
        assert_eq!(places, ["Content model", "Diagram", "Arrow", "Removed", "Page", "Spot"]);
    }

    #[test]
    fn fit_and_zoom_keep_what_is_looked_at() {
        let content = Area::new(100.0, 200.0, 2000.0, 1000.0);
        let view = View::fit(Some(content), 1000.0, 800.0, 1.0);
        assert!((view.scale - 0.452).abs() < 0.001);
        let shown = view.shown(1000.0, 800.0);
        assert!((shown.mid_x() - content.mid_x()).abs() < 1e-6 && (shown.mid_y() - content.mid_y()).abs() < 1e-6);
        let small = View::fit(Some(Area::new(0.0, 0.0, 200.0, 100.0)), 1000.0, 800.0, 1.0);
        assert_eq!((small.scale, small.to_screen(100.0, 50.0)), (1.0, at(500.0, 400.0)));
        assert_eq!(View::fit(None, 1000.0, 800.0, 1.0), View { scale: 1.0, x: 0.0, y: 0.0 });
        assert_eq!(View::fit(Some(content), 0.0, 0.0, 1.0), View { scale: 1.0, x: 0.0, y: 0.0 });

        let view = View { scale: 1.0, x: 50.0, y: 80.0 };
        let held = view.to_canvas(300.0, 200.0);
        let closer = view.zoomed_at(300.0, 200.0, View::STEP);
        let still = closer.to_screen(held.x, held.y);
        assert!((closer.scale - 1.2).abs() < 1e-9 && (still.x - 300.0).abs() < 1e-6 && (still.y - 200.0).abs() < 1e-6);
        assert_eq!(view.zoomed_at(0.0, 0.0, 100.0).scale, View::LARGEST);
        assert_eq!(view.zoomed_at(0.0, 0.0, 0.0001).scale, View::SMALLEST);
        let dragged = View { scale: 2.0, x: 0.0, y: 0.0 }.moved(30.0, -10.0);
        assert_eq!(dragged, View { scale: 2.0, x: -15.0, y: 5.0 });
    }

    #[test]
    fn the_node_under_the_pointer_is_the_one_drawn_last() {
        let board = nested();
        let ids = |nodes: Vec<&Node>| nodes.iter().map(|node| node.id.clone()).collect::<Vec<_>>();
        assert_eq!(ids(board.draw_order()), ["outer", "inner", "a", "b", "round", "turn"]);
        let hit = |x: f64, y: f64| board.hit(x, y).map(|node| node.id.as_str());
        assert_eq!([hit(110.0, 110.0), hit(160.0, 130.0), hit(70.0, 70.0)], [Some("a"), Some("b"), Some("inner")]);
        assert_eq!([hit(10.0, 10.0), hit(700.0, 700.0)], [Some("outer"), None]);
        // An ellipse and a diamond leave the corners of their box to what is under them.
        assert_eq!([hit(450.0, 150.0), hit(403.0, 103.0)], [Some("round"), Some("outer")]);
        assert_eq!([hit(450.0, 300.0), hit(405.0, 255.0)], [Some("turn"), Some("outer")]);

        let next = |from: Option<&str>, step: isize, level: &str| board.next(from, step, level).map(|n| n.id.as_str());
        assert_eq!(
            [next(None, 1, ""), next(Some("outer"), 1, ""), next(None, -1, "")],
            [Some("outer"), Some("b"), Some("turn")]
        );
        assert_eq!(
            [next(Some("turn"), 1, ""), next(Some("outer"), -1, ""), next(None, 1, "outer")],
            [None, None, Some("inner")]
        );

        let at = |node: usize, level: &str| board.at_level(&board.nodes[node], level).id.as_str();
        assert_eq!([at(2, ""), at(2, "outer"), at(2, "inner"), at(3, "outer")], ["outer", "inner", "a", "b"]);
    }

    #[test]
    fn arrows_leave_and_arrive_at_the_sides_that_face_each_other() {
        let left = Area::new(0.0, 0.0, 100.0, 50.0);
        let curve = Edge::default();
        assert_eq!(sides(&curve, left, Area::new(300.0, 0.0, 100.0, 50.0)), ("right", "left"));
        assert_eq!(sides(&curve, left, Area::new(20.0, 200.0, 100.0, 50.0)), ("bottom", "top"));
        assert_eq!(sides(&curve, left, Area::new(-300.0, 20.0, 100.0, 50.0)), ("left", "right"));
        let named = Edge { from_side: "top".into(), ..Edge::default() };
        assert_eq!(sides(&named, left, Area::new(300.0, 0.0, 100.0, 50.0)), ("top", "left"));

        let elbow = Edge { line: "elbow".into(), ..Edge::default() };
        assert_eq!(route(&elbow, left, Area::new(300.0, 0.0, 100.0, 50.0)), [at(100.0, 25.0), at(300.0, 25.0)]);
        let step = route(&elbow, left, Area::new(300.0, 100.0, 100.0, 50.0));
        assert_eq!(step, [at(100.0, 25.0), at(200.0, 25.0), at(200.0, 125.0), at(300.0, 125.0)]);
        // One back to an earlier step goes round both boxes and through neither.
        let back = Edge { from_side: "right".into(), to_side: "left".into(), ..elbow };
        let (from, to) = (Area::new(300.0, 0.0, 100.0, 50.0), left);
        let round = route(&back, from, to);
        assert_eq!((round[0], *round.last().unwrap()), (at(400.0, 25.0), at(0.0, 25.0)));
        for part in round.windows(2) {
            assert!(part[0].x == part[1].x || part[0].y == part[1].y, "{round:?}");
            let line = Area::between(part[0], part[1]);
            assert!(!line.touches(&from.grown(-1.0)) && !line.touches(&to.grown(-1.0)), "{round:?}");
        }
        assert_eq!(middle(&step), at(200.0, 75.0));
        assert_eq!(relation("many", at(0.0, 0.0), at(100.0, 0.0), 12.0).len(), 2);
        assert_eq!(relation("one", at(0.0, 0.0), at(100.0, 0.0), 12.0), [(at(88.0, 6.0), at(88.0, -6.0))]);
        assert_eq!(head(at(0.0, 0.0), at(100.0, 0.0), 10.0)[0], at(100.0, 0.0));
    }

    #[test]
    fn a_screen_reader_hears_what_a_node_is_joined_to() {
        let mut board = nested();
        let joined = |to: &str| Edge { from: "b".into(), to: to.into(), ..Edge::default() };
        board.edges = vec![joined("round"), joined("turn")];
        assert_eq!(board.reads(&board.nodes[3]), "b, box, connected to round and turn");
        assert_eq!(text_lines("# Title\nbody #1"), [("Title".to_string(), true), ("body #1".to_string(), false)]);
    }
}
