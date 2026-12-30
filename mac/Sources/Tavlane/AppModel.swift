import AppKit
import TavlaneCore
import SwiftUI

enum Destination: Hashable {
    case home
    case project(String)
}

enum ProjectTab: String, CaseIterable, Identifiable {
    /// Design is the last one, so that the older tabs keep their shortcuts.
    case overview, workItems, modules, labels, design

    var id: Self { self }

    var title: String {
        switch self {
        case .overview: "Overview"
        case .workItems: "Tasks"
        case .modules: "Modules"
        case .labels: "Labels"
        case .design: "Design"
        }
    }
}

struct DraggedTask: Equatable {
    let taskID: String
    let height: CGFloat
    var sourceTargetKey: String? = nil
    var sourceSwimlaneKey: String? = nil
    var target: DropTarget?
    /// Released: the lifted card is gliding home and the real card waits, unseen, in its final spot.
    var isLanding = false
}

/// The lane (and optional swimlane row) under a dragged card, and where the card would land.
struct DropTarget: Equatable {
    let laneID: String
    let slot: Int
    var swimlaneKey: String? = nil

    var targetKey: String {
        swimlaneKey.map { "\(laneID)::\($0)" } ?? laneID
    }
}

@Observable
final class AppModel {
    let store: ProjectStore
    let storePath: String
    let defaults: UserDefaults
    /// Installed connectors: their settings, and the scheduler that runs them while the app is open.
    let connectorHub: ConnectorHub
    /// Questions put off with Decide Later, by connector and text.
    @ObservationIgnored var putOffQuestions: Set<String> = []
    /// An update check is under way or its prompt is open (`AppModel+Updates.swift`), so a second one waits.
    @ObservationIgnored var isCheckingForUpdates = false
    private(set) var connectors: [ConnectorInfo] = []
    /// False when `tavlane connector serve` runs the connectors, so the app only shows them.
    private(set) var runsConnectors = false
    @ObservationIgnored private var seenConnectorGeneration: UInt64 = 0
    @ObservationIgnored private var signalSources: [any DispatchSourceSignal] = []

    private(set) var projects: [Project] = []
    /// Lanes of the selected project, backlog first.
    private(set) var lanes: [Lane] = []
    private(set) var labels: [TaskLabel] = []
    private(set) var modules: [Module] = []
    /// Tasks of the selected project, or of every active project on Home.
    private(set) var tasks: [TaskItem] = []
    private var tasksByLane: [String: [TaskItem]] = [:]
    @ObservationIgnored private(set) var taskRevision: UInt64 = 0
    /// Bumped by every reload. Lookups for a project that isn't open read the store directly, which
    /// SwiftUI can't watch, so they read this too and their views redraw when the data changes.
    private(set) var storeRevision: UInt64 = 0
    /// Sidebar pins of every active project.
    private(set) var pinsByProject: [String: [Pin]] = [:]
    /// Open task IDs blocked by an unfinished, unarchived blocker.
    private(set) var blockedTaskIDs: Set<String> = []

    var destination: Destination? = .home {
        didSet {
            cancelNewProject()
            showsArchive = false
            if let edited = projectBeingEdited, destination != .project(edited.id) { projectBeingEdited = nil }
            guard destination != oldValue else { return }
            selectedTaskID = nil
            focusedTaskID = nil
            addingTaskInLaneID = nil
            isAddingLane = false
            showsInsights = false
            canvases.leave()
            clearFilters()
            if case .project(let id) = destination {
                defaults.set(id, forKey: SettingKey.lastProjectID)
                lastSpaceID = id
                if let project = project(withID: id) { noteOpened(.project, id, in: id, project.name) }
            }
            reloadTasks()
        }
    }
    var projectTab: ProjectTab = .workItems {
        didSet {
            // Design, chosen again, is its page and not the prototype over it.
            canvases.prototypeID = nil
            showsInsights = false
            closePagesOver()
            // Labels are no page of their own any more.
            if projectTab == .labels {
                projectTab = oldValue == .labels ? .workItems : oldValue
                projectSettingsSection = .labels
                projectBeingEdited = spaceProject
                return
            }
            guard projectTab != oldValue else { return }
            selectedTaskID = nil
            addingTaskInLaneID = nil
        }
    }
    var selectedTaskID: String? {
        didSet {
            if renamingTaskID != nil && renamingTaskID != selectedTaskID { renamingTaskID = nil }
            if selectedTaskID == nil {
                showsTaskPage = false
            } else {
                showsInsights = false
                closePagesOver()
            }
            if selectedTaskID != oldValue, let task = selectedTask { noteOpened(.task, task.id, in: task.projectId, task.title) }
        }
    }
    /// Insights show in place of the Tasks page, until a task, a tab, or a place is chosen.
    private(set) var showsInsights = false
    /// The selected task has the whole page (`TaskPage`), over the one it was opened from.
    private(set) var showsTaskPage = false
    /// Where Back goes: the place, its name, and what was selected there.
    @ObservationIgnored private var beforeTaskPage: (destination: Destination?, tab: ProjectTab, selected: String?)?
    /// The tasks Next and Previous go through: those of the page it was opened from.
    @ObservationIgnored private var taskPageList: [String] = []
    /// The task whose title is being edited in place on its card or row.
    var renamingTaskID: String?
    var addingTaskInLaneID: String?
    var dragging: DraggedTask?
    /// The card or row the keyboard is on (in the List, `band-<lane>` for a group's band).
    var focusedTaskID: String?
    /// The row whose ring already shows a tick; the task is in Done a moment later.
    var finishingTaskID: String?
    /// Counts tasks that came into Done, so its ring plays the tick.
    var doneTicks = 0
    /// Bumped when a project's Table is set up anew (`SheetChoices`).
    var sheetRevision = 0
    /// The name field after the last lane is open.
    var isAddingLane = false
    /// Lanes folded or opened by hand, kept on this Mac.
    private(set) var laneFolds: [String: Bool] = [:]
    let toasts = ToastQueue()
    /// The task that was just dropped; its card skips the move animation for a moment.
    var settlingTaskID: String?
    @ObservationIgnored let boardDrag = BoardDrag()
    @ObservationIgnored lazy var boardMoveWriter = BoardMoveWriter(store: store)
    @ObservationIgnored let pager = SpacePager()
    /// Design's pages.
    @ObservationIgnored private(set) lazy var canvases = CanvasModel(self)
    /// The project the sidebar showed last, kept while Home is open.
    private var lastSpaceID: String?

    var priorityFilter: Set<Priority> = []
    var labelFilter: Set<String> = []
    var kindFilter: Set<TaskKind> = []
    /// A module's id, or empty for the tasks without one.
    var moduleFilter: String?
    var laneFilter: Set<String> = []
    var overdueFilter = false
    var textFilter = ""

    var isSidebarVisible = true
    /// The window is too narrow for the whole sidebar, which shows as its strip of icons then.
    var isSidebarNarrow = false
    /// The hidden sidebar is in over the page.
    var isSidebarPeeking = false
    /// The last answers of `home` and `designCount` (`HomeData.swift`), with what they were read from.
    @ObservationIgnored var homeKept: (stamp: String, data: HomeData)?
    @ObservationIgnored var designCountsKept: (revision: UInt64, counts: [String: Int])?

    // Things that open over the window: the search bar, sheets, popovers, and prompts. Only one is
    // open at a time: opening one closes the rest (see `opened`), so ⌘K over the New work item sheet,
    // or ⌘N over search, swaps one for the other.

    var isSearching = false {
        didSet {
            if isSearching { opened(.search) } else { searchQuery = "" }
        }
    }
    var searchQuery = ""
    /// What was opened, the last first (`noteOpened`).
    @ObservationIgnored lazy var recent = readRecent()
    /// The setting ⌘K opened the Settings window at (a `SettingEntry` id). The window shows its pane,
    /// highlights the row, and clears this after a moment.
    var revealedSetting: String?
    var taskDraft: TaskDraft? {
        didSet { if taskDraft != nil { opened(.newTask) } }
    }
    /// What was written when the New task window closed without adding it.
    // ponytail: one draft, in memory; a list of them in the settings if people lose any.
    @ObservationIgnored var keptDraft: TaskDraft?
    /// The hand-off popover a key or the command bar opened, at the page's top right.
    var isAddingPrototype = false {
        didSet { if isAddingPrototype { opened(.addPrototype) } }
    }
    var handingOff: HandOffRequest? {
        didSet { if handingOff != nil { opened(.handOff) } }
    }
    var taskAddingLink: TaskItem? {
        didSet {
            guard taskAddingLink != nil else { return }
            // Its sheet shows errors itself, and only its own.
            errorMessage = nil
            opened(.addLink)
        }
    }
    /// The project being set up on the New project page. Saved only by Create (`ProjectStart.swift`).
    var projectDraft: Project?
    /// What was written there when it was left.
    @ObservationIgnored var keptProject: Project?
    var draftFolder = ""
    /// Import a file is chosen, and the file once there is one.
    var draftImports = false
    var draftFile: DraftFile?
    /// Whether the key on the New Project page was typed rather than suggested from the name.
    var draftKeyEdited = false
    /// The project whose theme editor is open beside the sidebar.
    var themeEditorProjectID: String? {
        didSet { if themeEditorProjectID != nil { opened(.themeEditor) } }
    }
    /// The project whose name is being edited in place in the sidebar.
    var renamingProjectID: String?
    /// The project whose icon popover is open beside the sidebar.
    var iconEditorProjectID: String? {
        didSet { if iconEditorProjectID != nil { opened(.iconEditor) } }
    }
    /// The list of all projects, a popover over the sidebar's bottom bar.
    var isShowingProjectList = false {
        didSet { if isShowingProjectList { opened(.projectList) } }
    }
    /// The project whose archived work items are listed in a sheet.
    /// The Archive lies over the page (`ArchivePage.swift`).
    var showsArchive = false
    var archiveFilter = ArchiveFilter.everything
    var commitBeingViewed: ViewedCommit? {
        didSet { if commitBeingViewed != nil { opened(.commit) } }
    }
    /// The project whose settings lie over its page.
    var projectBeingEdited: Project? {
        didSet {
            guard let project = projectBeingEdited else { return projectSettingsSection = .details }
            opened(.projectSettings)
            cancelNewProject()
            showsArchive = false
            if destination != .project(project.id) { destination = .project(project.id) }
        }
    }
    var projectSettingsSection = ProjectSection.details
    var projectPendingDeletion: Project? {
        didSet { if projectPendingDeletion != nil { opened(.projectDeletion) } }
    }
    var laneBeingRenamed: Lane? {
        didSet { if laneBeingRenamed != nil { opened(.laneRename) } }
    }
    /// The one question, before what can't be undone.
    var question: Question? {
        didSet { if question != nil { opened(.question) } }
    }
    /// Texts both changed, oldest first: nothing is written until one is picked (`Saves.swift`).
    var conflicts: [OpenConflict] = [] {
        didSet { if oldValue.isEmpty, !conflicts.isEmpty { opened(.conflict) } }
    }
    /// Deleted tasks that can still come back.
    @ObservationIgnored var deleting: [String: Task<Void, Never>] = [:]
    var updateNews: UpdateNews? {
        didSet { if updateNews == nil { updateDownload = nil } }
    }
    @ObservationIgnored var updateDownload: Task<Void, Never>?
    /// A connector whose last run asked a question, shown over the window until it's answered or
    /// put off (`AppModel+Connectors.swift`).
    var connectorAsking: ConnectorInfo? {
        didSet { if connectorAsking != nil { opened(.connectorQuestion) } }
    }
    var moduleBeingEdited: Module? {
        didSet { if moduleBeingEdited != nil { opened(.moduleEditor) } }
    }
    var isCreatingModule = false {
        didSet { if isCreatingModule { opened(.newModule) } }
    }
    /// Something was refused or went wrong: a message that stays until it is closed.
    var errorMessage: String? {
        didSet {
            if let errorMessage {
                toasts.show(Toast(id: "error", title: errorMessage, look: .error, stays: 0))
                Self.announce(errorMessage)
            } else {
                toasts.dismiss("error")
            }
        }
    }

    init(store: ProjectStore, storePath: String, defaults: UserDefaults) {
        self.store = store
        self.storePath = storePath
        self.defaults = defaults
        connectorHub = ConnectorHub(store: store, storePath: storePath)
        projects = attempt { try store.projects(includeArchived: false) } ?? []
        lastSpaceID = defaults.string(forKey: SettingKey.lastProjectID)
        laneFolds = defaults.dictionary(forKey: SettingKey.laneFolds) as? [String: Bool] ?? [:]
        if defaults.choice(SettingKey.launchPage, default: LaunchPage.lastProject) == .lastProject,
           let lastProject = defaults.string(forKey: SettingKey.lastProjectID),
           projects.contains(where: { $0.id == lastProject }) {
            destination = .project(lastProject)
        }
        reload()
        reloadConnectors()
        runsConnectors = connectorHub.start()
        // Connectors are programs of their own: stop them with the app, `always` ones included.
        let hub = connectorHub
        NotificationCenter.default.addObserver(
            forName: NSApplication.willTerminateNotification, object: nil, queue: nil
        ) { _ in hub.stop() }
        NotificationCenter.default.addObserver(
            forName: NSApplication.willTerminateNotification, object: nil, queue: .main
        ) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                // The theme panel saves as it closes.
                if let id = self.themeEditorProjectID { self.saveTheme(of: id) }
                self.canvases.viewer.saveTweaks()
            }
        }
        // `kill`, logout, or Ctrl-C end the app without that notice: stop them on those signals too.
        for number in [SIGTERM, SIGINT, SIGHUP] {
            signal(number, SIG_IGN)
            let source = DispatchSource.makeSignalSource(signal: number, queue: .main)
            source.setEventHandler {
                hub.stop()
                exit(0)
            }
            source.resume()
            signalSources.append(source)
        }
        watchOutsideChanges()
    }

    /// Reads the connectors again: their settings, last runs, and what is running now.
    func reloadConnectors() {
        seenConnectorGeneration = connectorHub.generation()
        connectors = attempt { try connectorHub.list() } ?? connectors
        offerConnectorQuestion()
        SettingEntry.connectorEntries = connectors.flatMap { connector in
            [SettingEntry(id: SettingEntry.connectorID(connector.id, ""), pane: .connectors, title: connector.name,
                          keywords: "connector sync integration " + connector.id)]
                + connector.settings.map { field in
                    SettingEntry(id: SettingEntry.connectorID(connector.id, field.key), pane: .connectors,
                                 title: field.label, section: connector.name, keywords: connector.id + " " + field.key)
                }
        }
    }

    @ObservationIgnored private var seenDataVersion: Int64 = 0

    /// The `tavlane` command and agents write to the same store. Once a second, if another connection
    /// committed since the last look, reload, unless a card is being dragged or a title edited; those
    /// pick the change up on the next tick.
    private func watchOutsideChanges() {
        seenDataVersion = (try? store.dataVersion()) ?? 0
        Task { [weak self] in
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(1))
                guard let self else { return }
                if self.connectorHub.generation() != self.seenConnectorGeneration { self.reloadConnectors() }
                // Do not wait on the store mutex while a drop is animating/persisting.
                guard self.dragging == nil, self.renamingTaskID == nil else { continue }
                guard let version = try? self.store.dataVersion(), version != self.seenDataVersion else { continue }
                self.seenDataVersion = version
                let before = self.tasks
                self.reload()
                self.sayFinished(since: before)
            }
        }
    }

    var selectedProject: Project? {
        guard case .project(let id) = destination else { return nil }
        return projects.first { $0.id == id }
    }

    /// The project whose page the sidebar shows, like the current Space in Arc. Home keeps the last one.
    var spaceID: String? {
        if case .project(let id) = destination { return id }
        if let lastSpaceID, projects.contains(where: { $0.id == lastSpaceID }) { return lastSpaceID }
        return projects.first?.id
    }

    var spaceProject: Project? {
        spaceID.flatMap(project(withID:))
    }

    /// New project, a project's settings, or the Archive lies over the page.
    var hasPageOver: Bool { projectDraft != nil || projectBeingEdited != nil || showsArchive }

    /// A page, a task, or a place was chosen, so what lies over the page goes.
    func closePagesOver() {
        cancelNewProject()
        projectBeingEdited = nil
        showsArchive = false
    }

    /// The task panel shows over the page while a task is selected on Tasks, the Overview, or Modules.
    var showsInspector: Bool {
        guard case .project = destination else { return false }
        return [.workItems, .overview, .modules].contains(projectTab) && selectedTask != nil && !showsTaskPage && !hasPageOver
    }

    func history(of task: TaskItem) -> [TaskChange] {
        (try? store.taskHistory(taskId: task.id)) ?? []
    }

    var selectedTask: TaskItem? {
        tasks.first { $0.id == selectedTaskID }
    }

    var backlogLane: Lane? {
        lanes.first { $0.status == .backlog }
    }

    var boardLanes: [Lane] {
        lanes.filter { $0.status != .backlog }
    }

    func tasks(in lane: Lane) -> [TaskItem] {
        tasksByLane[lane.id] ?? []
    }

    /// The lane's tasks that pass the filters; Done lanes also hide tasks finished before `doneCutoff`.
    func visibleTasks(in lane: Lane, doneCutoff: Int64? = nil) -> [TaskItem] {
        tasks(in: lane).filter { task in
            guard matchesFilters(task) else { return false }
            guard lane.status == .done, let doneCutoff, let completedAt = task.completedAt else { return true }
            return completedAt >= doneCutoff
        }
    }

    func project(of task: TaskItem) -> Project? {
        projects.first { $0.id == task.projectId }
    }

    func project(withID id: String) -> Project? {
        if id == SpacePager.draftID { return projectDraft }
        return projects.first { $0.id == id }
    }

    func identifier(of task: TaskItem) -> String {
        "\(project(of: task)?.key ?? "")-\(task.number)"
    }

    func lanes(forProject projectID: String) -> [Lane] {
        if projectID == selectedProject?.id { return lanes }
        _ = storeRevision
        return attempt { try store.lanes(projectId: projectID) } ?? []
    }

    func labels(forProject projectID: String) -> [TaskLabel] {
        if projectID == selectedProject?.id { return labels }
        _ = storeRevision
        return attempt { try store.labels(projectId: projectID) } ?? []
    }


    func tasks(forProject projectID: String) -> [TaskItem] {
        if projectID == selectedProject?.id { return tasks }
        _ = storeRevision
        return attempt { try store.tasks(projectId: projectID) } ?? []
    }

    func pins(forProject projectID: String) -> [Pin] {
        pinsByProject[projectID] ?? []
    }

    func pin(_ kind: PinKind, _ itemID: String) {
        attempt { try store.pinItem(kind: kind, itemId: itemID) }
        reloadPins()
    }

    func unpin(_ kind: PinKind, _ itemID: String) {
        attempt { try store.unpinItem(kind: kind, itemId: itemID) }
        reloadPins()
    }

    func movePin(_ pinID: String, to index: Int) {
        attempt { try store.movePin(id: pinID, index: UInt32(max(0, index))) }
        reloadPins()
    }

    /// Deleting a task or module drops its pin in the store, so this runs after every reload.
    func reloadPins() {
        var loaded: [String: [Pin]] = [:]
        for project in projects {
            let pins = (try? store.pins(projectId: project.id)) ?? []
            if !pins.isEmpty { loaded[project.id] = pins }
        }
        if loaded != pinsByProject { pinsByProject = loaded }
    }

    func modules(forProject projectID: String) -> [Module] {
        if projectID == selectedProject?.id { return modules }
        _ = storeRevision
        return attempt { try store.modules(projectId: projectID) } ?? []
    }

    func labels(of task: TaskItem) -> [TaskLabel] {
        let available = labels(forProject: task.projectId)
        return task.labelIds.compactMap { id in available.first { $0.id == id } }
    }

    func module(of task: TaskItem) -> Module? {
        task.moduleId.flatMap { id in modules(forProject: task.projectId).first { $0.id == id } }
    }

    func tasks(withLabel label: TaskLabel) -> [TaskItem] {
        tasks.filter { $0.labelIds.contains(label.id) }
    }

    func tasks(inModule module: Module) -> [TaskItem] {
        tasks.filter { $0.moduleId == module.id }
    }

    func reload() {
        // A read that fails leaves on screen what was loaded.
        guard let read = attempt({ try store.projects(includeArchived: false) }) else { return }
        toasts.dismiss("store-failed")
        projects = read
        reloadPins()
        if case .project(let id) = destination, !projects.contains(where: { $0.id == id }) {
            destination = .home
        }
        reloadTasks()
        // Without a project there is only the page that makes one.
        if projects.isEmpty, projectDraft == nil { beginNewProject() }
    }

    func reloadTasks() {
        taskRevision &+= 1
        storeRevision &+= 1
        switch destination {
        case .project(let id):
            guard let read = attempt({
                (try store.lanes(projectId: id), try store.labels(projectId: id), try store.modules(projectId: id),
                 try store.tasks(projectId: id), try store.blockedTaskIds(projectId: id))
            }) else { return }
            (lanes, labels, modules, tasks) = (read.0, read.1, read.2, read.3)
            blockedTaskIDs = Set(read.4)
        case .home, nil:
            lanes = []
            labels = []
            modules = []
            guard let read = attempt({
                (try projects.flatMap { try store.tasks(projectId: $0.id) }, try store.blockedTaskIds(projectId: nil))
            }) else { return }
            tasks = read.0
            blockedTaskIDs = Set(read.1)
        }
        labelFilter = labelFilter.filter { id in labels.contains { $0.id == id } }
        laneFilter = laneFilter.filter { id in lanes.contains { $0.id == id } }
        if let moduleFilter, !moduleFilter.isEmpty, !modules.contains(where: { $0.id == moduleFilter }) { self.moduleFilter = nil }
        tasksByLane = Dictionary(grouping: tasks, by: \.laneId)
        if let selectedTaskID, !tasks.contains(where: { $0.id == selectedTaskID }) {
            self.selectedTaskID = nil
        }
    }

    /// Opens a task from anywhere (Home, search): its project's work items, with the task in the inspector.
    func open(_ task: TaskItem) {
        destination = .project(task.projectId)
        projectTab = .workItems
        clearFilters()
        selectedTaskID = task.id
    }

    // MARK: Filters

    var hasActiveFilters: Bool {
        !priorityFilter.isEmpty || !labelFilter.isEmpty || !kindFilter.isEmpty || moduleFilter != nil
            || !laneFilter.isEmpty || overdueFilter || !textFilter.isEmpty
    }

    func clearFilters() {
        priorityFilter = []
        labelFilter = []
        kindFilter = []
        moduleFilter = nil
        laneFilter = []
        overdueFilter = false
        textFilter = ""
    }

    func matchesFilters(_ task: TaskItem) -> Bool {
        if !priorityFilter.isEmpty, !priorityFilter.contains(task.priority) { return false }
        if !labelFilter.isEmpty, labelFilter.isDisjoint(with: task.labelIds) { return false }
        if !kindFilter.isEmpty, !kindFilter.contains(task.kind) { return false }
        if let moduleFilter, (task.moduleId ?? "") != moduleFilter { return false }
        if !laneFilter.isEmpty, !laneFilter.contains(task.laneId) { return false }
        if overdueFilter, task.status == .done || task.dueDate.map(Day.isOverdue) != true { return false }
        if !textFilter.isEmpty {
            let text = "\(identifier(of: task)) \(task.title) \(task.notes)".lowercased()
            return textFilter.lowercased().split(separator: " ").allSatisfy { text.contains($0) }
        }
        return true
    }

    /// The module new tasks go into while the page shows only one.
    var filteredModuleID: String? { moduleFilter?.isEmpty == false ? moduleFilter : nil }

    /// What a task command works on: the open task, or the one the keyboard is on.
    var commandTask: TaskItem? {
        selectedTask ?? tasks.first { $0.id == focusedTaskID }
    }

    // MARK: Folded lanes

    /// The Board and the List share it. A Done lane starts as the setting says.
    func isFolded(_ lane: Lane) -> Bool {
        laneFolds[lane.id] ?? (lane.status == .done && defaults.choice(SettingKey.doneDisplay, default: DoneDisplay.collapsed) == .collapsed)
    }

    func setFolded(_ lane: Lane, _ isFolded: Bool) {
        laneFolds[lane.id] = isFolded
        defaults.set(laneFolds, forKey: SettingKey.laneFolds)
    }

    /// Chosen for all Done lanes, so what was folded by hand is forgotten.
    func setDoneDisplay(_ display: DoneDisplay) {
        for lane in lanes where lane.status == .done { laneFolds[lane.id] = nil }
        defaults.set(laneFolds, forKey: SettingKey.laneFolds)
        defaults.set(display.rawValue, forKey: SettingKey.doneDisplay)
    }

    /// The numbers of the open project, in place of its Tasks page.
    func openInsights() {
        guard let project = selectedProject ?? spaceProject else { return }
        destination = .project(project.id)
        projectTab = .workItems
        selectedTaskID = nil
        showsInsights = true
    }

    func closeInsights() { showsInsights = false }

    /// Opens the task as a page of its own, over the one that shows.
    func openFull(_ task: TaskItem) {
        if !showsTaskPage {
            beforeTaskPage = (destination, projectTab, selectedTaskID)
            taskPageList = lanes.filter { $0.projectId == task.projectId }.flatMap { tasks(in: $0) }.filter(matchesFilters).map(\.id)
        }
        if destination != .project(task.projectId) {
            destination = .project(task.projectId)
            taskPageList = []
        }
        selectedTaskID = task.id
        showsTaskPage = true
    }

    /// What the page's Back button says.
    var taskPageCameFrom: String {
        guard let before = beforeTaskPage, case .project = before.destination else { return "Home" }
        return before.tab == .workItems ? "Tasks" : before.tab.title
    }

    func closeTaskPage() {
        guard showsTaskPage else { return }
        showsTaskPage = false
        guard let before = beforeTaskPage else { return }
        beforeTaskPage = nil
        if destination != before.destination { destination = before.destination }
        if projectTab != before.tab { projectTab = before.tab }
        selectedTaskID = before.selected
    }

    func stepTaskPage(by offset: Int) {
        guard showsTaskPage, let id = selectedTaskID, let index = taskPageList.firstIndex(of: id),
              taskPageList.indices.contains(index + offset) else { return }
        selectedTaskID = taskPageList[index + offset]
    }

    /// Shows the tasks in these lanes, or only the late ones.
    func showWorkItems(lanes: [Lane], late: Bool = false) {
        clearFilters()
        laneFilter = Set(lanes.map(\.id))
        overdueFilter = late
        projectTab = .workItems
    }

    /// Shows the tasks of one module, label, or lane; all of them without one.
    func showWorkItems(module: Module? = nil, label: TaskLabel? = nil, lane: Lane? = nil) {
        clearFilters()
        moduleFilter = module?.id
        if let label { labelFilter = [label.id] }
        if let lane { laneFilter = [lane.id] }
        projectTab = .workItems
    }

    // MARK: Search

    func search(_ query: String) -> [TaskItem] {
        searchAll(query).tasks
    }

    /// Projects, work items, and modules across every active project. See `search.rs`.
    func searchAll(_ query: String) -> SearchResults {
        attempt { try store.search(query: query, limit: 40) }
            ?? SearchResults(projects: [], tasks: [], modules: [])
    }

    // MARK: Local updates
    // The loaded arrays are only written here and in `reload`, so the board's lane index stays in step.

    /// Shows a changed project (a theme preview) without saving it.
    func replaceLocally(_ project: Project) {
        guard let index = projects.firstIndex(where: { $0.id == project.id }) else { return }
        projects[index] = project
    }

    /// Takes the project order the store returned after a move.
    func replaceProjectsLocally(_ projects: [Project]) {
        self.projects = projects
    }

    /// Takes a saved task back from the store.
    func replaceLocally(_ task: TaskItem, at index: Int) {
        let statusChanged = tasks[index].status != task.status
        taskRevision &+= 1
        tasks[index] = task
        tasksByLane = Dictionary(grouping: tasks, by: \.laneId)
        if statusChanged {
            reloadBlockedTaskIDs()
        }
    }

    private func reloadBlockedTaskIDs() {
        let projectID = if case .project(let id) = destination { id } else { String?.none }
        blockedTaskIDs = Set(attempt { try store.blockedTaskIds(projectId: projectID) } ?? [])
    }

    /// Publish only the fields owned by a move. Preserve any title/label edits made while the
    /// write was in flight, and leave a different project's currently loaded board alone.
    func acceptBoardMove(_ result: BoardMoveResult, ifUnchangedSince revision: UInt64) {
        // A concurrent edit or navigation may have changed ordering after this write began.
        // Only that exceptional path needs an authoritative reload, after the worker has finished.
        guard taskRevision == revision, let destination = result.destination else { reloadTasks(); return }
        let saved = result.task
        guard let taskIndex = tasks.firstIndex(where: { $0.id == saved.id }) else { return }
        taskRevision &+= 1
        var moved = tasks[taskIndex]
        let statusChanged = moved.status != saved.status
        moved.laneId = saved.laneId
        moved.status = saved.status
        moved.completedAt = saved.completedAt
        if let change = result.swimlaneChange {
            switch change {
            case .module: moved.moduleId = saved.moduleId
            case .priority: moved.priority = saved.priority
            case .label: moved.labelIds = saved.labelIds
            }
        }
        let ranks = Dictionary(uniqueKeysWithValues: destination.map { ($0.id, $0.sortOrder) })
        tasks[taskIndex] = moved
        for i in tasks.indices {
            if let rank = ranks[tasks[i].id] { tasks[i].sortOrder = rank }
        }
        tasks.sort { $0.sortOrder < $1.sortOrder }
        tasksByLane = Dictionary(grouping: tasks, by: \.laneId)
        if let blockedIDs = result.blockedIDs {
            blockedTaskIDs = blockedIDs
        } else if statusChanged {
            reloadBlockedTaskIDs()
        }
    }

    // MARK: One thing open at a time

    enum Presentation {
        case commit, search, newTask, addLink, themeEditor, iconEditor, projectSettings
        case projectDeletion, laneRename, question, conflict, moduleEditor, newModule, projectList
        case connectorQuestion, handOff, addPrototype
    }

    @ObservationIgnored private var isClosingPresentations = false

    /// Closes everything that's open over the window except `kept`, which just opened. (Texts
    /// that wait to be picked stay.)
    private func opened(_ kept: Presentation) {
        guard !isClosingPresentations else { return }
        isClosingPresentations = true
        defer { isClosingPresentations = false }
        if kept != .commit { commitBeingViewed = nil }
        if kept != .search { isSearching = false }
        if kept != .newTask { taskDraft = nil }
        if kept != .addLink { taskAddingLink = nil }
        if kept != .themeEditor { themeEditorProjectID = nil }
        if kept != .iconEditor { iconEditorProjectID = nil }
        if kept != .projectDeletion { projectPendingDeletion = nil }
        if kept != .laneRename { laneBeingRenamed = nil }
        if kept != .question { question = nil }
        if kept != .moduleEditor { moduleBeingEdited = nil }
        if kept != .newModule { isCreatingModule = false }
        if kept != .projectList { isShowingProjectList = false }
        if kept != .connectorQuestion { connectorAsking = nil }
        if kept != .handOff { handingOff = nil }
        if kept != .addPrototype { isAddingPrototype = false }
    }

    /// Something is open over the window (a sheet, a prompt, search), so a question waits its turn
    /// rather than closing it.
    var isPresentingSomething: Bool {
        commitBeingViewed != nil || isSearching || taskDraft != nil || themeEditorProjectID != nil
            || iconEditorProjectID != nil
            || projectPendingDeletion != nil || laneBeingRenamed != nil
            || question != nil || !conflicts.isEmpty || moduleBeingEdited != nil || isCreatingModule || isShowingProjectList
            || connectorAsking != nil || handingOff != nil || isAddingPrototype
    }

    /// Runs a store call. A failure is shown to the user (a message) and returns nil, so callers
    /// only handle success. Internal, not private: the `AppModel+…` files use it too.
    @discardableResult
    func attempt<T>(_ operation: () throws -> T) -> T? {
        do {
            return try operation()
        } catch CoreError.Storage(let message) {
            reportStorage(message)
        } catch let error as CoreCallError where error.isStorage {
            reportStorage(error.message)
        } catch {
            errorMessage = error.userMessage
        }
        return nil
    }
}
