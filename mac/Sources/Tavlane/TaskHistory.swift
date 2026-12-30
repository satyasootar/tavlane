import TavlaneCore
import SwiftUI

/// A task's History in plain words, by the rules of the Windows app's `TaskHistory`: change both.
enum TaskHistory {
    /// The move a claim made, which is told with the claim and not on a line of its own.
    static func move(ofClaim change: TaskChange, in history: [TaskChange]) -> TaskChange? {
        guard change.field == "agent", change.newValue.hasSuffix("Working") else { return nil }
        return history.first { $0.field == "status" && $0.actor == change.actor && abs($0.at - change.at) < 1000 }
    }

    /// The entries that get a line.
    static func entries(_ history: [TaskChange]) -> [TaskChange] {
        let told = Set(history.compactMap { move(ofClaim: $0, in: history)?.seq })
        func holds(_ value: String) -> Bool { value.hasSuffix("Working") || value.hasSuffix("Blocked") }
        return history.filter {
            $0.field != "commit date" && !told.contains($0.seq)
                && ($0.field != "agent" || holds($0.oldValue) || holds($0.newValue))
        }
    }

    /// The entry that brought the task where it is, from its history, newest first. A move the user made
    /// and took back within a minute doesn't count.
    static func finished(_ history: [TaskChange]) -> TaskChange? {
        let moves = history.filter { $0.field == "status" || $0.field == "created" }
        var at = 0
        while at + 2 < moves.count, moves[at].actor.isEmpty, moves[at + 1].actor.isEmpty,
              moves[at].newValue == moves[at + 1].oldValue, moves[at].at - moves[at + 1].at < 60_000 { at += 2 }
        return moves.indices.contains(at) ? moves[at] : nil
    }

    static func who(_ change: TaskChange) -> String {
        let name = change.actor.trimmingCharacters(in: .whitespaces)
        return name.isEmpty ? "You" : name
    }

    static func field(_ change: TaskChange) -> String { change.field == "notes" ? "description" : change.field }

    /// A day inside a sentence: "today", "Dec 21".
    private static func day(_ value: String) -> String {
        let label = Day.label(for: value)
        return ["Today", "Tomorrow", "Yesterday"].contains(label) ? label.lowercased() : label
    }

    /// The entry in plain words, after the name of who made it.
    static func says(_ change: TaskChange) -> String {
        let value = change.newValue
        switch change.field {
        case "created": return value.isEmpty ? "made this task" : "made this task in \(value)"
        case "archived": return "archived it"
        case "restored": return "brought it back from the archive"
        case "status": return "moved it to \(value)"
        case "title": return "renamed it"
        case "notes": return "changed the description"
        case "how to test": return "changed how to test"
        case "type", "priority", "module", "cycle":
            return value.isEmpty ? "removed the \(change.field)" : "set the \(change.field) to \(value)"
        case "due date": return value.isEmpty ? "removed the due date" : "set it due \(day(value))"
        case "start date": return value.isEmpty ? "removed the start date" : "set it to start \(day(value))"
        case "labels": return "changed the labels"
        case "agent":
            if value.isEmpty { return "handed it back" }
            if value.hasSuffix("Working") { return "took this" }
            if value.hasSuffix("Blocked") { return "is stuck and needs you" }
            // The app never holds a task, so there it is the user who ends an agent's hold.
            return change.actor.trimmingCharacters(in: .whitespaces).isEmpty ? "took it back" : "stopped working on it"
        case "attachment": return value.isEmpty ? "removed a picture" : "attached a picture"
        case "links", "outside link": return value.isEmpty ? "removed a link" : "linked it"
        case "commit ID": return value.isEmpty ? "unlinked the commit" : "linked a commit"
        default: return "changed the \(change.field)"
        }
    }

    static func ago(_ millis: Int64) -> String {
        let date = Spreadsheet.date(millis)
        return Day.now().timeIntervalSince(date) < 45 ? "just now" : date.formatted(.relative(presentation: .numeric))
    }
}

extension AppModel {
    /// Sets the field of a History entry back to what it was before it, with Undo; nil when there is nothing to set back.
    func restoreOf(_ task: TaskItem, _ change: TaskChange, in history: [TaskChange]) -> (() -> Void)? {
        let field = history.filter { $0.field == change.field }.sorted { $0.seq > $1.seq }
        guard change.seq > 0, let last = field.first else { return nil }
        let set: () -> Void
        switch change.field {
        case "title", "notes", "how to test":
            var edited = task
            switch change.field {
            case "title": edited.title = change.oldValue
            case "notes": edited.notes = change.oldValue
            default: edited.howToTest = change.oldValue
            }
            guard edited != task, !edited.title.isEmpty else { return nil }
            set = { [self] in save(edited, from: task) }
        case "status", "type", "priority", "due date", "start date", "module", "labels":
            guard let before = field.first(where: { $0.seq < change.seq }), before.newValue != last.newValue else { return nil }
            set = { [self] in
                attempt { try store.restoreChange(change: "t\(before.seq)") }
                reloadTasks()
            }
        default: return nil
        }
        return { [self] in
            set()
            let name = TaskHistory.field(change)
            happened("change-restored", "The older \(name) \(name == "labels" ? "are" : "is") back") { [self] in
                attempt { try store.restoreChange(change: "t\(last.seq)") }
                reloadTasks()
            }
        }
    }

    /// The task is in the last of several In Progress lanes and nobody holds it: it waits for the user.
    func waitsForReview(_ task: TaskItem) -> Bool {
        let doing = lanes(forProject: task.projectId).filter { $0.status == .doing }
        return !task.agentSession.holds && doing.count > 1 && doing.last?.id == task.laneId
    }

    /// Something is missing: what the user says goes to the end of the description as a dated note, and the
    /// task back to In Progress, in one save. Undo takes the note out and leaves what was written since.
    @discardableResult
    func sendBack(_ task: TaskItem, missing: String, by actor: String) -> Bool {
        let missing = missing.trimmingCharacters(in: .whitespacesAndNewlines)
        let lanes = lanes(forProject: task.projectId)
        guard !missing.isEmpty, let doing = lanes.first(where: { $0.status == .doing }) else { return false }
        let english = Date.FormatStyle.dateTime.month(.abbreviated).day().year().locale(Locale(identifier: "en_US"))
        let note = "**Sent back \(Day.now().formatted(english)):** \(missing)"
        let id = identifier(of: task)
        guard attempt({ try store.run("update_tasks", ["tasks": [["id": id, "append_notes": note, "status": doing.name]]]) }) != nil
        else { return false }
        reloadTasks()
        happened("task-sent-back", actor.isEmpty ? "Sent back with your note" : "Sent back. \(actor) sees your note first.") { [self] in
            guard let now = findTask(byID: task.id) else { return }
            var edit: [String: Any] = ["id": id]
            edit["status"] = lanes.first { $0.id == task.laneId }?.name
            if now.notes.contains(note) {
                edit["notes"] = now.notes.replacingOccurrences(of: note, with: "").trimmingCharacters(in: .whitespacesAndNewlines)
            }
            attempt { try store.run("update_tasks", ["tasks": [edit]]) }
            reloadTasks()
        }
        return true
    }
}

/// History read after the first frame, and again when the task or the store changed.
@Observable final class HistoryReader {
    private(set) var all: [TaskChange] = []
    private(set) var taskID = ""

    func read(_ model: AppModel, _ task: TaskItem) {
        all = model.history(of: task)
        taskID = task.id
    }
}

/// The entries, newest first: 20, then the older ones on request.
struct TaskActivity: View {
    let model: AppModel
    let task: TaskItem
    let history: [TaskChange]
    @ViewState private var shown = 20

    var body: some View {
        let entries = TaskHistory.entries(history)
        VStack(alignment: .leading, spacing: 0) {
            ForEach(entries.prefix(shown), id: \.seq) { change in
                ActivityRow(model: model, task: task, change: change, history: history)
            }
            if entries.count > shown {
                Button("Show older") { shown += 50 }.control(.quiet)
            }
        }
        .onChange(of: task.id) { shown = 20 }
    }
}

private struct ActivityRow: View {
    let model: AppModel
    let task: TaskItem
    let change: TaskChange
    let history: [TaskChange]
    @ViewState private var isHovered = false
    @FocusState private var isFocused: Bool

    var body: some View {
        let move = TaskHistory.move(ofClaim: change, in: history).map { " and moved it to \($0.newValue)" } ?? ""
        let restore = model.restoreOf(task, change, in: history)
        let shows = restore != nil && (isHovered || isFocused)
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text("\(Text(TaskHistory.who(change)).fontWeight(.medium).foregroundStyle(Tone.text)) \(TaskHistory.says(change))\(move)\(outcome)")
                .foregroundStyle(Tone.text2)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 8)
            ZStack(alignment: .trailing) {
                Text(TaskHistory.ago(change.at)).foregroundStyle(Tone.text3).opacity(shows ? 0 : 1)
                    .help(TaskPanel.timestamp(change.at))
                if let restore {
                    Button("Restore", action: restore)
                        .buttonStyle(.plain)
                        .foregroundStyle(.tint)
                        .focused($isFocused)
                        .opacity(shows ? 1 : 0)
                        .help("Set the \(TaskHistory.field(change)) back to what it was before this change")
                }
            }
            .fixedSize()
        }
        .font(Typo.small)
        .frame(minHeight: 26)
        .contentShape(Rectangle())
        .onHover { isHovered = $0 }
    }

    /// What became of an entry that came from elsewhere.
    private var outcome: String {
        switch change.outcome {
        case "older": " (not applied: a newer edit won)"
        case "refused": " (refused)"
        default: ""
        }
    }
}
