import Foundation
import TavlaneCore

// What ⌘K shows and which row is chosen, without a view. The rules of `PaletteSearch.cs` in the Windows app,
// with its tests: change both.

/// How well a text matches, as the core ranks it (`search.rs`).
nonisolated enum SearchRank {
    static let exact = 0, starts = 1, wordStarts = 2, inTitle = 3, elsewhere = 4

    private static func find(_ word: String, in text: String, from: String.Index? = nil) -> Range<String.Index>? {
        text.range(of: word, options: .caseInsensitive, range: (from ?? text.startIndex)..<text.endIndex)
    }

    /// Nil when a word is found nowhere. `narrows` is where a word only picks the project: such a word counts for
    /// nothing, and one word has to hit the thing itself.
    static func of(
        _ text: String, _ words: [String], _ title: String, id: String = "", narrows: (String) -> Bool = { _ in false },
        elsewhere: (String) -> Bool = { _ in false }
    ) -> Int? {
        if words.isEmpty { return Self.elsewhere }
        if !id.isEmpty, id.caseInsensitiveCompare(text) == .orderedSame { return exact }
        let options: String.CompareOptions = [.caseInsensitive, .anchored]
        if title.range(of: text, options: options) != nil || text.contains("-") && id.range(of: text, options: options) != nil { return starts }
        var best = -1
        for word in words {
            if find(word, in: title) != nil {
                best = max(best, wordStart(title, word) != nil ? wordStarts : inTitle)
            } else if word.contains("-") && find(word, in: id) != nil || elsewhere(word) {
                best = Self.elsewhere
            } else if !narrows(word) {
                return nil
            }
        }
        return best < 0 ? nil : best
    }

    /// The first place where the word begins a word of the title.
    private static func wordStart(_ title: String, _ word: String) -> Range<String.Index>? {
        var from = title.startIndex
        while let found = find(word, in: title, from: from) {
            if found.lowerBound == title.startIndex { return found }
            let before = title[title.index(before: found.lowerBound)]
            if !before.isLetter && !before.isNumber { return found }
            from = title.index(after: found.lowerBound)
        }
        return nil
    }

    /// The title in pieces, the letters the words matched marked.
    static func pieces(_ title: String, _ words: [String]) -> [(text: String, matched: Bool)] {
        let found = words.compactMap { wordStart(title, $0) ?? find($0, in: title) }
        var pieces: [(text: String, matched: Bool)] = []
        for at in title.indices {
            let matched = found.contains { $0.contains(at) }
            if pieces.last?.matched == matched {
                pieces[pieces.count - 1].text.append(title[at])
            } else {
                pieces.append((String(title[at]), matched))
            }
        }
        return pieces
    }
}

/// Something that was opened, so ⌘K can offer it again. It keeps its name: another project's things aren't loaded.
struct RecentItem: Codable, Equatable {
    enum Kind: String, Codable { case task, design, project, command }

    let kind: Kind
    let id: String
    let projectID: String
    let title: String
}

/// One row of ⌘K.
struct Found: Identifiable {
    enum Target {
        case task(TaskItem)
        /// A design page (`WEB-C1`) or a prototype (`WEB-P3`) and its project.
        case design(String, String)
        case project(Project)
        case module(Module)
        case label(TaskLabel)
        case command(PaletteCommand)
        case setting(SettingEntry)
        case showAll, add
    }

    let id: String
    var group: String
    let title: String
    var fact = ""
    let target: Target
    var rank = SearchRank.elsewhere
    var isDone = false
    var at: Int64 = 0
}

/// What the core found that isn't loaded: read off the main thread.
nonisolated struct FarAnswer: Sendable {
    var results = SearchResults(projects: [], tasks: [], modules: [])
    var pages: [CanvasInfo] = []
    /// With their projects.
    var prototypes: [(prototype: Prototype, project: Project)] = []
}

/// What is loaded answers in the same frame as the key press; `take` adds the core's answer under it.
@Observable
final class PaletteSearch {
    static let perGroup = 5, inAll = 12
    // ponytail: past this many loaded tasks their notes are left to the core's index.
    private static let notesLimit = 10_000
    private static let groups = ["Tasks", "Design", "Commands", "Projects", "Modules", "Settings"]

    @ObservationIgnored private let model: AppModel
    @ObservationIgnored private var commands: [PaletteCommand] = []
    @ObservationIgnored private var prototypes: [Prototype] = []
    @ObservationIgnored private var near: [Found] = []
    @ObservationIgnored private var hasMoreTasks = false
    @ObservationIgnored private var personMoved = false

    private(set) var text = ""
    private(set) var words: [String] = []
    /// `>`, `#`, `@`, or none.
    private(set) var scope: Character?
    private(set) var step: PaletteCommand?
    private(set) var rows: [Found] = []
    private(set) var chosen: String?
    /// The core has not answered for this text yet.
    private(set) var waits = false

    init(_ model: AppModel) { self.model = model }

    var current: Found? { rows.first { $0.id == chosen } }

    func open(_ text: String) {
        commands = PaletteCommand.available(in: model)
        prototypes = model.selectedProject.flatMap { try? model.store.call("prototypes", ["project_id": $0.id]) } ?? []
        (step, chosen, personMoved) = (nil, nil, false)
        type(text)
    }

    func type(_ typed: String) {
        text = typed.trimmingCharacters(in: .whitespaces)
        scope = nil
        if step == nil, let first = text.first, ">#@".contains(first) {
            scope = first
            text = text.dropFirst().trimmingCharacters(in: .whitespaces)
        }
        words = text.lowercased().split(whereSeparator: \.isWhitespace).map(String.init)
        near = step != nil ? choices() : scope == nil && words.isEmpty ? before() : loaded()
        // The core knows nothing more of commands and choices, or before there is something to look for.
        waits = step == nil && scope != ">" && (!words.isEmpty || scope == "@")
        show([])
    }

    /// The question for the core, as it is asked; nil when there is none.
    var question: String? { waits ? (scope == "@" ? "@" + text : text) : nil }

    /// Reads what isn't loaded. Runs on any thread.
    nonisolated static func ask(_ store: ProjectStore, _ question: String, _ projects: [Project]) -> FarAnswer {
        var answer = FarAnswer()
        // More than is shown: the open project's own are among them, and are shown already.
        if let results = try? store.search(query: question, limit: 100) { answer.results = results }
        if question.hasPrefix("@") { return answer }
        let words = question.lowercased().split(whereSeparator: \.isWhitespace).map(String.init)
        answer.pages = (try? store.canvas("search_canvases", ["query": question, "limit": "8"])) ?? []
        for project in projects where answer.prototypes.count < 8 {
            let all: [Prototype] = (try? store.call("prototypes", ["project_id": project.id])) ?? []
            answer.prototypes += all.filter { SearchRank.of(question, words, $0.name, id: "\(project.key)-P\($0.number)") != nil }.map { ($0, project) }
        }
        return answer
    }

    /// The core's answer goes under what shows, without moving the chosen row. An answer to an older text is dropped.
    @discardableResult
    func take(_ answer: FarAnswer, for asked: String) -> Bool {
        guard asked == question else { return false }
        waits = false
        let shown = Set(near.map(\.id))
        var far: [Found] = []
        if scope != "#" {
            far += answer.results.tasks.filter { model.project(of: $0) != nil }.map { row($0, rank($0) ?? SearchRank.elsewhere) }
            far += answer.pages.map { row($0, SearchRank.of(text, words, $0.name, id: $0.id) ?? SearchRank.elsewhere) }
            far += answer.prototypes.map { one in
                row(one.prototype, one.project, SearchRank.of(text, words, one.prototype.name, id: "\(one.project.key)-P\(one.prototype.number)") ?? SearchRank.elsewhere)
            }
        }
        if scope != "@" { far += answer.results.modules.map { row($0, SearchRank.of(text, words, $0.name) ?? SearchRank.elsewhere) } }
        far = Self.sorted(far.filter { !shown.contains($0.id) && !isCut($0) })
        if near.isEmpty {
            // With nothing found so far the answer is the list itself, in its own groups.
            near = grouped(far)
            far = []
        }
        show(far)
        return true
    }

    /// A task of the open project that isn't among the shown ones was cut there: the row that shows all of them has it.
    private func isCut(_ row: Found) -> Bool {
        guard hasMoreTasks, case .task(let task) = row.target else { return false }
        return task.projectId == model.selectedProject?.id
    }

    func move(by step: Int) {
        guard !rows.isEmpty else { return }
        let at = rows.firstIndex { $0.id == chosen } ?? -1
        choose(rows[min(max(at + step, 0), rows.count - 1)].id)
    }

    func choose(_ id: String) { (chosen, personMoved) = (id, true) }

    /// A command that asks a second thing: its choices take the list's place.
    func into(_ command: PaletteCommand) {
        (step, chosen, personMoved) = (command, nil, false)
        type("")
    }

    /// Backspace in the empty field: back to the list the choice was opened from. False when there is no step.
    func back() -> Bool {
        guard let from = step else { return false }
        step = nil
        type("")
        if rows.contains(where: { $0.id == "a-" + from.id }) { choose("a-" + from.id) }
        return true
    }

    /// What ⌘Return hands off for a row; nil for the ones that can't be.
    func handOff(_ row: Found?) -> String? {
        switch row?.target {
        case .task(let task): model.identifier(of: task)
        case .design(let id, _): id
        case .project(let project): project.key
        default: nil
        }
    }

    private func show(_ far: [Found]) {
        var rows = Array(near.prefix(Self.inAll))
        if !far.isEmpty {
            // Room for some of the core's answer, whatever is loaded; the chosen row is never cut.
            let keep = max(min(rows.count, Self.inAll - min(far.count, 3)), (rows.firstIndex { $0.id == chosen } ?? -1) + 1)
            rows = Array(rows.prefix(keep)) + far.prefix(min(Self.perGroup, Self.inAll - keep)).map { row in
                var row = row
                row.group = "Also found"
                return row
            }
        }
        if hasMoreTasks, step == nil { rows.append(Found(id: "all-tasks", group: "", title: "Show all tasks", fact: "In the List", target: .showAll)) }
        if rows.isEmpty, !waits, step == nil, scope == nil, !words.isEmpty, model.spaceProject != nil {
            rows.append(Found(id: "add-task", group: "", title: "Nothing found. Add a task named “\(text)”", target: .add))
        }
        self.rows = rows
        if !personMoved || !rows.contains(where: { $0.id == chosen }) { (chosen, personMoved) = (rows.first?.id, false) }
    }

    private func choices() -> [Found] {
        hasMoreTasks = false
        guard let step, let choices = step.choices else { return [] }
        let ranked: [(PaletteCommand, Int)] = choices(model).compactMap { choice in
            let rank = words.isEmpty ? SearchRank.elsewhere : SearchRank.of(text, words, choice.title, elsewhere: { choice.matches([$0]) })
            return rank.map { (choice, $0) }
        }
        // By place where the rank is equal, since a sort may turn those around.
        return ranked.enumerated().sorted { ($0.element.1, $0.offset) < ($1.element.1, $1.offset) }.map { one in
            Found(id: "a-" + one.element.0.id, group: step.title, title: one.element.0.title, target: .command(one.element.0), rank: one.element.1)
        }
    }

    /// Three tasks, two designs, five commands, and two projects: the last used of each first, then what is next to
    /// do, what was changed last, the commands that fit the page, and the other projects.
    private func before() -> [Found] {
        hasMoreTasks = false
        let open = model.selectedTaskID ?? model.canvases.prototypeID ?? (model.projectTab == .design ? model.canvases.openID : nil)
        let recent = model.recent.filter { $0.id != open && $0.id != model.selectedProject?.id }.compactMap(row)
        func of(_ group: String, _ count: Int, used: Int? = nil, _ others: [Found]) -> [Found] {
            var seen: Set<String> = []
            return Array((recent.filter { $0.group == group }.prefix(used ?? count) + others).filter { seen.insert($0.id).inserted }.prefix(count))
        }
        let tasks = (model.tasks.filter(\.agentSession.holds) + ProjectOverview.next(model.tasks, count: 4)).filter { $0.id != open }
        let fit = PaletteCommand.forPage(model).compactMap { id in commands.first { $0.id == id } }
        return of("Tasks", 3, tasks.map { row($0, 0) })
            + of("Design", 2, designs { _, _ in 0 }.filter { $0.id != "d-" + (open ?? "") }.sorted { $0.at > $1.at })
            // Two that were used, so the ones that fit the page always have their place.
            + of("Commands", Self.perGroup, used: 2, fit.map { row($0, 0) })
            + of("Projects", 2, model.projects.filter { $0.id != model.selectedProject?.id }.prefix(3).map { row($0, 0) })
    }

    private func row(_ item: RecentItem) -> Found? {
        switch item.kind {
        case .command: return commands.first { $0.id == item.id }.map { row($0, 0) }
        case .project: return model.project(withID: item.id).map { row($0, 0) }
        case .task:
            let task = model.tasks.first { $0.id == item.id } ?? (try? model.store.task(id: item.id)) ?? nil
            guard let task, task.archivedAt == nil, model.project(of: task) != nil else { return nil }
            return row(task, 0)
        case .design:
            guard model.project(withID: item.projectID) != nil else { return nil }
            // One of the open project shows as it is now, or not at all when it is gone.
            if item.projectID == model.selectedProject?.id { return designs { _, _ in 0 }.first { $0.id == "d-" + item.id } }
            return Found(id: "d-" + item.id, group: "Design", title: item.title, fact: item.id.contains("-P") ? "Prototype" : "Diagram",
                         target: .design(item.id, item.projectID), rank: 0)
        }
    }

    /// The open project's pages and prototypes, by name and id.
    private func designs(_ rank: (String, String) -> Int?) -> [Found] {
        guard let project = model.selectedProject else { return [] }
        return prototypes.compactMap { one in rank(one.name, "\(project.key)-P\(one.number)").map { row(one, project, $0) } }
            + model.canvases.pages(project).compactMap { page in rank(page.name, page.id).map { row(page, $0) } }
    }

    private func loaded() -> [Found] {
        var rows: [Found] = []
        if scope == nil || scope == "@" {
            rows += (scope == "@" ? model.tasks.filter(\.agentSession.holds) : model.tasks).compactMap { task in rank(task).map { row(task, $0) } }
        }
        if scope == nil {
            rows += designs { SearchRank.of(text, words, $0, id: $1) }
            rows += model.projects.compactMap { project in SearchRank.of(text, words, project.name, id: project.key).map { row(project, $0) } }
            rows += SettingEntry.matching(text).map { entry in
                Found(id: "s-" + entry.id, group: "Settings", title: entry.title, fact: entry.isPane ? "" : entry.location, target: .setting(entry),
                      rank: SearchRank.of(text, words, entry.title, elsewhere: { _ in true }) ?? SearchRank.elsewhere)
            }
        }
        if scope == nil || scope == ">" {
            rows += commands.filter { $0.matches(words) }.map { row($0, SearchRank.of(text, words, $0.title, elsewhere: { _ in true }) ?? SearchRank.elsewhere) }
        }
        if scope == nil || scope == "#" {
            rows += model.modules.filter { !$0.archived }.compactMap { module in
                SearchRank.of(text, words, module.name, elsewhere: { module.description.localizedCaseInsensitiveContains($0) }).map { row(module, $0) }
            }
        }
        if scope == "#" {
            rows += model.labels.compactMap { label in
                SearchRank.of(text, words, label.name).map {
                    Found(id: "l-" + label.id, group: "Labels", title: label.name, fact: "Label", target: .label(label), rank: $0)
                }
            }
        }
        return grouped(Self.sorted(rows))
    }

    /// Five a group and twelve in all. The groups keep their order, tasks first; one where a word only matched inside
    /// another, or outside the title, comes after those with a real match. Takes sorted rows.
    private func grouped(_ rows: [Found]) -> [Found] {
        let limit = scope == nil ? Self.perGroup : Self.inAll
        let groups = Dictionary(grouping: rows, by: \.group)
        hasMoreTasks = scope == nil && model.selectedProject != nil && (groups["Tasks"] ?? []).filter {
            if case .task(let task) = $0.target { task.projectId == model.selectedProject?.id } else { false }
        }.count > limit
        func place(_ group: String) -> (Int, Int) {
            let best = groups[group]?.first?.rank ?? SearchRank.elsewhere
            return (best > SearchRank.wordStarts ? 1 : 0, Self.groups.firstIndex(of: group) ?? Self.groups.count)
        }
        return Array(groups.keys.sorted { place($0) < place($1) }.flatMap { (groups[$0] ?? []).prefix(limit) }.prefix(Self.inAll))
    }

    /// The best match first; among equals open before done, then the newer change.
    private static func sorted(_ rows: [Found]) -> [Found] {
        rows.enumerated().sorted { a, b in
            (a.element.rank, a.element.isDone ? 1 : 0, -a.element.at, a.offset) < (b.element.rank, b.element.isDone ? 1 : 0, -b.element.at, b.offset)
        }.map(\.element)
    }

    private func rank(_ task: TaskItem) -> Int? {
        let project = model.project(of: task)
        let readsNotes = model.tasks.count <= Self.notesLimit
        func has(_ text: String, _ word: String) -> Bool { text.range(of: word, options: .caseInsensitive) != nil }
        return SearchRank.of(
            text, words, task.title, id: model.identifier(of: task),
            narrows: { word in project.map { has($0.name, word) || has($0.key, word) } ?? false },
            elsewhere: { [self] word in
                scope == "@" && has(task.agent, word) || model.labels(of: task).contains { has($0.name, word) }
                    || model.module(of: task).map { has($0.name, word) } ?? false || readsNotes && has(task.notes, word)
            })
    }

    // MARK: Rows

    private func row(_ task: TaskItem, _ rank: Int) -> Found {
        let fact = if task.agentSession == .blocked {
            "\(task.agent) needs you"
        } else if scope == "@" {
            task.agent
        } else if task.status != .done, task.dueDate.map(Day.isOverdue) == true {
            "late"
        } else {
            model.lanes(forProject: task.projectId).first { $0.id == task.laneId }?.name ?? task.status.title
        }
        return Found(id: "t-" + task.id, group: "Tasks", title: task.title, fact: "\(model.identifier(of: task)), \(fact)", target: .task(task), rank: rank,
                     isDone: task.status == .done, at: max(task.createdAt, task.completedAt ?? 0))
    }

    private func row(_ page: CanvasInfo, _ rank: Int) -> Found {
        let project = page.projectId.isEmpty ? model.selectedProject?.id ?? "" : page.projectId
        let mentions = rank == SearchRank.elsewhere && !words.isEmpty ? ", mentions \(text)" : ""
        return Found(id: "d-" + page.id, group: "Design", title: page.name, fact: "Diagram\(mentions)\(of(project))", target: .design(page.id, project),
                     rank: rank, at: page.updatedAt)
    }

    private func row(_ prototype: Prototype, _ project: Project, _ rank: Int) -> Found {
        let id = "\(project.key)-P\(prototype.number)"
        return Found(id: "d-" + id, group: "Design", title: prototype.name, fact: "Prototype, \(prototype.stateTitle.lowercased())\(of(project.id))",
                     target: .design(id, project.id), rank: rank, at: prototype.updatedAt)
    }

    private func row(_ project: Project, _ rank: Int) -> Found {
        let at = model.projects.firstIndex { $0.id == project.id } ?? 9
        return Found(id: "p-" + project.id, group: "Projects", title: project.name, fact: at < 9 ? "⌃\(at + 1)" : project.key, target: .project(project), rank: rank)
    }

    private func row(_ module: Module, _ rank: Int) -> Found {
        Found(id: "m-" + module.id, group: "Modules", title: module.name, fact: "Module\(of(module.projectId))", target: .module(module), rank: rank)
    }

    private func row(_ command: PaletteCommand, _ rank: Int) -> Found {
        Found(id: "a-" + command.id, group: "Commands", title: command.title, fact: command.shortcut ?? "", target: .command(command), rank: rank)
    }

    /// Which project it is in, when that isn't the open one.
    private func of(_ project: String) -> String {
        project == model.selectedProject?.id ? "" : model.project(withID: project).map { ", \($0.name)" } ?? ""
    }
}

extension AppModel {
    /// Keeps what was opened, the last first, for ⌘K to offer before anything is typed.
    func noteOpened(_ kind: RecentItem.Kind, _ id: String, in projectID: String = "", _ title: String) {
        recent.removeAll { $0.id == id }
        recent.insert(RecentItem(kind: kind, id: id, projectID: projectID, title: title), at: 0)
        // More than are shown: some may be gone by then, and the open one isn't offered.
        if recent.count > 24 { recent.removeLast() }
        if let data = try? JSONEncoder().encode(recent) { defaults.set(data, forKey: SettingKey.recentlyOpened) }
    }

    func readRecent() -> [RecentItem] {
        defaults.data(forKey: SettingKey.recentlyOpened).flatMap { try? JSONDecoder().decode([RecentItem].self, from: $0) } ?? []
    }

    /// The open project's List with the text as a filter.
    func showTasks(with text: String) {
        clearFilters()
        textFilter = text
        defaults.set(WorkLayout.list.rawValue, forKey: SettingKey.workLayout)
        projectTab = .workItems
    }

    /// Opens ⌘K with something typed in it already.
    func search(for text: String) {
        isSearching = true
        searchQuery = text
    }
}
