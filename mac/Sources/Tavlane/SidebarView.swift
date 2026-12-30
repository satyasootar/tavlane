import TavlaneCore
import SwiftUI

/// The sidebar shows one project: its name, which opens the list of all projects, New task, Home, the
/// project's pages, its pins, what an agent works on, and a row of icons. A two-finger swipe (or the
/// mouse's back and forward buttons) slides to the next project, and the theme blends along.
struct SidebarView: View {
    @Bindable var model: AppModel
    @AppStorage(SettingKey.themeTint) private var tint: ThemeTint = .window
    @Environment(\.colorScheme) private var systemScheme
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        let scheme = model.spaceScheme(tint: tint) ?? systemScheme
        VStack(spacing: 0) {
            // The traffic lights' row. It drags the window, as a title bar does.
            Color.clear
                .frame(height: Sidebar.titleBarRowHeight)
                .contentShape(Rectangle())
                .gesture(WindowDragGesture())
                .allowsWindowActivationEvents(true)
            PagerPages(model: model)
            SidebarFooter(model: model)
        }
        .environment(\.sidebarInk, model.sidebarInk(tint: tint, scheme: scheme, contrast: contrast))
        .environment(\.colorScheme, scheme)
        .background(SwipeCatcher { event, inside in
            model.pager.handle(event, inside: inside, model: model)
        })
        .background(SidebarMenuFallback { model.sidebarFallbackMenu() })
    }
}

// MARK: Inks

/// What the sidebar writes and marks with. Over a project theme it is black or white at the opacity that
/// reads on every color of the gradient, so nothing opaque lies on the theme.
nonisolated struct SidebarInk: Equatable, Sendable {
    let title: Color
    let text: Color
    let faint: Color
    let hover: Color
    let selected: Color
    let line: Color
    let edge: Color
    let card: Color
    let late: Color
}

private nonisolated struct SidebarInkKey: EnvironmentKey {
    static let defaultValue: SidebarInk? = nil
}

nonisolated extension EnvironmentValues {
    /// `nil` without a project theme: the app's own colors.
    var sidebarInk: SidebarInk? {
        get { self[SidebarInkKey.self] }
        set { self[SidebarInkKey.self] = newValue }
    }
}

extension SidebarInk {
    static var plain: SidebarInk {
        SidebarInk(
            title: Tone.text, text: Tone.text2, faint: Tone.text3, hover: Tone.hover, selected: Tone.selected,
            line: Tone.line, edge: Tone.strongLine, card: Tone.raised, late: Tone.late)
    }
}

extension AppModel {
    /// The light or dark mode of the project whose page leads the sidebar; `nil` follows the system.
    func spaceScheme(tint: ThemeTint) -> ColorScheme? {
        guard tint != .off else { return nil }
        let id = pager.leadingID ?? pager.currentID(model: self)
        return SpaceTheme(id.flatMap(project(withID:))).colorScheme
    }

    func sidebarInk(tint: ThemeTint, scheme: ColorScheme, contrast: ColorSchemeContrast) -> SidebarInk {
        guard tint != .off, contrast != .increased else { return .plain }
        let id = pager.leadingID ?? pager.currentID(model: self)
        return SpaceTheme(id.flatMap(project(withID:))).ink(isDark: scheme == .dark)
    }

    /// The page frame setting, for the menu (views read it with `@AppStorage`).
    var showsPageFrame: Bool {
        get { defaults.bool(forKey: SettingKey.pageFrame) }
        set { defaults.set(newValue, forKey: SettingKey.pageFrame) }
    }

    /// The whole sidebar, not its strip of icons: wanted, and the window has room for it.
    var showsFullSidebar: Bool { isSidebarVisible && !isSidebarNarrow }

    /// ⌘S. In a narrow window the sidebar comes in over the page instead.
    func toggleSidebar() {
        if isSidebarNarrow && isSidebarVisible {
            isSidebarPeeking.toggle()
        } else {
            isSidebarVisible.toggle()
        }
    }

    /// For what opens beside the sidebar: with the strip showing, the sidebar peeks in while it is open.
    func revealSidebar() {
        if !showsFullSidebar { isSidebarPeeking = true }
    }

    /// Something of the sidebar is open, so it doesn't slide away under it.
    var holdsSidebar: Bool {
        themeEditorProjectID != nil || iconEditorProjectID != nil || isShowingProjectList || renamingProjectID != nil
            || projectDraft != nil
    }
}

// MARK: Pages

/// The current project's page, and its neighbor while one slides in.
private struct PagerPages: View {
    let model: AppModel

    var body: some View {
        let pager = model.pager
        GeometryReader { geometry in
            ZStack(alignment: .top) {
                // Both pages move as one strip, so they can never drift apart mid-animation.
                ZStack(alignment: .top) {
                    ForEach(visiblePages, id: \.id) { page in
                        Group {
                            if page.id == SpacePager.draftID {
                                if model.projectDraft != nil {
                                    NewProjectPage(model: model)
                                } else {
                                    PlusPage(model: model)
                                }
                            } else if let project = model.project(withID: page.id) {
                                SpacePage(model: model, project: project, isCurrent: page.isCurrent)
                            }
                        }
                        .frame(width: geometry.size.width, height: geometry.size.height, alignment: .top)
                        .offset(x: page.isCurrent ? 0 : pager.neighborSide * geometry.size.width)
                    }
                }
                .offset(x: pager.offset)
                if model.projects.isEmpty && model.projectDraft == nil && pager.neighborID == nil {
                    ContentUnavailableView {
                        Label("No Projects", systemImage: "folder")
                    } description: {
                        Text("Projects show here one at a time.")
                    } actions: {
                        Button("New Project") { model.beginNewProject() }
                            .control(.primary)
                    }
                }
            }
            .frame(width: geometry.size.width, height: geometry.size.height, alignment: .top)
            .onChange(of: geometry.size.width, initial: true) { pager.width = max(1, geometry.size.width) }
        }
        .clipped()
    }

    private var visiblePages: [(id: String, isCurrent: Bool)] {
        var pages: [(id: String, isCurrent: Bool)] = []
        let currentID = model.pager.currentID(model: model)
        if let currentID, currentID == SpacePager.draftID || model.project(withID: currentID) != nil {
            pages.append((currentID, true))
        }
        if let id = model.pager.neighborID, id != currentID {
            pages.append((id, false))
        }
        return pages
    }
}

/// One project's sidebar page.
private struct SpacePage: View {
    let model: AppModel
    let project: Project
    let isCurrent: Bool
    @AppStorage(SettingKey.sidebarShowsPlanning) private var showsPlanning = false
    @AppStorage(SettingKey.sidebarShowsUpNext) private var showsUpNext = true
    @Namespace private var fill

    private var isOpen: Bool {
        model.destination == .project(project.id)
    }

    var body: some View {
        VStack(spacing: 0) {
            ProjectSwitcher(model: model, project: project, isCurrent: isCurrent)
                .appKitPopover(isPresented: isEditingTheme, arrowEdge: .trailing) {
                    ThemeEditor(model: model, project: project)
                }
            NewTaskButton(model: model)
                .padding(.bottom, 8)
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    SidebarRow(title: "Home", symbol: "house", isSelected: model.destination == .home, fill: fill) {
                        model.destination = .home
                    }
                    .padding(.bottom, 12)
                    pages
                    PinnedSection(model: model, project: project)
                    if showsPlanning { planning }
                }
                .padding(.bottom, 12)
                .animation(Motion.slide, value: selection)
            }
            .scrollIndicators(.never)
            if showsUpNext, let task = model.sidebarTask(of: project) {
                SidebarCard(model: model, task: task)
            }
        }
        .padding(.horizontal, 8)
        .contextMenu {
            ProjectMenu(model: model, project: project)
            Divider()
            Button("New Project…") { model.beginNewProject() }
        }
    }

    /// What the fill slides between.
    private var selection: String {
        isOpen ? model.projectTab.rawValue : "home"
    }

    private var pages: some View {
        let tasks = model.tasks(forProject: project.id)
        let openCount = tasks.count(where: { $0.status != .done })
        let late = tasks.count(where: { $0.status != .done && $0.dueDate.map(Day.isOverdue) == true })
        return ForEach(ProjectTab.pages) { tab in
            let count = tab == .workItems ? openCount : tab == .design ? model.designCount(forProject: project.id) : 0
            SidebarRow(
                title: tab.title, symbol: tab.symbol, detail: count > 0 ? "\(count)" : nil,
                lateHelp: tab == .workItems && late > 0 ? "\(late) late" : nil, isSelected: isSelected(tab), fill: fill
            ) { open(tab) }
        }
    }

    @ViewBuilder
    private var planning: some View {
        let modules = model.modules(forProject: project.id).filter { !$0.archived }
        let labels = model.labels(forProject: project.id)
        if !modules.isEmpty {
            let progress = model.moduleProgress(forProject: project.id)
            SidebarSection(model: model, id: "modules", title: "Modules") {
                ForEach(modules, id: \.id) { module in
                    SidebarRow(
                        title: module.name, symbol: "shippingbox", progress: progress[module.id] ?? ModuleProgress.empty,
                        isSelected: isOpen && model.projectTab == .workItems && model.moduleFilter == module.id
                    ) {
                        openFiltered { model.showWorkItems(module: module) }
                    }
                    .contextMenu {
                        PinMenuItem(model: model, kind: .module, itemID: module.id, projectID: project.id)
                    }
                }
            }
        }
        if !labels.isEmpty {
            SidebarSection(model: model, id: "labels", title: "Labels") {
                ForEach(labels, id: \.id) { label in
                    SidebarRow(
                        title: label.name, symbol: "circle.fill", tint: Palette.color(label.color),
                        isSelected: isOpen && model.projectTab == .workItems && model.labelFilter == [label.id]
                    ) {
                        openFiltered { model.showWorkItems(label: label) }
                    }
                }
            }
        }
    }

    private var isEditingTheme: Binding<Bool> {
        Binding(
            get: { isCurrent && model.themeEditorProjectID == project.id },
            set: { if !$0 && model.themeEditorProjectID == project.id { model.themeEditorProjectID = nil } }
        )
    }

    private func isSelected(_ tab: ProjectTab) -> Bool {
        guard isOpen, model.projectTab == tab else { return false }
        return tab != .workItems || !showsPlanning || (model.moduleFilter == nil && model.labelFilter.isEmpty)
    }

    private func open(_ tab: ProjectTab) {
        model.destination = .project(project.id)
        model.projectTab = tab
    }

    private func openFiltered(_ apply: () -> Void) {
        model.destination = .project(project.id)
        apply()
    }
}

extension AppModel {
    /// The task the sidebar's card shows: the one an agent is working on, else the top To Do item, which
    /// is what `tavlane next` gives.
    func sidebarTask(of project: Project) -> TaskItem? {
        tasks(forProject: project.id).first { $0.agentSession == .working && $0.status != .done }
            ?? home.projects.first { $0.projectId == project.id }?.upNext
    }
}

/// The project's tile (a click changes its icon), its name, which opens the list of all projects, and
/// Search. Renaming edits the name in place.
private struct ProjectSwitcher: View {
    let model: AppModel
    let project: Project
    let isCurrent: Bool
    @Environment(\.sidebarInk) private var ink
    @ViewState private var isHovered = false

    var body: some View {
        let ink = ink ?? .plain
        HStack(spacing: 2) {
            Button {
                model.iconEditorProjectID = project.id
            } label: {
                ProjectTile(icon: project.icon, size: 20)
                    .frame(width: 28, height: 28)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .foregroundStyle(ink.title)
            .help("Change Icon…")
            .accessibilityLabel("Change the icon of \(project.name)")
            .appKitPopover(isPresented: isEditingIcon, arrowEdge: .bottom) {
                IconPicker(icon: icon)
            }
            if model.renamingProjectID == project.id {
                TitleField(title: project.name, font: Typo.textStrong) { name in
                    model.renamingProjectID = nil
                    if let name = name?.trimmingCharacters(in: .whitespaces), !name.isEmpty, name != project.name {
                        model.renameProject(project, to: name)
                    }
                }
                .padding(.horizontal, 4)
            } else {
                Button {
                    model.isShowingProjectList.toggle()
                } label: {
                    HStack(spacing: 6) {
                        Text(project.name).font(Typo.textStrong).lineLimit(1)
                        Image(systemName: "chevron.up.chevron.down")
                            .font(.system(size: 9, weight: .semibold))
                            .foregroundStyle(ink.faint)
                        Spacer(minLength: 0)
                    }
                    .foregroundStyle(ink.title)
                    .padding(.horizontal, 4)
                    .frame(height: 28)
                    .background(isHovered ? ink.hover : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .onHover { isHovered = $0 }
                .help("All Projects (⌘P)")
                .accessibilityLabel("\(project.name), all projects")
                .appKitPopover(isPresented: isShowingList, arrowEdge: .bottom) {
                    ProjectList(model: model)
                }
            }
            SidebarIcon(symbol: "magnifyingglass", help: "Search and Commands (⌘K)") { model.isSearching = true }
        }
        .frame(height: 44)
    }

    private var isShowingList: Binding<Bool> {
        Binding(
            get: { isCurrent && model.isShowingProjectList },
            set: { model.isShowingProjectList = $0 }
        )
    }

    private var isEditingIcon: Binding<Bool> {
        Binding(
            get: { isCurrent && model.iconEditorProjectID == project.id },
            set: { if !$0 && model.iconEditorProjectID == project.id { model.iconEditorProjectID = nil } }
        )
    }

    /// Saves each pick right away, so it shows everywhere while the popover is open.
    private var icon: Binding<String> {
        Binding(
            get: { model.project(withID: project.id)?.icon ?? project.icon },
            set: { value in
                guard var current = model.project(withID: project.id) else { return }
                current.icon = value
                model.updateProject(current)
            }
        )
    }
}

private struct NewTaskButton: View {
    let model: AppModel
    @Environment(\.sidebarInk) private var ink
    @ViewState private var isHovered = false

    var body: some View {
        let ink = ink ?? .plain
        let shape = RoundedRectangle(cornerRadius: 6, style: .continuous)
        Button {
            model.beginNewTask()
        } label: {
            HStack(spacing: 8) {
                Image(systemName: "plus").font(.system(size: 12, weight: .medium)).frame(width: 18)
                Text("New task")
                Spacer(minLength: 4)
                Text("⌘N").font(Typo.small).foregroundStyle(ink.faint)
            }
            .foregroundStyle(ink.title)
            .padding(.horizontal, 8)
            .frame(height: 30)
            .background(isHovered ? ink.hover : ink.card, in: shape)
            .overlay { shape.strokeBorder(ink.edge) }
            .contentShape(shape)
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .help("New Task (⌘N)")
    }
}

/// The live card: a task an agent works on, with a dot that breathes, or what is up next.
private struct SidebarCard: View {
    let model: AppModel
    let task: TaskItem
    @Environment(\.sidebarInk) private var ink
    @ViewState private var isHovered = false

    var body: some View {
        let ink = ink ?? .plain
        let shape = RoundedRectangle(cornerRadius: 8, style: .continuous)
        let isWorking = task.agentSession == .working
        let isLate = task.dueDate.map(Day.isOverdue) == true
        Button {
            model.open(task)
        } label: {
            VStack(alignment: .leading, spacing: 4) {
                HStack(spacing: 7) {
                    if isWorking { LiveDot() }
                    Text(isWorking ? "\(task.agent) is working" : upNext(isLate))
                        .foregroundStyle(!isWorking && isLate ? ink.late : ink.text)
                }
                .font(Typo.small)
                Text(task.title)
                    .font(Typo.textStrong)
                    .foregroundStyle(ink.title)
            }
            .lineLimit(1)
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(.horizontal, 10)
            .padding(.vertical, 8)
            .background(ink.card.opacity(isHovered ? 0.7 : 1), in: shape)
            .overlay { shape.strokeBorder(ink.line) }
            .contentShape(shape)
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .padding(.vertical, 8)
        .help("Open \(model.identifier(of: task))")
    }

    private func upNext(_ isLate: Bool) -> String {
        guard let day = task.dueDate else { return "Up next" }
        return "Up next, \(isLate ? "late" : "due") \(Day.label(for: day))"
    }
}

/// Settings, Archive, a connector that needs attention, and at the right Hide sidebar.
private struct SidebarFooter: View {
    let model: AppModel

    var body: some View {
        HStack(spacing: 2) {
            SettingsIcon()
            SidebarIcon(symbol: "archivebox", help: "Archive") { model.openArchive() }
            ConnectorIcon(model: model)
            Spacer()
            SidebarIcon(symbol: "sidebar.left", help: "Hide Sidebar (⌘S)") { model.toggleSidebar() }
        }
        .padding(.horizontal, 8)
        .padding(.bottom, 8)
        .padding(.top, 2)
    }
}

extension AppModel {
    func openArchive() {
        if let project = spaceProject { archiveProjectID = project.id }
    }
}

/// A 28 pt icon of the sidebar and its strip.
struct SidebarIcon: View {
    let symbol: String
    let help: String
    var isSelected = false
    let action: () -> Void

    var body: some View {
        Button(action: action) { Image(systemName: symbol) }
            .buttonStyle(SidebarIconStyle(isSelected: isSelected))
            .help(help)
            .accessibilityLabel(help)
    }
}

private struct SidebarIconStyle: ButtonStyle {
    var isSelected = false

    func makeBody(configuration: Configuration) -> some View {
        Face(isSelected: isSelected, isPressed: configuration.isPressed) { configuration.label }
    }

    private struct Face<Icon: View>: View {
        let isSelected: Bool
        let isPressed: Bool
        @ViewBuilder let icon: () -> Icon
        @Environment(\.sidebarInk) private var ink
        @ViewState private var isHovered = false

        var body: some View {
            let ink = ink ?? .plain
            icon()
                .font(.system(size: 13, weight: .medium))
                .foregroundStyle(isSelected || isHovered ? ink.title : ink.text)
                .frame(width: 28, height: 28)
                .background(
                    isSelected || isPressed ? ink.selected : isHovered ? ink.hover : .clear,
                    in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                .contentShape(Rectangle())
                .onHover { isHovered = $0 }
        }
    }
}

private struct SettingsIcon: View {
    var body: some View {
        SettingsLink { Image(systemName: "gearshape") }
            .buttonStyle(SidebarIconStyle())
            .help("Settings (⌘,)")
            .accessibilityLabel("Settings")
    }
}

/// Shows while a connector's last run needs a look.
private struct ConnectorIcon: View {
    let model: AppModel

    var body: some View {
        if let first = model.connectorsNeedingAttention.first {
            SidebarIcon(symbol: "puzzlepiece.extension", help: "\(first.name): \(first.attention)") { model.showConnectors() }
                .overlay(alignment: .topTrailing) {
                    Circle().fill(Tone.inProgress).frame(width: 7, height: 7).offset(x: -3, y: 3).allowsHitTesting(false)
                }
        }
    }
}

// MARK: The strip

/// The hidden sidebar: 52 pt of icons.
struct SidebarRail: View {
    let model: AppModel
    @AppStorage(SettingKey.themeTint) private var tint: ThemeTint = .window
    @Environment(\.colorScheme) private var systemScheme
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        let scheme = model.spaceScheme(tint: tint) ?? systemScheme
        VStack(spacing: 2) {
            Color.clear.frame(height: Sidebar.titleBarRowHeight)
            SidebarIcon(symbol: "magnifyingglass", help: "Search and Commands (⌘K)") { model.isSearching = true }
            SidebarIcon(symbol: "plus", help: "New Task (⌘N)") { model.beginNewTask() }
            SidebarIcon(symbol: "house", help: "Home (⌘0)", isSelected: model.destination == .home) { model.destination = .home }
                .padding(.vertical, 10)
            if let project = model.spaceProject {
                ForEach(ProjectTab.pages) { tab in
                    SidebarIcon(
                        symbol: tab.symbol, help: tab.title,
                        isSelected: model.destination == .project(project.id) && model.projectTab == tab
                    ) {
                        model.destination = .project(project.id)
                        model.projectTab = tab
                    }
                }
            }
            Spacer(minLength: 0)
            if let project = model.spaceProject, let task = model.sidebarTask(of: project), task.agentSession == .working {
                Button { model.open(task) } label: { LiveDot() }
                    .buttonStyle(SidebarIconStyle())
                    .help("\(task.agent) is working on \(task.title)")
            }
            ConnectorIcon(model: model)
            SettingsIcon()
            SidebarIcon(symbol: "archivebox", help: "Archive") { model.openArchive() }
            SidebarIcon(symbol: "sidebar.left", help: "Show Sidebar (⌘S)") { model.toggleSidebar() }
        }
        .padding(.bottom, 8)
        .frame(width: Sidebar.railWidth)
        .environment(\.sidebarInk, model.sidebarInk(tint: tint, scheme: scheme, contrast: contrast))
        .environment(\.colorScheme, scheme)
    }
}

// MARK: Rows

/// A sidebar line with an icon, a title, and a count or an id at the right.
struct SidebarRow: View {
    let title: String
    let symbol: String
    var detail: String?
    /// The detail is in the late color, and this says why.
    var lateHelp: String?
    /// Colors the icon, for labels.
    var tint: Color?
    /// For modules: a progress ring in place of the icon, with its numbers as the row's tooltip.
    var progress: ModuleProgress?
    /// For tasks: the status ring in place of the icon.
    var status: StatusIcon?
    let isSelected: Bool
    /// Rows that share one let the selected fill slide between them.
    var fill: Namespace.ID?
    let action: () -> Void
    @Environment(\.sidebarInk) private var ink
    @ViewState private var isHovered = false

    /// A tap target with a button's accessibility, not a `Button`: a button brings its own keyboard
    /// focus view and focus ring, about 80 KB a row, and the sidebar rebuilds its rows on every
    /// project switch. (⌘1 to ⌘4 and the Go menu reach the same places from the keyboard.)
    var body: some View {
        // Only rows with something to say carry a tooltip, so the others stay light.
        if let help = progress?.summary ?? lateHelp {
            row.help(help)
        } else {
            row
        }
    }

    private var row: some View {
        label
            .onTapGesture(perform: action)
            .onHover { isHovered = $0 }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(isSelected ? [.isButton, .isSelected] : .isButton)
            .accessibilityAction(.default, action)
    }

    private var label: some View {
        let ink = ink ?? .plain
        return HStack(spacing: 8) {
            icon(ink).frame(width: 18)
            Text(title)
                .font(isSelected ? Typo.textStrong : Typo.text)
                .foregroundStyle(isSelected ? ink.title : ink.text)
                .lineLimit(1)
            Spacer(minLength: 4)
            if let detail {
                Text(detail).font(Typo.small).foregroundStyle(lateHelp == nil ? ink.faint : ink.late)
            }
        }
        .padding(.horizontal, 8)
        .frame(height: 30)
        .background {
            if isSelected {
                let shape = RoundedRectangle(cornerRadius: 6, style: .continuous).fill(ink.selected)
                if let fill { shape.matchedGeometryEffect(id: "selected", in: fill) } else { shape }
            } else if isHovered {
                RoundedRectangle(cornerRadius: 6, style: .continuous).fill(ink.hover)
            }
        }
        .contentShape(Rectangle())
    }

    @ViewBuilder
    private func icon(_ ink: SidebarInk) -> some View {
        if let progress {
            ProgressRing(progress: progress)
        } else if let status {
            status
        } else {
            Image(systemName: symbol)
                .font(.system(size: tint == nil ? 13 : 8))
                .foregroundStyle(tint ?? (isSelected ? ink.title : ink.text))
        }
    }
}

extension ProjectTab {
    /// The pages the sidebar lists. Labels are in the project's settings.
    static let pages: [ProjectTab] = [.overview, .workItems, .design, .modules]

    var symbol: String {
        switch self {
        case .overview: "square.grid.2x2"
        case .workItems: "checklist"
        case .labels: "tag"
        case .modules: "shippingbox"
        case .design: "point.3.connected.trianglepath.dotted"
        }
    }
}
