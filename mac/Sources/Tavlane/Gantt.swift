import Foundation
import TavlaneCore

/// One work item on the timeline, from its first to its last day, both included.
struct GanttBar: Identifiable {
    let task: TaskItem
    let start: Date
    let end: Date

    var id: String { task.id }
}

/// A module's dated tasks, the first to start on top; `module` is nil for the ones without one. `done` of
/// `total` counts all of its tasks, also the ones without a date.
struct GanttGroup: Identifiable {
    let module: Module?
    let bars: [GanttBar]
    let done: Int
    let total: Int

    var id: String { module?.id ?? "" }
}

/// What the Gantt layout draws: the days it spans, the bars by module, and the items without a date.
struct GanttChart {
    let from: Date
    let to: Date
    let groups: [GanttGroup]
    let unscheduled: [TaskItem]

    var days: Int { Gantt.days(from: from, to: to) + 1 }

    /// The day's column, counted from `from`.
    func offset(_ day: Date) -> Int { Gantt.days(from: from, to: day) }
}

/// The plan behind the Gantt layout. The Windows app has the same rules in C# (`Gantt.cs`); change
/// both together.
enum Gantt {
    /// The calendar `Day` reads `YYYY-MM-DD` with, so a day here is a day there.
    static let calendar = Calendar(identifier: .gregorian)

    /// Whole days from one day to another; negative when `to` is the earlier one.
    static func days(from: Date, to: Date) -> Int {
        calendar.dateComponents([.day], from: calendar.startOfDay(for: from), to: calendar.startOfDay(for: to)).day ?? 0
    }

    static func day(_ date: Date, plus days: Int) -> Date {
        calendar.date(byAdding: .day, value: days, to: date) ?? date
    }

    /// The ISO week a day is in: weeks start on Monday and week 1 holds the year's first Thursday.
    static func week(_ day: Date) -> Int { iso.component(.weekOfYear, from: day) }

    private static let iso = Calendar(identifier: .iso8601)

    /// The days from the start date to the due date, counting both. Empty unless the task has both in order.
    static func duration(_ task: TaskItem) -> String {
        guard let start = Day.date(from: task.startDate), let due = Day.date(from: task.dueDate), due >= start else { return "" }
        let days = days(from: start, to: due) + 1
        return days == 1 ? "1 day" : "\(days) days"
    }

    /// The dates after a bar, or one of its ends, is dragged by whole days. A task with only a start date
    /// keeps having only that one.
    static func moved(_ bar: GanttBar, _ part: CalendarDrag.Part, by days: Int) -> CalendarPlanner.Dates {
        guard let due = Day.date(from: bar.task.dueDate) else {
            let to = Day.string(from: day(bar.start, plus: days))
            return part == .due ? (bar.task.startDate, max(to, bar.task.startDate ?? to)) : (to, "")
        }
        guard days != 0 else { return (bar.task.startDate, bar.task.dueDate ?? "") }
        switch part {
        case .whole: return CalendarPlanner.drop(bar.task, grabbed: due, on: day(due, plus: days))
        case .start: return CalendarPlanner.resize(bar.task, start: true, to: day(bar.start, plus: days))
        case .due: return CalendarPlanner.resize(bar.task, start: false, to: day(due, plus: days))
        }
    }

    /// How many days to draw: the chart's own, and at least enough to fill `room` right of `left`.
    static func daysToDraw(_ chartDays: Int, left: Double, room: Double, dayWidth: Double) -> Int {
        max(chartDays, Int(((left + room) / dayWidth).rounded(.up)))
    }

    /// Lays out `tasks` (in board order, already filtered) on a timeline. A bar runs from the start
    /// date to the due date; an item with one of the two is a one-day mark on it; an item with
    /// neither is unscheduled, and left out once it is done. The timeline starts on a Monday at least a
    /// week before the first bar and four before today, and ends three weeks after the last.
    static func plan(_ tasks: [TaskItem], modules: [Module], today: Date) -> GanttChart {
        var bars: [GanttBar] = []
        var unscheduled: [TaskItem] = []
        for task in tasks {
            let start = Day.date(from: task.startDate)
            let due = Day.date(from: task.dueDate)
            guard let first = start ?? due else {
                if task.status != .done { unscheduled.append(task) }
                continue
            }
            let last = due ?? first
            // The store refuses a start after the due date, but edits from another device arrive
            // one field at a time; such an item shows on the day it is due.
            bars.append(GanttBar(task: task, start: min(first, last), end: last))
        }
        let now = calendar.startOfDay(for: today)
        var from = day((bars.map(\.start) + [day(now, plus: -21)]).min() ?? now, plus: -7)
        // Back to the Monday of that week (weekday 1 is Sunday).
        from = day(from, plus: -((calendar.component(.weekday, from: from) + 5) % 7))
        let to = day((bars.map(\.end) + [now]).max() ?? now, plus: 21)
        let known = Set(modules.map(\.id))
        let groups = (modules.map(Optional.some) + [nil]).map { module in
            func isOwn(_ task: TaskItem) -> Bool {
                module.map { task.moduleId == $0.id } ?? !(task.moduleId.map(known.contains) ?? false)
            }
            let own = tasks.filter(isOwn)
            let first = bars.enumerated().filter { isOwn($0.element.task) }
                .sorted { ($0.element.start, $0.offset) < ($1.element.start, $1.offset) }.map(\.element)
            return GanttGroup(module: module, bars: first, done: own.count(where: { $0.status == .done }), total: own.count)
        }
        return GanttChart(from: from, to: to, groups: groups.filter { !$0.bars.isEmpty }, unscheduled: unscheduled)
    }
}
