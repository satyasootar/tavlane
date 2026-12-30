import SwiftUI
import TavlaneCore

// What the bar beside a shape or an arrow of a diagram offers. Drawing it and its gestures are the sheet's.

/// The text, the kind of shape, and the task of one; alignment and a group for several.
struct ShapeTools: View {
    let model: AppModel
    let sheet: DesignSheet
    let nodes: [CanvasNode]

    private static let kinds = [
        ("rectangle", "Step", "rectangle"), ("diamond", "Choice", "diamond"), ("capsule", "Start or end", "rounded"),
        ("circle", "Circle", "ellipse"), ("textformat", "Text", "text"),
    ]

    var body: some View {
        if nodes.count == 1, CanvasEdits.text(nodes[0]) != nil {
            Button { sheet.beginText(nodes[0].id) } label: { Image(systemName: "pencil") }.iconControl("Change the text (Return)")
        }
        let shapes = nodes.filter { ["shape", "text"].contains($0.kind) }
        if !shapes.isEmpty {
            Menu {
                ForEach(Self.kinds, id: \.2) { symbol, name, shape in
                    Toggle(isOn: Binding(get: { shapes.allSatisfy { $0.shapeName == shape } }, set: { _ in act { $0.setShape(shape) } })) {
                        Label(name, systemImage: symbol)
                    }
                }
            } label: { Image(systemName: "square.on.circle") }
                .menuControl(.quiet, icon: true)
                .help("Kind of shape")
        }
        if nodes.count == 1, ["shape", "text", "task"].contains(nodes[0].kind) {
            Menu {
                ForEach(model.tasksToLink, id: \.id) { task in
                    Toggle(isOn: Binding(get: { nodes[0].taskId == task.id }, set: { _ in
                        act { $0.linkTask(nodes[0].id, model.identifier(of: task)) }
                    })) { Text("\(model.identifier(of: task)) \(task.title)") }
                }
            } label: { Image(systemName: "link") }
                .menuControl(.quiet, icon: true)
                .help(nodes[0].kind == "task" ? "Show another task" : "Link to a task")
        }
        if nodes.count > 1 {
            Menu {
                ForEach(CanvasEdits.alignments, id: \.self) { how in Button(how.capitalized) { act { $0.align(how) } } }
            } label: { Image(systemName: "align.horizontal.left") }
                .menuControl(.quiet, icon: true)
                .help("Align")
            if !nodes.contains(where: \.isFrame) {
                Button { act { $0.group() } } label: { Image(systemName: "square.dashed") }.iconControl("Group (⌘G)")
            }
        }
    }

    private func act(_ change: (CanvasEditor) -> Bool) {
        sheet.view.focus()
        sheet.edit(change)
    }
}

/// A step in the middle of an arrow, its line, its label, and its ends.
struct ArrowTools: View {
    let sheet: DesignSheet
    let arrow: CanvasEdge

    private static let ends = [
        ("Arrow", "none", "arrow"), ("Arrow at both ends", "arrow", "arrow"), ("Line", "none", "none"), ("One to one", "one", "one"),
        ("One to many", "one", "many"), ("Many to one", "many", "one"), ("Many to many", "many", "many"),
    ]

    var body: some View {
        let board = sheet.board
        if board.node(arrow.from)?.isFrame == false, board.node(arrow.to)?.isFrame == false {
            Button { sheet.insert(arrow.id) } label: { Image(systemName: "plus") }.iconControl("Add a step here")
        }
        Menu {
            choice("Corners", arrow.line == "elbow") { $0.line = "elbow" }
            choice("Curve", arrow.line != "elbow") { $0.line = "" }
        } label: { Image(systemName: "arrow.turn.down.right") }
            .menuControl(.quiet, icon: true)
            .help("Line")
        Button { sheet.beginLabel(arrow.id) } label: { Image(systemName: "textformat") }.iconControl("Label (Return)")
        Menu {
            ForEach(Self.ends, id: \.0) { name, from, to in
                choice(name, (arrow.fromEnd.isEmpty ? "none" : arrow.fromEnd) == from && (arrow.toEnd.isEmpty ? "arrow" : arrow.toEnd) == to) {
                    // The document leaves out what is the default.
                    $0.fromEnd = from == "none" ? "" : from
                    $0.toEnd = to == "arrow" ? "" : to
                }
            }
        } label: { Image(systemName: "arrow.left.and.right") }
            .menuControl(.quiet, icon: true)
            .help("Ends")
    }

    private func choice(_ name: String, _ isOn: Bool, _ change: @escaping (inout CanvasEdge) -> Void) -> some View {
        Toggle(name, isOn: Binding(get: { isOn }, set: { _ in
            sheet.view.focus()
            sheet.edit { $0.setEdge("Arrow", change) }
        }))
    }
}
