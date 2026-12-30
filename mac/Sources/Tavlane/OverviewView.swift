import AppKit
import SwiftUI
import TavlaneCore

/// The project on one page: what it is, what is next, how far along. Its text is also the brief every AI
/// reads first. The rules are `ProjectOverview`'s.
struct OverviewView: View {
    let model: AppModel
    let project: Project
    @ViewState private var width: CGFloat = 1100
    @ViewState private var repository: String?
    @ViewState private var designs: [Design] = []
    @ViewState private var isGrown = false

    /// A design page or a prototype.
    private struct Design: Identifiable, Equatable {
        let id: String
        let name: String
        let state: String
        let at: Int64
    }

    var body: some View {
        let isWide = width >= 1000
        let summary = ProjectOverview.split(project.notes).summary
        ScrollView {
            HStack(alignment: .top, spacing: 64) {
                VStack(alignment: .leading, spacing: 28) {
                    VStack(alignment: .leading, spacing: 8) {
                        Text(project.name).title()
                        if !summary.isEmpty { Text(summary).reading().foregroundStyle(Tone.text2).frame(maxWidth: 600, alignment: .leading) }
                    }
                    AccessCard(model: model, project: project)
                    next
                    if !isWide { side }
                    ProjectBrief(model: model, project: project, repository: repository)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                if isWide { side.frame(width: 340) }
            }
            .font(Typo.text)
            .foregroundStyle(Tone.text)
            .padding(.vertical, 36)
            .padding(.horizontal, width < 760 ? 24 : 48)
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .onAppear {
            read()
            withAnimation(Motion.curve(0.24)) { isGrown = true }
        }
        .onChange(of: model.storeRevision) { read() }
        .onChange(of: project.id) { read() }
    }

    /// What isn't loaded with the project, read once a change and not while drawing.
    private func read() {
        repository = (try? model.store.projectRepository(projectId: project.id)) ?? nil
        let prototypes: [Prototype] = (try? model.store.call("prototypes", ["project_id": project.id])) ?? []
        let pages = model.canvases.pages(project).map { Design(id: $0.id, name: $0.name, state: "Diagram", at: $0.updatedAt) }
        designs = (pages + prototypes.map { Design(id: "\(project.key)-P\($0.number)", name: $0.name, state: $0.stateTitle, at: $0.updatedAt) })
            .sorted { $0.at > $1.at }
    }

    private func head(_ title: String, _ count: Int = 0, @ViewBuilder _ right: () -> some View) -> some View {
        HStack {
            SectionHead(title: title, count: count)
            Spacer()
            right()
        }
    }

    private var next: some View {
        let next = ProjectOverview.next(model.tasks(forProject: project.id))
        return VStack(alignment: .leading, spacing: 0) {
            head("Next", next.count) { Button("All tasks") { model.showWorkItems() }.control(.quiet) }
            ForEach(next, id: \.id) { task in
                TaskLine(model: model, task: task, isSelected: model.selectedTaskID == task.id) { model.selectedTaskID = task.id }
            }
            if next.isEmpty {
                Text(model.tasks(forProject: project.id).isEmpty ? "No tasks yet." : "Nothing is waiting in To Do.").foregroundStyle(Tone.text3).padding(.vertical, 6)
                Button("New task", systemImage: "plus") { model.beginNewTask() }.control(.quiet)
            }
        }
    }

    // MARK: The side

    private var side: some View {
        VStack(alignment: .leading, spacing: 24) {
            progress
            modules
            VStack(alignment: .leading, spacing: 0) {
                head("Design", designs.count) { if !designs.isEmpty { Button("All") { model.projectTab = .design }.control(.quiet).help("All designs") } }
                ForEach(designs.prefix(2)) { one in
                    HomeLine { model.openDesign(one.id, project: project.id) } content: {
                        Image(systemName: one.state == "Diagram" ? "point.3.connected.trianglepath.dotted" : "macwindow").frame(width: 20)
                        Text(one.name).lineLimit(1)
                        Spacer(minLength: 8)
                        Text(one.state).font(Typo.small).foregroundStyle(Tone.text3)
                    }
                }
                if designs.isEmpty { Button("Add a design", systemImage: "plus") { model.projectTab = .design }.control(.quiet) }
            }
            folder
        }
    }

    private var progress: some View {
        let tasks = model.tasks(forProject: project.id)
        let parts = ProjectOverview.parts(model.lanes(forProject: project.id), tasks)
        let done = tasks.filter { $0.status == .done }.count
        return VStack(alignment: .leading, spacing: 8) {
            head("Progress") { Text(tasks.isEmpty ? "No tasks yet" : "\(done) of \(tasks.count) done").foregroundStyle(Tone.text2) }
            GeometryReader { space in
                let room = max(space.size.width - 3 * CGFloat(max(parts.count - 1, 0)) - 4 * CGFloat(parts.count), 0)
                HStack(spacing: 3) {
                    ForEach(parts) { part in
                        RoundedRectangle(cornerRadius: 2)
                            .fill(ink(part.lane))
                            .frame(width: 4 + room * CGFloat(part.count) / CGFloat(max(tasks.count, 1)))
                            .contentShape(Rectangle().inset(by: -4))
                            .onTapGesture { model.showWorkItems(lane: part.lane) }
                            .help("\(part.lane.name) \(part.count)")
                    }
                    if parts.isEmpty { RoundedRectangle(cornerRadius: 2).fill(Tone.selected) }
                }
                .scaleEffect(x: isGrown ? 1 : 0, anchor: .leading)
            }
            .frame(height: 8)
            .accessibilityHidden(true)
            FlowLayout(spacing: 4) {
                ForEach(parts) { part in
                    Button { model.showWorkItems(lane: part.lane) } label: {
                        HStack(spacing: 6) {
                            Circle().fill(ink(part.lane)).frame(width: 7, height: 7)
                            Text("\(part.lane.name) \(part.count)").font(Typo.small)
                        }
                    }
                    .control(.quiet)
                    .controlSize(.small)
                }
            }
        }
    }

    private func ink(_ lane: Lane) -> Color {
        switch lane.status {
        case .done: Tone.done
        case .doing: model.isLater(lane) ? Tone.review : Tone.inProgress
        case .todo: Tone.text3
        case .backlog: Tone.strongLine
        }
    }

    private var modules: some View {
        let modules = model.modules(forProject: project.id).filter { !$0.archived }
        let byModule = Dictionary(grouping: model.tasks(forProject: project.id), by: { $0.moduleId ?? "" })
        return VStack(alignment: .leading, spacing: 0) {
            head("Modules", modules.count) {}
            ForEach(modules, id: \.id) { module in
                let tasks = byModule[module.id] ?? []
                let done = tasks.filter { $0.status == .done }.count
                let late = tasks.filter { $0.status != .done && $0.dueDate.map(Day.isOverdue) == true }.count
                HomeLine { model.showWorkItems(module: module) } content: {
                    Image(systemName: "shippingbox").frame(width: 20)
                    Text(module.name).lineLimit(1)
                    Spacer(minLength: 8)
                    if late > 0 { Text("\(late) late").font(Typo.small).foregroundStyle(Tone.late) }
                    ProgressLine(fraction: tasks.isEmpty ? 0 : Double(done) / Double(tasks.count)).frame(width: 90)
                    Text("\(done)/\(tasks.count)").font(Typo.small.monospacedDigit()).foregroundStyle(Tone.text2).frame(minWidth: 34, alignment: .trailing)
                }
            }
            if modules.isEmpty { Button("New module", systemImage: "plus") { model.isCreatingModule = true }.control(.quiet) }
        }
    }

    private var folder: some View {
        VStack(alignment: .leading, spacing: 0) {
            head("Repository") {}
            if let repository {
                Menu {
                    Button("Show in Finder", systemImage: "folder") { NSWorkspace.shared.activateFileViewerSelecting([URL(filePath: repository)]) }
                    Button("Open in Terminal", systemImage: "terminal") {
                        guard let terminal = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.apple.Terminal") else { return }
                        NSWorkspace.shared.open([URL(filePath: repository)], withApplicationAt: terminal, configuration: NSWorkspace.OpenConfiguration())
                    }
                    Button("Copy Path", systemImage: "doc.on.doc") { model.copy(repository, says: "Path copied") }
                    Divider()
                    Button("Choose Another Folder…", systemImage: "folder.badge.gearshape") { chooseFolder() }
                    Button("Unlink", systemImage: "xmark") { link(nil) }
                } label: {
                    HStack(spacing: 8) {
                        Image(systemName: "folder")
                        Text(ProjectOverview.shortPath(repository)).font(Typo.code).lineLimit(1).truncationMode(.middle)
                    }
                }
                .menuControl(.quiet)
                .help(ProjectOverview.repositorySays(repository))
            } else {
                Button("Link a folder", systemImage: "plus") { chooseFolder() }.control(.quiet)
            }
        }
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        (panel.canChooseDirectories, panel.canChooseFiles) = (true, false)
        panel.message = "The folder of the project's Git repository"
        if panel.runModal() == .OK, let folder = panel.url { link(folder.path(percentEncoded: false)) }
    }

    private func link(_ path: String?) {
        let before = repository
        guard model.attempt({ try model.store.setProjectRepository(projectId: project.id, path: path) }) != nil else { return }
        model.reloadTasks()
        read()
        model.happened("repository-changed", path.map { "Linked \(ProjectOverview.shortPath($0))" } ?? "Folder unlinked") { [model, project] in
            model.attempt { try model.store.setProjectRepository(projectId: project.id, path: before) }
            model.reloadTasks()
        }
    }
}

// MARK: The brief

/// The project's notes after their first paragraph, edited in their place: saved after a pause in typing, on
/// leaving the field, and on leaving the page. A long one is cut until it is edited or shown whole.
private struct ProjectBrief: View {
    let model: AppModel
    let project: Project
    let repository: String?
    @ViewState private var text: String
    /// The notes the text came from, and the notes as editing began.
    @ViewState private var notes: String
    @ViewState private var before: String?
    /// Empty as it was begun: the headings to start from stay until it is left.
    @ViewState private var offers: Bool
    @ViewState private var isWhole = false
    @ViewState private var height: CGFloat = 0
    @ViewState private var focus = 0
    @ViewState private var pause: Task<Void, Never>?
    private static let fold: CGFloat = 400
    private static let headings = ["What it is", "How it is built", "Rules to follow"]

    init(model: AppModel, project: Project, repository: String?) {
        (self.model, self.project, self.repository) = (model, project, repository)
        let brief = ProjectOverview.split(project.notes).brief
        _text = State(initialValue: brief)
        _notes = State(initialValue: project.notes)
        _offers = State(initialValue: Self.isEmpty(brief))
    }

    private static func isEmpty(_ text: String) -> Bool { text.allSatisfy(\.isWhitespace) }
    private var isEditing: Bool { before != nil }

    var body: some View {
        let isLong = height > Self.fold + 40
        let isCut = isLong && !isWhole && !isEditing
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                SectionHead(title: "Brief")
                Spacer()
                if isEditing {
                    Button("Cancel") { cancel() }.control(.quiet)
                    Button("Save") { finish() }.control(.primary)
                } else {
                    Button("Edit") { focus += 1 }.control(.quiet)
                }
            }
            if offers || isEditing {
                Text("Every AI you hand work to reads this first. Keep it short and true.").foregroundStyle(Tone.text3)
            }
            MarkdownEditor(text: $text, placeholder: "What an AI should know before it starts", minHeight: 44, showsSelectionBar: true, focus: focus) { isFocused in
                if isFocused { begin() } else { end() }
            }
            .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { height = $0 }
            .frame(height: isCut ? Self.fold : nil, alignment: .top)
            .clipped()
            .overlay(alignment: .bottom) {
                if isCut { LinearGradient(colors: [Tone.page.opacity(0), Tone.page], startPoint: .top, endPoint: .bottom).frame(height: 60).allowsHitTesting(false) }
            }
            // The frame is drawn around the text, which stays where it was.
            .padding(8)
            .overlay { if isEditing { RoundedRectangle(cornerRadius: 6).strokeBorder(.tint) } }
            .padding(-8)
            if isLong, !isEditing { Button(isWhole ? "Show less" : "Show all") { isWhole.toggle() }.control(.quiet) }
            if offers { help }
        }
        .frame(maxWidth: 680, alignment: .leading)
        .onChange(of: text) { saveAfterPause() }
        .onChange(of: project) { old, new in
            if old.id != new.id {
                // Another project's page: save what was typed for the last one, then show this one's.
                save(to: old.id)
                (before, isWhole) = (nil, false)
                load(new.notes)
            } else if new.notes != notes, text == ProjectOverview.split(notes).brief {
                // An edit from elsewhere shows; what is typed and not saved yet stays.
                load(new.notes)
            }
        }
        .onDisappear { save(to: project.id) }
    }

    private var help: some View {
        FlowLayout(spacing: 8) {
            ForEach(Self.headings.filter { !text.localizedCaseInsensitiveContains("# \($0)") }, id: \.self) { heading in
                Button(heading) {
                    let had = text.replacingOccurrences(of: #"\s+$"#, with: "", options: .regularExpression)
                    text = had + (had.isEmpty ? "" : "\n\n") + "## \(heading)\n\n"
                    focus += 1
                }
                .control()
            }
            Button("Ask your AI to write it", systemImage: "doc.on.doc") {
                model.copy(ProjectOverview.briefRequest(project.name, project.key, repository), says: "Request copied. Paste it into your AI.")
            }
            .control(.quiet)
        }
    }

    private func load(_ notes: String) {
        self.notes = notes
        text = ProjectOverview.split(notes).brief
        if !isEditing { offers = Self.isEmpty(text) }
    }

    private func begin() {
        if before == nil { before = notes }
    }

    private func end() {
        save(to: project.id)
        before = nil
        // A first paragraph written here is the line under the name from now on.
        load(notes)
    }

    /// What was typed may be saved already, after a pause: this puts back what was there.
    private func cancel() {
        if let before { text = String(before.hasPrefix(lead) ? ProjectOverview.split(before).brief : before) }
        NSApp.keyWindow?.makeFirstResponder(nil)
    }

    private func finish() {
        let had = before
        NSApp.keyWindow?.makeFirstResponder(nil)
        guard let had, had != notes else { return }
        model.happened("brief-saved", "Brief saved") { [model, project] in Self.write(model, project.id, had) }
    }

    /// The first paragraph as it is written: the text above the field.
    private var lead: String { ProjectOverview.split(notes).lead }

    private func saveAfterPause() {
        pause?.cancel()
        pause = Task {
            try? await Task.sleep(for: .seconds(2))
            if !Task.isCancelled { save(to: project.id) }
        }
    }

    @discardableResult
    private static func write(_ model: AppModel, _ id: String, _ notes: String) -> Bool {
        // The project as it is now, so a rename or a theme saved meanwhile isn't put back.
        guard var now = model.project(withID: id) else { return false }
        now.notes = notes
        model.updateProject(now)
        return true
    }

    private func save(to id: String) {
        pause?.cancel()
        // While the summary is what was split off, only the brief is written.
        guard text != ProjectOverview.split(notes).brief, let now = model.project(withID: id) else { return }
        let mine = ProjectOverview.join(lead, text)
        let theirs = now.notes
        guard theirs != mine else { return notes = mine }
        let isChanged = theirs != notes
        guard Self.write(model, id, mine) else { return }
        notes = mine
        // An agent wrote the notes meanwhile, and they have no History: both can be had.
        guard isChanged else { return }
        model.happened("brief-changed", "The brief was changed while you typed. Yours is kept.", buttons: [
            ToastButton(title: "Use the other one") { [model] in Self.write(model, id, theirs) },
        ], stays: 60)
    }
}
