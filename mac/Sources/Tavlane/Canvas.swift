import Foundation
import TavlaneCore

// Design: what a page of it has and the geometry it is drawn by, without a view. A page is a canvas of the
// core. The same rules as `Canvas.cs` in the Windows app, with its tests: change both.

nonisolated private extension KeyedDecodingContainer {
    func text(_ key: Key) throws -> String { try decodeIfPresent(String.self, forKey: key) ?? "" }
    func number(_ key: Key) throws -> Double { try decodeIfPresent(Double.self, forKey: key) ?? 0 }
    func flag(_ key: Key) throws -> Bool { try decodeIfPresent(Bool.self, forKey: key) ?? false }
}

/// A canvas as lists show it: no document.
nonisolated struct CanvasInfo: Decodable, Identifiable, Equatable {
    /// Its name for people and agents: `WEB-C1`.
    let id: String
    var name = ""
    var nodes = 0
    /// The nodes outside any group, when that is not all of them.
    var items: Int?
    var openComments = 0
    var archived = false
    /// Only in a search's answer.
    var projectId = ""
    var updatedAt: Int64 = 0

    /// "3 items": a diagram is one, however many shapes are in it.
    var counts: String {
        let count = items ?? nodes
        return count == 1 ? "1 item" : "\(count) items"
    }

    private enum Key: String, CodingKey { case id, name, nodes, items, openComments, archived, projectId, updatedAt }

    init(from decoder: any Decoder) throws {
        let from = try decoder.container(keyedBy: Key.self)
        id = try from.decode(String.self, forKey: .id)
        name = try from.text(.name)
        nodes = Int(try from.number(.nodes))
        items = try from.decodeIfPresent(Int.self, forKey: .items)
        openComments = Int(try from.number(.openComments))
        archived = try from.flag(.archived)
        projectId = try from.text(.projectId)
        updatedAt = Int64(try from.number(.updatedAt))
    }
}

/// A row of a table: a list of cells, or `{cells, key}` for a key row.
nonisolated struct CanvasRow: Decodable, Equatable {
    var cells: [String]
    var key = false

    init(_ cells: [String], key: Bool = false) { (self.cells, self.key) = (cells, key) }

    init(from decoder: any Decoder) throws {
        var value = try JSONValue(from: decoder)
        if case .object(let fields) = value {
            key = fields["key"] == .bool(true)
            value = fields["cells"] ?? .array([])
        }
        guard case .array(let list) = value else {
            cells = []
            return
        }
        cells = list.map { if case .string(let text) = $0 { text } else if case .null = $0 { "" } else { "\($0.plain)" } }
    }

    /// As the core takes it.
    var plain: Any { key ? ["cells": cells, "key": true] as [String: Any] : cells }
}

nonisolated struct CanvasNode: Decodable, Identifiable, Equatable {
    var id = ""
    var kind = ""
    var x = 0.0
    var y = 0.0
    var width = 0.0
    var height = 0.0
    var text = ""
    var label = ""
    var color = ""
    var shape = ""
    var rows: [CanvasRow] = []
    var image = ""
    /// A task node's work item as people name it (`WEB-12`), with what the core read for it.
    var task = ""
    var taskId = ""
    var title = ""
    var status = ""
    var missing = false
    /// A prototype node's prototype (`WEB-P3`), its id in the store, its version, and the option it shows
    /// ("" is the picked one). `title` and `status` are its name and state.
    var prototype = ""
    var prototypeId = ""
    var option = ""
    var version = 0
    /// The Mermaid text a group was made from.
    var mermaid = ""
    /// The id of the group node it is in.
    var group = ""

    init() {}

    private enum Key: String, CodingKey {
        case id, kind = "type", x, y, width, height, text, label, color, shape, rows, image, task, taskId, title, status
        case missing, prototype, prototypeId, option, version, mermaid, group
    }

    init(from decoder: any Decoder) throws {
        let from = try decoder.container(keyedBy: Key.self)
        id = try from.text(.id)
        kind = try from.text(.kind)
        (x, y) = (try from.number(.x), try from.number(.y))
        (width, height) = (try from.number(.width), try from.number(.height))
        (text, label, color, shape) = (try from.text(.text), try from.text(.label), try from.text(.color), try from.text(.shape))
        rows = try from.decodeIfPresent([CanvasRow].self, forKey: .rows) ?? []
        (image, task, taskId) = (try from.text(.image), try from.text(.task), try from.text(.taskId))
        (title, status, missing) = (try from.text(.title), try from.text(.status), try from.flag(.missing))
        (prototype, prototypeId, option) = (try from.text(.prototype), try from.text(.prototypeId), try from.text(.option))
        version = Int(try from.number(.version))
        (mermaid, group) = (try from.text(.mermaid), try from.text(.group))
    }

    var box: CGRect { CGRect(x: x, y: y, width: width, height: height) }
    /// A frame has its name above it: a prototype, and a diagram (a group that is in no other).
    var isFrame: Bool { kind == "prototype" || isDiagram }
    var isDiagram: Bool { kind == "group" && group.isEmpty }
    /// What can be put into a diagram by dropping it there. Frames never join one.
    var joins: Bool { kind != "group" && kind != "prototype" }
    /// What a flow's steps are: they have an arrow at each side that adds the next one.
    var hasNext: Bool { ["shape", "task", "text", "table"].contains(kind) }

    var stateTitle: String { status == "approved" ? "Approved" : status == "review" ? "In review" : "Draft" }

    /// The node's kind in a word, as a person would name it.
    var kindName: String {
        switch kind {
        case "shape": ["diamond": "Diamond", "ellipse": "Ellipse", "rounded": "Rounded box"][shape] ?? "Box"
        case "text": "Note"
        case "table": "Table"
        case "image": "Picture"
        case "group": isDiagram ? "Diagram" : "Group"
        case "task": "Task"
        case "prototype": "Prototype"
        default: kind
        }
    }

    /// What the node shows as its one line.
    var says: String {
        switch kind {
        case "text", "shape": text
        case "task": missing ? "Task not found" : "\(task) \(title)"
        case "prototype": missing ? "Prototype not found" : title
        default: label
        }
    }

    /// Its words on one line, 120 letters at most.
    var line: String {
        let words = says.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        return words.count > 120 ? words.prefix(119) + "…" : words
    }

    /// Its first words, short enough to stand in a line with others; its kind when it has none.
    func short(_ most: Int = 24) -> String {
        let first = says.trimmingCharacters(in: .whitespacesAndNewlines).split(separator: "\n").first.map(String.init) ?? ""
        let words = first.trimmingCharacters(in: .whitespaces)
        if words.isEmpty { return kindName }
        return words.count <= most ? words : words.prefix(most - 1).trimmingCharacters(in: CharacterSet(charactersIn: " .,")) + "…"
    }

    /// A shape's name, or "text".
    var shapeName: String { kind == "text" ? "text" : shape.isEmpty ? "rectangle" : shape }
}

nonisolated struct CanvasEdge: Decodable, Identifiable, Equatable {
    var id = ""
    var from = ""
    var to = ""
    var fromSide = ""
    var toSide = ""
    /// "" is no head at the start; "arrow" is one; "one" and "many" are the ends of a relation.
    var fromEnd = ""
    /// "" is an arrow head at the end; "none" is a plain line; "one" and "many" as at the start.
    var toEnd = ""
    var label = ""
    var color = ""
    /// "" is a curve; "elbow" runs along the axes.
    var line = ""

    init(id: String = "", from: String = "", to: String = "", fromSide: String = "", toSide: String = "", line: String = "") {
        (self.id, self.from, self.to) = (id, from, to)
        (self.fromSide, self.toSide, self.line) = (fromSide, toSide, line)
    }

    private enum Key: String, CodingKey { case id, from = "fromNode", to = "toNode", fromSide, toSide, fromEnd, toEnd, label, color, line }

    init(from decoder: any Decoder) throws {
        let read = try decoder.container(keyedBy: Key.self)
        (id, from, to) = (try read.text(.id), try read.text(.from), try read.text(.to))
        (fromSide, toSide) = (try read.text(.fromSide), try read.text(.toSide))
        (fromEnd, toEnd) = (try read.text(.fromEnd), try read.text(.toEnd))
        (label, color, line) = (try read.text(.label), try read.text(.color), try read.text(.line))
    }
}

/// A comment on a page: what a person asks an agent to change, open until resolved.
nonisolated struct CanvasComment: Decodable, Identifiable, Equatable {
    var id = 0
    var text = ""
    /// Who wrote it: an agent's name, or "" for the app.
    var author = ""
    var createdAt: Int64 = 0
    /// The id of the node or arrow it is pinned to; "" for a spot or the whole page.
    var on = ""
    var x: Double?
    var y: Double?
    var resolved = false
    var reply = ""

    init() {}

    private enum Key: String, CodingKey { case id, text, author, createdAt, on, x, y, resolved, reply }

    init(from decoder: any Decoder) throws {
        let from = try decoder.container(keyedBy: Key.self)
        id = Int(try from.number(.id))
        (text, author, on, reply) = (try from.text(.text), try from.text(.author), try from.text(.on), try from.text(.reply))
        createdAt = Int64(try from.number(.createdAt))
        (x, y) = (try from.decodeIfPresent(Double.self, forKey: .x), try from.decodeIfPresent(Double.self, forKey: .y))
        resolved = try from.flag(.resolved)
    }

    var spot: CGPoint? { x.flatMap { x in y.map { CGPoint(x: x, y: $0) } } }
}

/// One page with its document (the core's `get_canvas`).
nonisolated struct CanvasBoard: Decodable, Equatable {
    var id = ""
    var name = ""
    var openComments = 0
    var archived = false
    var nodes: [CanvasNode] = []
    var edges: [CanvasEdge] = []
    /// Where the pictures of its image nodes are, when it has any.
    var imageFolder = ""
    private(set) var byID: [String: Int] = [:]

    init(nodes: [CanvasNode] = [], edges: [CanvasEdge] = []) {
        (self.nodes, self.edges) = (nodes, edges)
        index()
    }

    private enum Key: String, CodingKey { case id, name, openComments, archived, nodes, edges, imageFolder }

    init(from decoder: any Decoder) throws {
        let from = try decoder.container(keyedBy: Key.self)
        (id, name, imageFolder) = (try from.text(.id), try from.text(.name), try from.text(.imageFolder))
        openComments = Int(try from.number(.openComments))
        archived = try from.flag(.archived)
        nodes = try from.decodeIfPresent([CanvasNode].self, forKey: .nodes) ?? []
        edges = try from.decodeIfPresent([CanvasEdge].self, forKey: .edges) ?? []
        index()
    }

    private mutating func index() {
        byID = Dictionary(nodes.enumerated().map { ($0.element.id, $0.offset) }, uniquingKeysWith: { $1 })
    }

    func node(_ id: String?) -> CanvasNode? { id.flatMap { byID[$0] }.map { nodes[$0] } }
    func edge(_ id: String?) -> CanvasEdge? { edges.first { $0.id == id } }

    /// How deep a node sits in groups: 0 at the top.
    func depth(_ node: CanvasNode) -> Int {
        var (depth, at) = (0, node)
        while depth < 64, let group = self.node(at.group) { (depth, at) = (depth + 1, group) }
        return depth
    }

    /// Back to front: groups first, the outer ones under the ones in them, then the rest in the document's order.
    var drawOrder: [CanvasNode] {
        let groups = nodes.enumerated().filter { $0.element.kind == "group" }.map { ($0.element, depth($0.element), $0.offset) }
        return groups.sorted { ($0.1, $0.2) < ($1.1, $1.2) }.map(\.0) + nodes.filter { $0.kind != "group" }
    }

    /// The node under a point: the one drawn last there, a group only when nothing in it is.
    func hit(_ p: CGPoint) -> CanvasNode? { drawOrder.last { CanvasPlan.holds($0, p) } }

    /// The node a press on `node` means: the frame it is in while no diagram is open (`level` is ""), and
    /// inside the open diagram the node itself, or the group in it that has it.
    func at(_ node: CanvasNode, level: String) -> CanvasNode {
        var at = node
        for _ in 0..<64 {
            guard at.group != level, let group = self.node(at.group) else { break }
            at = group
        }
        return at
    }

    /// The node Tab goes to from the selected one, through the frames or what is in the open diagram. Nil
    /// past either end, where Tab leaves the page.
    func next(_ selected: String?, by step: Int, level: String = "") -> CanvasNode? {
        let order = CanvasPlan.readingOrder(nodes.filter { $0.group == level })
        guard let at = order.firstIndex(where: { $0.id == selected }) else { return step > 0 ? order.first : order.last }
        return order.indices.contains(at + step) ? order[at + step] : nil
    }

    /// The ids given and every node inside one of them, however deep: what moves with a group.
    func withInside(_ ids: some Sequence<String>) -> Set<String> {
        var all = Set(ids)
        var added = true
        while added {
            added = false
            for node in nodes where !node.group.isEmpty && all.contains(node.group) && all.insert(node.id).inserted { added = true }
        }
        return all
    }

    /// `About, box, connected to Home and Contact`.
    func reads(_ node: CanvasNode) -> String {
        var says = node.line.isEmpty ? node.kindName : "\(node.line), \(node.kindName.lowercased())"
        if node.kind == "prototype", !node.missing { says += ", version \(node.version), \(node.stateTitle.lowercased())" }
        var ids: [String] = []
        for edge in edges {
            let other = edge.from == node.id ? edge.to : edge.to == node.id ? edge.from : ""
            if !other.isEmpty, !ids.contains(other) { ids.append(other) }
        }
        var names = ids.compactMap { self.node($0) }.map { $0.line.isEmpty ? $0.kindName.lowercased() : $0.line }
        guard let last = names.last else { return says }
        if names.count == 1 { return "\(says), connected to \(last)" }
        if names.count > 4 { names = names.prefix(3) + ["\(names.count - 3) more"] }
        return "\(says), connected to \(names.dropLast().joined(separator: ", ")) and \(names[names.count - 1])"
    }

    func route(_ edge: CanvasEdge) -> [CGPoint]? {
        guard let from = node(edge.from), let to = node(edge.to) else { return nil }
        return CanvasPlan.route(edge, from.box, to.box)
    }

    /// The arrow a point is on, within `reach` of its line. The last drawn wins.
    func edge(at p: CGPoint, reach: Double) -> CanvasEdge? {
        edges.last { edge in
            guard let route = route(edge) else { return false }
            return zip(route, route.dropFirst()).contains { CanvasPlan.away($0, $1, p) <= reach }
        }
    }

    /// Where a comment's marker sits: the top right corner of its node, the middle of its arrow, or its spot.
    /// Nil for one on the whole page and for one whose node or arrow is gone.
    func marker(_ comment: CanvasComment) -> CGPoint? {
        if comment.on.isEmpty { return comment.spot }
        if let node = node(comment.on) { return CGPoint(x: node.box.maxX, y: node.y) }
        return edge(comment.on).flatMap(route).map(CanvasPlan.middle)
    }

    /// What a comment is on, in a few words: "About page", "Page", "Spot", "Arrow".
    func place(_ comment: CanvasComment) -> String {
        if comment.on.isEmpty { return comment.spot == nil ? "Page" : "Spot" }
        return node(comment.on)?.short() ?? (edge(comment.on) == nil ? "Removed" : "Arrow")
    }

    /// The word beside a diagram's name: "ER, 3 tables", "Flow", or "New" while nothing is in it.
    func facts(_ diagram: CanvasNode) -> String {
        let inside = withInside([diagram.id])
        if inside.count <= 1 { return "New" }
        let tables = nodes.count { $0.kind == "table" && inside.contains($0.id) }
        return tables == 0 ? "Flow" : "ER, \(tables) \(tables == 1 ? "table" : "tables")"
    }
}

nonisolated extension CGRect {
    /// Unlike `intersects`, true for a box without a size inside another.
    func touches(_ other: CGRect) -> Bool {
        minX < other.maxX && other.minX < maxX && minY < other.maxY && other.minY < maxY
    }

    /// The right and bottom edges are in it.
    func holds(_ p: CGPoint) -> Bool { p.x >= minX && p.x <= maxX && p.y >= minY && p.y <= maxY }
    func grown(_ by: CGFloat) -> CGRect { insetBy(dx: -by, dy: -by) }

    init(_ a: CGPoint, _ b: CGPoint) {
        self.init(x: min(a.x, b.x), y: min(a.y, b.y), width: abs(a.x - b.x), height: abs(a.y - b.y))
    }
}

/// The part of a page that shows: `scale` points for one unit of it, and the point of it at the top left.
nonisolated struct CanvasView: Equatable {
    var scale: CGFloat = 1
    var x: CGFloat = 0
    var y: CGFloat = 0

    static let smallest: CGFloat = 0.1
    static let largest: CGFloat = 4
    /// One press of zoom in or out.
    static let step: CGFloat = 1.2

    func toScreen(_ p: CGPoint) -> CGPoint { CGPoint(x: (p.x - x) * scale, y: (p.y - y) * scale) }
    func toScreen(_ box: CGRect) -> CGRect {
        CGRect(origin: toScreen(box.origin), size: CGSize(width: box.width * scale, height: box.height * scale))
    }
    func toCanvas(_ p: CGPoint) -> CGPoint { CGPoint(x: x + p.x / scale, y: y + p.y / scale) }
    func shown(_ size: CGSize) -> CGRect { CGRect(x: x, y: y, width: size.width / scale, height: size.height / scale) }

    /// Dragged by this many points: the content follows the pointer.
    func moved(_ dx: CGFloat, _ dy: CGFloat) -> CanvasView { CanvasView(scale: scale, x: x - dx / scale, y: y - dy / scale) }

    /// Zoomed by `factor` with what is under a point of the screen staying under it.
    func zoomed(at p: CGPoint, by factor: CGFloat) -> CanvasView {
        // Fit may show a very large page smaller than a hand zooms out: from there it only goes in.
        let to = min(max(scale * factor, min(scale, Self.smallest)), Self.largest)
        let held = toCanvas(p)
        return CanvasView(scale: to, x: held.x - p.x / to, y: held.y - p.y / to)
    }

    func centered(on box: CGRect, _ size: CGSize) -> CanvasView {
        CanvasView(scale: scale, x: box.midX - size.width / scale / 2, y: box.midY - size.height / scale / 2)
    }

    /// Part of the way to another view. The scale goes by equal factors, so the zoom looks even, and the
    /// middle of the page goes straight there.
    func toward(_ other: CanvasView, _ progress: CGFloat, _ size: CGSize) -> CanvasView {
        if progress >= 1 { return other }
        let to = scale * pow(other.scale / scale, progress)
        let middle = CGPoint(x: size.width / 2, y: size.height / 2)
        let (a, b) = (toCanvas(middle), other.toCanvas(middle))
        return CanvasView(
            scale: to, x: a.x + (b.x - a.x) * progress - size.width / to / 2, y: a.y + (b.y - a.y) * progress - size.height / to / 2)
    }

    /// The whole content in a page of this size, centered, never larger than `largest`.
    static func fit(_ content: CGRect?, _ size: CGSize, margin: CGFloat = 48, largest: CGFloat = 1) -> CanvasView {
        guard let box = content, size.width > 0, size.height > 0 else { return CanvasView() }
        let wide = max(size.width - 2 * margin, 1) / max(box.width, 1)
        let high = max(size.height - 2 * margin, 1) / max(box.height, 1)
        return CanvasView(scale: min(max(min(wide, high), 0.02), largest)).centered(on: box, size)
    }
}

nonisolated enum CanvasPlan {
    /// Under this scale a node is its box, without its words.
    static let words: CGFloat = 0.4
    /// How tall a table's head and each of its rows are; the core sizes a table by the same.
    static let tableHead: CGFloat = 36
    static let tableRow: CGFloat = 26
    static let sides = ["top", "right", "bottom", "left"]

    static func bounds(_ nodes: some Sequence<CanvasNode>) -> CGRect? {
        nodes.reduce(nil as CGRect?) { all, node in all.map { join($0, node.box) } ?? node.box }
    }

    /// `union` that also counts a box without a size.
    static func join(_ a: CGRect, _ b: CGRect) -> CGRect {
        CGRect(CGPoint(x: min(a.minX, b.minX), y: min(a.minY, b.minY)), CGPoint(x: max(a.maxX, b.maxX), y: max(a.maxY, b.maxY)))
    }

    /// Rows from the top, each from the left. A node that starts above the middle of the first one of a row is in that row.
    static func readingOrder(_ nodes: [CanvasNode]) -> [CanvasNode] {
        var order: [CanvasNode] = []
        var row: [CanvasNode] = []
        for node in nodes.sorted(by: { ($0.y, $0.x) < ($1.y, $1.x) }) {
            if let first = row.first, node.y >= first.box.midY {
                order += row.sorted { $0.x < $1.x }
                row = []
            }
            row.append(node)
        }
        return order + row.sorted { $0.x < $1.x }
    }

    /// Whether a point is on the node's shape: an ellipse and a diamond leave their corners free.
    static func holds(_ node: CanvasNode, _ p: CGPoint) -> Bool {
        let box = node.box
        guard box.holds(p), box.width > 0, box.height > 0 else { return false }
        let (dx, dy) = ((p.x - box.midX) / (box.width / 2), (p.y - box.midY) / (box.height / 2))
        return switch node.shape {
        case "ellipse": dx * dx + dy * dy <= 1
        case "diamond": abs(dx) + abs(dy) <= 1
        default: true
        }
    }

    /// The middle of a side of a box. Every shape touches its box there.
    static func anchor(_ box: CGRect, _ side: String) -> CGPoint {
        switch side {
        case "top": CGPoint(x: box.midX, y: box.minY)
        case "bottom": CGPoint(x: box.midX, y: box.maxY)
        case "left": CGPoint(x: box.minX, y: box.midY)
        default: CGPoint(x: box.maxX, y: box.midY)
        }
    }

    /// The sides an arrow leaves and arrives at: the ones it names, else the pair that face each other along
    /// the longer way between the two boxes.
    static func sides(_ edge: CanvasEdge, _ from: CGRect, _ to: CGRect) -> (from: String, to: String) {
        let (dx, dy) = (to.midX - from.midX, to.midY - from.midY)
        // Boxes that overlap along one axis are joined along the other, whatever their centers say.
        let apartX = max(to.minX - from.maxX, from.minX - to.maxX)
        let apartY = max(to.minY - from.maxY, from.minY - to.maxY)
        let across = apartX >= 0 || apartY >= 0 ? apartX >= apartY : abs(dx) >= abs(dy)
        let pair = across ? (dx >= 0 ? ("right", "left") : ("left", "right")) : (dy >= 0 ? ("bottom", "top") : ("top", "bottom"))
        return (edge.fromSide.isEmpty ? pair.0 : edge.fromSide, edge.toSide.isEmpty ? pair.1 : edge.toSide)
    }

    static func isSideways(_ side: String) -> Bool { side == "left" || side == "right" }

    static func opposite(_ side: String) -> String {
        ["left": "right", "right": "left", "top": "bottom"][side] ?? "top"
    }

    static func out(_ side: String) -> (x: CGFloat, y: CGFloat) {
        switch side {
        case "left": (-1, 0)
        case "top": (0, -1)
        case "bottom": (0, 1)
        default: (1, 0)
        }
    }

    /// Where a curve leaves, its two control points, and where it arrives: square to its sides, half the way
    /// between the two ends long.
    static func curve(_ a: CGPoint, _ leave: String, _ b: CGPoint, _ arrive: String) -> [CGPoint] {
        func control(_ at: CGPoint, _ side: String) -> CGPoint {
            let reach = max(24, abs(isSideways(side) ? b.x - a.x : b.y - a.y) / 2)
            let way = out(side)
            return CGPoint(x: at.x + way.x * reach, y: at.y + way.y * reach)
        }
        return [a, control(a, leave), control(b, arrive), b]
    }

    /// A curve as short straight parts, for what measures a line or is pressed on it.
    static func along(_ curve: [CGPoint]) -> [CGPoint] {
        (0...16).map { part in
            if part == 0 { return curve[0] }
            if part == 16 { return curve[3] }
            let t = CGFloat(part) / 16
            let u = 1 - t
            let weights = [u * u * u, 3 * u * u * t, 3 * u * t * t, t * t * t]
            return zip(curve, weights).reduce(CGPoint.zero) { CGPoint(x: $0.x + $1.0.x * $1.1, y: $0.y + $1.0.y * $1.1) }
        }
    }

    /// The points an arrow runs through: an elbow's corners, or a curve in short straight parts.
    static func route(_ edge: CanvasEdge, _ from: CGRect, _ to: CGRect) -> [CGPoint] {
        let (leave, arrive) = sides(edge, from, to)
        let (a, b) = (anchor(from, leave), anchor(to, arrive))
        guard edge.line == "elbow" else { return along(curve(a, leave, b, arrive)) }
        // Straight ahead, or with one step across half way.
        let (first, last) = (out(leave), out(arrive))
        if first.x == -last.x, first.y == -last.y, (b.x - a.x) * first.x + (b.y - a.y) * first.y > 0 {
            if isSideways(leave) {
                if a.y == b.y { return [a, b] }
                let middle = (a.x + b.x) / 2
                return [a, CGPoint(x: middle, y: a.y), CGPoint(x: middle, y: b.y), b]
            }
            if a.x == b.x { return [a, b] }
            let half = (a.y + b.y) / 2
            return [a, CGPoint(x: a.x, y: half), CGPoint(x: b.x, y: half), b]
        }
        // One turn, when that goes on the way it leaves and comes in from outside.
        if isSideways(leave) != isSideways(arrive) {
            let turn = isSideways(leave) ? CGPoint(x: b.x, y: a.y) : CGPoint(x: a.x, y: b.y)
            if (turn.x - a.x) * first.x + (turn.y - a.y) * first.y >= stub, (turn.x - b.x) * last.x + (turn.y - b.y) * last.y >= stub {
                return [a, turn, b]
            }
        }
        return around(a, leave, b, arrive, from, to)
    }

    /// How far an arrow with corners goes straight out of a shape before it turns.
    private static let stub: CGFloat = 20

    private struct Stop: Hashable {
        var x: Int
        var y: Int
        var way: Int
    }

    /// The way round for an arrow that can't go straight there, such as one back to an earlier step: the
    /// shortest with the fewest corners, along lines beside and between the two boxes and never through them.
    private static func around(
        _ a: CGPoint, _ leave: String, _ b: CGPoint, _ arrive: String, _ from: CGRect, _ to: CGRect
    ) -> [CGPoint] {
        let (first, last) = (out(leave), out(arrive))
        let start = CGPoint(x: a.x + first.x * stub, y: a.y + first.y * stub)
        let end = CGPoint(x: b.x + last.x * stub, y: b.y + last.y * stub)
        // Lines between two boxes that are close lie half way, so the arrow isn't drawn along an edge.
        let xs = Set<CGFloat>([
            start.x, end.x, from.minX - stub, from.maxX + stub, to.minX - stub, to.maxX + stub, (from.maxX + to.minX) / 2, (to.maxX + from.minX) / 2,
        ]).sorted()
        let ys = Set<CGFloat>([
            start.y, end.y, from.minY - stub, from.maxY + stub, to.minY - stub, to.maxY + stub, (from.maxY + to.minY) / 2, (to.maxY + from.minY) / 2,
        ]).sorted()
        let ways: [(x: Int, y: Int)] = [(1, 0), (-1, 0), (0, 1), (0, -1)]
        func way(_ of: (x: CGFloat, y: CGFloat)) -> Int { ways.firstIndex { CGFloat($0.x) == of.x && CGFloat($0.y) == of.y } ?? 0 }
        func crosses(_ box: CGRect, _ p: CGPoint, _ q: CGPoint) -> Bool {
            max(p.x, q.x) > box.minX && min(p.x, q.x) < box.maxX && max(p.y, q.y) > box.minY && min(p.y, q.y) < box.maxY
        }
        // Dijkstra over the crossings of these lines (64 at most, four ways in), with the way it came in,
        // since a corner has a price.
        let begins = Stop(x: xs.firstIndex(of: start.x) ?? 0, y: ys.firstIndex(of: start.y) ?? 0, way: way(first))
        var best: [Stop: CGFloat] = [begins: 0]
        var before: [Stop: Stop] = [:]
        var open: Set<Stop> = [begins]
        while let at = open.min(by: { (best[$0] ?? 0) < (best[$1] ?? 0) }) {
            open.remove(at)
            let here = CGPoint(x: xs[at.x], y: ys[at.y])
            if here == end {
                var points = [b, end]
                var step: Stop? = at
                while let stop = step {
                    points.append(CGPoint(x: xs[stop.x], y: ys[stop.y]))
                    step = before[stop]
                }
                return straightened((points + [a]).reversed())
            }
            for (index, step) in ways.enumerated() {
                // Never back the way it came.
                if step.x == -ways[at.way].x, step.y == -ways[at.way].y { continue }
                let next = Stop(x: at.x + step.x, y: at.y + step.y, way: index)
                guard xs.indices.contains(next.x), ys.indices.contains(next.y) else { continue }
                let there = CGPoint(x: xs[next.x], y: ys[next.y])
                if crosses(from, here, there) || crosses(to, here, there) { continue }
                let arrives = there == end && !(CGFloat(step.x) == -last.x && CGFloat(step.y) == -last.y)
                let corners: CGFloat = (index == at.way ? 0 : 40) + (arrives ? 40 : 0)
                let cost: CGFloat = (best[at] ?? 0) + abs(there.x - here.x) + abs(there.y - here.y) + corners
                if let known = best[next], known <= cost { continue }
                best[next] = cost
                before[next] = at
                open.insert(next)
            }
        }
        // The boxes overlap so that nothing is free: straight there.
        return straightened([a, isSideways(leave) ? CGPoint(x: b.x, y: a.y) : CGPoint(x: a.x, y: b.y), b])
    }

    /// Without the points that lie on a straight part.
    private static func straightened(_ points: [CGPoint]) -> [CGPoint] {
        var kept: [CGPoint] = []
        for point in points {
            if kept.last == point { continue }
            if kept.count > 1 {
                let (one, two) = (kept[kept.count - 2], kept[kept.count - 1])
                if (one.x == point.x && two.x == point.x) || (one.y == point.y && two.y == point.y) { kept.removeLast() }
            }
            kept.append(point)
        }
        return kept
    }

    /// The three corners of the head of an arrow that ends at `tip` coming from `before`.
    static func head(_ before: CGPoint, _ tip: CGPoint, size: CGFloat = 10) -> [CGPoint] {
        let length = hypot(tip.x - before.x, tip.y - before.y)
        if length < 0.001 { return [tip, tip, tip] }
        let (dx, dy) = ((tip.x - before.x) / length, (tip.y - before.y) / length)
        let back = CGPoint(x: tip.x - dx * size, y: tip.y - dy * size)
        let half = size * 0.45
        return [tip, CGPoint(x: back.x - dy * half, y: back.y + dx * half), CGPoint(x: back.x + dy * half, y: back.y - dx * half)]
    }

    /// The strokes at the end of a relation's line: a crow's foot for many, a bar across for one.
    static func relation(_ end: String, _ before: CGPoint, _ tip: CGPoint, size: CGFloat = 12) -> [[CGPoint]] {
        let length = hypot(tip.x - before.x, tip.y - before.y)
        guard length >= 0.001, end == "one" || end == "many" else { return [] }
        let (dx, dy) = ((tip.x - before.x) / length, (tip.y - before.y) / length)
        let half = size / 2
        let back = CGPoint(x: tip.x - dx * size, y: tip.y - dy * size)
        func beside(_ p: CGPoint, _ by: CGFloat) -> CGPoint { CGPoint(x: p.x - dy * by, y: p.y + dx * by) }
        return end == "many" ? [[back, beside(tip, half)], [back, beside(tip, -half)]] : [[beside(back, half), beside(back, -half)]]
    }

    /// The point half way along a route: where the arrow's label sits.
    static func middle(_ route: [CGPoint]) -> CGPoint {
        let parts = zip(route, route.dropFirst()).map { ($0, $1, hypot($1.x - $0.x, $1.y - $0.y)) }
        var left = parts.reduce(CGFloat(0)) { $0 + $1.2 } / 2
        for (a, b, length) in parts {
            if length >= left, length > 0 {
                let t = left / length
                return CGPoint(x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t)
            }
            left -= length
        }
        return route.first ?? .zero
    }

    /// The box an arrow's route lies in, for telling whether it is in view.
    static func around(_ route: [CGPoint]) -> CGRect {
        guard let first = route.first else { return .zero }
        return route.reduce(CGRect(origin: first, size: .zero)) { join($0, CGRect(origin: $1, size: .zero)) }.grown(12)
    }

    /// How far a point is from a line between two points.
    static func away(_ a: CGPoint, _ b: CGPoint, _ p: CGPoint) -> CGFloat {
        let (dx, dy) = (b.x - a.x, b.y - a.y)
        let length = dx * dx + dy * dy
        let along = length == 0 ? 0 : min(max(((p.x - a.x) * dx + (p.y - a.y) * dy) / length, 0), 1)
        return hypot(p.x - (a.x + along * dx), p.y - (a.y + along * dy))
    }

    /// Whether a table is an entity's: every row a column's name, its type, and its keys (FK, UK).
    static func isEntity(_ rows: [CanvasRow]) -> Bool {
        !rows.isEmpty && rows.contains { $0.key || $0.cells.count == 3 } && rows.allSatisfy { row in
            (1...3).contains(row.cells.count) && (row.cells.count < 3 || row.cells[2].split { ", ".contains($0) }.allSatisfy { $0 == "FK" || $0 == "UK" })
        }
    }

    /// A text node's lines as the page shows them: one that starts with `#` is a heading, without its marks.
    static func lines(_ text: String) -> [(text: String, isHeading: Bool)] {
        text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n").map { line in
            let marks = line.prefix { $0 == "#" }.count
            let rest = line.dropFirst(marks)
            let isHeading = (1...6).contains(marks) && rest.hasPrefix(" ")
            return (isHeading ? rest.trimmingCharacters(in: .whitespaces) : line, isHeading)
        }
    }
}

/// The text a person gives an agent so that it draws in Design: it names the project, the page, and the commands.
enum DesignRequest {
    static func prototype(_ project: Project, page: String?) -> String {
        """
        Make a prototype for the project "\(project.name)" (\(project.key)) in Tavlane, and put it on \(place(page)).
        Read the project first: tavlane handoff \(project.key)
        A prototype is one folder of plain HTML, CSS and JavaScript with index.html first: no build step, nothing from the network, sample data inline, and every button does something.
        Save it with: tavlane prototype-add \(project.key) "<name>" --folder <folder>\(page.map { " --canvas \($0)" } ?? "")
        What it should show:\u{20}
        """
    }

    static func any(_ project: Project, page: String?) -> String {
        """
        Add a design for the project "\(project.name)" (\(project.key)) in Tavlane to \(place(page)).
        Read the project first: tavlane handoff \(project.key)
        A flow or an ER diagram is Mermaid text (flowchart or erDiagram): tavlane \(page.map { "canvas-edit \($0)" } ?? "canvas-add \(project.key) \"Page 1\"") --mermaid @diagram.mmd
        A page to click through is a folder with index.html: tavlane prototype-add \(project.key) "<name>" --folder <folder>\(page.map { " --canvas \($0)" } ?? "")
        What it should show:\u{20}
        """
    }

    private static func place(_ page: String?) -> String { page.map { "its design page \($0)" } ?? "its first design page" }
}

/// What Design and the sidebar read. Lists and counts read no document; the open page's is read once, and
/// again only after the store changed.
@Observable
final class CanvasModel {
    @ObservationIgnored private unowned let model: AppModel
    /// The open page; the one each project was on comes back until the app closes.
    var openID: String? {
        didSet {
            guard openID != oldValue else { return }
            editor.reset()
            guard let openID, let project = model.selectedProject else { return }
            last[project.id] = openID
            if let page = pages(project).first(where: { $0.id == openID }) { model.noteOpened(.design, openID, in: project.id, page.name) }
        }
    }
    @ObservationIgnored private var last: [String: String] = [:]
    @ObservationIgnored private var listed: (revision: UInt64, project: String, pages: [CanvasInfo])?
    @ObservationIgnored private var kept: (revision: UInt64, id: String, board: CanvasBoard?)?
    @ObservationIgnored private var noted: (revision: UInt64, id: String, comments: [CanvasComment])?
    /// How many documents were read: a list or a count reads none.
    @ObservationIgnored private(set) var documentReads = 0
    /// Where each page is looked at, until the app closes.
    @ObservationIgnored var views: [String: CanvasView] = [:]
    /// Diagrams added as an ER diagram, so an empty one goes on saying so under another name.
    @ObservationIgnored var er: Set<String> = []
    /// Nodes to choose and bring into view once their page is open.
    var going: [String]?
    var showsComments = false
    /// The spot the next comment is on.
    var spot: CGPoint?
    @ObservationIgnored private(set) lazy var editor = CanvasEditor(model, self)
    /// Kept, so that a page is as it was left.
    @ObservationIgnored private(set) lazy var sheet = DesignSheet(model, self)
    /// The prototype that is open over its page (`WEB-P3`).
    var prototypeID: String?
    @ObservationIgnored private(set) lazy var viewer = PrototypeViewer(model)

    init(_ model: AppModel) { self.model = model }

    /// The project's pages in their own order.
    func pages(_ project: Project) -> [CanvasInfo] {
        let revision = model.storeRevision
        if let listed, listed.revision == revision, listed.project == project.id { return listed.pages }
        let pages: [CanvasInfo] = read("list_canvases", ["project": project.id]) ?? []
        listed = (revision, project.id, pages)
        return pages
    }

    /// The open page, or nil when none is or it is gone (deleted or archived by an agent); `enter` opens another.
    var open: CanvasBoard? {
        let revision = model.storeRevision
        guard let openID else { return nil }
        if let kept, kept.revision == revision, kept.id == openID { return kept.board }
        documentReads += 1
        let board: CanvasBoard? = read("get_canvas", ["canvas": openID])
        kept = (revision, openID, board?.archived == false ? board : nil)
        return kept?.board
    }

    /// Opens the page the project was on, else its first. False when it has none.
    @discardableResult
    func enter(_ project: Project) -> Bool {
        if openID != nil, open != nil { return true }
        let pages = pages(project)
        openID = (pages.first { $0.id == last[project.id] } ?? pages.first)?.id
        return openID != nil
    }

    /// Another project has other pages.
    func leave() { (openID, prototypeID, spot) = (nil, nil, nil) }

    /// The page before (-1) or after (1) the open one; false at either end.
    @discardableResult
    func step(_ project: Project, by: Int) -> Bool {
        let pages = pages(project)
        let to = (pages.firstIndex { $0.id == openID } ?? -1) + by
        guard pages.indices.contains(to) else { return false }
        openID = pages[to].id
        return true
    }

    /// Opens a page, in its own project, with some of its nodes chosen and in view.
    func show(_ page: String, project: String, nodes: [String]? = nil) {
        if model.destination != .project(project) { model.destination = .project(project) }
        model.projectTab = .design
        openID = page
        going = nodes
    }

    func openPrototype(_ id: String) { prototypeID = id }

    /// The open page's comments, open and resolved, oldest first.
    var comments: [CanvasComment] {
        struct List: Decodable { let comments: [CanvasComment] }
        let revision = model.storeRevision
        guard let openID else { return [] }
        if let noted, noted.revision == revision, noted.id == openID { return noted.comments }
        let list: List? = read("list_canvas_comments", ["canvas": openID, "resolved": true])
        noted = (revision, openID, list?.comments ?? [])
        return list?.comments ?? []
    }

    @discardableResult
    func addComment(_ text: String, on: String = "", spot: CGPoint? = nil) -> Bool {
        guard let openID, !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return false }
        var args: [String: Any] = ["canvas": openID, "text": text]
        if let spot { (args["x"], args["y"]) = (spot.x, spot.y) } else if !on.isEmpty { args["on"] = on }
        return write("add_canvas_comment", args)
    }

    @discardableResult
    func resolve(_ comment: Int, reopen: Bool = false) -> Bool {
        guard let openID else { return false }
        return write("resolve_canvas_comment", ["canvas": openID, "comment": comment, "reopen": reopen])
    }

    /// Who made the newest change of the open page: an agent's name, or "" for the app.
    var lastActor: String {
        struct Change: Decodable { let actor: String? }
        struct History: Decodable { let history: [Change] }
        guard let openID else { return "" }
        let read: History? = read("get_canvas", ["canvas": openID, "view": "history"])
        return read?.history.first?.actor ?? ""
    }

    /// The ids of the prototypes that are on a page of the project.
    func placed(_ project: Project) -> Set<String> {
        let boards = pages(project).compactMap { page in page.id == openID ? open : read("get_canvas", ["canvas": page.id]) as CanvasBoard? }
        return Set(boards.flatMap(\.nodes).filter { $0.kind == "prototype" }.map(\.prototypeId))
    }

    /// A new, empty page, opened at once: `Page 2`, by the first number that is free.
    @discardableResult
    func create(_ project: Project) -> CanvasInfo? {
        let taken = Set(pages(project).map(\.name))
        let number = (1...).first { !taken.contains("Page \($0)") } ?? 1
        guard let made: CanvasInfo = model.attempt({ try model.store.canvas("create_canvas", ["project": project.id, "name": "Page \(number)"]) })
        else { return nil }
        model.reloadTasks()
        openID = made.id
        return made
    }

    @discardableResult
    func rename(_ page: String, _ name: String) -> Bool {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return !name.isEmpty && write("update_canvas", ["canvas": page, "name": name])
    }

    @discardableResult
    func movePage(_ page: String, to index: Int) -> Bool { write("move_canvas", ["canvas": page, "index": index]) }
    @discardableResult
    func duplicate(_ page: String) -> Bool { write("duplicate_canvas", ["canvas": page]) }
    /// Archived, a page leaves the list and keeps everything; the Archive lists it.
    @discardableResult
    func archive(_ page: String, _ archived: Bool = true) -> Bool {
        write(archived ? "archive_canvas" : "restore_canvas", ["canvas": page])
    }

    /// The app's own write: a refusal is shown, and the lists and counts are read again.
    private func write(_ tool: String, _ args: [String: Any]) -> Bool {
        guard model.attempt({ try model.store.canvas(tool, args) as Ignored }) != nil else { return false }
        model.reloadTasks()
        return true
    }

    /// A read that fails (a page that is gone) is an empty answer, not an error.
    private func read<T: Decodable>(_ tool: String, _ args: [String: Any]) -> T? {
        try? model.store.canvas(tool, args)
    }
}
