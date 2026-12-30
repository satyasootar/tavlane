import Foundation
import TavlaneCore

/// What Home says in words, by the rules of `HomeText.cs` in the Windows app, with its tests: change both.
enum HomeText {
    private static func isAre(_ count: Int) -> String { count == 1 ? "is" : "are" }

    /// "Thursday 24 December. 1 task is due today and 1 is late."
    static func sentence(_ reasons: [HomeData.Reason]) -> String {
        let (due, late) = (reasons.filter { $0 == .due }.count, reasons.filter { $0 == .late }.count)
        func tasks(_ count: Int, _ what: String) -> String { "\(counted(count, "task")) \(isAre(count)) \(what)" }
        let says = switch (due, late) {
        case (0, 0): "Nothing is due today"
        case (0, _): tasks(late, "late")
        case (_, 0): tasks(due, "due today")
        default: "\(tasks(due, "due today")) and \(late) \(isAre(late)) late"
        }
        return "\(Day.now().formatted(.dateTime.weekday(.wide).day().month(.wide))). \(says)."
    }

    /// Days from today, negative for a day that has passed.
    private static func days(to date: Date) -> Int {
        let calendar = Calendar.current
        return calendar.dateComponents([.day], from: calendar.startOfDay(for: Day.now()), to: calendar.startOfDay(for: date)).day ?? 0
    }

    /// A due date as a row says it: "4 days late", "Today", "Tomorrow", "Sunday" in the days after, "Dec 30".
    static func due(_ day: String?) -> String {
        guard let day, let date = Day.date(from: day) else { return "No date" }
        let days = days(to: date)
        if days < 0 { return "\(counted(-days, "day")) late" }
        return (2..<7).contains(days) ? date.formatted(.dateTime.weekday(.wide)) : Day.label(for: day)
    }

    /// When something changed, short: "now", "12m", "3h", "Yesterday", "Dec 20".
    static func when(_ millis: Int64) -> String {
        let then = Spreadsheet.date(millis)
        guard Calendar.current.isDate(then, inSameDayAs: Day.now()) else { return Day.label(for: Day.string(from: then)) }
        let minutes = Int(Day.now().timeIntervalSince(then) / 60)
        return minutes < 1 ? "now" : minutes < 60 ? "\(minutes)m" : "\(minutes / 60)h"
    }

    /// "claude is working, started 12 minutes ago"; "claude needs you" when it is blocked.
    static func working(_ item: HomeData.Working) -> String {
        if item.task.agentSession == .blocked { return "\(item.task.agent) needs you" }
        return "\(item.task.agent) is working" + (item.claimedAt.map { ", started \(TaskHistory.ago($0))" } ?? "")
    }

    /// "codex finished 20 minutes ago. It waits for you."
    static func waiting(_ actor: String, _ at: Int64) -> String { "\(actor) finished \(TaskHistory.ago(at)). It waits for you." }

    /// "2 steps to test": the lines under How to test that aren't ticked yet.
    static func toTest(_ howToTest: String) -> String {
        let steps = steps(howToTest)
        return steps.total == 0 ? "" : steps.done == steps.total ? "All steps checked" : "\(counted(steps.total - steps.done, "step")) to test"
    }

    /// A project card's one fact, the one that matters most.
    static func fact(open: Int, done: Int, late: Int, nextDue: String?) -> String {
        if late > 0 { return "\(late) late" }
        guard let nextDue else { return open + done == 0 ? "No tasks yet" : "No dates" }
        let label = Day.label(for: nextDue)
        return ["Today", "Tomorrow"].contains(label) ? "Due \(label.lowercased())" : "Next due \(label)"
    }

    private static let step = try! NSRegularExpression(pattern: #"^\s*[-*+] \[( |x|X)\]"#, options: .anchorsMatchLines)

    /// The checklist lines of a Markdown text: how many are ticked, and how many there are.
    static func steps(_ markdown: String) -> (done: Int, total: Int) {
        let text = markdown as NSString
        let found = step.matches(in: markdown, range: NSRange(location: 0, length: text.length))
        return (found.filter { text.substring(with: $0.range(at: 1)) != " " }.count, found.count)
    }
}

func counted(_ count: Int, _ noun: String) -> String { "\(count) \(noun)\(count == 1 ? "" : "s")" }
