import SwiftUI
import TavlaneCore

/// ⌘K: one field that finds anything and runs any command. `PaletteSearch` decides the rows and the chosen one; this
/// draws them, and asks the core off the main thread once typing has rested.
struct SearchPalette: View {
    @Bindable var model: AppModel
    @Environment(\.openSettings) private var openSettings
    @ViewState private var search: PaletteSearch
    /// Return was pressed before the core answered: the first row it brings opens.
    @ViewState private var opensNext = false
    @ViewState private var pointer = NSEvent.mouseLocation

    init(model: AppModel) {
        self.model = model
        _search = State(initialValue: PaletteSearch(model))
    }

    var body: some View {
        GeometryReader { space in
            ZStack(alignment: .top) {
                Tone.scrim.ignoresSafeArea().onTapGesture(perform: close)
                panel
                    .frame(width: min(640, space.size.width - 32))
                    .padding(.top, min(max(space.size.height * 0.14, 24), 112))
                    .padding(.bottom, 16)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        }
        .onAppear { search.open(model.searchQuery) }
        .onChange(of: model.searchQuery) {
            opensNext = false
            search.type(model.searchQuery)
        }
        .task(id: search.question) { await ask() }
        .onChange(of: search.chosen) { announce() }
        .onExitCommand(perform: close)
    }

    private var panel: some View {
        VStack(spacing: 0) {
            HStack(spacing: 11) {
                Image(systemName: "magnifyingglass").foregroundStyle(Tone.text2)
                PlainTextField(
                    placeholder: search.step?.title ?? "Search, or type a command", text: $model.searchQuery, font: .systemFont(ofSize: 15),
                    focusesOnAppear: true, onSubmit: openChosen, onMove: { search.move(by: $0) }, onCancel: close, onCommand: command)
                Button(action: close) { Image(systemName: "xmark") }.iconControl("Close")
            }
            .padding(.leading, 18)
            .padding(.trailing, 12)
            .frame(height: 52)
            .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
            if !search.rows.isEmpty { list }
            foot
        }
        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
        .overlaySurface()
        .background {
            // Before the menu's own ⌘Return, which finishes the selected task.
            Button("Hand Off", action: handOff).keyboardShortcut(.return, modifiers: .command).opacity(0).accessibilityHidden(true)
        }
    }

    private var list: some View {
        ScrollViewReader { proxy in
            ScrollView {
                VStack(alignment: .leading, spacing: 0) {
                    ForEach(Array(search.rows.enumerated()), id: \.element.id) { index, row in
                        if !row.group.isEmpty, index == 0 || search.rows[index - 1].group != row.group {
                            Text(row.group).font(.system(size: 12, weight: .semibold)).foregroundStyle(Tone.text3)
                                .padding(.horizontal, 10).padding(.top, 10).padding(.bottom, 5)
                        }
                        SearchRow(model: model, row: row, words: search.words, isChosen: row.id == search.chosen)
                            .id(row.id)
                            .onTapGesture { open(row) }
                            // Moved, not entered: a list that changes under a pointer at rest chooses nothing.
                            .onContinuousHover { phase in
                                guard case .active = phase, pointer != NSEvent.mouseLocation else { return }
                                pointer = NSEvent.mouseLocation
                                if search.chosen != row.id { search.choose(row.id) }
                            }
                    }
                }
                .padding(.horizontal, 8)
                .padding(.top, 6)
                .padding(.bottom, 8)
            }
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxHeight: 520, alignment: .top)
            .onChange(of: search.chosen) { if let id = search.chosen { proxy.scrollTo(id) } }
        }
    }

    private var foot: some View {
        HStack(spacing: 16) {
            if let row = search.current {
                hint("↩", does(row))
                if search.handOff(row) != nil { hint("⌘↩", "Hand off") }
            }
            if search.step != nil {
                hint("⌫", "Back")
            } else if model.searchQuery.isEmpty {
                hint(">", "Commands")
                hint("#", "Labels")
                hint("@", "Agents")
            }
            Spacer()
            hint("esc", "Close")
        }
        .padding(.horizontal, 16)
        .frame(height: 36)
        .background(Tone.sunk)
        .overlay(alignment: .top) { Rectangle().fill(Tone.line).frame(height: 1) }
        .accessibilityHidden(true)
    }

    private func hint(_ key: String, _ does: String) -> some View {
        HStack(spacing: 6) {
            Text(key).font(.system(size: 11)).foregroundStyle(Tone.text3).padding(.horizontal, 5).surface(Tone.page, edge: Tone.line, corner: 4)
            Text(does).font(Typo.small).foregroundStyle(Tone.text2)
        }
    }

    private func does(_ row: Found) -> String {
        switch row.target {
        case .command(let command): command.choices != nil || search.step != nil ? "Choose" : "Run"
        case .add: "Add"
        case .showAll: "Show"
        default: "Open"
        }
    }

    /// What isn't loaded: other projects and long texts, 40 ms after the last key.
    private func ask() async {
        guard let question = search.question else { return }
        try? await Task.sleep(for: .milliseconds(40))
        guard !Task.isCancelled else { return }
        let (store, projects) = (model.store, model.projects)
        let answer = await Task.detached { PaletteSearch.ask(store, question, projects) }.value
        guard !Task.isCancelled, search.take(answer, for: question), opensNext else { return }
        opensNext = false
        if let row = search.current { open(row) }
    }

    private func announce() {
        guard let row = search.current, let at = search.rows.firstIndex(where: { $0.id == row.id }) else { return }
        AccessibilityNotification.Announcement("\(row.title), \(row.fact), \(at + 1) of \(search.rows.count)").post()
    }

    /// The keys the field gives away.
    private func command(_ selector: Selector) -> Bool {
        switch selector {
        case #selector(NSResponder.deleteBackward(_:)): return model.searchQuery.isEmpty && search.back()
        case #selector(NSResponder.scrollPageUp(_:)), #selector(NSResponder.pageUp(_:)): search.move(by: -6)
        case #selector(NSResponder.scrollPageDown(_:)), #selector(NSResponder.pageDown(_:)): search.move(by: 6)
        case #selector(NSResponder.scrollToBeginningOfDocument(_:)): search.move(by: -99)
        case #selector(NSResponder.scrollToEndOfDocument(_:)): search.move(by: 99)
        default: return false
        }
        return true
    }

    private func openChosen() {
        if let row = search.current { open(row) } else { opensNext = search.waits }
    }

    private func handOff() {
        guard let id = search.handOff(search.current) else { return }
        close()
        model.handingOff = HandOffRequest(id: id)
    }

    private func open(_ row: Found) {
        if case .command(let command) = row.target, command.choices != nil {
            search.into(command)
            model.searchQuery = ""
            return
        }
        let text = search.text
        close()
        switch row.target {
        case .task(let task): model.open(task)
        case .design(let id, let project): model.openDesign(id, project: project)
        case .project(let project): model.pager.show(project.id, model: model)
        case .module(let module):
            model.destination = .project(module.projectId)
            model.showWorkItems(module: module)
        case .label(let label):
            model.destination = .project(label.projectId)
            model.showWorkItems(label: label)
        case .command(let command):
            // A choice belongs to its task; the command that asked is what is offered again.
            let asked = search.step ?? command
            model.noteOpened(.command, asked.id, asked.title)
            command.run(model)
        case .setting(let entry):
            model.revealedSetting = entry.id
            openSettings()
        case .showAll: model.showTasks(with: text)
        case .add: model.beginNewTask { $0.title = text }
        }
    }

    private func close() { model.isSearching = false }
}

private struct SearchRow: View {
    let model: AppModel
    let row: Found
    let words: [String]
    let isChosen: Bool

    var body: some View {
        HStack(spacing: 9) {
            icon.frame(width: 16).foregroundStyle(Tone.text2)
            title.lineLimit(1).foregroundStyle(row.isDone ? Tone.text2 : Tone.text)
            Spacer(minLength: 12)
            Text(row.fact).font(Typo.small).foregroundStyle(Tone.text3).lineLimit(1).layoutPriority(1)
        }
        .font(Typo.text)
        .padding(.horizontal, 10)
        .frame(height: 36)
        .background(isChosen ? Tone.selected : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
        .contentShape(Rectangle())
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(isChosen ? [.isButton, .isSelected] : .isButton)
    }

    /// The matched letters are semibold. The rows that end the list are no matches.
    private var title: Text {
        SearchRank.pieces(row.title, row.group.isEmpty ? [] : words).reduce(Text("")) { $0 + Text($1.text).fontWeight($1.matched ? .semibold : .regular) }
    }

    @ViewBuilder
    private var icon: some View {
        switch row.target {
        case .task(let task): StatusIcon(status: task.status, isLater: model.isLater(task))
        case .design(let id, _): Image(systemName: id.contains("-P") ? "macwindow" : "point.3.connected.trianglepath.dotted")
        case .project(let project): ProjectTile(icon: project.icon, size: 16)
        case .module: Image(systemName: "shippingbox")
        case .label(let label): Circle().fill(Palette.color(label.color)).frame(width: 8, height: 8)
        case .command(let command):
            if let lane = command.lane {
                LaneIcon(model: model, lane: lane)
            } else if let priority = command.priority {
                PriorityIcon(priority: priority)
            } else {
                Image(systemName: command.symbol)
            }
        case .setting(let entry): Image(systemName: entry.pane.symbol)
        case .showAll: Image(systemName: "list.bullet")
        case .add: Image(systemName: "plus")
        }
    }
}
