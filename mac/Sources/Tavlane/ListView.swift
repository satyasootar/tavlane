import AppKit
import TavlaneCore
import SwiftUI

/// The List: one line a task under its lane's band, which stays at the top while its rows scroll. Values
/// change in the row; chosen rows change together from the bar at the bottom.
struct ListLayoutView: View {
    @Bindable var model: AppModel
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    @AppStorage(SettingKey.doneDisplay) private var doneDisplay: DoneDisplay = .collapsed
    @AppStorage(SettingKey.density) private var density: CardDensity = .comfortable
    @ViewState private var chosen: Set<String> = []
    /// The row the last choice was made on, for a range.
    @ViewState private var anchor: String?
    @ViewState private var tier = ListTier.full
    @ViewState private var rows = RowViews()
    @FocusState private var hasKeyboard: Bool

    private struct LaneGroup: Identifiable {
        let lane: Lane
        let tasks: [TaskItem]
        let isFolded: Bool
        var id: String { lane.id }
    }

    /// In progress first, then To Do, Backlog, and Done.
    private var groups: [LaneGroup] {
        let order: [TaskStatus] = [.doing, .todo, .backlog, .done]
        return order.flatMap { status in model.lanes.filter { $0.status == status } }
            .filter { $0.status != .done || doneDisplay != .hidden }
            .map { LaneGroup(lane: $0, tasks: model.visibleTasks(in: $0, doneCutoff: doneWindow.cutoffMillis), isFolded: model.isFolded($0)) }
    }

    var body: some View {
        let groups = groups
        let idWidth = CGFloat(max(4, (groups.flatMap(\.tasks).map(\.number).max().map { "\($0)".count } ?? 1)
            + (model.selectedProject?.key.count ?? 3) + 1)) * 7.5 + 6
        ScrollViewReader { proxy in
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 0, pinnedViews: [.sectionHeaders]) {
                    ForEach(groups) { group in
                        Section {
                            if model.addingTaskInLaneID == group.lane.id {
                                HStack(spacing: 8) {
                                    LaneIcon(model: model, lane: group.lane)
                                    NewTaskField(model: model, lane: group.lane, cardStyle: false)
                                }
                                .padding(.leading, 28)
                                .frame(minHeight: rowHeight)
                            }
                            if !group.isFolded {
                                ForEach(group.tasks, id: \.id) { task in
                                    row(task, in: group, idWidth: idWidth, all: groups)
                                        .id(task.id)
                                }
                                DropEnd { drop($0, before: nil, in: group.lane) }
                            }
                        } header: {
                            band(group)
                                .id("band-" + group.id)
                        }
                    }
                }
                .padding(.horizontal, 16)
                .padding(.top, 4)
                .padding(.bottom, chosen.isEmpty ? 24 : 80)
            }
            .onChange(of: model.focusedTaskID) {
                if let id = model.focusedTaskID { proxy.scrollTo(id) }
            }
        }
        .focusable()
        .focusEffectDisabled()
        .focused($hasKeyboard)
        .onKeyPress(phases: [.down, .repeat]) { key(at: $0, in: groups) }
        .onDeleteCommand { if let task = model.commandTask { model.requestDelete(task) } }
        .onExitCommand { chosen.isEmpty ? (model.selectedTaskID = nil) : chosen.removeAll() }
        .overlay(alignment: .bottom) {
            if !chosen.isEmpty {
                ChosenBar(model: model, ids: groups.flatMap(\.tasks).map(\.id).filter(chosen.contains)) { chosen.removeAll() }
                    .transition(.offset(y: 12).combined(with: .opacity))
            }
        }
        .animation(Motion.popIn, value: chosen.isEmpty)
        .onChange(of: model.taskRevision) {
            let ids = Set(model.tasks.map(\.id))
            if !chosen.isSubset(of: ids) { chosen.formIntersection(ids) }
        }
        .onGeometryChange(for: ListTier.self) { ListTier(width: $0.size.width) } action: { tier = $0 }
    }

    private var rowHeight: CGFloat { density == .compact ? 32 : 40 }

    private func band(_ group: LaneGroup) -> some View {
        HStack(spacing: 8) {
            Button { fold(group) } label: {
                HStack(spacing: 8) {
                    Image(systemName: "chevron.right")
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(Tone.text2)
                        .rotationEffect(.degrees(group.isFolded ? 0 : 90))
                        .frame(width: 12)
                    LaneIcon(model: model, lane: group.lane)
                    Text(group.lane.name).font(Typo.textStrong)
                    Text("\(group.tasks.count)").foregroundStyle(Tone.text3)
                    Spacer()
                }
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("\(group.lane.name), \(group.tasks.count) tasks, \(group.isFolded ? "folded" : "open")")
            Button {
                if group.isFolded { fold(group) }
                model.addingTaskInLaneID = group.lane.id
            } label: { Image(systemName: "plus") }
                .iconControl("New task in \(group.lane.name)")
                .controlSize(.small)
        }
        .padding(.horizontal, 8)
        .frame(height: 36)
        .surface(Tone.sunk, corner: 6)
        .overlay {
            if hasKeyboard && model.focusedTaskID == "band-" + group.id { focusRing }
        }
        .contextMenu { LaneMenu(model: model, lane: group.lane) }
        .dropDestination(for: TaskDrag.self) { items, _ in
            drop(items, before: model.tasks(in: group.lane).first?.id, in: group.lane)
        }
        .padding(.vertical, 3)
        .background(Tone.page)
    }

    private var focusRing: some View {
        RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(.tint, lineWidth: 2)
    }

    private func fold(_ group: LaneGroup) {
        withAnimation(Motion.makeRoom) { model.setFolded(group.lane, !group.isFolded) }
    }

    private func row(_ task: TaskItem, in group: LaneGroup, idWidth: CGFloat, all: [LaneGroup]) -> some View {
        ListRow(
            model: model, task: task, tier: tier, height: rowHeight, idWidth: idWidth,
            isChosen: chosen.contains(task.id), showsBoxes: !chosen.isEmpty, isFinishing: model.finishingTaskID == task.id,
            isFocused: hasKeyboard && model.focusedTaskID == task.id,
            toggle: { choose(task.id, range: NSEvent.modifierFlags.contains(.shift), in: all) },
            press: {
                hasKeyboard = true
                model.focusedTaskID = task.id
                let flags = NSEvent.modifierFlags
                if flags.contains(.shift) || flags.contains(.command) {
                    choose(task.id, range: flags.contains(.shift), in: all)
                } else {
                    model.selectedTaskID = task.id
                }
            },
            finish: { finish(task) })
            .background(RowView(id: task.id, rows: rows))
            .contextMenu { TaskMenu(model: model, task: task) }
            .draggable(TaskDrag(id: task.id)) {
                Text("\(model.identifier(of: task))  \(task.title)").lineLimit(1).padding(8).frame(maxWidth: 320)
            }
            .modifier(DropLine { drop($0, before: task.id, in: group.lane) })
    }

    // MARK: What a row does

    private func choose(_ id: String, range: Bool, in groups: [LaneGroup]) {
        let ids = groups.filter { !$0.isFolded }.flatMap(\.tasks).map(\.id)
        if range, let anchor, let from = ids.firstIndex(of: anchor), let to = ids.firstIndex(of: id) {
            chosen.formUnion(ids[min(from, to)...max(from, to)])
        } else if !chosen.insert(id).inserted {
            chosen.remove(id)
        }
        anchor = id
    }

    /// The ring is a tick for a moment, then the task is in Done.
    private func finish(_ task: TaskItem) {
        guard task.status != .done, model.finishingTaskID == nil else { return }
        model.finishingTaskID = task.id
        Task {
            try? await Task.sleep(for: .milliseconds(Motion.moves ? 400 : 0))
            model.finishingTaskID = nil
            if let now = model.findTask(byID: task.id) { model.finish(now) }
        }
    }

    /// The place is counted in the lane's own order, so rows a filter hides keep theirs.
    @discardableResult
    private func drop(_ items: [TaskDrag], before id: String?, in lane: Lane) -> Bool {
        guard let task = items.first.flatMap({ model.findTask(byID: $0.id) }), task.id != id, task.projectId == lane.projectId
        else { return false }
        let others = model.tasks(in: lane).filter { $0.id != task.id }
        model.move(task, to: lane, at: id.flatMap { id in others.firstIndex { $0.id == id } } ?? others.count)
        return true
    }

    private func key(at press: KeyPress, in groups: [LaneGroup]) -> KeyPress.Result {
        guard press.modifiers.isDisjoint(with: [.command, .control, .option]) else { return .ignored }
        let lines = groups.flatMap { ["band-" + $0.id] + ($0.isFolded ? [] : $0.tasks.map(\.id)) }
        let id = model.focusedTaskID ?? model.selectedTaskID
        let index = id.flatMap(lines.firstIndex(of:))
        let task = id.flatMap(model.findTask(byID:))
        let group = groups.first { group in "band-" + group.id == id || group.tasks.contains { $0.id == id } }
        func step(_ by: Int) -> KeyPress.Result {
            guard !lines.isEmpty else { return .ignored }
            let to = min(max((index ?? (by > 0 ? -1 : lines.count)) + by, 0), lines.count - 1)
            model.focusedTaskID = lines[to]
            return .handled
        }
        func open(_ property: TaskProperty) -> KeyPress.Result {
            guard let task else { return .ignored }
            model.pick(property, for: chosen.contains(task.id) ? Array(chosen) : [task.id], under: rows.view(of: task.id))
            return .handled
        }
        switch press.key {
        case .upArrow: return step(-1)
        case .downArrow: return step(1)
        case .leftArrow:
            guard let group, !group.isFolded else { return .ignored }
            fold(group)
            model.focusedTaskID = "band-" + group.id
            return .handled
        case .rightArrow:
            guard let group, group.isFolded else { return .ignored }
            fold(group)
            return .handled
        case .space:
            guard let task else { return .ignored }
            choose(task.id, range: press.modifiers.contains(.shift), in: groups)
            return .handled
        case .return:
            if let task { model.selectedTaskID = task.id } else if let group { fold(group) } else { return .ignored }
            return .handled
        default:
            switch press.characters.lowercased() {
            case "s": return open(.status)
            case "p": return open(.priority)
            case "l": return open(.label)
            case "m": return open(.module)
            case "d": return open(.due)
            default: return .ignored
            }
        }
    }
}

/// What a row has room for.
private nonisolated enum ListTier: Int, Comparable {
    case bare, noLabel, noModule, full

    init(width: CGFloat) {
        self = width < 700 ? .bare : width < 800 ? .noLabel : width < 900 ? .noModule : .full
    }

    static func < (one: Self, two: Self) -> Bool { one.rawValue < two.rawValue }
}

/// A task on its way to another place in the List.
struct TaskDrag: Codable, Transferable {
    let id: String

    static var transferRepresentation: some TransferRepresentation {
        CodableRepresentation(contentType: .data)
    }
}

/// The AppKit views behind the rows, for the lists that a key opens.
private final class RowViews {
    private let views = NSMapTable<NSString, NSView>.strongToWeakObjects()

    func view(of id: String) -> NSView? { views.object(forKey: id as NSString) }
    func set(_ view: NSView, for id: String) { views.setObject(view, forKey: id as NSString) }
}

private struct RowView: NSViewRepresentable {
    let id: String
    let rows: RowViews

    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        rows.set(view, for: id)
        return view
    }

    func updateNSView(_ view: NSView, context: Context) { rows.set(view, for: id) }
}

/// A line over the row a dragged one would land in front of.
private struct DropLine: ViewModifier {
    let drop: ([TaskDrag]) -> Bool
    @ViewState private var isOver = false

    func body(content: Content) -> some View {
        content
            .overlay(alignment: .top) { if isOver { Capsule().fill(.tint).frame(height: 2) } }
            .dropDestination(for: TaskDrag.self) { items, _ in drop(items) } isTargeted: { isOver = $0 }
    }
}

/// The room under a group's last row, where a dragged one lands at the end.
private struct DropEnd: View {
    let drop: ([TaskDrag]) -> Bool

    var body: some View {
        Color.clear
            .frame(height: 8)
            .contentShape(Rectangle())
            .modifier(DropLine(drop: drop))
    }
}

private struct ListRow: View {
    let model: AppModel
    let task: TaskItem
    let tier: ListTier
    let height: CGFloat
    let idWidth: CGFloat
    let isChosen: Bool
    let showsBoxes: Bool
    let isFinishing: Bool
    let isFocused: Bool
    let toggle: () -> Void
    let press: () -> Void
    let finish: () -> Void
    @AppStorage(SettingKey.showTaskID) private var showsID = true
    @AppStorage(SettingKey.showPriority) private var showsPriority = true
    @AppStorage(SettingKey.showDueDate) private var showsDueDate = true
    @AppStorage(SettingKey.showLabels) private var showsLabels = true
    @AppStorage(SettingKey.showModule) private var showsModule = true
    @ViewState private var isHovered = false

    private var isDone: Bool { task.status == .done || isFinishing }
    /// Values that aren't set say their names while the row is looked at.
    private var isLookedAt: Bool { isHovered || isFocused }

    var body: some View {
        HStack(spacing: 8) {
            Button(action: toggle) {
                Image(systemName: isChosen ? "checkmark.square.fill" : "square")
                    .foregroundStyle(isChosen ? AnyShapeStyle(.tint) : AnyShapeStyle(Tone.text3))
                    .frame(width: 20, height: 20)
                    .contentShape(Rectangle())
            }
            .opacity(isChosen || showsBoxes || isLookedAt ? 1 : 0)
            .accessibilityLabel(isChosen ? "Take out of the choice" : "Choose")
            PickButton { model.pick(.status, for: [task.id], under: $0) } label: {
                StatusIcon(status: isFinishing ? .done : task.status, isLater: model.isLater(task)).frame(width: 20, height: 24)
            }
            .help("Status")
            if showsID {
                Text(model.identifier(of: task))
                    .font(Typo.small.monospacedDigit())
                    .foregroundStyle(Tone.text3)
                    .frame(width: idWidth, alignment: .leading)
            }
            title
                .frame(maxWidth: .infinity, alignment: .leading)
                .overlay(alignment: .trailing) {
                    if isHovered && !isDone {
                        Button(action: finish) { Image(systemName: "checkmark") }
                            .iconControl("Finish (⌘↩)")
                            .controlSize(.small)
                            .background(Tone.hover)
                    }
                }
            if task.agentSession.holds {
                HStack(spacing: 6) {
                    LiveDot(isStuck: task.agentSession == .blocked)
                    if tier > .bare { Text(task.agent).lineLimit(1).foregroundStyle(Tone.text2) }
                }
                .help(task.agentSession == .blocked ? "\(task.agent) needs you" : "\(task.agent) is working")
            }
            if showsLabels && tier > .noLabel { label }
            if showsModule && tier > .noModule {
                value(.module, width: 90, shows: model.module(of: task) != nil, name: "Module") {
                    Text(model.module(of: task)?.name ?? "Module").lineLimit(1)
                }
            }
            if showsPriority {
                value(.priority, width: 24, shows: task.priority != .noPriority, name: "Priority") {
                    PriorityIcon(priority: task.priority)
                }
            }
            if showsDueDate { date }
        }
        .buttonStyle(.plain)
        .padding(.horizontal, 8)
        .frame(height: height)
        .background(
            model.selectedTaskID == task.id || isChosen ? Tone.selected : isHovered ? Tone.hover : .clear,
            in: RoundedRectangle(cornerRadius: 6, style: .continuous))
        .overlay {
            if isFocused { RoundedRectangle(cornerRadius: 6, style: .continuous).strokeBorder(.tint, lineWidth: 2) }
        }
        .contentShape(Rectangle())
        .onTapGesture(perform: press)
        .simultaneousGesture(TapGesture(count: 2).onEnded { model.openFull(task) })
        .onHover { isHovered = $0 }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(spoken)
        .accessibilityAction(named: "Open", press)
        .accessibilityAction(named: "Finish", finish)
    }

    @ViewBuilder
    private var title: some View {
        if model.renamingTaskID == task.id {
            TitleField(title: task.title, font: Typo.textMedium) { title in
                if let title { model.renameTask(task, to: title) } else { model.renamingTaskID = nil }
            }
        } else {
            Text(task.title)
                .font(isDone ? Typo.text : Typo.textMedium)
                .foregroundStyle(isDone ? Tone.text2 : Tone.text)
                .lineLimit(1)
        }
    }

    private var label: some View {
        let labels = model.labels(of: task)
        return value(.label, width: 100, shows: !labels.isEmpty, name: "Label") {
            HStack(spacing: 5) {
                if let first = labels.first { Circle().fill(Palette.color(first.color)).frame(width: 7, height: 7) }
                Text(labels.first?.name ?? "Label").lineLimit(1)
                if labels.count > 1 { Text("+\(labels.count - 1)").foregroundStyle(Tone.text3) }
            }
        }
        .help(labels.map(\.name).joined(separator: ", "))
    }

    private var date: some View {
        value(.due, width: 68, shows: task.dueDate != nil, name: "Due date", alignment: .trailing) {
            Text(task.dueDate.map(Day.label(for:)) ?? "Date")
                .font(DueTone(task).isLoud ? Typo.small.weight(.semibold) : Typo.small)
                .foregroundStyle(task.dueDate == nil ? Tone.text3 : DueTone(task).color)
        }
    }

    private func value(
        _ property: TaskProperty, width: CGFloat, shows: Bool, name: String, alignment: Alignment = .leading,
        @ViewBuilder label: @escaping () -> some View
    ) -> some View {
        PickButton { model.pick(property, for: [task.id], under: $0) } label: {
            label()
                .font(Typo.small)
                .foregroundStyle(shows ? Tone.text2 : Tone.text3)
                .frame(width: width, height: 24, alignment: alignment)
        }
        .opacity(shows || isLookedAt ? 1 : 0)
        .help(name)
        .accessibilityLabel(name)
    }

    private var spoken: String {
        let lane = model.lanes.first { $0.id == task.laneId }?.name ?? task.status.title
        var parts = [model.identifier(of: task), task.title, lane]
        if task.priority != .noPriority { parts.append(task.priority.title) }
        if let due = task.dueDate {
            parts.append("due \(Day.label(for: due))")
            if !isDone && Day.isOverdue(due) { parts.append("late") }
        }
        return parts.joined(separator: ", ")
    }
}

/// How a due date is written: late and today in their colors, any other quietly.
struct DueTone {
    let color: Color
    let isLoud: Bool

    init(_ task: TaskItem) {
        let isLate = task.status != .done && task.dueDate.map(Day.isOverdue) == true
        let isToday = task.status != .done && task.dueDate == Day.today
        color = isLate ? Tone.late : isToday ? Tone.today : Tone.text3
        isLoud = isLate || isToday
    }
}

/// Changes every chosen task at once.
private struct ChosenBar: View {
    let model: AppModel
    let ids: [String]
    let clear: () -> Void

    var body: some View {
        HStack(spacing: 4) {
            Text(ids.count == 1 ? "1 task chosen" : "\(ids.count) tasks chosen")
                .font(Typo.textMedium)
                .padding(.horizontal, 8)
            pick("Status", .status)
            pick("Priority", .priority)
            pick("Label", .label)
            pick("Module", .module)
            pick("Date", .due)
            Button("Archive") {
                model.archiveTasks(ids)
                clear()
            }
            .control(.quiet)
            Button(action: clear) { Image(systemName: "xmark") }
                .iconControl("Clear the choice (Escape)")
        }
        .padding(6)
        .overlaySurface()
        .padding(.bottom, 20)
    }

    private func pick(_ title: String, _ property: TaskProperty) -> some View {
        PickButton { model.pick(property, for: ids, under: $0) } label: { Text(title) }
            .control(.quiet)
    }
}
