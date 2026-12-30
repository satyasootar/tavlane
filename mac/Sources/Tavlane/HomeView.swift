import TavlaneCore
import SwiftUI

/// Home: what to do now, across projects. What an agent finished and holds, today, what is next, what changed
/// since yesterday, and a card per project. The core counts it in one call (`HomeData`).
struct HomeView: View {
    let model: AppModel

    var body: some View {
        if model.projects.isEmpty {
            HomeStart(model: model)
        } else {
            // The times on it are words, and so is the day: it is drawn again each minute.
            TimelineView(.everyMinute) { _ in HomePage(model: model) }
        }
    }
}

private struct HomeStart: View {
    let model: AppModel

    var body: some View {
        VStack(spacing: 6) {
            Image(systemName: "square.stack.3d.up").font(.system(size: 24)).foregroundStyle(Tone.text3).padding(.bottom, 6)
            Text("Start with one project").font(Typo.strong)
            Text("A project has its tasks, its designs, and a brief every AI reads first.").foregroundStyle(Tone.text2)
            HStack(spacing: 8) {
                Button("New project") { model.beginNewProject() }.control(.primary)
                Button("Import a file…") { DataTransfer.importFile(into: model) }.control()
            }
            .padding(.top, 10)
        }
        .font(Typo.text)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

private struct HomePage: View {
    let model: AppModel
    @ViewState private var width: CGFloat = 1100
    @ViewState private var showsAll = false
    private static let shown = 8

    private var greeting: String {
        switch Calendar.current.component(.hour, from: Day.now()) {
        case 5..<12: "Good morning"
        case 12..<18: "Good afternoon"
        default: "Good evening"
        }
    }

    var body: some View {
        let home = model.home
        let isNarrow = width < 860
        ScrollView {
            VStack(alignment: .leading, spacing: 32) {
                HStack(spacing: 12) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(greeting).title()
                        Text(HomeText.sentence(home.today.map(\.reason))).foregroundStyle(Tone.text2)
                    }
                    Spacer()
                    Button("New project", systemImage: "plus") { model.beginNewProject() }.control(.quiet)
                }
                if !home.waiting.isEmpty || !home.working.isEmpty { working(home) }
                let lists = isNarrow ? AnyLayout(VStackLayout(alignment: .leading, spacing: 32)) : AnyLayout(HStackLayout(alignment: .top, spacing: 48))
                lists {
                    todo(home).frame(maxWidth: .infinity, alignment: .topLeading)
                    changed(home).frame(maxWidth: .infinity, alignment: .topLeading)
                }
                projects(home)
            }
            .font(Typo.text)
            .foregroundStyle(Tone.text)
            .frame(maxWidth: 1024)
            .padding(.horizontal, isNarrow ? 24 : 48)
            .padding(.top, 40)
            .padding(.bottom, 48)
            .frame(maxWidth: .infinity)
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
    }

    // MARK: Agents

    /// What agents finished, which waits for the user, then what they hold: a row each.
    private func working(_ home: HomeData) -> some View {
        VStack(spacing: 0) {
            ForEach(home.waiting, id: \.task.id) { item in
                agent(item.task, HomeText.waiting(item.actor, item.at), HomeText.toTest(item.task.howToTest), "Review", isFirst: item.task.id == home.waiting.first?.task.id) {
                    StatusIcon(status: .doing, isLater: true)
                }
            }
            ForEach(home.working, id: \.task.id) { item in
                let steps = HomeText.steps(item.task.notes)
                agent(
                    item.task, HomeText.working(item), steps.total == 0 ? "" : "\(steps.done) of \(steps.total) steps", "Open task",
                    isFirst: home.waiting.isEmpty && item.task.id == home.working.first?.task.id, part: steps.total == 0 ? nil : Double(steps.done) / Double(steps.total)
                ) { LiveDot(isStuck: item.task.agentSession == .blocked) }
            }
        }
        .surface(Tone.raised, edge: Tone.line, corner: 8)
    }

    private func agent(
        _ task: TaskItem, _ says: String, _ steps: String, _ button: String, isFirst: Bool, part: Double? = nil, @ViewBuilder mark: () -> some View
    ) -> some View {
        HStack(spacing: 14) {
            mark().frame(width: 16)
            VStack(alignment: .leading, spacing: 2) {
                Text(says).font(Typo.small).foregroundStyle(Tone.text2)
                Text(task.title).font(Typo.strong).lineLimit(1)
            }
            Spacer(minLength: 8)
            if width >= 640, !steps.isEmpty { Text(steps).font(Typo.small).foregroundStyle(Tone.text2) }
            if width >= 640, let part { ProgressLine(fraction: part, tint: AnyShapeStyle(.tint)).frame(width: 120) }
            Button(button) { model.openFull(task) }.control()
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 14)
        .overlay(alignment: .top) { if !isFirst { Rectangle().fill(Tone.line).frame(height: 1) } }
        .contentShape(Rectangle())
        .onTapGesture { model.openFull(task) }
        .contextMenu { TaskMenu(model: model, task: task) }
    }

    // MARK: The lists

    private func todo(_ home: HomeData) -> some View {
        let cut = home.today.count > Self.shown + 1
        return VStack(alignment: .leading, spacing: 0) {
            SectionHead(title: "Today", count: home.today.count)
            ForEach(cut && !showsAll ? Array(home.today.prefix(Self.shown)) : home.today, id: \.task.id) { item in
                TaskLine(model: model, task: item.task, says: item.reason == .review ? "Waiting for you" : nil) { model.openFull(item.task) }
            }
            if home.today.isEmpty { note("Nothing is due today.") }
            if cut { Button(showsAll ? "Show fewer" : "Show all \(home.today.count)") { showsAll.toggle() }.control(.quiet) }
            if !home.upNext.isEmpty {
                SectionHead(title: "Up next", count: home.upNext.count).padding(.top, 24)
                ForEach(home.upNext, id: \.id) { task in TaskLine(model: model, task: task) { model.openFull(task) } }
            }
        }
    }

    private func changed(_ home: HomeData) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            SectionHead(title: "Since yesterday", count: home.recent.count)
            ForEach(home.recent, id: \.id) { item in
                HomeLine {
                    model.open(item)
                } content: {
                    Group {
                        switch item.kind {
                        case .task: StatusIcon(status: item.task?.status ?? .done)
                        case .diagram: Image(systemName: "point.3.connected.trianglepath.dotted")
                        case .prototype: Image(systemName: "macwindow")
                        }
                    }
                    .frame(width: 28)
                    Text(item.key).font(Typo.small.monospacedDigit()).foregroundStyle(Tone.text3).frame(minWidth: 58, alignment: .leading)
                    // Its ring says that a task is finished; anything else says what happened.
                    Text(item.task?.status == .done ? item.title : "\(item.title) \(item.change)").lineLimit(1)
                    Spacer(minLength: 8)
                    Text(HomeText.when(item.at)).font(Typo.small).foregroundStyle(Tone.text3)
                }
                .help(item.actor.isEmpty ? item.title : "\(item.title), by \(item.actor)")
            }
            if home.recent.isEmpty { note("Nothing has changed.") }
        }
    }

    private func note(_ text: String) -> some View {
        Text(text).foregroundStyle(Tone.text3).padding(.vertical, 6)
    }

    // MARK: Projects

    private func projects(_ home: HomeData) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            SectionHead(title: "Projects", count: model.projects.count)
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 300), spacing: 12)], spacing: 12) {
                ForEach(model.projects, id: \.id) { project in
                    ProjectCard(model: model, project: project, numbers: home.projects.first { $0.projectId == project.id })
                }
            }
        }
    }
}

private struct ProjectCard: View {
    let model: AppModel
    let project: Project
    let numbers: HomeData.ProjectNumbers?
    @ViewState private var isHovered = false

    var body: some View {
        let (open, done) = (numbers?.open ?? 0, numbers?.done ?? 0)
        let late = numbers?.late ?? 0
        Button {
            model.destination = .project(project.id)
            model.projectTab = .overview
        } label: {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 8) {
                    ProjectTile(icon: project.icon, size: 20)
                    Text(project.name).font(Typo.textStrong).lineLimit(1)
                    Spacer()
                    Text(project.key).font(Typo.small).foregroundStyle(Tone.text3)
                }
                HStack {
                    Text(HomeText.fact(open: open, done: done, late: late, nextDue: numbers?.nextDue)).foregroundStyle(late > 0 ? Tone.late : Tone.text2)
                    Spacer()
                    if open + done > 0 { Text("\(done) of \(open + done) done").foregroundStyle(Tone.text2) }
                }
                .font(Typo.small)
                ProgressLine(fraction: open + done == 0 ? 0 : Double(done) / Double(open + done))
            }
            .padding(16)
            .surface(Tone.raised, edge: isHovered ? Tone.strongLine : Tone.line, corner: 8)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .offset(y: isHovered && Motion.isOn ? -2 : 0)
        .animation(Motion.quick, value: isHovered)
        .onHover { isHovered = $0 }
        .contextMenu { ProjectMenu(model: model, project: project) }
    }
}

// MARK: What Home and the Overview share

/// `Next 3`: 14 pt semibold and the count.
struct SectionHead: View {
    let title: String
    var count = 0

    var body: some View {
        HStack(spacing: 8) {
            Text(title).font(Typo.strong)
            if count > 0 { Text("\(count)").font(Typo.small).foregroundStyle(Tone.text3) }
        }
        .frame(height: 32)
    }
}

/// A line 4 pt high that grows once, as it first shows.
struct ProgressLine: View {
    let fraction: Double
    var tint = AnyShapeStyle(Tone.text2)
    @ViewState private var isGrown = false

    var body: some View {
        GeometryReader { space in
            Capsule().fill(tint)
                .frame(width: max(space.size.width * min(max(fraction, 0), 1), fraction > 0 ? 4 : 0))
                .scaleEffect(x: isGrown ? 1 : 0, anchor: .leading)
        }
        .background(Capsule().fill(Tone.selected))
        .frame(height: 4)
        .onAppear { withAnimation(Motion.curve(0.24)) { isGrown = true } }
        .accessibilityElement()
        .accessibilityValue("\(Int((fraction * 100).rounded())) percent")
    }
}

/// A row 36 pt high that opens something.
struct HomeLine<Content: View>: View {
    var isSelected = false
    var height: CGFloat = 36
    let open: () -> Void
    @ViewBuilder let content: () -> Content
    @ViewState private var isHovered = false

    var body: some View {
        HStack(spacing: 6, content: content)
            .padding(.trailing, 8)
            .frame(height: height)
            .background(isSelected ? Tone.selected : isHovered ? Tone.hover : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
            .contentShape(Rectangle())
            .onHover { isHovered = $0 }
            .onTapGesture(perform: open)
            .focusable(interactions: .activate)
            .onKeyPress(keys: [.return]) { press in
                guard press.modifiers.isEmpty else { return .ignored }
                open()
                return .handled
            }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isButton)
            .accessibilityAction { open() }
    }
}

/// A task of any project on one line: the ring, which finishes it, the id, the title, the priority, and the date
/// in words.
struct TaskLine: View {
    let model: AppModel
    let task: TaskItem
    /// In place of the date.
    var says: String?
    var isSelected = false
    /// On a card: 32 pt, without the priority, and with a date only where there is one.
    var isCompact = false
    let open: () -> Void

    var body: some View {
        let isFinishing = model.finishingTaskID == task.id
        HomeLine(isSelected: isSelected, height: isCompact ? 32 : 36, open: open) {
            Button { model.finishWithTick(task) } label: {
                Group {
                    if !isFinishing, let lane = model.lanes(forProject: task.projectId).first(where: { $0.id == task.laneId }) {
                        LaneIcon(model: model, lane: lane)
                    } else {
                        StatusIcon(status: isFinishing ? .done : task.status)
                    }
                }
                .frame(width: 28, height: 28)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("Finish")
            .accessibilityLabel("Finish \(task.title)")
            Text(model.identifier(of: task)).font(Typo.small.monospacedDigit()).foregroundStyle(Tone.text3).frame(minWidth: 58, alignment: .leading)
            Text(task.title).lineLimit(1)
            Spacer(minLength: 8)
            if task.priority != .noPriority, !isCompact { PriorityIcon(priority: task.priority) }
            if !isCompact || task.dueDate != nil { Text(says ?? HomeText.due(task.dueDate)).font(Typo.small).foregroundStyle(ink) }
        }
        .opacity(isFinishing ? 0.4 : 1)
        .animation(Motion.curve(0.24), value: isFinishing)
        .contextMenu { TaskMenu(model: model, task: task) }
    }

    private var ink: Color {
        guard says == nil, let due = task.dueDate else { return Tone.text3 }
        return Day.isOverdue(due) ? Tone.late : due == Day.today ? Tone.today : Tone.text2
    }
}

extension AppModel {
    /// The ring is a tick for a moment, then the task is in Done.
    func finishWithTick(_ task: TaskItem) {
        guard task.status != .done, finishingTaskID == nil else { return }
        finishingTaskID = task.id
        Task {
            try? await Task.sleep(for: .milliseconds(Motion.moves ? 400 : 0))
            finishingTaskID = nil
            if let now = findTask(byID: task.id) { finish(now) }
        }
    }

    /// Opens what changed: a task's page, a design page, or a prototype over one.
    func open(_ item: HomeData.Recent) {
        if let task = item.task { return openFull(task) }
        openDesign(item.key, project: item.projectId)
    }

    /// A design page (`WEB-C1`) or a prototype (`WEB-P3`).
    func openDesign(_ id: String, project: String) {
        if destination != .project(project) { destination = .project(project) }
        projectTab = .design
        guard let open = selectedProject else { return }
        if id.contains("-C") { canvases.openID = id }
        canvases.enter(open)
        if id.contains("-P") { canvases.openPrototype(id) }
    }
}
