import Foundation
import TavlaneCore
import SwiftUI

/// Work items, and export and import.
extension AppModel {
    // MARK: Tasks

    var newTasksGoOnTop: Bool {
        defaults.choice(SettingKey.newTaskPosition, default: NewTaskPosition.top) == .top
    }

    @discardableResult
    func addTask(titled title: String, in lane: Lane, due: String? = nil) -> Bool {
        guard var task = attempt({ try store.createTask(laneId: lane.id, title: title, atTop: newTasksGoOnTop) })
        else { return false }
        if filteredModuleID != nil || due != nil {
            task.moduleId = filteredModuleID
            task.dueDate = due
            attempt { try store.updateTask(task: task) }
        }
        reloadTasks()
        return true
    }

    /// `index` counts the lane's tasks without the moved one.
    func moveTask(_ taskID: String, to lane: Lane, at index: Int) {
        attempt { try store.moveTask(id: taskID, laneId: lane.id, index: UInt32(max(index, 0))) }
        reloadTasks()
    }

    func canMove(_ task: TaskItem, byLanes offset: Int) -> Bool {
        let order = lanes(forProject: task.projectId)
        guard let index = order.firstIndex(where: { $0.id == task.laneId }) else { return false }
        return order.indices.contains(index + offset)
    }

    func move(_ task: TaskItem, byLanes offset: Int) {
        let order = lanes(forProject: task.projectId)
        guard let index = order.firstIndex(where: { $0.id == task.laneId }),
              order.indices.contains(index + offset)
        else { return }
        move(task, to: order[index + offset], at: 0)
    }

    func setStatus(_ status: TaskStatus, of task: TaskItem) {
        attempt { try store.setTaskStatus(id: task.id, status: status) }
        reloadTasks()
    }

    func setPriority(_ priority: Priority, of task: TaskItem) {
        var edited = task
        edited.priority = priority
        save(edited, from: task)
    }

    /// Saves edits from the inspector without reloading, so nothing reorders while someone types.
    /// Saves a title edited in place. An empty title keeps the old one.
    func renameTask(_ task: TaskItem, to title: String) {
        renamingTaskID = nil
        let trimmed = title.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, trimmed != task.title else { return }
        var edited = task
        edited.title = trimmed
        save(edited, from: task)
    }

    /// Selects the task, or starts renaming it when it is already selected (like a name in Finder).
    func clickTitle(of task: TaskItem) {
        if selectedTaskID == task.id {
            renamingTaskID = task.id
        } else {
            selectedTaskID = task.id
        }
    }

    /// Saves what an editor changed from `base`, the task as that editor last showed it: fields it
    /// didn't change keep what they are now in the store, so an edit that came in meanwhile (from an
    /// agent, the command, or the board) isn't put back.
    func save(_ edited: TaskItem, from base: TaskItem) {
        guard edited != base,
              let index = tasks.firstIndex(where: { $0.id == edited.id }),
              !edited.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
              let saved = attempt({ try store.updateTaskFrom(base: base, edited: edited) })
        else { return }
        replaceLocally(saved, at: index)
    }

    /// Marks a just-dropped task so its card skips the move animation while the board settles.
    func settle(_ taskID: String) {
        settlingTaskID = taskID
        Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(350))
            if self?.settlingTaskID == taskID { self?.settlingTaskID = nil }
        }
    }

    func endDrag() {
        dragging = nil
    }

    /// Deletes at once, or asks first when "Ask before deleting tasks" is on.
    func requestDelete(_ task: TaskItem) {
        if defaults.bool(forKey: SettingKey.confirmDeletes) {
            question = Question(
                title: "Delete \(identifier(of: task))?",
                text: "Its history and files go too. You can undo this for 10 seconds, or archive it and keep everything.",
                button: "Delete", instead: ("Archive instead", { [self] in archiveTask(task) })
            ) { [self] in deleteTask(task) }
        } else {
            deleteTask(task)
        }
    }

    /// Hides the task from the board; it waits in the project's archive until restored.
    func archiveTask(_ task: TaskItem) {
        archiveTasks([task.id])
    }

    /// Hands a task an agent holds back, so another agent can claim it. The app never claims.
    func releaseTask(_ task: TaskItem) {
        guard task.agentSession.holds else { return }
        guard attempt({ try store.releaseTask(id: task.id, agent: task.agent, claim: nil) }) != nil else { return }
        reloadTasks()
        happened("task-released", "\(identifier(of: task)) is taken back from \(task.agent)") { [self] in
            attempt { try store.run("undo_release", ["id": task.id]) }
            reloadTasks()
        }
    }

    func restoreTask(_ task: TaskItem) {
        attempt { try store.restoreTask(id: task.id) }
        reloadTasks()
    }

    func archivedTasks(forProject projectID: String) -> [TaskItem] {
        attempt { try store.archivedTasks(projectId: projectID) } ?? []
    }

    // MARK: Item links

    func isBlocked(_ taskID: String) -> Bool {
        blockedTaskIDs.contains(taskID)
    }

    func links(for taskID: String) -> [ItemLink] {
        _ = storeRevision
        return attempt { try store.itemLinks(taskId: taskID) } ?? []
    }

    func findTask(byID id: String) -> TaskItem? {
        if let current = tasks.first(where: { $0.id == id }) { return current }
        return attempt { try store.task(id: id) } ?? nil
    }

    func openLinkCandidates(excluding taskID: String) -> [LinkCandidate] {
        projects.flatMap { project -> [LinkCandidate] in
            let items = attempt { try store.tasks(projectId: project.id) } ?? []
            return items.compactMap { item -> LinkCandidate? in
                guard item.id != taskID, item.status != .done else { return nil }
                return LinkCandidate(
                    task: item,
                    identifier: "\(project.key)-\(item.number)",
                    projectName: project.name
                )
            }
        }
    }

    @discardableResult
    func createItemLink(sourceItemID: String, kind: LinkKind, targetItemID: String?, targetRef: String?) -> Bool {
        guard attempt({
            try store.createItemLink(sourceItem: sourceItemID, kind: kind, targetItem: targetItemID, targetRef: targetRef)
        }) != nil else { return false }
        reloadTasks()
        return true
    }

    func deleteItemLink(id: String) {
        guard attempt({ try store.deleteItemLink(id: id) }) != nil else { return }
        reloadTasks()
    }

    // MARK: Export and import

    func exportJSON() -> String? {
        attempt { try store.exportJson() }
    }

    func importJSON(_ json: String, mode: ImportMode) -> ImportSummary? {
        let summary = attempt { try store.importJson(json: json, mode: mode) }
        reload()
        return summary
    }
}
