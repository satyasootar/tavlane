import TavlaneCore
import XCTest
@testable import Tavlane

/// The Gantt plan and the module progress ring, on work items the real store made. The Windows
/// tests (`GanttTests`, `ModuleProgressTests` in `LogicTests.cs`) check the same rules.
final class GanttTests: XCTestCase {
    @MainActor func testBarsRunFromStartToDueByModuleAndUndatedItemsStayOut() async throws {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Timeline")
        let lanes = try store.lanes(projectId: project.id)
        let lane = try XCTUnwrap(lanes.first { $0.status == .todo })
        let launch = try store.createModule(projectId: project.id, name: "Launch", description: "")
        let blog = try store.createModule(projectId: project.id, name: "Blog", description: "")
        func add(_ title: String, start: String?, due: String?, module: Module? = nil) throws {
            var task = try store.createTask(laneId: lane.id, title: title, atTop: false)
            task.startDate = start
            task.dueDate = due
            task.moduleId = module?.id
            _ = try store.updateTask(task: task)
        }
        try add("bar", start: "2026-12-07", due: "2026-12-11", module: launch)
        try add("due only", start: nil, due: "2026-12-15", module: launch)
        try add("start only", start: "2026-12-09", due: nil)
        try add("none", start: nil, due: nil, module: blog)

        let tasks = try store.tasks(projectId: project.id)
        let today = try XCTUnwrap(Day.date(from: "2026-12-10"))
        let chart = Gantt.plan(tasks, modules: [launch, blog], today: today)

        XCTAssertEqual(chart.unscheduled.map(\.title), ["none"])
        // Blog has no dated item, so no group; the item without a module comes last.
        XCTAssertEqual(chart.groups.map { $0.module?.name }, ["Launch", nil])
        let bars = chart.groups.flatMap(\.bars)
        func span(_ title: String) throws -> String {
            let bar = try XCTUnwrap(bars.first { $0.task.title == title })
            return "\(Day.string(from: bar.start))..\(Day.string(from: bar.end))"
        }
        XCTAssertEqual(try span("bar"), "2026-12-07..2026-12-11")
        XCTAssertEqual(try span("due only"), "2026-12-15..2026-12-15")
        XCTAssertEqual(try span("start only"), "2026-12-09..2026-12-09")

        // Four weeks before today, back to a Monday. Three weeks after the last.
        XCTAssertEqual(Day.string(from: chart.from), "2026-11-09")
        XCTAssertEqual(Day.string(from: chart.to), "2027-01-05")
        let firstBarDay = try XCTUnwrap(Day.date(from: "2026-12-07"))
        XCTAssertEqual(chart.offset(firstBarDay), 28)
        XCTAssertEqual(chart.days, 58)
    }

    @MainActor func testWeeksAreIsoWeeksAndADurationCountsBothEnds() throws {
        for (day, week) in ["2026-12-28": 53, "2027-01-03": 53, "2027-01-04": 1, "2024-12-30": 1, "2021-01-03": 53, "2026-12-21": 52] {
            XCTAssertEqual(Gantt.week(try XCTUnwrap(Day.date(from: day))), week, day)
        }
        XCTAssertEqual(Gantt.duration(Fixture.task("a", ["start_date": "2026-12-10", "due_date": "2026-12-10"])), "1 day")
        XCTAssertEqual(Gantt.duration(Fixture.task("a", ["start_date": "2026-12-30", "due_date": "2028-01-01"])), "368 days")
        XCTAssertEqual(Gantt.duration(Fixture.task("a", ["due_date": "2026-12-16"])), "")
        XCTAssertEqual(Gantt.daysToDraw(40, left: 880, room: 2000, dayWidth: 44), 66)
    }

    @MainActor func testADraggedBarMovesByWholeDaysAcrossAMonthEnd() throws {
        func bar(_ start: String?, _ due: String?) throws -> GanttBar {
            var fields: [String: Any] = [:]
            fields["start_date"] = start
            fields["due_date"] = due
            let first = try XCTUnwrap(Day.date(from: start ?? due)), last = try XCTUnwrap(Day.date(from: due ?? start))
            return GanttBar(task: Fixture.task("a", fields), start: first, end: last)
        }
        // Over the end of March, where the clocks change.
        let march = try bar("2027-03-26", "2027-03-30")
        XCTAssertTrue(Gantt.moved(march, .whole, by: 3) == ("2027-03-29", "2027-04-02"))
        XCTAssertTrue(Gantt.moved(march, .due, by: 2) == ("2027-03-26", "2027-04-01"))
        XCTAssertTrue(Gantt.moved(march, .start, by: 6) == ("2027-04-01", "2027-04-01"))
        XCTAssertTrue(Gantt.moved(try bar("2027-03-26", nil), .whole, by: 1) == ("2027-03-27", ""))
        XCTAssertTrue(Gantt.moved(try bar(nil, "2027-03-26"), .whole, by: -1) == (nil, "2027-03-25"))
    }

    @MainActor func testProgressRingCountsDoneThenInProgressAndLeavesTheRestNotStarted() async throws {
        let store = try ProjectStore.open(path: ":memory:")
        let project = try store.createProject(name: "Ring")
        let lanes = try store.lanes(projectId: project.id)
        let todo = try XCTUnwrap(lanes.first { $0.status == .todo })
        let doing = try XCTUnwrap(lanes.first { $0.status == .doing })
        let done = try XCTUnwrap(lanes.first { $0.status == .done })
        for (lane, count) in [(todo, 3), (doing, 2), (done, 4)] {
            for index in 0..<count {
                _ = try store.createTask(laneId: lane.id, title: "\(lane.name) \(index)", atTop: false)
            }
        }
        let tasks = try store.tasks(projectId: project.id)

        let progress = ModuleProgress(tasks, lanes: lanes)
        XCTAssertEqual(progress.total, 9)
        XCTAssertEqual(progress.summary, "4 Done · 2 \(doing.name) · 3 not started")
        // A lane list that is behind the tasks still counts the ones in progress.
        XCTAssertEqual(ModuleProgress(tasks, lanes: []).summary, "4 Done · 2 In Progress · 3 not started")
        XCTAssertEqual(ModuleProgress.empty.summary, "No work items")
    }
}
