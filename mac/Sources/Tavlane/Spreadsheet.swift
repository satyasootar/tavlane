import Foundation
import TavlaneCore

/// The Table's columns. `title` is the fixed first one (id and title); the others can be hidden, moved,
/// resized, and sorted by.
enum SheetColumn: String, CaseIterable {
    case title, status, priority, type, start, due, module, labels, created, completed, commit

    var name: String {
        switch self {
        case .title: "Task"
        case .labels: "Label"
        default: rawValue.prefix(1).uppercased() + rawValue.dropFirst()
        }
    }

    var defaultWidth: Double {
        switch self {
        case .title: 280
        case .status, .type: 130
        case .due, .start: 96
        case .commit: 210
        case .created, .completed: 120
        default: 110
        }
    }

    /// Created, Completed, and Commit are read-only.
    var isEditable: Bool { ![.created, .completed, .commit].contains(self) }
}

/// The column the Table is sorted by. Without one the rows are in board order.
struct SheetSort: Equatable {
    let column: SheetColumn
    let isDescending: Bool
}

/// Why a text doesn't fit a column.
struct SheetRefusal: Error, Equatable {
    let reason: String
}

/// The Table's rules, without a control: the same as `Spreadsheet.cs` in the Windows app, with its tests
/// (`SpreadsheetTests`). Change them together.
enum Spreadsheet {
    /// The columns after the fixed one, in their own order.
    static let columns: [SheetColumn] = [.status, .priority, .labels, .module, .due, .type, .start, .created, .completed, .commit]
    /// What a project that never chose keeps behind the plus.
    static let defaultHidden = "start,created,completed,commit"
    static let widths = 60.0...600.0

    /// A click on a header: ascending, then descending, then board order again.
    static func nextSort(_ current: SheetSort?, _ column: SheetColumn) -> SheetSort? {
        guard let current, current.column == column else { return SheetSort(column: column, isDescending: false) }
        return current.isDescending ? nil : SheetSort(column: column, isDescending: true)
    }

    /// `due:desc`, `priority`, or empty for board order. Anything unreadable is board order.
    static func sort(from setting: String) -> SheetSort? {
        let parts = setting.split(separator: ":")
        guard let column = parts.first.flatMap({ SheetColumn(rawValue: String($0)) }) else { return nil }
        return SheetSort(column: column, isDescending: parts.count > 1 && parts[1] == "desc")
    }

    static func text(_ sort: SheetSort?) -> String {
        sort.map { $0.isDescending ? "\($0.column.rawValue):desc" : $0.column.rawValue } ?? ""
    }

    private static func named(in setting: String) -> [SheetColumn] {
        setting.split(separator: ",").compactMap { SheetColumn(rawValue: String($0)) }.filter { $0 != .title }
    }

    /// The fixed column can't be hidden.
    static func hidden(from setting: String) -> Set<SheetColumn> { Set(named(in: setting)) }

    static func text(hidden: Set<SheetColumn>) -> String {
        columns.filter(hidden.contains).map(\.rawValue).joined(separator: ",")
    }

    /// The order the user gave the columns. Ones the setting doesn't name follow in their own order.
    static func order(from setting: String) -> [SheetColumn] {
        var order: [SheetColumn] = []
        for column in named(in: setting) where !order.contains(column) { order.append(column) }
        return order + columns.filter { !order.contains($0) }
    }

    static func text(order: [SheetColumn]) -> String {
        order == columns ? "" : order.map(\.rawValue).joined(separator: ",")
    }

    /// The order with `column` taken out and put in front of `before`, or at the end without one.
    static func moved(_ order: [SheetColumn], _ column: SheetColumn, before: SheetColumn?) -> [SheetColumn] {
        var next = order.filter { $0 != column }
        next.insert(column, at: before.flatMap { next.firstIndex(of: $0) } ?? next.count)
        return next
    }

    static func widths(from setting: String) -> [SheetColumn: Double] {
        var widths: [SheetColumn: Double] = [:]
        for part in setting.split(separator: ",") {
            let pair = part.split(separator: ":")
            if pair.count == 2, let column = SheetColumn(rawValue: String(pair[0])), let width = Double(pair[1]) {
                widths[column] = width.clamped(to: Self.widths)
            }
        }
        return widths
    }

    static func text(widths: [SheetColumn: Double]) -> String {
        SheetColumn.allCases.compactMap { column in
            widths[column].map { "\(column.rawValue):\(Int($0.clamped(to: Self.widths).rounded()))" }
        }
        .joined(separator: ",")
    }

    /// A date as it is typed: `today`, `tomorrow`, a weekday (`fri`: the next one after today), a day of a
    /// month (`jan 3`, `3 jan`: the next one from today on), or 2026-12-27. Empty text is no date. Throws
    /// when the text is none of these.
    static func day(_ text: String) throws -> String? {
        let words = text.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if ["", "none", "-"].contains(words) { return nil }
        let calendar = Calendar(identifier: .gregorian)
        let today = calendar.startOfDay(for: Day.now())
        func ahead(_ days: Int) -> Date { calendar.date(byAdding: .day, value: days, to: today) ?? today }
        switch words {
        case "today": return Day.string(from: today)
        case "tomorrow": return Day.string(from: ahead(1))
        case "yesterday": return Day.string(from: ahead(-1))
        default: break
        }
        func read(_ text: String, _ formats: [String], _ locale: Locale) -> Date? {
            let reader = DateFormatter()
            reader.calendar = calendar
            reader.locale = locale
            reader.isLenient = false
            for format in formats {
                reader.dateFormat = format
                if let date = reader.date(from: text) { return date }
            }
            return nil
        }
        let english = Locale(identifier: "en_US_POSIX")
        if words.count >= 3 {
            let names = DateFormatter()
            names.locale = english
            names.dateFormat = "EEEE"
            for days in 1...7 where names.string(from: ahead(days)).lowercased().hasPrefix(words) {
                return Day.string(from: ahead(days))
            }
        }
        if let exact = read(words, ["yyyy-M-d"], english), words.count >= 8 { return Day.string(from: exact) }
        // A day without a year is the next such day: "jan 3" typed in December is next January's.
        let year = calendar.component(.year, from: today)
        if words.contains(where: \.isLetter), words.contains(where: \.isNumber) {
            for locale in [english, Locale.current] {
                for year in [year, year + 1] {
                    let formats = ["MMM d yyyy", "MMMM d yyyy", "d MMM yyyy", "d MMMM yyyy"]
                    if let date = read("\(words) \(year)", formats, locale), date >= today { return Day.string(from: date) }
                }
            }
        } else if words.contains(where: \.isNumber) {
            let reader = DateFormatter()
            reader.dateStyle = .short
            reader.isLenient = false
            if let date = reader.date(from: words) { return Day.string(from: date) }
        }
        throw SheetRefusal(reason: "\"\(text.trimmingCharacters(in: .whitespaces))\" is not a date")
    }

    /// A cell as text, for the clipboard: what `edit` reads back as the same value.
    static func text(_ column: SheetColumn, _ task: TaskItem, lane: String, module: String?, labels: [String]) -> String {
        switch column {
        case .title: task.title
        case .status: lane
        case .priority: task.priority == .noPriority ? "" : task.priority.title
        case .type: task.kind.title
        case .start: task.startDate ?? ""
        case .due: task.dueDate ?? ""
        case .module: module ?? ""
        case .labels: labels.joined(separator: ", ")
        case .created: Day.string(from: date(task.createdAt))
        case .completed: task.completedAt.map { Day.string(from: date($0)) } ?? ""
        case .commit: task.commitId ?? ""
        }
    }

    static func date(_ millis: Int64) -> Date { Date(timeIntervalSince1970: Double(millis) / 1000) }

    /// What `text`, typed or pasted into a cell of `column`, sets: a field of an `update_task` edit and its
    /// value. Throws the reason when it doesn't fit. Names are matched without regard to case.
    static func edit(
        _ column: SheetColumn, _ text: String, lanes: [String], labels: [String], modules: [String]
    ) throws -> (field: String, value: Any) {
        let words = text.trimmingCharacters(in: .whitespacesAndNewlines)
        func same(_ one: String, _ other: String) -> Bool { one.caseInsensitiveCompare(other) == .orderedSame }
        func named(_ names: [String], _ name: String) -> String? { names.first { same($0, name) } }
        switch column {
        case .title:
            guard !words.isEmpty else { throw SheetRefusal(reason: "a title can't be empty") }
            return ("title", words)
        case .status:
            guard let lane = named(lanes, words) else { throw SheetRefusal(reason: "there is no column named \"\(words)\"") }
            return ("status", lane)
        case .priority:
            if words.isEmpty { return ("priority", "none") }
            guard let value = Priority.all.first(where: { same($0.word, words) || same($0.title, words) }) else {
                throw SheetRefusal(reason: "\"\(words)\" is not a priority")
            }
            return ("priority", value.word)
        case .type:
            guard let value = TaskKind.all.first(where: { same($0.word, words) || same($0.title, words) }) else {
                throw SheetRefusal(reason: "\"\(words)\" is not a type")
            }
            return ("type", value.word)
        case .labels:
            var found: [String] = []
            for part in words.split(separator: ",") {
                let name = part.trimmingCharacters(in: .whitespaces)
                if name.isEmpty { continue }
                guard let label = named(labels, name) else { throw SheetRefusal(reason: "there is no label named \"\(name)\"") }
                if !found.contains(label) { found.append(label) }
            }
            return ("labels", found)
        case .module:
            if words.isEmpty { return ("module", "") }
            guard let module = named(modules, words) else { throw SheetRefusal(reason: "there is no module named \"\(words)\"") }
            return ("module", module)
        case .start, .due:
            return (column.rawValue, try day(words) ?? "")
        case .created, .completed, .commit:
            throw SheetRefusal(reason: "\(column.name) can't be changed here")
        }
    }

    /// Tab-separated text as rows of cells. The empty line a spreadsheet ends its copy with is left out.
    static func block(_ text: String) -> [[String]] {
        var lines = text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
            .components(separatedBy: "\n")
        if lines.count > 1, lines.last?.isEmpty == true { lines.removeLast() }
        return lines.map { $0.components(separatedBy: "\t") }
    }

    /// The rows in the order to show them. `tasks` come in board order, which a sort keeps among equal
    /// values. Items without a value come last, whichever way it is sorted.
    static func sort(
        _ tasks: [TaskItem], by sort: SheetSort?, laneIndex: (TaskItem) -> Int, moduleName: (TaskItem) -> String?,
        labelNames: (TaskItem) -> String
    ) -> [TaskItem] {
        guard let sort else { return tasks }
        func ordered<Value>(_ value: (TaskItem) -> Value?, _ isBefore: (Value, Value) -> Bool) -> [TaskItem] {
            var with: [(index: Int, task: TaskItem, value: Value)] = []
            var without: [TaskItem] = []
            for (index, task) in tasks.enumerated() {
                if let value = value(task) { with.append((index, task, value)) } else { without.append(task) }
            }
            with.sort { one, other in
                if isBefore(one.value, other.value) { return !sort.isDescending }
                if isBefore(other.value, one.value) { return sort.isDescending }
                return one.index < other.index
            }
            return with.map(\.task) + without
        }
        func words(_ value: (TaskItem) -> String?) -> [TaskItem] {
            ordered(value) { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }
        }
        switch sort.column {
        case .title: return words { $0.title }
        case .type: return words { $0.kind.title }
        case .module: return words(moduleName)
        case .labels: return words { let names = labelNames($0); return names.isEmpty ? nil : names }
        case .status: return ordered(laneIndex, <)
        // Low to Urgent; no priority is no value.
        case .priority: return ordered({ $0.priority == .noPriority ? nil : Priority.all.firstIndex(of: $0.priority).map { -$0 } }, <)
        case .start: return ordered({ $0.startDate }, <)
        case .due: return ordered({ $0.dueDate }, <)
        case .created: return ordered({ Optional($0.createdAt) }, <)
        case .completed: return ordered({ $0.completedAt }, <)
        case .commit: return ordered(commitTime, <)
        }
    }

    /// When the linked commit was made: its timestamp carries a time zone, so the text doesn't sort.
    private static func commitTime(_ task: TaskItem) -> Date? {
        guard task.commitId != nil else { return nil }
        return task.commitDate.flatMap { ISO8601DateFormatter().date(from: $0) } ?? .distantPast
    }

    static func shortCommit(_ id: String?) -> String { String((id ?? "").prefix(7)) }
}

/// How a project's Table is set up, kept on this Mac.
struct SheetChoices: Equatable {
    var sort: SheetSort?
    var hidden: Set<SheetColumn>
    var order: [SheetColumn]
    var widths: [SheetColumn: Double]

    /// The columns after the fixed one that show, in their order.
    var shown: [SheetColumn] { order.filter { !hidden.contains($0) } }

    init(_ projectID: String, in defaults: UserDefaults) {
        func setting(_ name: String) -> String? { defaults.string(forKey: "sheet\(name).\(projectID)") }
        sort = Spreadsheet.sort(from: setting("Sort") ?? "")
        hidden = Spreadsheet.hidden(from: setting("Hidden") ?? Spreadsheet.defaultHidden)
        order = Spreadsheet.order(from: setting("Order") ?? "")
        widths = Spreadsheet.widths(from: setting("Widths") ?? "")
    }

    func save(_ projectID: String, in defaults: UserDefaults) {
        for (name, value) in [
            ("Sort", Spreadsheet.text(sort)), ("Hidden", Spreadsheet.text(hidden: hidden)),
            ("Order", Spreadsheet.text(order: order)), ("Widths", Spreadsheet.text(widths: widths)),
        ] {
            defaults.set(value, forKey: "sheet\(name).\(projectID)")
        }
    }
}
