import TavlaneCore
import SwiftUI
import UniformTypeIdentifiers

/// The New task window: a title that is read for facts, a description, the facts as buttons, and Add task.
/// It lies over the window as Search does. What is written is kept as it is typed (`AppModel.keptDraft`), so
/// closing it any way loses nothing.
struct NewTaskSheet: View {
    let model: AppModel
    @ViewState private var draft: TaskDraft
    @ViewState private var addsAnother = false
    @ViewState private var missesTitle = false
    @ViewState private var added = ""
    @ViewState private var pasted: [String] = []
    @ViewState private var showsHowToTest = false
    @ViewState private var showsCommit = false
    @ViewState private var notesFocus = 0
    @ViewState private var titleFocus = 0

    init(model: AppModel, draft: TaskDraft) {
        self.model = model
        _draft = State(initialValue: draft)
    }

    var body: some View {
        GeometryReader { window in
            let top: CGFloat = window.size.height < 700 ? 48 : 132
            ZStack(alignment: .top) {
                Tone.scrim.ignoresSafeArea().onTapGesture(perform: close)
                // In a low window the description scrolls and the foot stays in view.
                panel(notesHeight: min(max(window.size.height - top - 320, 104), 280))
                    .overlaySurface(corner: 10)
                    .padding(.top, top)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        }
        .onExitCommand(perform: close)
        .accessibilityAddTraits(.isModal)
    }

    private func panel(notesHeight: CGFloat) -> some View {
        let read = model.readTitle(draft)
        let shown = model.withTitleRead(draft)
        return VStack(alignment: .leading, spacing: 0) {
            head
            VStack(alignment: .leading, spacing: 12) {
                PlainTextField(
                    placeholder: "Task title", text: $draft.title, font: .systemFont(ofSize: 20, weight: .semibold), wraps: true,
                    focusesOnAppear: true, onSubmit: { notesFocus += 1 }, marks: read.words.map { NSRange($0, in: draft.title) }, focus: titleFocus)
                if missesTitle { Text("Give the task a title first.").font(Typo.small).foregroundStyle(Tone.late) }
                MarkdownEditor(
                    text: $draft.notes, placeholder: "What should be true when this is done?", minHeight: 104, maxHeight: notesHeight,
                    showsSelectionBar: true, focus: notesFocus)
                if showsHowToTest || !draft.howToTest.isEmpty {
                    Text("How to test").font(Typo.textStrong)
                    MarkdownEditor(text: $draft.howToTest, placeholder: "- [ ] One step to try", minHeight: 40, maxHeight: 160, showsSelectionBar: true)
                }
                facts(shown)
                if showsCommit || draft.commitID != nil {
                    TaskCommitFields(model: model, projectID: draft.projectID, commitID: $draft.commitID, commitDate: $draft.commitDate)
                        .padding(.horizontal, -12)
                }
                if !read.words.isEmpty {
                    HStack(spacing: 8) {
                        Text(read.says(byHand: draft.byHand)).foregroundStyle(Tone.text2)
                        Button("Keep as text") { draft.keepsTitle = true }.buttonStyle(.plain).foregroundStyle(.tint)
                    }
                    .font(Typo.small)
                }
                if pasted.count > 1 {
                    Button("Add \(pasted.count) tasks, one a line", action: addEach).control()
                }
            }
            .padding(20)
            foot
        }
        .frame(width: 640)
        .onChange(of: draft.title) { _, title in
            missesTitle = false
            guard title.contains(where: \.isNewline) else { return }
            pasted = TitleFacts.lines(title)
            draft.title = pasted.joined(separator: " ")
        }
        .onChange(of: draft, initial: true) {
            var kept = draft
            kept.keptAt = Day.now()
            model.keptDraft = draft.isWritten ? kept : nil
        }
        .onAppear { showsHowToTest = !draft.howToTest.isEmpty }
    }

    private func close() { model.taskDraft = nil }

    private var head: some View {
        HStack(spacing: 6) {
            Menu {
                ForEach(model.projects, id: \.id) { project in
                    Button(project.name) { model.move(&draft, toProject: project.id) }
                }
            } label: {
                HStack(spacing: 6) {
                    if let project = model.project(withID: draft.projectID) {
                        ProjectTile(icon: project.icon, size: 16)
                        Text(project.name)
                    }
                }
            }
            .menuControl(.quiet)
            .help("Another project")
            Image(systemName: "chevron.right").font(.system(size: 9, weight: .semibold)).foregroundStyle(Tone.text3)
            Text("New task").font(Typo.textMedium)
            Spacer()
            if let keptAt = draft.keptAt {
                Text("Draft from \(keptAt.formatted(date: .omitted, time: .shortened))").font(Typo.small).foregroundStyle(Tone.text3)
                Button("Clear") {
                    draft = TaskDraft(projectID: draft.projectID, laneID: draft.laneID)
                    titleFocus += 1
                }
                .control(.quiet)
            }
            Button(action: close) { Image(systemName: "xmark") }
                .iconControl("Close (Escape)")
                .keyboardShortcut(.cancelAction)
        }
        .padding(.horizontal, 12)
        .frame(height: 48)
        .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }

    private func facts(_ shown: TaskDraft) -> some View {
        let lane = model.lanes(forProject: shown.projectID).first { $0.id == shown.laneID }
        let labels = model.labels(forProject: shown.projectID).filter { shown.labelIDs.contains($0.id) }
        let module = model.modules(forProject: shown.projectID).first { $0.id == shown.moduleID }
        return FlowLayout(spacing: 6) {
            fact(.status, lane?.name, lane?.status.symbol ?? "circle")
            fact(.priority, shown.priority == .noPriority ? nil : shown.priority.title, "cellularbars")
            fact(.due, shown.dueDate.map(Day.label(for:)), "calendar")
            fact(.module, module?.name, "shippingbox")
            fact(.label, labels.isEmpty ? nil : labels.map(\.name).joined(separator: ", "), "tag")
            if draft.startDate != nil { fact(.start, shown.startDate.map { "Starts \(Day.label(for: $0))" }, "calendar.badge.clock") }
            if draft.kind != .task { fact(.kind, shown.kind.title, shown.kind.symbol) }
            ForEach(draft.files, id: \.self) { file in
                Button { draft.files.removeAll { $0 == file } } label: { Label(file.lastPathComponent, systemImage: "photo").lineLimit(1) }
                    .control()
                    .help("Take \(file.lastPathComponent) out")
            }
            PickButton { more.show(under: $0) } label: { Image(systemName: "ellipsis") }.iconControl("More")
        }
    }

    private func fact(_ property: TaskProperty, _ value: String?, _ symbol: String) -> some View {
        PickButton { pickMenu(property).show(under: $0) } label: {
            Label(value ?? property.name, systemImage: symbol)
                .foregroundStyle(value == nil ? Tone.text2 : Tone.text)
                .lineLimit(1)
        }
        .control()
        .accessibilityLabel(property.name)
        .accessibilityValue(value ?? "Not set")
    }

    private func pickMenu(_ property: TaskProperty) -> NSMenu {
        let shown = model.withTitleRead(draft)
        var now = PickedNow()
        now.laneID = shown.laneID
        now.priority = shown.priority
        now.kind = shown.kind
        now.moduleID = .some(shown.moduleID)
        now.labelIDs = shown.labelIDs
        now.day = property == .start ? shown.startDate : shown.dueDate
        return model.pickMenu(property, projectID: draft.projectID, now: now) { set($0, starts: property == .start) }
    }

    /// Chosen by hand, so words in the title don't change it any more.
    private func set(_ value: PickedValue, starts: Bool) {
        switch value {
        case .lane(let lane): draft.laneID = lane.id
        case .priority(let priority): (draft.priority, draft.byHand) = (priority, draft.byHand.union(.priority))
        case .kind(let kind): draft.kind = kind
        case .module(let module): (draft.moduleID, draft.byHand) = (module?.id, draft.byHand.union(.module))
        case .label(let label, let isOn):
            draft.labelIDs = model.withTitleRead(draft).labelIDs
            draft.byHand.insert(.labels)
            if isOn { draft.labelIDs.insert(label.id) } else { draft.labelIDs.remove(label.id) }
        case .day(let day):
            if starts { draft.startDate = day } else { (draft.dueDate, draft.byHand) = (day, draft.byHand.union(.due)) }
        }
    }

    private var more: NSMenu {
        let menu = NSMenu()
        for property in [TaskProperty.start, .kind] {
            let item = NSMenuItem(title: property.name, action: nil, keyEquivalent: "")
            item.submenu = pickMenu(property)
            menu.addItem(item)
        }
        menu.addItem(PickItem("How to test") { showsHowToTest = true })
        menu.addItem(PickItem("Attach a picture…") {
            let panel = NSOpenPanel()
            panel.allowedContentTypes = [.png, .jpeg, .webP, .gif]
            panel.allowsMultipleSelection = true
            if panel.runModal() == .OK { draft.files += panel.urls.filter { !draft.files.contains($0) } }
        })
        menu.addItem(PickItem("Commit") { showsCommit = true })
        return menu
    }

    private var foot: some View {
        HStack(spacing: 10) {
            Toggle("Add another", isOn: $addsAnother).toggleStyle(.switch).controlSize(.small)
            if !added.isEmpty { Text("\(added) added").font(Typo.small).foregroundStyle(Tone.done) }
            Spacer()
            Text("⌘↩").font(Typo.small).foregroundStyle(Tone.text3)
            Button("Add task", action: add)
                .control(draft.title.trimmingCharacters(in: .whitespaces).isEmpty ? .second : .primary)
                .keyboardShortcut(.return, modifiers: .command)
        }
        .padding(.horizontal, 20)
        .frame(height: 56)
        .overlay(alignment: .top) { Rectangle().fill(Tone.line).frame(height: 1) }
    }

    private func add() {
        guard !draft.title.trimmingCharacters(in: .whitespaces).isEmpty else {
            missesTitle = true
            titleFocus += 1
            return
        }
        guard let task = model.make(draft) else { return }
        model.reloadTasks()
        let name = model.identifier(of: task)
        model.happened("task-added", "Task added as \(name)", buttons: [ToastButton(title: "Open") { [model] in
            if let now = model.findTask(byID: task.id) { model.open(now) }
        }])
        finish(name)
    }

    private func addEach() {
        let made = model.createEach(draft, pasted)
        guard made == pasted.count else {
            // Those that were made are not offered again.
            pasted = model.newTasksGoOnTop ? Array(pasted.dropLast(made)) : Array(pasted.dropFirst(made))
            return
        }
        model.happened("task-added", "\(made) tasks added")
        finish("\(made) tasks")
    }

    /// Closes, or empties the texts and keeps the facts for the next one.
    private func finish(_ name: String) {
        guard addsAnother else {
            model.keptDraft = nil
            return close()
        }
        added = name
        pasted = []
        (draft.title, draft.notes, draft.howToTest, draft.commitID, draft.commitDate) = ("", "", "", nil, nil)
        (draft.keepsTitle, draft.keptAt, draft.files) = (false, nil, [])
        titleFocus += 1
    }
}
