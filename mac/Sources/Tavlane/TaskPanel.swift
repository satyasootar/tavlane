import TavlaneCore
import SwiftUI

/// The open task, over the right of the page, which keeps its size and stays usable. It is kept while tasks
/// change under it: SwiftUI leaves observers behind each time a text field joins the window.
struct TaskPanel: View {
    static let widths = 340.0...640.0

    let model: AppModel
    let task: TaskItem
    /// The room of the page it lies on.
    let page: CGFloat
    @AppStorage(SettingKey.panelWidth) private var width = 400.0
    @ViewState private var dragged: Double?
    @ViewState private var text = TaskText()
    @ViewState private var history = HistoryReader()
    @ViewState private var showsHistory = false
    @ViewState private var addsHowToTest = false

    var body: some View {
        VStack(spacing: 0) {
            bar
            ScrollViewReader { proxy in
                ScrollView {
                    content.padding(20).id("top")
                }
                .onChange(of: task.id) { proxy.scrollTo("top", anchor: .top) }
            }
        }
        .frame(width: min((dragged ?? width).clamped(to: Self.widths), max(page, 300)))
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Tone.raised)
        .overlay(alignment: .leading) { Rectangle().fill(Tone.strongLine).frame(width: 1) }
        .overlay(alignment: .leading) { grip }
        .shadow(color: .black.opacity(0.10), radius: 12, x: -2)
        .onExitCommand { model.selectedTaskID = nil }
        .onChange(of: task, initial: true) { old, new in
            if old.id != new.id {
                addsHowToTest = false
                showsHistory = false
                // Typing doesn't carry on into the next task's field.
                if let window = NSApp.keyWindow, window.firstResponder is NSTextView { window.makeFirstResponder(nil) }
            }
            text.load(new, in: model)
        }
        .task(id: "\(task.id) \(model.storeRevision)") {
            await Task.yield()
            history.read(model, task)
        }
        .onDisappear { text.save() }
        #if TEST_TOOLS
        .onReceive(NotificationCenter.default.publisher(for: Notification.Name("TavlaneTestSelectHistoryTab"))) { _ in
            showsHistory = true
        }
        #endif
    }

    private var grip: some View {
        Color.clear
            .frame(width: 8)
            .contentShape(Rectangle())
            .pointerStyle(.frameResize(position: .leading))
            .gesture(
                DragGesture(minimumDistance: 1, coordinateSpace: .named(TextSize.space))
                    .onChanged { dragged = (width - $0.translation.width).clamped(to: Self.widths) }
                    .onEnded { _ in
                        width = dragged ?? width
                        dragged = nil
                    })
            .accessibilityHidden(true)
    }

    private var bar: some View {
        HStack(spacing: 4) {
            Button { model.copy(model.identifier(of: task), says: "\(model.identifier(of: task)) copied") } label: {
                Text(model.identifier(of: task)).font(Typo.small).foregroundStyle(Tone.text2)
            }
            .buttonStyle(.plain)
            .help("Copy ID")
            Spacer()
            HandOffButton(model: model, request: HandOffRequest(id: model.identifier(of: task)), kind: .quiet)
            Menu { TaskMenu(model: model, task: task) } label: { Image(systemName: "ellipsis") }
                .menuControl(.quiet, icon: true)
                .help("More")
            Button { model.openFull(task) } label: { Image(systemName: "arrow.up.left.and.arrow.down.right") }
                .iconControl("Open full page (⌘O)")
            Button { model.selectedTaskID = nil } label: { Image(systemName: "xmark") }
                .iconControl("Close (Escape)")
        }
        .padding(.leading, 20)
        .padding(.trailing, 10)
        .frame(height: 48)
        .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }

    private var content: some View {
        let links = model.links(for: task.id)
        let outside = model.outsideLinks(of: task)
        return VStack(alignment: .leading, spacing: 24) {
            VStack(alignment: .leading, spacing: 12) {
                PlainTextField(
                    placeholder: "Title", text: $text.title, font: .systemFont(ofSize: 20, weight: .semibold), wraps: true,
                    onSubmit: text.save, onCancel: text.putTitleBack, onEndEditing: text.save)
                TaskFacts(model: model, task: task) { addsHowToTest = true }
                AgentStrip(model: model, task: task)
            }
            MarkdownEditor(
                text: $text.notes, placeholder: "Add a description", minHeight: 60, showsSelectionBar: true,
                onPastePicture: { model.pastePicture(into: task) }
            ) { if !$0 { text.save() } }
            if !text.howToTest.isEmpty || addsHowToTest {
                section("How to test") {
                    MarkdownEditor(
                        text: $text.howToTest, placeholder: "- [ ] One step to try", minHeight: 40,
                        showsSelectionBar: true, onFocusChange: { if !$0 { text.save() } }
                    )
                }
            }
            if !links.isEmpty || !outside.isEmpty {
                section("Linked") {
                    TaskLinked(model: model, task: task, links: links)
                    if !outside.isEmpty { OutsideLinkChips(links: outside) }
                }
            }
            section("Commit") { TaskCommit(model: model, task: task).padding(.horizontal, -12) }
            if history.taskID == task.id, let last = history.all.first {
                VStack(alignment: .leading, spacing: 8) {
                    Button { showsHistory.toggle() } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "chevron.right")
                                .font(.system(size: 9, weight: .semibold))
                                .rotationEffect(.degrees(showsHistory ? 90 : 0))
                            Text("Changed \(TaskHistory.ago(last.at)) by \(last.actor.isEmpty ? "you" : last.actor)")
                        }
                        .font(Typo.small)
                        .foregroundStyle(Tone.text2)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    if showsHistory { TaskActivity(model: model, task: task, history: history.all) }
                }
            }
        }
    }

    private func section(_ title: String, @ViewBuilder content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(Typo.textStrong)
            content()
        }
    }

    static func timestamp(_ millis: Int64) -> String {
        Spreadsheet.date(millis).formatted(date: .abbreviated, time: .shortened)
    }
}

/// A property line in the task panel: icon and name on the left, its control on the right.
struct PropertyRow<Control: View>: View {
    let title: String
    let symbol: String
    var icon: AnyView?
    var isLast = false
    var wraps = false
    @ViewBuilder let control: () -> Control

    init(
        _ title: String, symbol: String, icon: AnyView? = nil, isLast: Bool = false, wraps: Bool = false,
        @ViewBuilder control: @escaping () -> Control
    ) {
        self.title = title
        self.symbol = symbol
        self.icon = icon
        self.isLast = isLast
        self.wraps = wraps
        self.control = control
    }

    var body: some View {
        HStack(spacing: 8) {
            Group {
                if let icon { icon } else { Image(systemName: symbol) }
            }
            .foregroundStyle(.secondary)
            .frame(width: 18)
            Text(title)
                .fixedSize(horizontal: wraps, vertical: false)
            Spacer(minLength: 8)
            control()
                .labelsHidden()
                .pickerStyle(.menu)
                .fixedSize(horizontal: !wraps, vertical: true)
        }
        .padding(.horizontal, 12)
        .frame(minHeight: 38)
        .overlay(alignment: .bottom) {
            if !isLast { Divider().padding(.leading, 38) }
        }
    }
}

/// Where a connector tied this work item to an outside one: a chip per link, the same for every
/// connector, opening the outside item when it has an address.
struct OutsideLinkChips: View {
    let links: [OutsideLink]

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            FlowLayout(spacing: 6) {
                ForEach(links, id: \.id) { link in
                    Button {
                        if let url = URL(string: link.url), !link.url.isEmpty { NSWorkspace.shared.open(url) }
                    } label: {
                        Label {
                            Text("\(link.connector) \(link.outsideId)")
                                .lineLimit(1)
                        } icon: {
                            Image(systemName: link.url.isEmpty ? "link" : "arrow.up.right.square")
                        }
                    }
                    .glassButton()
                    .controlSize(.small)
                    .disabled(link.url.isEmpty)
                    .help(link.url.isEmpty ? "Tied by \(link.connector)" : link.url)
                    .contextMenu {
                        Button("Copy \(link.outsideId)") {
                            NSPasteboard.general.clearContents()
                            NSPasteboard.general.setString(link.outsideId, forType: .string)
                        }
                        if !link.url.isEmpty {
                            Button("Copy Link") {
                                NSPasteboard.general.clearContents()
                                NSPasteboard.general.setString(link.url, forType: .string)
                            }
                        }
                    }
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}
