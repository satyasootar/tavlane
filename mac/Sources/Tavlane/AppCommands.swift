import TavlaneCore
import SwiftUI

private struct ModuleArchiveTarget: FocusedValueKey {
    typealias Value = Module
}

extension FocusedValues {
    var moduleArchiveTarget: Module? {
        get { self[ModuleArchiveTarget.self] }
        set { self[ModuleArchiveTarget.self] = newValue }
    }
}

struct AppCommands: Commands {
    let model: AppModel?
    @FocusedValue(\.moduleArchiveTarget) private var focusedModule
    // SwiftUI re-reads these when AppKit updates the menus, which it does before matching a key
    // press, so they are current whenever a shortcut fires.

    private var selectedTask: TaskItem? {
        model?.commandTask
    }

    private var hasProject: Bool {
        model?.selectedProject != nil
    }

    private var hasSpace: Bool {
        model?.spaceProject != nil
    }

    /// Runs on the open project with Design in front.
    private func withDesign(_ run: (AppModel, Project) -> Void) {
        guard let model, let project = model.selectedProject else { return }
        model.projectTab = .design
        model.canvases.enter(project)
        run(model, project)
    }

    var body: some Commands {
        CommandGroup(after: .appInfo) {
            Button("Check for Updates…") { model?.checkForUpdates(quiet: false) }
                .disabled(model == nil)
        }

        CommandGroup(replacing: .newItem) {
            Button("New Task…") { model?.beginNewTask() }
                .keyboardShortcut("n")
                .disabled(model == nil)
            Button("New Project…") { model?.beginNewProject() }
                .keyboardShortcut("n", modifiers: [.command, .shift])
                .disabled(model == nil)
        }

        CommandMenu("Project") {
            Button("Change Icon…") { withSpace { $0.changeIcon(of: $1) } }
                .keyboardShortcut("i", modifiers: [.command, .control])
                .disabled(!hasSpace)
            Button("Rename") { withSpace { $0.beginRename($1) } }
                .keyboardShortcut("r", modifiers: [.command, .control])
                .disabled(!hasSpace)
            Button("Look Around with Sample Tasks") { model?.addSampleProject() }
                .disabled(model?.projects.isEmpty != true)
            Button("Edit Theme…") { withSpace { $0.editTheme(of: $1) } }
                .keyboardShortcut("t", modifiers: [.command, .shift])
                .disabled(!hasSpace)
            Button("Project Settings…") { withSpace { $0.projectBeingEdited = $1 } }
                .keyboardShortcut(",", modifiers: [.command, .option])
                .disabled(!hasSpace)
            Divider()
            Button("New Module…") { withSpace { $0.newModule(in: $1) } }
                .keyboardShortcut("m", modifiers: [.command, .control])
                .disabled(!hasSpace)
            Button(focusedModule?.archived == true ? "Unarchive Module" : "Archive Module") {
                if let focusedModule { model?.setModuleArchived(focusedModule, archived: !focusedModule.archived) }
            }
            .keyboardShortcut("a", modifiers: [.command, .option, .shift])
            .disabled(focusedModule == nil)
            Divider()
            Button("Export Project…") { withSpace { DataTransfer.exportProject($1, from: $0) } }
                .keyboardShortcut("e", modifiers: [.command, .option])
                .disabled(!hasSpace)
            Button("Archive…") { model?.openArchive() }
                .keyboardShortcut("p", modifiers: [.command, .option])
                .disabled(model == nil)
            Divider()
            Button("Archive Project") { withSpace { $0.archiveProject($1) } }
                .keyboardShortcut("a", modifiers: [.command, .control])
                .disabled(!hasSpace)
            Button("Delete Project…") { withSpace { $0.projectPendingDeletion = $1 } }
                .disabled(!hasSpace)
        }

        CommandGroup(replacing: .importExport) {
            Button("Import…") {
                if let model { DataTransfer.importFile(into: model) }
            }
            .keyboardShortcut("i", modifiers: [.command, .shift])
            .disabled(model == nil)
            Button("Export…") {
                if let model { DataTransfer.exportFile(from: model) }
            }
            .keyboardShortcut("e", modifiers: [.command, .shift])
            .disabled(model == nil)
            Divider()
            Button("Run All Connectors") { model?.runAllConnectors() }
                .keyboardShortcut("r", modifiers: [.command, .option])
                .disabled(model?.runsConnectors != true || model?.connectors.isEmpty != false)
            Button("Show Connectors") { model?.showConnectors() }
                .keyboardShortcut("k", modifiers: [.command, .shift])
                .disabled(model == nil)
        }

        CommandGroup(replacing: .sidebar) {
            Button("Search and Commands…") { model?.isSearching = true }
                .keyboardShortcut("k")
                .disabled(model == nil)
            Button("Commands…") { model?.search(for: ">") }
                .keyboardShortcut("p", modifiers: [.command, .shift])
                .disabled(model == nil)
            Divider()
            Button("Home") { model?.destination = .home }
                .keyboardShortcut("0")
                .disabled(model == nil)
            ForEach(Array(ProjectTab.allCases.enumerated()), id: \.element) { index, tab in
                Button(tab.title) { model?.projectTab = tab }
                    .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")))
                    .disabled(!hasProject)
            }
            Menu("Design Page") {
                Button("New Page") { withDesign { $0.canvases.create($1) } }
                Button("Add Prototype…") { withDesign { model, _ in model.isAddingPrototype = true } }
                    .keyboardShortcut("6")
                Divider()
                Button("Next Page") { withDesign { $0.canvases.step($1, by: 1) } }
                    .keyboardShortcut(.pageDown)
                Button("Previous Page") { withDesign { $0.canvases.step($1, by: -1) } }
                    .keyboardShortcut(.pageUp)
                Button("Fit Page") { withDesign { model, _ in model.canvases.sheet.fit() } }
                Divider()
                Button("Reload Prototype") { model?.canvases.viewer.load() }
                    .keyboardShortcut("r")
                    .disabled(model?.canvases.prototypeID == nil)
                Button("Comments and Adjust") { model?.canvases.viewer.toggleSide() }
                    .keyboardShortcut("c", modifiers: [.command, .shift])
                    .disabled(model?.canvases.prototypeID == nil)
                Button("Back to the Page") { model?.canvases.viewer.close() }
                    .disabled(model?.canvases.prototypeID == nil)
            }
            .disabled(!hasProject)
            Divider()
            Button("Next Project") {
                if let model { model.pager.showAdjacent(1, model: model) }
            }
            .keyboardShortcut(.rightArrow, modifiers: [.command, .option])
            .disabled(!hasSpace)
            Button("Previous Project") {
                if let model { model.pager.showAdjacent(-1, model: model) }
            }
            .keyboardShortcut(.leftArrow, modifiers: [.command, .option])
            .disabled(!hasSpace)
            Button("All Projects…") { model?.showProjectList() }
                .keyboardShortcut("p")
                .disabled(model?.projects.isEmpty ?? true)
            Menu("Go to Project") {
                ForEach(Array((model?.projects ?? []).prefix(9).enumerated()), id: \.element.id) { index, project in
                    Button(project.name) {
                        if let model { model.pager.show(project.id, model: model) }
                    }
                    .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")), modifiers: .control)
                }
            }
            .disabled(model?.projects.isEmpty ?? true)
            Divider()
            Button(model?.defaults.bool(forKey: SettingKey.showCommitDate) == false ? "Show Commit Date" : "Hide Commit Date") {
                guard let model else { return }
                model.defaults.set(!model.defaults.bool(forKey: SettingKey.showCommitDate), forKey: SettingKey.showCommitDate)
            }
            .keyboardShortcut("d", modifiers: [.command, .option])
            .disabled(model == nil)
            Button(model?.showsPageFrame == false ? "Show Page Frame" : "Hide Page Frame") { model?.showsPageFrame.toggle() }
                .keyboardShortcut("f", modifiers: [.command, .option])
                .disabled(model == nil)
            Button(model?.showsFullSidebar == false && model?.isSidebarPeeking != true ? "Show Sidebar" : "Hide Sidebar") { model?.toggleSidebar() }
                .keyboardShortcut("s", modifiers: .command)
                .disabled(model == nil)
            Button("Larger Text") { model?.stepTextSize(1) }
                .keyboardShortcut("+")
                .disabled(model == nil || model?.textSize == TextSize.steps.last)
            Button("Smaller Text") { model?.stepTextSize(-1) }
                .keyboardShortcut("-")
                .disabled(model == nil || model?.textSize == TextSize.steps.first)
            Button("Normal Text Size") { model?.setTextSize(100) }
                .disabled(model == nil || model?.textSize == 100)
            Menu("Swimlanes") {
                ForEach(Array(SwimlaneGroup.allCases.enumerated()), id: \.element) { index, group in
                    let selected = model?.defaults.choice(SettingKey.swimlanes, default: SwimlaneGroup.none) == group
                    Button {
                        model?.defaults.set(group.rawValue, forKey: SettingKey.swimlanes)
                    } label: {
                        if selected {
                            Label(group.title, systemImage: "checkmark")
                        } else {
                            Text(group.title)
                        }
                    }
                    .keyboardShortcut(KeyEquivalent(Character("\(index + 1)")), modifiers: [.control, .option])
                }
            }
            .disabled(model == nil)
            Menu("Tasks View") {
                ForEach(WorkLayout.allCases) { layout in
                    let selected = model?.defaults.choice(SettingKey.workLayout, default: WorkLayout.kanban) == layout
                    Button {
                        model?.defaults.set(layout.rawValue, forKey: SettingKey.workLayout)
                        if hasProject { model?.projectTab = .workItems }
                    } label: {
                        if selected {
                            Label(layout.title, systemImage: "checkmark")
                        } else {
                            Text(layout.title)
                        }
                    }
                    .keyboardShortcut(KeyEquivalent(Character("\((WorkLayout.allCases.firstIndex(of: layout) ?? 0) + 1)")), modifiers: [.command, .option])
                }
            }
            .disabled(model == nil)
            Button("Fold or Open the Done Columns") {
                guard let model else { return }
                let isOpen = model.lanes.contains { $0.status == .done && !model.isFolded($0) }
                withAnimation(Motion.panelIn) { model.setDoneDisplay(isOpen ? .collapsed : .expanded) }
            }
            .keyboardShortcut("d", modifiers: [.command, .shift])
            .disabled(!hasProject)
            Button("Insights") { model?.openInsights() }
                .keyboardShortcut("y", modifiers: [.command, .shift])
                .disabled(!hasSpace)
            Menu("Modules View") {
                ForEach(ModulesLayout.allCases) { layout in
                    let selected = model?.defaults.choice(SettingKey.modulesView, default: ModulesLayout.cards) == layout
                    Button {
                        model?.defaults.set(layout.rawValue, forKey: SettingKey.modulesView)
                    } label: {
                        if selected {
                            Label(layout.title, systemImage: "checkmark")
                        } else {
                            Text(layout.title)
                        }
                    }
                }
            }
            .disabled(model == nil)
            Divider()
        }

        CommandMenu("Task") {
            Button("Hand Off…") { model?.beginHandOff() }
                .keyboardShortcut("h", modifiers: [.command, .shift])
                .disabled(model?.spaceProject == nil)
            Divider()
            Button("Open Commit") {
                if let task = selectedTask, let id = task.commitId { model?.openCommit(projectID: task.projectId, id: id) }
            }
            .keyboardShortcut("o", modifiers: [.command, .option])
            .disabled(selectedTask?.commitId == nil || model?.taskDraft != nil)
            Button("Copy Full Commit ID") {
                if let id = selectedTask?.commitId { CommitIDPresentation.copy(id) }
            }
            .keyboardShortcut("c", modifiers: [.command, .option])
            .disabled(selectedTask?.commitId == nil || model?.taskDraft != nil)
            Button("Open Full Page") { if let model, let task = model.commandTask { model.openFull(task) } }
                .keyboardShortcut("o")
                .disabled(model?.commandTask == nil)
            Button("Next Task") { model?.stepTaskPage(by: 1) }
                .keyboardShortcut(.downArrow, modifiers: [.command, .control])
                .disabled(model?.showsTaskPage != true)
            Button("Previous Task") { model?.stepTaskPage(by: -1) }
                .keyboardShortcut(.upArrow, modifiers: [.command, .control])
                .disabled(model?.showsTaskPage != true)
            Button("Rename") { if let model, let selectedTask { model.renamingTaskID = selectedTask.id } }
                .keyboardShortcut("r", modifiers: [.command, .shift])
                .disabled(selectedTask == nil)
            Button("Add Link…") { if let model, let selectedTask { model.taskAddingLink = selectedTask } }
                .keyboardShortcut("l")
                .disabled(selectedTask == nil)
            Divider()
            Button("Move to Next Lane") { moveSelectedTask(by: 1) }
                .keyboardShortcut("]")
                .disabled(!canMoveSelectedTask(by: 1))
            Button("Move to Previous Lane") { moveSelectedTask(by: -1) }
                .keyboardShortcut("[")
                .disabled(!canMoveSelectedTask(by: -1))
            Button("Mark as Done") {
                if let model, let selectedTask { model.finish(selectedTask) }
            }
            .keyboardShortcut(.return, modifiers: .command)
            .disabled(selectedTask == nil || selectedTask?.status == .done)
            Divider()
            Button("Release from Agent") {
                if let model, let selectedTask { model.releaseTask(selectedTask) }
            }
            .keyboardShortcut("l", modifiers: [.command, .option])
            .disabled(selectedTask?.agentSession.holds != true)
            Button("Archive Task") {
                if let model, let selectedTask { model.archiveTask(selectedTask) }
            }
            .disabled(selectedTask == nil)
            Button("Delete Task…") {
                if let model, let selectedTask { model.requestDelete(selectedTask) }
            }
            .disabled(selectedTask == nil)
        }
    }

    /// Runs `action` on the project the sidebar shows.
    private func withSpace(_ action: (AppModel, Project) -> Void) {
        if let model, let project = model.spaceProject { action(model, project) }
    }

    private func canMoveSelectedTask(by offset: Int) -> Bool {
        guard let model, let selectedTask else { return false }
        return model.canMove(selectedTask, byLanes: offset)
    }

    private func moveSelectedTask(by offset: Int) {
        if let model, let selectedTask { model.move(selectedTask, byLanes: offset) }
    }
}
