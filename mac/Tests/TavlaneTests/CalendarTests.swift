import TavlaneCore
import XCTest
@testable import Tavlane

/// The Calendar's rules, by the tests of the Windows app (`CalendarTests.cs`). Weekdays: 1 is Sunday.
final class CalendarTests: XCTestCase {
    @MainActor private func task(_ id: String, _ start: String?, _ due: String?, status: String = "todo") -> TaskItem {
        var fields: [String: Any] = ["status": status]
        fields["start_date"] = start
        fields["due_date"] = due
        return Fixture.task(id, fields)
    }

    @MainActor private func day(_ text: String) -> Date { Day.date(from: text) ?? .distantPast }

    @MainActor private func plan(_ tasks: [TaskItem], _ anchor: String, _ layout: CalendarLayout = .month, first: Int = 2) -> CalendarPlan {
        CalendarPlanner.plan(tasks, anchor: day(anchor), layout: layout, firstDay: first)
    }

    @MainActor func testAMonthIsWholeWeeksFromTheFirstWeekday() {
        for (anchor, first, from, to, weeks) in [
            ("2026-12-23", 2, "2026-11-30", "2027-01-03", 5), ("2026-11-10", 2, "2026-10-26", "2026-12-06", 6),
            ("2026-02-14", 1, "2026-02-01", "2026-02-28", 4), ("2027-02-10", 2, "2027-02-01", "2027-02-28", 4),
        ] {
            let plan = plan([], anchor, first: first)
            XCTAssertEqual([Day.string(from: plan.from), Day.string(from: plan.to)], [from, to])
            XCTAssertEqual(plan.weeks.count, weeks)
            XCTAssertTrue(plan.weeks.allSatisfy { $0.days.count == 7 })
        }
        let week = plan([], "2026-12-23", .week)
        XCTAssertEqual(week.weeks.flatMap(\.days).map(Day.string(from:)), (21...27).map { "2026-12-\($0)" })
    }

    @MainActor func testTasksSitOnTheirDueDateAndSpanFromTheirStart() {
        let plan = plan([
            task("due", nil, "2026-12-31"), task("span", "2026-12-24", "2026-12-29"), task("none", nil, nil),
            task("start-only", "2026-12-10", nil), task("finished", nil, nil, status: "done"), task("backwards", "2026-12-20", "2026-12-15"),
            task("other-month", nil, "2026-10-01"),
        ], "2026-12-01")
        XCTAssertEqual(plan.unscheduled.map(\.id), ["none", "start-only"])
        let bars = plan.weeks.enumerated().flatMap { index, week in
            week.bars.map { "\($0.id) \(index) \($0.column) \($0.span) \($0.startsBefore) \($0.endsAfter)" }
        }
        XCTAssertEqual(bars, [
            "backwards 2 1 1 false false", "span 3 3 4 false true", "span 4 0 2 true false", "due 4 3 1 false false",
        ])
    }

    @MainActor func testEachRowCountsItsWeekByTheIsoRule() {
        func numbers(_ day: String, _ first: Int) -> [Int] { plan([], day, first: first).weeks.map(\.number) }
        for first in [2, 1, 7] { XCTAssertEqual(numbers("2026-12-23", first), [49, 50, 51, 52, 53]) }
        XCTAssertEqual(numbers("2027-01-10", 2), [53, 1, 2, 3, 4])
        XCTAssertEqual(numbers("2025-12-10", 2), [49, 50, 51, 52, 1])
    }

    @MainActor func testBarsComeFirstAndADaysOwnTasksAreUnderThem() {
        let week = plan([
            task("single", nil, "2026-12-24"), task("early", "2026-12-21", "2026-12-22"), task("over", "2026-12-22", "2026-12-25"),
            task("alone", nil, "2026-12-27"),
        ], "2026-12-23", .week).weeks[0]
        XCTAssertEqual(week.barLines, 2)
        XCTAssertEqual(week.bars.map { "\($0.id) \($0.line) \($0.isRanged)" }, ["early 0 true", "over 1 true", "single 2 false", "alone 2 false"])
        XCTAssertEqual(week.on(3).map(\.id), ["over", "single"])
        XCTAssertEqual(week.singles(3).map(\.id), ["single"])
        XCTAssertTrue(week.singles(1).isEmpty)
        XCTAssertEqual([week.barLines(on: 3), week.barLines(on: 6)], [2, 0])
        let full = plan((1...6).map { task("t\($0)", nil, "2026-12-23") } + [task("long", "2026-12-21", "2026-12-25")], "2026-12-23", .week)
        XCTAssertEqual(full.weeks[0].lines, 7)
        XCTAssertEqual(full.weeks[0].on(2).map(\.id), ["long", "t1", "t2", "t3", "t4", "t5", "t6"])
    }

    @MainActor func testWhatADragDoesToTheDates() {
        let bar = task("a", "2026-12-20", "2026-12-26")
        XCTAssertTrue(CalendarPlanner.resize(bar, start: true, to: day("2026-12-22")) == ("2026-12-22", "2026-12-26"))
        XCTAssertTrue(CalendarPlanner.resize(bar, start: false, to: day("2026-12-30")) == ("2026-12-20", "2026-12-30"))
        XCTAssertTrue(CalendarPlanner.resize(bar, start: true, to: day("2026-12-28")) == ("2026-12-28", "2026-12-28"))
        XCTAssertTrue(CalendarPlanner.resize(bar, start: false, to: day("2026-12-18")) == ("2026-12-18", "2026-12-18"))
        XCTAssertTrue(CalendarPlanner.drop(bar, grabbed: day("2026-12-22"), on: day("2026-12-25")) == ("2026-12-23", "2026-12-29"))
        XCTAssertTrue(CalendarPlanner.drop(bar, grabbed: nil, on: day("2027-01-03")) == ("2026-12-28", "2027-01-03"))
        XCTAssertTrue(CalendarPlanner.drop(task("d", nil, nil), grabbed: nil, on: day("2026-12-25")) == (nil, "2026-12-25"))
        XCTAssertTrue(CalendarPlanner.drop(task("e", "2026-12-10", nil), grabbed: nil, on: day("2026-12-25")) == ("2026-12-10", "2026-12-25"))
        XCTAssertTrue(CalendarPlanner.drop(task("f", "2026-12-28", nil), grabbed: nil, on: day("2026-12-25")) == ("2026-12-25", "2026-12-25"))
    }

    @MainActor func testStepsAndTitles() {
        let english = Locale(identifier: "en_US")
        XCTAssertEqual(Day.string(from: CalendarPlanner.step(day("2026-12-31"), .month, by: 1)), "2027-01-01")
        XCTAssertEqual(Day.string(from: CalendarPlanner.step(day("2026-03-31"), .month, by: -1)), "2026-02-01")
        XCTAssertEqual(Day.string(from: CalendarPlanner.step(day("2026-12-23"), .week, by: 1)), "2026-12-30")
        XCTAssertEqual(CalendarPlanner.title(day("2026-12-23"), .month, firstDay: 2, locale: english), "December 2026")
        XCTAssertEqual(CalendarPlanner.title(day("2026-12-30"), .week, firstDay: 2, locale: english), "Dec 28, 2026 - Jan 3, 2027")
        XCTAssertEqual(CalendarPlanner.dayLabel(day("2026-12-01"), locale: english), "Dec 1")
        XCTAssertEqual(CalendarPlanner.dayLabel(day("2026-12-23"), locale: english), "23")
        XCTAssertEqual(CalendarPlanner.firstDay("sunday"), 1)
        XCTAssertEqual(Day.string(from: CalendarPlanner.weekStart(day("2026-12-23"), first: 1)), "2026-12-20")
    }
}
