import Foundation
import TavlaneCore

// Editing a page of Design. Every edit is one `update_canvas` call with operations by id, the call an agent
// makes, so an edit here and an agent's edit of another node are both kept; each keeps the call that takes
// it back. What a gesture needs is in `CanvasEdits`, without a view. The same rules as `CanvasEdit.cs`.

/// A thin line that shows what a dragged node lines up with: upright at an x, or level at a y.
nonisolated struct CanvasGuide: Equatable {
    let isUpright: Bool
    let at: CGFloat
    let from: CGFloat
    let to: CGFloat
}

/// Where an arrow starts or ends: a node, its side, and a table's row (-1 for none).
nonisolated struct CanvasEnd: Equatable {
    let node: String
    var side = ""
    var row = -1
}

/// What `move_canvas_nodes` answers with: the nodes on their new page, and the call that puts them back.
nonisolated struct CanvasMoved: Decodable, Equatable {
    let canvas: String
    let nodes: [String]
    let undo: JSONValue
}

nonisolated enum CanvasEdits {
    typealias Fields = [String: Any]

    static let minWidth: CGFloat = 40
    static let minHeight: CGFloat = 24
    /// The room a diagram's frame keeps around what is in it.
    static let inset: CGFloat = 24

    /// The core keeps places and sizes as whole numbers.
    static func whole(_ value: CGFloat) -> Int { Int(value.rounded()) }

    /// The handle a point is on, within `reach` of the middle of its side.
    static func handle(_ box: CGRect, _ p: CGPoint, reach: CGFloat) -> String? {
        CanvasPlan.sides.first { side in
            let at = CanvasPlan.anchor(box, side)
            return abs(p.x - at.x) <= reach && abs(p.y - at.y) <= reach
        }
    }

    /// Where the arrow that adds the next step is, `away` from the middle of a side.
    static func nextPlace(_ box: CGRect, _ side: String, away: CGFloat) -> CGPoint {
        let (at, way) = (CanvasPlan.anchor(box, side), CanvasPlan.out(side))
        return CGPoint(x: at.x + way.x * away, y: at.y + way.y * away)
    }

    /// The side whose next-step arrow a point is on.
    static func next(_ box: CGRect, _ p: CGPoint, away: CGFloat, reach: CGFloat) -> String? {
        CanvasPlan.sides.first { side in
            let at = nextPlace(box, side, away: away)
            return hypot(p.x - at.x, p.y - at.y) <= reach
        }
    }

    /// An arrow between two steps of a flow has corners; between tables, and to or from a frame, it is a curve.
    static func line(_ from: CanvasNode, _ to: CanvasNode) -> String {
        let steps = ["shape", "task"]
        return steps.contains(from.kind) && steps.contains(to.kind) ? "elbow" : ""
    }

    /// The row of a table at a height on the page, or -1 on its head and past its last row.
    static func row(_ node: CanvasNode, at y: CGFloat) -> Int {
        guard node.kind == "table", y < node.box.maxY else { return -1 }
        let row = Int(((y - node.box.minY - CanvasPlan.tableHead) / CanvasPlan.tableRow).rounded(.down))
        return node.rows.indices.contains(row) ? row : -1
    }

    /// Where a relation leaves a table's row: the middle of the row's end at a side.
    static func rowAnchor(_ node: CanvasNode, _ row: Int, _ side: String) -> CGPoint {
        CGPoint(x: side == "left" ? node.box.minX : node.box.maxX,
                y: node.box.minY + CanvasPlan.tableHead + (CGFloat(row) + 0.5) * CanvasPlan.tableRow)
    }

    /// The end of a table's row a point is on: a relation is drawn from it.
    static func rowHandle(_ node: CanvasNode, _ p: CGPoint, reach: CGFloat) -> (row: Int, side: String)? {
        let row = row(node, at: p.y)
        if row < 0 { return nil }
        if abs(p.x - node.box.minX) <= reach { return (row, "left") }
        return abs(p.x - node.box.maxX) <= reach ? (row, "right") : nil
    }

    /// The ends of an arrow between tables, a relation: a key row is the one of it, another column the many;
    /// without rows to tell, one to many.
    static func ends(_ from: CanvasNode, _ fromRow: Int, _ to: CanvasNode, _ toRow: Int) -> (from: String, to: String) {
        guard from.kind == "table", to.kind == "table" else { return ("", "") }
        func key(_ table: CanvasNode, _ row: Int) -> Bool? { table.rows.indices.contains(row) ? table.rows[row].key : nil }
        switch (key(from, fromRow), key(to, toRow)) {
        case (true?, true?): return ("one", "one")
        case (false?, true?), (false?, nil): return ("many", "one")
        default: return ("one", "many")
        }
    }

    /// Whether a point is on the corner that resizes: the bottom right.
    static func isCorner(_ box: CGRect, _ p: CGPoint, reach: CGFloat) -> Bool {
        abs(p.x - box.maxX) <= reach && abs(p.y - box.maxY) <= reach
    }

    static func resized(_ box: CGRect, to p: CGPoint) -> CGRect {
        CGRect(x: box.minX, y: box.minY, width: max(minWidth, (p.x - box.minX).rounded()), height: max(minHeight, (p.y - box.minY).rounded()))
    }

    /// A shape's box as another shape: a diamond and an ellipse have less room for words, so it grows about
    /// its middle to the size the core gives a new one with these words, never smaller than it is.
    static func room(for node: CanvasNode, as shape: String) -> CGRect {
        guard shape == "diamond" || shape == "ellipse" else { return node.box }
        let lines = node.text.components(separatedBy: "\n").map(\.count)
        let longest = CGFloat(min(28, lines.max() ?? 0))
        let count = CGFloat(lines.reduce(0) { $0 + max(1, ($1 + 27) / 28) })
        var size = shape == "diamond"
            ? CGSize(width: min(max(longest * 9 + 90, 150), 340), height: max(count * 20 + 60, 90))
            : CGSize(width: min(max(longest * 8 + 64, 130), 300), height: max(count * 20 + 40, 64))
        size = CGSize(width: max(size.width, node.box.width), height: max(size.height, node.box.height))
        return CGRect(x: (node.box.midX - size.width / 2).rounded(), y: (node.box.midY - size.height / 2).rounded(), width: size.width, height: size.height)
    }

    /// The nodes a dragged box selects: those it touches, and a group only when it is wholly inside.
    static func marquee(_ nodes: [CanvasNode], _ box: CGRect) -> [String] {
        nodes.filter { node in
            let own = node.box
            return node.kind == "group"
                ? own.minX >= box.minX && own.minY >= box.minY && own.maxX <= box.maxX && own.maxY <= box.maxY : own.touches(box)
        }
        .map(\.id)
    }

    /// How far a dragged box moves so that an edge or its middle lines up with one of the others': the nearest
    /// across and the nearest up and down, each with its guide.
    static func snap(_ box: CGRect, _ others: [CGRect], within: CGFloat) -> (dx: CGFloat, dy: CGFloat, guides: [CanvasGuide]) {
        typealias Found = (by: CGFloat, at: CGFloat, other: CGRect)
        func nearest(_ own: [CGFloat], _ of: (CGRect) -> [CGFloat]) -> Found? {
            var best: Found?
            for other in others {
                for to in of(other) {
                    for from in own where abs(to - from) <= min(within, best.map { abs($0.by) - 0.01 } ?? within) { best = (to - from, to, other) }
                }
            }
            return best
        }
        let across = nearest([box.minX, box.midX, box.maxX]) { [$0.minX, $0.midX, $0.maxX] }
        let along = nearest([box.minY, box.midY, box.maxY]) { [$0.minY, $0.midY, $0.maxY] }
        let now = box.offsetBy(dx: across?.by ?? 0, dy: along?.by ?? 0)
        var guides: [CanvasGuide] = []
        if let across {
            guides.append(CanvasGuide(isUpright: true, at: across.at, from: min(now.minY, across.other.minY), to: max(now.maxY, across.other.maxY)))
        }
        if let along {
            guides.append(CanvasGuide(isUpright: false, at: along.at, from: min(now.minX, along.other.minX), to: max(now.maxX, along.other.maxX)))
        }
        return (across?.by ?? 0, along?.by ?? 0, guides)
    }

    /// The diagram a dropped shape joins: the innermost group under the middle of its box, "" for none.
    static func joining(_ board: CanvasBoard, _ box: CGRect, held: Set<String> = []) -> String {
        let middle = CGPoint(x: box.midX, y: box.midY)
        return board.drawOrder.last { $0.kind == "group" && !held.contains($0.id) && $0.box.holds(middle) }?.id ?? ""
    }

    private static let unread: Set<String> = [
        "sequenceDiagram", "classDiagram", "stateDiagram", "gantt", "pie", "journey", "gitGraph", "mindmap", "timeline", "quadrantChart",
        "requirementDiagram", "C4Context", "C4Container", "C4Component", "C4Dynamic", "C4Deployment", "sankey-beta", "xychart-beta", "block-beta",
        "packet-beta", "kanban", "architecture-beta", "zenuml",
    ]

    /// Whether text is Mermaid of a kind that isn't read here (a sequence chart, a pie), by its first word.
    static func isUnreadMermaid(_ text: String) -> Bool {
        let lines = text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty && !$0.hasPrefix("%%") }
        guard lines.count > 1, let first = lines[0].split(whereSeparator: { $0 == " " || $0 == ":" }).first else { return false }
        return unread.contains(first.hasSuffix("-v2") ? String(first.dropLast(3)) : String(first))
    }

    /// Whether pasted text is a web page: a prototype.
    static func isHTML(_ text: String) -> Bool {
        let start = text.trimmingCharacters(in: .whitespacesAndNewlines).prefix(16).lowercased()
        return start.hasPrefix("<!doctype html") || start.hasPrefix("<html")
    }

    /// A web page's own title, for the prototype made from it.
    static func title(ofHTML html: String) -> String {
        guard let open = html.range(of: "<title[^>]*>", options: [.regularExpression, .caseInsensitive]),
              let close = html.range(of: "</title", options: .caseInsensitive, range: open.upperBound..<html.endIndex) else { return "Pasted page" }
        let title = html[open.upperBound..<close.lowerBound].trimmingCharacters(in: .whitespacesAndNewlines)
        return (1...200).contains(title.count) ? title : "Pasted page"
    }

    /// The first of `prefix1`, `prefix2`, … that no node or arrow has, and none of `more` either.
    static func freshID(_ board: CanvasBoard, _ prefix: String, _ more: [String] = []) -> String {
        let taken = Set(board.nodes.map(\.id) + board.edges.map(\.id) + more)
        var number = 1
        while taken.contains("\(prefix)\(number)") { number += 1 }
        return "\(prefix)\(number)"
    }

    static let alignments = ["left", "center", "right", "top", "middle", "bottom"]

    /// Where each node goes when they are aligned. Only the nodes that move are in the answer.
    static func align(_ nodes: [CanvasNode], _ how: String) -> [String: CGPoint] {
        guard let all = CanvasPlan.bounds(nodes) else { return [:] }
        var moved: [String: CGPoint] = [:]
        for node in nodes {
            let own = node.box
            var to = own.origin
            switch how {
            case "left": to.x = all.minX
            case "right": to.x = all.maxX - own.width
            case "center": to.x = (all.midX - own.width / 2).rounded()
            case "top": to.y = all.minY
            case "bottom": to.y = all.maxY - own.height
            case "middle": to.y = (all.midY - own.height / 2).rounded()
            default: break
            }
            if to != own.origin { moved[node.id] = to }
        }
        return moved
    }

    /// A node's words as one text to edit: a shape's or a text's text, a group's or an image's label, and a
    /// table as its name on the first line and a column a line after it, `id uuid pk`. A row that doesn't read
    /// back that way has its cells parted by " | ", and "* " in front when it is a key row. A task and a
    /// prototype have none: they show the thing itself.
    static func text(_ node: CanvasNode) -> String? {
        switch node.kind {
        case "text", "shape": node.text
        case "group", "image": node.label
        case "table": ([node.label] + node.rows.map(line)).joined(separator: "\n")
        default: nil
        }
    }

    private static func line(_ row: CanvasRow) -> String {
        let parts = row.cells.prefix(2) + [row.key ? "pk" : ""] + row.cells.dropFirst(2).map { $0.lowercased() }
        let line = parts.filter { !$0.isEmpty }.joined(separator: " ")
        if Self.row(line) == row { return line }
        return (row.key ? "* " : "") + row.cells.joined(separator: " | ") + (row.cells.count == 1 ? " |" : "")
    }

    /// A line of an edited table as its cells: `id uuid pk`, or cells parted by "|".
    static func row(_ line: String) -> CanvasRow {
        let line = line.trimmingCharacters(in: .whitespaces)
        let isStarred = line.hasPrefix("* ")
        if isStarred || line.contains("|") {
            var cells = (isStarred ? String(line.dropFirst(2)) : line).components(separatedBy: "|").map { $0.trimmingCharacters(in: .whitespaces) }
            while cells.count > 1, cells.last == "" { cells.removeLast() }
            return CanvasRow(cells, key: isStarred)
        }
        var words = line.split(whereSeparator: \.isWhitespace).map(String.init)
        var marks: [String] = []
        while words.count > 1, let last = words.last?.trimmingCharacters(in: CharacterSet(charactersIn: ",")).uppercased(), ["PK", "FK", "UK"].contains(last) {
            marks.insert(last, at: 0)
            words.removeLast()
        }
        let isKey = marks.contains("PK")
        if let at = marks.firstIndex(of: "PK") { marks.remove(at: at) }
        var cells = [words.first ?? ""]
        if words.count > 1 || !marks.isEmpty { cells.append(words.dropFirst().joined(separator: " ")) }
        if !marks.isEmpty { cells.append(marks.joined(separator: ", ")) }
        return CanvasRow(cells, key: isKey)
    }

    static func rows(_ text: String) -> [CanvasRow] {
        text.components(separatedBy: "\n").dropFirst().filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }.map(row)
    }

    static func tidy(_ text: String) -> String {
        text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
    }

    /// The fields an edited text sets on its node; nil when the node has no text to edit, or when nothing
    /// changed (unless `same` asks for the fields anyway).
    static func textFields(_ node: CanvasNode, _ given: String, same: Bool = false) -> Fields? {
        let text = tidy(given)
        guard let before = Self.text(node), before != text || same else { return nil }
        switch node.kind {
        case "text", "shape": return ["id": node.id, "text": text]
        case "group", "image": return ["id": node.id, "label": text]
        default:
            let name = text.components(separatedBy: "\n")[0].trimmingCharacters(in: .whitespaces)
            return ["id": node.id, "label": name, "rows": rows(text).map(\.plain)]
        }
    }

    /// A node as `add_nodes` takes it, to put a removed node back as it was.
    static func fields(_ node: CanvasNode) -> Fields {
        var fields = placed(node.id, node.box)
        fields["type"] = node.kind
        let texts = [
            ("text", node.text), ("label", node.label), ("color", node.color), ("shape", node.shape), ("image", node.image), ("task", node.task),
            ("prototype", node.prototype), ("option", node.option), ("mermaid", node.mermaid), ("group", node.group),
        ]
        for (key, value) in texts where !value.isEmpty { fields[key] = value }
        if !node.rows.isEmpty { fields["rows"] = node.rows.map(\.plain) }
        return fields
    }

    /// An arrow as `add_edges` takes it.
    static func fields(_ edge: CanvasEdge) -> Fields {
        var fields: Fields = ["id": edge.id, "fromNode": edge.from, "toNode": edge.to]
        let texts = [
            ("fromSide", edge.fromSide), ("toSide", edge.toSide), ("fromEnd", edge.fromEnd), ("toEnd", edge.toEnd), ("label", edge.label),
            ("color", edge.color), ("line", edge.line),
        ]
        for (key, value) in texts where !value.isEmpty { fields[key] = value }
        return fields
    }

    static func placed(_ id: String, _ box: CGRect) -> Fields {
        ["id": id, "x": whole(box.minX), "y": whole(box.minY), "width": whole(box.width), "height": whole(box.height)]
    }

    static func place(_ id: String, _ p: CGPoint) -> Fields { ["id": id, "x": whole(p.x), "y": whole(p.y)] }
}

/// The open page's selection, its edits, and Undo.
@Observable
final class CanvasEditor {
    typealias Fields = CanvasEdits.Fields

    /// One edit: the call that takes it back and the call that makes it again. `moves` when the calls are
    /// `move_canvas_nodes`, which name both pages themselves; the others are for the open one.
    private struct Step {
        let name: String
        var undo: Fields
        var redo: Fields
        var moves = false
    }

    private struct Written: Decodable {
        let addedNodes: [String]?
        let addedEdges: [String]?
    }

    @ObservationIgnored private unowned let model: AppModel
    @ObservationIgnored private unowned let pages: CanvasModel
    private var done: [Step] = []
    private var undone: [Step] = []
    /// The selected nodes' ids.
    private(set) var selection: Set<String> = []
    /// The selected arrow's id: an arrow is selected alone.
    private(set) var selectedEdge: String?
    /// What ⌘X took: it stays where it is until it is pasted on another page.
    private var cutOut: (page: String, ids: [String])?

    init(_ model: AppModel, _ pages: CanvasModel) { (self.model, self.pages) = (model, pages) }

    var undoName: String? { done.last?.name }
    var redoName: String? { undone.last?.name }
    var board: CanvasBoard { pages.open ?? CanvasBoard() }
    /// The selected nodes as the page has them now: an agent may have removed one since.
    var selected: [CanvasNode] { selection.isEmpty ? [] : board.nodes.filter { selection.contains($0.id) } }
    /// The one selected node, when it is one.
    var only: CanvasNode? { selection.count == 1 ? board.node(selection.first) : nil }
    var arrow: CanvasEdge? { selectedEdge.flatMap { board.edge($0) } }

    /// Undo belongs to one page: opening another starts over, with nothing selected.
    func reset() {
        (done, undone) = ([], [])
        select([])
    }

    func select(_ ids: some Sequence<String>) {
        selection = Set(ids)
        selectedEdge = nil
    }

    func select(edge: String) {
        selection = []
        selectedEdge = edge
    }

    func toggle(_ id: String) {
        selectedEdge = nil
        if selection.remove(id) == nil { selection.insert(id) }
    }

    // MARK: Calls

    /// One call for the open page. A refusal is shown by the model and nothing changes.
    private func send(_ call: Fields) -> Written? {
        guard let page = pages.openID else { return nil }
        var call = call
        call["canvas"] = page
        let written: Written? = model.attempt { try model.store.canvas("update_canvas", call) }
        if written != nil { model.reloadTasks() }
        return written
    }

    private func transfer(_ args: Fields) -> CanvasMoved? {
        let moved: CanvasMoved? = model.attempt { try model.store.canvas("move_canvas_nodes", args) }
        if moved != nil { model.reloadTasks() }
        return moved
    }

    private func edit(_ name: String, _ redo: Fields, _ undo: (Written) -> Fields) -> Written? {
        // The first thing drawn in a project without a page makes its first page.
        if pages.openID == nil {
            guard let project = model.selectedProject, pages.create(project) != nil else { return nil }
        }
        guard let written = send(redo) else { return nil }
        did(Step(name: name, undo: undo(written), redo: redo))
        return written
    }

    private func update(_ name: String, _ kind: String, _ to: [Fields], _ back: [Fields]) -> Bool {
        edit(name, [kind: to]) { _ in [kind: back] } != nil
    }

    private func did(_ step: Step) {
        done.append(step)
        if done.count > 100 { done.removeFirst() }
        undone = []
    }

    @discardableResult
    func undo() -> Bool {
        guard var step = done.popLast() else { return false }
        // A step that is refused (an agent removed its node since) is dropped, not tried again.
        if step.moves {
            guard let back = transfer(step.undo) else { return false }
            // What takes this back is the move again.
            step.redo = back.undo.plain as? Fields ?? [:]
        } else if send(step.undo) == nil { return false }
        undone.append(step)
        keep()
        return true
    }

    @discardableResult
    func redo() -> Bool {
        guard var step = undone.popLast() else { return false }
        if step.moves {
            guard let again = transfer(step.redo) else { return false }
            step.undo = again.undo.plain as? Fields ?? [:]
        } else if send(step.redo) == nil { return false }
        done.append(step)
        keep()
        return true
    }

    /// After a change, the selection is what of it is still there.
    private func keep() {
        let board = board
        selection.formIntersection(board.nodes.map(\.id))
        if board.edge(selectedEdge) == nil { selectedEdge = nil }
    }

    // MARK: Adding

    /// The frames that have to grow so that each box is inside its group with room to spare, and how they are
    /// now. A group that moves itself (`held`) stays as it is.
    private func grow(_ inside: [(group: String, box: CGRect)], held: Set<String> = []) -> (to: [Fields], back: [Fields]) {
        let board = board
        var frames: [String: CGRect] = [:]
        for (group, box) in inside {
            var (at, inner) = (group, box)
            for _ in 0..<64 {
                guard !held.contains(at), let frame = board.node(at) else { break }
                let now = frames[at] ?? frame.box
                let grown = CanvasPlan.join(now, inner.grown(CanvasEdits.inset))
                if grown == now { break }
                (frames[at], inner) = (grown, grown)
                at = frame.group
            }
        }
        return (frames.map { CanvasEdits.placed($0.key, $0.value) }, frames.keys.compactMap { board.node($0) }.map { CanvasEdits.placed($0.id, $0.box) })
    }

    private func add(_ name: String, _ node: Fields, grown: [Fields] = [], back: [Fields] = []) -> String? {
        func with(_ call: Fields, _ frames: [Fields]) -> Fields { frames.isEmpty ? call : call.merging(["update_nodes": frames]) { $1 } }
        guard let written = edit(name, with(["add_nodes": [node]], grown), { with(["remove_nodes": $0.addedNodes ?? []], back) }) else { return nil }
        // To make it again, add the nodes as the core saved them: with their ids, sizes, and picture.
        let ids = written.addedNodes ?? []
        let added = board.nodes.filter { ids.contains($0.id) }.map(CanvasEdits.fields)
        if !added.isEmpty { done[done.count - 1].redo = with(["add_nodes": added], grown) }
        select(ids)
        return ids.first
    }

    /// A new node of a kind with its top left at a point; in a diagram when `group` names one, whose frame
    /// grows if it has to. For a group, `shape` is its name.
    @discardableResult
    func add(_ kind: String, at p: CGPoint, shape: String = "", group: String = "", size: CGSize? = nil) -> String? {
        var node: Fields = ["type": kind, "x": CanvasEdits.whole(p.x), "y": CanvasEdits.whole(p.y)]
        var own: CGSize?
        switch kind {
        case "shape":
            node["text"] = ""
            own = CGSize(width: 164, height: shape == "diamond" ? 96 : 64)
            if !shape.isEmpty { node["shape"] = shape }
        case "text" where shape == "note":
            (node["text"], node["color"]) = ("", "yellow")
            own = CGSize(width: 160, height: 104)
        case "text": node["text"] = "Text"
        case "table":
            node["label"] = "table"
            node["rows"] = [["cells": ["id", "uuid"], "key": true] as Fields]
        default:
            node["label"] = shape.isEmpty ? "Diagram" : shape
            own = CGSize(width: 480, height: 250)
        }
        if let size { own = CGSize(width: max(size.width, CanvasEdits.minWidth), height: max(size.height, CanvasEdits.minHeight)) }
        if let own { (node["width"], node["height"]) = (CanvasEdits.whole(own.width), CanvasEdits.whole(own.height)) }
        if !group.isEmpty { node["group"] = group }
        let (grown, back) = group.isEmpty ? ([], []) : grow([(group, CGRect(origin: p, size: own ?? .zero))])
        return add(kind == "group" ? "Add diagram" : shape == "note" ? "Add note" : "Add \(kind)", node, grown: grown, back: back)
    }

    /// Pasted text as a note.
    @discardableResult
    func addText(_ text: String, at p: CGPoint, group: String = "") -> String? {
        var node: Fields = ["type": "text", "text": text, "x": CanvasEdits.whole(p.x), "y": CanvasEdits.whole(p.y)]
        if !group.isEmpty { node["group"] = group }
        return add("Paste text", node)
    }

    @discardableResult
    func addImage(_ file: String, at p: CGPoint, group: String = "") -> String? {
        var node: Fields = ["type": "image", "file": file, "x": CanvasEdits.whole(p.x), "y": CanvasEdits.whole(p.y)]
        if !group.isEmpty { node["group"] = group }
        return add("Add image", node)
    }

    /// A prototype (`WEB-P3`) as a frame. The same one may be on several pages.
    @discardableResult
    func addPrototype(_ prototype: String, at p: CGPoint) -> String? {
        add("Add prototype", ["type": "prototype", "prototype": prototype, "x": CanvasEdits.whole(p.x), "y": CanvasEdits.whole(p.y)])
    }

    /// Whether text is Mermaid the core takes in (a flowchart or an erDiagram): the core's answer.
    func isMermaid(_ text: String) -> Bool { (try? model.store.canvas("is_mermaid", ["text": text])) ?? false }

    /// Mermaid text as nodes and arrows, placed by the core inside one group, which is selected. With `into`,
    /// an empty diagram, the drawing takes its place.
    @discardableResult
    func addMermaid(_ text: String, into: String? = nil) -> Bool {
        let empty = board.node(into)
        var call: Fields = ["mermaid": text]
        if let empty { call["remove_nodes"] = [empty.id] }
        guard let written = edit("Paste diagram", call, { made in
            var back: Fields = ["remove_nodes": made.addedNodes ?? []]
            if let empty { back["add_nodes"] = [CanvasEdits.fields(empty)] }
            return back
        }) else { return false }
        let made = written.addedNodes ?? []
        select(made.prefix(1))
        guard let empty, let drawn = only, var step = done.last else { return true }
        // The core put it where there was room; it goes to where the empty one was, in the same step.
        guard nudge(empty.box.minX - drawn.box.minX, empty.box.minY - drawn.box.minY) else { return true }
        done.removeLast()
        let board = board
        step.redo = [
            "remove_nodes": [empty.id], "add_nodes": board.nodes.filter { made.contains($0.id) }.map(CanvasEdits.fields),
            "add_edges": board.edges.filter { made.contains($0.from) }.map(CanvasEdits.fields),
        ]
        done[done.count - 1] = step
        return true
    }

    // MARK: Moving

    /// Moves nodes, and with `join` into another group ("" is out of the one they are in). A diagram's frame
    /// grows when a shape in it goes past its edge.
    @discardableResult
    func move(_ to: [String: CGPoint], _ name: String = "Move", join: [String: String] = [:]) -> Bool {
        let board = board
        let moved = to.compactMap { id, p -> (node: CanvasNode, p: CGPoint, group: String)? in
            guard let node = board.node(id) else { return nil }
            let group = join[id] ?? node.group
            let stays = CanvasEdits.whole(p.x) == CanvasEdits.whole(node.box.minX) && CanvasEdits.whole(p.y) == CanvasEdits.whole(node.box.minY)
            return stays && group == node.group ? nil : (node, p, group)
        }
        if moved.isEmpty { return false }
        func place(_ node: CanvasNode, _ p: CGPoint, _ group: String, joins: Bool) -> Fields {
            var fields = CanvasEdits.place(node.id, p)
            if joins { fields["group"] = group }
            return fields
        }
        let (grown, small) = grow(moved.map { ($0.group, CGRect(origin: $0.p, size: $0.node.box.size)) }, held: Set(to.keys))
        return update(
            name, "update_nodes", moved.map { place($0.node, $0.p, $0.group, joins: $0.group != $0.node.group) } + grown,
            moved.map { place($0.node, $0.node.box.origin, $0.node.group, joins: $0.group != $0.node.group) } + small)
    }

    /// Moves the selection, and what is inside its groups, by a step.
    @discardableResult
    func nudge(_ dx: CGFloat, _ dy: CGFloat) -> Bool {
        let board = board
        let nodes = board.withInside(selection).compactMap { board.node($0) }
        return move(Dictionary(uniqueKeysWithValues: nodes.map { ($0.id, CGPoint(x: $0.box.minX + dx, y: $0.box.minY + dy)) }))
    }

    @discardableResult
    func align(_ how: String) -> Bool {
        let board = board
        // What is in a group goes along with it.
        var to: [String: CGPoint] = [:]
        for (id, p) in CanvasEdits.align(selected, how) {
            guard let node = board.node(id) else { continue }
            let by = CGPoint(x: p.x - node.box.minX, y: p.y - node.box.minY)
            for inner in board.withInside([id]).compactMap({ board.node($0) }) {
                to[inner.id] = CGPoint(x: inner.box.minX + by.x, y: inner.box.minY + by.y)
            }
        }
        return move(to, "Align")
    }

    /// Moves nodes, what is inside them, their comments, and the arrows between them to another page, right of
    /// what is on it. An arrow to a node that stays goes.
    func moveTo(_ page: String) -> CanvasMoved? {
        guard let from = pages.openID, from != page, !selection.isEmpty else { return nil }
        let count = selection.count
        guard let moved = transfer(["canvas": from, "to": page, "nodes": Array(selection)]) else { return nil }
        let undo = moved.undo.plain as? Fields ?? [:]
        did(Step(name: count == 1 ? "Move to page" : "Move \(count) items to page", undo: undo, redo: undo, moves: true))
        keep()
        return moved
    }

    /// Takes one move to another page back, whatever page is open now (the Undo of its message).
    @discardableResult
    func takeBack(_ moved: CanvasMoved) -> Bool {
        let undo = moved.undo.plain as? Fields ?? [:]
        if let own = done.lastIndex(where: { $0.moves && NSDictionary(dictionary: $0.undo).isEqual(to: undo) }) {
            if own == done.count - 1 { return self.undo() }
            done.remove(at: own)
        }
        return transfer(undo) != nil
    }

    @discardableResult
    func cut() -> Bool {
        guard let page = pages.openID, !selection.isEmpty else { return false }
        cutOut = (page, Array(selection))
        return true
    }

    var hasCut: Bool { cutOut.map { $0.page != pages.openID } ?? false }

    /// Moves what was cut to the open page, at a point; false when nothing is, or it is on this page.
    @discardableResult
    func pasteCut(at p: CGPoint) -> Bool {
        guard let held = cutOut, let page = pages.openID, held.page != page else { return false }
        cutOut = nil
        guard let moved = transfer([
            "canvas": held.page, "to": page, "nodes": held.ids, "x": CanvasEdits.whole(p.x), "y": CanvasEdits.whole(p.y),
        ]) else { return false }
        let undo = moved.undo.plain as? Fields ?? [:]
        did(Step(name: "Paste", undo: undo, redo: undo, moves: true))
        select(moved.nodes)
        return true
    }

    // MARK: Changing

    @discardableResult
    func resize(_ id: String, to box: CGRect) -> Bool {
        guard let node = board.node(id) else { return false }
        func size(_ box: CGRect) -> Fields { ["id": id, "width": CanvasEdits.whole(box.width), "height": CanvasEdits.whole(box.height)] }
        if CanvasEdits.whole(box.width) == CanvasEdits.whole(node.box.width), CanvasEdits.whole(box.height) == CanvasEdits.whole(node.box.height) { return false }
        return update("Resize", "update_nodes", [size(box)], [size(node.box)])
    }

    /// Sets a node's words from its edited text.
    @discardableResult
    func setText(_ id: String, _ text: String) -> Bool {
        guard let node = board.node(id), var fields = CanvasEdits.textFields(node, text),
              var back = CanvasEdits.textFields(node, CanvasEdits.text(node) ?? "", same: true) else { return false }
        var (grown, small): ([Fields], [Fields]) = ([], [])
        if node.kind == "table" {
            // A table is as tall as its rows, and never narrower than they need: 8 a letter, as the core counts.
            let longest = CanvasEdits.tidy(text).components(separatedBy: "\n").map { $0.trimmingCharacters(in: .whitespaces).count }.max() ?? 0
            var box = node.box
            box.size.width = max(box.width, min(CGFloat(longest * 8 + 56), 480))
            box.size.height = CanvasPlan.tableHead + CGFloat(max(1, CanvasEdits.rows(CanvasEdits.tidy(text)).count)) * CanvasPlan.tableRow
            (fields["width"], fields["height"]) = (CanvasEdits.whole(box.width), CanvasEdits.whole(box.height))
            (back["width"], back["height"]) = (CanvasEdits.whole(node.box.width), CanvasEdits.whole(node.box.height))
            (grown, small) = grow([(node.group, box)])
        }
        return update("Edit text", "update_nodes", [fields] + grown, [back] + small)
    }

    /// The color of the selected nodes, or of the selected arrow; "" is none.
    @discardableResult
    func setColor(_ color: String) -> Bool {
        if let arrow {
            return arrow.color != color && update("Color", "update_edges", [["id": arrow.id, "color": color]], [["id": arrow.id, "color": arrow.color]])
        }
        let nodes = selected.filter { $0.color != color }
        return !nodes.isEmpty && update(
            "Color", "update_nodes", nodes.map { ["id": $0.id, "color": color] }, nodes.map { ["id": $0.id, "color": $0.color] })
    }

    /// Makes a shape or a text the task it stands for: the node then shows the task as it is now.
    @discardableResult
    func linkTask(_ id: String, _ task: String) -> Bool {
        guard let node = board.node(id), node.task != task, ["shape", "text", "task"].contains(node.kind) else { return false }
        func fields(_ kind: String, _ text: String?, _ shape: String?, _ key: String?) -> Fields {
            func or(_ text: String?) -> Any { text ?? NSNull() }
            return ["id": id, "type": kind, "text": or(text), "shape": or(shape), "task": or(key)]
        }
        let back = node.kind == "task" ? fields("task", nil, nil, node.task) : fields(node.kind, node.text, node.shape.isEmpty ? nil : node.shape, nil)
        return update("Link task", "update_nodes", [fields("task", nil, nil, task)], [back])
    }

    /// Makes the selected shapes and texts another shape, or plain text. Words, middle, and arrows stay.
    @discardableResult
    func setShape(_ shape: String) -> Bool {
        let nodes = selected.filter { ["shape", "text"].contains($0.kind) && $0.shapeName != shape }
        if nodes.isEmpty { return false }
        func fields(_ node: CanvasNode, _ to: String, _ box: CGRect) -> Fields {
            CanvasEdits.placed(node.id, box).merging(["type": to == "text" ? "text" : "shape", "shape": to == "text" ? NSNull() : to as Any]) { $1 }
        }
        let boxes = nodes.map { CanvasEdits.room(for: $0, as: shape) }
        // A diagram grows with a shape that no longer fits in it.
        let (grown, small) = grow(zip(nodes, boxes).map { ($0.group, $1) })
        return update(
            "Shape", "update_nodes", zip(nodes, boxes).map { fields($0, shape, $1) } + grown, nodes.map { fields($0, $0.shapeName, $0.box) } + small)
    }

    /// Changes fields of the selected arrow: its ends, its label, its line.
    @discardableResult
    func setEdge(_ name: String, _ change: (inout CanvasEdge) -> Void) -> Bool {
        guard let arrow else { return false }
        var next = arrow
        change(&next)
        if next == arrow { return false }
        func fields(_ edge: CanvasEdge) -> Fields {
            ["id": edge.id, "fromEnd": edge.fromEnd, "toEnd": edge.toEnd, "label": edge.label, "line": edge.line]
        }
        return update(name, "update_edges", [fields(next)], [fields(arrow)])
    }

    // MARK: Flows

    /// Where the next step of a flow goes: at a side of a shape, as large as the step before, past what is there already.
    func nextBox(_ from: String, _ side: String) -> CGRect? {
        let board = board
        guard let node = board.node(from) else { return nil }
        let own = node.box
        let gap: CGFloat = 24
        let size = node.kind == "shape" && ["rectangle", "rounded"].contains(node.shapeName) ? own.size : CGSize(width: 164, height: 64)
        var box = CGRect(origin: .zero, size: size)
        box.origin = switch side {
        case "left": CGPoint(x: own.minX - 80 - size.width, y: (own.midY - size.height / 2).rounded())
        case "top": CGPoint(x: (own.midX - size.width / 2).rounded(), y: own.minY - 56 - size.height)
        case "bottom": CGPoint(x: (own.midX - size.width / 2).rounded(), y: own.maxY + 56)
        default: CGPoint(x: own.maxX + 80, y: (own.midY - size.height / 2).rounded())
        }
        let there = board.nodes.filter { $0.group == node.group && $0.kind != "group" }.map(\.box)
        while let taken = there.first(where: { $0.grown(gap / 2).touches(box) }) {
            if CanvasPlan.isSideways(side) { box.origin.y = taken.maxY + gap } else { box.origin.x = taken.maxX + gap }
        }
        return box
    }

    /// The next step of a flow, joined by an arrow from a side.
    @discardableResult
    func addNext(_ from: String, _ side: String) -> String? {
        guard let box = nextBox(from, side), let node = board.node(from) else { return nil }
        return addJoined(from, side, box, group: node.group, isNote: false)
    }

    /// A new node at a point, already joined by an arrow: a note beside frames, a step in a flow.
    @discardableResult
    func connectNew(_ from: String, _ side: String, at p: CGPoint, group: String = "") -> String? {
        let kind = board.node(from)?.kind ?? ""
        // Beside a frame it is a note about it; from a step it is the next step, in a diagram or not.
        let isNote = group.isEmpty && kind != "shape" && kind != "task"
        let size = isNote ? CGSize(width: 160, height: 104) : CGSize(width: 164, height: 64)
        // The arrow arrives at the side it was drawn to: the point is the middle of that side.
        let origin = switch side {
        case "left": CGPoint(x: p.x - size.width, y: p.y - size.height / 2)
        case "top": CGPoint(x: p.x - size.width / 2, y: p.y - size.height)
        case "bottom": CGPoint(x: p.x - size.width / 2, y: p.y)
        default: CGPoint(x: p.x, y: p.y - size.height / 2)
        }
        return addJoined(from, side, CGRect(origin: origin, size: size), group: group, isNote: isNote)
    }

    private func addJoined(_ from: String, _ side: String, _ box: CGRect, group: String, isNote: Bool) -> String? {
        let board = board
        let id = CanvasEdits.freshID(board, "n")
        var node = CanvasEdits.placed(id, box)
        (node["type"], node["text"]) = (isNote ? "text" : "shape", "")
        if !group.isEmpty { node["group"] = group }
        if isNote { node["color"] = "yellow" }
        var arrow: Fields = ["id": CanvasEdits.freshID(board, "e"), "fromNode": from, "toNode": id, "fromSide": side]
        // A flow's arrows have corners.
        if !isNote, let kind = board.node(from)?.kind, kind == "shape" || kind == "task" { arrow["line"] = "elbow" }
        let (grown, small) = grow([(group, box)])
        var call: Fields = ["add_nodes": [node], "add_edges": [arrow]]
        var undo: Fields = ["remove_nodes": [id]]
        if !grown.isEmpty { (call["update_nodes"], undo["update_nodes"]) = (grown, small) }
        guard edit("Connect", call, { _ in undo }) != nil else { return nil }
        select([id])
        return id
    }

    /// Puts a step into an arrow: the arrow ends at it, and a new one goes on to where it went. `node` is a
    /// shape let go on the arrow, at `at`; without one a new step is made. What follows moves on when there is
    /// no room between. One step to take back; answers with the step's id.
    @discardableResult
    func insert(_ edge: String, node: String? = nil, at place: CGPoint? = nil) -> String? {
        let board = board
        guard let arrow = board.edge(edge), let from = board.node(arrow.from), let to = board.node(arrow.to), let route = board.route(arrow) else { return nil }
        let given = board.node(node)
        if node != nil, given == nil || node == arrow.from || node == arrow.to { return nil }
        let leave = CanvasPlan.sides(arrow, from.box, to.box).from
        let middle = CanvasPlan.middle(route)
        let size = given?.box.size ?? CGSize(width: 164, height: 64)
        var box = CGRect(
            origin: place ?? CGPoint(x: (middle.x - size.width / 2).rounded(), y: (middle.y - size.height / 2).rounded()), size: size)
        let id = node ?? CanvasEdits.freshID(board, "n")
        // Room for the step with an arrow at each side of it: else what comes after it moves on.
        let room: CGFloat = 40
        var by = CGPoint.zero
        if leave == "right", to.box.minX >= from.box.maxX, to.box.minX - from.box.maxX < size.width + 2 * room {
            box.origin.x = from.box.maxX + room
            by.x = (box.maxX + room - to.box.minX).rounded()
        } else if leave == "bottom", to.box.minY >= from.box.maxY, to.box.minY - from.box.maxY < size.height + 2 * room {
            box.origin.y = from.box.maxY + room
            by.y = (box.maxY + room - to.box.minY).rounded()
        }
        var after: [CanvasNode] = []
        if by != .zero {
            var waiting = [to]
            while let next = waiting.popLast() {
                if next.id == from.id || next.id == id || after.contains(where: { $0.id == next.id }) { continue }
                after.append(next)
                // Only what lies further on: an arrow back to an earlier step doesn't take that along.
                waiting += board.edges.filter { $0.from == next.id }.compactMap { board.node($0.to) }
                    .filter { by.x != 0 ? $0.box.minX >= to.box.minX : $0.box.minY >= to.box.minY }
            }
        }
        var places = after.map { CanvasEdits.place($0.id, CGPoint(x: $0.box.minX + by.x, y: $0.box.minY + by.y)) }
        var were = after.map { CanvasEdits.place($0.id, $0.box.origin) }
        let (grown, small) = grow(after.map { ($0.group, $0.box.offsetBy(dx: by.x, dy: by.y)) } + [(from.group, box)], held: Set(after.map(\.id)))
        let onward: Fields = [
            "id": CanvasEdits.freshID(board, "e"), "fromNode": id, "toNode": arrow.to, "line": arrow.line, "color": arrow.color,
            "toSide": arrow.toSide, "toEnd": arrow.toEnd,
        ]
        var call: Fields = ["add_edges": [onward], "update_edges": [["id": arrow.id, "toNode": id, "toSide": NSNull(), "toEnd": NSNull()] as Fields]]
        var undo: Fields = ["update_edges": [["id": arrow.id, "toNode": arrow.to, "toSide": arrow.toSide, "toEnd": arrow.toEnd] as Fields]]
        if let given {
            undo["remove_edges"] = [onward["id"] ?? ""]
            var (now, was) = (CanvasEdits.place(id, box.origin), CanvasEdits.place(id, given.box.origin))
            if given.group != from.group { (now["group"], was["group"]) = (from.group, given.group) }
            places.append(now)
            were.append(was)
        } else {
            var made = CanvasEdits.placed(id, box)
            (made["type"], made["text"]) = ("shape", "")
            if !from.group.isEmpty { made["group"] = from.group }
            call["add_nodes"] = [made]
            undo["remove_nodes"] = [id]
        }
        if !(places + grown).isEmpty { (call["update_nodes"], undo["update_nodes"]) = (places + grown, were + small) }
        guard edit("Add a step", call, { _ in undo }) != nil else { return nil }
        select([id])
        return id
    }

    /// Joins an end of an arrow to another node, or to another side of the same one.
    @discardableResult
    func reconnect(_ edge: String, start: Bool, to node: String, side: String = "") -> Bool {
        guard let arrow = board.edge(edge), node != (start ? arrow.to : arrow.from) else { return false }
        let (end, at) = start ? ("fromNode", "fromSide") : ("toNode", "toSide")
        let was = start ? (arrow.from, arrow.fromSide) : (arrow.to, arrow.toSide)
        if was == (node, side) { return false }
        return update("Move arrow", "update_edges", [["id": arrow.id, end: node, at: side]], [["id": arrow.id, end: was.0, at: was.1]])
    }

    /// Draws an arrow between two nodes and selects it; between tables a relation, whose ends the rows tell.
    @discardableResult
    func connect(_ from: CanvasEnd, _ to: CanvasEnd) -> String? {
        let board = board
        guard from.node != to.node, let one = board.node(from.node), let other = board.node(to.node) else { return nil }
        // Made again after an Undo, it keeps its id.
        let id = CanvasEdits.freshID(board, "e")
        var arrow: Fields = ["id": id, "fromNode": from.node, "toNode": to.node]
        let ends = CanvasEdits.ends(one, from.row, other, to.row)
        let fields = [
            ("fromEnd", ends.from), ("toEnd", ends.to), ("line", CanvasEdits.line(one, other)), ("fromSide", from.side), ("toSide", to.side),
        ]
        for (key, value) in fields where !value.isEmpty { arrow[key] = value }
        guard edit("Add arrow", ["add_edges": [arrow]], { _ in ["remove_edges": [id]] }) != nil else { return nil }
        select(edge: id)
        return id
    }

    // MARK: Together

    /// Removes the selected nodes, what is inside them, and their arrows, or the selected arrow. A prototype
    /// only leaves the page.
    @discardableResult
    func delete() -> Bool {
        let board = board
        if let arrow {
            select([])
            return edit("Delete arrow", ["remove_edges": [arrow.id]]) { _ in ["add_edges": [CanvasEdits.fields(arrow)]] } != nil
        }
        let chosen = selected.count
        if chosen == 0 { return false }
        let ids = board.withInside(selection)
        let nodes = board.nodes.filter { ids.contains($0.id) }
        let arrows = board.edges.filter { ids.contains($0.from) || ids.contains($0.to) }
        let back: Fields = ["add_nodes": nodes.map(CanvasEdits.fields), "add_edges": arrows.map(CanvasEdits.fields)]
        guard edit(chosen == 1 ? "Delete" : "Delete \(chosen) items", ["remove_nodes": nodes.map(\.id)], { _ in back }) != nil else { return false }
        select([])
        return true
    }

    /// Copies the selected nodes with what is inside them and the arrows between them, a step down and right.
    @discardableResult
    func duplicate() -> Bool {
        let board = board
        if selected.isEmpty { return false }
        let ids = board.withInside(selection)
        var copies: [String: String] = [:]
        for node in board.nodes where ids.contains(node.id) {
            copies[node.id] = CanvasEdits.freshID(board, node.kind == "group" ? "g" : "n", Array(copies.values))
        }
        let nodes = board.nodes.compactMap { node -> Fields? in
            guard let id = copies[node.id] else { return nil }
            var copy = node
            (copy.id, copy.x, copy.y, copy.group) = (id, node.x + 32, node.y + 32, copies[node.group] ?? node.group)
            return CanvasEdits.fields(copy)
        }
        var made: [String] = []
        let arrows = board.edges.compactMap { edge -> Fields? in
            guard let from = copies[edge.from], let to = copies[edge.to] else { return nil }
            var copy = edge
            (copy.id, copy.from, copy.to) = (CanvasEdits.freshID(board, "e", made), from, to)
            made.append(copy.id)
            return CanvasEdits.fields(copy)
        }
        let chosen = selection.compactMap { copies[$0] }
        guard edit("Duplicate", ["add_nodes": nodes, "add_edges": arrows], { _ in ["remove_nodes": Array(copies.values)] }) != nil else { return false }
        select(chosen)
        return true
    }

    /// Puts a new group around the selected nodes. A prototype and a diagram are frames of their own and go into none.
    @discardableResult
    func group() -> Bool {
        let nodes = selected
        guard let around = CanvasPlan.bounds(nodes), !nodes.contains(where: \.isFrame) else { return false }
        let id = CanvasEdits.freshID(board, "g")
        var group = CanvasEdits.placed(id, CGRect(x: around.minX - 24, y: around.minY - 48, width: around.width + 48, height: around.height + 72))
        (group["type"], group["label"]) = ("group", "Diagram")
        // The new group takes the place of the nodes in the group they shared, if they did.
        let shared = Set(nodes.map(\.group))
        if shared.count == 1, let one = shared.first, !one.isEmpty { group["group"] = one }
        // Only the outermost of the selection join it: what is inside a selected group stays there.
        let ids = Set(nodes.map(\.id))
        let outer = nodes.filter { !ids.contains($0.group) }
        let back: Fields = ["update_nodes": outer.map { ["id": $0.id, "group": $0.group] }, "remove_nodes": [id]]
        guard edit("Group", ["add_nodes": [group], "update_nodes": outer.map { ["id": $0.id, "group": id] }], { _ in back }) != nil else { return false }
        select([id])
        return true
    }

    /// Takes the selected groups away and leaves what was in them where it is, selected.
    @discardableResult
    func ungroup() -> Bool {
        let board = board
        let groups = selected.filter { $0.kind == "group" }
        if groups.isEmpty { return false }
        let outer = Dictionary(uniqueKeysWithValues: groups.map { ($0.id, $0.group) })
        func out(_ group: String) -> String {
            var group = group
            while let next = outer[group] { group = next }
            return group
        }
        let inside = board.nodes.filter { outer[$0.group] != nil && outer[$0.id] == nil }
        let arrows = board.edges.filter { outer[$0.from] != nil || outer[$0.to] != nil }
        let back: Fields = [
            "add_nodes": groups.map(CanvasEdits.fields), "add_edges": arrows.map(CanvasEdits.fields),
            "update_nodes": inside.map { ["id": $0.id, "group": $0.group] },
        ]
        let call: Fields = ["update_nodes": inside.map { ["id": $0.id, "group": out($0.group)] }, "remove_nodes": Array(outer.keys)]
        guard edit("Ungroup", call, { _ in back }) != nil else { return false }
        select(inside.map(\.id))
        return true
    }
}
