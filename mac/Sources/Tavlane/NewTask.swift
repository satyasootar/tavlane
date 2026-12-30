import Foundation
import TavlaneCore

/// The facts of a draft that were chosen by hand: words in the title don't change these.
struct DraftFacts: OptionSet {
    let rawValue: Int
    static let priority = DraftFacts(rawValue: 1)
    static let due = DraftFacts(rawValue: 2)
    static let module = DraftFacts(rawValue: 4)
    static let labels = DraftFacts(rawValue: 8)
}

/// A task being written in the New task window.
struct TaskDraft: Identifiable, Equatable {
    var id = UUID()
    var projectID: String
    var laneID: String
    var title = ""
    var notes = ""
    var howToTest = ""
    var kind: TaskKind = .task
    var priority: Priority = .noPriority
    var labelIDs: Set<String> = []
    var dueDate: String?
    var startDate: String?
    var commitID: String?
    var commitDate: String?
    var moduleID: String?
    /// Pictures to add once it is made.
    var files: [URL] = []
    /// The prototype it is written about, which becomes its own.
    var prototypeID: String?
    var byHand: DraftFacts = []
    /// Keep as text: the title is the title, whatever words are in it.
    var keepsTitle = false
    /// When it was put aside, for a draft that is back.
    var keptAt: Date?

    var isWritten: Bool {
        [title, notes, howToTest].contains { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    }
}

/// The facts typed into a new task's title: `!high`, `#Blog`, and a date as its last words or right before
/// another fact. `title` is the title without them; `words` is where they are in the text. The first of a
/// kind counts and another one stays as text. The same rules as `TitleFacts` in the Windows app's
/// `NewTask.cs`, with its tests: change both.
struct TitleFacts {
    var title: String
    var priority: Priority?
    var due: String?
    var module: Module?
    var labels: [TaskLabel] = []
    var words: [Range<String.Index>] = []

    static func read(_ title: String, modules: [Module], labels: [TaskLabel]) -> TitleFacts {
        let words = title.split(whereSeparator: \.isWhitespace)
        var taken = Array(repeating: false, count: words.count)
        var facts = TitleFacts(title: title)
        func take(_ range: ClosedRange<Int>) {
            for index in range { taken[index] = true }
            facts.words.append(words[range.lowerBound].startIndex..<words[range.upperBound].endIndex)
        }
        /// Where `name` ends when it stands at `start` as whole words.
        func end(of name: String, at start: String.Index) -> String.Index? {
            guard !name.isEmpty, let found = title.range(of: name, options: [.caseInsensitive, .anchored], range: start..<title.endIndex),
                  found.upperBound == title.endIndex || title[found.upperBound].isWhitespace else { return nil }
            return found.upperBound
        }

        var index = 0
        while index < words.count {
            defer { index += 1 }
            let word = words[index]
            if facts.priority == nil, word.hasPrefix("!"), let found = priority(named: word.dropFirst()) {
                facts.priority = found
                take(index...index)
            }
            guard word.hasPrefix("#") else { continue }
            // A name may have spaces in it, so the longest one that is there counts.
            let start = title.index(after: word.startIndex)
            let module = facts.module != nil ? nil : modules.filter { end(of: $0.name, at: start) != nil }.max { $0.name.count < $1.name.count }
            let label = labels.filter { end(of: $0.name, at: start) != nil }.max { $0.name.count < $1.name.count }
            let name: String
            if let module, module.name.count >= label?.name.count ?? 0 {
                facts.module = module
                name = module.name
            } else if let label {
                if !facts.labels.contains(where: { $0.id == label.id }) { facts.labels.append(label) }
                name = label.name
            } else { continue }
            guard let stop = end(of: name, at: start) else { continue }
            var last = index
            while last + 1 < words.count, words[last + 1].startIndex < stop { last += 1 }
            take(index...last)
            index = last
        }

        for index in words.indices.reversed() where facts.due == nil {
            if taken[index] || (index + 1 < words.count && !taken[index + 1]) { continue }
            let word = words[index]
            if index > 0, !taken[index - 1], months.contains(words[index - 1].lowercased()), word.count <= 2, word.allSatisfy(\.isNumber),
               let day = try? Spreadsheet.day("\(words[index - 1]) \(word)") {
                facts.due = day
                take(index - 1...index)
            } else if dayWords.contains(word.lowercased()), let day = try? Spreadsheet.day(String(word)) {
                facts.due = day
                take(index...index)
            }
        }

        // Nothing but facts is no title: "Today" alone is a task called Today.
        guard !facts.words.isEmpty, taken.contains(false) else { return TitleFacts(title: title) }
        facts.words.sort { $0.lowerBound < $1.lowerBound }
        facts.title = words.indices.filter { !taken[$0] }.map { String(words[$0]) }.joined(separator: " ")
        return facts
    }

    /// "Read from the title: High, due tomorrow, in Blog." A fact chosen by hand is left out.
    func says(byHand: DraftFacts) -> String {
        var parts: [String] = []
        if let priority, !byHand.contains(.priority) { parts.append(priority.title) }
        if let due, !byHand.contains(.due) {
            let day = Day.label(for: due)
            parts.append("due \(["Today", "Tomorrow"].contains(day) ? day.lowercased() : day)")
        }
        if let module, !byHand.contains(.module) { parts.append("in \(module.name)") }
        if !labels.isEmpty, !byHand.contains(.labels) { parts.append("labeled " + labels.map(\.name).joined(separator: " and ")) }
        return parts.isEmpty
            ? "These words leave the title. What you chose by hand stays." : "Read from the title: \(parts.joined(separator: ", "))."
    }

    /// Pasted text as the titles in it, one a line, without the marks of a list.
    static func lines(_ text: String) -> [String] {
        text.split(whereSeparator: \.isNewline).map {
            $0.trimmingCharacters(in: .whitespaces)
                .replacingOccurrences(of: #"^(?:(?:[-*•]|\d+[.)])\s+)?(?:\[[ xX]?\]\s+)?"#, with: "", options: .regularExpression)
                .trimmingCharacters(in: .whitespaces)
        }
        .filter { !$0.isEmpty }
    }

    private static func priority(named word: Substring) -> Priority? {
        let word = word.lowercased()
        return ["low", "medium", "high", "urgent"].contains(word) ? Priority.all.first { $0.word == word } : nil
    }

    private static let months: Set<String> = [
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november", "december",
        "jan", "feb", "mar", "apr", "jun", "jul", "aug", "sep", "oct", "nov", "dec",
    ]
    /// "sat" and "sun" are words of their own, so those two days are read only when written out.
    private static let dayWords: Set<String> = [
        "today", "tomorrow", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday", "mon", "tue", "wed", "thu", "fri",
    ]
}

extension AppModel {
    /// The one way into the New task window: in `lane`, or the first To Do lane of the project on screen.
    /// The draft that was put aside comes back; `write` starts a new one with something in it instead.
    func beginNewTask(in lane: Lane? = nil, write: ((inout TaskDraft) -> Void)? = nil) {
        if lane == nil, write == nil, taskDraft != nil { return }
        var kept = write == nil ? keptDraft : nil
        if let id = kept?.projectID, project(withID: id) == nil { kept = nil }
        guard let projectID = lane?.projectId ?? kept?.projectID ?? selectedProject?.id ?? spaceProject?.id ?? projects.first?.id else {
            beginNewProject()
            return
        }
        let lanes = lanes(forProject: projectID)
        let wanted = lane?.id ?? kept?.laneID
        guard let target = lanes.first(where: { $0.id == wanted }) ?? lanes.first(where: { $0.status == .todo }) ?? lanes.first else { return }
        if var kept {
            if kept.projectID != projectID { move(&kept, toProject: projectID) }
            kept.laneID = target.id
            // What was deleted meanwhile is gone from the draft too.
            if !modules(forProject: projectID).contains(where: { $0.id == kept.moduleID }) { kept.moduleID = nil }
            kept.labelIDs.formIntersection(labels(forProject: projectID).map(\.id))
            kept.id = UUID()
            keptDraft = nil
            taskDraft = kept
            return
        }
        var draft = TaskDraft(projectID: projectID, laneID: target.id)
        if projectID == selectedProject?.id { draft.moduleID = filteredModuleID }
        write?(&draft)
        taskDraft = draft
    }

    /// The draft goes to another project: the lane of the same status there, without this one's module and labels.
    func move(_ draft: inout TaskDraft, toProject projectID: String) {
        let status = lanes(forProject: draft.projectID).first { $0.id == draft.laneID }?.status ?? .todo
        let lanes = lanes(forProject: projectID)
        draft.projectID = projectID
        draft.laneID = (lanes.first { $0.status == status } ?? lanes.first)?.id ?? ""
        draft.moduleID = nil
        draft.labelIDs = []
        draft.byHand.subtract([.module, .labels])
    }

    func readTitle(_ draft: TaskDraft) -> TitleFacts {
        draft.keepsTitle
            ? TitleFacts(title: draft.title)
            : TitleFacts.read(draft.title, modules: modules(forProject: draft.projectID), labels: labels(forProject: draft.projectID))
    }

    /// The draft as it will be saved: the title's words read as facts, except for a fact chosen by hand.
    func withTitleRead(_ draft: TaskDraft) -> TaskDraft {
        let read = readTitle(draft)
        var draft = draft
        draft.title = read.title
        if let priority = read.priority, !draft.byHand.contains(.priority) { draft.priority = priority }
        if let due = read.due, !draft.byHand.contains(.due) { draft.dueDate = due }
        if let module = read.module, !draft.byHand.contains(.module) { draft.moduleID = module.id }
        if !draft.byHand.contains(.labels) { draft.labelIDs.formUnion(read.labels.map(\.id)) }
        return draft
    }

    /// Creates the task described by `draft`. Returns `false` and shows the error when the store refuses.
    @discardableResult
    func create(_ draft: TaskDraft) -> Bool {
        guard make(draft) != nil else { return false }
        reloadTasks()
        return true
    }

    /// A task a title, in their order, each with the draft's description and facts. How many were made.
    func createEach(_ draft: TaskDraft, _ titles: [String]) -> Int {
        var made = 0
        for title in newTasksGoOnTop ? titles.reversed() : titles {
            var one = draft
            one.title = title
            guard make(one) != nil else { break }
            made += 1
        }
        reloadTasks()
        return made
    }

    func make(_ written: TaskDraft) -> TaskItem? {
        var draft = withTitleRead(written)
        // Said here first, so the window stays open and no task is left without its fields.
        if let start = draft.startDate, let due = draft.dueDate, start > due {
            errorMessage = "The start date is after the due date."
            return nil
        }
        draft.commitDate = nil
        if let id = draft.commitID {
            guard let commit = attempt({ try store.resolveCommit(projectId: draft.projectID, id: id) }) else { return nil }
            (draft.commitID, draft.commitDate) = (commit.id, commit.timestamp)
        }
        guard var task = attempt({ try store.createTask(laneId: draft.laneID, title: draft.title, atTop: newTasksGoOnTop) })
        else { return nil }
        task.notes = draft.notes
        task.howToTest = draft.howToTest
        task.kind = draft.kind
        task.priority = draft.priority
        task.dueDate = draft.dueDate
        task.startDate = draft.startDate
        task.commitId = draft.commitID
        task.commitDate = draft.commitDate
        task.moduleId = draft.moduleID
        attempt { try store.updateTask(task: task) }
        if !draft.labelIDs.isEmpty {
            attempt { try store.setTaskLabels(taskId: task.id, labelIds: Array(draft.labelIDs)) }
        }
        if !draft.files.isEmpty { addPictures(draft.files, to: task) }
        if let id = draft.prototypeID { attempt { try store.run("set_prototype_task", ["id": id, "task_id": task.id]) } }
        return task
    }
}
