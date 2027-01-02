import AppKit
import SwiftUI

enum SettingsTab: String, CaseIterable {
    /// `board` is the Tasks group: its name in saved settings is the older one.
    case general, appearance, board, agents, connectors, data, about
}

/// The Settings window, laid out like System Settings: the panes in a sidebar with a search field
/// above them, the chosen pane on the right. Typing lists the matching settings (`SettingEntry`) by
/// pane; picking one, or Return for the first, opens its pane, scrolls to the row, and highlights it.
/// ⌘K hands over a setting the same way through `model.revealedSetting`.
struct SettingsView: View {
    let model: AppModel?
    @AppStorage(SettingKey.settingsTab) private var tab: SettingsTab = .general
    @ViewState private var query = ""
    /// The sidebar row: a pane's entry, or a search result's.
    @ViewState private var selection: String?
    /// The row being pointed out; it clears itself after a moment.
    @ViewState private var revealed: String?
    /// Bumped by ⌘F to put the keyboard in the search field.
    @ViewState private var searchFocusRequest = 0

    var body: some View {
        NavigationSplitView {
            sidebar
                .toolbar(removing: .sidebarToggle)
                .navigationSplitViewColumnWidth(min: 200, ideal: 200, max: 200)
        } detail: {
            ScrollViewReader { proxy in
                pane
                    .navigationTitle(tab.title)
                    // One surface under the title, like System Settings: no separate toolbar strip.
                    .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
                    .task(id: revealed) { await point(to: revealed, with: proxy) }
            }
        }
        .background(FixedSidebar())
        .background(SettingsWindowSetup())
        .background {
            Button("Search Settings") { searchFocusRequest += 1 }
                .keyboardShortcut("f")
                .opacity(0)
                .allowsHitTesting(false)
                .accessibilityHidden(true)
        }
        .background {
            // Esc clears a search first, then closes the window.
            Button("Close Settings") {
                if query.isEmpty { NSApp.keyWindow?.performClose(nil) } else { query = "" }
            }
            .keyboardShortcut(.cancelAction)
            .opacity(0)
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
        .frame(minWidth: 720, idealWidth: 880, maxWidth: .infinity, minHeight: 380, idealHeight: 700, maxHeight: .infinity)
        .environment(\.revealedSetting, revealed)
        .onAppear { selection = SettingEntry.paneID(tab) }
        .onChange(of: selection) { open(selection) }
        .onChange(of: tab) { if query.isEmpty { selection = SettingEntry.paneID(tab) } }
        .onChange(of: query) { selection = query.isEmpty ? SettingEntry.paneID(tab) : nil }
        .onChange(of: model?.revealedSetting, initial: true) {
            guard let id = model?.revealedSetting else { return }
            query = ""
            selection = SettingEntry.paneID(SettingEntry.all.first { $0.id == id }?.pane ?? tab)
            open(id)
        }
    }

    private var results: [SettingEntry] {
        SettingEntry.matching(query).filter { !$0.isPane }
    }

    /// The search field stays put above the panes; only the list under it scrolls.
    private var sidebar: some View {
        VStack(spacing: 0) {
            SidebarSearchField(placeholder: "Search", text: $query, focusRequest: searchFocusRequest) {
                selection = results.first?.id
            }
            .padding(.horizontal, 10)
            .padding(.bottom, 8)
            paneList
        }
    }

    private var paneList: some View {
        List(selection: $selection) {
            if query.isEmpty {
                ForEach(SettingsTab.allCases, id: \.self) { pane in
                    Label(pane.title, systemImage: pane.symbol)
                        .tag(SettingEntry.paneID(pane))
                }
            } else {
                let matches = results
                ForEach(SettingsTab.allCases, id: \.self) { pane in
                    let found = matches.filter { $0.pane == pane }
                    if !found.isEmpty {
                        Section(pane.title) {
                            ForEach(found) { entry in
                                Text(entry.title)
                                    .tag(entry.id)
                            }
                        }
                    }
                }
            }
        }
        .overlay {
            if !query.isEmpty && results.isEmpty {
                ContentUnavailableView.search(text: query)
            }
        }
    }

    @ViewBuilder
    private var pane: some View {
        switch tab {
        case .general: GeneralSettings()
        case .appearance: AppearanceSettings(model: model)
        case .board: BoardSettings(model: model)
        case .data: DataSettings(model: model)
        case .connectors: ConnectorsSettings(model: model)
        case .agents: AgentsSettings(model: model)
        case .about: AboutSettings()
        }
    }

    /// Shows the pane of the entry `id`, and points out its row unless it is the pane itself.
    private func open(_ id: String?) {
        guard let id, let entry = SettingEntry.all.first(where: { $0.id == id }) else { return }
        tab = entry.pane
        if !entry.isPane { revealed = entry.id }
    }

    private func point(to id: String?, with proxy: ScrollViewProxy) async {
        guard let id else { return }
        do {
            // A pane chosen with the row appears in this same update; let it lay out first.
            try await Task.sleep(for: .milliseconds(80))
            withAnimation(Motion.makeRoom) { proxy.scrollTo(id, anchor: .center) }
            try await Task.sleep(for: .seconds(1.6))
        } catch {
            return
        }
        withAnimation(Motion.quick) { revealed = nil }
        model?.revealedSetting = nil
    }
}

private struct GeneralSettings: View {
    @AppStorage(SettingKey.commitDestination) private var commitDestination: CommitDestination = .tavlane
    @AppStorage(SettingKey.launchPage) private var launchPage: LaunchPage = .lastProject
    @AppStorage(SettingKey.confirmDeletes) private var confirmDeletes = true
    @AppStorage(SettingKey.checkForUpdates) private var checksForUpdates = true

    var body: some View {
        Form {
            Picker(selection: $launchPage) {
                ForEach(LaunchPage.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.launchPage) }
            .settingAnchor(.launchPage)
            Picker(selection: $commitDestination) {
                ForEach(CommitDestination.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.commitDestination) }
            .settingAnchor(.commitDestination)
            Toggle(isOn: $confirmDeletes) { SettingLabel(.confirmDeletes) }
                .settingAnchor(.confirmDeletes)
            Toggle(isOn: $checksForUpdates) { SettingLabel(.checkForUpdates) }
                .settingAnchor(.checkForUpdates)
            SettingsSidebarSection()
        }
        .formStyle(.grouped)
    }
}

private struct SettingsSidebarSection: View {
    @AppStorage(SettingKey.swipeBetweenProjects) private var swipes = true
    @AppStorage(SettingKey.sidebarShowsPlanning) private var showsPlanning = false
    @AppStorage(SettingKey.sidebarShowsUpNext) private var showsUpNext = true
    @AppStorage(SettingKey.sidebarAutoHides) private var autoHides = true

    var body: some View {
        Section(SettingEntry.sidebarSection) {
            Toggle(isOn: $autoHides) { SettingLabel(.sidebarAutoHides) }
                .settingAnchor(.sidebarAutoHides)
            Toggle(isOn: $swipes) { SettingLabel(.swipeBetweenProjects) }
                .settingAnchor(.swipeBetweenProjects)
            Toggle(isOn: $showsPlanning) { SettingLabel(.sidebarShowsPlanning) }
                .settingAnchor(.sidebarShowsPlanning)
            Toggle(isOn: $showsUpNext) { SettingLabel(.sidebarShowsUpNext) }
                .settingAnchor(.sidebarShowsUpNext)
        }
    }
}

private struct AppearanceSettings: View {
    let model: AppModel?
    @AppStorage(SettingKey.themeTint) private var tint: ThemeTint = .window
    @AppStorage(SettingKey.appearance) private var appearance: AppAppearance = .system
    @AppStorage(SettingKey.accent) private var accent: AccentChoice = .project
    @AppStorage(SettingKey.textSize) private var textSize = 100
    @AppStorage(SettingKey.interfaceStyle) private var interfaceStyle: SurfaceStyle = .solid
    @AppStorage(SettingKey.density) private var density: CardDensity = .comfortable
    @AppStorage(SettingKey.animations) private var animations = true

    var body: some View {
        Form {
            Picker(selection: $appearance) {
                ForEach(AppAppearance.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.appearance) }
            .pickerStyle(.segmented)
            .settingAnchor(.appearance)
            LabeledContent {
                HStack(spacing: 8) {
                    ForEach(AccentChoice.allCases) { choice in
                        Button {
                            accent = choice
                        } label: {
                            Circle()
                                .fill(Accent.shared.color(for: choice))
                                .overlay {
                                    if choice == .system || choice == .project {
                                        Circle().strokeBorder(Tone.page.opacity(0.8), lineWidth: 1).padding(5)
                                    }
                                }
                                .frame(width: 18, height: 18)
                                .overlay {
                                    if accent == choice {
                                        Circle().strokeBorder(.primary.opacity(0.8), lineWidth: 2).padding(-3)
                                    }
                                }
                        }
                        .buttonStyle(.plain)
                        .help(choice.title)
                        .accessibilityLabel(choice.title)
                    }
                }
            } label: { SettingLabel(.accent) }
                .settingAnchor(.accent)
            Picker(selection: $textSize) {
                ForEach(TextSize.steps, id: \.self) { Text("\($0)%").tag($0) }
            } label: { SettingLabel(.textSize) }
            .settingAnchor(.textSize)
            Picker(selection: $interfaceStyle) {
                ForEach(SurfaceStyle.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.interfaceStyle) }
            .pickerStyle(.segmented)
            .settingAnchor(.interfaceStyle)
            Picker(selection: $density) {
                ForEach(CardDensity.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.density) }
            .pickerStyle(.segmented)
            .settingAnchor(.density)
            Toggle(isOn: $animations) { SettingLabel(.animations) }
                .settingAnchor(.animations)
            Section {
                Picker(selection: $tint) {
                    ForEach(ThemeTint.allCases) { Text($0.title).tag($0) }
                } label: { SettingLabel(.themeTint) }
                    .settingAnchor(.themeTint)
                HStack {
                    Spacer()
                    Button("Edit Theme…") { editTheme() }
                        .disabled(model?.spaceProject == nil)
                        .help(model?.spaceProject == nil ? "Open a project first" : "The colors of the open project")
                }
            }
            PageFrameSection()
            IconSection()
        }
        .formStyle(.grouped)
    }

    /// The panel opens beside the sidebar, in the main window.
    private func editTheme() {
        guard let model, let project = model.spaceProject else { return }
        NSApp.keyWindow?.performClose(nil)
        model.editTheme(of: project)
    }
}

/// The frame around the page: on or off, its width and corners, and full screen.
private struct PageFrameSection: View {
    @AppStorage(SettingKey.pageFrame) private var showsFrame = true
    @AppStorage(SettingKey.pageFrameWidth) private var frameWidth = PageFrame.defaultWidth
    @AppStorage(SettingKey.pageCornerRadius) private var cornerRadius = PageFrame.defaultCornerRadius
    @AppStorage(SettingKey.pageFrameInFullScreen) private var inFullScreen: FullScreenFrame = .keep

    var body: some View {
        Section {
            Toggle(isOn: $showsFrame) { SettingLabel(.pageFrame) }
                .settingAnchor(.pageFrame)
            LabeledContent(SettingEntry.pageFrameWidth.title) {
                HStack {
                    Slider(value: $frameWidth, in: PageFrame.widths, step: 1)
                        .frame(width: 160)
                    Text("\(Int(frameWidth)) pt")
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .frame(width: 40, alignment: .trailing)
                }
            }
            .disabled(!showsFrame)
            .settingAnchor(.pageFrameWidth)
            LabeledContent(SettingEntry.pageCornerRadius.title) {
                HStack {
                    Slider(value: $cornerRadius, in: PageFrame.cornerRadii, step: 1)
                        .frame(width: 160)
                    Text("\(Int(cornerRadius)) pt")
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .frame(width: 40, alignment: .trailing)
                }
            }
            .disabled(!showsFrame)
            .settingAnchor(.pageCornerRadius)
            Picker(selection: $inFullScreen) {
                ForEach(FullScreenFrame.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.pageFrameInFullScreen) }
            .disabled(!showsFrame)
            .settingAnchor(.pageFrameInFullScreen)
        } header: {
            Text(SettingEntry.pageFrameSection)
        } footer: {
            Text("The page sits on a rounded card with the project’s theme around it. ⌥⌘F turns the frame on or off.")
                .font(.caption)
                .multilineTextAlignment(.leading)
                .frame(maxWidth: .infinity, alignment: .leading)
                .foregroundStyle(.secondary)
        }
    }
}

private struct IconSection: View {
    @AppStorage(SettingKey.appIconLook) private var look: AppIconLook = .light

    var body: some View {
        Section {
            Picker(selection: $look) {
                ForEach(AppIconLook.allCases) { Text($0.title).tag($0) }
            } label: { SettingLabel(.appIconLook) }
                .pickerStyle(.segmented)
                .settingAnchor(.appIconLook)
            AppIconPicker(look: look)
                .settingAnchor(.appIcon)
        } header: {
            Text(SettingEntry.appIconSection)
        } footer: {
            SettingNote("The Dock icon changes right away and keeps its look in light and dark mode. Finder picks it up on the next build.")
        }
    }
}

private struct AppIconPicker: View {
    let look: AppIconLook
    @AppStorage(SettingKey.appIcon) private var appIcon: AppIconStyle = .standard

    var body: some View {
        LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 8), count: 5), spacing: 12) {
            ForEach(AppIconStyle.allCases) { style in
                Button {
                    appIcon = style
                } label: {
                    VStack(spacing: 6) {
                        AppIconTile(style: style, isDark: look.isDark)
                            .frame(width: 52, height: 52)
                            .shadow(color: .black.opacity(0.15), radius: 2, y: 1)
                            .padding(4)
                            .overlay {
                                if appIcon == style {
                                    RoundedRectangle(cornerRadius: 16, style: .continuous)
                                        .strokeBorder(.tint, lineWidth: 2.5)
                                }
                            }
                        Text(style.title)
                            .font(.caption)
                            .foregroundStyle(appIcon == style ? .primary : .secondary)
                    }
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(appIcon == style ? .isSelected : [])
            }
        }
        .padding(.vertical, 4)
    }
}

struct CardPropertyToggles: View {
    @AppStorage(SettingKey.showTaskID) private var showsID = true
    @AppStorage(SettingKey.showPriority) private var showsPriority = true
    @AppStorage(SettingKey.showLabels) private var showsLabels = true
    @AppStorage(SettingKey.showDueDate) private var showsDueDate = true
    @AppStorage(SettingKey.showModule) private var showsModule = true

    var body: some View {
        Toggle(isOn: $showsID) { SettingLabel(.showTaskID) }
            .settingAnchor(.showTaskID)
        Toggle(isOn: $showsPriority) { SettingLabel(.showPriority) }
            .settingAnchor(.showPriority)
        Toggle(isOn: $showsLabels) { SettingLabel(.showLabels) }
            .settingAnchor(.showLabels)
        Toggle(isOn: $showsDueDate) { SettingLabel(.showDueDate) }
            .settingAnchor(.showDueDate)
        Toggle(isOn: $showsModule) { SettingLabel(.showModule) }
            .settingAnchor(.showModule)
    }
}

/// What a card says only when asked to.
struct CardExtraToggles: View {
    @AppStorage(SettingKey.showKind) private var showsKind = false
    @AppStorage(SettingKey.showStartDate) private var showsStart = false
    @AppStorage(SettingKey.showCreatedBy) private var showsMaker = false

    var body: some View {
        Toggle(isOn: $showsKind) { SettingLabel(.showKind) }
            .settingAnchor(.showKind)
        Toggle(isOn: $showsStart) { SettingLabel(.showStartDate) }
            .settingAnchor(.showStartDate)
        Toggle(isOn: $showsMaker) { SettingLabel(.showCreatedBy) }
            .settingAnchor(.showCreatedBy)
    }
}

private struct BoardSettings: View {
    let model: AppModel?
    @AppStorage(SettingKey.newTaskPosition) private var newTaskPosition: NewTaskPosition = .top
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    @AppStorage(SettingKey.doneDisplay) private var doneDisplay: DoneDisplay = .collapsed
    @AppStorage(SettingKey.swimlanes) private var swimlanes: SwimlaneGroup = .none
    @AppStorage(SettingKey.showBacklogColumn) private var showsBacklog = true
    @AppStorage(SettingKey.cardStyle) private var cardStyle: SurfaceStyle = .solid

    var body: some View {
        Form {
            Section {
                Picker(selection: $newTaskPosition) {
                    ForEach(NewTaskPosition.allCases) { Text($0.title).tag($0) }
                } label: { SettingLabel(.newTaskPosition) }
                    .settingAnchor(.newTaskPosition)
                Picker(selection: $cardStyle) {
                    ForEach(SurfaceStyle.allCases) { Text($0.title).tag($0) }
                } label: { SettingLabel(.cardStyle) }
                .pickerStyle(.segmented)
                .settingAnchor(.cardStyle)
            }
            Section(SettingEntry.showOnCardsSection) {
                CardPropertyToggles()
                CardExtraToggles()
            }
            Section {
                Toggle(isOn: $showsBacklog) { SettingLabel(.showBacklogColumn) }
                    .settingAnchor(.showBacklogColumn)
                Picker(selection: $swimlanes) {
                    ForEach(SwimlaneGroup.allCases) { Text($0.title).tag($0) }
                } label: { SettingLabel(.swimlanes) }
                .settingAnchor(.swimlanes)
            }
            Section {
                Picker(selection: Binding(get: { doneDisplay }, set: { model?.setDoneDisplay($0) })) {
                    ForEach(DoneDisplay.allCases) { Text($0.title).tag($0) }
                } label: { SettingLabel(.doneDisplay) }
                .settingAnchor(.doneDisplay)
                Picker(selection: $doneWindow) {
                    ForEach(DoneWindow.allCases) { Text($0.title).tag($0) }
                } label: { SettingLabel(.doneWindow) }
                .settingAnchor(.doneWindow)
            }
        }
        .formStyle(.grouped)
    }
}

private struct DataSettings: View {
    let model: AppModel?
    @AppStorage(SettingKey.automaticBackups) private var automaticBackups = true
    @AppStorage(SettingKey.lastBackupAt) private var lastBackupAt: Double = 0

    var body: some View {
        Form {
            if let model {
                Section {
                    LabeledContent(SettingEntry.dataFile.title) {
                        Text(model.storePath)
                            .lineLimit(1)
                            .truncationMode(.middle)
                            .textSelection(.enabled)
                            .foregroundStyle(.secondary)
                    }
                    .settingAnchor(.dataFile)
                    HStack {
                        Spacer()
                        Button("Show in Finder") {
                            NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: model.storePath)])
                        }
                    }
                }
                Section {
                    Toggle(isOn: $automaticBackups) { SettingLabel(.automaticBackups) }
                        .settingAnchor(.automaticBackups)
                    LabeledContent(SettingEntry.lastBackup.title, value: lastBackupText)
                        .settingAnchor(.lastBackup)
                    HStack {
                        Spacer()
                        Button("Show Backups") {
                            let folder = Backups.folder(for: model.storePath)
                            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
                            NSWorkspace.shared.open(folder)
                        }
                        Button("Back Up Now") { Backups.backUp(model: model) }
                    }
                }
                Section {
                    HStack {
                        SettingLabel(.transfer)
                        Spacer()
                        Button("Import…") { DataTransfer.importFile(into: model) }
                        Button("Export…") { DataTransfer.exportFile(from: model) }
                    }
                    .settingAnchor(.transfer)
                }
                UsageSection(storePath: model.storePath)
            } else {
                Text("Your data could not be opened.")
                    .foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
    }

    private var lastBackupText: String {
        guard lastBackupAt > 0 else { return "Never" }
        return Date(timeIntervalSince1970: lastBackupAt).formatted(date: .abbreviated, time: .shortened)
    }
}

/// Read only while it is on screen.
private struct UsageSection: View {
    let storePath: String
    @ViewState private var memory = "…"
    @ViewState private var disk = "…"

    var body: some View {
        Section {
            LabeledContent { Text(memory).monospacedDigit() } label: { SettingLabel(.memory) }
                .settingAnchor(.memory)
            LabeledContent { Text(disk).monospacedDigit() } label: { SettingLabel(.disk) }
                .settingAnchor(.disk)
        }
        .task {
            disk = await Task.detached { [storePath] in Usage.disk(storePath) }.value.formatted(.byteCount(style: .file))
            while !Task.isCancelled {
                memory = Usage.memory().formatted(.byteCount(style: .memory))
                try? await Task.sleep(for: .seconds(2))
            }
        }
    }
}

nonisolated enum Usage {
    /// What Activity Monitor shows for this app.
    static func memory() -> Int64 {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<integer_t>.size)
        _ = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return Int64(info.phys_footprint)
    }

    /// The store with its log, and the folders of images, prototypes, connectors, and backups beside it.
    static func disk(_ storePath: String) -> Int64 {
        let folder = URL(filePath: storePath).deletingLastPathComponent()
        let files = FileManager.default.enumerator(at: folder, includingPropertiesForKeys: [.totalFileAllocatedSizeKey])
        var bytes: Int64 = 0
        while let file = files?.nextObject() as? URL {
            bytes += Int64((try? file.resourceValues(forKeys: [.totalFileAllocatedSizeKey]).totalFileAllocatedSize) ?? 0)
        }
        return bytes
    }
}

private struct AboutSettings: View {
    private static let repository = "https://github.com/satyasootar/tavlane"

    private var version: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "-" }

    private var issue: String {
        let about = "\n\nTavlane \(version), macOS \(ProcessInfo.processInfo.operatingSystemVersionString)"
        return "\(Self.repository)/issues/new?body=\(about.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? "")"
    }

    var body: some View {
        Form {
            LabeledContent(SettingEntry.version.title) { Text(version).monospacedDigit().textSelection(.enabled) }
                .settingAnchor(.version)
            link(.whatsNew, "Read", "\(Self.repository)/releases")
            link(.privacy, "Read", "\(Self.repository)/blob/main/PRIVACY.md")
            link(.source, "Open", Self.repository)
            link(.report, "Report", issue)
            link(.licences, "Read", "\(Self.repository)/blob/main/LICENSE")
        }
        .formStyle(.grouped)
    }

    private func link(_ entry: SettingEntry, _ title: String, _ address: String) -> some View {
        LabeledContent {
            Button(title) { if let url = URL(string: address) { NSWorkspace.shared.open(url) } }
        } label: { SettingLabel(entry) }
            .settingAnchor(entry)
    }
}
