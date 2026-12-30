import AppKit
import SwiftUI
import TavlaneCore

/// Design: the project's pages, one at a time, with its bar, its tools, and its comments around the sheet
/// (`DesignSheet`), which draws and edits.
struct DesignPage: View {
    let model: AppModel
    let project: Project
    @ViewState private var showsPages = false

    private var pages: CanvasModel { model.canvases }

    var body: some View {
        let board = pages.open
        VStack(spacing: 0) {
            bar(board)
            HStack(spacing: 0) {
                ZStack(alignment: .topLeading) {
                    SheetHost(sheet: pages.sheet, revision: model.storeRevision, page: pages.openID, going: pages.going)
                    if board?.nodes.isEmpty != false { empty }
                    SheetTools(sheet: pages.sheet)
                    ChoiceBar(model: model, sheet: pages.sheet)
                    DropPages(sheet: pages.sheet, pages: pages.pages(project))
                }
                .clipped()
                if pages.showsComments, board != nil {
                    Rectangle().fill(Tone.line).frame(width: 1)
                    DesignComments(model: model, sheet: pages.sheet)
                }
            }
        }
        .onAppear { pages.enter(project) }
        .onChange(of: model.storeRevision) { pages.enter(project) }
        .onChange(of: project.id) { pages.enter(project) }
    }

    private func bar(_ board: CanvasBoard?) -> some View {
        let (editor, sheet) = (pages.editor, pages.sheet)
        return HStack(spacing: 4) {
            Button { showsPages = true } label: {
                HStack(spacing: 8) {
                    Text("\(pages.pages(project).count)")
                        .font(Typo.small).foregroundStyle(Tone.text2)
                        .frame(minWidth: 20, minHeight: 18)
                        .surface(Tone.sunk, edge: Tone.line, corner: 4)
                    Text(board?.name ?? "Design").font(Typo.textStrong).lineLimit(1)
                    Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(Tone.text2)
                }
            }
            .control(.quiet)
            .help("Pages")
            .onGeometryChange(for: CGRect.self) { $0.frame(in: .named("design-bar")) } action: { place in
                // In the sheet's own points: the bar is 48 above it.
                sheet.pageButton = place.offsetBy(dx: 0, dy: -48)
            }
            .appKitPopover(isPresented: $showsPages, arrowEdge: .bottom) {
                PageMenu(model: model, project: project) { showsPages = false }
            }
            if let board { Text(board.id).font(Typo.small).foregroundStyle(Tone.text3).textSelection(.enabled) }
            Spacer(minLength: 8)
            Button { sheet.step(back: true) } label: { Image(systemName: "arrow.uturn.backward") }
                .iconControl(editor.undoName.map { "Undo \($0.lowercased()) (⌘Z)" } ?? "Undo (⌘Z)")
                .disabled(editor.undoName == nil)
            Button { sheet.step(back: false) } label: { Image(systemName: "arrow.uturn.forward") }
                .iconControl(editor.redoName.map { "Redo \($0.lowercased()) (⇧⌘Z)" } ?? "Redo (⇧⌘Z)")
                .disabled(editor.redoName == nil)
            if let board {
                Button { withAnimation(Motion.panelIn) { pages.showsComments.toggle() } } label: {
                    Label { Text("Comments \(Text("\(board.openComments)").foregroundStyle(Tone.text3))") } icon: { Image(systemName: "bubble") }
                }
                .control(.quiet, isOn: pages.showsComments)
                .help("Comments on this page")
                Menu { more(board) } label: { Image(systemName: "ellipsis") }
                    .menuControl(.quiet, icon: true)
                    .help("More")
                HandOffButton(model: model, request: HandOffRequest(id: board.id)).padding(.leading, 6)
            }
        }
        .coordinateSpace(.named("design-bar"))
        .pageBar()
    }

    @ViewBuilder
    private func more(_ board: CanvasBoard) -> some View {
        if !board.nodes.isEmpty {
            Button("Copy as Mermaid", systemImage: "doc.on.doc") { pages.sheet.copyMermaid("") }
            Button("Save as a Picture", systemImage: "photo") { pages.sheet.savePicture() }
        }
        Menu("Link to a Task", systemImage: "link") {
            ForEach(model.tasksToLink, id: \.id) { task in
                Button("\(model.identifier(of: task)) \(task.title)") {
                    guard model.createItemLink(sourceItemID: task.id, kind: .evidence, targetItemID: nil, targetRef: board.id) else { return }
                    model.happened("canvas-linked", "Linked to \(model.identifier(of: task))")
                }
            }
        }
        Divider()
        Button("Archive", systemImage: "archivebox") { model.archivePage(board.id, board.name) }
    }

    private var empty: some View {
        VStack(spacing: 6) {
            Image(systemName: "point.3.connected.trianglepath.dotted").font(.system(size: 24)).foregroundStyle(Tone.text3).padding(.bottom, 6)
            Text("Nothing drawn yet").font(Typo.strong)
            Text("A diagram explains it. A prototype shows it.").foregroundStyle(Tone.text2)
            HStack(spacing: 8) {
                Button("Prototype", systemImage: "macwindow") { model.isAddingPrototype = true }.control(.primary)
                Button("Flow diagram", systemImage: "arrow.triangle.branch") { pages.sheet.addDiagram(isER: false) }.control()
                Button("ER diagram", systemImage: "tablecells") { pages.sheet.addDiagram(isER: true) }.control()
                Button("Copy instructions", systemImage: "doc.on.doc") {
                    model.copy(DesignRequest.any(project, page: pages.openID), says: "Instructions copied")
                }
                .control(.quiet)
            }
            .padding(.top, 10)
        }
        .font(Typo.text)
        .padding(.bottom, 70)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

/// The kept sheet in the page that shows now.
private struct SheetHost: NSViewRepresentable {
    let sheet: DesignSheet
    /// What a change of draws it again.
    let revision: UInt64
    let page: String?
    let going: [String]?

    func makeNSView(context: Context) -> NSView { NSView() }

    func updateNSView(_ host: NSView, context: Context) {
        if sheet.view.superview !== host {
            sheet.view.removeFromSuperview()
            sheet.view.frame = host.bounds
            sheet.view.autoresizingMask = [.width, .height]
            host.addSubview(sheet.view)
        }
        // After this update: it writes what other views read.
        Task { sheet.fill() }
    }
}

/// The tools at the bottom and the zoom at their right.
private struct SheetTools: View {
    let sheet: DesignSheet
    @ViewState private var isAdding = false

    var body: some View {
        ZStack {
            VStack(spacing: 10) {
                if sheet.tool != .select {
                    Text(sheet.arrowFrom != nil ? "Now choose where the arrow ends" : sheet.tool.tip)
                        .font(Typo.small)
                        .padding(.horizontal, 10)
                        .frame(height: 28)
                        .overlaySurface(corner: 6)
                        .allowsHitTesting(false)
                }
                HStack(spacing: 2) {
                    ForEach(SheetTool.allCases, id: \.self) { tool in
                        Button { sheet.pick(tool, held: NSApp.currentEvent?.clickCount == 2) } label: { Image(systemName: tool.symbol) }
                            .iconControl("\(tool.name) (\(tool.key.uppercased()))", isOn: sheet.tool == tool)
                    }
                    Button { sheet.pickImage() } label: { Image(systemName: "photo") }.iconControl("Image (I)")
                    Rectangle().fill(Tone.line).frame(width: 1, height: 20).padding(.horizontal, 4)
                    Button("Add", systemImage: "plus") { isAdding = true }
                        .control(.quiet)
                        .help("Add a prototype, a diagram, or a note")
                        .appKitPopover(isPresented: $isAdding, arrowEdge: .top) { AddMenu(sheet: sheet) { isAdding = false } }
                }
                .padding(5)
                .overlaySurface(corner: 10)
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottom)
            HStack(spacing: 0) {
                Button { sheet.zoom(by: 1 / CanvasView.step) } label: { Image(systemName: "minus") }.iconControl("Zoom out (-)")
                Menu {
                    Button("Fit") { sheet.fit() }
                    Divider()
                    ForEach([50, 100, 200], id: \.self) { percent in
                        Button("\(percent)%") { sheet.zoom(by: CGFloat(percent) / 100 / sheet.scale) }
                    }
                } label: { Text("\(Int((sheet.scale * 100).rounded()))%").font(Typo.small).monospacedDigit().frame(minWidth: 34) }
                    .menuControl(.quiet)
                    .help("Zoom level")
                Button { sheet.zoom(by: CanvasView.step) } label: { Image(systemName: "plus") }.iconControl("Zoom in (+)")
            }
            .padding(5)
            .overlaySurface(corner: 10)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
        }
        .padding(20)
    }
}

private struct AddMenu: View {
    let sheet: DesignSheet
    let close: () -> Void

    var body: some View {
        VStack(spacing: 0) {
            row("macwindow", "Prototype", "A working page made from HTML") { sheet.model.isAddingPrototype = true }
            row("arrow.triangle.branch", "Flow diagram", "Steps, choices and arrows") { sheet.addDiagram(isER: false) }
            row("tablecells", "ER diagram", "Tables, keys and how they relate") { sheet.addDiagram(isER: true) }
            row("note.text", "Note", "A thought next to the work") { sheet.add("text", shape: "note") }
        }
        .padding(6)
        .frame(width: 300)
    }

    private func row(_ symbol: String, _ title: String, _ about: String, _ run: @escaping () -> Void) -> some View {
        Button {
            close()
            run()
        } label: {
            HStack(spacing: 11) {
                Image(systemName: symbol).font(.system(size: 15)).foregroundStyle(Tone.text2)
                    .frame(width: 36, height: 36)
                    .surface(Tone.sunk, edge: Tone.line, corner: 8)
                VStack(alignment: .leading, spacing: 1) {
                    Text(title).font(Typo.textStrong)
                    Text(about).font(Typo.small).foregroundStyle(Tone.text2)
                }
                Spacer(minLength: 0)
            }
            .padding(6)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}

/// The pages under a frame that is dragged to one, and its name beside the pointer.
private struct DropPages: View {
    let sheet: DesignSheet
    let pages: [CanvasInfo]

    var body: some View {
        if let p = sheet.overPages {
            let place = sheet.dropMenu
            VStack(spacing: 0) {
                ForEach(pages) { page in
                    HStack {
                        Text(page.name).lineLimit(1)
                        Spacer()
                        Text("\(page.items ?? page.nodes)").font(Typo.small).foregroundStyle(Tone.text3)
                        Image(systemName: "checkmark").opacity(page.id == sheet.pages.openID ? 1 : 0)
                    }
                    .padding(.horizontal, 10)
                    .frame(height: DesignSheet.dropRow)
                    .background(sheet.pageUnder == page.id ? Tone.selected : .clear, in: RoundedRectangle(cornerRadius: 6))
                }
            }
            .padding(6)
            .frame(width: place.width)
            .overlaySurface(corner: 10)
            .offset(x: place.minX, y: place.minY)
            .allowsHitTesting(false)
            Text(sheet.carried)
                .font(Typo.small)
                .padding(.horizontal, 10)
                .frame(height: 28)
                .overlaySurface(corner: 6)
                .offset(x: p.x + 12, y: p.y + 12)
                .allowsHitTesting(false)
        }
    }
}

/// The project's pages: a click opens one, a double click renames it, a drag puts it in another place, a
/// right-click has the rest.
private struct PageMenu: View {
    let model: AppModel
    let project: Project
    let close: () -> Void
    @ViewState private var renaming: String?
    @ViewState private var name = ""
    @FocusState private var isNaming: Bool

    private var pages: CanvasModel { model.canvases }

    var body: some View {
        let all = pages.pages(project)
        VStack(alignment: .leading, spacing: 0) {
            ScrollView {
                VStack(spacing: 0) {
                    ForEach(Array(all.enumerated()), id: \.element.id) { index, page in row(page, index, all.count) }
                }
            }
            .frame(maxHeight: 440)
            .fixedSize(horizontal: false, vertical: true)
            if !all.isEmpty { Rectangle().fill(Tone.line).frame(height: 1).padding(.vertical, 6) }
            command("New page", "plus") { pages.create(project) }
            command("Archived pages", "archivebox") { model.archiveProjectID = project.id }
        }
        .padding(6)
        .frame(width: 280)
    }

    @ViewBuilder
    private func row(_ page: CanvasInfo, _ index: Int, _ count: Int) -> some View {
        if renaming == page.id {
            TextField("Name", text: $name)
                .textFieldStyle(.plain)
                .focused($isNaming)
                .padding(.horizontal, 10)
                .frame(height: 32)
                .fieldFrame(isFocused: true)
                .onSubmit { save(page) }
                .onExitCommand { renaming = nil }
                .onChange(of: isNaming) { if !isNaming { save(page) } }
        } else {
            HStack(spacing: 9) {
                Text(page.name).lineLimit(1)
                Spacer(minLength: 4)
                Text("\(page.items ?? page.nodes)").font(Typo.small).foregroundStyle(Tone.text3)
                Image(systemName: "checkmark").font(.system(size: 11, weight: .semibold)).opacity(page.id == pages.openID ? 1 : 0)
            }
            .modifier(MenuRow())
            .help(page.counts)
            .onTapGesture(count: 2) { rename(page) }
            .simultaneousGesture(TapGesture().onEnded { pages.openID = page.id })
            .draggable("page:\(page.id)")
            .dropDestination(for: String.self) { dropped, _ in
                guard let id = dropped.first, id.hasPrefix("page:") else { return false }
                return pages.movePage(String(id.dropFirst(5)), to: index)
            }
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(page.id == pages.openID ? [.isButton, .isSelected] : .isButton)
            .accessibilityAction { pages.openID = page.id }
            .contextMenu {
                Button("Rename") { rename(page) }
                Button("Duplicate") { pages.duplicate(page.id) }
                Button("Hand Off…") {
                    close()
                    model.handingOff = HandOffRequest(id: page.id)
                }
                if index > 0 { Button("Move Up") { pages.movePage(page.id, to: index - 1) } }
                if index < count - 1 { Button("Move Down") { pages.movePage(page.id, to: index + 1) } }
                Divider()
                Button("Archive") { model.archivePage(page.id, page.name) }
            }
        }
    }

    private func rename(_ page: CanvasInfo) {
        name = page.name
        renaming = page.id
        isNaming = true
    }

    private func save(_ page: CanvasInfo) {
        guard renaming == page.id else { return }
        renaming = nil
        if name != page.name { pages.rename(page.id, name) }
    }

    private func command(_ title: String, _ symbol: String, _ run: @escaping () -> Void) -> some View {
        Button {
            close()
            run()
        } label: { Label(title, systemImage: symbol).frame(maxWidth: .infinity, alignment: .leading).modifier(MenuRow()) }
            .buttonStyle(.plain)
    }
}

/// A line of a popover's list, 32 pt, filled under the pointer.
struct MenuRow: ViewModifier {
    @ViewState private var isHovered = false

    func body(content: Content) -> some View {
        content
            .font(Typo.text)
            .padding(.horizontal, 10)
            .frame(height: 32)
            .background(isHovered ? Tone.hover : .clear, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
            .contentShape(Rectangle())
            .onHover { isHovered = $0 }
    }
}

// MARK: Comments

private struct DesignComments: View {
    let model: AppModel
    let sheet: DesignSheet
    @ViewState private var text = ""
    @ViewState private var showsResolved = false
    @FocusState private var isWriting: Bool

    private var pages: CanvasModel { sheet.pages }

    var body: some View {
        let comments = pages.comments
        let board = sheet.board
        let (open, done) = (comments.filter { !$0.resolved }, comments.filter(\.resolved))
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text("Comments").font(Typo.strong)
                Spacer()
                Button { withAnimation(Motion.panelOut) { pages.showsComments = false } } label: { Image(systemName: "xmark") }.iconControl("Close comments")
            }
            TextField(about, text: $text, axis: .vertical)
                .textFieldStyle(.plain)
                .lineLimit(2...8)
                .focused($isWriting)
                .padding(8)
                .fieldFrame(isFocused: isWriting)
                .onKeyPress(keys: [.return]) { press in
                    // Shift+Return is a new line.
                    if press.modifiers.contains(.shift) { return .ignored }
                    add()
                    return .handled
                }
            Button { add() } label: { Text("Add comment").frame(maxWidth: .infinity) }.control()
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 2) {
                    if open.isEmpty { Text("No open comments on this page.").foregroundStyle(Tone.text3).padding(.vertical, 6) }
                    ForEach(open) { line($0, board) }
                    if !done.isEmpty {
                        Button(showsResolved ? "Hide resolved" : "Show \(done.count) resolved") { showsResolved.toggle() }.control(.quiet)
                        if showsResolved { ForEach(done) { line($0, board) } }
                    }
                }
            }
        }
        .font(Typo.text)
        .padding(16)
        .frame(width: 300)
        .transition(.panel)
        .onAppear { isWriting = true }
        .onChange(of: pages.spot) { if pages.spot != nil { isWriting = true } }
    }

    /// What the next comment is on, in words.
    private var about: String {
        if pages.spot != nil { return "Comment on the spot you picked" }
        guard let node = sheet.editor.only else { return "Comment on this page" }
        return node.line.isEmpty ? "Comment on this \(node.kindName.lowercased())" : "Comment on \(node.short())"
    }

    private func add() {
        guard pages.addComment(text.trimmingCharacters(in: .whitespacesAndNewlines), on: sheet.editor.only?.id ?? "", spot: pages.spot) else { return }
        text = ""
        pages.spot = nil
    }

    /// A comment: what it is on, who wrote it and when, and its words. A click brings what it is on into view.
    private func line(_ comment: CanvasComment, _ board: CanvasBoard) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 6) {
                Text("\(board.place(comment)), \(comment.author.isEmpty ? "You" : comment.author), \(TaskHistory.ago(comment.createdAt))")
                    .font(Typo.small).foregroundStyle(Tone.text2).lineLimit(1)
                Spacer(minLength: 0)
                Button(comment.resolved ? "Reopen" : "Resolve") {
                    if pages.resolve(comment.id, reopen: comment.resolved), !comment.resolved {
                        model.happened("canvas-resolved", "Comment resolved") { [pages] in pages.resolve(comment.id, reopen: true) }
                    }
                }
                .control(.quiet)
                .controlSize(.small)
            }
            Text(comment.text).foregroundStyle(comment.resolved ? Tone.text2 : Tone.text).textSelection(.enabled)
            if !comment.reply.isEmpty { Text(comment.reply).foregroundStyle(Tone.text3) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(8)
        .contentShape(Rectangle())
        .onTapGesture { sheet.show(comment) }
        .accessibilityAction(named: "Show what it is on") { sheet.show(comment) }
    }
}

// MARK: What is chosen

/// The bar beside what is chosen: a frame's, an arrow's, or that of shapes.
private struct ChoiceBar: View {
    let model: AppModel
    let sheet: DesignSheet
    @ViewState private var size = CGSize.zero
    @ViewState private var room = CGSize.zero

    private var editor: CanvasEditor { sheet.editor }

    var body: some View {
        ZStack(alignment: .topLeading) {
            Color.clear.allowsHitTesting(false).onGeometryChange(for: CGSize.self) { $0.size } action: { room = $0 }
            if let beside = sheet.beside {
                HStack(spacing: 2) { content }
                    .padding(5)
                    .overlaySurface(corner: 10)
                    .fixedSize()
                    .onGeometryChange(for: CGSize.self) { $0.size } action: { size = $0 }
                    .offset(place(beside))
                    .transition(.opacity)
            }
        }
    }

    /// Past the arrows that add the next step; over a frame its name comes first.
    private func place(_ box: CGRect) -> CGSize {
        let nodes = editor.selected
        let (isFrame, isOne) = (nodes.contains(where: \.isFrame), nodes.count == 1)
        let steps = isOne && nodes[0].hasNext
        let under = box.maxY + (steps ? DesignSheet.nextAway + 18 : 8)
        let over = box.minY - size.height - (isFrame ? 30 : steps ? DesignSheet.nextAway + 20 : 10)
        let last = room.height - 66 - size.height
        let y = isFrame && isOne ? (under <= last ? under : over) : (over >= 8 ? over : under)
        return CGSize(
            width: min(max(box.midX - size.width / 2, 8), max(room.width - size.width - 8, 8)), height: min(max(y, 8), max(last, 8)))
    }

    @ViewBuilder
    private var content: some View {
        let nodes = editor.selected
        if nodes.count == 1, nodes[0].isFrame {
            frame(nodes[0])
        } else if let arrow = editor.arrow {
            colors(arrow.color)
            ArrowTools(sheet: sheet, arrow: arrow)
            delete("Delete (⌫)")
        } else {
            if nodes.allSatisfy({ $0.kind != "prototype" && $0.kind != "image" }) {
                colors(nodes.allSatisfy { $0.color == nodes.first?.color } ? nodes.first?.color : nil)
            }
            ShapeTools(model: model, sheet: sheet, nodes: nodes)
            duplicate
            delete("Delete (⌫)")
        }
    }

    @ViewBuilder
    private func frame(_ node: CanvasNode) -> some View {
        let isPrototype = node.kind == "prototype"
        Button(isPrototype ? "Open" : "Edit", systemImage: isPrototype ? "play" : "pencil") { sheet.open(node) }.control(.quiet).help("Return")
        icon("Comment", "bubble") { sheet.comment(nil) }
        duplicate
        icon("Hand off", "paperplane") { sheet.handOff(node) }
        delete(isPrototype ? "Remove from page (⌫)" : "Delete (⌫)")
    }

    /// Five colors, the chosen one ringed: what it changes is a shape's edge, an arrow's line, a note's paper.
    @ViewBuilder
    private func colors(_ now: String?) -> some View {
        ForEach([("", "Gray"), ("blue", "Blue"), ("teal", "Teal"), ("orange", "Orange"), ("purple", "Violet")], id: \.0) { token, name in
            Button { act { $0.setColor(token) } } label: {
                Circle().fill(token.isEmpty ? Tone.strongLine : Palette.color(token)).frame(width: 14, height: 14)
                    .padding(3)
                    .overlay { if now == token { Circle().strokeBorder(.tint, lineWidth: 2) } }
            }
            .iconControl(name)
            .accessibilityAddTraits(now == token ? .isSelected : [])
        }
        Rectangle().fill(Tone.line).frame(width: 1, height: 20).padding(.horizontal, 4)
    }

    private var duplicate: some View { icon("Duplicate (⌘D)", "plus.square.on.square") { act { $0.duplicate() } } }
    private func delete(_ help: String) -> some View { icon(help, "trash") { act { $0.delete() } } }

    private func icon(_ help: String, _ symbol: String, _ run: @escaping () -> Void) -> some View {
        Button(action: run) { Image(systemName: symbol) }.iconControl(help)
    }

    private func act(_ change: (CanvasEditor) -> Bool) {
        sheet.view.focus()
        sheet.edit(change)
    }
}

extension DesignSheet {
    /// Opens the comments: about what is chosen, or about a spot.
    func comment(_ spot: CGPoint?) {
        pages.spot = spot.map { CGPoint(x: $0.x.rounded(), y: $0.y.rounded()) }
        pages.showsComments = true
    }

    /// Brings what a comment is on into view and chooses it.
    func show(_ comment: CanvasComment) {
        pages.spot = nil
        let board = board
        if let node = board.node(comment.on) {
            choose(node)
            show(node.box)
        } else if let p = board.marker(comment) {
            show(CGRect(origin: p, size: .zero))
        } else {
            fit()
        }
    }

    func handOff(_ node: CanvasNode) {
        model.handingOff = node.kind == "prototype" ? HandOffRequest(id: node.prototype) : HandOffRequest(id: pages.openID ?? "", group: node.id)
    }

    func copyMermaid(_ group: String) {
        guard let page = pages.openID,
              let text: String = model.attempt({ try model.store.canvas("canvas_mermaid", ["canvas": page, "group": group]) }) else { return }
        // One Mermaid text is a flowchart or an ER diagram: a page with both goes out as its flowchart.
        let without = group.isEmpty && !text.hasPrefix("erDiagram") && board.nodes.contains { $0.kind == "table" }
        model.copy(text, says: without ? "Mermaid text copied, without the tables" : "Mermaid text copied")
    }

    func savePicture() {
        guard let data = view.png() else { return }
        let panel = NSSavePanel()
        panel.allowedContentTypes = [.png]
        panel.nameFieldStringValue = board.name.replacingOccurrences(of: "/", with: "-") + ".png"
        guard panel.runModal() == .OK, let file = panel.url, model.attempt({ try data.write(to: file) }) != nil else { return }
        model.happened("canvas-picture", "Picture saved", buttons: [
            ToastButton(title: "Show") { NSWorkspace.shared.activateFileViewerSelecting([file]) },
        ])
    }

    /// The menu of what is under the pointer.
    func menu(at screen: CGPoint) -> NSMenu {
        let spot = choose(at: screen)
        let menu = NSMenu()
        func add(_ title: String, _ symbol: String, _ run: @escaping () -> Void) {
            menu.addItem(PickItem(title, image: PickIcon.symbol(symbol), run: run))
        }
        let chosen = editor.selected
        guard !chosen.isEmpty else {
            add("Paste", "doc.on.clipboard") { [self] in paste(at: spot) }
            if pages.openID != nil { add("Comment here", "bubble") { [self] in comment(spot) } }
            menu.addItem(.separator())
            add("Add prototype…", "macwindow") { [model] in model.isAddingPrototype = true }
            add("Fit", "arrow.up.left.and.arrow.down.right") { [self] in fit() }
            return menu
        }
        if let only = editor.only {
            switch only.kind {
            case "image": break
            case "prototype", "task": add("Open", "play") { [self] in open(only) }
            case "group": add("Edit", "pencil") { [self] in open(only) }
            default: add("Edit text", "pencil") { [self] in open(only) }
            }
            if only.kind == "group" { add("Rename", "textformat") { [self] in beginText(only.id) } }
            add("Comment", "bubble") { [self] in comment(nil) }
        }
        add("Duplicate", "plus.square.on.square") { [self] in edit { $0.duplicate() } }
        if let only = editor.only, only.isFrame { add("Hand off…", "paperplane") { [self] in handOff(only) } }
        if let only = editor.only, only.kind == "group" { add("Copy as Mermaid", "doc.on.doc") { [self] in copyMermaid(only.id) } }
        // A shape inside a diagram belongs to it: what goes to another page is a frame, or a loose node.
        if level.isEmpty {
            let others = (model.selectedProject.map(pages.pages) ?? []).filter { $0.id != pages.openID }
            if !others.isEmpty {
                let item = NSMenuItem(title: "Move to page", action: nil, keyEquivalent: "")
                item.image = PickIcon.symbol("arrow.right.square")
                let to = NSMenu()
                for page in others { to.addItem(PickItem(page.name) { [self] in moveTo(page.id) }) }
                item.submenu = to
                menu.addItem(item)
            }
            add("Cut", "scissors") { [self] in cut() }
        }
        if chosen.contains(where: { $0.kind == "group" }) { add("Ungroup", "square.dashed") { [self] in edit { $0.ungroup() } } }
        menu.addItem(.separator())
        add(chosen.count == 1 && chosen[0].kind == "prototype" ? "Remove from page" : "Delete", "trash") { [self] in delete() }
        return menu
    }
}

extension AppModel {
    /// Open tasks first; what a page or a shape can be linked to.
    // ponytail: the first 200, a system menu; a list with a search field when a project outgrows it.
    var tasksToLink: [TaskItem] {
        Array((tasks.filter { $0.status != .done } + tasks.filter { $0.status == .done }).prefix(200))
    }

    func archivePage(_ page: String, _ name: String) {
        guard let project = selectedProject, canvases.archive(page) else { return }
        canvases.enter(project)
        happened("canvas-archived", "\(name) is archived") { [canvases] in
            if canvases.archive(page, false) { canvases.openID = page }
        }
    }
}

// MARK: Add prototype

/// A prototype as the store has it.
nonisolated struct PrototypeInfo: Decodable, Identifiable {
    let id: String
    let number: Int
    let name: String
    let state: String
}

/// Add prototype (⌘6): choose one of the project's, the ones on no page first; copy a request for the AI that
/// makes one; or take a folder or the HTML on the clipboard.
struct AddPrototypeSheet: View {
    let model: AppModel
    let project: Project
    @ViewState private var all: [PrototypeInfo] = []
    @ViewState private var placed: Set<String> = []
    @ViewState private var problem = ""

    private var sheet: DesignSheet { model.canvases.sheet }

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("Add prototype").font(Typo.subtitle)
                Spacer()
                Button(action: close) { Image(systemName: "xmark") }.iconControl("Close (Escape)").keyboardShortcut(.cancelAction)
            }
            Text("In this project").font(Typo.small).foregroundStyle(Tone.text3)
            if all.isEmpty {
                Text("No prototypes yet. Ask your AI for one, or bring a page you have.").foregroundStyle(Tone.text2)
            } else {
                ScrollView {
                    VStack(spacing: 0) {
                        ForEach(all) { one in
                            Button {
                                close()
                                sheet.addPrototype("\(project.key)-P\(one.number)")
                            } label: {
                                HStack(spacing: 9) {
                                    Image(systemName: "macwindow").foregroundStyle(Tone.text2)
                                    Text(one.name).lineLimit(1)
                                    Spacer()
                                    Text(placed.contains(one.id) ? "On a page" : "Not on a page").font(Typo.small).foregroundStyle(Tone.text3)
                                    Text(one.state == "approved" ? "Approved" : one.state == "review" ? "In review" : "Draft")
                                        .font(Typo.small).foregroundStyle(Tone.text2)
                                }
                                .modifier(MenuRow())
                            }
                            .buttonStyle(.plain)
                        }
                    }
                }
                .frame(maxHeight: 228)
                .fixedSize(horizontal: false, vertical: true)
            }
            Rectangle().fill(Tone.line).frame(height: 1)
            HStack(spacing: 8) {
                Button("Copy a request for your AI", systemImage: "doc.on.doc") {
                    close()
                    model.copy(DesignRequest.prototype(project, page: model.canvases.openID),
                               says: "Request copied. Paste it into your AI, and say what it should show.")
                }
                .control(.primary)
                Button("Choose a folder", systemImage: "folder") {
                    let panel = NSOpenPanel()
                    (panel.canChooseDirectories, panel.canChooseFiles) = (true, false)
                    panel.message = "A folder with index.html"
                    guard panel.runModal() == .OK, let folder = panel.url else { return }
                    close()
                    sheet.takeFiles([folder])
                }
                .control()
                Button("Paste HTML", systemImage: "chevron.left.forwardslash.chevron.right") {
                    let text = NSPasteboard.general.string(forType: .string) ?? ""
                    guard CanvasEdits.isHTML(text) else {
                        problem = "There is no HTML page on the clipboard. Copy all of one, from its first line, and try again."
                        return
                    }
                    close()
                    sheet.takeText(text)
                }
                .control()
            }
            if !problem.isEmpty { Text(problem).font(Typo.small).foregroundStyle(Tone.late) }
        }
        .font(Typo.text)
        .padding(16)
        .frame(width: 520)
        .background(Tone.raised)
        .onAppear {
            placed = model.canvases.placed(project)
            let found: [PrototypeInfo] = model.attempt { try model.store.call("prototypes", ["project_id": project.id, "archived": false]) } ?? []
            all = found.filter { !placed.contains($0.id) } + found.filter { placed.contains($0.id) }
        }
    }

    private func close() { model.isAddingPrototype = false }
}
