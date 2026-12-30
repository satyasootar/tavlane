import AppKit
import QuartzCore
import SwiftUI
import TavlaneCore

/// The sheet of a design page as one drawing under one scale: the dots, frames, diagrams, shapes, tables,
/// arrows, and what is chosen or held. It hands the pointer and the keys to `DesignSheet`.
final class SheetView: NSView {
    private unowned let sheet: DesignSheet
    let field = SheetField.make()
    /// By file; nil while it is read or when there is none.
    private var pictures: [URL: CGImage?] = [:]
    private var link: CADisplayLink?
    private var moves: [String: (start: CFTimeInterval, length: CFTimeInterval, step: (CGFloat) -> Void)] = [:]

    init(_ sheet: DesignSheet) {
        self.sheet = sheet
        super.init(frame: .zero)
        registerForDraggedTypes([.fileURL])
        setAccessibilityElement(true)
        setAccessibilityRole(.group)
        setAccessibilityLabel("Design page")
        field.sheet = sheet
        field.isHidden = true
        addSubview(field)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("made in code only") }

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override var isOpaque: Bool { true }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func setFrameSize(_ size: NSSize) {
        super.setFrameSize(size)
        sheet.place()
        sheet.refresh()
    }

    func focus() {
        if window?.firstResponder !== self { window?.makeFirstResponder(self) }
    }

    override func becomeFirstResponder() -> Bool {
        needsDisplay = true
        return true
    }

    override func resignFirstResponder() -> Bool {
        needsDisplay = true
        return true
    }

    // MARK: Movement

    /// Runs `step` with how much is left, from 1 to 0; at once with movement off or for a key.
    func run(_ name: String, _ length: CFTimeInterval, _ step: @escaping (CGFloat) -> Void) {
        guard Motion.moves, window != nil else {
            moves[name] = nil
            step(0)
            needsDisplay = true
            return
        }
        moves[name] = (CACurrentMediaTime(), length, step)
        step(1)
        if link == nil {
            link = displayLink(target: self, selector: #selector(tick))
            link?.add(to: .main, forMode: .common)
        }
    }

    func stop(_ name: String) { moves[name] = nil }

    @objc private func tick() {
        let now = CACurrentMediaTime()
        for (name, move) in moves {
            let part = min(1, (now - move.start) / move.length)
            if part >= 1 { moves[name] = nil }
            move.step(CGFloat(pow(1 - part, 4)))
        }
        needsDisplay = true
        if moves.isEmpty {
            link?.invalidate()
            link = nil
        }
    }

    // MARK: Pointer and keys

    private func place(_ event: NSEvent) -> CGPoint { convert(event.locationInWindow, from: nil) }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect], owner: self))
    }

    override func mouseMoved(with event: NSEvent) { sheet.point(place(event)) }
    override func mouseExited(with event: NSEvent) { sheet.leave() }
    override func mouseDown(with event: NSEvent) { sheet.press(place(event), middle: false, shift: event.modifierFlags.contains(.shift)) }
    override func mouseDragged(with event: NSEvent) { sheet.dragTo(place(event), option: event.modifierFlags.contains(.option)) }
    override func mouseUp(with event: NSEvent) { sheet.release(shift: event.modifierFlags.contains(.shift)) }

    override func otherMouseDown(with event: NSEvent) {
        guard event.buttonNumber == 2 else { return super.otherMouseDown(with: event) }
        sheet.press(place(event), middle: true, shift: false)
    }

    override func otherMouseDragged(with event: NSEvent) { if event.buttonNumber == 2 { sheet.dragTo(place(event), option: false) } }
    override func otherMouseUp(with event: NSEvent) { if event.buttonNumber == 2 { sheet.release(shift: false) } }
    override func menu(for event: NSEvent) -> NSMenu? { sheet.menu(at: place(event)) }

    override func scrollWheel(with event: NSEvent) {
        // Two fingers move the page; a wheel does too, and zooms with ⌘.
        let by: CGFloat = event.hasPreciseScrollingDeltas ? 1 : 16
        if event.modifierFlags.contains(.command) {
            let turns = event.scrollingDeltaY * by / 40
            sheet.turn(sheet.at.zoomed(at: place(event), by: pow(CanvasView.step, turns)))
        } else {
            sheet.turn(sheet.at.moved(event.scrollingDeltaX * by, event.scrollingDeltaY * by))
        }
    }

    override func magnify(with event: NSEvent) { sheet.turn(sheet.at.zoomed(at: place(event), by: 1 + event.magnification)) }

    override func keyDown(with event: NSEvent) {
        if !sheet.key(event) { super.keyDown(with: event) }
    }

    override func keyUp(with event: NSEvent) {
        if event.keyCode == 49 { sheet.isSpaceDown = false } else { super.keyUp(with: event) }
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if window?.firstResponder === self, event.modifierFlags.contains(.command), sheet.commandKey(event) { return true }
        return super.performKeyEquivalent(with: event)
    }

    // The Edit menu.
    @objc func undo(_ sender: Any?) { sheet.step(back: true) }
    @objc func redo(_ sender: Any?) { sheet.step(back: false) }
    @objc func cut(_ sender: Any?) { sheet.cut() }
    @objc func paste(_ sender: Any?) { sheet.paste() }
    @objc func delete(_ sender: Any?) { sheet.delete() }
    override func selectAll(_ sender: Any?) { sheet.chooseAll() }

    // MARK: Files

    private func files(_ info: any NSDraggingInfo) -> [URL] {
        info.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
    }

    override func draggingEntered(_ sender: any NSDraggingInfo) -> NSDragOperation { files(sender).isEmpty ? [] : .copy }

    override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
        let p = sheet.at.toCanvas(convert(sender.draggingLocation, from: nil))
        sheet.takeFiles(files(sender), at: CGPoint(x: p.x.rounded(), y: p.y.rounded()))
        return true
    }

    // MARK: The text over a node

    func openField(_ text: String, selects: Bool) {
        field.string = text
        field.isHidden = false
        placeField()
        window?.makeFirstResponder(field)
        field.setSelectedRange(selects ? NSRange(location: 0, length: (text as NSString).length) : NSRange(location: (text as NSString).length, length: 0))
    }

    func placeField() {
        if let place = sheet.fieldPlace, !field.isHidden { field.frame = place }
    }

    /// Hides it and answers with what was typed.
    func closeField() -> String {
        let text = field.string
        field.isHidden = true
        if window?.firstResponder === field, !field.isLeaving { window?.makeFirstResponder(self) }
        return text
    }

    // MARK: Accessibility

    override func accessibilityChildren() -> [Any]? {
        let board = sheet.board
        let nodes: [Any] = board.nodes.filter { $0.group == sheet.level }.map { node in
            NSAccessibilityElement.element(
                withRole: .button, frame: NSAccessibility.screenRect(fromView: self, rect: sheet.at.toScreen(node.box)),
                label: board.reads(node), parent: self)
        }
        return field.isHidden ? nodes : nodes + [field]
    }

    // MARK: Drawing

    private enum Ink {
        static let sunk = NSColor(Tone.sunk), raised = NSColor(Tone.raised), hover = NSColor(Tone.hover), page = NSColor(Tone.page)
        static let line = NSColor(Tone.line), strong = NSColor(Tone.strongLine)
        static let text = NSColor(Tone.text), text2 = NSColor(Tone.text2), text3 = NSColor(Tone.text3)
        static let today = NSColor(Tone.today), done = NSColor(Tone.done), doing = NSColor(Tone.inProgress)
    }

    /// The color a node or an arrow has, by its label color's name or as `#rrggbb`.
    private func own(_ color: String) -> NSColor {
        guard color.hasPrefix("#") else { return NSColor(Palette.color(color)) }
        return UInt32(color.dropFirst(), radix: 16).map { Tone.rgb($0) } ?? Ink.strong
    }

    private func mix(_ one: NSColor, _ other: NSColor, _ part: CGFloat) -> NSColor {
        guard let one = one.usingColorSpace(.sRGB), let other = other.usingColorSpace(.sRGB) else { return one }
        return one.blended(withFraction: part, of: other) ?? one
    }

    override func draw(_ dirtyRect: NSRect) {
        guard let context = NSGraphicsContext.current?.cgContext else { return }
        drawGround(context)
        drawPage(context, sheet.at, bounds.size, chosen: sheet.editor.selection)
        drawMarks()
        drawChoice()
        if window?.firstResponder === self, NSApp.isFullKeyboardAccessEnabled, sheet.editor.selection.isEmpty, sheet.editor.selectedEdge == nil {
            stroke(NSBezierPath(roundedRect: bounds.insetBy(dx: 3, dy: 3), xRadius: 6, yRadius: 6), Accent.current, 2)
        }
    }

    /// Dots every 20 units, gone below half size.
    private func drawGround(_ context: CGContext) {
        Ink.sunk.setFill()
        bounds.fill()
        let at = sheet.at
        let alpha = min(max((at.scale - 0.3) / 0.2, 0), 1)
        if alpha == 0 { return }
        let gap = 20 * at.scale
        func start(_ from: CGFloat) -> CGFloat {
            let past = (from * at.scale).truncatingRemainder(dividingBy: gap)
            return past < 0 ? past + gap : past
        }
        context.saveGState()
        context.setStrokeColor(Ink.strong.withAlphaComponent(alpha).cgColor)
        context.setLineWidth(1.2)
        context.setLineDash(phase: start(at.x), lengths: [1.2, gap - 1.2])
        for y in stride(from: gap - start(at.y), to: bounds.height, by: gap) {
            context.move(to: CGPoint(x: 0, y: y))
            context.addLine(to: CGPoint(x: bounds.width, y: y))
        }
        context.strokePath()
        context.restoreGState()
    }

    /// A node's box as it is drawn now: where a drag has it, or Undo's glide.
    private func box(_ node: CanvasNode) -> CGRect {
        if let drag = sheet.drag, drag.moved {
            switch drag.hold {
            case .move(let ids, _, let by, _, _, _) where ids.contains(node.id): return node.box.offsetBy(dx: by.x, dy: by.y)
            case .resize(let id, let box) where id == node.id: return box
            default: break
            }
        }
        if sheet.undoing.left > 0, let far = sheet.undoing.far[node.id] {
            return node.box.offsetBy(dx: far.x * sheet.undoing.left, dy: far.y * sheet.undoing.left)
        }
        return node.box
    }

    private func route(_ board: CanvasBoard, _ edge: CanvasEdge) -> [CGPoint]? {
        guard let from = board.node(edge.from), let to = board.node(edge.to) else { return nil }
        return CanvasPlan.route(edge, box(from), box(to))
    }

    /// The page itself, without anything that is only on screen: for the picture of it too.
    // ponytail: draws and routes all that is in view each time; cache the routes if a thousand arrows drag slowly.
    private func drawPage(_ context: CGContext, _ at: CanvasView, _ size: CGSize, chosen: Set<String>) {
        let board = sheet.board
        let shown = at.shown(size).grown(40 / at.scale)
        let words = at.scale >= CanvasPlan.words
        let order = board.drawOrder.map { ($0, box($0)) }
        var held: Set<String> = []
        if sheet.isFaded, case .move(let ids, _, _, _, _, _)? = sheet.drag?.hold { held = ids }
        func draw(_ node: CanvasNode, _ box: CGRect) {
            guard box.touches(shown) else { return }
            let isNew = sheet.arriving.left > 0 && sheet.arriving.ids.contains(node.id)
            guard isNew || held.contains(node.id) else { return drawNode(board, node, box, words) }
            context.saveGState()
            context.setAlpha(isNew ? 1 - sheet.arriving.left : 0.35)
            context.beginTransparencyLayer(in: box.grown(2), auxiliaryInfo: nil)
            drawNode(board, node, box, words)
            context.endTransparencyLayer()
            context.restoreGState()
        }
        context.saveGState()
        context.scaleBy(x: at.scale, y: at.scale)
        context.translateBy(x: -at.x, y: -at.y)
        for (node, box) in order where node.kind == "group" { draw(node, box) }
        var labels: [(edge: CanvasEdge, middle: CGPoint)] = []
        for edge in board.edges {
            guard let route = route(board, edge), CanvasPlan.around(route).touches(shown) else { continue }
            let isHeld = chosen.contains(edge.from) || chosen.contains(edge.to)
            drawEdge(edge, route, !edge.color.isEmpty ? own(edge.color) : isHeld ? Accent.current : Ink.text3, words)
            if words, !edge.label.isEmpty { labels.append((edge, CanvasPlan.middle(route))) }
        }
        for (node, box) in order where node.kind != "group" { draw(node, box) }
        for (edge, middle) in labels {
            // The ground it lies on, so that the line doesn't cross the words.
            let group = board.node(edge.from)?.group ?? ""
            let size = measure(edge.label, Self.font(12), 240, lines: 1)
            let place = CGRect(x: middle.x - size.width / 2 - 5, y: middle.y - size.height / 2 - 1, width: size.width + 10, height: size.height + 2)
            fill(rounded(place, 4), !group.isEmpty && group == board.node(edge.to)?.group ? Ink.raised : Ink.sunk)
            write(edge.label, Self.font(12), Ink.text2, in: place.insetBy(dx: 5, dy: 0))
        }
        context.restoreGState()
        for (node, box) in order where node.isFrame && box.grown(30).touches(shown) {
            drawName(board, node, at.toScreen(box), isChosen: chosen.contains(node.id))
        }
    }

    private func drawEdge(_ edge: CanvasEdge, _ route: [CGPoint], _ ink: NSColor, _ words: Bool) {
        let path = line(route)
        if words, route.count > 1 {
            let last = route.count - 1
            for (kind, before, tip, isStart) in [(edge.toEnd, route[last - 1], route[last], false), (edge.fromEnd, route[1], route[0], true)] {
                if kind == "arrow" || (kind.isEmpty && !isStart) {
                    let head = CanvasPlan.head(before, tip, size: 9)
                    path.append(line([head[1], head[0], head[2]]))
                }
                for stroke in CanvasPlan.relation(kind, before, tip) { path.append(line(stroke)) }
            }
        }
        stroke(path, ink, 1.5)
    }

    private func drawNode(_ board: CanvasBoard, _ node: CanvasNode, _ box: CGRect, _ words: Bool) {
        let color = node.color.isEmpty ? nil : own(node.color)
        let edge = color ?? Ink.strong
        switch node.kind {
        case "group" where node.isDiagram:
            card(box, 8, Ink.raised, edge, 1)
            if words, !board.nodes.contains(where: { $0.group == node.id }) {
                let isER = sheet.isER(node)
                center([
                    (isER ? "Press E to add the first table" : "Double-click to add the first step", Self.font(13, .semibold), Ink.text),
                    (isER ? "Or paste a Mermaid erDiagram. Your AI can draw it too." : "Or paste a Mermaid flowchart. Your AI can draw it too.",
                     Self.font(12), Ink.text2),
                ], in: box, inset: 24)
            }
        case "group":
            card(box, 8, mix(Ink.raised, color ?? Ink.text, color == nil ? 0.03 : 0.07), color ?? Ink.line, 1)
            if words {
                write(node.label, Self.font(12, .semibold), Ink.text2, in: CGRect(x: box.minX + 12, y: box.minY + 6, width: box.width - 24, height: 20))
            }
        case "table": drawTable(node, box, edge, words)
        case "image", "prototype": drawPicture(board, node, box, words)
        case "task":
            card(box, 8, Ink.raised, edge, 1.5)
            if words { drawTask(node, box) }
        case "text":
            if let color { card(box, 8, mix(Ink.sunk, color, 0.16), color, 1) }
            guard words else { return }
            let inset = color == nil ? CGPoint(x: 4, y: 4) : CGPoint(x: 14, y: 12)
            var y = box.minY + inset.y
            for (text, isHeading) in CanvasPlan.lines(node.text) {
                let left = box.maxY - y
                if left < 14 { break }
                let font = isHeading ? Self.font(14, .semibold) : Self.font(13)
                let place = CGRect(x: box.minX + inset.x, y: y, width: box.width - 2 * inset.x, height: left)
                y += max(17, write(text, font, Ink.text, in: place, lines: Int(max(1, left / 17)), isMiddle: false).height) + 2
            }
        default:
            let path: NSBezierPath
            switch node.shape {
            case "ellipse": path = NSBezierPath(ovalIn: box)
            case "diamond":
                path = line(CanvasPlan.sides.map { CanvasPlan.anchor(box, $0) })
                path.close()
            case "rounded": path = rounded(box, min(box.height / 2, 32))
            default: path = rounded(box, 8)
            }
            fill(path, Ink.raised)
            stroke(path, edge, 1.5)
            guard words, !node.text.isEmpty else { return }
            // The words keep to the middle, where a circle and a diamond are widest.
            let isRound = node.shape == "ellipse" || node.shape == "diamond"
            let parts = node.text.split(separator: "\n", maxSplits: 1, omittingEmptySubsequences: false).map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            var lines = [(parts[0], Self.font(13, .semibold), Ink.text)]
            if parts.count > 1, !parts[1].isEmpty { lines.append((parts[1], Self.font(12), Ink.text3)) }
            center(lines, in: box, inset: isRound ? box.width * 0.16 : 10)
        }
    }

    /// The live task: its ring, its id, and its title.
    private func drawTask(_ node: CanvasNode, _ box: CGRect) {
        if node.missing { return center([("Task not found", Self.font(13), Ink.text3)], in: box, inset: 12) }
        let status: TaskStatus = ["todo": .todo, "doing": .doing, "done": .done][node.status] ?? .backlog
        let (font, lines) = (Self.font(13, .semibold), box.height < 80 ? 1 : 2)
        let high = measure(node.title, font, box.width - 24, lines: lines).height
        let y = box.midY - (high + 20) / 2
        symbol(status.symbol, NSColor(status.color), in: CGRect(x: box.minX + 12, y: y + 1, width: 14, height: 14))
        write(node.task, Self.font(12), Ink.text3, in: CGRect(x: box.minX + 32, y: y, width: box.width - 44, height: 16))
        write(node.title, font, Ink.text, in: CGRect(x: box.minX + 12, y: y + 20, width: box.width - 24, height: high), lines: lines, isMiddle: false)
    }

    private func drawPicture(_ board: CanvasBoard, _ node: CanvasNode, _ box: CGRect, _ words: Bool) {
        card(box, 8, Ink.raised, Ink.strong, 1)
        let isImage = node.kind == "image"
        if let file = file(board, node), let picture = picture(file) {
            NSGraphicsContext.saveGraphicsState()
            rounded(box, 8).addClip()
            let size = CGSize(width: picture.width, height: picture.height)
            let (x, y) = (box.width / size.width, box.height / size.height)
            // A picture is shown whole, a prototype fills its frame from the top.
            let by = isImage ? min(x, y) : max(x, y)
            let place = CGRect(
                x: box.midX - size.width * by / 2, y: isImage ? box.midY - size.height * by / 2 : box.minY, width: size.width * by, height: size.height * by)
            NSImage(cgImage: picture, size: size)
                .draw(in: place, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: [.interpolation: NSImageInterpolation.high.rawValue])
            NSGraphicsContext.restoreGraphicsState()
            stroke(rounded(box, 8), Ink.strong, 1)
        } else if words {
            let says = isImage && node.label.isEmpty ? "Picture not found" : node.says
            symbol(isImage ? "photo" : "macwindow", Ink.text3, in: CGRect(x: box.midX - 12, y: box.midY - 26, width: 24, height: 20))
            center([(says, Self.font(13), Ink.text2)], in: CGRect(x: box.minX, y: box.midY + 4, width: box.width, height: 24), inset: 12)
        }
    }

    /// A table: its name on a head, and a row a line. An entity's rows are a key mark, the column's name, and
    /// its type at the right; any other table's are its cells side by side.
    private func drawTable(_ node: CanvasNode, _ box: CGRect, _ edge: NSColor, _ words: Bool) {
        let shape = rounded(box, 8)
        NSGraphicsContext.saveGraphicsState()
        shape.addClip()
        fill(NSBezierPath(rect: box), Ink.raised)
        fill(NSBezierPath(rect: CGRect(x: box.minX, y: box.minY, width: box.width, height: CanvasPlan.tableHead)), Ink.hover)
        fill(NSBezierPath(rect: CGRect(x: box.minX, y: box.minY + CanvasPlan.tableHead - 1, width: box.width, height: 1)), Ink.line)
        if words {
            let (x, room, row) = (box.minX + 10, box.width - 20, CanvasPlan.tableRow)
            write(node.label, Self.font(13, .semibold), Ink.text, in: CGRect(x: x, y: box.minY, width: room, height: CanvasPlan.tableHead))
            let isEntity = CanvasPlan.isEntity(node.rows)
            for (index, line) in node.rows.enumerated() {
                let y = box.minY + CanvasPlan.tableHead + CGFloat(index) * row
                if y + row > box.maxY + 1 { break }
                func cell(_ at: Int) -> String { line.cells.indices.contains(at) ? line.cells[at] : "" }
                if isEntity {
                    let marks = [line.key ? "PK" : "", cell(2)].filter { !$0.isEmpty }.joined(separator: " ")
                    let mark = max(22, write(marks, Self.font(12, .semibold), line.key ? Ink.today : Ink.text3, in: CGRect(x: x, y: y, width: room, height: row)).width) + 8
                    let kind = measure(cell(1), Self.mono, room * 0.5, lines: 1).width
                    write(cell(1), Self.mono, Ink.text3, in: CGRect(x: x + room - kind, y: y, width: kind + 1, height: row))
                    write(cell(0), Self.font(13, line.key ? .semibold : .regular), Ink.text, in: CGRect(x: x + mark, y: y, width: room - kind - mark - 8, height: row))
                } else {
                    let each = (room + 8) / CGFloat(max(1, line.cells.count))
                    for (at, text) in line.cells.enumerated() {
                        write(text, Self.font(12, line.key ? .semibold : .regular), at == 0 ? Ink.text : Ink.text2,
                              in: CGRect(x: x + CGFloat(at) * each, y: y, width: each - 8, height: row))
                    }
                }
            }
        }
        NSGraphicsContext.restoreGraphicsState()
        stroke(shape, edge, 1.5)
    }

    /// The line over a frame, at one size at any zoom: its name, then a prototype's version and state, or what
    /// kind of diagram it is.
    private func drawName(_ board: CanvasBoard, _ node: CanvasNode, _ box: CGRect, isChosen: Bool) {
        let tone = isChosen ? Accent.current : Ink.text2
        let (y, room) = (box.minY - 24, max(box.width, 72))
        symbol(node.isDiagram ? "point.3.connected.trianglepath.dotted" : "macwindow", tone, in: CGRect(x: box.minX, y: y + 3, width: 14, height: 14))
        let state = node.isDiagram || node.missing ? "" : node.stateTitle
        let facts = node.isDiagram ? board.facts(node) : node.missing ? "" : "Version \(node.version)"
        let small = Self.font(12)
        func wide(_ text: String) -> CGFloat { text.isEmpty ? 0 : measure(text, small, 200, lines: 1).width }
        let needs = facts.isEmpty ? 0 : wide(facts) + 7 + (state.isEmpty ? 0 : wide(state) + 20)
        // The name gives way to the facts, but over a narrow frame it stands alone.
        let fits = room - 21 - needs >= 90
        let used = write(node.says.isEmpty ? node.kindName : node.says, Self.font(12, .semibold), tone,
                         in: CGRect(x: box.minX + 21, y: y, width: room - 21 - (fits ? needs : 0), height: 20)).width
        guard fits, !facts.isEmpty else { return }
        var x = box.minX + 28 + used
        x += write(facts, small, Ink.text3, in: CGRect(x: x, y: y, width: 200, height: 20)).width + 7
        guard !state.isEmpty else { return }
        let ink = node.status == "approved" ? Ink.done : node.status == "review" ? Ink.doing : Ink.text3
        fill(NSBezierPath(ovalIn: CGRect(x: x, y: y + 7, width: 6, height: 6)), ink)
        write(state, small, ink, in: CGRect(x: x + 11, y: y, width: 100, height: 20))
    }

    /// The markers of open comments: how many there are at a place.
    private func drawMarks() {
        let board = sheet.board
        var places: [(at: CGPoint, count: Int)] = []
        for comment in sheet.pages.comments where !comment.resolved {
            guard let at = board.marker(comment) else { continue }
            if let index = places.firstIndex(where: { $0.at == at }) { places[index].count += 1 } else { places.append((at, 1)) }
        }
        for (at, count) in places {
            let p = sheet.at.toScreen(at)
            let dot = CGRect(x: p.x - 11, y: p.y - 11, width: 22, height: 22)
            fill(NSBezierPath(ovalIn: dot), Accent.current)
            stroke(NSBezierPath(ovalIn: dot), Ink.sunk, 1.5)
            write("\(count)", Self.font(11, .semibold), Ink.page, in: dot, align: .center)
        }
    }

    /// The rings around what is chosen and under the pointer, their handles, and what a drag is drawing: all in
    /// points of the screen, whatever the zoom.
    private func drawChoice() {
        let (board, editor, at, accent) = (sheet.board, sheet.editor, sheet.at, Accent.current)
        let drag = sheet.drag.flatMap { $0.moved ? $0 : nil }
        let hover = sheet.hover
        func ring(_ box: CGRect, _ ink: NSColor, _ width: CGFloat) {
            stroke(rounded(at.toScreen(box).grown(width / 2), 8 * at.scale + width / 2), ink, width)
        }
        func dot(_ p: CGPoint, _ inside: NSColor, _ edge: NSColor) {
            let p = at.toScreen(p)
            let oval = NSBezierPath(ovalIn: CGRect(x: p.x - 4.5, y: p.y - 4.5, width: 9, height: 9))
            fill(oval, inside)
            stroke(oval, edge, 2)
        }
        func handles(_ node: CanvasNode, _ box: CGRect) {
            let row = drag == nil && hover.id == node.id ? hover.row : -1
            for side in CanvasPlan.sides {
                // A table's row under the pointer has its own two.
                dot(row >= 0 && CanvasPlan.isSideways(side) ? CanvasEdits.rowAnchor(node, row, side) : CanvasPlan.anchor(box, side), Ink.raised, accent)
            }
        }
        // An arrow at each side, a little outside: a click adds the next step there.
        func next(_ node: CanvasNode, _ box: CGRect) {
            guard sheet.tool == .select, drag == nil, at.scale >= CanvasPlan.words, node.hasNext else { return }
            for side in CanvasPlan.sides {
                let isOn = hover.id == node.id && hover.next == side
                let p = at.toScreen(CanvasEdits.nextPlace(box, side, away: DesignSheet.nextAway / at.scale))
                let oval = NSBezierPath(ovalIn: CGRect(x: p.x - 10, y: p.y - 10, width: 20, height: 20))
                fill(oval, isOn ? accent : Ink.raised)
                stroke(oval, isOn ? accent : Ink.strong, 1)
                let icon = ["left": "chevron.left", "top": "chevron.up", "bottom": "chevron.down"][side] ?? "chevron.right"
                symbol(icon, isOn ? Ink.page : Ink.text2, in: CGRect(x: p.x - 5, y: p.y - 5, width: 10, height: 10))
                if isOn, let ghost = editor.nextBox(node.id, side) {
                    stroke(rounded(at.toScreen(ghost), 8 * at.scale), accent.withAlphaComponent(0.7), 1.5, dash: [6, 4.5])
                }
            }
        }
        func along(_ route: [CGPoint], _ width: CGFloat, _ alpha: CGFloat = 1, dash: [CGFloat] = []) {
            stroke(line(route.map(at.toScreen)), accent.withAlphaComponent(alpha), width, dash: dash)
        }

        if let open = board.node(sheet.level) { ring(box(open), Ink.text3, 1) }
        if drag == nil, let node = board.node(hover.id), !editor.selection.contains(node.id) {
            ring(node.box, Ink.text3, 1)
            if sheet.tool == .select { handles(node, node.box) }
            next(node, node.box)
        }
        for node in editor.selected { ring(box(node), accent, 2) }
        var isCarried = false
        if case .move? = drag?.hold { isCarried = true }
        if let only = editor.only, !isCarried {
            let own = box(only)
            handles(only, own)
            next(only, own)
            // The corner that resizes.
            let p = at.toScreen(CGPoint(x: own.maxX, y: own.maxY))
            card(CGRect(x: p.x - 5, y: p.y - 5, width: 10, height: 10), 2, accent, Ink.raised, 1.5)
        }
        if let route = editor.arrow.flatMap({ self.route(board, $0) }), let first = route.first, let last = route.last {
            along(route, 4, 0.55)
            // Its two ends can be dragged to another shape.
            [first, last].forEach { dot($0, accent, Ink.raised) }
        }
        guard let drag else { return }
        switch drag.hold {
        case .connect(let from, _):
            guard let node = board.node(from.node) else { return }
            let side = from.side.isEmpty ? DesignSheet.facing(node.box, drag.now) : from.side
            let start = from.row >= 0 ? CanvasEdits.rowAnchor(node, from.row, side) : CanvasPlan.anchor(node.box, side)
            along(CanvasPlan.along(CanvasPlan.curve(start, side, drag.now, CanvasPlan.opposite(side))), 2)
            if let to = sheet.target(drag.now), to.id != node.id {
                ring(to.box, accent, 2)
                if !to.isFrame { handles(to, to.box) }
            }
        case .reconnect(let edge, let start):
            guard let route = board.edge(edge).flatMap({ self.route(board, $0) }), let first = route.first, let last = route.last else { return }
            along([start ? last : first, drag.now], 2, dash: [8, 6])
            if let to = sheet.target(drag.now) { ring(to.box, accent, 2) }
        case .move(_, _, _, let guides, let join, let into):
            if let group = board.node(join) { ring(group.box, accent, 2) }
            if let route = board.edge(into).flatMap({ self.route(board, $0) }) { along(route, 3) }
            for guide in guides {
                along(guide.isUpright ? [CGPoint(x: guide.at, y: guide.from), CGPoint(x: guide.at, y: guide.to)]
                    : [CGPoint(x: guide.from, y: guide.at), CGPoint(x: guide.to, y: guide.at)], 1)
            }
        case .marquee(let box), .draw(let box):
            let path = NSBezierPath(rect: at.toScreen(box))
            fill(path, accent.withAlphaComponent(0.12))
            stroke(path, accent, 1)
        case .pan, .resize, .done: break
        }
    }

    // MARK: Parts of a drawing

    private static func font(_ size: CGFloat, _ weight: NSFont.Weight = .regular) -> NSFont { .systemFont(ofSize: size, weight: weight) }
    private static let mono = NSFont.monospacedSystemFont(ofSize: 12, weight: .regular)

    private func rounded(_ box: CGRect, _ corner: CGFloat) -> NSBezierPath { NSBezierPath(roundedRect: box, xRadius: corner, yRadius: corner) }

    private func line(_ points: [CGPoint]) -> NSBezierPath {
        let path = NSBezierPath()
        path.lineJoinStyle = .round
        for (index, point) in points.enumerated() { index == 0 ? path.move(to: point) : path.line(to: point) }
        return path
    }

    private func fill(_ path: NSBezierPath, _ ink: NSColor) {
        ink.setFill()
        path.fill()
    }

    private func stroke(_ path: NSBezierPath, _ ink: NSColor, _ width: CGFloat, dash: [CGFloat] = []) {
        ink.setStroke()
        path.lineWidth = width
        if !dash.isEmpty { path.setLineDash(dash, count: dash.count, phase: 0) }
        path.stroke()
    }

    private func card(_ box: CGRect, _ corner: CGFloat, _ ground: NSColor, _ edge: NSColor, _ width: CGFloat) {
        let path = rounded(box, corner)
        fill(path, ground)
        stroke(path, edge, width)
    }

    private func symbol(_ name: String, _ ink: NSColor, in box: CGRect) {
        guard let image = PickIcon.symbol(name, ink), image.size.width > 0, image.size.height > 0 else { return }
        let by = min(box.width / image.size.width, box.height / image.size.height)
        let size = CGSize(width: image.size.width * by, height: image.size.height * by)
        image.draw(in: CGRect(x: box.midX - size.width / 2, y: box.midY - size.height / 2, width: size.width, height: size.height),
                   from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
    }

    private func words(_ text: String, _ font: NSFont, _ ink: NSColor, _ align: NSTextAlignment, _ lines: Int) -> NSAttributedString {
        let paragraph = NSMutableParagraphStyle()
        paragraph.alignment = align
        paragraph.lineBreakMode = lines == 1 ? .byTruncatingTail : .byWordWrapping
        return NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: ink, .paragraphStyle: paragraph])
    }

    private static let wraps: NSString.DrawingOptions = [.usesLineFragmentOrigin, .truncatesLastVisibleLine]
    private static func high(_ font: NSFont, _ lines: Int) -> CGFloat { ceil(font.ascender - font.descender + font.leading) * CGFloat(lines) }

    private func measure(_ text: String, _ font: NSFont, _ width: CGFloat, lines: Int) -> CGSize {
        let size = words(text, font, Ink.text, .left, lines)
            .boundingRect(with: CGSize(width: max(width, 1), height: Self.high(font, lines) + 1), options: Self.wraps).size
        return CGSize(width: ceil(size.width), height: ceil(size.height))
    }

    /// Writes a text and answers with its size. `isMiddle` centers it up and down.
    @discardableResult
    private func write(
        _ text: String, _ font: NSFont, _ ink: NSColor, in box: CGRect, align: NSTextAlignment = .left, lines: Int = 1, isMiddle: Bool = true
    ) -> CGSize {
        guard !text.isEmpty, box.width > 0 else { return .zero }
        let size = measure(text, font, box.width, lines: lines)
        let y = isMiddle ? box.midY - size.height / 2 : box.minY
        words(text, font, ink, align, lines).draw(with: CGRect(x: box.minX, y: y, width: box.width, height: size.height + 1), options: Self.wraps)
        return size
    }

    /// Texts under each other in the middle of a box, wrapped, as many lines as it has room for.
    private func center(_ texts: [(String, NSFont, NSColor)], in box: CGRect, inset: CGFloat) {
        let (most, width) = (Int(max(1, (box.height - 6) / 17 / CGFloat(texts.count))), box.width - 2 * inset)
        let heights = texts.map { measure($0.0, $0.1, width, lines: most).height }
        var y = box.midY - (heights.reduce(0, +) + CGFloat(2 * (texts.count - 1))) / 2
        for ((text, font, ink), height) in zip(texts, heights) {
            write(text, font, ink, in: CGRect(x: box.minX + inset, y: y, width: width, height: height), align: .center, lines: most, isMiddle: false)
            y += height + 2
        }
    }

    // MARK: Pictures

    /// The picture taken of a prototype's first screen, when there is one. A cache, never beside the store.
    static func pictureFile(_ prototype: String) -> URL {
        URL.cachesDirectory.appending(path: "Tavlane/Prototypes/\(prototype).png")
    }

    private func file(_ board: CanvasBoard, _ node: CanvasNode) -> URL? {
        if node.kind == "prototype" { return node.prototypeId.isEmpty ? nil : Self.pictureFile(node.prototypeId) }
        return node.image.isEmpty || board.imageFolder.isEmpty ? nil : URL(filePath: board.imageFolder).appending(path: node.image)
    }

    /// The picture of a file, read in the background the first time it is asked for.
    private func picture(_ file: URL) -> CGImage? {
        if let known = pictures[file] { return known }
        pictures[file] = .some(nil)
        Task { [weak self] in
            let read = await Task.detached { SheetView.read(file) }.value
            guard let self, let read else { return }
            self.pictures[file] = read
            self.needsDisplay = true
        }
        return nil
    }

    nonisolated private static func read(_ file: URL) -> CGImage? {
        guard let source = CGImageSourceCreateWithURL(file as CFURL, nil) else { return nil }
        return CGImageSourceCreateThumbnailAtIndex(source, 0, [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: 1280,
        ] as CFDictionary)
    }

    /// Another page has other pictures; a prototype's was taken anew.
    func forgetPictures() {
        pictures = [:]
        needsDisplay = true
    }

    /// The whole page as a PNG, twice as large as it is at 100 percent, less for a very large page.
    func png() -> Data? {
        guard let all = CanvasPlan.bounds(sheet.board.nodes)?.grown(48) else { return nil }
        let scale = min(6000 / max(all.width, all.height), 2)
        let size = CGSize(width: ceil(all.width * scale), height: ceil(all.height * scale))
        guard let bitmap = NSBitmapImageRep(
            bitmapDataPlanes: nil, pixelsWide: Int(size.width), pixelsHigh: Int(size.height), bitsPerSample: 8, samplesPerPixel: 4,
            hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0),
            let made = NSGraphicsContext(bitmapImageRep: bitmap) else { return nil }
        let context = made.cgContext
        context.translateBy(x: 0, y: size.height)
        context.scaleBy(x: 1, y: -1)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: true)
        effectiveAppearance.performAsCurrentDrawingAppearance {
            Ink.sunk.setFill()
            CGRect(origin: .zero, size: size).fill()
            drawPage(context, CanvasView(scale: scale, x: all.minX, y: all.minY), size, chosen: [])
        }
        NSGraphicsContext.restoreGraphicsState()
        return bitmap.representation(using: .png, properties: [:])
    }
}

/// The text over a node or an arrow.
final class SheetField: NSTextView {
    weak var sheet: DesignSheet?
    /// The keyboard is on its way to something else.
    private(set) var isLeaving = false

    static func make() -> SheetField {
        let field = SheetField(frame: .zero)
        field.setUp()
        return field
    }

    private func setUp() {
        isRichText = false
        allowsUndo = true
        font = .systemFont(ofSize: 13)
        textColor = NSColor(Tone.text)
        insertionPointColor = Accent.current
        backgroundColor = NSColor(Tone.raised)
        textContainerInset = NSSize(width: 6, height: 7)
        isAutomaticQuoteSubstitutionEnabled = false
        isAutomaticDashSubstitutionEnabled = false
        isVerticallyResizable = false
        wantsLayer = true
        layer?.cornerRadius = 6
        layer?.borderWidth = 2
        setAccessibilityLabel("Text")
    }

    override func updateLayer() {
        super.updateLayer()
        layer?.borderColor = Accent.current.cgColor
    }

    override func becomeFirstResponder() -> Bool {
        layer?.borderColor = Accent.current.cgColor
        return super.becomeFirstResponder()
    }

    override func keyDown(with event: NSEvent) {
        if hasMarkedText() || sheet?.textKey(event) != true { super.keyDown(with: event) }
    }

    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        // ⌘Return, which would be a menu's otherwise.
        if window?.firstResponder === self, event.keyCode == 36 || event.keyCode == 76, sheet?.textKey(event) == true { return true }
        return super.performKeyEquivalent(with: event)
    }

    override func resignFirstResponder() -> Bool {
        let left = super.resignFirstResponder()
        if left {
            isLeaving = true
            sheet?.endText(save: true)
            isLeaving = false
        }
        return left
    }
}
