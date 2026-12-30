import TavlaneCore
import SwiftUI

/// The title, description, and how to test of the open task as they are typed. They save after two seconds
/// of rest, on leaving a field, and when another task or none shows; somebody else's text comes in where
/// nothing was typed.
@Observable final class TaskText {
    var title = "" { didSet { if title != oldValue { typed() } } }
    var notes = "" { didSet { if notes != oldValue { typed() } } }
    var howToTest = "" { didSet { if howToTest != oldValue { typed() } } }
    /// Shown as Saving only once it has waited 400 ms.
    private(set) var isSaving = false
    @ObservationIgnored private var base: TaskItem?
    @ObservationIgnored private weak var model: AppModel?
    @ObservationIgnored private var pause: Task<Void, Never>?
    @ObservationIgnored private var isLoading = false

    /// The store trims titles, so a trailing space being typed isn't a change.
    private var edited: TaskItem? {
        guard var edited = base else { return nil }
        let title = title.trimmingCharacters(in: .whitespacesAndNewlines)
        if !title.isEmpty { edited.title = title }
        edited.notes = notes
        edited.howToTest = howToTest
        return edited
    }

    func load(_ task: TaskItem, in model: AppModel) {
        let old = base
        if let old, old.id != task.id { save() }
        isLoading = true
        defer { isLoading = false }
        self.model = model
        let isSame = old?.id == task.id
        if !isSame || title == old?.title { title = task.title }
        if !isSame || notes == old?.notes { notes = task.notes }
        if !isSame || howToTest == old?.howToTest { howToTest = task.howToTest }
        base = task
    }

    private func typed() {
        guard !isLoading else { return }
        pause?.cancel()
        pause = Task { [weak self] in
            try? await Task.sleep(for: .milliseconds(400))
            guard !Task.isCancelled else { return }
            self?.isSaving = true
            try? await Task.sleep(for: .milliseconds(1600))
            guard !Task.isCancelled else { return }
            self?.save()
        }
    }

    func save() {
        pause?.cancel()
        isSaving = false
        guard let base, let edited, edited != base else { return }
        // `base` first: the save shows the task again, which loads these texts.
        self.base = edited
        guard let model, !model.saveTexts(edited, from: base, again: { [weak self] in self?.save() }) else { return }
        // Not saved: what was typed stays, and is tried again.
        self.base = base
    }

    func putTitleBack() {
        isLoading = true
        title = base?.title ?? title
        isLoading = false
    }
}

extension TaskProperty {
    var name: String {
        switch self {
        case .status: "Status"
        case .priority: "Priority"
        case .due: "Due"
        case .start: "Start"
        case .module: "Module"
        case .label: "Labels"
        case .kind: "Type"
        }
    }
}

/// The open task's facts, each a button that opens its list: a wrapping row, or lines with their names.
struct TaskFacts: View {
    let model: AppModel
    let task: TaskItem
    /// The page's lines show every fact; the row only those that are set, with Add for the rest.
    var asLines = false
    var addsHowToTest: (() -> Void)?

    private static let all: [TaskProperty] = [.status, .priority, .due, .start, .module, .label, .kind]

    var body: some View {
        if asLines {
            VStack(spacing: 0) {
                ForEach(Self.all, id: \.self) { property in
                    HStack(spacing: 0) {
                        Text(property.name).foregroundStyle(Tone.text2).frame(width: 92, alignment: .leading)
                        button(property).control(.quiet)
                        Spacer(minLength: 0)
                    }
                    .font(Typo.text)
                    .frame(minHeight: 34)
                }
            }
        } else {
            FlowLayout(spacing: 6) {
                ForEach(Self.all.filter(isSet), id: \.self) { button($0).control() }
                PickButton { add.show(under: $0) } label: { Label("Add", systemImage: "plus") }.control(.quiet)
            }
        }
    }

    private func isSet(_ property: TaskProperty) -> Bool {
        switch property {
        case .status: true
        case .priority: task.priority != .noPriority
        case .due: task.dueDate != nil
        case .start: task.startDate != nil
        case .module: model.module(of: task) != nil
        case .label: !task.labelIds.isEmpty
        case .kind: task.kind != .task
        }
    }

    /// What isn't set yet, each with its own list beside it.
    private var add: NSMenu {
        let menu = NSMenu()
        for property in Self.all where !isSet(property) {
            let item = NSMenuItem(title: property.name, action: nil, keyEquivalent: "")
            item.submenu = model.pickMenu(property, projectID: task.projectId, now: PickedNow([task], property)) { value in
                model.put(value, on: [task.id], start: property == .start)
            }
            menu.addItem(item)
        }
        menu.addItem(.separator())
        if let addsHowToTest, task.howToTest.isEmpty { menu.addItem(PickItem("How to test", run: addsHowToTest)) }
        menu.addItem(PickItem("Link…") { model.taskAddingLink = task })
        return menu
    }

    private func button(_ property: TaskProperty) -> some View {
        PickButton { model.pick(property, for: [task.id], under: $0) } label: {
            HStack(spacing: 6) {
                switch property {
                case .status:
                    StatusIcon(status: task.status, isLater: model.isLater(task), size: 14)
                    Text(model.lanes(forProject: task.projectId).first { $0.id == task.laneId }?.name ?? "")
                case .priority:
                    if task.priority != .noPriority { PriorityIcon(priority: task.priority) }
                    value(task.priority == .noPriority ? nil : task.priority.title, none: "No priority")
                case .due:
                    let tone = DueTone(task)
                    value(task.dueDate.map(Day.label(for:)), none: "No date")
                        .foregroundStyle(tone.isLoud ? tone.color : task.dueDate == nil ? Tone.text3 : Tone.text)
                case .start:
                    value(task.startDate.map { asLines ? Day.label(for: $0) : "Starts \(Day.label(for: $0))" }, none: "No date")
                case .module:
                    value(model.module(of: task)?.name, none: "No module")
                case .label:
                    let labels = model.labels(of: task)
                    ForEach(labels.prefix(3), id: \.id) { Circle().fill(Palette.color($0.color)).frame(width: 7, height: 7) }
                    value(labels.isEmpty ? nil : labels.map(\.name).joined(separator: ", "), none: "No labels")
                case .kind:
                    KindIcon(kind: task.kind, size: 14)
                    Text(task.kind.title)
                }
            }
            .lineLimit(1)
        }
        .accessibilityLabel(property.name)
    }

    private func value(_ text: String?, none: String) -> some View {
        Text(text ?? none).foregroundStyle(text == nil ? Tone.text3 : Tone.text)
    }
}

/// The agent that holds the task, with the one thing the user can do about it.
struct AgentStrip: View {
    let model: AppModel
    let task: TaskItem

    var body: some View {
        if task.agentSession.holds {
            let isStuck = task.agentSession == .blocked
            HStack(spacing: 8) {
                LiveDot(isStuck: isStuck)
                Text(isStuck ? "\(task.agent) needs you" : "\(task.agent) is working on this").font(Typo.textMedium)
                Spacer(minLength: 8)
                Button("Take back") { model.releaseTask(task) }.control(.quiet)
            }
            .padding(.leading, 12)
            .padding(.trailing, 4)
            .frame(minHeight: 40)
            .background(.tint.opacity(0.10), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
        }
    }
}

/// The linked commit, on a draft of its own until it is resolved.
struct TaskCommit: View {
    let model: AppModel
    let task: TaskItem
    @ViewState private var id: String?
    @ViewState private var date: String?

    var body: some View {
        TaskCommitFields(
            model: model, projectID: task.projectId, commitID: $id, commitDate: $date, completedAt: task.completedAt
        ) {
            guard id != task.commitId else { return }
            var edited = task
            (edited.commitId, edited.commitDate) = (id, date)
            model.save(edited, from: task)
        }
        .onChange(of: [task.id, task.commitId, task.commitDate], initial: true) { (id, date) = (task.commitId, task.commitDate) }
    }
}

/// What a task is linked to, as rows (the panel) or cards (the page).
struct TaskLinked: View {
    let model: AppModel
    let task: TaskItem
    let links: [ItemLink]
    var asCards = false

    var body: some View {
        let columns = Array(repeating: GridItem(.flexible(), spacing: 8), count: asCards ? 2 : 1)
        LazyVGrid(columns: columns, spacing: asCards ? 8 : 0) {
            ForEach(links, id: \.id) { LinkedRow(model: model, task: task, link: $0, isCard: asCards) }
        }
    }
}

private struct LinkedRow: View {
    let model: AppModel
    let task: TaskItem
    let link: ItemLink
    let isCard: Bool
    @ViewState private var isHovered = false

    private var isOutgoing: Bool { link.sourceItem == task.id }

    private var other: TaskItem? {
        link.kind == .evidence ? nil : (isOutgoing ? link.targetItem : link.sourceItem).flatMap(model.findTask(byID:))
    }

    private var webURL: URL? {
        guard link.kind == .evidence, let url = URL(string: link.targetRef ?? ""),
              ["http", "https"].contains(url.scheme?.lowercased()) else { return nil }
        return url
    }

    var body: some View {
        let other = other
        let waits = link.kind == .blocks && !isOutgoing
        let state = switch link.kind {
        case .evidence: "Link"
        case .relates: "Relates to"
        case .blocks: waits ? "Blocked by" : "Blocks"
        }
        HStack(spacing: 8) {
            Button {
                if let other { model.showsTaskPage ? model.openFull(other) : model.open(other) } else if let webURL { NSWorkspace.shared.open(webURL) }
            } label: {
                HStack(spacing: 10) {
                    if let other { StatusIcon(status: other.status, isLater: model.isLater(other), size: 16) } else {
                        Image(systemName: webURL == nil ? "doc" : "globe").foregroundStyle(Tone.text2).frame(width: 16)
                    }
                    let name = Text(other.map { "\(model.identifier(of: $0)) \($0.title)" } ?? link.targetRef ?? "").lineLimit(1)
                    let says = Text(state).font(Typo.small)
                        .foregroundStyle(waits && other?.status != .done ? Tone.late : Tone.text3)
                    if isCard {
                        VStack(alignment: .leading, spacing: 2) { name; says }
                        Spacer(minLength: 0)
                    } else {
                        name
                        Spacer(minLength: 8)
                        says.fixedSize()
                    }
                }
                .font(Typo.text)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .disabled(other == nil && webURL == nil)
            if isHovered {
                Button { model.deleteItemLink(id: link.id) } label: { Image(systemName: "xmark") }
                    .iconControl("Remove link")
                    .controlSize(.small)
            }
        }
        .padding(.horizontal, isCard ? 12 : 0)
        .frame(height: isCard ? 56 : 32)
        .background { if isCard { RoundedRectangle(cornerRadius: 8, style: .continuous).fill(Tone.raised).strokeBorder(Tone.line) } }
        .contentShape(Rectangle())
        .onHover { isHovered = $0 }
        .contextMenu { Button("Remove link") { model.deleteItemLink(id: link.id) } }
    }
}
