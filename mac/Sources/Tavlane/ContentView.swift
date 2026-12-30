import TavlaneCore
import SwiftUI

/// The window: the sidebar at full height, and beside it a title strip over the page. There is no title
/// bar: the traffic lights sit in the sidebar's first 44 points, and in front of the strip's path while
/// the sidebar is its strip of icons.
struct ContentView: View {
    @Bindable var model: AppModel
    @AppStorage(SettingKey.sidebarWidth) private var sidebarWidth = Sidebar.defaultWidth
    @AppStorage(SettingKey.pageFrame) private var showsFrame = false
    @AppStorage(SettingKey.pageFrameWidth) private var frameWidth = PageFrame.defaultWidth
    @AppStorage(SettingKey.pageCornerRadius) private var cornerRadius = PageFrame.defaultCornerRadius
    @AppStorage(SettingKey.pageFrameInFullScreen) private var inFullScreen: FullScreenFrame = .keep
    @AppStorage(SettingKey.sidebarAutoHides) private var autoHides = true
    @ViewState private var isFullScreen = false
    /// Where the page still is on its way after the sidebar changed its width, which it does at once.
    @ViewState private var slide: CGFloat = 0

    private var inset: CGFloat {
        guard showsFrame, !(isFullScreen && inFullScreen == .hide) else { return 0 }
        return frameWidth.clamped(to: PageFrame.widths)
    }

    /// The colors of the open project's theme, or its own: what the accent is made from.
    private var accentSource: [Color] {
        model.selectedProject.map(SpaceTheme.colors(of:)) ?? []
    }

    var body: some View {
        let isFull = model.showsFullSidebar
        // Without a project the window is only New project.
        let hasSidebar = !model.projects.isEmpty
        let width = sidebarWidth.clamped(to: Sidebar.widths)
        ZStack(alignment: .leading) {
            HStack(spacing: 0) {
                Group {
                    if !hasSidebar {
                        Color.clear
                    } else if isFull {
                        SidebarView(model: model)
                            .overlay(alignment: .trailing) {
                                SidebarResizeHandle(width: $sidebarWidth)
                                    .offset(x: SidebarResizeHandle.hitWidth / 2)
                            }
                    } else {
                        SidebarRail(model: model)
                    }
                }
                .frame(width: !hasSidebar ? 0 : isFull ? width : Sidebar.railWidth)
                .zIndex(1)
                VStack(spacing: 0) {
                    TitleStrip(model: model, isBesideLights: !isFull && !isFullScreen)
                    PageCard(model: model, inset: inset, cornerRadius: inset > 0 ? cornerRadius : 10)
                }
                .offset(x: slide)
                // The page's color where the page isn't yet, so nothing shows behind it on its way.
                .background(alignment: .bottomTrailing) {
                    Tone.page.padding(.top, Sidebar.titleBarRowHeight).padding(.trailing, inset).padding(.bottom, inset)
                }
            }
            .onChange(of: isFull) {
                guard Motion.moves else { return }
                let distance = width - Sidebar.railWidth
                withTransaction(\.disablesAnimations, true) { slide = isFull ? -distance : distance }
                Task { withAnimation(Motion.panelIn) { slide = 0 } }
            }
            if !isFull, hasSidebar {
                if model.isSidebarPeeking {
                    PeekingSidebar(model: model, width: width)
                        .transition(.move(edge: .leading).combined(with: .opacity))
                        .zIndex(2)
                } else if autoHides {
                    // A thin strip along the left edge: pointing at it slides the sidebar in, like Arc.
                    Color.clear
                        .frame(width: 6)
                        .frame(maxHeight: .infinity)
                        .contentShape(Rectangle())
                        .onHover { if $0 { model.isSidebarPeeking = true } }
                }
            }
        }
        .animation(Motion.panelIn, value: model.isSidebarPeeking)
        .onChange(of: isFull) { model.isSidebarPeeking = false }
        .onGeometryChange(for: Bool.self) { $0.size.width < Sidebar.railBelow } action: { model.isSidebarNarrow = $0 }
        .background(MainWindowSetup())
        .background(alignment: .leading) { WindowBackground(model: model, sidebarWidth: !hasSidebar ? 0 : isFull ? width : Sidebar.railWidth) }
        .ignoresSafeArea()
        .overlay {
            if model.isSearching {
                SearchPalette(model: model)
                    .transition(.pop)
            }
        }
        .animation(Motion.popIn, value: model.isSearching)
        .overlay {
            if let draft = model.taskDraft {
                NewTaskSheet(model: model, draft: draft)
                    .id(draft.id)
                    .transition(.pop)
            }
        }
        .sheet(isPresented: Binding(get: { model.isAddingPrototype }, set: { model.isAddingPrototype = $0 })) {
            if let project = model.selectedProject { AddPrototypeSheet(model: model, project: project) }
        }
        .animation(Motion.popIn, value: model.taskDraft?.id)
        // Midnight: what is late, due, and new is another list.
        .onReceive(NotificationCenter.default.publisher(for: .NSCalendarDayChanged).receive(on: RunLoop.main)) { _ in model.reloadTasks() }
        .onChange(of: accentSource, initial: true) { Accent.shared.project = accentSource.first.map { NSColor($0) } }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didEnterFullScreenNotification)) { _ in
            isFullScreen = true
        }
        .onReceive(NotificationCenter.default.publisher(for: NSWindow.didExitFullScreenNotification)) { _ in
            isFullScreen = false
        }
        .sheet(item: $model.commitBeingViewed) { commit in
            CommitDetailSheet(commit: commit)
        }
        .sheet(item: Binding(
            get: { model.taskAddingLink.map(LinkedTask.init) },
            set: { model.taskAddingLink = $0?.task }
        )) { linked in
            AddLinkSheet(model: model, task: linked.task)
        }
        .sheet(item: Binding(
            get: { model.projectPendingDeletion.map(EditedProject.init) },
            set: { model.projectPendingDeletion = $0?.project }
        )) { shown in
            DeleteProjectSheet(model: model, project: shown.project)
        }
        .modifier(PlanningEditors(model: model))
        .modifier(ProjectPrompts(model: model))
        .modifier(LanePrompts(model: model))
        .modifier(TaskAndErrorPrompts(model: model))
    }
}

/// The strip over the page, 44 pt: where you are, then room that drags the window.
private struct TitleStrip: View {
    let model: AppModel
    /// The traffic lights reach past the strip of icons, so the path starts right of them.
    let isBesideLights: Bool
    @AppStorage(SettingKey.themeTint) private var tint: ThemeTint = .window
    @Environment(\.colorScheme) private var systemScheme
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        let scheme = tint == .window ? model.spaceScheme(tint: tint) ?? systemScheme : systemScheme
        let ink = tint == .window ? model.sidebarInk(tint: tint, scheme: scheme, contrast: contrast) : .plain
        HStack(spacing: 8) {
            if model.projectDraft != nil {
                if !model.projects.isEmpty { Text("New project").foregroundStyle(ink.title) }
            } else if let project = model.selectedProject {
                Text(project.name)
                    .foregroundStyle(ink.text)
                    .contextMenu { ProjectMenu(model: model, project: project) }
                Image(systemName: "chevron.right")
                    .font(.system(size: 9, weight: .semibold))
                    .foregroundStyle(ink.faint)
                if model.showsInsights, model.projectBeingEdited == nil {
                    Text(model.projectTab.title).foregroundStyle(ink.text).onTapGesture { model.closeInsights() }
                    Image(systemName: "chevron.right").font(.system(size: 9, weight: .semibold)).foregroundStyle(ink.faint)
                }
                Text(model.projectBeingEdited != nil ? "Project settings" : model.showsInsights ? "Insights" : model.projectTab.title).foregroundStyle(ink.title)
            } else {
                Text("Home").foregroundStyle(ink.title)
            }
            Spacer(minLength: 0)
        }
        .font(Typo.text)
        .lineLimit(1)
        .padding(.leading, isBesideLights ? Sidebar.trafficLightsWidth - Sidebar.railWidth + 8 : 16)
        .padding(.trailing, 16)
        .frame(height: Sidebar.titleBarRowHeight)
        .contentShape(Rectangle())
        .gesture(WindowDragGesture())
        .simultaneousGesture(TapGesture(count: 2).onEnded { NSApp.keyWindow?.performZoom(nil) })
        .allowsWindowActivationEvents(true)
        .environment(\.colorScheme, scheme)
    }
}

/// The hidden sidebar, slid in over the page while the pointer is on it. Leaving it slides it out, unless
/// something of it is open.
private struct PeekingSidebar: View {
    let model: AppModel
    let width: CGFloat
    @ViewState private var leaveTask: Task<Void, Never>?

    var body: some View {
        SidebarView(model: model)
            .frame(width: width)
            .background(alignment: .leading) { WindowBackground(model: model, sidebarWidth: width) }
            .clipShape(Rectangle())
            .overlay(alignment: .trailing) { Rectangle().fill(Tone.strongLine).frame(width: 1) }
            .shadow(color: .black.opacity(0.18), radius: 18, x: 4)
            .onHover { inside in
                leaveTask?.cancel()
                guard !inside else { return }
                // A short grace period, so crossing the gap to a popover or menu doesn't close it.
                leaveTask = Task {
                    repeat { try? await Task.sleep(for: .milliseconds(350)) } while !Task.isCancelled && model.holdsSidebar
                    if !Task.isCancelled { model.isSidebarPeeking = false }
                }
            }
    }
}

enum Sidebar {
    static let defaultWidth = 224.0
    /// Wide enough for long names, never so wide it crowds the board.
    static let widths = 200.0...320.0
    /// The hidden sidebar: a strip of icons.
    static let railWidth = 52.0
    /// A window narrower than this shows the strip.
    nonisolated static let railBelow = 860.0
    /// Room for the traffic lights at the top left of the window.
    static let trafficLightsWidth = TrafficLights.center.x + TrafficLights.spacing * 2 + 7 + 12
    /// The strip along the top of the window, which the traffic lights sit in.
    static let titleBarRowHeight = TrafficLights.center.y * 2
}

/// Behind the whole window: its own color, and the project's theme over it, all of it or only the
/// sidebar's part. Empty parts of it drag the window, as a title bar would.
private struct WindowBackground: View {
    let model: AppModel
    let sidebarWidth: CGFloat
    @AppStorage(SettingKey.themeTint) private var tint: ThemeTint = .window
    @Environment(\.colorScheme) private var systemScheme
    @Environment(\.colorSchemeContrast) private var contrast

    var body: some View {
        ZStack(alignment: .leading) {
            Tone.window
            if tint != .off && contrast != .increased {
                ZStack {
                    Tone.window
                    PagerBackground(model: model)
                }
                .environment(\.colorScheme, model.spaceScheme(tint: tint) ?? systemScheme)
                .frame(maxWidth: tint == .sidebar ? sidebarWidth : .infinity)
            }
        }
        .contentShape(Rectangle())
        .gesture(WindowDragGesture())
        .allowsWindowActivationEvents(true)
    }
}

/// The theme of the current project blended toward the neighbor. Its own view, so a scroll event
/// redraws only this and the pages.
private struct PagerBackground: View {
    let model: AppModel

    var body: some View {
        let pager = model.pager
        ThemeBackground(
            theme: SpaceTheme(model.coloredDraft ?? pager.currentID(model: model).flatMap(model.project(withID:))),
            other: pager.neighborID.flatMap(model.project(withID:)).map(SpaceTheme.init),
            progress: pager.progress
        )
    }
}

/// The page: Home or a project. It runs to the window's right and bottom edges with one round corner, or
/// keeps the frame's distance from them with four. It never takes the project's theme.
private struct PageCard: View {
    let model: AppModel
    let inset: CGFloat
    let cornerRadius: Double
    @ViewState private var width: CGFloat = 1200

    var body: some View {
        let radius = cornerRadius.clamped(to: PageFrame.cornerRadii)
        let rest = inset > 0 ? radius : 0
        let card = UnevenRoundedRectangle(
            topLeadingRadius: radius, bottomLeadingRadius: rest, bottomTrailingRadius: rest, topTrailingRadius: rest,
            style: .continuous)
        page
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .modifier(PageEnter(value: place))
            // Under the task's own page it stays as it is, scroll place included.
            .opacity(model.showsTaskPage ? 0 : 1)
            .allowsHitTesting(!model.showsTaskPage)
            .accessibilityHidden(model.showsTaskPage)
            .overlay {
                if model.showsInspector && width < 760 {
                    Color.black.opacity(0.18)
                        .onTapGesture { model.selectedTaskID = nil }
                        .transition(.opacity)
                }
            }
            .overlay(alignment: .trailing) {
                if model.showsInspector, let task = model.selectedTask {
                    TaskPanel(model: model, task: task, page: width)
                        .transition(.panel)
                }
            }
            .overlay {
                if model.showsTaskPage, let task = model.selectedTask {
                    TaskPage(model: model, task: task).transition(.pageEnter)
                }
            }
            .overlay {
                if let edited = model.projectBeingEdited, let project = model.project(withID: edited.id) {
                    ProjectSettingsPage(model: model, project: project).id(project.id).transition(.pageEnter)
                }
            }
            .overlay {
                if let draft = model.projectDraft { NewProjectPage(model: model, draft: draft).transition(.pageEnter) }
            }
            .animation(Motion.enter, value: model.showsTaskPage)
            .animation(Motion.enter, value: model.hasPageOver)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
            .animation(model.showsInspector ? Motion.panelIn : Motion.panelOut, value: model.showsInspector)
            .overlay(alignment: .topTrailing) {
                Color.clear
                    .frame(width: 1, height: 1)
                    .padding(.top, 44)
                    .padding(.trailing, 190)
                    .allowsHitTesting(false)
                    .appKitPopover(
                        isPresented: Binding(get: { model.handingOff != nil }, set: { if !$0 { model.handingOff = nil } }), arrowEdge: .bottom
                    ) {
                        if let request = model.handingOff { HandOffPanel(model: model, request: request) { model.handingOff = nil } }
                    }
            }
            .overlay(alignment: .bottom) { ToastHost(queue: model.toasts) }
            .background(Tone.page)
            .clipShape(card)
            .overlay {
                // Without a frame the right and bottom edges lie outside the window.
                card.strokeBorder(Tone.line)
                    .padding(.trailing, inset > 0 ? 0 : -1)
                    .padding(.bottom, inset > 0 ? 0 : -1)
                    .allowsHitTesting(false)
            }
            .padding(.trailing, inset)
            .padding(.bottom, inset)
    }

    /// What a page's arrival is told by.
    private var place: String {
        model.selectedProject.map { $0.id + model.projectTab.rawValue } ?? "home"
    }

    @ViewBuilder
    private var page: some View {
        switch model.destination {
        case .project:
            if let project = model.selectedProject {
                ProjectView(model: model, project: project)
            }
        case .home, nil:
            HomeView(model: model)
        }
    }
}

/// A page or a tab's content comes in: it rises 6 pt as it fades in, and is there at once for a key.
struct PageEnter<Value: Equatable>: ViewModifier {
    let value: Value
    @ViewState private var isIn = true

    func body(content: Content) -> some View {
        content
            .offset(y: isIn ? 0 : 6)
            .opacity(isIn ? 1 : 0)
            .onChange(of: value) {
                guard Motion.moves else { return }
                withTransaction(\.disablesAnimations, true) { isIn = false }
                Task { withAnimation(Motion.enter) { isIn = true } }
            }
    }
}

/// Drags the sidebar's inner edge to resize it. A thin line shows where to grab while the pointer is
/// on it or a drag is under way.
private struct SidebarResizeHandle: View {
    /// How wide the area that takes the drag is; the line runs down its middle.
    static let hitWidth: CGFloat = 9
    @Binding var width: Double
    @ViewState private var startWidth: Double?
    @ViewState private var isHovered = false

    var body: some View {
        let isActive = isHovered || startWidth != nil
        ZStack {
            Capsule()
                .fill(startWidth != nil ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondary.opacity(0.6)))
                .frame(width: 2)
                .padding(.top, Sidebar.titleBarRowHeight + 12)
                .padding(.bottom, 12)
                .opacity(isActive ? 1 : 0)
        }
        .frame(width: Self.hitWidth)
        .frame(maxHeight: .infinity)
        .contentShape(Rectangle())
        .pointerStyle(.columnResize)
        .onHover { isHovered = $0 }
        .gesture(
            DragGesture(minimumDistance: 1, coordinateSpace: .global)
                .onChanged { value in
                    let start = startWidth ?? width
                    startWidth = start
                    width = (start + value.translation.width).clamped(to: Sidebar.widths)
                }
                .onEnded { _ in startWidth = nil }
        )
        .help("Drag to resize the sidebar")
    }
}

private struct EditedProject: Identifiable {
    let project: Project
    var id: String { project.id }
}

private struct LinkedTask: Identifiable {
    let task: TaskItem
    var id: String { task.id }
}

func isPresent<Value>(_ model: AppModel, _ keyPath: ReferenceWritableKeyPath<AppModel, Value?>) -> Binding<Bool> {
    Binding(
        get: { model[keyPath: keyPath] != nil },
        set: { if !$0 { model[keyPath: keyPath] = nil } }
    )
}

private struct PlanningEditors: ViewModifier {
    @Bindable var model: AppModel

    func body(content: Content) -> some View {
        content
            .sheet(isPresented: $model.isCreatingModule) {
                if let project = model.selectedProject {
                    ModuleEditor(model: model, module: ModuleEditor.blank(for: project), isNew: true)
                }
            }
            .sheet(item: $model.moduleBeingEdited) { module in
                ModuleEditor(model: model, module: module, isNew: false)
            }
    }
}

extension Module: Identifiable {}

private struct ProjectPrompts: ViewModifier {
    @Bindable var model: AppModel

    func body(content: Content) -> some View {
        content
            .sheet(isPresented: $model.isManagingProjects) {
                ManageProjectsView(model: model)
            }
            .sheet(item: Binding(
                get: { model.archiveProjectID.flatMap(model.project(withID:)).map(EditedProject.init) },
                set: { model.archiveProjectID = $0?.project.id }
            )) { shown in
                ArchivedTasksView(model: model, project: shown.project)
            }
    }
}

private struct LanePrompts: ViewModifier {
    let model: AppModel
    @ViewState private var renamedLaneName = ""

    func body(content: Content) -> some View {
        content
            .alert("Rename Lane", isPresented: isPresent(model, \.laneBeingRenamed), presenting: model.laneBeingRenamed) { lane in
                TextField("Name", text: $renamedLaneName)
                Button("Rename") { model.renameLane(lane, to: renamedLaneName) }
                Button("Cancel", role: .cancel) {}
            }
            .onChange(of: model.laneBeingRenamed?.id) {
                renamedLaneName = model.laneBeingRenamed?.name ?? ""
            }
            .confirmationDialog(
                "Delete the “\(model.lanePendingDeletion?.name ?? "")” lane?",
                isPresented: isPresent(model, \.lanePendingDeletion),
                presenting: model.lanePendingDeletion
            ) { lane in
                Button("Delete Lane", role: .destructive) { model.deleteLane(lane) }
            } message: { lane in
                Text("Its tasks move to “\(model.laneReceivingTasks(from: lane)?.name ?? "")”.")
            }
    }
}

private struct TaskAndErrorPrompts: ViewModifier {
    let model: AppModel

    func body(content: Content) -> some View {
        content
            .confirmationDialog(
                "Delete “\(model.taskPendingDeletion?.title ?? "")”?",
                isPresented: isPresent(model, \.taskPendingDeletion),
                presenting: model.taskPendingDeletion
            ) { task in
                Button("Delete Task", role: .destructive) { model.deleteTask(task) }
            } message: { _ in
                Text("You can’t undo this. Turn off this question in Settings > General.")
            }
            .alert("Something Went Wrong", isPresented: isPresent(model, \.errorMessage), presenting: model.errorMessage) { _ in
                Button("OK") {}
            } message: { message in
                Text(message)
            }
            .alert(
                model.connectorAsking?.question?.title ?? "",
                isPresented: isPresent(model, \.connectorAsking),
                presenting: model.connectorAsking
            ) { connector in
                ForEach(connector.question?.choices ?? [], id: \.action) { choice in
                    Button(choice.label, role: choice.destructive ? .destructive : nil) {
                        Task { await model.answerConnector(connector, choice: choice) }
                    }
                }
                Button("Decide Later", role: .cancel) { model.putOffQuestion(connector) }
            } message: { connector in
                Text(connector.question?.message ?? "")
            }
    }
}
