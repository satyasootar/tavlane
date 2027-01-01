import AppKit
import TavlaneCore
import SwiftUI
import UniformTypeIdentifiers

/// The open task as a page of its own: a comfortable place to write it. It lies over the page it was opened
/// from, which keeps its scroll place.
struct TaskPage: View {
    let model: AppModel
    let task: TaskItem
    @ViewState private var text = TaskText()
    @ViewState private var history = HistoryReader()
    @ViewState private var pictures: [TaskPicture] = []
    @ViewState private var addsHowToTest = false
    @ViewState private var isNarrow = false
    @ViewState private var isDropping = false

    var body: some View {
        VStack(spacing: 0) {
            bar
            HStack(spacing: 0) {
                ScrollViewReader { proxy in
                    ScrollView {
                        column
                            .padding(.top, 32)
                            .padding([.horizontal, .bottom], 32)
                            .frame(maxWidth: 704)
                            .frame(maxWidth: .infinity)
                            .id("top")
                    }
                    .onChange(of: task.id) { proxy.scrollTo("top", anchor: .top) }
                }
                if !isNarrow {
                    ScrollView { properties.padding(20) }
                        .frame(width: 288)
                        .overlay(alignment: .leading) { Rectangle().fill(Tone.line).frame(width: 1) }
                }
            }
        }
        .background(isDropping ? Tone.hover : Tone.page)
        .onExitCommand { model.closeTaskPage() }
        .onChange(of: task, initial: true) { old, new in
            if old.id != new.id { addsHowToTest = false }
            text.load(new, in: model)
        }
        // After the first frame, so the next task shows at once.
        .task(id: "\(task.id) \(model.storeRevision)") {
            await Task.yield()
            history.read(model, task)
            pictures = model.pictures(of: task)
        }
        .onDisappear { text.save() }
        .dropDestination(for: URL.self) { files, _ in
            model.addPictures(files.filter(\.isFileURL), to: task)
            return true
        } isTargeted: { isDropping = $0 }
        .onGeometryChange(for: Bool.self) { $0.size.width < 1000 } action: { isNarrow = $0 }
    }

    private var bar: some View {
        HStack(spacing: 4) {
            Button { model.closeTaskPage() } label: { Label(model.taskPageCameFrom, systemImage: "chevron.left") }
                .control(.quiet)
                .help("Back (Escape)")
            Spacer()
            Text(text.isSaving ? "Saving" : "Saved").font(Typo.small).foregroundStyle(Tone.text3).padding(.trailing, 8)
            Button { model.stepTaskPage(by: -1) } label: { Image(systemName: "chevron.up") }.iconControl("Previous task (⌃⌘↑)")
            Button { model.stepTaskPage(by: 1) } label: { Image(systemName: "chevron.down") }.iconControl("Next task (⌃⌘↓)")
            Menu { TaskMenu(model: model, task: task) } label: { Image(systemName: "ellipsis") }
                .menuControl(.quiet, icon: true)
                .help("More")
            HandOffButton(model: model, request: HandOffRequest(id: model.identifier(of: task)))
        }
        .pageBar()
    }

    private var column: some View {
        let links = model.links(for: task.id)
        return VStack(alignment: .leading, spacing: 24) {
            VStack(alignment: .leading, spacing: 8) {
                Button { model.copy(model.identifier(of: task), says: "\(model.identifier(of: task)) copied") } label: {
                    Text(model.identifier(of: task)).font(Typo.small).foregroundStyle(Tone.text3)
                }
                .buttonStyle(.plain)
                .help("Copy ID")
                PlainTextField(
                    placeholder: "Title", text: $text.title, font: .systemFont(ofSize: 26, weight: .semibold), wraps: true,
                    onSubmit: text.save, onCancel: text.putTitleBack, onEndEditing: text.save)
                if isNarrow {
                    TaskFacts(model: model, task: task)
                    TurnCard(model: model, task: task, history: history)
                }
            }
            MarkdownEditor(
                text: $text.notes, placeholder: "What should be done, and what should it be like when it is?", minHeight: 80,
                showsSelectionBar: true, onPastePicture: { model.pastePicture(into: task) }
            ) { if !$0 { text.save() } }
            if !pictures.isEmpty { TaskPictures(model: model, task: task, pictures: pictures) }
            if !text.howToTest.isEmpty || addsHowToTest {
                section("How to test", note: Checklist.says(text.howToTest)) {
                    MarkdownEditor(
                        text: $text.howToTest, placeholder: "- [ ] One step to try", minHeight: 40,
                        showsSelectionBar: true, onFocusChange: { if !$0 { text.save() } }
                    )
                }
            }
            if !links.isEmpty {
                section("Linked") { TaskLinked(model: model, task: task, links: links, asCards: true) }
            }
            HStack(spacing: 4) {
                if text.howToTest.isEmpty && !addsHowToTest {
                    Button { addsHowToTest = true } label: { Label("Add how to test", systemImage: "checklist") }
                }
                Button { model.taskAddingLink = task } label: { Label("Link", systemImage: "link") }
                Button(action: attach) { Label("Attach", systemImage: "paperclip") }
            }
            .control(.quiet)
            if history.taskID == task.id, !history.all.isEmpty {
                section("Activity") { TaskActivity(model: model, task: task, history: history.all) }
            }
        }
    }

    private func section(_ title: String, note: String? = nil, @ViewBuilder content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 8) {
                Text(title).font(Typo.strong)
                if let note { Text(note).font(Typo.small).foregroundStyle(Tone.text3) }
            }
            content()
        }
    }

    private var properties: some View {
        VStack(alignment: .leading, spacing: 16) {
            TurnCard(model: model, task: task, history: history)
            TaskFacts(model: model, task: task, asLines: true)
            Rectangle().fill(Tone.line).frame(height: 1)
            TaskCommit(model: model, task: task).padding(.horizontal, -12)
            let outside = model.outsideLinks(of: task)
            if !outside.isEmpty { OutsideLinkChips(links: outside) }
            Text(changed).font(Typo.small).foregroundStyle(Tone.text3)
        }
    }

    private var changed: String {
        let added = "Added \(Day.label(for: Day.string(from: Spreadsheet.date(task.createdAt))))."
        guard history.taskID == task.id, let last = history.all.first, last.field != "created" else { return added }
        return "\(added) Changed \(TaskHistory.ago(last.at))."
    }

    private func attach() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.png, .jpeg, .webP, .gif]
        panel.allowsMultipleSelection = true
        if panel.runModal() == .OK { model.addPictures(panel.urls, to: task) }
    }
}

enum Checklist {
    /// "1 of 3 checked", for a text with boxes.
    static func says(_ text: String) -> String? {
        let boxes = text.split(separator: "\n").compactMap { $0.firstMatch(of: #/^\s*[-*+] \[([ xX])\] /#)?.1 }
        return boxes.isEmpty ? nil : "\(boxes.count(where: { $0 != " " })) of \(boxes.count) checked"
    }
}

/// Whose turn it is: the agent that holds the task, or what waits for the user in review.
private struct TurnCard: View {
    let model: AppModel
    let task: TaskItem
    let history: HistoryReader
    @ViewState private var asksWhatIsMissing = false
    @ViewState private var missing = ""

    var body: some View {
        if task.agentSession.holds {
            AgentStrip(model: model, task: task)
        } else if model.waitsForReview(task) {
            let last = history.taskID == task.id ? TaskHistory.finished(history.all) : nil
            VStack(alignment: .leading, spacing: 10) {
                Text(last.map { "\(TaskHistory.who($0)) finished this" } ?? "This waits for you").font(Typo.textStrong)
                Text(last.map { "\(TaskHistory.ago($0.at)). Try it, then approve it or say what is missing." } ?? "Try it, then approve it or say what is missing.")
                    .font(Typo.small).foregroundStyle(Tone.text2)
                HStack(spacing: 8) {
                    Button("Send back") { asksWhatIsMissing = true }.control()
                        .appKitPopover(isPresented: $asksWhatIsMissing, arrowEdge: .bottom) { ask(last?.actor ?? "") }
                    Button("Approve") { model.finish(task) }.control(.primary)
                }
            }
            .padding(12)
            .frame(maxWidth: .infinity, alignment: .leading)
            .surface(Tone.raised, edge: Tone.review, corner: 8)
        }
    }

    private func ask(_ actor: String) -> some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("What is missing?").font(Typo.strong)
            TextField("It goes to the end of the description.", text: $missing, axis: .vertical)
                .textFieldStyle(.plain)
                .lineLimit(3...8)
                .padding(8)
                .fieldFrame(isFocused: true)
            HStack {
                Spacer()
                Button("Cancel") { asksWhatIsMissing = false }.control(.quiet)
                Button("Send back") {
                    guard model.sendBack(task, missing: missing, by: actor) else { return }
                    missing = ""
                    asksWhatIsMissing = false
                }
                .control(.primary)
            }
        }
        .padding(16)
        .frame(width: 320)
    }
}
