import Foundation
import TavlaneCore

/// What the Calendar shows at a time: a month, or one week.
enum CalendarLayout: String, CaseIterable {
    case month, week

    var title: String { self == .month ? "Month" : "Week" }
}

/// One task on one week: from column `column` for `span` columns, on line `line` (0 is the top one). A task
/// that runs over a week end has a bar in each week. `isRanged` is one with a start date before its due
/// date: it draws as a bar, also in a week where it has one day.
struct CalendarBar: Identifiable {
    let task: TaskItem
    let column: Int
    let span: Int
    let line: Int
    let startsBefore: Bool
    let endsAfter: Bool
    let isRanged: Bool

    var id: String { task.id }

    func covers(_ other: Int) -> Bool { column <= other && other < column + span }
}

/// A row of the Calendar: its seven days and the bars on them.
struct CalendarWeek: Identifiable {
    let days: [Date]
    let bars: [CalendarBar]

    var id: Date { days[0] }

    /// The ISO week. A row that starts on a Sunday or a Saturday takes the week of its Thursday.
    var number: Int {
        Gantt.week(days.first { Gantt.calendar.component(.weekday, from: $0) == 5 } ?? days[0])
    }

    var lines: Int { (bars.map(\.line).max() ?? -1) + 1 }

    /// The lines the bars take, at the top of the week.
    var barLines: Int { (bars.filter(\.isRanged).map(\.line).max() ?? -1) + 1 }

    /// The lines of bars over a day: its own tasks begin under them.
    func barLines(on column: Int) -> Int {
        (bars.filter { $0.isRanged && $0.covers(column) }.map(\.line).max() ?? -1) + 1
    }

    /// The tasks that are on one day only, from the top down.
    func singles(_ column: Int) -> [TaskItem] {
        bars.filter { !$0.isRanged && $0.column == column }.sorted { $0.line < $1.line }.map(\.task)
    }

    /// A day's tasks from the top line down.
    func on(_ column: Int) -> [TaskItem] {
        bars.filter { $0.covers(column) }.sorted { $0.line < $1.line }.map(\.task)
    }
}

struct CalendarPlan {
    let from: Date
    let to: Date
    let weeks: [CalendarWeek]
    /// The open tasks without a due date.
    let unscheduled: [TaskItem]
}

/// The Calendar's rules, the same as `CalendarPlan.cs` in the Windows app, with its tests. Change both.
enum CalendarPlanner {
    typealias Dates = (start: String?, due: String)

    /// The first day of the week `day` is in, for a week that starts on `first` (1 is Sunday).
    static func weekStart(_ day: Date, first: Int) -> Date {
        Gantt.day(Gantt.calendar.startOfDay(for: day), plus: -((Gantt.calendar.component(.weekday, from: day) - first + 7) % 7))
    }

    /// The first weekday from the setting; anything else follows the region.
    static func firstDay(_ setting: String, region: Calendar = .current) -> Int {
        ["sunday": 1, "monday": 2, "saturday": 7][setting] ?? region.firstWeekday
    }

    /// Lays out `tasks` (in board order, already filtered) on the month, or the week, that `anchor` is in.
    static func plan(_ tasks: [TaskItem], anchor: Date, layout: CalendarLayout, firstDay: Int) -> CalendarPlan {
        let month = Gantt.calendar.dateInterval(of: .month, for: anchor)
        let from = weekStart(layout == .week ? anchor : month?.start ?? anchor, first: firstDay)
        let last = layout == .week ? from : weekStart(Gantt.day(month?.end ?? anchor, plus: -1), first: firstDay)
        let to = Gantt.day(last, plus: 6)

        var spans: [(task: TaskItem, start: Date, end: Date)] = []
        var unscheduled: [TaskItem] = []
        for task in tasks {
            guard let due = Day.date(from: task.dueDate) else {
                if task.status != .done { unscheduled.append(task) }
                continue
            }
            // A start after the due date can arrive from another device, one field at a time: the due date counts.
            spans.append((task, min(Day.date(from: task.startDate) ?? due, due), due))
        }
        // Bars first, the earlier and longer ones on the upper lines; then the tasks of one day, in board order.
        let ordered = spans.enumerated().sorted { one, other in
            let (a, b) = (one.element, other.element)
            if (a.start < a.end) != (b.start < b.end) { return a.start < a.end }
            if a.start != b.start { return a.start < b.start }
            if a.end != b.end { return a.end > b.end }
            return one.offset < other.offset
        }.map(\.element)

        var weeks: [CalendarWeek] = []
        var first = from
        while first <= to {
            let days = (0..<7).map { Gantt.day(first, plus: $0) }
            var bars: [CalendarBar] = []
            var barLines = 0
            for (task, start, end) in ordered {
                let covered = days.indices.filter { days[$0] >= start && days[$0] <= end }
                guard let column = covered.first else { continue }
                let isRanged = start < end
                // A task of one day is under every bar of its week, so no day has a bar below a single one.
                var line = isRanged ? 0 : barLines
                while bars.contains(where: { $0.line == line && $0.column < column + covered.count && column < $0.column + $0.span }) {
                    line += 1
                }
                if isRanged { barLines = max(barLines, line + 1) }
                bars.append(CalendarBar(
                    task: task, column: column, span: covered.count, line: line, startsBefore: start < first,
                    endsAfter: end > days[6], isRanged: isRanged))
            }
            weeks.append(CalendarWeek(days: days, bars: bars))
            first = Gantt.day(first, plus: 7)
        }
        return CalendarPlan(from: from, to: to, weeks: weeks, unscheduled: unscheduled)
    }

    /// The dates after a task is dropped on `day`. Dragged by `grabbed`, one of its days, it moves by the
    /// days between the two and keeps its length. Without a due date it is due on `day`.
    static func drop(_ task: TaskItem, grabbed: Date?, on day: Date) -> Dates {
        let start = Day.date(from: task.startDate)
        guard let due = Day.date(from: task.dueDate) else {
            return (start.map { Day.string(from: min($0, day)) }, Day.string(from: day))
        }
        let moved = Gantt.days(from: grabbed ?? due, to: day)
        return (start.map { Day.string(from: Gantt.day($0, plus: moved)) }, Day.string(from: Gantt.day(due, plus: moved)))
    }

    /// The dates after one end of a bar is dragged to `day`. The other end stays, unless the dragged one
    /// passes it: then it comes along, since a start can't be after the due date.
    static func resize(_ task: TaskItem, start: Bool, to day: Date) -> Dates {
        guard let due = Day.date(from: task.dueDate) else { return (task.startDate, Day.string(from: day)) }
        let from = min(Day.date(from: task.startDate) ?? due, due)
        return start
            ? (Day.string(from: day), Day.string(from: max(day, due)))
            : (Day.string(from: min(day, from)), Day.string(from: day))
    }

    /// The month, or the week, before (-1) or after (1).
    static func step(_ anchor: Date, _ layout: CalendarLayout, by: Int) -> Date {
        if layout == .week { return Gantt.day(anchor, plus: 7 * by) }
        let month = Gantt.calendar.dateInterval(of: .month, for: anchor)?.start ?? anchor
        return Gantt.calendar.date(byAdding: .month, value: by, to: month) ?? anchor
    }

    /// `December 2026` for a month, `Dec 28, 2026 - Jan 3, 2027` for a week.
    static func title(_ anchor: Date, _ layout: CalendarLayout, firstDay: Int, locale: Locale = .current) -> String {
        if layout == .month { return anchor.formatted(.dateTime.month(.wide).year().locale(locale)) }
        let from = weekStart(anchor, first: firstDay)
        let style = Date.FormatStyle.dateTime.month(.abbreviated).day().year().locale(locale)
        return "\(from.formatted(style)) - \(Gantt.day(from, plus: 6).formatted(style))"
    }

    /// A day's number; the first of a month carries the month too: `Dec 1`.
    static func dayLabel(_ day: Date, locale: Locale = .current) -> String {
        let number = Gantt.calendar.component(.day, from: day)
        return number == 1 ? day.formatted(.dateTime.month(.abbreviated).day().locale(locale)) : "\(number)"
    }
}

extension AppModel {
    /// Saves a task's dates, from the Calendar and the Timeline: one save, said with an Undo.
    func setDates(of task: TaskItem, to dates: CalendarPlanner.Dates) {
        let old = (task.startDate ?? "", task.dueDate ?? "")
        guard old != (dates.start ?? "", dates.due) else { return }
        let days = [dates.start == dates.due ? nil : dates.start, dates.due].compactMap { $0 }.filter { !$0.isEmpty }
        let says = "\(identifier(of: task)) "
            + (dates.due.isEmpty && old.1 != "" ? "has no due date" : "is on \(days.map(Day.label(for:)).joined(separator: " to "))")
        change([task.id], says: says, to: { _ in ["start": dates.start ?? "", "due": dates.due] }, back: { _ in ["start": old.0, "due": old.1] })
    }
}
