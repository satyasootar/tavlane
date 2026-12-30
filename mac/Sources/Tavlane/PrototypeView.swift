import AppKit
import SwiftUI
import TavlaneCore

/// The viewer of a prototype, over the design page it was opened from: the bar, a line when there is something
/// to say, then the stage under its own bar, with Comments and Adjust at its right. What it does is
/// `PrototypeViewer`'s.
struct PrototypeView: View {
    let model: AppModel
    let viewer: PrototypeViewer
    @ViewState private var showsProblems = false
    @FocusState private var hasKeys: Bool

    private var showsSide: Bool { viewer.isSideShown }

    var body: some View {
        VStack(spacing: 0) {
            if let record = viewer.record {
                bar(record)
                notice(record)
                HStack(spacing: 0) {
                    VStack(spacing: 0) {
                        tools(record)
                        stage
                    }
                    .background(Tone.sunk)
                    if showsSide {
                        Rectangle().fill(Tone.line).frame(width: 1)
                        PrototypeSide(model: model, viewer: viewer, record: record)
                    }
                }
            } else {
                Color.clear
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { viewer.pageWidth = $0 }
        .focusable()
        .focusEffectDisabled()
        .focused($hasKeys)
        // The page has its own C; here it is for when nothing is typed.
        .onKeyPress("c") {
            viewer.comment(!viewer.isCommenting)
            return .handled
        }
        .onKeyPress(.escape) {
            if viewer.isCommenting { viewer.comment(false) } else { viewer.close() }
            return .handled
        }
        .onAppear {
            viewer.fill()
            hasKeys = true
        }
        .onChange(of: model.storeRevision) { viewer.fill() }
        .onChange(of: model.canvases.prototypeID) { viewer.fill() }
        .onDisappear { viewer.left() }
    }

    // MARK: The bar

    private func bar(_ record: Prototype) -> some View {
        HStack(spacing: 4) {
            Button("Design", systemImage: "chevron.left") { viewer.close() }.control(.quiet).help("Back to the page (Escape)")
            Text(record.name).font(Typo.textStrong).lineLimit(1).help("\(viewer.id) \(record.name)").padding(.leading, 6)
            Menu {
                ForEach(viewer.versions.filter { $0.variant == "A" }.sorted { $0.number > $1.number }, id: \.number) { one in
                    Toggle(isOn: Binding(get: { one.number == viewer.version }, set: { _ in viewer.show(version: one.number) })) {
                        Text("Version \(one.number)")
                        Text("\(TaskHistory.ago(one.at)), \(one.actor.isEmpty ? "you" : one.actor)")
                    }
                }
            } label: {
                HStack(spacing: 5) {
                    Text("Version \(viewer.version)")
                    Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold))
                }
            }
            .menuControl(.quiet)
            .help("Versions: the last 20 are kept")
            Menu {
                ForEach([("draft", "Draft"), ("review", "In review"), ("approved", "Approved")], id: \.0) { state, name in
                    Toggle(name, isOn: Binding(get: { record.state == state }, set: { _ in viewer.set(state: state) }))
                }
            } label: {
                HStack(spacing: 6) {
                    Circle().fill(record.state == "approved" ? Tone.done : record.state == "review" ? Tone.review : Tone.text3).frame(width: 7, height: 7)
                    Text(record.stateTitle)
                }
            }
            .menuControl(.quiet)
            .help("State. Only you approve a prototype; agents can't.")
            if !record.problems.isEmpty {
                Button { showsProblems = true } label: {
                    Text(record.problems.count == 1 ? "1 problem" : "\(record.problems.count) problems").foregroundStyle(Tone.late)
                }
                .control(.quiet)
                .help("Problems in the page's last run")
                .appKitPopover(isPresented: $showsProblems, arrowEdge: .bottom) { problems(record.problems) }
            }
            if viewer.pageWidth >= 700, let task = model.tasks.first(where: { $0.id == record.taskId }) {
                Button(model.identifier(of: task)) { model.openFull(task) }.control(.quiet).help(task.title)
            }
            Spacer(minLength: 8)
            Menu { more(record) } label: { Image(systemName: "ellipsis") }.menuControl(.quiet, icon: true).help("More")
            if record.state == "approved" {
                Button("Reopen") { viewer.set(state: "review") }.control().help("Back to In review")
            } else {
                Button(record.variants.count > 1 ? "Approve \(viewer.variant)" : "Approve") { viewer.approve() }
                    .control().help("Only you can approve a prototype")
            }
            HandOffButton(model: model, request: HandOffRequest(id: viewer.id)).padding(.leading, 6)
        }
        .pageBar()
    }

    private func problems(_ all: [String]) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Problems in the page's last run").font(Typo.textStrong)
            ForEach(all, id: \.self) { Text($0).font(Typo.code).textSelection(.enabled).fixedSize(horizontal: false, vertical: true) }
            Text("Your AI reads these with the prototype.").font(Typo.small).foregroundStyle(Tone.text3)
        }
        .padding(14)
        .frame(width: 420, alignment: .leading)
    }

    @ViewBuilder
    private func more(_ record: Prototype) -> some View {
        Menu("Link to a Task", systemImage: "link") {
            ForEach(model.tasksToLink, id: \.id) { task in
                Toggle("\(model.identifier(of: task)) \(task.title)", isOn: Binding(get: { task.id == record.taskId }, set: { _ in viewer.link(task.id) }))
            }
        }
        if record.taskId != nil { Button("Unlink the Task", systemImage: "xmark") { viewer.link(nil) } }
        Button("New Task from This…", systemImage: "plus") { viewer.newTask() }
        Divider()
        Button("Save a Copy…", systemImage: "square.and.arrow.down") { viewer.saveCopy() }
        Button("Show Folder", systemImage: "folder") { viewer.folder.map { NSWorkspace.shared.activateFileViewerSelecting([$0.appending(path: "index.html")]) } }
        // Outside the app nothing holds the page in.
        Button("Open in Browser", systemImage: "safari") { viewer.folder.map { _ = NSWorkspace.shared.open($0.appending(path: "index.html")) } }
        Divider()
        Button("Archive", systemImage: "archivebox") { viewer.archive() }
    }

    // MARK: The line under it

    @ViewBuilder
    private func notice(_ record: Prototype) -> some View {
        let (version, newest) = (viewer.version, record.version)
        if let problem = viewer.problem {
            line(problem, isLate: true) { Button("Reload") { viewer.load() }.control() }
        } else if let compare = viewer.compare {
            line("Compare") {
                PrototypeSegments(all: [compare.old, compare.new], chosen: version, name: { "Version \($0)" }) { viewer.show(version: $0) }
                Button("Done") { viewer.endCompare() }.control()
            }
        } else if version < newest, newest == viewer.newest {
            line("You look at Version \(version). Agents work on version \(newest).") {
                Button("Back to version \(newest)") { viewer.showNewest() }.control(.quiet)
                Button("Use this one") { viewer.useVersion() }.control()
            }
        } else if version < newest {
            line("Version \(newest) is here") {
                Button("Compare") { viewer.startCompare() }.control(.quiet)
                Button("Show") { viewer.showNewest() }.control()
            }
        } else if viewer.refused > 0 {
            line(viewer.refused == 1
                ? "The page asked for something outside its own files, which was refused: \(viewer.firstRefused)"
                : "The page asked \(viewer.refused) times for something outside its own files, which was refused. The first: \(viewer.firstRefused)") {}
        }
    }

    private func line(_ text: String, isLate: Bool = false, @ViewBuilder _ buttons: () -> some View) -> some View {
        HStack(spacing: 8) {
            Text(text).foregroundStyle(isLate ? Tone.late : Tone.text).frame(maxWidth: .infinity, alignment: .leading)
            buttons()
        }
        .font(Typo.text)
        .padding(.horizontal, 16)
        .padding(.vertical, 6)
        .frame(minHeight: 40)
        .background(Tone.sunk)
        .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }

    // MARK: The stage

    private func tools(_ record: Prototype) -> some View {
        // Words go first, then the widths: a stage this narrow shows every width the same.
        let isWide = viewer.room.width == 0 || viewer.room.width >= 610
        return HStack(spacing: 10) {
            PrototypeSegments(all: [false, true], chosen: viewer.showsCode, name: { $0 ? "Code" : "Preview" }) { viewer.showsCode = $0 }
            Spacer(minLength: 0)
            if !viewer.showsCode, viewer.room.width == 0 || viewer.room.width >= 390 {
                PrototypeSegments(all: PrototypeWidth.allCases, chosen: viewer.width, name: { $0.rawValue.capitalized }, symbol: \.symbol) { viewer.width = $0 }
                if isWide { Text(viewer.fit.says).font(Typo.small).foregroundStyle(Tone.text2).monospacedDigit() }
            }
            if viewer.options.count > 1 {
                PrototypeSegments(all: viewer.options, chosen: viewer.variant, name: { isWide ? "Option \($0)" : $0 }) { viewer.show(option: $0) }
            }
            HStack(spacing: 2) {
                if !viewer.showsCode {
                    Button { viewer.comment(!viewer.isCommenting) } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "bubble").font(.system(size: 12, weight: .medium))
                            if isWide { Text("Comment") }
                        }
                    }
                    .control(.quiet, isOn: viewer.isCommenting)
                    .help("Comment on something in the page (C)")
                    .accessibilityLabel("Comment")
                    Button { viewer.load() } label: { Image(systemName: "arrow.clockwise") }.iconControl("Start the page again (⌘R)")
                }
                if !showsSide {
                    Button { viewer.showsSide = true } label: {
                        HStack(spacing: 6) {
                            Image(systemName: "sidebar.right")
                            if record.openComments > 0 { Text("\(record.openComments)").font(Typo.small) }
                        }
                    }
                    .control(.quiet)
                    .help("Comments and Adjust (⇧⌘C)")
                    .accessibilityLabel("Comments and Adjust")
                }
            }
        }
        .padding(.horizontal, 12)
        .frame(height: 44)
    }

    private var stage: some View {
        GeometryReader { space in
            let room = CGSize(width: max(space.size.width - 32, 40), height: max(space.size.height - 20, 40))
            let shown = viewer.fit.width * viewer.fit.scale
            ZStack(alignment: .top) {
                // The ground glides to a new width; the page on it has its size at once, and is laid out once.
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(Tone.raised)
                    .shadow(color: .black.opacity(0.12), radius: 14, y: 5)
                    .frame(width: shown)
                    .animation(Motion.curve(0.24), value: viewer.width)
                ZStack(alignment: .top) {
                    if let web = viewer.web { PrototypeHost(web: web, scale: viewer.fit.scale) }
                    if !viewer.isSeen, let shot = viewer.shot {
                        Image(nsImage: shot).resizable().aspectRatio(contentMode: .fit).allowsHitTesting(false)
                    }
                }
                .frame(width: shown, height: room.height, alignment: .top)
                .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                .transaction { $0.animation = nil }
                // The page behind the files goes on running.
                .opacity(viewer.showsCode ? 0 : 1)
                .allowsHitTesting(!viewer.showsCode)
                if viewer.showsCode {
                    PrototypeCode(model: model, viewer: viewer)
                        .surface(Tone.raised, edge: Tone.line, corner: 8)
                        .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                }
            }
            .frame(width: room.width, height: room.height, alignment: .top)
            .padding(.horizontal, 16)
            .padding(.top, 4)
            .onChange(of: room, initial: true) { viewer.room = room }
        }
    }
}

/// One of a few side by side.
struct PrototypeSegments<Value: Hashable>: View {
    let all: [Value]
    let chosen: Value
    let name: (Value) -> String
    var symbol: ((Value) -> String)?
    let choose: (Value) -> Void

    init(all: [Value], chosen: Value, name: @escaping (Value) -> String, symbol: ((Value) -> String)? = nil, choose: @escaping (Value) -> Void) {
        (self.all, self.chosen, self.name, self.symbol, self.choose) = (all, chosen, name, symbol, choose)
    }

    var body: some View {
        HStack(spacing: 2) {
            ForEach(all, id: \.self) { one in
                Button { choose(one) } label: { if let symbol { Image(systemName: symbol(one)) } else { Text(name(one)) } }
                    .control(.quiet, isOn: one == chosen)
                    .controlSize(.small)
                    .help(name(one))
                    .accessibilityLabel(name(one))
                    .accessibilityAddTraits(one == chosen ? .isSelected : [])
            }
        }
        .padding(2)
        .surface(Tone.page, edge: Tone.line, corner: 8)
    }
}

/// The app's one web view, in the page that shows now.
private struct PrototypeHost: NSViewRepresentable {
    let web: PrototypeWeb
    let scale: CGFloat

    func makeNSView(context: Context) -> NSView { NSView() }

    func updateNSView(_ host: NSView, context: Context) {
        if web.view.superview !== host {
            host.subviews.forEach { $0.removeFromSuperview() }
            web.view.frame = host.bounds
            web.view.autoresizingMask = [.width, .height]
            host.addSubview(web.view)
        }
        // The page is laid out at its real width, and drawn smaller.
        if web.view.pageZoom != scale { web.view.pageZoom = scale }
    }
}

// MARK: Code

/// The files of the version on screen: their names at the left when there are several, the text of one.
private struct PrototypeCode: View {
    let model: AppModel
    let viewer: PrototypeViewer

    var body: some View {
        let files = viewer.files
        let file = files.first { $0.path == viewer.file } ?? files.first { $0.path == "index.html" } ?? files.first
        HStack(spacing: 0) {
            if files.count > 1 {
                ScrollView {
                    VStack(spacing: 1) {
                        ForEach(files, id: \.path) { one in
                            Button { viewer.file = one.path } label: {
                                Text(one.path).lineLimit(1).truncationMode(.middle).frame(maxWidth: .infinity, alignment: .leading)
                            }
                            .control(.quiet, isOn: one == file)
                            .help("\(one.path), \(size(one))")
                        }
                    }
                    .padding(6)
                }
                .frame(width: 180)
                Rectangle().fill(Tone.line).frame(width: 1)
            }
            if let file {
                if let text = text(file) {
                    CodeText(text: text, language: (file.path as NSString).pathExtension.lowercased())
                        .accessibilityLabel(file.path)
                        .overlay(alignment: .topTrailing) {
                            Button("Copy", systemImage: "doc.on.doc") { model.copy(text, says: "\(file.path) copied") }
                                .control().help("Copy this file").padding(.top, 10).padding(.trailing, 18)
                        }
                } else {
                    Text("\(file.path) is not text (\(size(file))).").foregroundStyle(Tone.text2).frame(maxWidth: .infinity, maxHeight: .infinity)
                }
            }
        }
        .font(Typo.text)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
    }

    private func size(_ file: PrototypeFile) -> String { Int64(file.size).formatted(.byteCount(style: .file)) }

    private func text(_ file: PrototypeFile) -> String? {
        guard ["html", "css", "js", "json", "svg"].contains((file.path as NSString).pathExtension.lowercased()),
              let data = viewer.folder.flatMap({ try? Data(contentsOf: $0.appending(path: file.path)) }) else { return nil }
        return String(decoding: data, as: UTF8.self).replacingOccurrences(of: "\r\n", with: "\n")
    }
}

/// Text in SF Mono 12 on lines of 21, in the syntax colors, to read and copy.
private struct CodeText: NSViewRepresentable {
    let text: String
    let language: String

    func makeNSView(context: Context) -> NSScrollView {
        let scroller = NSTextView.scrollableTextView()
        scroller.drawsBackground = false
        if let view = scroller.documentView as? NSTextView {
            view.isEditable = false
            view.drawsBackground = false
            view.textContainerInset = NSSize(width: 15, height: 18)
        }
        return scroller
    }

    func updateNSView(_ scroller: NSScrollView, context: Context) {
        guard let view = scroller.documentView as? NSTextView, view.string != text, let storage = view.textStorage else { return }
        let lines = NSMutableParagraphStyle()
        (lines.minimumLineHeight, lines.maximumLineHeight) = (21, 21)
        let styled = NSMutableAttributedString(string: text, attributes: [
            .font: NSFont.monospacedSystemFont(ofSize: 12, weight: .regular), .foregroundColor: NSColor(Tone.text), .paragraphStyle: lines,
        ])
        var start = 0
        // ponytail: colors stop after 2,000 lines; only the lines in view if longer files are read here.
        for line in text.split(separator: "\n", omittingEmptySubsequences: false).prefix(2000) {
            let length = line.utf16.count
            if length < 2000 {
                for (range, color) in SyntaxHighlighter.colors(for: String(line), language: language) {
                    styled.addAttribute(.foregroundColor, value: color, range: NSRange(location: start + range.location, length: range.length))
                }
            }
            start += length + 1
        }
        storage.setAttributedString(styled)
        view.scroll(.zero)
    }
}

// MARK: Comments and Adjust

private struct PrototypeSide: View {
    let model: AppModel
    @Bindable var viewer: PrototypeViewer
    let record: Prototype
    @ViewState private var showsResolved = false
    @FocusState private var isWriting: Bool

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 2) {
                Button { viewer.isAdjusting = false } label: {
                    HStack(spacing: 6) {
                        Text("Comments")
                        if record.openComments > 0 { Text("\(record.openComments)").font(Typo.small).foregroundStyle(Tone.text3) }
                    }
                }
                .control(.quiet, isOn: !viewer.isAdjusting)
                Button("Adjust") { viewer.isAdjusting = true }.control(.quiet, isOn: viewer.isAdjusting)
                Spacer()
                Button { viewer.showsSide = false } label: { Image(systemName: "chevron.right") }.iconControl("Hide (⇧⌘C)")
            }
            Group { if viewer.isAdjusting { adjust } else { talk } }
                .transition(.opacity)
                .animation(Motion.curve(0.12), value: viewer.isAdjusting)
        }
        .font(Typo.text)
        .padding(12)
        .frame(width: 300)
        .frame(maxHeight: .infinity, alignment: .top)
        .background(Tone.page)
        .onChange(of: viewer.writes) {
            // The field may only be made with this.
            Task { isWriting = true }
        }
    }

    private var talk: some View {
        let (open, done) = (viewer.comments.filter(\.isOpen), viewer.comments.filter { !$0.isOpen })
        return VStack(alignment: .leading, spacing: 8) {
            ScrollView {
                VStack(alignment: .leading, spacing: 4) {
                    if viewer.comments.isEmpty {
                        Text("No comments yet. Press C, then click what should change.").foregroundStyle(Tone.text2).padding(.vertical, 6)
                    }
                    ForEach(open) { line($0) }
                    writing
                    if !done.isEmpty {
                        Button("\(done.count) resolved", systemImage: showsResolved ? "chevron.down" : "chevron.right") { showsResolved.toggle() }.control(.quiet)
                        if showsResolved { ForEach(done) { line($0) } }
                    }
                }
            }
            Button { viewer.askForChanges() } label: {
                Label(viewer.hasAsked ? "Changes copied for your AI" : "Ask for these changes", systemImage: viewer.hasAsked ? "checkmark" : "paperplane")
                    .frame(maxWidth: .infinity)
            }
            .control()
            .help("Copies the prototype with its open comments for your AI, and sets it to Draft")
        }
    }

    private var writing: some View {
        VStack(alignment: .trailing, spacing: 8) {
            if let picked = viewer.picked {
                HStack(spacing: 8) {
                    PrototypePin(number: viewer.nextComment)
                    Text(picked.text.isEmpty ? picked.selector : "“\(picked.text)”").font(Typo.small).foregroundStyle(Tone.text2).lineLimit(1)
                    Spacer(minLength: 0)
                    Button { viewer.unpin() } label: { Image(systemName: "xmark") }.iconControl("Remove the pin (Escape)")
                }
            }
            TextField(viewer.picked == nil ? "Comment on the whole prototype" : "Write it, then Return", text: $viewer.draft, axis: .vertical)
                .textFieldStyle(.plain)
                .lineLimit(2...8)
                .focused($isWriting)
                .padding(8)
                .fieldFrame(isFocused: isWriting)
                .onKeyPress(keys: [.return]) { press in
                    // Shift+Return is a new line.
                    if press.modifiers.contains(.shift) { return .ignored }
                    viewer.addComment()
                    return .handled
                }
                .onKeyPress(.escape) {
                    if viewer.picked != nil { viewer.unpin() } else { isWriting = false }
                    return .handled
                }
            if !viewer.draft.isEmpty { Button("Add comment") { viewer.addComment() }.control() }
        }
        .padding(.vertical, 6)
    }

    private func line(_ comment: PrototypeComment) -> some View {
        HStack(alignment: .top, spacing: 10) {
            PrototypePin(number: comment.number, isOpen: comment.isOpen)
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text("\(comment.actor.isEmpty ? "You" : comment.actor), \(TaskHistory.ago(comment.createdAt))")
                        .font(Typo.small).foregroundStyle(Tone.text3).lineLimit(1).help("Version \(comment.version)")
                    Spacer(minLength: 0)
                    Button(comment.isOpen ? "Resolve" : "Reopen") { viewer.resolve(comment) }.control(.quiet).controlSize(.small)
                }
                Text(comment.text).foregroundStyle(comment.isOpen ? Tone.text : Tone.text2)
                if comment.isOpen, viewer.gone.contains(comment.number) {
                    // On the version it was made on, the element is only on another screen of the prototype.
                    Text(comment.version == viewer.version ? "Not on this screen" : "Not on this version").font(Typo.small).foregroundStyle(Tone.text3)
                }
                if !comment.reply.isEmpty {
                    Text("\(comment.resolvedBy.isEmpty ? "You" : comment.resolvedBy): \(comment.reply)").foregroundStyle(Tone.text2)
                }
            }
        }
        .padding(8)
        .background(viewer.hovered == comment.number && comment.isOpen ? Tone.hover : .clear, in: RoundedRectangle(cornerRadius: 6))
        .contentShape(Rectangle())
        .onHover { viewer.hover($0 ? comment.number : 0) }
        .onTapGesture { viewer.show(comment) }
        .accessibilityAction(named: "Show what it is on") { viewer.show(comment) }
    }

    @ViewBuilder
    private var adjust: some View {
        if viewer.knobs.isEmpty {
            Text("Nothing to adjust here. Ask your AI to add a tweaks.json that names the sizes and colours worth trying.").foregroundStyle(Tone.text2)
        } else {
            // What was approved stays as it was approved.
            let isLocked = record.state == "approved"
            VStack(alignment: .leading, spacing: 8) {
                ScrollView {
                    VStack(alignment: .leading, spacing: 20) {
                        ForEach(viewer.knobs) { KnobRow(viewer: viewer, knob: $0, value: $0.value(viewer.saved)) }
                    }
                    .padding(.vertical, 8)
                }
                .disabled(isLocked)
                Text(isLocked ? "It is approved with these values. Reopen it to change them." : "Your values are kept and go along when you hand off.")
                    .font(Typo.small).foregroundStyle(Tone.text3)
                Button("Reset to version \(viewer.version)") { viewer.resetTweaks() }
                    .control().disabled(isLocked).help("Back to the prototype's own values")
            }
        }
    }
}

/// The mark a comment has in the page too: round, with one sharp corner.
private struct PrototypePin: View {
    let number: Int
    var isOpen = true

    var body: some View {
        let shape = UnevenRoundedRectangle(topLeadingRadius: 12, bottomLeadingRadius: 3, bottomTrailingRadius: 12, topTrailingRadius: 12)
        Text("\(number)")
            .font(.system(size: 12, weight: .bold))
            .foregroundStyle(isOpen ? Tone.page : Tone.text2)
            .frame(width: 24, height: 24)
            .background { if isOpen { shape.fill(.tint) } else { shape.fill(Tone.selected) } }
            .accessibilityLabel("Comment \(number)")
    }
}

private struct KnobRow: View {
    let viewer: PrototypeViewer
    let knob: Knob
    let value: JSONValue

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(knob.name).lineLimit(1)
                Spacer()
                if knob.kind == "number" { Text(knob.says(value)).font(Typo.small).foregroundStyle(Tone.text2).monospacedDigit() }
                if knob.kind == "switch" {
                    Toggle(knob.name, isOn: Binding(get: { value == .bool(true) }, set: { viewer.move(knob, to: .bool($0)) }))
                        .toggleStyle(.switch).labelsHidden().controlSize(.small)
                }
            }
            switch knob.kind {
            case "number":
                Slider(value: Binding(get: { number }, set: { viewer.move(knob, to: .number($0)) }), in: knob.min...knob.max)
                    .labelsHidden()
                    .accessibilityLabel(knob.name)
                    .accessibilityValue(knob.says(value))
            case "choice":
                // A few short words fit side by side.
                if knob.options.count <= 4, knob.options.joined().count <= 24 {
                    PrototypeSegments(all: knob.options, chosen: value.text ?? "", name: { $0 }) { viewer.move(knob, to: .string($0)) }
                } else {
                    Picker(knob.name, selection: Binding(get: { value.text ?? "" }, set: { viewer.move(knob, to: .string($0)) })) {
                        ForEach(knob.options, id: \.self) { Text($0).tag($0) }
                    }
                    .labelsHidden()
                }
            case "color": colors
            default: EmptyView()
            }
        }
    }

    private var number: Double { if case .number(let number) = value { number } else { knob.min } }

    private var colors: some View {
        let now = Knob.sixDigits(value.text ?? "#000000")
        return HStack(spacing: 6) {
            ForEach(knob.colors(now), id: \.self) { color in
                Button { viewer.move(knob, to: .string(color)) } label: {
                    Circle().fill(RGB(hex: color).color)
                        .overlay { Circle().strokeBorder(Tone.strongLine) }
                        .padding(3)
                        .overlay { if color == now { Circle().strokeBorder(.tint, lineWidth: 2) } }
                        .frame(width: 26, height: 26)
                }
                .buttonStyle(.plain)
                .help(color)
                .accessibilityLabel(color)
                .accessibilityAddTraits(color == now ? .isSelected : [])
            }
            ColorPicker("Another color", selection: Binding(
                get: { RGB(hex: now).color }, set: { viewer.move(knob, to: .string(RGB($0).hex)) }), supportsOpacity: false)
                .labelsHidden()
        }
    }
}
