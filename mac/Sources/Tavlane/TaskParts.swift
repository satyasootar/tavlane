import TavlaneCore
import SwiftUI

enum Board {
    static let laneWidth: CGFloat = 268
    /// Under swimlanes the columns share the page's width, down to this.
    static let minLaneWidth: CGFloat = 200
    /// A folded lane.
    static let stripWidth: CGFloat = 40
    static let laneSpacing: CGFloat = 12
    static let cardCorner: CGFloat = 8
    static let laneCorner: CGFloat = 12
    nonisolated static let space = "board"
    /// One curve for every board movement, so hover, drop, and reflow feel like one motion.
    static var motion: Animation? { Motion.makeRoom }
}

/// A task's status as a ring: dashed in the backlog, empty to do, half full in progress (three quarters,
/// in teal, in a later In Progress lane, where it waits for a look), a disc with a tick when done.
struct StatusIcon: View {
    let status: TaskStatus
    var isLater = false
    var size: CGFloat = 16
    var name: String?

    var body: some View {
        let line = size / 16 * 1.4
        ZStack {
            switch status {
            case .backlog:
                Circle().stroke(Tone.text3, style: StrokeStyle(lineWidth: line, lineCap: .round, dash: [size * 0.12, size * 0.151]))
            case .todo:
                Circle().stroke(Tone.text3, lineWidth: line)
            case .doing:
                Circle().stroke(color, lineWidth: line)
                Pie(share: isLater ? 0.75 : 0.5).fill(color).padding(size * 0.2)
            case .done:
                Circle().fill(Tone.done)
                Tick().stroke(Tone.page, style: StrokeStyle(lineWidth: line * 1.15, lineCap: .round, lineJoin: .round))
            }
        }
        .frame(width: size * 0.775, height: size * 0.775)
        .frame(width: size, height: size)
        .accessibilityElement()
        .accessibilityLabel(name ?? status.title)
    }

    private var color: Color { isLater ? Tone.review : Tone.inProgress }
}

/// A part of a disc, clockwise from the top.
nonisolated struct Pie: Shape {
    var share: Double

    func path(in rect: CGRect) -> Path {
        var path = Path()
        let middle = CGPoint(x: rect.midX, y: rect.midY)
        path.move(to: middle)
        path.addArc(
            center: middle, radius: min(rect.width, rect.height) / 2, startAngle: .degrees(-90),
            endAngle: .degrees(-90 + 360 * share), clockwise: false)
        path.closeSubpath()
        return path
    }
}

/// The tick of a finished task, in its disc.
nonisolated struct Tick: Shape {
    func path(in rect: CGRect) -> Path {
        func at(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
            CGPoint(x: rect.minX + rect.width * x, y: rect.minY + rect.height * y)
        }
        var path = Path()
        path.move(to: at(0.29, 0.52))
        path.addLine(to: at(0.44, 0.67))
        path.addLine(to: at(0.72, 0.36))
        return path
    }
}

/// A lane's status ring: a project's second and later In Progress lanes show as review.
struct LaneIcon: View {
    let model: AppModel
    let lane: Lane
    var size: CGFloat = 16

    var body: some View {
        StatusIcon(status: lane.status, isLater: model.isLater(lane), size: size, name: lane.name)
    }
}

extension AppModel {
    func isLater(_ lane: Lane) -> Bool {
        lane.status == .doing && lanes(forProject: lane.projectId).first { $0.status == .doing }?.id != lane.id
    }

    /// The task waits for a look in a later In Progress lane.
    func isLater(_ task: TaskItem) -> Bool {
        task.status == .doing && lanes(forProject: task.projectId).first { $0.status == .doing }?.id != task.laneId
    }
}

struct DueChip: View {
    let dueDate: String
    let isDone: Bool

    private var isOverdue: Bool {
        !isDone && Day.isOverdue(dueDate)
    }

    var body: some View {
        Chip {
            Image(systemName: "calendar")
            Text(Day.label(for: dueDate))
        }
        .foregroundStyle(isOverdue ? Tone.late : Tone.text2)
    }
}

struct BlockedChip: View {
    var body: some View {
        Chip {
            Image(systemName: "exclamationmark.octagon.fill")
                .foregroundStyle(Tone.late)
            Text("Blocked")
                .foregroundStyle(Tone.late)
        }
        .help("Blocked by an unfinished work item")
        .accessibilityLabel("Blocked by an unfinished work item")
    }
}

/// A board card, four things at most: its id with a bug mark and the priority; the title; one line of
/// first label, module, and due date; and under a line who is working on it. What shows is a setting.
struct TaskCard: View {
    let task: TaskItem
    let identifier: String
    let labels: [TaskLabel]
    var module: Module?
    let isSelected: Bool
    var isFocused = false
    var isBlocked = false
    /// In-place rename: the card shows a text field while `isRenaming`; a click on the title calls
    /// `onTitleClick`, and the field reports the new title (or `nil` for Escape) to `onRename`.
    var isRenaming = false
    var onTitleClick: (() -> Void)?
    var onRename: ((String?) -> Void)?
    @AppStorage(SettingKey.density) private var density: CardDensity = .comfortable
    @AppStorage(SettingKey.showTaskID) private var showsID = true
    @AppStorage(SettingKey.showPriority) private var showsPriority = true
    @AppStorage(SettingKey.showDueDate) private var showsDueDate = true
    @AppStorage(SettingKey.showLabels) private var showsLabels = true
    @AppStorage(SettingKey.showModule) private var showsModule = true
    @AppStorage(SettingKey.showKind) private var showsKind = false
    @AppStorage(SettingKey.showStartDate) private var showsStart = false
    @AppStorage(SettingKey.showCreatedBy) private var showsMaker = false
    @AppStorage(SettingKey.cardStyle) private var style: SurfaceStyle = .solid
    @ViewState private var isHovered = false

    private var compositesGlassContent: Bool {
        #if TEST_TOOLS
        CardRasterExperiment.glassEnabled
        #else
        true
        #endif
    }

    private var isDone: Bool { task.status == .done }
    private var showsKindIcon: Bool { showsKind || task.kind == .bug }
    private var priorityShown: Bool { showsPriority && task.priority != .noPriority }
    private var hasTop: Bool { showsID || showsKindIcon || priorityShown || isBlocked }

    private var hasFacts: Bool {
        (showsLabels && !labels.isEmpty) || (showsModule && module != nil) || (showsDueDate && task.dueDate != nil)
            || (showsStart && task.startDate != nil) || (showsMaker && !task.createdBy.isEmpty)
    }

    var body: some View {
        #if TEST_TOOLS
        let _ = { if DragProfile.active { DragProfile.taskBodies += 1 } }()
        #endif
        VStack(alignment: .leading, spacing: density == .compact ? 4 : 6) {
            if hasTop { top }
            if isRenaming, let onRename {
                TitleField(title: task.title, font: .system(size: 13.5, weight: .medium), commit: onRename)
            } else {
                Text(task.title)
                    .font(.system(size: 13.5, weight: .medium))
                    .lineSpacing(2)
                    .foregroundStyle(isDone ? Tone.text2 : Tone.text)
                    .lineLimit(3)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .contentShape(Rectangle())
                    .onTapGesture { onTitleClick?() }
                    .allowsHitTesting(onTitleClick != nil)
            }
            if hasFacts { facts }
            if task.agentSession.holds { agent }
        }
        .padding(.horizontal, 12)
        .padding(.vertical, density == .compact ? 7 : 10)
        .modifier(CardContentCompositing(isEditing: isRenaming || style != .glass || !compositesGlassContent))
        .modifier(CardSurface(style: style, isSelected: isSelected, isFocused: isFocused, isHovered: isHovered))
        .modifier(CardContentCompositing(isEditing: isRenaming || style == .glass || task.agentSession.holds))
        .contentShape(RoundedRectangle(cornerRadius: Board.cardCorner, style: .continuous))
        .onHover { isHovered = $0 }
    }

    private var top: some View {
        HStack(spacing: 6) {
            if showsID {
                Text(identifier).font(Typo.small.monospacedDigit()).foregroundStyle(Tone.text3)
            }
            if isBlocked {
                Text("Blocked")
                    .font(Typo.small.weight(.medium))
                    .foregroundStyle(Tone.late)
                    .help("Waits for an unfinished task")
            }
            Spacer(minLength: 4)
            if showsKindIcon { KindIcon(kind: task.kind, size: 14) }
            if priorityShown { PriorityIcon(priority: task.priority) }
        }
        .frame(height: 16)
    }

    private var facts: some View {
        HStack(spacing: 8) {
            if showsLabels, let first = labels.first {
                HStack(spacing: 5) {
                    Circle().fill(Palette.color(first.color)).frame(width: 7, height: 7)
                    Text(first.name).lineLimit(1)
                    if labels.count > 1 { Text("+\(labels.count - 1)").foregroundStyle(Tone.text3) }
                }
                .help(labels.map(\.name).joined(separator: ", "))
            }
            if showsModule, let module {
                Text(module.name).lineLimit(1).help("Module: \(module.name)")
            }
            if showsMaker, !task.createdBy.isEmpty {
                Text("by \(task.createdBy)").lineLimit(1).foregroundStyle(Tone.text3)
            }
            Spacer(minLength: 4)
            if showsStart, let start = task.startDate {
                Text("from \(Day.label(for: start))").foregroundStyle(Tone.text3).fixedSize()
            }
            if showsDueDate, let due = task.dueDate {
                let tone = DueTone(task)
                Text(Day.label(for: due))
                    .fontWeight(tone.isLoud ? .semibold : .regular)
                    .foregroundStyle(tone.color)
                    .fixedSize()
            }
        }
        .font(Typo.small)
        .foregroundStyle(Tone.text2)
    }

    private var agent: some View {
        let isStuck = task.agentSession == .blocked
        return VStack(alignment: .leading, spacing: 8) {
            Rectangle().fill(Tone.line).frame(height: 1).padding(.horizontal, -12)
            HStack(spacing: 6) {
                LiveDot(isStuck: isStuck)
                Text(isStuck ? "\(task.agent) needs you" : "\(task.agent) is working")
                    .lineLimit(1)
                    .foregroundStyle(isStuck ? AnyShapeStyle(Tone.inProgress) : AnyShapeStyle(.tint))
            }
            .font(Typo.small.weight(.medium))
        }
        .padding(.top, 2)
    }
}

/// Flatten the solid card, or only the contents of a glass card, while its row moves.
/// Native glass and editors stay outside drawingGroup, which cannot render AppKit-backed views.
private struct CardContentCompositing: ViewModifier {
    let isEditing: Bool
    private var enabled: Bool {
        #if TEST_TOOLS
        CardRasterExperiment.enabled
        #else
        true
        #endif
    }
    func body(content: Content) -> some View {
        if enabled && !isEditing { content.drawingGroup() }
        else { content }
    }
}

/// Context menu for a task, shared by the board and the backlog.
struct TaskMenu: View {
    let model: AppModel
    let task: TaskItem

    var body: some View {
        let lanes = model.lanes(forProject: task.projectId)
        let labels = model.labels(forProject: task.projectId)
        Button("Rename") {
            model.selectedTaskID = task.id
            model.renamingTaskID = task.id
        }
        PinMenuItem(model: model, kind: .task, itemID: task.id, projectID: task.projectId)
        Divider()
        Picker("Status", selection: Binding(
            get: { task.laneId },
            set: { laneID in
                if let lane = lanes.first(where: { $0.id == laneID }) { model.move(task, to: lane, at: 0) }
            }
        )) {
            ForEach(lanes, id: \.id) { lane in
                Label(lane.name, systemImage: lane.status.symbol).tag(lane.id)
            }
        }
        Picker("Priority", selection: Binding(get: { task.priority }, set: { model.setPriority($0, of: task) })) {
            ForEach(Priority.all, id: \.self) { Text($0.title).tag($0) }
        }
        Picker("Type", selection: Binding(get: { task.kind }, set: { kind in
            var edited = task
            edited.kind = kind
            model.save(edited, from: task)
        })) {
            ForEach(TaskKind.all, id: \.self) { Label($0.title, systemImage: $0.symbol).tag($0) }
        }
        if !labels.isEmpty {
            Menu("Labels") {
                ForEach(labels, id: \.id) { label in
                    Toggle(label.name, isOn: Binding(
                        get: { task.labelIds.contains(label.id) },
                        set: { _ in model.toggle(label, on: task) }
                    ))
                }
            }
        }
        Divider()
        Button("Copy ID") {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString(model.identifier(of: task), forType: .string)
        }
        Button("Add Link…") {
            model.taskAddingLink = task
        }
        Divider()
        if task.agentSession.holds {
            Button("Release from \(task.agent)") { model.releaseTask(task) }
        }
        Button("Archive") { model.archiveTask(task) }
        Button("Delete Task…", role: .destructive) { model.requestDelete(task) }
    }
}

/// A wrapping field that adds tasks to `lane` on Return and closes on Escape or when emptied and left.
struct NewTaskField: View {
    let model: AppModel
    let lane: Lane
    var cardStyle = true
    @ViewState private var title = ""

    var body: some View {
        PlainTextField(
            placeholder: "Task title", text: $title,
            font: .systemFont(ofSize: 13, weight: .medium),
            wraps: true, focusesOnAppear: true,
            onSubmit: {
                if model.addTask(titled: title, in: lane) { title = "" }
            },
            onCancel: close,
            onEndEditing: { if title.isEmpty { close() } }
        )
            .padding(cardStyle ? 12 : 0)
            .background {
                if cardStyle {
                    RoundedRectangle(cornerRadius: Board.cardCorner, style: .continuous)
                        .fill(Tone.raised)
                }
            }
            .overlay {
                if cardStyle {
                    RoundedRectangle(cornerRadius: Board.cardCorner, style: .continuous)
                        .strokeBorder(.tint, lineWidth: 1.5)
                }
            }
    }

    private func close() {
        title = ""
        if model.addingTaskInLaneID == lane.id { model.addingTaskInLaneID = nil }
    }
}

/// A board card's background: solid with a hairline, or Liquid Glass (Settings > Board > Cards).
private struct CardSurface: ViewModifier {
    let style: SurfaceStyle
    let isSelected: Bool
    var isFocused = false
    let isHovered: Bool

    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: Board.cardCorner, style: .continuous)
        switch style {
        case .solid:
            content
                .background(
                    shape
                        .fill(Tone.raised)
                )
                .overlay(
                    shape.strokeBorder(
                        isSelected || isFocused ? AnyShapeStyle(.tint) : AnyShapeStyle(isHovered ? Tone.strongLine : Tone.line),
                        lineWidth: isSelected || isFocused ? 2 : 1
                    )
                )
        case .glass:
            content
                .liquidGlass(in: shape, interactive: true, style: .glass)
                .overlay {
                    if isSelected || isFocused { shape.strokeBorder(.tint, lineWidth: 2) }
                }
        }
    }
}

/// A task title edited in place. Return saves, Escape cancels, clicking elsewhere saves.
struct TitleField: View {
    let title: String
    let font: Font
    let commit: (String?) -> Void
    @ViewState private var text = ""
    @ViewState private var isDone = false
    @FocusState private var isFocused: Bool

    var body: some View {
        TextField("Title", text: $text, axis: .vertical)
            .textFieldStyle(.plain)
            .font(font)
            .lineLimit(1...4)
            .focused($isFocused)
            .onSubmit { finish(text) }
            .onExitCommand { finish(nil) }
            .onChange(of: isFocused) { if !isFocused { finish(text) } }
            .task {
                text = title
                try? await Task.sleep(for: .milliseconds(40))
                isFocused = true
            }
    }

    private func finish(_ value: String?) {
        guard !isDone else { return }
        isDone = true
        commit(value)
    }
}
