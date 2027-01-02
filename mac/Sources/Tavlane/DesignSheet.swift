import AppKit
import TavlaneCore

/// The tools of the sheet, each with its key and what the next click does.
enum SheetTool: CaseIterable {
    case select, step, choice, text, arrow, table

    var symbol: String {
        switch self {
        case .select: "cursorarrow"
        case .step: "rectangle"
        case .choice: "diamond"
        case .text: "textformat"
        case .arrow: "arrow.up.right"
        case .table: "tablecells"
        }
    }

    var key: Character {
        switch self {
        case .select: "v"
        case .step: "r"
        case .choice: "d"
        case .text: "t"
        case .arrow: "a"
        case .table: "e"
        }
    }

    var name: String {
        switch self {
        case .select: "Select"
        case .step: "Step"
        case .choice: "Choice"
        case .text: "Text"
        case .arrow: "Arrow"
        case .table: "Table"
        }
    }

    var tip: String {
        switch self {
        case .select: ""
        case .arrow: "Click where the arrow starts"
        default: "Click where the \(name.lowercased()) goes"
        }
    }
}

/// The sheet of a design page: where it is looked at, what is held, and every edit made by hand. What it
/// draws is in `SheetView`, what a page has and what an edit does in `Canvas.swift` and `CanvasEdit.swift`,
/// the bar, the menus, and the comments around it in `DesignPage.swift`. The same behaviour as
/// `linux/src/diagram.rs`.
@Observable
final class DesignSheet {
    enum Hold {
        case pan
        /// `into` is the arrow a step would go into, `join` the diagram a shape would.
        case move(ids: Set<String>, around: CGRect, by: CGPoint, guides: [CanvasGuide], join: String, into: String?)
        case resize(id: String, box: CGRect)
        /// `next` when a click without a drag adds the next step.
        case connect(from: CanvasEnd, next: Bool)
        case reconnect(edge: String, start: Bool)
        case marquee(CGRect)
        case draw(CGRect)
        /// A press that was all it was: Shift and a click, or an arrow.
        case done
    }

    struct Drag {
        var hold: Hold
        let start: CGPoint
        /// The pointer on the page, now.
        var now: CGPoint
        let view: CanvasView
        var moved = false
        /// What was pressed and chosen already.
        var pressed: String?
    }

    struct Hover: Equatable {
        var id: String?
        var row = -1
        var next: String?
    }

    /// How far outside a shape the arrows are that add the next step, and how large what takes the pointer is.
    static let nextAway: CGFloat = 24
    static let nextReach: CGFloat = 11

    @ObservationIgnored unowned let model: AppModel
    @ObservationIgnored unowned let pages: CanvasModel
    @ObservationIgnored private(set) lazy var view = SheetView(self)

    private(set) var tool = SheetTool.select
    private(set) var isToolHeld = false
    private(set) var arrowFrom: String?
    /// The diagram that is open in place; "" while a press means whole frames.
    private(set) var level = ""
    private(set) var scale: CGFloat = 1
    /// What is chosen, on screen, for the bar beside it; nil while there is nothing to show it for.
    private(set) var beside: CGRect?
    /// Frames in the air over the page button: where the pointer is, and which page it is on.
    private(set) var overPages: CGPoint?
    /// Until the pages show under the button.
    @ObservationIgnored private var waiting: Task<Void, Never>?
    /// Where the page button is, in the sheet's own points (above its top edge).
    @ObservationIgnored var pageButton = CGRect.zero

    @ObservationIgnored private(set) var at = CanvasView()
    @ObservationIgnored private(set) var drag: Drag?
    @ObservationIgnored private(set) var hover = Hover()
    @ObservationIgnored private(set) var isFaded = false
    @ObservationIgnored var isSpaceDown = false {
        didSet { point(pointer) }
    }
    @ObservationIgnored private(set) var pointer = CGPoint.zero
    /// The node or arrow whose text is open.
    @ObservationIgnored private(set) var editing: (id: String, isArrow: Bool)?
    /// The page whose place `at` is; nil until it fits.
    @ObservationIgnored private var placed: String?
    @ObservationIgnored private var known: Set<String> = []
    /// What Undo moves is still this far off, times how much is left.
    @ObservationIgnored private(set) var undoing: (far: [String: CGPoint], left: CGFloat) = ([:], 0)
    @ObservationIgnored private(set) var arriving: (ids: Set<String>, left: CGFloat) = ([], 0)

    init(_ model: AppModel, _ pages: CanvasModel) { (self.model, self.pages) = (model, pages) }

    var editor: CanvasEditor { pages.editor }
    var board: CanvasBoard { pages.open ?? CanvasBoard() }
    private var size: CGSize { view.bounds.size }
    private var px: CGFloat { 1 / at.scale }

    // MARK: The page

    /// Brings the sheet up to date with a page that was read again.
    func fill() {
        let board = board
        let ids = Set(board.nodes.map(\.id))
        if placed != pages.openID {
            endText(save: false)
            (level, drag, hover, arrowFrom) = ("", nil, Hover(), nil)
        } else {
            tellNew(board, ids.subtracting(known))
        }
        known = ids
        place()
        if let going = pages.going, pages.open != nil, size.width > 0 {
            pages.going = nil
            level = ""
            editor.select(going)
            if let box = CanvasPlan.bounds(editor.selected) { show(box) }
        }
        refresh()
    }

    /// What an agent added fades in, and a message says so. The view never moves by itself.
    private func tellNew(_ board: CanvasBoard, _ new: Set<String>) {
        guard !new.isEmpty else { return }
        arrive(new)
        let actor = pages.lastActor
        guard !actor.isEmpty, let project = model.selectedProject else { return }
        // What came with a new group is said by its name.
        let outer = board.nodes.filter { new.contains($0.id) && !new.contains($0.group) }
        guard let first = outer.first else { return }
        let what = outer.count == 1 ? first.short(28) : "\(outer.count) items"
        let (page, ids) = (board.id, outer.map(\.id))
        model.happened("canvas-added", "\(actor) added \(what)", buttons: [
            ToastButton(title: "Show") { [pages] in pages.show(page, project: project.id, nodes: ids) },
        ])
    }

    private func arrive(_ ids: Set<String>) {
        view.run("arrive", 0.14) { [self] left in arriving = (ids, left) }
    }

    /// Gives a page that was just opened its place: the one it was left at, or all of it.
    func place() {
        guard placed != pages.openID, size.width > 0, let page = pages.openID else { return }
        placed = page
        look(pages.views[page] ?? CanvasView.fit(CanvasPlan.bounds(board.nodes), size))
    }

    /// Draws the page as it is now, with the bar beside what is chosen.
    func refresh() {
        if !level.isEmpty, board.node(level) == nil { level = "" }
        view.needsDisplay = true
        placeBar()
        view.placeField()
    }

    private func placeBar() {
        var next: CGRect?
        if drag?.moved != true, editing == nil {
            if let box = CanvasPlan.bounds(editor.selected) {
                next = at.toScreen(box)
            } else if let route = editor.arrow.flatMap(board.route) {
                next = CGRect(origin: at.toScreen(CanvasPlan.middle(route)), size: .zero)
            }
        }
        if beside != next { beside = next }
    }

    /// Changes the page through its editor, then shows it as it is.
    @discardableResult
    func edit<T>(_ change: (CanvasEditor) -> T) -> T {
        let page = pages.openID
        let done = change(editor)
        let ids = Set(board.nodes.map(\.id))
        if page == pages.openID, !known.isEmpty, !ids.isSubset(of: known) { arrive(ids.subtracting(known)) }
        // The first thing drawn made the first page: it stays where it was drawn.
        if page == nil { placed = pages.openID }
        known = ids
        refresh()
        return done
    }

    /// Undo or Redo: what it moves glides back.
    func step(back: Bool) {
        let before = Dictionary(uniqueKeysWithValues: board.nodes.map { ($0.id, $0.box.origin) })
        edit { back ? $0.undo() : $0.redo() }
        var far: [String: CGPoint] = [:]
        for node in board.nodes {
            if let was = before[node.id], was != node.box.origin { far[node.id] = CGPoint(x: was.x - node.x, y: was.y - node.y) }
        }
        if !far.isEmpty { view.run("undo", 0.16) { [self] left in undoing = (far, left) } }
    }

    // MARK: The view

    private func look(_ next: CanvasView) {
        at = next
        if let placed { pages.views[placed] = next }
        if scale != next.scale { scale = next.scale }
        refresh()
    }

    private func glide(to next: CanvasView) {
        let (from, size) = (at, size)
        view.run("view", 0.24) { [self] left in look(from.toward(next, 1 - left, size)) }
    }

    /// Moves the view by hand: at once, and a glide that was on its way stops.
    func turn(_ next: CanvasView) {
        view.stop("view")
        look(next)
    }

    func fit() { glide(to: CanvasView.fit(CanvasPlan.bounds(board.nodes), size)) }
    /// Zooms about the middle of the page.
    func zoom(by factor: CGFloat) { glide(to: at.zoomed(at: CGPoint(x: size.width / 2, y: size.height / 2), by: factor)) }
    func show(_ box: CGRect) { glide(to: at.centered(on: box, size)) }
    private func bringOut(_ box: CGRect) { if !at.shown(size).contains(box) { show(box) } }
    func showChosen() { if let box = CanvasPlan.bounds(editor.selected) { bringOut(box) } }

    // MARK: Under the pointer

    /// What a press at a point means: a frame while no diagram is open, inside the open one the shape there.
    /// The open diagram's own ground is nothing.
    func target(_ p: CGPoint) -> CanvasNode? {
        let board = board
        return board.hit(p).flatMap { $0.id == level ? nil : board.at($0, level: level) }
    }

    private func setHover(_ next: Hover) {
        guard hover != next else { return }
        hover = next
        view.needsDisplay = true
    }

    func leave() { setHover(Hover()) }

    func point(_ screen: CGPoint) {
        pointer = screen
        guard drag == nil, editing == nil else { return }
        let (next, cursor) = under(at.toCanvas(screen))
        setHover(next)
        cursor.set()
    }

    private func under(_ p: CGPoint) -> (Hover, NSCursor) {
        let board = board
        let pointed = target(p)
        // What the chosen shape and the one under the pointer show beside them: on the way out to an arrow
        // the shape stays the one.
        if tool == .select, at.scale >= CanvasPlan.words {
            for node in [editor.only, board.node(hover.id)].compactMap({ $0 }) where node.hasNext {
                if let side = CanvasEdits.next(node.box, p, away: Self.nextAway * px, reach: Self.nextReach * px) {
                    return (Hover(id: node.id, next: side), .pointingHand)
                }
                if hover.id == node.id, pointed == nil, node.box.grown((Self.nextAway + Self.nextReach) * px).holds(p) {
                    return (Hover(id: node.id), .arrow)
                }
            }
        }
        if let was = board.node(hover.id),
           CanvasEdits.handle(was.box, p, reach: 10 * px) != nil || CanvasEdits.rowHandle(was, p, reach: 10 * px)?.row == hover.row {
            return (hover, .crosshair)
        }
        let next = Hover(id: pointed?.id, row: pointed.map { CanvasEdits.row($0, at: p.y) } ?? -1)
        if let only = editor.only, CanvasEdits.isCorner(only.box, p, reach: 8 * px) {
            return (next, .frameResize(position: .bottomRight, directions: .all))
        }
        if isSpaceDown { return (next, .openHand) }
        if tool != .select { return (next, .crosshair) }
        return (next, .arrow)
    }

    // MARK: The pointer

    func press(_ screen: CGPoint, middle: Bool, shift: Bool) {
        endText(save: true)
        view.focus()
        view.stop("view")
        let p = at.toCanvas(screen)
        pages.spot = nil
        let (hold, pressed) = take(p, middle: middle, shift: shift)
        drag = Drag(hold: hold, start: screen, now: p, view: at, pressed: pressed)
        refresh()
    }

    /// What a press takes hold of, and what of the chosen things it was on.
    private func take(_ p: CGPoint, middle: Bool, shift: Bool) -> (Hold, String?) {
        // The middle button, and any drag while Space is held, pans wherever it is pressed.
        if middle || isSpaceDown { return (.pan, nil) }
        if tool != .select, tool != .arrow { return (.draw(CGRect(p, p)), nil) }
        let board = board
        let reach = 8 * px
        if !shift, tool == .select {
            if let only = editor.only, CanvasEdits.isCorner(only.box, p, reach: reach) { return (.resize(id: only.id, box: only.box), nil) }
            if let arrow = editor.arrow, let route = board.route(arrow), let first = route.first, let last = route.last {
                for (isStart, end) in [(true, first), (false, last)] where abs(end.x - p.x) <= reach && abs(end.y - p.y) <= reach {
                    return (.reconnect(edge: arrow.id, start: isStart), nil)
                }
            }
            for node in [editor.only, board.node(hover.id)].compactMap({ $0 }) {
                if node.hasNext, at.scale >= CanvasPlan.words,
                   let side = CanvasEdits.next(node.box, p, away: Self.nextAway * px, reach: Self.nextReach * px) {
                    return (.connect(from: CanvasEnd(node: node.id, side: side), next: true), nil)
                }
                if let row = CanvasEdits.rowHandle(node, p, reach: reach) {
                    return (.connect(from: CanvasEnd(node: node.id, side: row.side, row: row.row), next: false), nil)
                }
                if let side = CanvasEdits.handle(node.box, p, reach: reach) {
                    return (.connect(from: CanvasEnd(node: node.id, side: side), next: node.hasNext), nil)
                }
            }
        }
        // A press outside the open diagram leaves it.
        if let open = board.node(level), !open.box.holds(p) { level = "" }
        guard let node = target(p) else {
            if tool == .arrow { return (.done, nil) }
            if let edge = board.edge(at: p, reach: 6 * px) {
                editor.select(edge: edge.id)
                return (.done, nil)
            }
            return (.marquee(CGRect(p, p)), nil)
        }
        if tool == .arrow { return (.connect(from: CanvasEnd(node: node.id), next: false), nil) }
        if shift {
            editor.toggle(node.id)
            return (.done, nil)
        }
        let had = editor.selection.contains(node.id)
        if !had { editor.select([node.id]) }
        let around = CanvasPlan.bounds(editor.selected) ?? node.box
        return (.move(ids: board.withInside(editor.selection), around: around, by: .zero, guides: [], join: "", into: nil), had ? node.id : nil)
    }

    func dragTo(_ screen: CGPoint, option: Bool) {
        pointer = screen
        guard var held = drag else { return }
        let (dx, dy) = (screen.x - held.start.x, screen.y - held.start.y)
        // A press that barely moves is a click, not a drag.
        if !held.moved, abs(dx) < 4, abs(dy) < 4 { return }
        let begins = !held.moved
        held.moved = true
        let p = at.toCanvas(screen)
        held.now = p
        let start = held.view.toCanvas(held.start)
        switch held.hold {
        case .pan:
            drag = held
            return look(held.view.moved(dx, dy))
        case .move(let ids, let around, _, _, _, _):
            let (by, guides) = linedUp(ids, around, CGPoint(x: p.x - start.x, y: p.y - start.y), isFree: option)
            let board = board
            let box = around.offsetBy(dx: by.x, dy: by.y)
            let joins = level.isEmpty && editor.selected.allSatisfy(\.joins)
            // One step that no arrow touches yet, held with its middle on an arrow, goes into it.
            var into: String?
            if let only = editor.only, ["shape", "task"].contains(only.kind), !board.edges.contains(where: { $0.from == only.id || $0.to == only.id }) {
                into = board.edge(at: CGPoint(x: box.midX, y: box.midY), reach: 14 * px)?.id
            }
            held.hold = .move(ids: ids, around: around, by: by, guides: guides, join: joins ? CanvasEdits.joining(board, box, held: ids) : "", into: into)
        case .resize(let id, let box):
            held.hold = .resize(id: id, box: CanvasEdits.resized(board.node(id)?.box ?? box, to: p))
        case .marquee: held.hold = .marquee(CGRect(start, p))
        case .draw: held.hold = .draw(CGRect(start, p))
        case .connect, .reconnect, .done: break
        }
        drag = held
        if begins { placeBar() }
        view.needsDisplay = true
        follow(screen)
    }

    /// How far a drag has its nodes: lined up with others, unless Option is held.
    private func linedUp(_ ids: Set<String>, _ around: CGRect, _ by: CGPoint, isFree: Bool) -> (CGPoint, [CanvasGuide]) {
        if isFree { return (CGPoint(x: by.x.rounded(), y: by.y.rounded()), []) }
        let shown = at.shown(size)
        let others = board.nodes.filter { $0.group == level && !ids.contains($0.id) && $0.box.touches(shown) }.map(\.box)
        let box = around.offsetBy(dx: by.x, dy: by.y)
        let (sideways, along, guides) = CanvasEdits.snap(box, others, within: (level.isEmpty ? 6 : 5) * px)
        var (dx, dy) = (sideways, along)
        // Inside a diagram what lines up with nothing keeps to steps of 4.
        if !level.isEmpty {
            if !guides.contains(where: \.isUpright) { dx = (box.minX / 4).rounded() * 4 - box.minX }
            if guides.allSatisfy(\.isUpright) { dy = (box.minY / 4).rounded() * 4 - box.minY }
        }
        return (CGPoint(x: (by.x + dx).rounded(), y: (by.y + dy).rounded()), guides)
    }

    func release(shift: Bool) {
        let over = endOverPages()
        guard let held = drag else { return }
        drag = nil
        defer { refresh() }
        if let over {
            // Let go over the pages: on one it goes there, beside them it stays.
            if let page = over { moveTo(page) }
            return
        }
        guard held.moved else { return click(held) }
        switch held.hold {
        case .pan, .done: break
        case .draw(let box): useTool(nil, drawn: box)
        case .move(let ids, _, let by, _, let join, let into):
            let board = board
            let to = Dictionary(uniqueKeysWithValues: ids.compactMap { board.node($0) }.map { ($0.id, CGPoint(x: $0.x + by.x, y: $0.y + by.y)) })
            if let into, let only = editor.only, let place = to[only.id] {
                edit { $0.insert(into, node: only.id, at: place) }
            } else {
                let joins = join.isEmpty ? [:] : Dictionary(uniqueKeysWithValues: editor.selection.map { ($0, join) })
                edit { $0.move(to, join: joins) }
            }
        case .resize(let id, let box): edit { $0.resize(id, to: box) }
        case .reconnect(let edge, let start):
            if let to = end(held.now) { edit { $0.reconnect(edge, start: start, to: to.node, side: to.side) } }
        case .connect(let from, _): drop(from, held.now)
        case .marquee(let box):
            var inside = CanvasEdits.marquee(board.nodes.filter { $0.group == level }, box)
            if shift { inside += editor.selection }
            editor.select(inside)
        }
    }

    /// Puts back what is in the air.
    @discardableResult
    func cancel() -> Bool {
        _ = endOverPages()
        guard drag != nil else { return false }
        drag = nil
        refresh()
        return true
    }

    /// What an arrow let go at a point joins: the node, and the dot of its side or the row under it.
    private func end(_ p: CGPoint) -> CanvasEnd? {
        guard let node = target(p) else { return nil }
        let side = node.isFrame ? nil : CanvasEdits.handle(node.box, p, reach: 14 * px)
        return CanvasEnd(node: node.id, side: side ?? "", row: CanvasEdits.row(node, at: p.y))
    }

    /// The side a point is on, seen from the middle of a box.
    static func facing(_ box: CGRect, _ p: CGPoint) -> String {
        let (dx, dy) = (p.x - box.midX, p.y - box.midY)
        return abs(dx) * box.height >= abs(dy) * box.width ? (dx >= 0 ? "right" : "left") : (dy >= 0 ? "bottom" : "top")
    }

    /// An arrow let go on a node joins it; on empty space it makes the next one there, open for typing.
    private func drop(_ from: CanvasEnd, _ p: CGPoint) {
        let to = end(p)
        used()
        if let to {
            if to.node != from.node { edit { $0.connect(from, to) } }
            return
        }
        guard let node = board.node(from.node) else { return }
        let side = from.side.isEmpty ? Self.facing(node.box, p) : from.side
        if let made = edit({ $0.connectNew(from.node, side, at: p, group: node.group) }) { beginText(made) }
    }

    private func click(_ held: Drag) {
        switch held.hold {
        case .pan: return
        case .draw: return useTool(held.now, drawn: nil)
        case .connect(let from, true): return addNext(from.node, from.side)
        default: break
        }
        if NSApp.currentEvent?.clickCount == 2, tool == .select {
            if case .resize = held.hold { return }
            return doubleClick(held.now)
        }
        // A click on a diagram that is chosen already opens it, at the shape under the pointer.
        if let id = held.pressed, let only = editor.only, only.id == id, only.isDiagram {
            level = id
            editor.select(target(held.now).map { [$0.id] } ?? [])
            return say("Editing the diagram. The arrows beside a step add the next one. Escape leaves it.")
        }
        if let id = held.pressed {
            editor.select([id])
        } else if case .marquee = held.hold {
            editor.select([])
        }
    }

    /// Opens what it is on: a prototype's page, a diagram in place, a task, a shape's text, an arrow's label.
    /// On empty space it adds a text there.
    private func doubleClick(_ p: CGPoint) {
        let board = board
        let node = target(p)
        let frame = node.flatMap { $0.isDiagram ? $0 : nil } ?? board.node(level)
        // The first step, or table, of a diagram with nothing in it.
        if let frame, frame.box.holds(p), !board.nodes.contains(where: { $0.group == frame.id }) {
            level = frame.id
            add(isER(frame) ? "table" : "shape", at: p)
        } else if let node {
            open(node)
        } else if let edge = board.edge(at: p, reach: 6 * px) {
            beginLabel(edge.id)
        } else {
            add("text", at: p)
        }
    }

    func isER(_ diagram: CanvasNode) -> Bool {
        diagram.label.split(separator: " ").contains("ER") || pages.er.contains("\(pages.openID ?? "")/\(diagram.id)")
    }

    func open(_ node: CanvasNode) {
        switch node.kind {
        case "prototype": if !node.missing { pages.openPrototype(node.prototype) }
        case "group": enter(node)
        case "task": if let task = model.tasks.first(where: { $0.id == node.taskId }) { model.openFull(task) }
        default: beginText(node.id)
        }
    }

    /// Opens a diagram in place: the view glides to it, and a press means the shapes in it.
    func enter(_ group: CanvasNode) {
        level = group.id
        editor.select([])
        glide(to: CanvasView.fit(group.box, size))
        refresh()
        say("Editing \(group.short(60)). Escape leaves it.")
    }

    /// Chooses a node, with the diagram it is in open.
    func choose(_ node: CanvasNode) {
        level = node.group
        editor.select([node.id])
        refresh()
    }

    /// Chooses what is under a place for its menu, unless it is chosen already; where that is on the page.
    func choose(at screen: CGPoint) -> CGPoint {
        endText(save: true)
        view.focus()
        let p = at.toCanvas(screen)
        let id = target(p)?.id
        if id.map(editor.selection.contains) != true { editor.select(id.map { [$0] } ?? []) }
        refresh()
        return p
    }

    // MARK: To another page

    /// What is in the air, in a few words.
    var carried: String {
        editor.only?.short(28) ?? "\(editor.selection.count) items"
    }

    /// Follows a drag over the page button: after a moment the pages show under it, as rows to let go on. They
    /// are drawn by the page and not in a popover, which would take the pointer from the drag.
    private func follow(_ p: CGPoint) {
        guard let drag, case .move = drag.hold else { return }
        if overPages != nil {
            // Back over the page the frame is a frame again.
            if p.y > 0, !dropMenu.insetBy(dx: -24, dy: -24).contains(p) { _ = endOverPages() } else { overPages = p }
        } else if pageButton.contains(p) {
            guard waiting == nil else { return }
            waiting = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(250))
                guard let self, !Task.isCancelled, self.pageButton.contains(self.pointer), self.drag != nil else { return }
                self.overPages = self.pointer
                self.isFaded = true
                self.view.needsDisplay = true
            }
        } else {
            waiting?.cancel()
            waiting = nil
        }
    }

    static let dropRow: CGFloat = 32
    private var dropPages: [CanvasInfo] { model.selectedProject.map(pages.pages) ?? [] }
    var dropMenu: CGRect { CGRect(x: 10, y: 4, width: 280, height: CGFloat(dropPages.count) * Self.dropRow + 12) }

    /// The page the pointer is on in the drop menu.
    var pageUnder: String? {
        guard let p = overPages, p.x >= dropMenu.minX, p.x <= dropMenu.maxX else { return nil }
        let row = Int(((p.y - dropMenu.minY - 6) / Self.dropRow).rounded(.down))
        let pages = dropPages
        guard pages.indices.contains(row), pages[row].id != self.pages.openID else { return nil }
        return pages[row].id
    }

    /// Takes the pages away again. Not nil when they showed, with the page the pointer was on.
    private func endOverPages() -> String?? {
        waiting?.cancel()
        waiting = nil
        guard overPages != nil else { return nil }
        let page = pageUnder
        overPages = nil
        isFaded = false
        return .some(page)
    }

    /// Sends what is chosen to another page, with a message that takes it back or goes there.
    func moveTo(_ page: String) {
        guard let project = model.selectedProject, let moved = edit({ $0.moveTo(page) }) else { return }
        let name = pages.pages(project).first { $0.id == page }?.name ?? page
        model.happened("canvas-moved", "Moved to \(name)", buttons: [
            ToastButton(title: "Show") { [pages] in pages.show(page, project: project.id, nodes: moved.nodes) },
        ]) { [self] in _ = edit { $0.takeBack(moved) } }
    }

    // MARK: Adding

    /// Where a new node of this size goes without a place of its own: the middle of the view, right of what
    /// is there already.
    func freeSpot(_ width: CGFloat, _ height: CGFloat) -> CGPoint {
        let middle = at.toCanvas(CGPoint(x: size.width / 2, y: size.height / 2))
        var to = CGRect(x: (middle.x - width / 2).rounded(), y: (middle.y - height / 2).rounded(), width: width, height: height)
        let board = board
        if let open = board.node(level)?.box.insetBy(dx: 24, dy: 24) {
            to.origin.x = min(max(to.minX, open.minX), max(open.maxX - width, open.minX))
            to.origin.y = min(max(to.minY, open.minY), max(open.maxY - height, open.minY))
        }
        let there = board.nodes.filter { $0.group == level }.map(\.box)
        while let taken = there.first(where: { $0.grown(8).touches(to) }) { to.origin.x = taken.maxX + (level.isEmpty ? 80 : 24) }
        return to.origin
    }

    /// A new shape, text, table, or note: at a point (its middle), as large as a dragged box, or where there
    /// is room. Over a diagram it goes into it, and the diagram is open from then on.
    func add(_ kind: String, shape: String = "", at middle: CGPoint? = nil, drawn: CGRect? = nil) {
        let size: CGSize = switch (kind, shape) {
        case ("table", _): CGSize(width: 220, height: 120)
        case ("text", "note"): CGSize(width: 160, height: 104)
        case ("text", _): CGSize(width: 120, height: 32)
        case (_, "diamond"): CGSize(width: 164, height: 96)
        default: CGSize(width: 164, height: 64)
        }
        if shape == "note" { level = "" }
        let place = drawn?.origin ?? middle.map { CGPoint(x: ($0.x - size.width / 2).rounded(), y: ($0.y - size.height / 2).rounded()) }
            ?? freeSpot(size.width, size.height)
        let group = !level.isEmpty ? level : shape == "note" ? "" : CanvasEdits.joining(board, drawn ?? CGRect(origin: place, size: size))
        guard let id = edit({ $0.add(kind, at: place, shape: shape, group: group, size: drawn?.size) }) else { return }
        level = group
        showChosen()
        beginText(id)
    }

    /// An empty diagram in the middle of the view, chosen, with its name ready to type.
    func addDiagram(isER: Bool) {
        level = ""
        let spot = freeSpot(480, 250)
        guard let id = edit({ $0.add("group", at: spot, shape: isER ? "New ER diagram" : "New flow") }) else { return }
        if isER { pages.er.insert("\(pages.openID ?? "")/\(id)") }
        showChosen()
        beginText(id)
    }

    func addPrototype(_ prototype: String, at p: CGPoint? = nil) {
        level = ""
        let spot = p ?? freeSpot(480, 300)
        if edit({ $0.addPrototype(prototype, at: spot) }) != nil { showChosen() }
    }

    /// The next step of a flow, open for typing.
    func addNext(_ from: String, _ side: String) {
        hover.next = nil
        guard let id = edit({ $0.addNext(from, side) }) else { return }
        showChosen()
        beginText(id)
    }

    /// A step in the middle of an arrow, open for typing.
    func insert(_ edge: String) {
        guard let id = edit({ $0.insert(edge) }) else { return }
        showChosen()
        beginText(id)
    }

    func pick(_ tool: SheetTool, held: Bool = false) {
        self.tool = tool
        isToolHeld = held && tool != .select
        arrowFrom = nil
        view.focus()
        if tool == .arrow {
            say("Arrow. Choose what it starts from and press Return.")
        } else if tool != .select {
            say("\(tool.name). Press Return to add it, or click where it goes.")
        }
        view.needsDisplay = true
    }

    /// After one use the tool is Select again, unless it was held.
    private func used() {
        arrowFrom = nil
        if !isToolHeld { tool = .select }
    }

    private func useTool(_ p: CGPoint?, drawn: CGRect?) {
        // With the keyboard, into the diagram that is chosen.
        if p == nil, drawn == nil, level.isEmpty, let only = editor.only, only.isDiagram { level = only.id }
        let kind = tool
        used()
        switch kind {
        case .table: add("table", at: p, drawn: drawn)
        case .text: add("text", at: p, drawn: drawn)
        case .choice: add("shape", shape: "diamond", at: p, drawn: drawn)
        default: add("shape", at: p, drawn: drawn)
        }
    }

    // MARK: The text over a node

    func beginText(_ id: String, typed: String? = nil) {
        guard let node = board.node(id), let text = CanvasEdits.text(node) else { return }
        openText((id, false), node.isDiagram ? text : typed ?? text, selects: node.isDiagram || typed == nil)
        view.field.toolTip = node.kind == "table" ? "The table's name, then a line for each column: name, type, and pk or fk" : nil
    }

    func beginLabel(_ edge: String) {
        if let edge = board.edge(edge) { openText((edge.id, true), edge.label, selects: true) }
    }

    private func openText(_ what: (id: String, isArrow: Bool), _ text: String, selects: Bool) {
        endText(save: true)
        editing = what
        refresh()
        view.openField(text, selects: selects)
    }

    /// Where the open text belongs: over its node, over a diagram's name, or on an arrow's middle.
    var fieldPlace: CGRect? {
        guard let editing else { return nil }
        var box: CGRect
        if editing.isArrow {
            guard let route = board.edge(editing.id).flatMap(board.route) else { return nil }
            let p = at.toScreen(CanvasPlan.middle(route))
            box = CGRect(x: p.x - 90, y: p.y - 18, width: 180, height: 36)
        } else {
            guard let node = board.node(editing.id) else { return nil }
            let on = at.toScreen(node.box)
            let least = node.kind == "table" ? CGSize(width: 260, height: 140) : CGSize(width: 220, height: 64)
            box = node.isDiagram ? CGRect(x: on.minX, y: on.minY - 34, width: 220, height: 32)
                : CGRect(x: on.minX, y: on.minY, width: max(on.width, least.width), height: min(max(on.height, least.height), 320))
        }
        box.size.width = min(box.width, max(size.width - 16, 120))
        box.origin.x = min(max(box.minX, 8), max(size.width - box.width - 8, 8))
        box.origin.y = min(max(box.minY, 8), max(size.height - box.height - 8, 8))
        return box
    }

    /// Closes the open text, saved or as it was.
    func endText(save: Bool) {
        guard let (id, isArrow) = editing else { return }
        editing = nil
        let text = view.closeField()
        guard save else { return refresh() }
        edit { editor in
            if isArrow {
                editor.select(edge: id)
                return editor.setEdge("Edit label") { $0.label = text.trimmingCharacters(in: .whitespacesAndNewlines) }
            }
            return editor.setText(id, text)
        }
    }

    /// The keys of the open text. In a box Return saves and Shift+Return is a new line; ⌘Return goes on with
    /// the next box to the right, and Tab with one below. A longer text saves with ⌘Return.
    func textKey(_ event: NSEvent) -> Bool {
        guard let (id, isArrow) = editing else { return false }
        let (command, shift) = (event.modifierFlags.contains(.command), event.modifierFlags.contains(.shift))
        let kind = isArrow ? "" : board.node(id)?.kind ?? ""
        let (isReturn, isTab) = (event.keyCode == 36 || event.keyCode == 76, event.keyCode == 48)
        let goesOn = kind == "shape" && ((isReturn && command) || (isTab && !shift))
        // An arrow's label and a diagram's name are one line.
        let isLine = isArrow || kind == "shape" || kind == "group"
        let saves = goesOn || (isReturn && !shift && (command || isLine))
        guard saves || event.keyCode == 53 else { return false }
        endText(save: saves)
        view.focus()
        if goesOn { addNext(id, isTab ? "bottom" : "right") }
        return true
    }

    // MARK: The keyboard

    func say(_ words: String) { AppModel.announce(words) }

    private static let sides: [Int: (side: String, x: CGFloat, y: CGFloat)] = [
        NSLeftArrowFunctionKey: ("left", -1, 0), NSRightArrowFunctionKey: ("right", 1, 0),
        NSUpArrowFunctionKey: ("top", 0, -1), NSDownArrowFunctionKey: ("bottom", 0, 1),
    ]

    /// Keys with ⌘. False leaves them to the menus.
    func commandKey(_ event: NSEvent) -> Bool {
        guard !event.modifierFlags.contains(.option), !event.modifierFlags.contains(.control),
              let key = event.charactersIgnoringModifiers?.lowercased(), let first = key.unicodeScalars.first else { return false }
        let shift = event.modifierFlags.contains(.shift)
        // ⌘ with an arrow key adds the next step that way.
        if let way = Self.sides[Int(first.value)] {
            guard let only = editor.only, only.hasNext else { return false }
            addNext(only.id, way.side)
            return true
        }
        switch key {
        case "z": step(back: !shift)
        case "d" where !shift: edit { $0.duplicate() }
        case "g": edit { shift ? $0.ungroup() : $0.group() }
        case "x" where !shift: cut()
        case "v" where !shift: paste()
        case "a" where !shift: chooseAll()
        default: return false
        }
        return true
    }

    func cut() {
        if editor.cut() { say("Cut. Paste it on another page.") }
    }

    func chooseAll() {
        editor.select(board.nodes.filter { $0.group == level }.map(\.id))
        refresh()
    }

    func delete() {
        if !editor.selection.isEmpty || editor.selectedEdge != nil { edit { $0.delete() } }
    }

    /// The other keys. False passes them on.
    func key(_ event: NSEvent) -> Bool {
        guard event.modifierFlags.isDisjoint(with: [.command, .option, .control]) else { return false }
        let shift = event.modifierFlags.contains(.shift)
        let typed = event.charactersIgnoringModifiers ?? ""
        let has = !editor.selection.isEmpty
        if let way = typed.unicodeScalars.first.flatMap({ Self.sides[Int($0.value)] }) {
            if has {
                let by: CGFloat = shift ? 20 : 4
                edit { $0.nudge(way.x * by, way.y * by) }
            } else {
                turn(at.moved(-way.x * 80, -way.y * 80))
            }
            return true
        }
        switch event.keyCode {
        case 49:
            isSpaceDown = true
            return true
        case 51, 117:
            delete()
            return true
        case 53: return escape()
        case 36, 76: return enter()
        case 48: return tab(back: shift)
        case 115:
            fit()
            return true
        default: break
        }
        // A letter is text while one shape or note is chosen. Else a letter picks a tool.
        if tool == .select, let only = editor.only, ["shape", "text"].contains(only.kind), let words = event.characters,
           let first = words.unicodeScalars.first, !CharacterSet.controlCharacters.contains(first), first.value < 0xF700 {
            beginText(only.id, typed: words)
            return true
        }
        switch typed.lowercased() {
        case "+", "=": zoom(by: CanvasView.step)
        case "-", "_": zoom(by: 1 / CanvasView.step)
        case "!": fit()
        case "1": if shift { fit() } else { zoom(by: 1 / at.scale) }
        case "i": pickImage()
        default:
            guard let letter = typed.lowercased().first, let tool = SheetTool.allCases.first(where: { $0.key == letter }) else { return false }
            pick(tool)
        }
        return true
    }

    /// One step out at a time: the drag, the tool, what is chosen, the open diagram.
    private func escape() -> Bool {
        if cancel() { return true }
        if tool != .select {
            pick(.select)
        } else if !editor.selection.isEmpty || editor.selectedEdge != nil {
            editor.select([])
        } else if !level.isEmpty {
            let left = level
            level = board.node(left)?.group ?? ""
            editor.select([left])
        } else {
            return false
        }
        refresh()
        return true
    }

    private func enter() -> Bool {
        if tool == .arrow {
            guard let only = editor.only else { return true }
            if let from = arrowFrom, from != only.id {
                edit { $0.connect(CanvasEnd(node: from), CanvasEnd(node: only.id)) }
                used()
            } else {
                arrowFrom = only.id
                say("Now choose what it points to and press Return.")
            }
        } else if tool != .select {
            useTool(nil, drawn: nil)
        } else if let only = editor.only {
            open(only)
        } else if let edge = editor.selectedEdge {
            beginLabel(edge)
        } else {
            return false
        }
        return true
    }

    /// Tab goes through the frames in reading order, or through what is in the open diagram; past the last
    /// one it leaves the page.
    private func tab(back: Bool) -> Bool {
        let board = board
        let next = board.next(editor.only?.id, by: back ? -1 : 1, level: level)
        editor.select(next.map { [$0.id] } ?? [])
        if let next {
            bringOut(next.box)
            say(board.reads(next))
        }
        refresh()
        return next != nil
    }

    // MARK: Files and paste

    func pickImage() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png, .jpeg, .gif, .webP]
        if panel.runModal() == .OK { takeFiles(panel.urls) }
    }

    /// Makes a prototype from a file or a folder, and puts it on the page. The core checks what it is given.
    private func newPrototype(_ name: String, _ what: [String: Any], at p: CGPoint?) {
        struct Made: Decodable { let number: Int }
        guard let project = model.selectedProject else { return }
        let args = what.merging(["project_id": project.id, "name": name]) { $1 }
        guard let made: Made = model.attempt({ try model.store.call("create_prototype", args) }) else { return }
        addPrototype("\(project.key)-P\(made.number)", at: p)
    }

    /// Files dropped or pasted on the page: a folder or an HTML file is a prototype, a Mermaid file a diagram,
    /// a picture an image. Anything else is named in one message.
    func takeFiles(_ files: [URL], at place: CGPoint? = nil) {
        var refused: [String] = []
        var p = place
        for file in files {
            let (name, path) = (file.deletingPathExtension().lastPathComponent, file.path(percentEncoded: false))
            var isFolder: ObjCBool = false
            FileManager.default.fileExists(atPath: path, isDirectory: &isFolder)
            switch file.pathExtension.lowercased() {
            case _ where isFolder.boolValue: newPrototype(name, ["folder": path], at: p)
            case "html", "htm": newPrototype(name, ["files": [["path": "index.html", "source": path]]], at: p)
            case "mmd", "mermaid":
                if let text = model.attempt({ try String(contentsOf: file, encoding: .utf8) }) { takeText(text, at: p) }
            case "png", "jpg", "jpeg", "gif", "webp":
                let spot = p ?? freeSpot(320, 200)
                if edit({ $0.addImage(path, at: spot, group: level) }) != nil { showChosen() }
            default: refused.append(file.lastPathComponent)
            }
            // The next one goes beside it.
            p = p.map { CGPoint(x: $0.x + 560, y: $0.y) }
        }
        if !refused.isEmpty {
            model.errorMessage = refused.joined(separator: ", ")
                + ": a page takes a folder or an HTML file, a Mermaid file (.mmd), and pictures."
        }
    }

    func takeText(_ given: String, at p: CGPoint? = nil) {
        let text = given.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return }
        if CanvasEdits.isHTML(text) {
            return newPrototype(CanvasEdits.title(ofHTML: text), ["files": [["path": "index.html", "text": text]]], at: p)
        }
        if editor.isMermaid(text) {
            // Into the diagram that is open or chosen, while it is empty; else as a diagram of its own.
            let board = board
            let group = board.node(level) ?? editor.only
            let isEmpty = group?.kind == "group" && !board.nodes.contains { $0.group == group?.id }
            level = ""
            edit { $0.addMermaid(text, into: isEmpty ? group?.id : nil) }
        } else {
            let spot = p ?? freeSpot(320, 160)
            edit { $0.addText(text, at: spot, group: level) }
            if CanvasEdits.isUnreadMermaid(text) {
                model.happened("canvas-unread", "This kind of Mermaid text is not supported yet. It is kept in a note.")
            }
        }
        showChosen()
    }

    /// ⌘V: what was cut on another page comes here; files, a picture, a web page's HTML, and Mermaid text
    /// become what they are; other text is a note.
    func paste(at p: CGPoint? = nil) {
        if editor.hasCut {
            let spot = p ?? freeSpot(480, 300)
            if edit({ $0.pasteCut(at: spot) }) { return showChosen() }
        }
        let board = NSPasteboard.general
        let only: [NSPasteboard.ReadingOptionKey: Any] = [.urlReadingFileURLsOnly: true]
        if let files = board.readObjects(forClasses: [NSURL.self], options: only) as? [URL], !files.isEmpty {
            takeFiles(files, at: p)
        } else if let text = board.string(forType: .string) {
            takeText(text, at: p)
        } else if let image = NSImage(pasteboard: board), let data = image.tiffRepresentation,
                  let png = NSBitmapImageRep(data: data)?.representation(using: .png, properties: [:]) {
            // The core copies the file in, so this one can go again.
            let file = URL.temporaryDirectory.appending(path: "\(UUID().uuidString).png")
            guard model.attempt({ try png.write(to: file) }) != nil else { return }
            takeFiles([file], at: p)
            try? FileManager.default.removeItem(at: file)
        }
    }
}
