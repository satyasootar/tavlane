import AppKit
import SwiftUI
import TavlaneCore

enum ProjectSection: String, CaseIterable, Identifiable {
    case details, columns, labels, repository, agents, connectors, danger

    var id: Self { self }

    var title: String {
        switch self {
        case .details: "Details"
        case .columns: "Board columns"
        case .labels: "Labels"
        case .repository: "Repository"
        case .agents: "Agents"
        case .connectors: "Connectors"
        case .danger: "Archive or delete"
        }
    }

    var symbol: String {
        switch self {
        case .details: "slider.horizontal.3"
        case .columns: "rectangle.split.3x1"
        case .labels: "tag"
        case .repository: "folder"
        case .agents: "sparkles"
        case .connectors: "puzzlepiece.extension"
        case .danger: "archivebox"
        }
    }
}

/// Everything about one project: a page over the project's own. Every change saves as it is made; one that is refused
/// says why in its row and keeps what was typed. The texts and rules are the Windows app's.
struct ProjectSettingsPage: View {
    let model: AppModel
    let project: Project
    @ViewState private var isNarrow = false

    private var sections: [ProjectSection] {
        ProjectSection.allCases.filter { $0 != .connectors || model.connectors.contains { !$0.projectSettings.isEmpty } }
    }

    var body: some View {
        let section = model.projectSettingsSection
        VStack(spacing: 0) {
            HStack(spacing: 4) {
                Button { model.projectBeingEdited = nil } label: { Image(systemName: "chevron.left") }.iconControl("Back (Escape)")
                Text("Project settings").font(Typo.strong)
                Spacer()
                Text("Changes save as you make them").font(Typo.small).foregroundStyle(Tone.text3)
            }
            .pageBar()
            let layout = isNarrow ? AnyLayout(VStackLayout(spacing: 0)) : AnyLayout(HStackLayout(alignment: .top, spacing: 0))
            layout {
                if isNarrow {
                    FlowLayout(spacing: 4) { ForEach(sections) { row($0) } }.padding(12)
                } else {
                    VStack(alignment: .leading, spacing: 1) {
                        ForEach(sections) { row($0) }
                        Spacer()
                    }
                    .padding(12)
                    .frame(width: 208)
                    .overlay(alignment: .trailing) { Rectangle().fill(Tone.line).frame(width: 1) }
                }
                ScrollView {
                    VStack(alignment: .leading, spacing: 0) {
                        Text(section.title).subtitle().padding(.bottom, 6)
                        content(section)
                    }
                    .frame(maxWidth: 640, alignment: .leading)
                    .padding(32)
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .id("\(project.id) \(section.rawValue)")
                .transition(.opacity)
            }
            .frame(maxHeight: .infinity, alignment: .top)
            .animation(Motion.curve(0.12), value: section)
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .background(Tone.page)
        .onExitCommand { model.projectBeingEdited = nil }
        .onGeometryChange(for: Bool.self) { $0.size.width < 760 } action: { isNarrow = $0 }
    }

    private func row(_ section: ProjectSection) -> some View {
        Button { model.projectSettingsSection = section } label: {
            Label(section.title, systemImage: section.symbol).frame(maxWidth: isNarrow ? nil : .infinity, alignment: .leading)
        }
        .control(.quiet, isOn: model.projectSettingsSection == section)
        .accessibilityAddTraits(model.projectSettingsSection == section ? .isSelected : [])
    }

    @ViewBuilder
    private func content(_ section: ProjectSection) -> some View {
        switch section {
        case .details: ProjectDetails(model: model, project: project)
        case .columns: ProjectColumns(model: model)
        case .labels: ProjectLabels(model: model, project: project)
        case .repository: ProjectRepository(model: model, project: project)
        case .agents: ProjectAgents(model: model, project: project)
        case .connectors:
            Form { ProjectConnectorsSection(model: model, projectID: project.id) }
                .formStyle(.grouped)
                .scrollDisabled(true)
                .scrollContentBackground(.hidden)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, -20)
        case .danger: ProjectDanger(model: model, project: project)
        }
    }
}

/// What a section is for, under its title.
private struct About: View {
    let text: String

    init(_ text: String) { self.text = text }

    var body: some View { Text(text).foregroundStyle(Tone.text2).padding(.bottom, 14) }
}

/// A name over a line of help, with a control at the right and a line under them.
private struct Row<Help: View, Control: View>: View {
    let title: String
    @ViewBuilder let help: Help
    @ViewBuilder let control: Control

    var body: some View {
        HStack(spacing: 16) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(Typo.textMedium)
                help.font(Typo.small).foregroundStyle(Tone.text2)
            }
            Spacer(minLength: 8)
            control
        }
        .padding(.vertical, 11)
        .frame(minHeight: 60)
        .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }
}

private extension View {
    /// One thing of a list, 44 pt high.
    func listRow() -> some View {
        frame(minHeight: 44).overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }

    /// A row that is its own editor.
    func editorCard() -> some View {
        padding(12).surface(Tone.sunk, edge: Tone.line, corner: 8).padding(.vertical, 6).transition(.opacity)
    }
}

// MARK: Details

private struct ProjectDetails: View {
    let model: AppModel
    let project: Project
    @ViewState private var name: String
    @ViewState private var key: String
    @ViewState private var lead: String
    @ViewState private var nameProblem = ""
    @ViewState private var keyProblem = ""
    @ViewState private var leadProblem = ""
    @ViewState private var isPickingIcon = false
    @FocusState private var focus: Field?

    private enum Field { case name, key, lead }

    init(model: AppModel, project: Project) {
        self.model = model
        self.project = project
        _name = State(initialValue: project.name)
        _key = State(initialValue: project.key)
        _lead = State(initialValue: ProjectOverview.split(project.notes).lead)
    }

    private var newKey: String? {
        let typed = key.trimmingCharacters(in: .whitespaces).uppercased()
        return typed.isEmpty || typed == project.key ? nil : typed
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            VStack(alignment: .leading, spacing: 6) {
                HStack(alignment: .bottom, spacing: 10) {
                    Button { isPickingIcon.toggle() } label: { ProjectGlyph(icon: project.icon, size: 18).frame(width: 38, height: 38) }
                        .buttonStyle(.plain)
                        .surface(Tone.raised, edge: Tone.strongLine, corner: 7)
                        .help("Choose an icon")
                        .accessibilityLabel("Choose an icon")
                        .appKitPopover(isPresented: $isPickingIcon, arrowEdge: .bottom) {
                            IconPicker(icon: Binding(get: { project.icon }, set: { icon in change { $0.icon = icon } }))
                        }
                    labeled("Name") { TextField("Name", text: $name).focused($focus, equals: .name).onSubmit(saveName).tallField(focus == .name) }
                    labeled("Key") {
                        TextField("Key", text: Binding(get: { key }, set: { key = String($0.uppercased().prefix(5)) }))
                            .focused($focus, equals: .key).tallField(focus == .key)
                    }
                    .frame(width: 92)
                }
                Problem(nameProblem)
                Problem(keyProblem)
            }
            if let newKey {
                let number = model.tasks.first?.number ?? 7
                HStack(spacing: 8) {
                    Text("\(project.key)-\(number) becomes \(newKey)-\(number). Old ids in commits keep the old key.")
                    Spacer()
                    Button("Keep \(project.key)") { (key, keyProblem) = (project.key, "") }.control(.quiet)
                    Button("Change ids") { saveKey(newKey) }.control(.primary)
                }
                .editorCard()
            }
            VStack(alignment: .leading, spacing: 6) {
                labeled("What is it for?") {
                    TextField("One or two sentences. Every AI reads this first.", text: $lead, axis: .vertical)
                        .lineLimit(3...10)
                        .focused($focus, equals: .lead)
                        .textFieldStyle(.plain)
                        .padding(10)
                        .frame(minHeight: 84, alignment: .topLeading)
                        .fieldFrame(isFocused: focus == .lead)
                }
                Text("One paragraph. The Overview shows it under the name.").font(Typo.small).foregroundStyle(Tone.text2)
                Problem(leadProblem)
            }
            Row(title: "Theme") { Text("Colors and grain of the sidebar.") } control: {
                Button { model.editTheme(of: project) } label: {
                    HStack(spacing: 6) {
                        ThemeDot(project: project)
                        Text("Edit theme")
                    }
                }
                .control()
            }
        }
        .padding(.top, 8)
        .animation(Motion.curve(0.12), value: newKey == nil)
        .onChange(of: focus) { old, _ in
            if old == .name { saveName() }
            if old == .lead { saveLead() }
        }
        // Someone else's change shows where nothing is typed.
        .onChange(of: project) { old, new in
            if name == old.name { name = new.name }
            if key == old.key { key = new.key }
            if lead == ProjectOverview.split(old.notes).lead { lead = ProjectOverview.split(new.notes).lead }
        }
        .onDisappear {
            saveName()
            saveLead()
        }
    }

    private func labeled(_ title: String, @ViewBuilder _ field: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(Typo.textMedium).accessibilityHidden(true)
            field().accessibilityLabel(title)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// Changes the project as it is now, which may be newer than what this page drew. Returns why it was refused.
    @discardableResult
    private func change(_ edit: (inout Project) -> Void) -> String {
        guard var now = model.project(withID: project.id) else { return "" }
        let before = now
        edit(&now)
        return now == before ? "" : model.refusal { _ = try model.store.updateProject(project: now) } ?? ""
    }

    private func saveName() {
        let typed = name.trimmingCharacters(in: .whitespaces)
        nameProblem = typed.isEmpty ? "Write a name first." : change { $0.name = typed }
    }

    /// The first paragraph of the notes; what is under it is the brief, which the Overview edits.
    private func saveLead() {
        guard let now = model.project(withID: project.id) else { return }
        guard let notes = ProjectOverview.with(lead: lead, in: now.notes) else {
            leadProblem = "Write a sentence here. Headings, lists, and code go in the brief on the Overview."
            return
        }
        leadProblem = lead == ProjectOverview.split(now.notes).lead ? "" : change { $0.notes = notes }
    }

    private func saveKey(_ new: String) {
        let old = project.key
        keyProblem = change { $0.key = new }
        guard keyProblem.isEmpty else { return }
        key = new
        model.happened("ids-changed", "Ids changed") { change { $0.key = old } }
    }
}

// MARK: Board columns

private struct ProjectColumns: View {
    let model: AppModel
    @ViewState private var editing: String?
    @ViewState private var dropping: String?
    @ViewState private var target = ""
    @ViewState private var name = ""
    @ViewState private var kind = TaskStatus.doing
    @ViewState private var problem = ""
    @ViewState private var isOver: String?
    @FocusState private var isTyping: Bool

    private static let kinds: [TaskStatus] = [.todo, .doing, .done]
    /// Stands for the column that is being added.
    private static let new = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            About("Work moves from the first column to the last. Each column counts as To Do, In Progress, or Done.")
            ForEach(model.lanes, id: \.id) { lane in
                if editing == lane.id { editor(lane) } else if dropping == lane.id { deletion(lane) } else { row(lane) }
            }
            if editing == Self.new { editor(nil) }
            Button("New column", systemImage: "plus") {
                kind = .doing
                edit(nil)
            }
            .control(.quiet)
            .padding(.top, 10)
        }
        .animation(Motion.makeRoom, value: model.lanes.map(\.id))
        .animation(Motion.curve(0.12), value: editing)
        .animation(Motion.curve(0.12), value: dropping)
    }

    private func count(_ lane: Lane) -> Int { model.tasks(in: lane).count }

    private func row(_ lane: Lane) -> some View {
        let isBacklog = lane.status == .backlog
        let tasks = count(lane)
        return HStack(spacing: 12) {
            LaneIcon(model: model, lane: lane)
            Text(lane.name).font(Typo.textMedium).lineLimit(1)
            Spacer()
            Text(counted(tasks, "task")).font(Typo.small).foregroundStyle(Tone.text3)
            if isBacklog {
                Text("Backlog").foregroundStyle(Tone.text2).frame(width: 130, alignment: .leading)
            } else {
                Picker("What its tasks count as", selection: Binding(get: { lane.status }, set: { model.setStatus($0, of: lane) })) {
                    ForEach(Self.kinds, id: \.self) { Text($0.title).tag($0) }
                }
                .labelsHidden()
                .frame(width: 130)
                .help("What its tasks count as")
            }
            HStack(spacing: 0) {
                Button { model.move(lane, by: -1) } label: { Image(systemName: "arrow.up") }.iconControl("Move \(lane.name) up")
                    .disabled(isBacklog || !model.canMove(lane, by: -1))
                Button { model.move(lane, by: 1) } label: { Image(systemName: "arrow.down") }.iconControl("Move \(lane.name) down")
                    .disabled(isBacklog || !model.canMove(lane, by: 1))
                Button { edit(lane) } label: { Image(systemName: "pencil") }.iconControl("Rename \(lane.name)")
                Button { delete(lane, tasks) } label: { Image(systemName: "trash") }.iconControl("Delete \(lane.name)").disabled(isBacklog)
            }
        }
        .listRow()
        .contentShape(Rectangle())
        .background(isOver == lane.id ? Tone.hover : .clear)
        .modifier(LaneDrag(lane: lane, isFixed: isBacklog) { moved in
            guard let to = model.boardLanes.firstIndex(where: { $0.id == lane.id }) else { return }
            model.attempt { try model.store.moveLane(id: moved, index: UInt32(to)) }
            model.reloadTasks()
        } isOver: { isOver = $0 ? lane.id : isOver == lane.id ? nil : isOver })
    }

    private func edit(_ lane: Lane?) {
        (dropping, name, problem, editing) = (nil, lane?.name ?? "", "", lane?.id ?? Self.new)
        Task { isTyping = true }
    }

    private func editor(_ lane: Lane?) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 10) {
                TextField("Name", text: $name).focused($isTyping).onSubmit { save(lane) }.tallField(isTyping)
                if lane == nil {
                    Picker("Counts as", selection: $kind) { ForEach(Self.kinds, id: \.self) { Text($0.title).tag($0) } }
                        .labelsHidden()
                        .frame(width: 130)
                }
                Button("Cancel") { editing = nil }.control(.quiet)
                Button("Save") { save(lane) }.control(.primary)
            }
            Problem(problem)
        }
        .editorCard()
        // The row's editor closes, not the page.
        .onExitCommand { editing = nil }
    }

    private func save(_ lane: Lane?) {
        let typed = name.trimmingCharacters(in: .whitespaces)
        guard !typed.isEmpty else { return problem = "Write a name first." }
        problem = model.refusal {
            if let lane {
                _ = try model.store.renameLane(id: lane.id, name: typed)
            } else if let project = model.selectedProject {
                _ = try model.store.createLane(projectId: project.id, name: typed, status: kind)
            }
        } ?? ""
        if problem.isEmpty { editing = nil }
    }

    private func delete(_ lane: Lane, _ tasks: Int) {
        let others = model.lanes.filter { $0.id != lane.id }
        guard let to = others.first(where: { $0.status == lane.status }) ?? others.first else { return }
        guard tasks > 0 else { return model.removeLane(lane, to: to) }
        (editing, target, dropping) = (nil, to.id, lane.id)
    }

    private func deletion(_ lane: Lane) -> some View {
        let tasks = count(lane)
        return HStack(spacing: 8) {
            Text("Delete \(lane.name). Its \(counted(tasks, "task")) \(tasks == 1 ? "goes" : "go") to").font(Typo.textMedium)
            Picker("Where its tasks go", selection: $target) {
                ForEach(model.lanes.filter { $0.id != lane.id }, id: \.id) { Text($0.name).tag($0.id) }
            }
            .labelsHidden()
            .fixedSize()
            Spacer()
            Button("Cancel") { dropping = nil }.control(.quiet)
            Button("Delete column") {
                if let to = model.lanes.first(where: { $0.id == target }) { model.removeLane(lane, to: to) }
                dropping = nil
            }
            .control(.danger)
        }
        .editorCard()
        .onExitCommand { dropping = nil }
    }
}

/// A row drags onto another to take its place.
private struct LaneDrag: ViewModifier {
    let lane: Lane
    let isFixed: Bool
    let take: (String) -> Void
    let isOver: (Bool) -> Void

    func body(content: Content) -> some View {
        if isFixed {
            content
        } else {
            content
                .draggable(lane.id)
                .dropDestination(for: String.self) { ids, _ in
                    guard let id = ids.first, id != lane.id else { return false }
                    take(id)
                    return true
                } isTargeted: { isOver($0) }
        }
    }
}

// MARK: Labels

private struct ProjectLabels: View {
    let model: AppModel
    let project: Project
    @ViewState private var editing: String?
    @ViewState private var name = ""
    @ViewState private var color = "purple"
    @ViewState private var problem = ""
    @FocusState private var isTyping: Bool

    /// By the name the store keeps.
    private static let colors = [
        ("blue", "Blue"), ("teal", "Teal"), ("green", "Green"), ("yellow", "Amber"), ("orange", "Orange"), ("red", "Red"), ("pink", "Pink"), ("purple", "Violet"),
    ]
    private static let new = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            About("Use a few. A label is for finding things later.")
            ForEach(model.labels, id: \.id) { label in
                if editing == label.id { editor(label) } else { row(label) }
            }
            if model.labels.isEmpty, editing == nil { Text("No labels yet. Bug, Design, and Docs are common ones.").foregroundStyle(Tone.text2) }
            if editing == Self.new { editor(nil) }
            Button("New label", systemImage: "plus") { edit(nil) }.control(.quiet).padding(.top, 10)
        }
        .animation(Motion.makeRoom, value: model.labels.map(\.id))
        .animation(Motion.curve(0.12), value: editing)
    }

    private func row(_ label: TaskLabel) -> some View {
        let count = model.tasks(withLabel: label).count
        return HStack(spacing: 12) {
            Circle().fill(Palette.color(label.color)).frame(width: 11, height: 11)
            Text(label.name).font(Typo.textMedium).lineLimit(1)
            Spacer()
            Button { model.showWorkItems(label: label) } label: { Text(counted(count, "task")).font(Typo.small) }
                .control(.quiet)
                .help("Show them in Tasks")
                .accessibilityLabel("Show \(counted(count, "task")) with \(label.name)")
            Button { edit(label) } label: { Image(systemName: "pencil") }.iconControl("Edit \(label.name)")
            Button { model.deleteLabel(label) } label: { Image(systemName: "trash") }.iconControl("Delete \(label.name)")
        }
        .listRow()
    }

    private func edit(_ label: TaskLabel?) {
        (name, color, problem, editing) = (label?.name ?? "", label?.color ?? "purple", "", label?.id ?? Self.new)
        Task { isTyping = true }
    }

    /// Two labels of one name are refused by the core; it is said as soon as it is typed.
    private func isTaken(_ label: TaskLabel?) -> Bool {
        let typed = name.trimmingCharacters(in: .whitespaces)
        return model.labels.contains { $0.id != label?.id && $0.name.caseInsensitiveCompare(typed) == .orderedSame }
    }

    private func editor(_ label: TaskLabel?) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack(spacing: 10) {
                Circle().fill(Palette.color(color)).frame(width: 11, height: 11)
                TextField("Name", text: $name).focused($isTyping).onSubmit { save(label) }.tallField(isTyping)
                Button("Cancel") { editing = nil }.control(.quiet)
                Button("Save") { save(label) }.control(.primary)
            }
            Problem(isTaken(label) ? "There is already a label with this name." : problem)
            HStack(spacing: 10) {
                ForEach(Self.colors.indices, id: \.self) { at in
                    let (token, title) = Self.colors[at]
                    // An older color shows its nearest as the chosen one.
                    let isChosen = Palette.color(token) == Palette.color(color)
                    Button { color = token } label: {
                        Circle().fill(Palette.color(token)).frame(width: 22, height: 22)
                            .overlay { if isChosen { Circle().strokeBorder(Tone.text, lineWidth: 2).padding(-4) } }
                    }
                    .buttonStyle(.plain)
                    .help(title)
                    .accessibilityLabel(title)
                    .accessibilityAddTraits(isChosen ? .isSelected : [])
                }
            }
            .padding(4)
        }
        .editorCard()
        .onExitCommand { editing = nil }
    }

    private func save(_ label: TaskLabel?) {
        let typed = name.trimmingCharacters(in: .whitespaces)
        guard !typed.isEmpty else { return problem = "Write a name first." }
        problem = model.refusal {
            if var label {
                (label.name, label.color) = (typed, color)
                _ = try model.store.updateLabel(label: label)
            } else {
                _ = try model.store.createLabel(projectId: project.id, name: typed, color: color)
            }
        } ?? ""
        if problem.isEmpty { editing = nil }
    }
}

// MARK: Repository

private struct ProjectRepository: View {
    let model: AppModel
    let project: Project
    @ViewState private var path: String?
    @ViewState private var says = ""
    @ViewState private var problem = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            About("It goes along when you hand off work.")
            if let path {
                Row(title: ProjectOverview.shortPath(path)) { Text(says) } control: {
                    Button("Unlink") { link(nil) }.control(.quiet)
                    Button("Choose another", action: choose).control()
                }
                .help(path)
            } else {
                VStack(spacing: 4) {
                    Text("No folder yet").font(Typo.strong)
                    Text("Choose the folder where the code is.").foregroundStyle(Tone.text2)
                    Button("Choose a folder", action: choose).control(.primary).padding(.top, 10)
                }
                .frame(maxWidth: .infinity)
                .padding(28)
                .surface(Tone.sunk, edge: Tone.line, corner: 8)
            }
            Problem(problem)
        }
        // Read on another thread: the folder may be on a drive that takes its time.
        .task(id: model.storeRevision) {
            path = (try? model.store.projectRepository(projectId: project.id)) ?? nil
            if let path { says = ProjectOverview.repositorySays(path) }
        }
    }

    private func choose() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        if panel.runModal() == .OK, let url = panel.url { link(url.path(percentEncoded: false)) }
    }

    private func link(_ folder: String?) {
        problem = model.refusal { _ = try model.store.setProjectRepository(projectId: project.id, path: folder) } ?? ""
    }
}

// MARK: Agents

/// What an agent did in a project, from its History.
nonisolated struct ProjectAgent: Decodable, Sendable {
    let actor: String
    let tasks: Int
    let finished: Int
    let working: Int
    let waiting: Int
    let at: Int64

    /// `12 tasks finished, 1 in progress, 2 wait for you`.
    var worked: String {
        func tasks(_ count: Int) -> String { "\(count) task\(count == 1 ? "" : "s")" }
        var says: [String] = []
        for (count, one, many) in [(finished, "finished", "finished"), (working, "in progress", "in progress"), (waiting, "waits for you", "wait for you")]
        where count > 0 {
            says.append("\(says.isEmpty ? tasks(count) : "\(count)") \(count == 1 ? one : many)")
        }
        return says.isEmpty ? "\(tasks(self.tasks)) changed" : says.joined(separator: ", ")
    }

    /// What goes into a repository's AGENTS.md: the notes, and how to use the command here.
    static func instructions(_ name: String, _ key: String, _ notes: String) -> String {
        let notes = notes.trimmingCharacters(in: .whitespacesAndNewlines)
        return (notes.isEmpty ? "" : "# \(name)\n\n\(notes)\n\n") + """
            # Tasks

            The tasks of \(name) are in Tavlane, project `\(key)`. Use the `tavlane` command or its MCP server.

            - `tavlane tasks \(key)` lists the open tasks, `tavlane show \(key)-1` one of them with its notes.
            - Before you start: `tavlane claim \(key)-1 --agent <your name>`, or `tavlane claim \(key) --agent <your name>` for the next one. Keep the claim key it answers with.
            - Say what you did with `tavlane edit \(key)-1 --append-notes "…"`, and finish with `tavlane done \(key)-1`.
            - `tavlane handoff \(key)` gives the project's brief, `tavlane help` every command.
            """
    }
}

private struct ProjectAgents: View {
    let model: AppModel
    let project: Project
    @ViewState private var agents: [ProjectAgent] = []

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            About("Who worked in this project, newest first.")
            if agents.isEmpty { Text("No agent has worked here so far.").foregroundStyle(Tone.text2) }
            ForEach(agents, id: \.actor) { agent in
                HStack(spacing: 12) {
                    Text(agent.actor.prefix(1).uppercased()).font(Typo.textStrong).frame(width: 26, height: 26)
                        .surface(Tone.sunk, edge: Tone.line).accessibilityHidden(true)
                    VStack(alignment: .leading, spacing: 0) {
                        Text(agent.actor).font(Typo.textMedium)
                        Text(agent.worked).font(Typo.small).foregroundStyle(Tone.text2)
                    }
                    Spacer()
                    Text(TaskHistory.ago(agent.at)).font(Typo.small).foregroundStyle(Tone.text3)
                }
                .padding(.vertical, 6)
                .listRow()
            }
            Row(title: "Project instructions") { Text("The brief and how to use the command here.") } control: {
                Button("Copy") {
                    model.copy(ProjectAgent.instructions(project.name, project.key, project.notes),
                               says: "Project instructions copied. Paste them into the repository's AGENTS.md or CLAUDE.md.")
                }
                .control()
            }
        }
        .task(id: model.storeRevision) { agents = (try? model.store.call("project_agents", ["project_id": project.id])) ?? [] }
    }
}

// MARK: Archive or delete

private struct ProjectDanger: View {
    let model: AppModel
    let project: Project

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Row(title: "Archive this project") { Text("It leaves the sidebar and search. Bring it back any time.") } control: {
                Button("Archive") { model.archiveProject(project) }.control()
            }
            Row(title: "Export this project") { Text("One file with its tasks and designs.") } control: {
                Button("Export") { DataTransfer.exportProject(project, from: model) }.control()
            }
            Row(title: "Delete this project") { Text("\(model.goesWith(project)) with it.") } control: {
                Button { model.projectPendingDeletion = project } label: { Text("Delete").foregroundStyle(Tone.late) }.control()
            }
        }
    }
}

/// Deleting a project can't be undone, so it asks for the key.
struct DeleteProjectSheet: View {
    let model: AppModel
    let project: Project
    @ViewState private var typed = ""
    @ViewState private var problem = ""
    @FocusState private var isTyping: Bool
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text("Delete \(project.name)?").subtitle()
            Text("\(model.goesWith(project)) with it. This can’t be undone.").foregroundStyle(Tone.text2)
            VStack(alignment: .leading, spacing: 6) {
                Text("Type \(project.key) to delete it").font(Typo.textMedium)
                TextField(project.key, text: $typed).focused($isTyping).onSubmit(delete).tallField(isTyping)
                    .accessibilityLabel("Type \(project.key) to delete it")
                Problem(problem)
            }
            HStack(spacing: 8) {
                Button("Export first") { DataTransfer.exportProject(project, from: model) }.control(.quiet)
                Spacer()
                Button("Cancel") { dismiss() }.keyboardShortcut(.cancelAction).control()
                Button("Delete project", action: delete).control(.danger)
            }
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .padding(20)
        .frame(width: 420)
        .background(Tone.raised)
        .onAppear { isTyping = true }
        .onChange(of: typed) { problem = "" }
    }

    private func delete() {
        guard typed.trimmingCharacters(in: .whitespaces).caseInsensitiveCompare(project.key) == .orderedSame else {
            problem = "Type \(project.key) first."
            isTyping = true
            return
        }
        dismiss()
        model.deleteProject(project)
    }
}

extension AppModel {
    /// Runs a change of the store and answers with the core's reason when it refuses, for the row to show.
    func refusal(_ operation: () throws -> Void) -> String? {
        defer { reload() }
        do {
            try operation()
            return nil
        } catch {
            return error.userMessage
        }
    }

    /// `12 tasks and 2 design pages go`.
    func goesWith(_ project: Project) -> String {
        // From the store: an archived project is not loaded.
        let count = ((try? store.tasks(projectId: project.id))?.count ?? 0) + ((try? store.archivedTasks(projectId: project.id))?.count ?? 0)
        let (tasks, pages) = (count, canvases.pages(project).count)
        let what = [tasks > 0 ? counted(tasks, "task") : "", pages > 0 ? counted(pages, "design page") : ""].filter { !$0.isEmpty }
        if what.isEmpty { return "Its columns and labels go" }
        return what.joined(separator: " and ") + (tasks + pages == 1 ? " goes" : " go")
    }

    /// Deletes a column after its tasks went to another, with Undo.
    func removeLane(_ lane: Lane, to target: Lane) {
        let count = tasks(in: lane).count
        guard let removed: JSONValue = attempt({ try store.call("remove_lane", ["id": lane.id, "move_tasks_to": target.id]) }) else { return }
        reloadTasks()
        let went = count == 0 ? "" : " \(counted(count, "task")) went to \(target.name)."
        happened("lane-deleted", "\(lane.name) is deleted.\(went)") { [self] in
            attempt { try store.run("restore_lane", ["removed": removed.plain]) }
            reloadTasks()
        }
    }
}
