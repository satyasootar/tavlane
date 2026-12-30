import TavlaneCore
import XCTest
@testable import Tavlane

/// The rules of the New task window: the same cases as the Windows app's `NewTaskTests.cs`.
@MainActor
final class NewTaskTests: XCTestCase {
    private let modules = [("m1", "Blog"), ("m2", "Design System"), ("m3", "Design")].map {
        Module(id: $0.0, projectId: "p", name: $0.1, description: "", sortOrder: 0, archived: false)
    }
    private let labels = [("l1", "Bug"), ("l2", "Needs review"), ("l3", "Blog posts")].map {
        TaskLabel(id: $0.0, projectId: "p", name: $0.1, color: "blue", sortOrder: 0)
    }

    func testReadsTheFactsInATitle() {
        let cases: [(String, String, Priority?, String?, String?, String)] = [
            ("", "", nil, nil, nil, ""),
            ("   ", "   ", nil, nil, nil, ""),
            ("Write the post", "Write the post", nil, nil, nil, ""),
            ("Write the post !high", "Write the post", .high, nil, nil, ""),
            ("!urgent Fix the login", "Fix the login", .urgent, nil, nil, ""),
            ("Fix !LOW the login", "Fix the login", .low, nil, nil, ""),
            ("Tidy up !medium", "Tidy up", .medium, nil, nil, ""),
            ("Buy !important book", "Buy !important book", nil, nil, nil, ""),
            ("Wow!high five", "Wow!high five", nil, nil, nil, ""),
            ("Mind the ! sign", "Mind the ! sign", nil, nil, nil, ""),
            ("Ship it !high !low", "Ship it !low", .high, nil, nil, ""),
            ("Fix bug #42", "Fix bug #42", nil, nil, nil, ""),
            ("Write a post #blog", "Write a post", nil, nil, "m1", ""),
            ("New buttons #Design System", "New buttons", nil, nil, "m2", ""),
            ("New buttons #Design tokens", "New buttons tokens", nil, nil, "m3", ""),
            ("Move it #Blogs", "Move it #Blogs", nil, nil, nil, ""),
            ("Move it #Blog posts", "Move it", nil, nil, nil, "l3"),
            ("Crash on start #Bug #Needs review", "Crash on start", nil, nil, nil, "l1,l2"),
            ("Move it #Blog #Design", "Move it #Design", nil, nil, "m1", ""),
            ("Send the invoice tomorrow", "Send the invoice", nil, "2026-12-26", nil, ""),
            ("Send the invoice today", "Send the invoice", nil, "2026-12-25", nil, ""),
            ("Send the invoice Monday", "Send the invoice", nil, "2026-12-28", nil, ""),
            ("Send the invoice fri", "Send the invoice", nil, "2027-01-01", nil, ""),
            ("Send the invoice jan 3", "Send the invoice", nil, "2027-01-03", nil, ""),
            ("Send the invoice feb 30", "Send the invoice feb 30", nil, nil, nil, ""),
            ("Go to step 3", "Go to step 3", nil, nil, nil, ""),
            ("Lie in the sun", "Lie in the sun", nil, nil, nil, ""),
            ("Plan tomorrow meeting notes", "Plan tomorrow meeting notes", nil, nil, nil, ""),
            ("Plan tomorrow !high meeting notes", "Plan meeting notes", .high, "2026-12-26", nil, ""),
            ("Write the post !high tomorrow #Blog", "Write the post", .high, "2026-12-26", "m1", ""),
            ("Tomorrow", "Tomorrow", nil, nil, nil, ""),
            ("!high #Blog", "!high #Blog", nil, nil, nil, ""),
        ]
        Fixture.at("2026-12-25") {
            for (typed, title, priority, due, module, named) in cases {
                let read = TitleFacts.read(typed, modules: modules, labels: labels)
                XCTAssertEqual(read.title, title, typed)
                XCTAssertEqual(read.priority, priority, typed)
                XCTAssertEqual(read.due, due, typed)
                XCTAssertEqual(read.module?.id, module, typed)
                XCTAssertEqual(read.labels.map(\.id).joined(separator: ","), named, typed)
                XCTAssertEqual(!read.words.isEmpty, title != typed, typed)
            }
        }
    }

    func testSaysWhatItRead() {
        Fixture.at("2026-12-25") {
            let title = "Write it !high tomorrow #Blog"
            let read = TitleFacts.read(title, modules: modules, labels: labels)
            XCTAssertEqual(read.says(byHand: []), "Read from the title: High, due tomorrow, in Blog.")
            XCTAssertEqual(read.says(byHand: [.priority, .module]), "Read from the title: due tomorrow.")
            XCTAssertEqual(read.words.map { String(title[$0]) }, ["!high", "tomorrow", "#Blog"])
        }
        XCTAssertEqual(TitleFacts.lines("- One\r\n* [ ] Two\r\n\r\n3. Three\n  Four 4.\n"), ["One", "Two", "Three", "Four 4."])
    }

    func testTheCommandPrintsTheSameText() {
        XCTAssertEqual(HandOffText.command(HandOffRequest(id: "WEB-7"), except: [], full: false), "tavlane handoff WEB-7")
        XCTAssertEqual(
            HandOffText.command(HandOffRequest(id: "WEB", module: "Launch"), except: ["repo", "brief"], full: true),
            "tavlane handoff WEB --module \"Launch\" --except brief,repo --full")
    }
}
