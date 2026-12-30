import TavlaneCore
import XCTest
@testable import Tavlane

/// What Home and the Overview say and choose, the same cases as in the Windows app (`ModelTests.cs`, `OverviewTests.cs`).
@MainActor
final class HomeTests: XCTestCase {
    func testHomeSaysItInWords() {
        func says(_ due: Int, _ late: Int) -> String {
            let reasons = Array(repeating: HomeData.Reason.due, count: due) + Array(repeating: .late, count: late) + [.review]
            return HomeText.sentence(reasons).components(separatedBy: ". ").last ?? ""
        }
        XCTAssertEqual(says(0, 0), "Nothing is due today.")
        XCTAssertEqual(says(1, 1), "1 task is due today and 1 is late.")
        XCTAssertEqual(says(3, 2), "3 tasks are due today and 2 are late.")
        XCTAssertEqual(says(2, 0), "2 tasks are due today.")
        XCTAssertEqual(says(0, 1), "1 task is late.")

        XCTAssertEqual(HomeText.due(nil), "No date")
        XCTAssertEqual(HomeText.due(Day.string(daysFromToday: -1)), "1 day late")
        XCTAssertEqual(HomeText.due(Day.string(daysFromToday: -4)), "4 days late")
        XCTAssertEqual(HomeText.due(Day.today), "Today")
        XCTAssertEqual(HomeText.due(Day.string(daysFromToday: 1)), "Tomorrow")
        XCTAssertEqual(HomeText.due(Day.string(daysFromToday: 7)), Day.label(for: Day.string(daysFromToday: 7)))

        Fixture.at("2026-06-15") {
            let now = Int64(Day.now().timeIntervalSince1970 * 1000)
            XCTAssertEqual([now, now - 12 * 60_000, now - 3 * 3_600_000, now - 86_400_000].map(HomeText.when), ["now", "12m", "3h", "Yesterday"])
        }

        XCTAssertEqual(HomeText.fact(open: 0, done: 0, late: 0, nextDue: nil), "No tasks yet")
        XCTAssertEqual(HomeText.fact(open: 1, done: 0, late: 0, nextDue: nil), "No dates")
        XCTAssertEqual(HomeText.fact(open: 1, done: 0, late: 0, nextDue: Day.string(daysFromToday: 1)), "Due tomorrow")
        XCTAssertEqual(HomeText.fact(open: 3, done: 0, late: 2, nextDue: Day.string(daysFromToday: -1)), "2 late")
        XCTAssertTrue(HomeText.steps("Plan\n- [x] One\n- [ ] Two\n  * [ ] Three\n- not one\nText - [ ] nor this") == (1, 3))
        XCTAssertTrue(HomeText.steps("") == (0, 0))
        XCTAssertEqual(["- [ ] One\n- [ ] Two", "- [x] One\n- [ ] Two", "- [x] One", "Open it"].map(HomeText.toTest),
                       ["2 steps to test", "1 step to test", "All steps checked", ""])
    }

    func testTheFirstParagraphIsTheSummary() {
        for (notes, summary, brief) in [
            ("", "", ""), ("A quiet site.", "A quiet site.", ""),
            ("A **quiet** site,\nwith [notes](https://a.b).\n\n## How\n- Astro", "A quiet site, with notes.", "## How\n- Astro"),
            // A list or a heading right under the paragraph ends it.
            ("Rules:\n- one", "Rules:", "- one"),
            // Notes that begin with a heading, a list, or code are all brief.
            ("# Site\n\nText", "", "# Site\n\nText"), ("- one\n- two", "", "- one\n- two"), ("```\ncode\n```", "", "```\ncode\n```"),
        ] {
            let split = ProjectOverview.split(notes)
            XCTAssertEqual([split.summary, split.brief], [summary, brief], notes)
        }
        let long = Array(repeating: "word", count: 10_000).joined(separator: " ")
        XCTAssertEqual(ProjectOverview.split(long).brief, long)

        for (lead, brief, notes) in [
            ("A quiet site.", "Astro.", "A quiet site.\n\nAstro."), ("Rules:\n", "- one", "Rules:\n\n- one"),
            ("", "# Site", "# Site"), ("A quiet site.\n\n", " ", "A quiet site."),
        ] {
            XCTAssertEqual(ProjectOverview.join(lead, brief), notes)
        }
        XCTAssertEqual(ProjectOverview.with(lead: "Two.", in: "One.\n\n# How"), "Two.\n\n# How")
        XCTAssertEqual(ProjectOverview.with(lead: "", in: "One.\n\n# How"), "# How")
        XCTAssertNil(ProjectOverview.with(lead: "# Two", in: "One.\n\n# How"))
    }

    func testNextIsLateThenTodayThenTheTopOfToDo() {
        func task(_ id: String, _ status: String, _ due: Int? = nil, _ priority: String = "none", _ order: Int = 0) -> TaskItem {
            var fields: [String: Any] = ["status": status, "priority": priority, "sort_order": order]
            fields["due_date"] = due.map(Day.string(daysFromToday:))
            return Fixture.task(id, fields)
        }
        let tasks = [
            task("done", "done", -9), task("backlog", "backlog", nil, "urgent"), task("doing", "doing"), task("second", "todo", nil, "low", 1),
            task("first", "todo", nil, "high", 2), task("dated", "todo", 5, "high", 3), task("today", "doing", 0), task("late", "backlog", -2),
            task("later", "todo", -1, "urgent"),
        ]
        XCTAssertEqual(ProjectOverview.next(tasks).map(\.id), ["late", "later", "today"])
        XCTAssertEqual(ProjectOverview.next(tasks, count: 9).map(\.id), ["late", "later", "today", "dated", "first", "second"])
    }

    func testAPathUnderTheHomeFolderIsShort() {
        XCTAssertEqual(ProjectOverview.shortPath("/Users/me/code/website/", home: "/Users/me"), "~/code/website")
        XCTAssertEqual(ProjectOverview.shortPath("/Users/me2/code", home: "/Users/me"), "/Users/me2/code")
        XCTAssertTrue(ProjectOverview.briefRequest("Site", "WEB", "/work").contains("tavlane project-edit WEB --notes"))
    }
}
