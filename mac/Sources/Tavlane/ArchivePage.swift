import SwiftUI
import TavlaneCore

nonisolated enum ArchivedKind: String, Decodable { case project, task, canvas, prototype }

/// What the Archive page shows.
enum ArchiveFilter: String, CaseIterable, Identifiable {
    case everything, projects, tasks, designs

    var id: Self { self }
    var title: String { rawValue.capitalized }
    var kinds: [String] {
        switch self {
        case .everything: []
        case .projects: ["project"]
        case .tasks: ["task"]
        case .designs: ["canvas", "prototype"]
        }
    }
}

/// One thing that was put away, as the core lists it (`archive`).
nonisolated struct ArchivedItem: Decodable, Identifiable, Equatable {
    let kind: ArchivedKind
    let id: String
    /// `WEB-12`, `WEB-C1`, `WEB-P3`, or a project's `WEB`.
    let key: String
    let name: String
    let projectId: String
    let projectName: String
    let projectArchived: Bool
    let archivedAt: Int64
    let status: TaskStatus?
    let tasks: Int
    /// It belongs to another project than the open one.
    let elsewhere: Bool

    /// What a message calls it: its id, or a project's name.
    var called: String { kind == .project ? name : key }
    var ref: [String: String] { ["kind": kind.rawValue, "id": id] }

    @MainActor private var date: String { Day.label(for: Day.string(from: Date(timeIntervalSince1970: Double(archivedAt) / 1000))) }

    /// What the row says at its end: "Project, 14 tasks, Nov 30", "Prototype, Dec 9", "Dec 18".
    @MainActor var fact: String {
        let what = switch kind {
        case .project: "Project, \(counted(tasks, "task"))"
        case .canvas: "Design page"
        case .prototype: "Prototype"
        case .task: ""
        }
        return [what, elsewhere ? projectName : "", date].filter { !$0.isEmpty }.joined(separator: ", ")
    }

    /// "Archived today", "Archived on Dec 18".
    @MainActor var since: String {
        ["Today", "Yesterday"].contains(date) ? "Archived \(date.lowercased())" : "Archived on \(date)"
    }
}

/// One page of the list; `total` counts all pages.
nonisolated struct ArchiveList: Decodable {
    var total = 0
    var items: [ArchivedItem] = []
}

nonisolated private struct RestoredItem: Decodable {
    let id: String
    let lane: String
}

extension AppModel {
    /// The Archive lies over the page it was opened from, as a project's settings do.
    func openArchive(_ filter: ArchiveFilter = .everything) {
        closePagesOver()
        isShowingProjectList = false
        archiveFilter = filter
        showsArchive = true
    }

    /// `limit` items from `offset` on, the open project's before the others'.
    func archive(_ text: String, offset: Int, limit: Int) -> ArchiveList {
        var arguments: [String: Any] = ["kinds": archiveFilter.kinds, "text": text, "limit": limit, "offset": offset]
        arguments["project_id"] = spaceID
        return attempt { try store.call("archive", arguments) } ?? ArchiveList()
    }

    /// Brings items back, all or none, and says where they are, with Open and Undo.
    func restoreArchived(_ items: [ArchivedItem]) {
        guard let item = items.first,
              let restored: [RestoredItem] = attempt({ try store.call("restore_archived", ["items": items.map(\.ref)]) }) else { return }
        // New project had the window while there was no project to show.
        let isFirst = projects.isEmpty
        reload()
        if isFirst { cancelNewProject() }
        let one = switch item.kind {
        case .project: "\(item.name) is back"
        case .task: "\(item.key) is back in \(restored.first?.lane ?? "its column")"
        case .canvas, .prototype: "\(item.key) is back in Design"
        }
        let said = items.count > 1 ? "\(items.count) items are back" : one
        // Back in a project that is put away itself: nobody sees it until the project is back too.
        let hidden = Set(items.filter { $0.kind != .project && project(withID: $0.projectId) == nil }.map(\.projectId))
        var buttons: [ToastButton] = []
        var text = ""
        if let id = hidden.first, let name = items.first(where: { $0.projectId == id })?.projectName {
            if hidden.count == 1 {
                text = "\(name) is archived too, so it doesn't show yet."
                buttons.append(ToastButton(title: "Restore \(name)") { [self] in
                    attempt { try store.run("restore_archived", ["items": [["kind": "project", "id": id]]]) }
                    reload()
                })
            } else {
                text = "Some are in projects that are archived too, so they don't show yet."
            }
        } else if items.count == 1 {
            buttons.append(ToastButton(title: "Open") { [self] in openRestored(item) })
        }
        happened("archive-restored", said, text: text, buttons: buttons, stays: hidden.count == 1 ? 10 : 5) { [self] in putAway(items) }
    }

    /// The Undo of a restore.
    private func putAway(_ items: [ArchivedItem]) {
        attempt {
            let tasks = items.filter { $0.kind == .task }.map(\.id)
            if !tasks.isEmpty { try store.run("set_tasks_archived", ["ids": tasks, "archived": true]) }
            for item in items {
                switch item.kind {
                case .task: break
                case .canvas: let _: Ignored = try store.canvas("archive_canvas", ["canvas": item.id])
                case .prototype: try store.run("set_prototype_archived", ["id": item.id, "archived": true])
                case .project: _ = try store.setProjectArchived(id: item.id, archived: true)
                }
            }
        }
        reload()
    }

    private func openRestored(_ item: ArchivedItem) {
        // The project may be the open one already, which closes nothing.
        closePagesOver()
        switch item.kind {
        case .project: destination = .project(item.id)
        case .task: if let task = (try? store.task(id: item.id)) ?? nil { open(task) }
        case .canvas, .prototype: openDesign(item.key, project: item.projectId)
        }
    }

    /// Asks, then deletes for good. A project is deleted by itself, with its key.
    func deleteArchived(_ items: [ArchivedItem]) {
        guard let item = items.first else { return }
        if items.contains(where: { $0.kind == .project }) {
            guard items.count == 1 else {
                errorMessage = "Delete a project by itself: it asks for the project's key."
                return
            }
            projectPendingDeletion = allProjects().first { $0.id == item.id }
            return
        }
        let names = items.prefix(6).map(\.key).joined(separator: ", ") + (items.count > 6 ? " and \(items.count - 6) more" : "")
        question = Question(
            title: items.count == 1 ? "Delete \(item.key) for ever?" : "Delete \(items.count) items for ever?",
            text: (items.count == 1 ? "Its history and files go too." : "\(names). Their history and files go too.") + " This cannot be undone.",
            button: "Delete for ever"
        ) { [self] in
            let deleted = attempt { try store.run("delete_archived", ["items": items.map(\.ref)]) } != nil
            reload()
            if deleted { happened("archive-deleted", items.count == 1 ? "\(item.called) is deleted" : "\(items.count) items are deleted") }
        }
    }
}

/// Everything put away, in one list: read 100 rows at a time as they come near the view. Opening an item shows
/// it for reading in the list's place: nothing can be changed until it is restored.
struct ArchivePage: View {
    @Bindable var model: AppModel
    @ViewState private var list = ArchiveList()
    @ViewState private var query = ""
    @ViewState private var asked = ""
    @ViewState private var chosen: Set<String> = []
    @ViewState private var anchor: String?
    /// The row the keyboard is on.
    @ViewState private var current: String?
    @ViewState private var hovered: String?
    @ViewState private var reading: ArchivedItem?
    @FocusState private var isOnList: Bool
    @FocusState private var isSearching: Bool

    private static let page = 100

    private struct Asked: Equatable {
        let query: String
        let filter: ArchiveFilter
        let revision: UInt64
    }

    private var items: [ArchivedItem] { list.items }
    private var picked: [ArchivedItem] { items.filter { chosen.contains($0.id) } }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Button(action: back) { Image(systemName: "chevron.left") }.iconControl("Back (Escape)")
                Text("Archive").font(Typo.strong).accessibilityAddTraits(.isHeader)
                Spacer()
                // A search is worth its place above 20 rows.
                if !asked.isEmpty || isSearching || list.total > 20 {
                    TextField("Search the archive", text: $query)
                        .textFieldStyle(.plain)
                        .focused($isSearching)
                        .padding(.horizontal, 10)
                        .frame(width: 220, height: 28)
                        .fieldFrame(isFocused: isSearching)
                }
                Picker("Show", selection: $model.archiveFilter) { ForEach(ArchiveFilter.allCases) { Text($0.title).tag($0) } }
                    .labelsHidden()
                    .fixedSize()
            }
            .pageBar()
            if let reading {
                ArchiveReader(model: model, item: reading) { self.reading = nil }
                    .id(reading.id)
                    .transition(.pageEnter)
            } else {
                rows
            }
        }
        .animation(Motion.enter, value: reading?.id)
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .background(Tone.page)
        .onExitCommand(perform: back)
        .task(id: Asked(query: query, filter: model.archiveFilter, revision: model.storeRevision)) {
            if query != asked {
                try? await Task.sleep(for: .milliseconds(120))
                if Task.isCancelled { return }
            }
            read()
        }
        .onChange(of: model.archiveFilter) { (chosen, reading) = ([], nil) }
        .onAppear { isOnList = true }
    }

    /// One step out: the item that is read, the chosen rows, the search, then the page.
    private func back() {
        if reading != nil {
            reading = nil
            isOnList = true
        } else if !chosen.isEmpty {
            chosen = []
        } else if !query.isEmpty {
            query = ""
        } else {
            model.showsArchive = false
        }
    }

    /// Reads the list again, as far as it was read.
    private func read() {
        let isOther = asked != query.trimmingCharacters(in: .whitespaces)
        asked = query.trimmingCharacters(in: .whitespaces)
        let new = model.archive(asked, offset: 0, limit: max(Self.page, isOther ? 0 : items.count))
        withAnimation(Motion.makeRoom) { list = new }
        chosen.formIntersection(new.items.map(\.id))
        if !new.items.contains(where: { $0.id == current }) { current = new.items.first?.id }
        if let reading, !new.items.contains(where: { $0.id == reading.id }) { self.reading = nil }
    }

    /// The next hundred, once the view is near the end of what was read.
    private func near(_ item: ArchivedItem) {
        guard items.count < list.total, items.suffix(20).contains(where: { $0.id == item.id }) else { return }
        let more = model.archive(asked, offset: items.count, limit: Self.page)
        list.total = more.total
        list.items += more.items.filter { new in !items.contains { $0.id == new.id } }
    }

    // MARK: Rows

    private var rows: some View {
        // As wide as the longest id, so names line up.
        let width = max(56, 7.4 * CGFloat(items.map(\.key.count).max() ?? 0))
        let firstElsewhere = items.firstIndex(where: \.elsewhere)
        return ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    Text("Hidden from every view. Agents see it only when they ask for the archive.")
                        .foregroundStyle(Tone.text2)
                        .padding(.horizontal, 12)
                        .padding(.bottom, 16)
                    if items.isEmpty {
                        Group {
                            if asked.isEmpty {
                                EmptyState(symbol: "archivebox", line: "Nothing here", help: "Archive a task or project and it waits here until you want it back.") {}
                            } else {
                                EmptyState(symbol: "magnifyingglass", line: "Nothing in the archive matches “\(asked)”", help: "Try another word, or fewer of them.") {}
                            }
                        }
                        .padding(.top, 100)
                    }
                    LazyVStack(alignment: .leading, spacing: 0) {
                        ForEach(Array(items.enumerated()), id: \.element.id) { index, item in
                            if index == firstElsewhere, index > 0 {
                                Text("Other projects").font(Typo.textStrong).foregroundStyle(Tone.text2).padding(.horizontal, 12).padding(.top, 20).padding(.bottom, 6)
                            }
                            row(item, width).id(item.id).onAppear { near(item) }.transition(.opacity)
                        }
                    }
                }
                .frame(maxWidth: 880)
                .padding(.vertical, 28)
                .padding(.horizontal, 24)
                .frame(maxWidth: .infinity)
            }
            .focusable()
            .focusEffectDisabled()
            .focused($isOnList)
            .onKeyPress(phases: [.down, .repeat]) { key($0, proxy) }
        }
        .overlay(alignment: .bottom) {
            if !chosen.isEmpty {
                HStack(spacing: 4) {
                    Text("\(chosen.count) selected").font(Typo.textStrong).padding(.trailing, 10)
                    Button("Restore") { model.restoreArchived(picked) }.control(.quiet)
                    Button("Delete for ever") { model.deleteArchived(picked) }.control(.quiet)
                    Button { chosen = [] } label: { Image(systemName: "xmark") }.iconControl("Clear the selection (Escape)")
                }
                .padding(.leading, 14)
                .padding([.vertical, .trailing], 6)
                .overlaySurface()
                .padding(16)
                .transition(.opacity)
            }
        }
        .animation(Motion.curve(0.12), value: chosen.isEmpty)
    }

    private func row(_ item: ArchivedItem, _ width: CGFloat) -> some View {
        let isChosen = chosen.contains(item.id)
        let isCurrent = isOnList && current == item.id
        let showsActions = hovered == item.id || isCurrent
        return HStack(spacing: 10) {
            Group {
                switch item.kind {
                case .task: StatusIcon(status: item.status ?? .todo)
                case .project: Image(systemName: "folder").foregroundStyle(Tone.text2)
                case .canvas: Image(systemName: "point.3.connected.trianglepath.dotted").foregroundStyle(Tone.text2)
                case .prototype: Image(systemName: "macwindow").foregroundStyle(Tone.text2)
                }
            }
            .frame(width: 18)
            Text(item.key).foregroundStyle(Tone.text2).monospacedDigit().frame(width: width, alignment: .leading)
            Text(item.name)
            Spacer(minLength: 8)
            Text(item.fact).font(Typo.small).foregroundStyle(Tone.text3)
            Button("Restore") { model.restoreArchived([item]) }.control(.quiet).accessibilityLabel("Restore \(item.called)")
            Button { model.deleteArchived([item]) } label: { Image(systemName: "trash") }
                .iconControl("Delete \(item.called) for ever")
                .opacity(showsActions ? 1 : 0)
        }
        .lineLimit(1)
        .padding(.leading, 12)
        .padding(.trailing, 6)
        .frame(height: 44)
        .background(isChosen ? Tone.selected : showsActions ? Tone.hover : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
        .contentShape(Rectangle())
        .onHover { if $0 { hovered = item.id } else if hovered == item.id { hovered = nil } }
        .onTapGesture { click(item) }
        .contextMenu {
            Button("Open") { reading = item }
            Button("Restore") { model.restoreArchived([item]) }
            Divider()
            Button("Delete for ever…", role: .destructive) { model.deleteArchived([item]) }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("\(item.key) \(item.name), \(item.fact)")
        .accessibilityAddTraits(isChosen ? .isSelected : [])
        .accessibilityAction(named: "Open") { reading = item }
    }

    private func click(_ item: ArchivedItem) {
        isOnList = true
        current = item.id
        let flags = NSEvent.modifierFlags
        if flags.contains(.shift) || flags.contains(.command) {
            choose(item, range: flags.contains(.shift))
        } else {
            reading = item
        }
    }

    private func choose(_ item: ArchivedItem, range: Bool) {
        if range, let from = items.firstIndex(where: { $0.id == anchor }), let to = items.firstIndex(where: { $0.id == item.id }) {
            chosen.formUnion(items[min(from, to)...max(from, to)].map(\.id))
            return
        }
        if chosen.remove(item.id) == nil { chosen.insert(item.id) }
        anchor = item.id
    }

    private func key(_ press: KeyPress, _ proxy: ScrollViewProxy) -> KeyPress.Result {
        guard let index = items.firstIndex(where: { $0.id == current }) else { return .ignored }
        let item = items[index]
        let isShifted = press.modifiers.contains(.shift)
        switch press.key {
        case .upArrow, .downArrow:
            let to = index + (press.key == .upArrow ? -1 : 1)
            guard items.indices.contains(to) else { return .handled }
            if isShifted {
                if anchor == nil || chosen.isEmpty { choose(item, range: false) }
                choose(items[to], range: true)
            }
            current = items[to].id
            proxy.scrollTo(items[to].id)
        case .return: reading = item
        case .space: choose(item, range: false)
        case .delete, .deleteForward: model.deleteArchived(chosen.isEmpty ? [item] : picked)
        case "r" where press.modifiers.isEmpty: model.restoreArchived(chosen.isEmpty ? [item] : picked)
        default: return .ignored
        }
        return .handled
    }
}

/// An archived item, for reading.
private struct ArchiveReader: View {
    let model: AppModel
    let item: ArchivedItem
    let close: () -> Void
    @ViewState private var facts = ""
    @ViewState private var text = ""
    @ViewState private var howToTest = ""
    @ViewState private var pictures: [TaskPicture] = []

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 8) {
                    Button(action: close) { Image(systemName: "chevron.left") }.iconControl("Back to the archive (Escape)")
                    Text(item.since).foregroundStyle(Tone.text2)
                    Spacer()
                    Button("Restore") { model.restoreArchived([item]) }.control(.primary)
                }
                .padding(6)
                .surface(Tone.sunk, corner: 8)
                .padding(.bottom, 12)
                Text(item.kind == .project ? item.key : "\(item.key), \(item.projectName)").font(Typo.small).foregroundStyle(Tone.text2)
                Text(item.name).title().textSelection(.enabled)
                if !facts.isEmpty { Text(facts).foregroundStyle(Tone.text2) }
                if item.kind == .prototype, let picture = NSImage(contentsOf: SheetView.pictureFile(item.id)) {
                    Image(nsImage: picture).resizable().scaledToFit()
                        .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                        .accessibilityLabel("Picture of \(item.name)")
                }
                words(text)
                ForEach(pictures) { picture in
                    if let image = NSImage(contentsOfFile: picture.path) {
                        Image(nsImage: image).resizable().scaledToFit().frame(maxHeight: 480, alignment: .leading).accessibilityLabel("Picture")
                    }
                }
                if !howToTest.isEmpty {
                    Text("How to test").font(Typo.strong).padding(.top, 16)
                    words(howToTest)
                }
            }
            .frame(maxWidth: 640, alignment: .leading)
            .padding(.vertical, 28)
            .padding(.horizontal, 24)
            .frame(maxWidth: .infinity)
        }
        .onAppear(perform: read)
    }

    @ViewBuilder
    private func words(_ text: String) -> some View {
        if !text.isEmpty { MarkdownEditor(text: .constant(text), isReadOnly: true).padding(.top, 8) }
    }

    private func read() {
        switch item.kind {
        case .task:
            guard let task = (try? model.store.task(id: item.id)) ?? nil else { return }
            let lane = (try? model.store.lanes(projectId: task.projectId))?.first { $0.id == task.laneId }?.name
            let module = (try? model.store.modules(projectId: task.projectId))?.first { $0.id == task.moduleId }?.name
            let labels = ((try? model.store.labels(projectId: task.projectId)) ?? []).filter { task.labelIds.contains($0.id) }.map(\.name)
            let priority = task.priority == .noPriority ? nil : "\(task.priority.title) priority"
            facts = ([lane, priority, task.dueDate.map(Day.label(for:)), module].compactMap(\.self) + labels).joined(separator: ", ")
            (text, howToTest, pictures) = (task.notes, task.howToTest, model.pictures(of: task))
        case .prototype:
            let all: [Prototype] = (try? model.store.call("prototypes", ["project_id": item.projectId, "archived": true])) ?? []
            if let version = all.first(where: { $0.id == item.id })?.version { facts = "Version \(version)" }
        case .canvas, .project:
            // ponytail: a design page is read as its outline, tables, and comments; draw it once an archived page can be opened locked.
            let except: Set<String> = item.kind == .canvas ? ["brief"] : ["repo"]
            let markdown = model.handOff(HandOffRequest(id: item.key), except: except, full: item.kind == .canvas)?.markdown ?? ""
            // The text's own first heading is the title above it.
            text = markdown.components(separatedBy: "\n").drop { $0.hasPrefix("# ") }.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
        }
    }
}
