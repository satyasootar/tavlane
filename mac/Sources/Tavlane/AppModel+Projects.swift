import Foundation
import TavlaneCore
import SwiftUI

/// Projects, their labels, modules, and lanes.
extension AppModel {
    // MARK: Projects

    /// Called when a slide comes to rest on a page: opens that project, or New project past the last one.
    func landPager(on id: String) {
        if id == SpacePager.draftID { return beginNewProject() }
        if destination == .project(id) { closePagesOver() } else { destination = .project(id) }
    }

    func renameProject(_ project: Project, to name: String) {
        attempt { try store.renameProject(id: project.id, name: name) }
        reload()
    }

    /// Returns `false` and shows the error when the store rejects the change, for example a key in use.
    @discardableResult
    func updateProject(_ project: Project) -> Bool {
        let saved = attempt { try store.updateProject(project: project) } != nil
        reload()
        return saved
    }

    /// Opens the theme editor beside the sidebar, sliding to the project first if it isn't showing.
    func editTheme(of project: Project) {
        bringForward(project)
        themeEditorProjectID = project.id
    }

    /// Shows theme edits right away without saving them, so the sidebar and window follow the editor.
    func previewTheme(_ project: Project) {
        if project.id == SpacePager.draftID, var draft = projectDraft {
            draft.themeColors = project.themeColors
            draft.themeMode = project.themeMode
            draft.themeIntensity = project.themeIntensity
            draft.themeGrain = project.themeGrain
            if draft != projectDraft { projectDraft = draft }
            return
        }
        replaceLocally(project)
    }

    /// Saves the previewed theme of a project.
    func saveTheme(of projectID: String) {
        guard projectID != SpacePager.draftID, let project = project(withID: projectID) else { return }
        updateProject(project)
    }

    /// Moves a project to `index` in the sidebar order.
    func moveProject(_ projectID: String, to index: Int) {
        guard let moved = attempt({ try store.moveProject(id: projectID, index: UInt32(max(0, index))) }) else { return }
        replaceProjectsLocally(moved)
    }

    func moveProject(_ project: Project, by offset: Int) {
        guard let index = projects.firstIndex(where: { $0.id == project.id }), projects.indices.contains(index + offset) else { return }
        moveProject(project.id, to: index + offset)
    }

    /// Every project, archived ones last.
    func allProjects() -> [Project] {
        attempt { try store.projects(includeArchived: true) } ?? []
    }

    func restoreProject(_ project: Project) {
        attempt { try store.setProjectArchived(id: project.id, archived: false) }
        reload()
    }

    /// Slides the sidebar to `project` if it isn't showing, for actions that open beside its page.
    func bringForward(_ project: Project) {
        revealSidebar()
        if spaceID != project.id || destination != .project(project.id) {
            pager.show(project.id, model: self)
        }
    }

    func beginRename(_ project: Project) {
        bringForward(project)
        renamingProjectID = project.id
    }

    func changeIcon(of project: Project) {
        bringForward(project)
        iconEditorProjectID = project.id
    }

    func newModule(in project: Project) {
        bringForward(project)
        destination = .project(project.id)
        isCreatingModule = true
    }

    func exportProjectJSON(_ project: Project) -> String? {
        attempt { try store.exportProjectJson(projectId: project.id) }
    }

    func archiveProject(_ project: Project) {
        guard attempt({ try store.setProjectArchived(id: project.id, archived: true) }) != nil else { return }
        reload()
        happened("project-archived", "\(project.name) is archived") { [self] in
            restoreProject(project)
            destination = .project(project.id)
        }
    }

    func deleteProject(_ project: Project) {
        attempt { try store.deleteProject(id: project.id) }
        reload()
    }

    // MARK: Labels

    func deleteLabel(_ label: TaskLabel) {
        guard let removed: JSONValue = attempt({ try store.call("remove_label", ["id": label.id]) }) else { return }
        reloadTasks()
        let lost = if case .object(let all) = removed, case .array(let ids)? = all["task_ids"] ?? all["taskIds"] { ids.count } else { 0 }
        happened("label-deleted", "\(label.name) deleted." + (lost == 0 ? "" : " \(counted(lost, "task")) lost the label.")) { [self] in
            attempt { try store.run("restore_label", ["removed": removed.plain]) }
            reloadTasks()
        }
    }

    func toggle(_ label: TaskLabel, on task: TaskItem) {
        var ids = Set(task.labelIds)
        if ids.contains(label.id) { ids.remove(label.id) } else { ids.insert(label.id) }
        attempt { try store.setTaskLabels(taskId: task.id, labelIds: Array(ids)) }
        reloadTasks()
    }

    // MARK: Modules

    @discardableResult
    func saveModule(_ module: Module, isNew: Bool) -> Bool {
        let saved = isNew
            ? attempt { try store.createModule(projectId: module.projectId, name: module.name, description: module.description) } != nil
            : attempt { try store.updateModule(module: module) } != nil
        reloadTasks()
        return saved
    }

    func setModuleArchived(_ module: Module, archived: Bool) {
        attempt { try store.setModuleArchived(id: module.id, archived: archived) }
        reloadTasks()
    }

    func deleteModule(_ module: Module) {
        guard let removed: JSONValue = attempt({ try store.call("remove_module", ["id": module.id]) }) else { return }
        reloadTasks()
        reloadPins()
        happened("module-deleted", "\(module.name) is deleted. Its tasks stay.") { [self] in
            attempt { try store.run("restore_module", ["removed": removed.plain]) }
            reloadTasks()
            reloadPins()
        }
    }

    func moveModule(_ id: String, to index: Int) {
        attempt { try store.run("move_module", ["id": id, "index": index]) }
        withAnimation(Motion.makeRoom) { reloadTasks() }
    }

    // MARK: Lanes

    func createLane(named name: String) {
        guard let project = selectedProject,
              attempt({ try store.createLane(projectId: project.id, name: name, status: .doing) }) != nil
        else { return }
        reloadTasks()
    }

    func renameLane(_ lane: Lane, to name: String) {
        attempt { try store.renameLane(id: lane.id, name: name) }
        reloadTasks()
    }

    func setStatus(_ status: TaskStatus, of lane: Lane) {
        attempt { try store.setLaneStatus(id: lane.id, status: status) }
        reloadTasks()
    }

    func canMove(_ lane: Lane, by offset: Int) -> Bool {
        guard let index = boardLanes.firstIndex(where: { $0.id == lane.id }) else { return false }
        return boardLanes.indices.contains(index + offset)
    }

    func move(_ lane: Lane, by offset: Int) {
        guard canMove(lane, by: offset),
              let index = boardLanes.firstIndex(where: { $0.id == lane.id })
        else { return }
        attempt { try store.moveLane(id: lane.id, index: UInt32(index + offset)) }
        reloadTasks()
    }

    /// Where a deleted lane's tasks go: the lane to its left, else to its right, else the backlog.
    func laneReceivingTasks(from lane: Lane) -> Lane? {
        let board = boardLanes
        guard let index = board.firstIndex(where: { $0.id == lane.id }) else { return nil }
        if index > 0 { return board[index - 1] }
        if index + 1 < board.count { return board[index + 1] }
        return backlogLane
    }

    func deleteLane(_ lane: Lane) {
        guard let target = laneReceivingTasks(from: lane) else { return }
        removeLane(lane, to: target)
    }
}
