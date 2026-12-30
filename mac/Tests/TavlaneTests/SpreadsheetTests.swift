import TavlaneCore
import XCTest
@testable import Tavlane

/// The Table's rules, by the tests of the Windows app (`SpreadsheetTests.cs`).
final class SpreadsheetTests: XCTestCase {
    @MainActor private func sorted(_ tasks: [TaskItem], _ column: SheetColumn, down: Bool = false) -> [String] {
        Spreadsheet.sort(
            tasks, by: SheetSort(column: column, isDescending: down), laneIndex: { $0.laneId == "todo" ? 1 : $0.laneId == "doing" ? 2 : 0 },
            moduleName: \.moduleId, labelNames: \.notes).map(\.id)
    }

    @MainActor func testAHeaderClickGoesUpThenDownThenBackToBoardOrder() {
        let up = Spreadsheet.nextSort(nil, .due)
        XCTAssertEqual(up, SheetSort(column: .due, isDescending: false))
        let down = Spreadsheet.nextSort(up, .due)
        XCTAssertEqual(down, SheetSort(column: .due, isDescending: true))
        XCTAssertNil(Spreadsheet.nextSort(down, .due))
        XCTAssertEqual(Spreadsheet.nextSort(down, .priority), SheetSort(column: .priority, isDescending: false))
    }

    @MainActor func testEmptyValuesComeLastBothWaysAndTiesKeepBoardOrder() {
        let tasks = [
            Fixture.task("none"), Fixture.task("late", ["due_date": "2026-12-31"]), Fixture.task("early", ["due_date": "2026-01-05"]),
            Fixture.task("late-too", ["due_date": "2026-12-31"]), Fixture.task("none-too"),
        ]
        XCTAssertEqual(sorted(tasks, .due), ["early", "late", "late-too", "none", "none-too"])
        XCTAssertEqual(sorted(tasks, .due, down: true), ["late", "late-too", "early", "none", "none-too"])
    }

    @MainActor func testEveryColumnSorts() {
        let tasks = [
            Fixture.task("b", [
                "priority": "urgent", "lane_id": "doing", "module_id": "Launch", "notes": "Bug, Design", "kind": "feature", "created_at": 30,
                "completed_at": 90, "commit_id": "1111111111", "commit_date": "2026-12-01T09:00:00+05:30",
            ]),
            Fixture.task("C", [
                "priority": "low", "lane_id": "backlog", "module_id": "checkout", "kind": "bug", "created_at": 10,
                "commit_id": "2222222222", "commit_date": "2026-12-01T04:00:00+00:00",
            ]),
            Fixture.task("a", ["notes": "Bug", "created_at": 20, "completed_at": 50]),
        ]
        XCTAssertEqual(sorted(tasks, .title), ["a", "b", "C"])
        XCTAssertEqual(sorted(tasks, .status), ["C", "a", "b"])
        XCTAssertEqual(sorted(tasks, .priority), ["C", "b", "a"])
        XCTAssertEqual(sorted(tasks, .priority, down: true), ["b", "C", "a"])
        XCTAssertEqual(sorted(tasks, .type), ["C", "b", "a"])
        XCTAssertEqual(sorted(tasks, .module), ["C", "b", "a"])
        XCTAssertEqual(sorted(tasks, .labels), ["a", "b", "C"])
        XCTAssertEqual(sorted(tasks, .created), ["C", "a", "b"])
        XCTAssertEqual(sorted(tasks, .completed), ["a", "b", "C"])
        // By the moment, not the text: 09:00 at +05:30 is before 04:00 UTC.
        XCTAssertEqual(sorted(tasks, .commit), ["b", "C", "a"])
    }

    @MainActor func testTheChoicesAreKeptAsSettings() {
        XCTAssertEqual(Spreadsheet.sort(from: "due:desc"), SheetSort(column: .due, isDescending: true))
        XCTAssertNil(Spreadsheet.sort(from: "nonsense:desc"))
        XCTAssertEqual(Spreadsheet.text(SheetSort(column: .due, isDescending: true)), "due:desc")
        let hidden = Spreadsheet.hidden(from: "commit,created,title,nonsense")
        XCTAssertEqual(Spreadsheet.text(hidden: hidden), "created,commit")
        let widths = Spreadsheet.widths(from: "title:420,labels:9999,status:x,nonsense:100,due:10")
        XCTAssertEqual(Spreadsheet.text(widths: widths), "title:420,due:60,labels:600")
        XCTAssertEqual(Spreadsheet.order(from: ""), Spreadsheet.columns)
        XCTAssertEqual(Array(Spreadsheet.order(from: "due,nonsense,status,title,due").prefix(3)), [.due, .status, .priority])
        XCTAssertEqual(Spreadsheet.text(order: Spreadsheet.columns), "")
        let moved = Spreadsheet.moved(Spreadsheet.columns, .type, before: .status)
        XCTAssertEqual(Array(moved.prefix(2)), [.type, .status])
        XCTAssertEqual(Spreadsheet.order(from: Spreadsheet.text(order: moved)), moved)
        XCTAssertEqual(Spreadsheet.moved(Spreadsheet.columns, .status, before: nil).last, .status)
    }

    @MainActor func testATypedDateIsAWordAWeekdayADayOfAMonthOrADate() throws {
        // A Friday.
        try Fixture.at("2026-12-25") {
            let days = [
                "today": "2026-12-25", " Tomorrow ": "2026-12-26", "fri": "2027-01-01", "monday": "2026-12-28", "jan 3": "2027-01-03",
                "27 dec": "2026-12-27", "December 25": "2026-12-25", "2026-03-04": "2026-03-04",
            ]
            for (text, day) in days { XCTAssertEqual(try Spreadsheet.day(text), day, text) }
            XCTAssertNil(try Spreadsheet.day(""))
            XCTAssertNil(try Spreadsheet.day("none"))
            XCTAssertThrowsError(try Spreadsheet.day("soon"))
            XCTAssertThrowsError(try Spreadsheet.day("fr"))
        }
    }

    @MainActor func testAPastedTextIsReadForItsColumnOrRefusedWithAReason() throws {
        func read(_ column: SheetColumn, _ text: String) throws -> (field: String, value: Any) {
            try Spreadsheet.edit(column, text, lanes: ["Backlog", "To Do", "In Progress"], labels: ["Bug", "Design"], modules: ["Launch"])
        }
        XCTAssertEqual(try read(.title, " Fix it ").value as? String, "Fix it")
        XCTAssertEqual(try read(.status, "in progress").value as? String, "In Progress")
        XCTAssertEqual(try read(.priority, "Urgent").value as? String, "urgent")
        XCTAssertEqual(try read(.priority, "").value as? String, "none")
        XCTAssertEqual(try read(.labels, "design, BUG, design").value as? [String], ["Design", "Bug"])
        XCTAssertEqual(try read(.module, "").value as? String, "")
        XCTAssertEqual(try read(.start, "").field, "start")
        for (column, text) in [
            (SheetColumn.title, "  "), (.status, "Shipping"), (.priority, "soon"), (.type, ""), (.labels, "Bug, Perf"), (.due, "soon"),
            (.created, "2026-03-04"),
        ] {
            XCTAssertThrowsError(try read(column, text), "\(column) \(text)")
        }
        let block = Spreadsheet.block("a\tb\r\nc\td\r\n")
        XCTAssertEqual(block, [["a", "b"], ["c", "d"]])
        XCTAssertEqual(Spreadsheet.shortCommit("1c8d998abcdef0123456789"), "1c8d998")
    }
}
