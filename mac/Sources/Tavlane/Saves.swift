import AppKit
import SwiftUI
import TavlaneCore

/// A text of a task that the person and someone else changed at once, waiting for one to be picked. `task` has
/// the other text. The rules are those of `Saves.cs` in the Windows app.
struct OpenConflict: Identifiable {
    let id = UUID()
    let task: TaskItem
    let text: TextConflict

    var fieldTitle: String {
        switch text.field {
        case "notes": "Description"
        case "how to test": "How to test"
        default: "Title"
        }
    }

    var actor: String {
        switch text.actor {
        case "": "The app"
        case "cli": "The command line"
        default: text.actor
        }
    }

    fileprivate var withMine: TaskItem {
        var task = task
        switch text.field {
        case "notes": task.notes = text.mine
        case "how to test": task.howToTest = text.mine
        default: task.title = text.mine
        }
        return task
    }
}

extension AppModel {
    /// Saves texts typed over a while. `base` holds the texts the fields were filled with; one that someone else
    /// changed since is not written and waits in `conflicts`. False when nothing was saved: a message says why,
    /// and the caller keeps what was typed. `again` is its Try again.
    @discardableResult
    func saveTexts(_ edited: TaskItem, from base: TaskItem, again: (() -> Void)? = nil) -> Bool {
        let edit: TaskEdit
        do {
            edit = try store.saveTaskEdit(base: base, edited: edited)
        } catch CoreError.NotFound {
            let typed = [(base.title, edited.title), (base.notes, edited.notes), (base.howToTest, edited.howToTest)].filter { $0 != $1 }.map(\.1)
            toasts.show(Toast(id: "task-gone", title: "This task was deleted. Your text is kept here.", look: .error,
                              details: typed.joined(separator: "\n\n"), stays: 0))
            return false
        } catch CoreError.Storage(let message) {
            toasts.show(Toast(id: "save-failed", title: "Could not save. Your text is kept.",
                              buttons: again.map { [ToastButton(title: "Try again", run: $0)] } ?? [], look: .error, details: message, stays: 0))
            return false
        } catch {
            errorMessage = error.userMessage
            return false
        }
        toasts.dismiss("save-failed")
        if let index = tasks.firstIndex(where: { $0.id == edit.task.id }), tasks[index] != edit.task { replaceLocally(edit.task, at: index) }
        if !edit.conflicts.isEmpty { conflicts += edit.conflicts.map { OpenConflict(task: edit.task, text: $0) } }
        return true
    }

    /// Keeps one of the two texts and says so. Mine is written over the one that was shown: a third one asks
    /// again. Mine was never saved when theirs is kept, so History doesn't have it: Undo writes it.
    func pick(_ conflict: OpenConflict, mine: Bool) {
        guard conflicts.contains(where: { $0.id == conflict.id }) else { return }
        conflicts.removeAll { $0.id == conflict.id }
        if mine {
            writeMine(conflict)
        } else {
            happened("conflict-kept", "\(conflict.actor)’s version is saved") { [self] in writeMine(conflict) }
        }
    }

    private func writeMine(_ conflict: OpenConflict) {
        let waiting = conflicts.count
        if saveTexts(conflict.withMine, from: conflict.task, again: { [self] in writeMine(conflict) }), conflicts.count == waiting {
            happened("conflict-kept", "Your version is saved. The other one is in the history.")
        }
    }

    /// The store itself failed (a drive that is gone, a full disk): what is loaded stays on screen.
    func reportStorage(_ message: String) {
        toasts.show(Toast(
            id: "store-failed", title: "Could not reach your data. The page shows it as it was last read.",
            buttons: [ToastButton(title: "Try again") { [self] in reload() }], look: .error, details: message, stays: 0))
    }

    /// An agent finished what it held: its task went to a Done lane, or to the last of several In Progress lanes,
    /// where it waits for a look. `before` is what was loaded.
    func sayFinished(since before: [TaskItem]) {
        let held = Dictionary(before.filter(\.agentSession.holds).map { ($0.id, $0) }) { first, _ in first }
        guard !held.isEmpty else { return }
        let finished = tasks.filter { task in
            guard let was = held[task.id], !task.agentSession.holds, task.laneId != was.laneId else { return false }
            return task.status == .done || waitsForReview(task)
        }
        guard let first = finished.first, let agent = held[first.id]?.agent else { return }
        let title = finished.count == 1 ? "\(agent) finished \(identifier(of: first))" : "\(finished.count) tasks are finished"
        toasts.show(Toast(id: "agent-finished", title: title, buttons: [ToastButton(title: "Review") { [self] in
            if let task = findTask(byID: first.id) { openFull(task) }
        }], look: .agent))
        Self.announce(title)
    }

    // MARK: Deleting a task

    /// Archives the task, and deletes it for good once its message with Undo is gone, ten seconds at the least.
    func deleteTask(_ task: TaskItem) {
        guard attempt({ try store.run("set_tasks_archived", ["ids": [task.id], "archived": true]) }) != nil else { return }
        if selectedTaskID == task.id { selectedTaskID = nil }
        reloadTasks()
        reloadPins()
        let message = "task-deleted-\(task.id)"
        happened(message, "\(identifier(of: task)) is deleted", stays: 10) { [self] in
            guard let pending = deleting.removeValue(forKey: task.id) else { return }
            pending.cancel()
            attempt { try store.run("set_tasks_archived", ["ids": [task.id], "archived": false]) }
            reloadTasks()
            reloadPins()
        }
        deleting[task.id] = Task { [weak self] in
            repeat {
                try? await Task.sleep(for: .seconds(1))
                if Task.isCancelled { return }
            } while self?.toasts.has(message) == true
            self?.finishDelete(task.id)
        }
    }

    private func finishDelete(_ id: String) {
        guard deleting.removeValue(forKey: id) != nil else { return }
        // The core refuses one that was restored meanwhile.
        try? store.run("delete_archived", ["items": [["kind": "task", "id": id]]])
        reloadTasks()
    }

    /// The app is about to end.
    func finishDeletes() {
        for (id, pending) in deleting {
            pending.cancel()
            finishDelete(id)
        }
    }
}

/// Both texts, with who wrote the other one and when. It closes only with a choice.
struct ConflictSheet: View {
    let model: AppModel
    let conflict: OpenConflict
    @ViewState private var isMine = true
    @ViewState private var isCopied = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("\(conflict.actor) changed this while you typed").font(Typo.strong)
            Text("\(conflict.fieldTitle) of \(model.identifier(of: conflict.task)). Both versions are kept until you pick one.").foregroundStyle(Tone.text2)
            version("Yours", conflict.text.mine, isChosen: isMine) { isMine = true }.padding(.top, 6)
            version(conflict.text.at > 0 ? "\(conflict.actor), \(TaskHistory.ago(conflict.text.at))" : conflict.actor, conflict.text.theirs, isChosen: !isMine) {
                isMine = false
            }
            HStack(spacing: 8) {
                Button(isCopied ? "Both versions copied" : "Copy both") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString("\(conflict.text.mine)\n\n\(conflict.text.theirs)", forType: .string)
                    isCopied = true
                }
                .control(.quiet)
                Spacer()
                Button(isMine ? "Keep mine" : "Keep theirs") { model.pick(conflict, mine: isMine) }
                    .keyboardShortcut(.defaultAction)
                    .control(.primary)
            }
            .padding(.top, 6)
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .padding(20)
        .frame(width: 460)
        .background(Tone.raised)
        .interactiveDismissDisabled()
    }

    private func version(_ who: String, _ words: String, isChosen: Bool, _ pick: @escaping () -> Void) -> some View {
        Button(action: pick) {
            VStack(alignment: .leading, spacing: 2) {
                Text(who).font(Typo.small).foregroundStyle(Tone.text2)
                ScrollView {
                    Text(words.isEmpty ? "Empty" : words).foregroundStyle(words.isEmpty ? Tone.text3 : Tone.text).frame(maxWidth: .infinity, alignment: .leading)
                }
                .frame(maxHeight: 140)
                .fixedSize(horizontal: false, vertical: true)
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 9)
            .contentShape(Rectangle())
            .surface(Tone.raised, edge: isChosen ? Tone.text : Tone.line, corner: 8)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isChosen ? .isSelected : [])
    }
}
