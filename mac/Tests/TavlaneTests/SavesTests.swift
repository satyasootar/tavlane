import AppKit
import TavlaneCore
import XCTest
@testable import Tavlane

/// Texts two changed at once, deleting with Undo, the archive, and a backup in a broken store's place, as in the Windows app.
@MainActor
final class SavesTests: XCTestCase {
    private func make(_ path: String = ":memory:") throws -> (AppModel, TaskItem) {
        // A message looks for the main window.
        _ = NSApplication.shared
        let store = try ProjectStore.open(path: path)
        let project = try store.createProject(name: "Website")
        let lane = try XCTUnwrap(try store.lanes(projectId: project.id).first { $0.status == .todo })
        let task = try store.createTask(laneId: lane.id, title: "Contact page copy", atTop: false)
        let defaults = try XCTUnwrap(UserDefaults(suiteName: "SavesTests"))
        defaults.removePersistentDomain(forName: "SavesTests")
        SettingKey.registerDefaults(in: defaults)
        let model = AppModel(store: store, storePath: path, defaults: defaults)
        model.destination = .project(project.id)
        return (model, task)
    }

    func testATextBothChangedWaitsUntilOneIsPicked() throws {
        let (model, task) = try make()
        func change(_ notes: String) throws {
            var theirs = try XCTUnwrap(try model.store.task(id: task.id))
            theirs.notes = notes
            _ = try model.store.updateTask(task: theirs)
            model.reloadTasks()
        }
        try change("Theirs")
        var edited = task
        (edited.title, edited.notes) = ("Renamed", "Mine")
        XCTAssertTrue(model.saveTexts(edited, from: task))
        XCTAssertEqual(model.tasks.first?.title, "Renamed")
        XCTAssertEqual(model.tasks.first?.notes, "Theirs")
        let open = try XCTUnwrap(model.conflicts.first)
        XCTAssertEqual([open.fieldTitle, open.text.mine, open.text.theirs], ["Description", "Mine", "Theirs"])
        model.pick(open, mine: true)
        XCTAssertTrue(model.conflicts.isEmpty)
        XCTAssertEqual(try model.store.task(id: task.id)?.notes, "Mine")

        // Theirs: nothing is written, until Undo.
        let stale = try XCTUnwrap(model.tasks.first)
        try change("Theirs again")
        edited = stale
        edited.notes = "Mine again"
        model.saveTexts(edited, from: stale)
        model.pick(try XCTUnwrap(model.conflicts.first), mine: false)
        XCTAssertEqual(try model.store.task(id: task.id)?.notes, "Theirs again")
        model.toasts.current?.buttons.first?.run()
        XCTAssertEqual(try model.store.task(id: task.id)?.notes, "Mine again")

        // A task that is gone: what was typed is in the message.
        try model.store.deleteTask(id: task.id)
        edited.notes = "Written late"
        XCTAssertFalse(model.saveTexts(edited, from: stale))
        model.toasts.dismiss("conflict-kept")
        XCTAssertEqual(model.toasts.current?.details, "Written late")
    }

    func testADeletedTaskComesBackWithUndoAndIsInTheArchiveMeanwhile() throws {
        let (model, task) = try make()
        model.deleteTask(task)
        XCTAssertTrue(model.tasks.isEmpty)
        model.toasts.current?.buttons.first?.run()
        XCTAssertEqual(model.tasks.map(\.id), [task.id])
        model.deleteTask(task)
        model.finishDeletes()
        XCTAssertNil(try model.store.task(id: task.id))
    }

    func testTheArchiveSaysWhereAnItemIsBack() throws {
        let (model, task) = try make()
        model.archiveTask(task)
        model.openArchive(.tasks)
        let row = try XCTUnwrap(model.archive("contact", offset: 0, limit: 100).items.first)
        XCTAssertEqual([row.key, row.fact, row.since], [model.identifier(of: task), "Today", "Archived today"])
        model.restoreArchived([row])
        XCTAssertEqual(model.toasts.current?.title, "\(row.key) is back in To Do")
        XCTAssertEqual(model.toasts.current?.buttons.map(\.title), ["Open", "Undo"])
        model.toasts.current?.buttons.last?.run()
        XCTAssertTrue(model.tasks.isEmpty)
        model.restoreArchived([row])
        model.toasts.current?.buttons.first?.run()
        XCTAssertFalse(model.showsArchive)
        XCTAssertEqual(model.selectedTaskID, task.id)
    }

    func testABackupTakesThePlaceOfAStoreThatCannotBeOpened() throws {
        let folder = FileManager.default.temporaryDirectory.appending(path: "tavlane-\(UUID().uuidString)", directoryHint: .isDirectory)
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: folder) }
        let (model, _) = try make()
        let backup = folder.appending(path: "backup.json")
        try XCTUnwrap(model.exportJSON()).write(to: backup, atomically: true, encoding: .utf8)
        let path = folder.appending(path: "Tavlane.sqlite").path(percentEncoded: false)
        try "not a database, and long enough to be read as one".write(toFile: path, atomically: true, encoding: .utf8)
        try Backups.restore(backup, to: path)
        XCTAssertEqual(try ProjectStore.open(path: path).projects(includeArchived: false).map(\.name), ["Website"])
        XCTAssertTrue(try FileManager.default.contentsOfDirectory(atPath: folder.path).contains { $0.contains(".unreadable-") })
    }
}
