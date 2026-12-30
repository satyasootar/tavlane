import AppKit
import TavlaneCore

/// What the Overview shows of a project, from what is loaded: the tasks to do next, the parts of its progress,
/// and its notes as a summary (the first paragraph) and a brief (the rest). The rules of `ProjectOverview.cs` in
/// the Windows app, with its tests: change both.
enum ProjectOverview {
    struct LanePart: Identifiable {
        let lane: Lane
        let count: Int
        var id: String { lane.id }
    }

    /// A first paragraph longer than this is part of the brief: it would push the page down.
    static let summaryLimit = 400
    private static let block = #"^\s*(#{1,6}\s|[-*+]\s|>|```|\d+[.)]\s|---|\*\*\*|___)"#

    /// What to do next: late first (the longest late at the top), then due today, then the To Do tasks in the
    /// core's order (`next_key` in `home.rs`).
    static func next(_ tasks: [TaskItem], count: Int = 3) -> [TaskItem] {
        let today = Day.today
        func rank(_ priority: Priority) -> Int {
            switch priority {
            case .urgent: 0
            case .high: 1
            case .medium: 2
            case .low: 3
            case .noPriority: 4
            }
        }
        func key(_ task: TaskItem) -> [String] {
            let isDue = task.dueDate.map { $0 <= today } ?? false
            // "~" is after every date.
            return [isDue ? "0" + (task.dueDate ?? "") : "1", "\(rank(task.priority))", task.dueDate ?? "~"]
        }
        return Array(tasks
            .filter { $0.status == .todo || $0.status != .done && ($0.dueDate.map { $0 <= today } ?? false) }
            .map { (key($0), $0) }
            .sorted { a, b in
                if a.0 != b.0 { return a.0.lexicographicallyPrecedes(b.0) }
                return (a.1.sortOrder, a.1.createdAt) < (b.1.sortOrder, b.1.createdAt)
            }
            .map { $0.1 }.prefix(count))
    }

    /// The lanes with tasks in them and how many, from Done back to the Backlog.
    static func parts(_ lanes: [Lane], _ tasks: [TaskItem]) -> [LanePart] {
        let counts = Dictionary(grouping: tasks, by: \.laneId).mapValues(\.count)
        func rank(_ lane: Lane) -> Int { lane.status == .done ? 3 : lane.status == .doing ? 2 : lane.status == .todo ? 1 : 0 }
        return lanes.sorted { (rank($0), $0.sortOrder) > (rank($1), $1.sortOrder) }
            .compactMap { lane in counts[lane.id].map { LanePart(lane: lane, count: $0) } }
    }

    /// The first paragraph as plain text, that paragraph as it is written, and the brief after it. Notes that begin
    /// with a heading, a list, or code have no summary: all of them are the brief.
    static func split(_ notes: String) -> (summary: String, lead: String, brief: String) {
        let lines = notes.split(separator: "\n", omittingEmptySubsequences: false)
        func isBlank(_ line: Substring) -> Bool { line.allSatisfy(\.isWhitespace) }
        let start = lines.firstIndex { !isBlank($0) } ?? lines.count
        var (end, length) = (start, 0)
        while end < lines.count, length <= summaryLimit, !isBlank(lines[end]), lines[end].range(of: block, options: .regularExpression) == nil {
            length += lines[end].count + 1
            end += 1
        }
        // The last line may have no break after it.
        if end == lines.count { length -= 1 }
        guard end > start, length <= summaryLimit else { return ("", "", notes) }
        let lead = lines[start..<end].joined(separator: "\n")
        return (plain(lead), lead, lines[end...].drop(while: isBlank).joined(separator: "\n"))
    }

    /// The notes with another brief: the summary stays as it was written, with a blank line under it.
    static func join(_ lead: String, _ brief: String) -> String {
        let first = lead.replacingOccurrences(of: #"\s+$"#, with: "", options: .regularExpression)
        let isEmpty = brief.allSatisfy(\.isWhitespace)
        return first.isEmpty ? brief : isEmpty ? first : "\(first)\n\n\(brief)"
    }

    /// The notes with another first paragraph, or nil for a text that would not be one (it begins a list, a heading,
    /// or code).
    static func with(lead: String, in notes: String) -> String? {
        let lead = lead.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: #"\n[ \t]*(\n[ \t]*)+"#, with: "\n", options: .regularExpression)
        let now = join(lead, split(notes).brief)
        return lead.isEmpty || split(now).lead == lead ? now : nil
    }

    /// A paragraph without its Markdown marks, on one line.
    private static func plain(_ text: String) -> String {
        let storage = NSTextStorage(string: text)
        MarkdownStyler.style(storage, active: nil)
        var shown = ""
        storage.enumerateAttribute(.markdownHidden, in: NSRange(location: 0, length: storage.length)) { hidden, range, _ in
            if hidden == nil { shown += (storage.string as NSString).substring(with: range) }
        }
        return shown.split(whereSeparator: \.isWhitespace).joined(separator: " ")
    }

    /// What a linked folder is now.
    static func repositorySays(_ path: String) -> String {
        let folder = URL(filePath: path)
        guard FileManager.default.fileExists(atPath: path) else { return "The folder is not there any more." }
        var git = folder.appending(path: ".git")
        // In a worktree it is a file that names the folder.
        if let named = try? String(contentsOf: git, encoding: .utf8), named.hasPrefix("gitdir:") {
            git = URL(filePath: named.dropFirst("gitdir:".count).trimmingCharacters(in: .whitespacesAndNewlines), relativeTo: folder)
        }
        guard let head = try? String(contentsOf: git.appending(path: "HEAD"), encoding: .utf8) else { return "Not a git repository any more." }
        let onBranch = "ref: refs/heads/"
        let at = head.trimmingCharacters(in: .whitespacesAndNewlines)
        return at.hasPrefix(onBranch) ? "A git repository, on branch \(at.dropFirst(onBranch.count))." : "A git repository."
    }

    /// What a person pastes into their AI to have the brief written.
    static func briefRequest(_ name: String, _ key: String, _ repository: String?) -> String {
        """
        Write the brief of the project "\(name)" (\(key)) in Tavlane. Every AI that gets work from this project reads it first, so keep it short and true.
        \(repository.map { "Read the repository first: \($0)" } ?? "Ask me about the project where you can't tell.")
        Read what is there now: tavlane handoff \(key)
        Begin with one paragraph of one or two sentences that says what the project is. Then the headings "What it is", "How it is built", and "Rules to follow", with a few lines under each: the stack, how to run and test it, and the rules that are not plain from the code.
        Save it as Markdown with: tavlane project-edit \(key) --notes "<the text>"
        This replaces the project's notes, so keep what is still true of them.
        """
    }

    /// A path as people write it: `~` for the home folder.
    static func shortPath(_ path: String, home: String = NSHomeDirectory()) -> String {
        let path = path.count > 1 && path.hasSuffix("/") ? String(path.dropLast()) : path
        return path == home || path.hasPrefix(home + "/") ? "~" + path.dropFirst(home.count) : path
    }
}
