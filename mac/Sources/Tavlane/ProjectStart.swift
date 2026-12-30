import Foundation
import TavlaneCore

/// The core's answer about a folder: the working tree it is in, and the project linked to it already.
nonisolated struct ProjectFolder: Decodable, Sendable {
    let path: String
    let linkedTo: String?
}

/// What the New project page says about the folder in its field.
nonisolated struct FolderLook: Sendable {
    var problem = ""
    var linkedTo: String?
    var hasReadme = false
}

/// The file to start from, read and checked but not brought in yet. `projects` is 0 for a list of tasks for the new project.
nonisolated struct DraftFile: Sendable {
    let says: String
    let content: String
    let projects: Int
    let tasks: Int
}

/// What the New project page reads, without a view. The rules of `ProjectStart` in the Windows app
/// (`NewProjectDraft.cs`), with its tests: change both.
nonisolated enum ProjectStart {
    private static let readmeLimit = 600
    private static let skipped = #"^\s*(#{1,6}(\s|$)|<|!\[|\[!\[|\[[^\]]+\]:|---|===|\*\*\*|```)"#

    /// `~/code/notes`, as the page writes it, with the home folder's own path.
    static func full(_ folder: String, home: String = NSHomeDirectory()) -> String {
        let path = folder.trimmingCharacters(in: .whitespacesAndNewlines)
        return path == "~" || path.hasPrefix("~/") ? home + path.dropFirst() : path
    }

    /// `/Users/ada/field-notes` is "Field notes".
    static func name(of folder: String) -> String {
        let last = folder.split(separator: "/").last ?? ""
        let words = last.split { $0.isWhitespace || "-_.".contains($0) }.joined(separator: " ")
        return words.prefix(1).uppercased() + words.dropFirst()
    }

    /// The first paragraph of a README that says something: not its title, badges, or pictures.
    static func firstLines(_ readme: String) -> String {
        func isQuiet(_ line: Substring) -> Bool {
            line.allSatisfy(\.isWhitespace) || line.range(of: skipped, options: .regularExpression) != nil
        }
        let lines = readme.split(omittingEmptySubsequences: false, whereSeparator: \.isNewline)
        let text = lines.drop(while: isQuiet).prefix { !isQuiet($0) }.map { $0.trimmingCharacters(in: .whitespaces) }.joined(separator: "\n")
        guard text.count > readmeLimit else { return text }
        let start = text.prefix(readmeLimit)
        return start[..<(start.lastIndex(of: " ") ?? start.endIndex)] + "…"
    }

    static func readme(in folder: String) -> String {
        (try? String(contentsOf: URL(filePath: folder).appending(path: "README.md"), encoding: .utf8)).map(firstLines) ?? ""
    }

    /// Asks Git and the disk, which can take a moment: not for the main thread.
    static func look(_ store: ProjectStore, _ folder: String) -> FolderLook {
        do {
            let found: ProjectFolder = try store.call("check_project_folder", ["path": folder])
            let readme = URL(filePath: folder).appending(path: "README.md").path(percentEncoded: false)
            return FolderLook(linkedTo: found.linkedTo, hasReadme: FileManager.default.fileExists(atPath: readme))
        } catch {
            return FolderLook(problem: error.localizedDescription)
        }
    }

    static func read(_ store: ProjectStore, _ file: URL) throws -> DraftFile {
        struct Has: Decodable {
            let projects: Int
            let tasks: Int
        }
        let content = try String(contentsOf: file, encoding: .utf8)
        let has: Has = try store.call("check_import_file", ["content": content])
        func count(_ number: Int, _ noun: String) -> String { "\(number) \(noun)\(number == 1 ? "" : "s")" }
        let own = has.projects > 0 ? count(has.projects, "project") + " and " : ""
        return DraftFile(says: "\(file.lastPathComponent), \(own)\(count(has.tasks, "task"))", content: content, projects: has.projects, tasks: has.tasks)
    }
}

/// The New project page's state. The page shows while there is a `projectDraft`; leaving it keeps what was written
/// for this run of the app, and only Create saves it. While there is no project it can't be left.
extension AppModel {
    func beginNewProject() {
        pager.finishPending(model: self)
        projectBeingEdited = nil
        if !projects.isEmpty { showsArchive = false }
        isShowingProjectList = false
        guard projectDraft == nil else { return }
        projectDraft = keptProject ?? Project(
            id: SpacePager.draftID, name: "", notes: "", archived: false, sortOrder: 0, createdAt: 0,
            key: "", icon: "folder", color: Palette.tokens[projects.count % Palette.tokens.count],
            themeColors: [], themeMode: .auto, themeIntensity: 50, themeGrain: 0)
    }

    /// Back to the page under it.
    func cancelNewProject() {
        guard let draft = projectDraft, !projects.isEmpty else { return }
        keptProject = draft
        closeDraft()
    }

    private func closeDraft() {
        if themeEditorProjectID == SpacePager.draftID { themeEditorProjectID = nil }
        projectDraft = nil
    }

    private func forgetDraft() {
        closeDraft()
        (keptProject, draftKeyEdited, draftFolder, draftImports, draftFile) = (nil, false, "", false, nil)
    }

    /// The key the project will get: the typed one, or a free one made from the name.
    var draftKey: String {
        guard let draft = projectDraft else { return "" }
        if draftKeyEdited { return draft.key.uppercased() }
        guard !draft.name.trimmingCharacters(in: .whitespaces).isEmpty else { return "" }
        return (try? store.call("suggest_project_key", ["name": draft.name])) ?? ""
    }

    /// Why the typed key can't be used, in the core's words.
    func draftKeyProblem() -> String? {
        guard draftKeyEdited, let draft = projectDraft else { return nil }
        do {
            try store.run("check_project_key", ["key": draft.key.uppercased()])
            return nil
        } catch {
            return error.userMessage
        }
    }

    /// The folders used last, then the ones other projects are linked to; five at most.
    func recentFolders() -> [String] {
        let linked = projects.compactMap { project in (try? store.projectRepository(projectId: project.id)) ?? nil }
        var seen: Set<String> = []
        return Array(((defaults.stringArray(forKey: SettingKey.recentFolders) ?? []) + linked).filter { seen.insert($0).inserted }.prefix(5))
    }

    /// Makes the project with its notes, its folder, and the tasks of a chosen file, all of it or nothing, and opens its
    /// Overview. Returns why it could not.
    func createDraftProject() async -> String? {
        guard let draft = projectDraft else { return nil }
        let file = draftImports ? draftFile : nil
        if let file, file.projects > 0 {
            // An export brings its own projects; the form isn't used.
            let had = Set(projects.map(\.id))
            guard let summary = importJSON(file.content, mode: .merge) else { return "" }
            forgetDraft()
            destination = projects.first { !had.contains($0.id) }.map { .project($0.id) } ?? .home
            happened("import-complete", "Imported \(counted(summary.projects, "project")) and \(counted(summary.tasks, "task"))")
            return nil
        }
        let mode = switch draft.themeMode {
        case .auto: "auto"
        case .light: "light"
        case .dark: "dark"
        }
        let new: [String: any Sendable] = [
            "name": draft.name, "key": draftKeyEdited ? draft.key.uppercased() : "", "icon": draft.icon, "color": draft.color,
            "theme_colors": draft.themeColors, "theme_mode": mode, "theme_intensity": Int(draft.themeIntensity), "theme_grain": Int(draft.themeGrain),
        ]
        let (store, notes, folder) = (store, draft.notes, ProjectStart.full(draftFolder))
        let made = await Task.detached { () -> Result<String, any Error> in
            Result {
                let project: Project = try store.call("start_project", ["draft": new, "notes": notes, "folder": folder])
                guard let file else { return project.id }
                do {
                    try store.run("import_external", ["project_id": project.id, "content": file.content])
                } catch {
                    try? store.deleteProject(id: project.id)
                    throw error
                }
                return project.id
            }
        }.value
        switch made {
        case .failure(let error): return error.userMessage
        case .success(let id):
            if !folder.isEmpty { defaults.set(Array(([folder] + recentFolders().filter { $0 != folder }).prefix(5)), forKey: SettingKey.recentFolders) }
            defaults.set(id, forKey: SettingKey.accessCard)
            openStarted(id, .overview)
            if let file { happened("import-complete", "Imported \(counted(file.tasks, "task"))") }
            return nil
        }
    }

    private func openStarted(_ id: String, _ tab: ProjectTab) {
        pager.finishPending(model: self)
        reload()
        forgetDraft()
        destination = .project(id)
        projectTab = tab
    }

    /// A project to look around in, for someone who has none yet. It is deleted like any other.
    func addSampleProject() {
        if let id = attempt({ try SampleProject.fill(store) }) { openStarted(id, .workItems) }
    }
}

/// The Windows app's sample project (`SeedData.Sample`).
private enum SampleProject {
    /// A task: its lane, title, priority, days until it is due, label, module, and kind.
    private static let tasks: [(Int, String, Priority, Int?, String, String, TaskKind)] = [
        (0, "Dark mode for the blog", .noPriority, nil, "Design", "Blog", .feature),
        (0, "Newsletter sign-up form", .low, nil, "", "Blog", .feature),
        (0, "Write a post about the move to Rust", .noPriority, 12, "Content", "Blog", .task),
        (1, "Fix the HTTPS redirect loop", .urgent, -2, "Bug", "Launch", .bug),
        (1, "Draft three case studies for the portfolio", .medium, 5, "Content", "Portfolio", .task),
        (1, "Compress hero images", .low, nil, "", "Launch", .improvement),
        (2, "Write the About page", .high, 0, "Content", "Launch", .task),
        (4, "Pick a font pairing", .noPriority, nil, "Design", "Launch", .task),
        (4, "Sketch the homepage layout", .noPriority, nil, "Design", "Launch", .feature),
    ]

    static func fill(_ store: ProjectStore) throws -> String {
        let new: [String: Any] = [
            "name": "Sample", "key": "", "icon": "globe", "color": "blue", "theme_colors": [String](), "theme_mode": "auto",
            "theme_intensity": 50, "theme_grain": 0,
        ]
        let notes = "A project to look around in. Change anything, and delete it when you have seen enough."
        let project: Project = try store.call("start_project", ["draft": new, "notes": notes, "folder": ""])
        var labels: [String: String] = [:]
        for (name, color) in [("Design", "pink"), ("Bug", "red"), ("Content", "teal")] {
            labels[name] = try store.createLabel(projectId: project.id, name: name, color: color).id
        }
        var modules: [String: String] = [:]
        for (name, about) in [
            ("Launch", "Everything the site needs before it goes public."), ("Portfolio", "Case studies and project pages."),
            ("Blog", "Posts, RSS, and the newsletter."),
        ] {
            modules[name] = try store.createModule(projectId: project.id, name: name, description: about).id
        }
        // Backlog, To Do, In Progress, Review, Done.
        let lanes = try store.lanes(projectId: project.id)
        for (lane, title, priority, due, label, module, kind) in tasks {
            var task = try store.createTask(laneId: lanes[lane].id, title: title, atTop: false)
            task.priority = priority
            task.kind = kind
            task.dueDate = due.map { Day.string(daysFromToday: $0) }
            task.moduleId = modules[module]
            task = try store.updateTask(task: task)
            if let label = labels[label] { _ = try store.setTaskLabels(taskId: task.id, labelIds: [label]) }
        }
        return project.id
    }
}
