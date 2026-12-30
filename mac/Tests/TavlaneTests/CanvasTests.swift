import TavlaneCore
import XCTest
@testable import Tavlane

/// The rules of Design, the same cases as `CanvasTests.cs` of the Windows app.
@MainActor
final class CanvasTests: XCTestCase {
    private func node(
        _ id: String, _ x: Double, _ y: Double, _ width: Double = 100, _ height: Double = 50, kind: String = "shape", group: String = "", shape: String = ""
    ) -> CanvasNode {
        var node = CanvasNode()
        (node.id, node.kind, node.group, node.shape) = (id, kind, group, shape)
        (node.x, node.y, node.width, node.height) = (x, y, width, height)
        return node
    }

    private func box(_ x: Double, _ y: Double, _ width: Double, _ height: Double) -> CGRect { CGRect(x: x, y: y, width: width, height: height) }
    private func at(_ x: Double, _ y: Double) -> CGPoint { CGPoint(x: x, y: y) }

    private func read<T: Decodable>(_ json: String) throws -> T {
        let decoder = JSONDecoder()
        decoder.keyDecodingStrategy = .convertFromSnakeCase
        return try decoder.decode(T.self, from: Data(json.utf8))
    }

    func testFitShowsAllOfAPageAndASmallOneAtItsOwnSize() {
        let content = box(-200, 100, 2000, 500)
        let view = CanvasView.fit(content, CGSize(width: 1000, height: 800))
        XCTAssertEqual(view.scale, 0.452, accuracy: 0.001)
        let shown = view.shown(CGSize(width: 1000, height: 800))
        XCTAssertTrue(shown.contains(content))
        XCTAssertEqual(shown.midX, content.midX, accuracy: 0.001)
        let small = CanvasView.fit(box(0, 0, 200, 100), CGSize(width: 1000, height: 800))
        XCTAssertEqual(small.scale, 1)
        XCTAssertEqual(small.toScreen(at(100, 50)), at(500, 400))
        XCTAssertEqual(CanvasView.fit(nil, CGSize(width: 1000, height: 800)), CanvasView())
        XCTAssertEqual(CanvasView.fit(content, .zero), CanvasView())
    }

    func testZoomKeepsThePointUnderThePointerAndStopsAtItsLimits() {
        let view = CanvasView(scale: 1, x: 50, y: 80)
        let held = view.toCanvas(at(300, 200))
        let still = view.zoomed(at: at(300, 200), by: CanvasView.step).toScreen(held)
        XCTAssertEqual(still.x, 300, accuracy: 0.001)
        XCTAssertEqual(still.y, 200, accuracy: 0.001)
        XCTAssertEqual(view.zoomed(at: .zero, by: 100).scale, CanvasView.largest)
        XCTAssertEqual(view.zoomed(at: .zero, by: 0.0001).scale, CanvasView.smallest)
        XCTAssertEqual(CanvasView(scale: 2).moved(30, -10), CanvasView(scale: 2, x: -15, y: 5))
    }

    func testTheNodeUnderThePointerIsTheOneDrawnLast() {
        let board = CanvasBoard(nodes: [
            node("inner", 60, 60, 300, 200, kind: "group", group: "outer"), node("outer", 0, 0, 600, 400, kind: "group"),
            node("a", 100, 100, group: "inner"), node("b", 150, 120), node("round", 400, 100, 100, 100, shape: "ellipse"),
            node("turn", 400, 250, 100, 100, shape: "diamond"),
        ])
        XCTAssertEqual(board.drawOrder.map(\.id), ["outer", "inner", "a", "b", "round", "turn"])
        XCTAssertEqual(board.hit(at(110, 110))?.id, "a")
        XCTAssertEqual(board.hit(at(160, 130))?.id, "b")
        XCTAssertEqual(board.hit(at(70, 70))?.id, "inner")
        XCTAssertNil(board.hit(at(700, 700)))
        // An ellipse and a diamond leave the corners of their box to what is under them.
        XCTAssertEqual(board.hit(at(403, 103))?.id, "outer")
        XCTAssertEqual(board.hit(at(405, 255))?.id, "outer")
        // Tab goes in reading order and leaves past either end.
        XCTAssertEqual(CanvasPlan.readingOrder(board.nodes.filter { $0.group.isEmpty }).map(\.id), ["outer", "b", "round", "turn"])
        XCTAssertEqual(board.next(nil, by: 1)?.id, "outer")
        XCTAssertEqual(board.next(nil, by: -1)?.id, "turn")
        XCTAssertNil(board.next("turn", by: 1))
        XCTAssertEqual(board.next(nil, by: 1, level: "outer")?.id, "inner")
        // A press means the frame while no diagram is open, and what is in it inside one.
        XCTAssertEqual(board.at(board.nodes[2], level: "").id, "outer")
        XCTAssertEqual(board.at(board.nodes[2], level: "outer").id, "inner")
        XCTAssertEqual(board.at(board.nodes[2], level: "inner").id, "a")
    }

    func testArrowsLeaveAndArriveAtTheSidesThatFaceEachOther() {
        let (left, right, below) = (box(0, 0, 100, 50), box(300, 10, 100, 50), box(20, 300, 100, 50))
        let straight = CanvasPlan.route(CanvasEdge(), left, right)
        XCTAssertEqual([straight.first, straight.last], [at(100, 25), at(300, 35)])
        let half = CanvasPlan.middle(straight)
        XCTAssertEqual(half.x, 200, accuracy: 0.001)
        XCTAssertEqual(half.y, 30, accuracy: 0.001)
        let across = CanvasPlan.sides(CanvasEdge(), box(0, 0, 100, 600), box(150, 500, 100, 50))
        XCTAssertEqual([across.from, across.to], ["right", "left"])

        let elbow = CanvasEdge(line: "elbow")
        XCTAssertEqual(CanvasPlan.route(elbow, left, right), [at(100, 25), at(200, 25), at(200, 35), at(300, 35)])
        XCTAssertEqual(CanvasPlan.route(elbow, left, below), [at(50, 50), at(50, 175), at(70, 175), at(70, 300)])
        XCTAssertEqual(
            CanvasPlan.route(CanvasEdge(fromSide: "right", toSide: "top", line: "elbow"), left, box(350, 300, 100, 50)),
            [at(100, 25), at(400, 25), at(400, 300)])
        // Back to an earlier step, whichever sides it has: round the boxes, never through them.
        for leave in CanvasPlan.sides {
            for arrive in CanvasPlan.sides {
                for (start, end) in [(right, left), (left, right), (below, left), (left, below), (right, below)] {
                    let round = CanvasPlan.route(CanvasEdge(fromSide: leave, toSide: arrive, line: "elbow"), start, end)
                    XCTAssertEqual([round.first, round.last], [CanvasPlan.anchor(start, leave), CanvasPlan.anchor(end, arrive)])
                    for (a, b) in zip(round, round.dropFirst()) {
                        XCTAssertTrue(a.x == b.x || a.y == b.y, "\(leave) to \(arrive)")
                        for box in [start, end] {
                            XCTAssertFalse(
                                max(a.x, b.x) > box.minX && min(a.x, b.x) < box.maxX && max(a.y, b.y) > box.minY && min(a.y, b.y) < box.maxY,
                                "\(leave) to \(arrive) crosses a box")
                        }
                    }
                }
            }
        }
        XCTAssertEqual(CanvasPlan.head(at(0, 0), at(100, 0)), [at(100, 0), at(90, 4.5), at(90, -4.5)])
        XCTAssertEqual(CanvasPlan.relation("many", at(0, 0), at(100, 0)), [[at(88, 0), at(100, 6)], [at(88, 0), at(100, -6)]])
        XCTAssertEqual(CanvasPlan.relation("one", at(0, 0), at(100, 0)), [[at(88, 6), at(88, -6)]])
        XCTAssertEqual(CanvasPlan.relation("arrow", at(0, 0), at(100, 0)), [])
        XCTAssertEqual(CanvasPlan.middle([at(0, 0), at(200, 0), at(200, 100)]), at(150, 0))
    }

    func testTableRowsAreReadAndEditedAsLines() throws {
        var table: CanvasNode = try read(
            #"{"id":"t","type":"table","label":"users","rows":[{"cells":["id","uuid"],"key":true},["email","text"]],"x":100,"y":100,"width":200,"height":88}"#)
        XCTAssertEqual(table.rows, [CanvasRow(["id", "uuid"], key: true), CanvasRow(["email", "text"])])
        let edge: CanvasEdge = try read(#"{"id":"e1","fromNode":"a","toNode":"b","toEnd":"none","label":"has many","line":"elbow"}"#)
        XCTAssertEqual([edge.from, edge.to, edge.toEnd, edge.line], ["a", "b", "none", "elbow"])

        XCTAssertEqual(CanvasEdits.text(table), "users\nid uuid pk\nemail text")
        XCTAssertNil(CanvasEdits.textFields(table, "users\r\nid uuid pk\r\nemail text\r\n"))
        XCTAssertEqual(CanvasEdits.rows("people\n* id | uuid\n\n name|text "), [CanvasRow(["id", "uuid"], key: true), CanvasRow(["name", "text"])])
        XCTAssertEqual(
            CanvasEdits.rows("t\nid uuid PK\nuser_id uuid fk\nat timestamp with time zone\nnote"),
            [CanvasRow(["id", "uuid"], key: true), CanvasRow(["user_id", "uuid", "FK"]), CanvasRow(["at", "timestamp with time zone"]), CanvasRow(["note"])])
        XCTAssertEqual(CanvasEdits.rows("t\nid uuid pk, fk\nref uk"), [CanvasRow(["id", "uuid", "FK"], key: true), CanvasRow(["ref", "", "UK"])])
        // Every row reads back as it was: one that isn't a name, a type, and keys keeps its bars.
        var odd = table
        odd.rows = [CanvasRow(["first name", "Ada"]), CanvasRow(["one line"]), CanvasRow(["a b", "c"], key: true), CanvasRow(["id", "uuid", "FK"])]
        XCTAssertEqual(CanvasEdits.text(odd), "users\nfirst name | Ada\none line |\n* a b | c\nid uuid fk")
        XCTAssertEqual(CanvasEdits.rows(CanvasEdits.text(odd) ?? ""), odd.rows)

        XCTAssertEqual([120, 140, 170, 189].map { CanvasEdits.row(table, at: $0) }, [-1, 0, 1, -1])
        XCTAssertEqual(CanvasEdits.rowHandle(table, at(303, 170), reach: 8)?.side, "right")
        XCTAssertNil(CanvasEdits.rowHandle(table, at(200, 170), reach: 8))
        XCTAssertTrue(CanvasEdits.ends(table, 1, table, 0) == ("many", "one"))
        XCTAssertTrue(CanvasEdits.ends(table, 0, table, 0) == ("one", "one"))
        XCTAssertTrue(CanvasEdits.ends(table, -1, table, -1) == ("one", "many"))
        table.kind = "task"
        XCTAssertNil(CanvasEdits.text(table))
        XCTAssertTrue(CanvasPlan.isEntity([CanvasRow(["id", "uuid"], key: true), CanvasRow(["name", "text"])]))
        XCTAssertFalse(CanvasPlan.isEntity([CanvasRow(["name", "text"])]))
    }

    func testAnEditKnowsWhatAPressLandsOnAndWhatADragSelects() {
        let nodes = [
            node("g", 0, 0, 400, 300, kind: "group"), node("inner", 20, 40, 200, 100, kind: "group", group: "g"),
            node("a", 40, 60, group: "inner"), node("b", 250, 200, group: "g"), node("far", 600, 0, 80, 40),
        ]
        let board = CanvasBoard(nodes: nodes)
        XCTAssertEqual(board.withInside(["g"]), ["g", "inner", "a", "b"])
        XCTAssertEqual(CanvasEdits.marquee(nodes, box(30, 50, 60, 40)), ["a"])
        XCTAssertEqual(CanvasEdits.marquee(nodes, box(10, 30, 230, 130)), ["inner", "a"])
        let own = box(100, 100, 200, 80)
        XCTAssertEqual(CanvasEdits.handle(own, at(103, 140), reach: 8), "left")
        XCTAssertNil(CanvasEdits.handle(own, at(298, 120), reach: 8))
        XCTAssertTrue(CanvasEdits.isCorner(own, at(302, 178), reach: 8))
        XCTAssertEqual(CanvasEdits.resized(own, to: at(360.2, 219.8)), box(100, 100, 260, 120))
        XCTAssertEqual(CanvasEdits.joining(board, box(60, 60, 80, 40)), "inner")
        XCTAssertEqual(CanvasEdits.joining(board, box(60, 60, 80, 40), held: ["inner"]), "g")
        XCTAssertEqual(CanvasEdits.joining(board, box(380, 280, 80, 40)), "")

        let row = [node("x", 0, 0, 100, 40), node("y", 150, 30, 60, 60), node("z", 300, 10, 80, 20)]
        XCTAssertEqual(CanvasEdits.align(row, "top"), ["y": at(150, 0), "z": at(300, 0)])
        XCTAssertEqual(CanvasEdits.align(row, "middle"), ["x": at(0, 25), "y": at(150, 15), "z": at(300, 35)])

        let other = box(100, 100, 200, 100)
        let snapped = CanvasEdits.snap(box(104, 300, 120, 60), [other], within: 6)
        XCTAssertEqual([snapped.dx, snapped.dy], [-4, 0])
        XCTAssertEqual(snapped.guides, [CanvasGuide(isUpright: true, at: 100, from: 100, to: 360)])
        // The nearest wins: the middles are 1 apart, the tops 5.
        XCTAssertEqual(CanvasEdits.snap(box(500, 105, 80, 88), [other], within: 6).dy, 1)

        XCTAssertTrue(CanvasEdits.isUnreadMermaid("%% a note\nsequenceDiagram\n  A->>B: Hi"))
        XCTAssertTrue(CanvasEdits.isUnreadMermaid("stateDiagram-v2\n  [*] --> Still"))
        XCTAssertFalse(CanvasEdits.isUnreadMermaid("flowchart TD\n  a --> b"))
        XCTAssertTrue(CanvasEdits.isHTML("\n<!DOCTYPE html><html></html>"))
        XCTAssertFalse(CanvasEdits.isHTML("Use <html> here"))
        XCTAssertEqual(CanvasEdits.title(ofHTML: "<html><HEAD><Title lang=en> Shop </title>"), "Shop")
        XCTAssertEqual(CanvasEdits.title(ofHTML: "<html><title></title>"), "Pasted page")
    }

    // MARK: With a store

    private func makeModel() throws -> (AppModel, ProjectStore, Project) {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Website")
        let suite = "Tavlane-tests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        addTeardownBlock { defaults.removePersistentDomain(forName: suite) }
        let model = AppModel(store: store, storePath: ":memory:", defaults: defaults)
        model.destination = .project(project.id)
        model.projectTab = .design
        return (model, store, project)
    }

    func testEditsAreOperationsWithUndo() throws {
        let (model, store, project) = try makeModel()
        let (pages, editor) = (model.canvases, model.canvases.editor)
        func now(_ id: String) -> CanvasNode? { pages.open?.node(id) }

        // The first thing drawn makes the first page.
        let cart = try XCTUnwrap(editor.add("shape", at: at(100.4, 100)))
        XCTAssertEqual(pages.pages(project).map(\.name), ["Page 1"])
        let pay = try XCTUnwrap(editor.add("shape", at: at(400, 100), shape: "diamond"))
        XCTAssertEqual(now(cart)?.box, box(100, 100, 164, 64))
        let arrow = try XCTUnwrap(editor.connect(CanvasEnd(node: cart, side: "right"), CanvasEnd(node: pay)))
        XCTAssertEqual(editor.selectedEdge, arrow)
        XCTAssertTrue(editor.move([cart: at(120, 180.6)]))
        XCTAssertFalse(editor.move([cart: at(120, 181)]))
        XCTAssertEqual(editor.undoName, "Move")
        XCTAssertTrue(editor.undo())
        XCTAssertEqual(now(cart)?.x, 100)
        XCTAssertTrue(editor.undo())
        XCTAssertEqual(pages.open?.edges.count, 0)
        XCTAssertTrue(editor.redo())
        XCTAssertEqual(pages.open?.edges.first?.id, arrow)
        XCTAssertTrue(editor.redo())
        XCTAssertNil(editor.redoName)

        XCTAssertTrue(editor.setText(cart, "Cart"))
        XCTAssertFalse(editor.setText(cart, "Cart "))
        editor.select([cart, pay])
        XCTAssertTrue(editor.setColor("teal"))
        XCTAssertTrue(editor.setShape("ellipse"))
        XCTAssertEqual(now(pay)?.shape, "ellipse")
        XCTAssertTrue(editor.undo())
        XCTAssertEqual(now(pay)?.shape, "diamond")

        // The next step goes past what is there; one put into the arrow takes its end.
        let next = try XCTUnwrap(editor.addNext(pay, "right"))
        let into = try XCTUnwrap(pages.open?.edges.first { $0.to == next }?.id)
        let between = try XCTUnwrap(editor.insert(into))
        XCTAssertEqual(pages.open?.edge(into)?.to, between)
        XCTAssertEqual(pages.open?.edges.first { $0.to == next }?.from, between)
        XCTAssertTrue(editor.undo())
        XCTAssertEqual(pages.open?.edge(into)?.to, next)

        // An agent's edit of another node is kept.
        let page = try XCTUnwrap(pages.openID)
        let _: Ignored = try store.canvas("update_canvas", ["canvas": page, "update_nodes": [["id": pay, "text": "Pay by card"]]])
        model.reloadTasks()
        editor.select([cart])
        XCTAssertTrue(editor.nudge(8, 0))
        XCTAssertEqual(now(pay)?.text, "Pay by card")

        // A diagram takes what is in it along, and Undo puts all of it back.
        editor.select([cart, pay])
        XCTAssertTrue(editor.group())
        let group = try XCTUnwrap(editor.only?.id)
        XCTAssertEqual(now(cart)?.group, group)
        let count = pages.open?.nodes.count
        XCTAssertTrue(editor.delete())
        XCTAssertNil(now(cart))
        XCTAssertTrue(editor.undo())
        XCTAssertEqual(pages.open?.nodes.count, count)
        XCTAssertEqual(now(cart)?.group, group)

        XCTAssertFalse(editor.isMermaid("Just a note"))
        XCTAssertTrue(editor.addMermaid("flowchart TD\n  a[Ask] --> b{Sure?}"))
        XCTAssertEqual(now("b")?.shape, "diamond")
        XCTAssertTrue(editor.undo())
        XCTAssertNil(now("b"))
        XCTAssertNil(model.errorMessage)
    }

    func testAFrameGoesToAnotherPageWholeAndBack() throws {
        let (model, _, project) = try makeModel()
        let (pages, editor) = (model.canvases, model.canvases.editor)
        let flow = try XCTUnwrap(editor.add("group", at: .zero, shape: "Flow"))
        let first = try XCTUnwrap(pages.openID)
        // A shape past the diagram's edge: the frame grows to hold it.
        let step = try XCTUnwrap(editor.add("shape", at: at(440, 40), group: flow))
        XCTAssertEqual(pages.open?.node(flow)?.box.maxX, 440 + 164 + CanvasEdits.inset)
        XCTAssertNotNil(editor.connectNew(step, "bottom", at: at(500, 180), group: flow))
        XCTAssertEqual(pages.pages(project).first?.counts, "1 item")

        let second = try XCTUnwrap(pages.create(project)?.id)
        pages.openID = first
        editor.select([flow])
        let moved = try XCTUnwrap(editor.moveTo(second))
        XCTAssertEqual(pages.open?.nodes.count, 0)
        XCTAssertTrue(editor.takeBack(moved))
        XCTAssertEqual(pages.open?.nodes.count, 3)
        XCTAssertEqual(pages.open?.edges.count, 1)

        editor.select([flow])
        XCTAssertTrue(editor.cut())
        XCTAssertFalse(editor.hasCut)
        pages.openID = second
        XCTAssertTrue(editor.pasteCut(at: at(40, 60)))
        XCTAssertEqual(editor.only?.box.origin, at(40, 60))

        // Pages have an order, and Design opens on the one it was on.
        XCTAssertTrue(pages.movePage(second, to: 0))
        XCTAssertEqual(pages.pages(project).map(\.id), [second, first])
        XCTAssertTrue(pages.archive(second))
        XCTAssertNil(pages.open)
        XCTAssertTrue(pages.enter(project))
        XCTAssertEqual(pages.openID, first)
    }

    func testCommentsAreOnWhatTheyArePinnedTo() throws {
        let (model, _, _) = try makeModel()
        let (pages, editor) = (model.canvases, model.canvases.editor)
        XCTAssertFalse(pages.addComment("No page is open"))
        let step = try XCTUnwrap(editor.add("shape", at: .zero))
        XCTAssertTrue(editor.setText(step, "Cart"))
        XCTAssertTrue(pages.addComment("Ask first", on: step))
        XCTAssertTrue(pages.addComment("Missing here", spot: at(400, -20)))
        XCTAssertTrue(pages.addComment("Too wide"))
        let (board, comments) = (try XCTUnwrap(pages.open), pages.comments)
        XCTAssertEqual(board.openComments, 3)
        XCTAssertEqual(comments.map(board.place), ["Cart", "Spot", "Page"])
        XCTAssertEqual(comments.map(board.marker), [at(164, 0), at(400, -20), nil])
        XCTAssertTrue(pages.resolve(comments[2].id))
        XCTAssertEqual(pages.open?.openComments, 2)
        XCTAssertTrue(pages.comments[2].resolved)
    }
}
