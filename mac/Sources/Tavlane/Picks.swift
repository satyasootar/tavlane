import AppKit
import TavlaneCore
import SwiftUI

/// What a list picks a value for.
enum TaskProperty {
    case status, priority, kind, label, module, due, start
}

/// What was picked.
enum PickedValue {
    case lane(Lane), priority(Priority), kind(TaskKind), module(Module?), label(TaskLabel, Bool), day(String?)
}

/// What there is now, ticked in the list. For several tasks only what they all have.
struct PickedNow {
    var laneID: String?
    var priority: Priority?
    var kind: TaskKind?
    var moduleID: String??
    var labelIDs: Set<String> = []
    var day: String?

    init() {}

    init(_ tasks: [TaskItem], _ property: TaskProperty) {
        guard let first = tasks.first else { return }
        func same<Value: Equatable>(_ value: (TaskItem) -> Value) -> Value? {
            tasks.allSatisfy { value($0) == value(first) } ? value(first) : nil
        }
        laneID = same(\.laneId)
        priority = same(\.priority)
        kind = same(\.kind)
        moduleID = same(\.moduleId)
        labelIDs = tasks.dropFirst().reduce(Set(first.labelIds)) { $0.intersection($1.labelIds) }
        day = (property == .start ? same(\.startDate) : same(\.dueDate)) ?? nil
    }
}

/// A line of a list that runs a closure. The lists are the system's menus: they stay in the screen, take
/// typed letters, arrows, Return, and Escape, and a screen reader knows them.
nonisolated final class PickItem: NSMenuItem {
    private let run: () -> Void

    @MainActor init(_ title: String, image: NSImage? = nil, isOn: Bool = false, run: @escaping () -> Void) {
        self.run = run
        super.init(title: title, action: #selector(choose), keyEquivalent: "")
        target = self
        self.image = image
        state = isOn ? .on : .off
    }

    @available(*, unavailable)
    required init(coder: NSCoder) { fatalError("made in code only") }

    @MainActor @objc private func choose() { run() }
}

enum PickIcon {
    static func symbol(_ name: String, _ color: NSColor? = nil) -> NSImage? {
        let image = NSImage(systemSymbolName: name, accessibilityDescription: nil)
        guard let color else { return image }
        return image?.withSymbolConfiguration(.init(paletteColors: [color]))
    }

    static func dot(_ token: String) -> NSImage {
        let color = NSColor(Palette.color(token))
        return NSImage(size: NSSize(width: 14, height: 14), flipped: false) { rect in
            color.setFill()
            NSBezierPath(ovalIn: rect.insetBy(dx: 3, dy: 3)).fill()
            return true
        }
    }
}

/// The month under the date list.
private final class MonthPicker: NSDatePicker {
    private let picked: (String) -> Void

    init(day: String?, picked: @escaping (String) -> Void) {
        self.picked = picked
        super.init(frame: .zero)
        datePickerStyle = .clockAndCalendar
        datePickerElements = .yearMonthDay
        isBordered = false
        drawsBackground = false
        dateValue = Day.date(from: day) ?? .now
        target = self
        action = #selector(choose)
        sizeToFit()
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { fatalError("made in code only") }

    @objc private func choose() {
        // A step to another month is an action too, from the same day of it: only a press on a day counts.
        guard NSApp.currentEvent?.type == .leftMouseUp || NSApp.currentEvent?.type == .leftMouseDown else { return }
        let point = convert(NSApp.currentEvent?.locationInWindow ?? .zero, from: nil)
        let head: CGFloat = 40
        guard isFlipped ? point.y > head : point.y < bounds.height - head else { return }
        picked(Day.string(from: dateValue))
        enclosingMenuItem?.menu?.cancelTracking()
    }
}

extension AppModel {
    /// The list of a property's values. What is chosen goes to `set`.
    func pickMenu(
        _ property: TaskProperty, projectID: String, now: PickedNow, set: @escaping (PickedValue) -> Void
    ) -> NSMenu {
        let menu = NSMenu()
        menu.autoenablesItems = false
        func add(_ title: String, _ image: NSImage?, _ isOn: Bool = false, _ run: @escaping () -> Void) {
            menu.addItem(PickItem(title, image: image, isOn: isOn, run: run))
        }
        switch property {
        case .status:
            for lane in lanes(forProject: projectID) {
                add(lane.name, PickIcon.symbol(lane.status.symbol, NSColor(isLater(lane) ? Tone.review : lane.status.color)),
                    lane.id == now.laneID) { set(.lane(lane)) }
            }
        case .priority:
            for priority in Priority.all {
                let color: Color = priority == .urgent ? Tone.late : Tone.text2
                add(priority.title, PickIcon.symbol(priority == .urgent ? "exclamationmark.square.fill" : "cellularbars", NSColor(color)),
                    priority == now.priority) { set(.priority(priority)) }
            }
        case .kind:
            for kind in TaskKind.all {
                add(kind.title, PickIcon.symbol(kind.symbol, NSColor(kind.color)), kind == now.kind) { set(.kind(kind)) }
            }
        case .label:
            let all = labels(forProject: projectID)
            for label in all {
                let isOn = now.labelIDs.contains(label.id)
                add(label.name, PickIcon.dot(label.color), isOn) { set(.label(label, !isOn)) }
            }
            if !all.isEmpty { menu.addItem(.separator()) }
            add("Edit labels…", PickIcon.symbol("tag")) { [self] in
                projectSettingsSection = .labels
                projectBeingEdited = project(withID: projectID)
            }
        case .module:
            add("No module", nil, now.moduleID == .some(nil)) { set(.module(nil)) }
            for module in modules(forProject: projectID) where !module.archived {
                add(module.name, PickIcon.symbol("shippingbox"), now.moduleID == .some(module.id)) { set(.module(module)) }
            }
            menu.addItem(.separator())
            add("New module…", PickIcon.symbol("plus")) { [self] in isCreatingModule = true }
        case .due, .start:
            for (title, day) in Day.soon {
                add(title, nil, day == now.day) { set(.day(day)) }
            }
            if now.day != nil {
                menu.addItem(.separator())
                add("No date", PickIcon.symbol("xmark")) { set(.day(nil)) }
            }
            menu.addItem(.separator())
            let month = NSMenuItem()
            let picker = MonthPicker(day: now.day) { set(.day($0)) }
            let holder = NSView(frame: picker.frame.insetBy(dx: -14, dy: -4))
            picker.setFrameOrigin(NSPoint(x: 14, y: 4))
            holder.setFrameSize(NSSize(width: picker.frame.width + 28, height: picker.frame.height + 8))
            holder.addSubview(picker)
            month.view = holder
            menu.addItem(month)
        }
        return menu
    }

    /// Opens the list for tasks of one project, under `view` or at the pointer.
    func pick(_ property: TaskProperty, for taskIDs: [String], under view: NSView?) {
        let tasks = taskIDs.compactMap(findTask(byID:))
        guard let projectID = tasks.first?.projectId else { return }
        pickMenu(property, projectID: projectID, now: PickedNow(tasks, property)) { [self] value in
            put(value, on: taskIDs, start: property == .start)
        }
        .show(under: view)
    }

    /// Saves what was picked on every task: one save, and one Undo when there are several.
    func put(_ value: PickedValue, on taskIDs: [String], start: Bool = false) {
        switch value {
        case .lane(let lane):
            moveTasks(taskIDs, to: lane)
        case .priority(let priority):
            change(taskIDs, to: { _ in ["priority": priority.word] }, back: { ["priority": $0.priority.word] })
        case .kind(let kind):
            change(taskIDs, to: { _ in ["type": kind.word] }, back: { ["type": $0.kind.word] })
        case .module(let module):
            change(taskIDs, to: { _ in ["module": module?.name ?? ""] }, back: { [self] in ["module": self.module(of: $0)?.name ?? ""] })
        case .label(let label, let isOn):
            change(taskIDs, to: { _ in [isOn ? "add_labels" : "remove_labels": [label.name]] },
                   back: { [self] in ["labels": labels(of: $0).map(\.name)] })
        case .day(let day):
            change(taskIDs, to: { _ in [start ? "start" : "due": day ?? ""] },
                   back: { start ? ["start": $0.startDate ?? ""] : ["due": $0.dueDate ?? ""] })
        }
    }

    /// One `update_tasks`, saved together or not at all. `says` is the message; several tasks always get one.
    @discardableResult
    func change(
        _ taskIDs: [String], says: String? = nil, to new: (TaskItem) -> [String: Any], back old: (TaskItem) -> [String: Any]
    ) -> Bool {
        let tasks = taskIDs.compactMap(findTask(byID:))
        func edits(_ values: (TaskItem) -> [String: Any]) -> [[String: Any]] {
            tasks.map { task in values(task).merging(["id": identifier(of: task)]) { $1 } }
        }
        let before = edits(old)
        guard !tasks.isEmpty, attempt({ try store.run("update_tasks", ["tasks": edits(new)]) }) != nil else { return false }
        reloadTasks()
        if says != nil || tasks.count > 1 {
            happened("tasks-changed", says ?? "\(tasks.count) tasks changed") { [self] in
                attempt { try store.run("update_tasks", ["tasks": before]) }
                reloadTasks()
            }
        }
        return true
    }

    /// Moves tasks to the top of a lane, with Undo.
    func moveTasks(_ taskIDs: [String], to lane: Lane) {
        if taskIDs.count == 1, let task = findTask(byID: taskIDs[0]) { return move(task, to: lane, at: 0) }
        let before = taskIDs.compactMap(findTask(byID:)).map { ($0, place(of: $0)) }.sorted { $0.1 < $1.1 }
        guard attempt({
            try store.run("update_tasks", ["tasks": before.map { ["id": identifier(of: $0.0), "status": lane.name] }])
        }) != nil else { return }
        reloadTasks()
        if lane.status == .done { doneTicks += 1 }
        happened("tasks-changed", "\(before.count) tasks moved to \(lane.name)") { [self] in
            // From the top of each lane down, so every place is right when its task arrives.
            for (task, index) in before {
                guard attempt({ try store.moveTask(id: task.id, laneId: task.laneId, index: UInt32(index)) }) != nil else { break }
            }
            reloadTasks()
        }
    }

    /// The task's place among all of its lane's.
    func place(of task: TaskItem) -> Int {
        tasks(forProject: task.projectId).filter { $0.laneId == task.laneId }.firstIndex { $0.id == task.id } ?? 0
    }

    /// The one way a task moves by hand: saved at once, said with an Undo. `index` counts the lane's other tasks.
    func move(_ task: TaskItem, to lane: Lane, at index: Int) {
        let from = place(of: task)
        guard task.laneId != lane.id || from != index else { return }
        guard attempt({ try store.moveTask(id: task.id, laneId: lane.id, index: UInt32(max(index, 0))) }) != nil else { return }
        withAnimation(Motion.makeRoom) { reloadTasks() }
        sayMoved(task, from: from, to: lane)
    }

    /// The message after a move, with the Undo that puts `task` back as it was, its swimlane's value included.
    func sayMoved(_ task: TaskItem, from index: Int, to lane: Lane) {
        if lane.status == .done && task.status != .done { doneTicks += 1 }
        let name = identifier(of: task)
        happened("task-moved", task.laneId == lane.id ? "\(name) moved in \(lane.name)" : "\(name) moved to \(lane.name)") { [self] in
            guard attempt({ try store.moveTask(id: task.id, laneId: task.laneId, index: UInt32(index)) }) != nil else { return }
            if let now = attempt({ try store.task(id: task.id) }) ?? nil,
               now.moduleId != task.moduleId || now.priority != task.priority {
                var back = now
                back.moduleId = task.moduleId
                back.priority = task.priority
                attempt { try store.updateTaskFrom(base: now, edited: back) }
            }
            if let now = attempt({ try store.task(id: task.id) }) ?? nil, now.labelIds != task.labelIds {
                attempt { try store.setTaskLabels(taskId: task.id, labelIds: task.labelIds) }
            }
            withAnimation(Motion.makeRoom) { reloadTasks() }
        }
    }

    /// Moves a task to its project's first Done lane.
    func finish(_ task: TaskItem) {
        guard task.status != .done, let done = lanes(forProject: task.projectId).first(where: { $0.status == .done }) else { return }
        move(task, to: done, at: 0)
    }

    func archiveTasks(_ taskIDs: [String]) {
        let names = taskIDs.compactMap(findTask(byID:)).map(identifier(of:))
        guard !taskIDs.isEmpty,
              attempt({ try store.run("set_tasks_archived", ["ids": taskIDs, "archived": true]) }) != nil else { return }
        if let selectedTaskID, taskIDs.contains(selectedTaskID) { self.selectedTaskID = nil }
        reloadTasks()
        reloadPins()
        happened("task-archived", names.count == 1 ? "\(names[0]) is archived" : "\(names.count) tasks archived") { [self] in
            attempt { try store.run("set_tasks_archived", ["ids": taskIDs, "archived": false]) }
            reloadTasks()
            reloadPins()
        }
    }
}

extension NSMenu {
    func show(under view: NSView?) {
        if let view, view.window != nil {
            popUp(positioning: nil, at: NSPoint(x: 0, y: view.isFlipped ? view.bounds.maxY + 4 : -4), in: view)
        } else {
            popUp(positioning: nil, at: NSEvent.mouseLocation, in: nil)
        }
    }
}

extension Priority {
    /// The name the core knows it by.
    var word: String {
        switch self {
        case .noPriority: "none"
        case .low: "low"
        case .medium: "medium"
        case .high: "high"
        case .urgent: "urgent"
        }
    }
}

extension TaskKind {
    var word: String {
        switch self {
        case .task: "task"
        case .bug: "bug"
        case .feature: "feature"
        case .improvement: "improvement"
        }
    }
}

extension Day {
    /// The days a list offers first: today, tomorrow, the coming Sunday, and Monday next week.
    static var soon: [(String, String)] {
        let weekday = Calendar(identifier: .gregorian).component(.weekday, from: now())
        var days = [("Today", string(daysFromToday: 0)), ("Tomorrow", string(daysFromToday: 1))]
        let toSunday = (8 - weekday) % 7
        if toSunday > 1 { days.append(("Sunday", string(daysFromToday: toSunday))) }
        let toMonday = (9 - weekday) % 7
        days.append(("Next week", string(daysFromToday: toMonday == 0 ? 7 : toMonday)))
        return days
    }
}

/// Where a list opens: the AppKit view behind a control.
final class PickAnchor {
    weak var view: NSView?
}

private struct AnchorView: NSViewRepresentable {
    let anchor: PickAnchor

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        anchor.view = view
        return view
    }

    func updateNSView(_ view: NSView, context: Context) { anchor.view = view }
}

extension View {
    func pickAnchor(_ anchor: PickAnchor) -> some View {
        background(AnchorView(anchor: anchor))
    }
}

/// A control that opens a list under itself.
struct PickButton<Label: View>: View {
    let action: (NSView?) -> Void
    @ViewBuilder let label: () -> Label
    @ViewState private var anchor = PickAnchor()

    var body: some View {
        Button { action(anchor.view) } label: { label().contentShape(Rectangle()) }
            .pickAnchor(anchor)
    }
}
