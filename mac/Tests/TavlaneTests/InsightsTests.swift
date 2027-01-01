import TavlaneCore
import XCTest
@testable import Tavlane

/// The rules of the Modules page and of Insights, with the cases of the Windows app (`LogicTests.cs`, `AnalyticsTests.cs`).
@MainActor
final class InsightsTests: XCTestCase {
    func testAPlanListsOpenWorkLateFirstThenInProgressThenBoardOrder() {
        func lane(_ id: String, _ status: TaskStatus, _ order: Int64) -> Lane {
            Lane(id: id, projectId: "p", name: id, status: status, sortOrder: order)
        }
        func task(_ id: String, _ lane: String, _ status: String, _ module: String?, _ due: Int? = nil) -> TaskItem {
            var fields: [String: Any] = ["lane_id": lane, "status": status]
            fields["module_id"] = module
            fields["due_date"] = due.map(Day.string(daysFromToday:))
            return Fixture.task(id, fields)
        }
        func module(_ id: String, _ name: String) -> Module { Module(id: id, projectId: "p", name: name, description: "", sortOrder: 0, archived: false) }
        let lanes = [lane("backlog", .backlog, 0), lane("todo", .todo, 1), lane("doing", .doing, 2), lane("review", .doing, 3), lane("done", .done, 4)]
        let tasks = [
            task("idea", "backlog", "backlog", "m"), task("next", "todo", "todo", "m", 3), task("review", "review", "doing", "m"),
            task("doing", "doing", "doing", "m"), task("late", "todo", "todo", "m", -1), task("later", "backlog", "backlog", "m", -5),
            task("done", "done", "done", "m", -9), task("over", "done", "done", "f"), task("loose", "todo", "todo", nil),
        ]
        let modules = [module("m", "Launch"), module("f", "Blog"), module("e", "Empty")]
        let plans = ModulePlan.of(modules, tasks, lanes)
        XCTAssertEqual(plans.map(\.name), ["Launch", "Blog", "Empty", "No module"])
        XCTAssertEqual(plans[0].open.map(\.id), ["later", "late", "doing", "review", "next", "idea"])
        XCTAssertEqual(plans[0].says, "1 of 7")
        XCTAssertEqual(plans[0].nextDue, Day.string(daysFromToday: -5))
        XCTAssertFalse(plans[0].isFinished)
        XCTAssertTrue(plans[1].isFinished && plans[1].fraction == 1 && plans[1].nextDue == nil)
        // A module without tasks is not a finished one, and the last group is there only while it has open work.
        XCTAssertFalse(plans[2].isFinished)
        XCTAssertFalse(ModulePlan.of(modules, tasks.filter { $0.id != "loose" }, lanes).contains { $0.module == nil })
    }

    func testPeriodsHaveWordsAndTheTableCopies() throws {
        // The words are the system language's.
        try XCTSkipUnless(Locale.current.identifier.hasPrefix("en_US"))
        // The system date order can be customized even with the US English locale.
        let week = try XCTUnwrap(Calendar.current.date(from: DateComponents(year: 2026, month: 12, day: 21)))
        XCTAssertEqual(InsightsText.short("2026-12-21", months: false), week.formatted(.dateTime.month(.abbreviated).day()))
        XCTAssertEqual(InsightsText.short("2026-12-01", months: true), "Dec")
        XCTAssertEqual(InsightsText.short("2027-01-01", months: true), "Jan 2027")
        XCTAssertTrue(InsightsText.long("2026-12-21", months: false).hasPrefix("W52"))
        let table = InsightsText.table(
            [AnalyticsPeriod(start: "2026-11-01", created: 1, done: 2), AnalyticsPeriod(start: "2026-12-01", created: 9, done: 4)], months: true)
        XCTAssertEqual(table, "Month\tCreated\tFinished\nDecember 2026\t9\t4\nNovember 2026\t1\t2")
    }

    func testAPropertyListsWhatIsOpenAndTheRestLast() {
        func slice(_ key: String, _ open: UInt32) -> AnalyticsSlice { AnalyticsSlice(key: key, name: key, open: open, done: 1) }
        XCTAssertEqual(InsightsText.openFirst([slice("a", 1), slice("b", 0), slice("c", 3), slice("", 9)]).map(\.key), ["c", "a", ""])
    }
}
