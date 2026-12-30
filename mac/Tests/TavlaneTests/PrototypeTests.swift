import TavlaneCore
import XCTest
@testable import Tavlane

/// The rules of the prototype viewer, the same cases as the Windows and Linux apps have.
@MainActor
final class PrototypeTests: XCTestCase {
    func testAPageHasOnlyItsOwnAddress() throws {
        let site = try XCTUnwrap(PrototypeSite.start("AB-12"))
        XCTAssertEqual(site, "tavlane-prototype://ab-12/index.html")
        for bad in ["", "-a", "a-", "a/b", "a.b", "é", String(repeating: "a", count: 61)] { XCTAssertNil(PrototypeSite.start(bad), bad) }
        XCTAssertTrue(PrototypeSite.mayGo("tavlane-prototype://ab-12/two.html?x#y", site))
        XCTAssertTrue(PrototypeSite.mayGo("about:blank", site, isFrame: true))
        for other in [
            "https://example.com/", "tavlane-prototype://ab-123/index.html", "tavlane-prototype://ab-12.example/", "file:///etc/passwd",
            "data:text/html,x", "javascript:1", "mailto:a@b.example", "about:config",
        ] {
            XCTAssertFalse(PrototypeSite.mayGo(other, site, isFrame: true), other)
        }
        XCTAssertFalse(PrototypeSite.mayGo("about:blank", site))
        let policy = PrototypeSite.policy(site)
        XCTAssertTrue(policy.hasPrefix("default-src tavlane-prototype://ab-12 data: blob:"))
        XCTAssertFalse(policy.contains("http") || policy.contains("*") || policy.contains("index.html"))
        XCTAssertNotNil(try? JSONSerialization.jsonObject(with: Data(PrototypeSite.rules.utf8)))
    }

    func testOnlyFilesOfItsFolderAreServed() throws {
        let around = FileManager.default.temporaryDirectory.appending(path: "tavlane-serve-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: around) }
        let folder = around.appending(path: "run")
        try FileManager.default.createDirectory(at: folder.appending(path: "css"), withIntermediateDirectories: true)
        for path in ["run/index.html", "run/css/a b.css", "secret"] { try Data("x".utf8).write(to: around.appending(path: path)) }
        try FileManager.default.createSymbolicLink(at: folder.appending(path: "way.html"), withDestinationURL: around.appending(path: "secret"))
        let site = try XCTUnwrap(PrototypeSite.start("a"))
        func has(_ path: String) -> Bool { PrototypeSite.file("tavlane-prototype://a/" + path, site, in: folder) != nil }
        for good in ["", "index.html?v=1#top", "css/a%20b.css"] { XCTAssertTrue(has(good), good) }
        for bad in ["../secret", "%2e%2e/secret", "..%2Fsecret", "/etc/passwd", "css", "none.html", "way.html"] { XCTAssertFalse(has(bad), bad) }
        XCTAssertNil(PrototypeSite.file("tavlane-prototype://b/index.html", site, in: folder))
    }

    func testWhatAPageSaysIsAStrangersText() {
        XCTAssertEqual(PrototypeSaid(#"{"kind":"escape"}"#), .escape)
        XCTAssertEqual(PrototypeSaid(#"{"kind":"error","message":" a\nb "}"#), .error("a b"))
        XCTAssertEqual(PrototypeSaid(#"{"kind":"hover","number":3}"#), .hover(3))
        XCTAssertEqual(PrototypeSaid(#"{"kind":"gone","numbers":[1,-2,"x",4]}"#), .gone([1, 4]))
        XCTAssertEqual(
            PrototypeSaid(##"{"kind":"picked","selector":"#a","text":"Save","place":{"x":1.6,"y":2,"width":3,"height":4,"dx":5,"more":"x"}}"##),
            .picked(PrototypePick(selector: "#a", text: "Save", place: #"{"x":2,"y":2,"width":3,"height":4,"dx":5}"#)))
        for bad in ["", "[]", "3", #"{"kind":"run"}"#, #"{"kind":"error"}"#, #"{"kind":"picked","text":"x"}"#] { XCTAssertNil(PrototypeSaid(bad), bad) }
        XCTAssertNil(PrototypeSaid(#"{"kind":"error","message":""# + String(repeating: "x", count: 20_000) + #""}"#))
        XCTAssertEqual(PrototypeSaid(#"{"kind":"error","message":""# + String(repeating: "é", count: 600) + #""}"#), .error(String(repeating: "é", count: 500)))
    }

    func testKnobsAreReadAndBadOnesLeftOut() {
        let knobs = Knob.read(##"""
        [{"name":"Spacing","kind":"number","var":"--space","min":4,"max":32,"step":2,"unit":"px","value":12},
         {"name":"spacing","kind":"number","var":"--b"},
         {"name":"Accent","kind":"color","var":"--accent","options":["#f00","red;}","#00FF00"],"value":"#F00"},
         {"name":"Shadow","kind":"switch","var":"--shadow","on":"0 2px 8px #0003","off":"none"},
         {"name":"Look","kind":"choice","var":"--look","options":["calm","loud"]},
         {"name":"None","kind":"choice","var":"--none"},
         {"name":"Turned","kind":"number","var":"--t","min":5,"max":1},
         {"name":"Bad","kind":"number","var":"color"},
         {"name":"Odd","kind":"script","var":"--x"}, 3]
        """##)
        XCTAssertEqual(knobs.map(\.name), ["Spacing", "Accent", "Shadow", "Look"])
        XCTAssertEqual(knobs[1].options, ["#f00", "#00FF00"])
        XCTAssertEqual(knobs[1].colors("#0000ff"), ["#ff0000", "#00ff00", "#0000ff"])
        XCTAssertEqual(Knob.read("{}") + Knob.read("no"), [])
        XCTAssertEqual(Knob.variables(knobs, [:]), ["--space": "12px", "--accent": "#f00", "--shadow": "none", "--look": "calm"])
        let moved = Knob.variables(knobs, ["Spacing": .number(14.9), "Accent": .string("url(x)"), "Shadow": .bool(true), "Look": .string("LOUD")])
        XCTAssertEqual(moved, ["--space": "14px", "--accent": "#f00", "--shadow": "0 2px 8px #0003", "--look": "calm"])
        XCTAssertEqual(knobs[0].value(["Spacing": .number(900)]), .number(32))
        XCTAssertEqual(knobs[0].says(.number(20)), "20 px")
        let small = Knob.read(#"[{"name":"A","kind":"number","var":"--a","min":0,"max":1,"step":0.1,"unit":"rem"}]"#)[0]
        XCTAssertEqual(small.css(.number(0.30000000000000004)), "0.3rem")
    }

    func testAPageIsLaidOutAtItsRealWidth() {
        XCTAssertEqual(PrototypeFit(.desktop, room: 1500).scale, 1)
        XCTAssertEqual(PrototypeFit(.desktop, room: 845).says, "1280 px at 66%")
        XCTAssertEqual(PrototypeFit(.tablet, room: 900).says, "768 px")
        XCTAssertEqual(PrototypeFit(.phone, room: 300).says, "375 px at 80%")
    }

    func testAnswersOfTheStoreAreRead() throws {
        let folder = FileManager.default.temporaryDirectory.appending(path: "tavlane-prototype-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let store = try ProjectStore.open(path: folder.appending(path: "Tavlane.sqlite").path(percentEncoded: false))
        let project = try store.createProject(name: "Website")
        let made: Prototype = try store.call("create_prototype", [
            "project_id": project.id, "name": "Checkout", "files": [["path": "index.html", "text": "<p>one</p>"]],
        ])
        XCTAssertEqual([made.number, made.version, made.openComments], [1, 1, 0])
        try store.run("set_prototype_tweaks", ["id": made.id, "values": ["Line height": 12]])
        try store.run("set_prototype_errors", ["id": made.id, "version": 1, "variant": "A", "messages": ["nope"]])
        let comment: PrototypeComment = try store.call("add_prototype_comment", ["id": made.id, "text": "Greener", "selector": "#go"])
        XCTAssertTrue(comment.isOpen)
        let all: [Prototype] = try store.call("prototypes", ["project_id": project.id])
        XCTAssertEqual(all.first?.values, ["Line height": .number(12)])
        XCTAssertEqual(all.first?.problems, ["nope"])
        let versions: [PrototypeVersion] = try store.call("prototype_versions", ["id": made.id])
        XCTAssertEqual(versions.first?.files.map(\.path), ["index.html"])
    }
}
