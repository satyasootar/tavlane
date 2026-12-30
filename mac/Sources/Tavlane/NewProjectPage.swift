import AppKit
import SwiftUI
import TavlaneCore
import UniformTypeIdentifiers

/// New project: one column of 460 pt over the page it was opened from, or the whole window while there is no
/// project yet. Create is never disabled: it goes to the first field that needs something and says why under it.
struct NewProjectPage: View {
    @Bindable var model: AppModel
    let draft: Project
    @ViewState private var isPickingIcon = false
    @ViewState private var nameProblem = ""
    @ViewState private var keyProblem = ""
    @ViewState private var folderLook = FolderLook()
    @ViewState private var fileProblem = ""
    @ViewState private var problem = ""
    @ViewState private var recents: [String] = []
    @ViewState private var isCreating = false
    @ViewState private var showsRing = false
    @FocusState private var focus: Field?

    private enum Field { case name, key, folder, notes }

    private var isFirst: Bool { model.projects.isEmpty }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 22) {
                if isFirst {
                    HStack(spacing: 10) {
                        Image(nsImage: NSApp.applicationIconImage).resizable().frame(width: 32, height: 32).accessibilityHidden(true)
                        Text("tavlane").subtitle()
                    }
                }
                VStack(alignment: .leading, spacing: 6) {
                    Text("Start a project").title()
                    Text("Point it at a folder and any AI you use there can read and update the same tasks.").reading().foregroundStyle(Tone.text2)
                }
                names
                folder
                notes
                start
                foot
            }
            .font(Typo.text)
            .foregroundStyle(Tone.text)
            .frame(maxWidth: 460, alignment: .leading)
            .padding(.top, 88)
            .padding([.horizontal, .bottom], 24)
            .frame(maxWidth: .infinity)
        }
        .background(Tone.page)
        .onExitCommand { model.cancelNewProject() }
        .task {
            recents = model.recentFolders()
            // Focus once the page is in the window; setting it during the first layout can be lost.
            try? await Task.sleep(for: .milliseconds(80))
            focus = .name
        }
        .task(id: draft.key) {
            keyProblem = ""
            guard await rested() else { return }
            keyProblem = model.draftKeyProblem() ?? ""
        }
        .task(id: model.draftFolder) {
            folderLook = FolderLook()
            guard await rested() else { return }
            await look()
        }
    }

    /// 200 ms after the last key.
    private func rested() async -> Bool {
        try? await Task.sleep(for: .milliseconds(200))
        return !Task.isCancelled
    }

    // MARK: Fields

    private var names: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .bottom, spacing: 10) {
                Button { isPickingIcon.toggle() } label: { ProjectGlyph(icon: draft.icon, size: 18).frame(width: 38, height: 38) }
                    .buttonStyle(.plain)
                    .surface(Tone.raised, edge: Tone.strongLine, corner: 7)
                    .help("Choose an icon")
                    .accessibilityLabel("Choose an icon")
                    .appKitPopover(isPresented: $isPickingIcon, arrowEdge: .bottom) { IconPicker(icon: field(\.icon)) }
                labeled("Name") {
                    TextField("Field Notes", text: field(\.name)).focused($focus, equals: .name).onSubmit(create).tallField(focus == .name)
                }
                labeled("Key") {
                    TextField(model.draftKey.isEmpty ? "KEY" : model.draftKey, text: keyField)
                        .focused($focus, equals: .key).onSubmit(create).tallField(focus == .key)
                }
                .frame(width: 92)
                Button { model.themeEditorProjectID = SpacePager.draftID } label: {
                    HStack(spacing: 6) {
                        ThemeDot(project: draft)
                        Text("Theme")
                    }
                    .padding(.horizontal, 10)
                    .frame(height: 38)
                }
                .buttonStyle(.plain)
                .surface(Tone.raised, edge: Tone.strongLine, corner: 7)
                .appKitPopover(isPresented: isEditingTheme, arrowEdge: .bottom) { ThemeEditor(model: model, project: draft) }
            }
            Problem(nameProblem)
            Problem(keyProblem)
        }
        .onChange(of: draft.name) { nameProblem = "" }
    }

    private var folder: some View {
        VStack(alignment: .leading, spacing: 6) {
            labeled("Folder") {
                TextField("Optional", text: $model.draftFolder)
                    .focused($focus, equals: .folder)
                    .onSubmit(create)
                    .padding(.trailing, 64)
                    .tallField(focus == .folder)
                    .overlay(alignment: .trailing) { browse.padding(.trailing, 5) }
            }
            Problem(folderLook.problem)
            if let other = folderLook.linkedTo {
                Text("\(other) is linked to this folder already.").font(Typo.small).foregroundStyle(Tone.text2)
            }
        }
    }

    @ViewBuilder
    private var browse: some View {
        if recents.isEmpty {
            Button("Browse", action: chooseFolder).control(.quiet)
        } else {
            Menu("Browse") {
                ForEach(recents, id: \.self) { path in Button(ProjectOverview.shortPath(path)) { model.draftFolder = ProjectOverview.shortPath(path) } }
                Divider()
                Button("Choose a folder…", action: chooseFolder)
            }
            .menuControl(.quiet)
        }
    }

    private var notes: some View {
        VStack(alignment: .leading, spacing: 6) {
            labeled("What is it for?") {
                TextField("One or two sentences. Every AI reads this first.", text: field(\.notes), axis: .vertical)
                    .lineLimit(3...8)
                    .focused($focus, equals: .notes)
                    .textFieldStyle(.plain)
                    .padding(10)
                    .frame(minHeight: 84, alignment: .topLeading)
                    .fieldFrame(isFocused: focus == .notes)
            }
            if folderLook.hasReadme {
                Button("Use the first lines of README.md") {
                    let text = ProjectStart.readme(in: ProjectStart.full(model.draftFolder))
                    if text.isEmpty { model.happened("readme-empty", "README.md has no paragraph to use") } else { model.projectDraft?.notes = text }
                }
                .control(.quiet)
            }
        }
    }

    private var start: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Start with").font(Typo.textMedium)
            HStack(spacing: 8) {
                choice("Empty board", "Five columns, no tasks", isOn: !model.draftImports) { model.draftImports = false }
                choice("Import a file", "Tavlane, Jira, Linear, or GitHub", isOn: model.draftImports) {
                    model.draftImports = true
                    if model.draftFile == nil { chooseFile() }
                }
            }
            if model.draftImports {
                HStack {
                    Text(model.draftFile?.says ?? "No file yet").lineLimit(1).truncationMode(.middle)
                        .foregroundStyle(model.draftFile == nil ? Tone.text3 : Tone.text)
                    Spacer()
                    Button("Choose", action: chooseFile).control(.quiet)
                }
                .padding(.leading, 12)
                .padding(.trailing, 5)
                .frame(height: 38)
                .surface(Tone.raised, edge: Tone.strongLine, corner: 7)
                if let file = model.draftFile, file.projects > 0 {
                    Text("This file brings its own projects, so the fields above are not used.").font(Typo.small).foregroundStyle(Tone.text2)
                }
                Problem(fileProblem)
            }
        }
    }

    private var foot: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Text("You can change all of this later.").font(Typo.small).foregroundStyle(Tone.text2)
                Spacer()
                if !isFirst { Button("Cancel") { model.cancelNewProject() }.control(.quiet).help("Cancel (Escape)") }
                Button(action: create) {
                    // It keeps its width while it waits.
                    Text("Create project").opacity(showsRing ? 0 : 1).overlay { if showsRing { ProgressView().controlSize(.small) } }
                }
                .control(.primary)
            }
            Problem(problem)
        }
    }

    private func labeled(_ title: String, @ViewBuilder _ content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(Typo.textMedium).accessibilityHidden(true)
            content().accessibilityLabel(title)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func choice(_ title: String, _ says: String, isOn: Bool, _ pick: @escaping () -> Void) -> some View {
        Button(action: pick) {
            VStack(alignment: .leading, spacing: 2) {
                Text(title).font(Typo.textStrong)
                Text(says).font(Typo.small).foregroundStyle(Tone.text2)
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
            .surface(Tone.raised, edge: isOn ? nil : Tone.line, corner: 8)
            .overlay { if isOn { RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(.tint, lineWidth: 1.5) } }
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }

    // MARK: Bindings

    /// `draft` stands in while the page leaves after the model's is gone.
    private func field<Value>(_ keyPath: WritableKeyPath<Project, Value>) -> Binding<Value> {
        Binding(get: { (model.projectDraft ?? draft)[keyPath: keyPath] }, set: { model.projectDraft?[keyPath: keyPath] = $0 })
    }

    /// Empty follows the name; anything typed is kept as the key.
    private var keyField: Binding<String> {
        Binding(
            get: { model.draftKeyEdited ? (model.projectDraft?.key ?? "") : "" },
            set: { value in
                let key = String(value.uppercased().filter { $0.isLetter || $0.isNumber }.prefix(5))
                model.projectDraft?.key = key
                model.draftKeyEdited = !key.isEmpty
            })
    }

    private var isEditingTheme: Binding<Bool> {
        Binding(
            get: { model.themeEditorProjectID == SpacePager.draftID },
            set: { if !$0 && model.themeEditorProjectID == SpacePager.draftID { model.themeEditorProjectID = nil } })
    }

    // MARK: Actions

    private func look() async {
        let written = model.draftFolder
        let path = ProjectStart.full(written)
        guard !path.isEmpty else { return folderLook = FolderLook() }
        let store = model.store
        let found = await Task.detached { ProjectStart.look(store, path) }.value
        guard written == model.draftFolder else { return }
        folderLook = found
        if found.problem.isEmpty, model.projectDraft?.name.trimmingCharacters(in: .whitespaces).isEmpty == true {
            model.projectDraft?.name = ProjectStart.name(of: path)
        }
    }

    private func chooseFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        if panel.runModal() == .OK, let url = panel.url { model.draftFolder = ProjectOverview.shortPath(url.path(percentEncoded: false)) }
    }

    private func chooseFile() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json, .commaSeparatedText]
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            model.draftFile = try ProjectStart.read(model.store, url)
            fileProblem = ""
        } catch {
            fileProblem = error.localizedDescription
        }
    }

    private func create() {
        guard !isCreating else { return }
        isCreating = true
        Task {
            await tryCreate()
            isCreating = false
        }
    }

    private func tryCreate() async {
        problem = ""
        if model.draftImports, model.draftFile == nil { return fileProblem = "Choose a file first." }
        if !model.draftImports || model.draftFile?.projects == 0 {
            guard !draft.name.trimmingCharacters(in: .whitespaces).isEmpty else {
                nameProblem = "Write a name first."
                return focus = .name
            }
            if let refused = model.draftKeyProblem() {
                keyProblem = refused
                return focus = .key
            }
            await look()
            guard folderLook.problem.isEmpty else { return focus = .folder }
        }
        let ring = Task {
            try? await Task.sleep(for: .milliseconds(300))
            if !Task.isCancelled { showsRing = true }
        }
        problem = await model.createDraftProject() ?? ""
        ring.cancel()
        showsRing = false
    }
}

/// Why a field was refused, under it.
struct Problem: View {
    let text: String

    init(_ text: String) { self.text = text }

    var body: some View {
        if !text.isEmpty {
            Label(text, systemImage: "exclamationmark.circle")
                .font(Typo.small)
                .foregroundStyle(Tone.late)
                .fixedSize(horizontal: false, vertical: true)
                .onAppear { AccessibilityNotification.Announcement(text).post() }
        }
    }
}

/// The colors of a project's theme in a circle.
struct ThemeDot: View {
    let project: Project

    var body: some View {
        Circle()
            .fill(LinearGradient(colors: SpaceTheme.colors(of: project), startPoint: .topLeading, endPoint: .bottomTrailing))
            .frame(width: 18, height: 18)
            .accessibilityHidden(true)
    }
}

extension View {
    /// A form's text field, 38 pt high.
    func tallField(_ isFocused: Bool) -> some View {
        textFieldStyle(.plain).padding(.horizontal, 11).frame(height: 38).fieldFrame(isFocused: isFocused)
    }
}

/// The page past the last project in the sidebar: a swipe that lands here opens the form.
struct PlusPage: View {
    let model: AppModel

    var body: some View {
        VStack(spacing: 10) {
            Spacer()
            Button { model.beginNewProject() } label: {
                Image(systemName: "plus")
                    .font(.system(size: 22, weight: .semibold))
                    .foregroundStyle(Tone.page)
                    .frame(width: 52, height: 52)
                    .background(Circle().fill(Tone.text))
                    .contentShape(Circle())
            }
            .buttonStyle(.plain)
            .help("New Project (⇧⌘N)")
            Text("New project").foregroundStyle(Tone.text2)
            Spacer()
            Spacer()
        }
        .font(Typo.text)
        .frame(maxWidth: .infinity)
    }
}

/// On the Overview of a project that was just made, until it is closed or the first agent has worked in it.
struct AccessCard: View {
    let model: AppModel
    let project: Project
    @AppStorage(SettingKey.accessCard) private var shownFor = ""
    @ViewState private var isInstalled = AgentCommand.isInstalled
    @ViewState private var agent: String?

    var body: some View {
        if shownFor == project.id {
            HStack(alignment: .top, spacing: 12) {
                VStack(alignment: .leading, spacing: 12) {
                    if let agent {
                        Label { Text("\(agent) is connected").font(Typo.strong) } icon: { Image(systemName: "checkmark").foregroundStyle(Tone.done) }
                    } else {
                        Text("Give your AI access").font(Typo.strong)
                        HStack {
                            Label {
                                Text(isInstalled ? "The tavlane command is installed." : "The tavlane command is not installed yet.").foregroundStyle(Tone.text2)
                            } icon: {
                                Image(systemName: isInstalled ? "checkmark" : "exclamationmark.circle").foregroundStyle(isInstalled ? Tone.done : Tone.today)
                            }
                            Spacer()
                            if !isInstalled {
                                Button("Install") {
                                    model.attempt { try AgentCommand.install() }
                                    isInstalled = AgentCommand.isInstalled
                                }
                                .control()
                            }
                        }
                        Text("Copy the set-up for your tool, and run it once in a terminal. Cursor, VS Code, and others take it in their mcp.json.")
                            .font(Typo.small).foregroundStyle(Tone.text2)
                        FlowLayout(spacing: 6) {
                            ForEach(AgentTool.all) { tool in
                                Button(tool.name) { model.copy(tool.setUp(command: AgentCommand.path), says: "Set-up for \(tool.name) copied. \(tool.help)") }
                                    .control()
                                    .help("Copy its set-up")
                            }
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                Button { shownFor = "" } label: { Image(systemName: "xmark") }.iconControl("Close")
            }
            .card(padding: 16)
            .task(id: model.storeRevision) {
                let agents: [ProjectAgent] = (try? model.store.call("project_agents", ["project_id": project.id])) ?? []
                agent = agents.first?.actor
            }
            .task(id: agent) {
                guard agent != nil else { return }
                try? await Task.sleep(for: .seconds(4))
                if !Task.isCancelled { shownFor = "" }
            }
        }
    }
}
