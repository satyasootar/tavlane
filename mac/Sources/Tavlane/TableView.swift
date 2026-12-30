import AppKit
import TavlaneCore
import SwiftUI

/// The Table: a row a task, a column a property, all values changed in their cells by keyboard or mouse.
struct TableLayoutView: View {
    let model: AppModel
    @AppStorage(SettingKey.density) private var density: CardDensity = .comfortable
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    @AppStorage(SettingKey.doneDisplay) private var doneDisplay: DoneDisplay = .collapsed

    private var tasks: [TaskItem] {
        guard let project = model.selectedProject else { return [] }
        let lanes = model.lanes.filter { $0.status != .done || doneDisplay != .hidden }
        let places = Dictionary(uniqueKeysWithValues: lanes.enumerated().map { ($0.element.id, $0.offset) })
        let shown = lanes.flatMap { model.visibleTasks(in: $0, doneCutoff: doneWindow.cutoffMillis) }
        return Spreadsheet.sort(
            shown, by: model.sheet(of: project.id).sort, laneIndex: { places[$0.laneId] ?? 0 },
            moduleName: { model.module(of: $0)?.name }, labelNames: { model.labels(of: $0).map(\.name).joined(separator: ", ") })
    }

    var body: some View {
        let tasks = tasks
        let late = tasks.count(where: { $0.status != .done && $0.dueDate.map(Day.isOverdue) == true })
        VStack(spacing: 0) {
            if let project = model.selectedProject {
                Sheet(
                    model: model, projectID: project.id, tasks: tasks, choices: model.sheet(of: project.id),
                    rowHeight: density == .compact ? 30 : 36, revision: model.storeRevision, selected: model.selectedTaskID)
                    .id(project.id)
            }
            HStack(spacing: 16) {
                Text(tasks.count == 1 ? "1 task" : "\(tasks.count) tasks")
                if late > 0 { Text("\(late) late").foregroundStyle(Tone.late) }
                Spacer()
                Text("Return edits")
                Text("Space opens")
            }
            .font(Typo.small)
            .foregroundStyle(Tone.text2)
            .padding(.horizontal, 16)
            .frame(height: 34)
            .background(Tone.sunk)
            .overlay(alignment: .top) { Rectangle().fill(Tone.line).frame(height: 1) }
        }
    }
}

extension AppModel {
    func sheet(of projectID: String) -> SheetChoices {
        _ = sheetRevision
        return SheetChoices(projectID, in: defaults)
    }

    func changeSheet(of projectID: String, _ change: (inout SheetChoices) -> Void) {
        var choices = SheetChoices(projectID, in: defaults)
        let before = choices
        change(&choices)
        guard choices != before else { return }
        choices.save(projectID, in: defaults)
        sheetRevision += 1
    }

    /// Everything a task's menu does, for AppKit's own views.
    func taskMenu(_ task: TaskItem) -> NSMenu {
        let menu = NSMenu()
        func add(_ title: String, _ run: @escaping () -> Void) { menu.addItem(PickItem(title, run: run)) }
        add("Open") { [self] in selectedTaskID = task.id }
        add("Open full page") { [self] in openFull(task) }
        menu.addItem(.separator())
        for (title, property) in [
            ("Status", TaskProperty.status), ("Priority", .priority), ("Label", .label), ("Module", .module), ("Due date", .due), ("Type", .kind),
        ] {
            let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
            item.submenu = pickMenu(property, projectID: task.projectId, now: PickedNow([task], property)) { [self] in put($0, on: [task.id]) }
            menu.addItem(item)
        }
        menu.addItem(.separator())
        add("Copy ID") { [self] in copy(identifier(of: task), says: "\(identifier(of: task)) copied") }
        add("Archive") { [self] in archiveTasks([task.id]) }
        add("Delete…") { [self] in requestDelete(task) }
        return menu
    }
}

private struct Sheet: NSViewRepresentable {
    let model: AppModel
    let projectID: String
    let tasks: [TaskItem]
    let choices: SheetChoices
    let rowHeight: CGFloat
    let revision: UInt64
    let selected: String?

    func makeCoordinator() -> SheetController { SheetController(model: model, projectID: projectID) }

    func makeNSView(context: Context) -> SheetFrame { context.coordinator.frame }

    func updateNSView(_ view: SheetFrame, context: Context) {
        context.coordinator.show(tasks, choices: choices, rowHeight: rowHeight)
    }

    static func dismantleNSView(_ view: SheetFrame, coordinator: SheetController) { coordinator.end() }
}

/// The two halves of the Table, the first column and the others, with the plus at the header's end.
final class SheetFrame: NSView {
    let title = NSScrollView()
    let rest = NSScrollView()
    let plus = NSButton(image: NSImage(systemSymbolName: "plus", accessibilityDescription: "Columns") ?? NSImage(), target: nil, action: nil)
    /// The widths of the columns on the right, and the least the first one gets.
    var restWidth: CGFloat = 0
    var leastTitle: CGFloat = 280
    private static let plusWidth: CGFloat = 32

    override var isFlipped: Bool { true }

    override func layout() {
        super.layout()
        let room = bounds.width - Self.plusWidth
        let wide = max(leastTitle, room - restWidth)
        // On a narrow page the first column still leaves room to see the others move.
        let width = min(wide, max(160, room - 160))
        title.frame = NSRect(x: 0, y: 0, width: width, height: bounds.height)
        rest.frame = NSRect(x: width, y: 0, width: max(0, bounds.width - width), height: bounds.height)
        plus.frame = NSRect(x: bounds.width - Self.plusWidth, y: 0, width: Self.plusWidth, height: 34)
        (title.documentView as? NSTableView)?.tableColumns.first?.width = width
    }

    override func draw(_ dirtyRect: NSRect) {
        NSColor(Tone.page).setFill()
        bounds.fill()
    }
}

/// A table that hands its keys and presses to the Table's controller.
private final class SheetTable: NSTableView {
    weak var sheet: SheetController?

    override func keyDown(with event: NSEvent) {
        if sheet?.key(event) != true { super.keyDown(with: event) }
    }

    override func mouseDown(with event: NSEvent) {
        window?.makeFirstResponder(self)
        let point = convert(event.locationInWindow, from: nil)
        let (row, column) = (row(at: point), column(at: point))
        guard row >= 0, column >= 0 else { return }
        sheet?.press(row, tableColumns[column].identifier, event)
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        sheet?.menu(row: row(at: convert(event.locationInWindow, from: nil)))
    }

    override func becomeFirstResponder() -> Bool {
        defer { sheet?.keyboardCame() }
        return super.becomeFirstResponder()
    }

    override func resignFirstResponder() -> Bool {
        defer { sheet?.placeEdge() }
        return super.resignFirstResponder()
    }

    @objc func copy(_ sender: Any?) { sheet?.copyCells() }
    @objc func paste(_ sender: Any?) { sheet?.pasteCells() }
}

private final class SheetHeader: NSTableHeaderView {
    weak var sheet: SheetController?

    override func menu(for event: NSEvent) -> NSMenu? {
        let index = column(at: convert(event.locationInWindow, from: nil))
        guard index >= 0, let table = tableView else { return nil }
        return sheet?.headerMenu(table.tableColumns[index].identifier)
    }
}

private final class SheetHeaderCell: NSTableHeaderCell {
    var sort: SheetSort?
    var column = SheetColumn.title

    override func draw(withFrame frame: NSRect, in view: NSView) {
        NSColor(Tone.sunk).setFill()
        frame.fill()
        SheetDraw.lines(frame)
        var text = frame.insetBy(dx: 10, dy: 0)
        if column == .title { text = text.offsetBy(dx: 14, dy: 0) }
        if let sort, sort.column == column {
            let arrow = NSImage(systemSymbolName: sort.isDescending ? "arrow.down" : "arrow.up", accessibilityDescription: nil)?
                .withSymbolConfiguration(.init(pointSize: 9, weight: .semibold).applying(.init(paletteColors: [NSColor(Tone.text2)])))
            arrow?.draw(in: NSRect(x: frame.maxX - 20, y: frame.midY - 5, width: 10, height: 10))
            text.size.width -= 16
        }
        SheetDraw.text(column.name, in: text, color: NSColor(Tone.text2), font: .systemFont(ofSize: 12, weight: .semibold))
    }
}

private enum SheetDraw {
    /// A line below and one at the right.
    static func lines(_ frame: NSRect) {
        NSColor(Tone.line).setFill()
        NSRect(x: frame.minX, y: frame.maxY - 1, width: frame.width, height: 1).fill()
        NSRect(x: frame.maxX - 1, y: frame.minY, width: 1, height: frame.height).fill()
    }

    static func text(_ text: String, in frame: NSRect, color: NSColor, font: NSFont) {
        let style = NSMutableParagraphStyle()
        style.lineBreakMode = .byTruncatingTail
        let line = NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: color, .paragraphStyle: style])
        let height = ceil(font.ascender - font.descender + font.leading)
        line.draw(in: NSRect(x: frame.minX, y: frame.midY - height / 2, width: max(0, frame.width), height: height))
    }
}

/// One cell, drawn in one piece and handed on as rows scroll.
private final class SheetCell: NSView {
    struct Look: Equatable {
        var text = ""
        var id = ""
        var idWidth: CGFloat = 0
        var symbol: String?
        var color: NSColor = .clear
        var dot: String?
        var isFaint = false
        var isLoud = false
        var isMedium = false
        var isCode = false
        var spoken = ""
    }

    var look = Look() {
        didSet {
            guard look != oldValue else { return }
            needsDisplay = true
            setAccessibilityLabel(look.spoken)
        }
    }

    override var isFlipped: Bool { true }
    override func isAccessibilityElement() -> Bool { true }
    override func accessibilityRole() -> NSAccessibility.Role? { .staticText }

    override func draw(_ dirtyRect: NSRect) {
        SheetDraw.lines(bounds)
        var frame = bounds.insetBy(dx: 10, dy: 0)
        if !look.id.isEmpty {
            frame = NSRect(x: 24, y: 0, width: max(0, bounds.width - 32), height: bounds.height)
            SheetDraw.text(
                look.id, in: NSRect(x: 24, y: 0, width: look.idWidth, height: bounds.height), color: NSColor(Tone.text3),
                font: .monospacedDigitSystemFont(ofSize: 12, weight: .regular))
            frame.origin.x += look.idWidth
            frame.size.width = max(0, frame.width - look.idWidth)
        }
        if let symbol = look.symbol {
            PickIcon.symbol(symbol, look.color)?.draw(in: NSRect(x: frame.minX, y: frame.midY - 6.5, width: 13, height: 13))
            frame = NSRect(x: frame.minX + 20, y: 0, width: frame.width - 20, height: frame.height)
        } else if let dot = look.dot {
            NSColor(Palette.color(dot)).setFill()
            NSBezierPath(ovalIn: NSRect(x: frame.minX, y: frame.midY - 3.5, width: 7, height: 7)).fill()
            frame = NSRect(x: frame.minX + 13, y: 0, width: frame.width - 13, height: frame.height)
        }
        let color = look.isLoud ? look.color : NSColor(look.isFaint ? Tone.text3 : Tone.text)
        let weight: NSFont.Weight = look.isLoud ? .semibold : look.isMedium ? .medium : .regular
        SheetDraw.text(
            look.text, in: frame, color: color,
            font: look.isCode ? .monospacedSystemFont(ofSize: 12, weight: .regular) : .systemFont(ofSize: 13, weight: weight))
    }
}

private final class SheetRow: NSTableRowView {
    var isChosen = false { didSet { if isChosen != oldValue { needsDisplay = true } } }

    override func drawBackground(in dirtyRect: NSRect) {
        guard isChosen else { return }
        NSColor(Tone.selected).setFill()
        bounds.fill()
    }
}

/// The edge of the active cell: one view that moves, so no row is drawn again for it.
private final class SheetEdge: NSView {
    var color = NSColor.controlAccentColor { didSet { needsDisplay = true } }

    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func draw(_ dirtyRect: NSRect) {
        color.setStroke()
        let path = NSBezierPath(roundedRect: bounds.insetBy(dx: 1, dy: 1), xRadius: 2, yRadius: 2)
        path.lineWidth = 2
        path.stroke()
    }
}

/// What the Table does: which cell is active, its editor, and every key.
final class SheetController: NSObject, NSTableViewDataSource, NSTableViewDelegate, NSTextFieldDelegate {
    let model: AppModel
    let projectID: String
    let frame = SheetFrame()
    private let titleTable = SheetTable()
    private let restTable = SheetTable()
    private let edge = SheetEdge()
    private let field = NSTextField()
    private var tasks: [TaskItem] = []
    private var choices: SheetChoices
    private var lanes: [String: Lane] = [:]
    private var idWidth: CGFloat = 52
    /// The cell with the keyboard. A row under the last task is New task.
    private var row = 0
    private var column = SheetColumn.title
    /// Rows chosen with Shift, from here to `row`.
    private var anchor: Int?
    private var isEditing = false
    /// Changes that came while a cell was being edited.
    private var waiting: (() -> Void)?
    private var isPlacingColumns = false
    private var observers: [NSObjectProtocol] = []

    init(model: AppModel, projectID: String) {
        self.model = model
        self.projectID = projectID
        choices = SheetChoices(projectID, in: model.defaults)
        super.init()
        for (table, scroller) in [(titleTable, frame.title), (restTable, frame.rest)] {
            let header = SheetHeader(frame: NSRect(x: 0, y: 0, width: 100, height: 34))
            header.sheet = self
            table.sheet = self
            table.headerView = header
            table.style = .plain
            table.intercellSpacing = .zero
            table.selectionHighlightStyle = .none
            table.backgroundColor = NSColor(Tone.page)
            table.focusRingType = .none
            table.columnAutoresizingStyle = .noColumnAutoresizing
            table.allowsColumnReordering = table === restTable
            table.dataSource = self
            table.delegate = self
            table.setAccessibilityLabel("Tasks")
            scroller.documentView = table
            scroller.drawsBackground = false
            scroller.borderType = .noBorder
            scroller.autohidesScrollers = true
            scroller.contentView.postsBoundsChangedNotifications = true
            frame.addSubview(scroller)
        }
        frame.rest.hasVerticalScroller = true
        frame.rest.hasHorizontalScroller = true
        titleTable.addTableColumn(tableColumn(.title))
        titleTable.allowsColumnResizing = false
        frame.plus.isBordered = false
        frame.plus.contentTintColor = NSColor(Tone.text2)
        frame.plus.toolTip = "Columns"
        frame.plus.target = self
        frame.plus.action = #selector(showColumns)
        frame.addSubview(frame.plus)
        field.isBordered = false
        field.drawsBackground = true
        field.backgroundColor = NSColor(Tone.raised)
        field.textColor = NSColor(Tone.text)
        field.font = .systemFont(ofSize: 13, weight: .medium)
        field.focusRingType = .none
        field.usesSingleLineMode = true
        field.cell?.isScrollable = true
        field.delegate = self
        for (from, to) in [(frame.title, frame.rest), (frame.rest, frame.title)] {
            observers.append(NotificationCenter.default.addObserver(
                forName: NSView.boundsDidChangeNotification, object: from.contentView, queue: .main
            ) { [weak from, weak to] _ in
                MainActor.assumeIsolated {
                    guard let from, let to else { return }
                    let y = from.contentView.bounds.minY
                    guard to.contentView.bounds.minY != y else { return }
                    to.contentView.scroll(to: NSPoint(x: to.contentView.bounds.minX, y: y))
                    to.reflectScrolledClipView(to.contentView)
                }
            })
        }
        placeColumns()
    }

    func end() {
        observers.forEach(NotificationCenter.default.removeObserver)
        observers = []
    }

    // MARK: What it shows

    func show(_ tasks: [TaskItem], choices: SheetChoices, rowHeight: CGFloat) {
        if isEditing {
            waiting = { [weak self] in self?.show(tasks, choices: choices, rowHeight: rowHeight) }
            return
        }
        let active = task(at: row)?.id
        let didMove = self.tasks.map(\.id) != tasks.map(\.id)
        self.tasks = tasks
        lanes = Dictionary(uniqueKeysWithValues: model.lanes.map { ($0.id, $0) })
        let digits = tasks.map(\.number).max().map { "\($0)".count } ?? 1
        idWidth = CGFloat((model.selectedProject?.key.count ?? 3) + 1 + digits) * 7.6 + 10
        if self.choices != choices {
            self.choices = choices
            placeColumns()
        }
        for table in [titleTable, restTable] where table.rowHeight != rowHeight { table.rowHeight = rowHeight }
        // The active cell stays with its task through a sort or somebody else's change.
        if didMove, let active, let index = tasks.firstIndex(where: { $0.id == active }) { row = index }
        if didMove { anchor = nil }
        row = min(row, tasks.count)
        titleTable.reloadData()
        restTable.reloadData()
        placeEdge()
    }

    private func tableColumn(_ column: SheetColumn) -> NSTableColumn {
        let made = NSTableColumn(identifier: .init(column.rawValue))
        let cell = SheetHeaderCell(textCell: column.name)
        cell.column = column
        made.headerCell = cell
        made.minWidth = Spreadsheet.widths.lowerBound
        made.maxWidth = column == .title ? 4000 : Spreadsheet.widths.upperBound
        return made
    }

    private func placeColumns() {
        isPlacingColumns = true
        defer { isPlacingColumns = false }
        let shown = choices.shown
        if restTable.tableColumns.map(\.identifier.rawValue) != shown.map(\.rawValue) {
            restTable.tableColumns.forEach(restTable.removeTableColumn)
            shown.forEach { restTable.addTableColumn(tableColumn($0)) }
        }
        for made in restTable.tableColumns {
            guard let column = SheetColumn(rawValue: made.identifier.rawValue) else { continue }
            made.width = choices.widths[column] ?? column.defaultWidth
        }
        for made in titleTable.tableColumns + restTable.tableColumns { (made.headerCell as? SheetHeaderCell)?.sort = choices.sort }
        titleTable.headerView?.needsDisplay = true
        restTable.headerView?.needsDisplay = true
        frame.restWidth = restTable.tableColumns.reduce(0) { $0 + $1.width }
        frame.leastTitle = choices.widths[.title] ?? SheetColumn.title.defaultWidth
        frame.needsLayout = true
        if column != .title && !shown.contains(column) { column = .title }
    }

    private func task(at row: Int) -> TaskItem? { tasks.indices.contains(row) ? tasks[row] : nil }

    func numberOfRows(in tableView: NSTableView) -> Int { tasks.count + 1 }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        guard let column = tableColumn.flatMap({ SheetColumn(rawValue: $0.identifier.rawValue) }) else { return nil }
        let name = NSUserInterfaceItemIdentifier("cell")
        let cell = tableView.makeView(withIdentifier: name, owner: nil) as? SheetCell ?? SheetCell()
        cell.identifier = name
        cell.look = look(of: column, row)
        return cell
    }

    func tableView(_ tableView: NSTableView, rowViewForRow row: Int) -> NSTableRowView? {
        let name = NSUserInterfaceItemIdentifier("row")
        let view = tableView.makeView(withIdentifier: name, owner: nil) as? SheetRow ?? SheetRow()
        view.identifier = name
        view.isChosen = isChosen(row)
        return view
    }

    private func words(_ column: SheetColumn, _ task: TaskItem) -> String {
        Spreadsheet.text(
            column, task, lane: lanes[task.laneId]?.name ?? "", module: model.module(of: task)?.name,
            labels: model.labels(of: task).map(\.name))
    }

    private func look(of column: SheetColumn, _ row: Int) -> SheetCell.Look {
        var look = SheetCell.Look()
        guard let task = task(at: row) else {
            if column == .title { (look.text, look.isFaint, look.spoken) = ("       New task", true, "New task") }
            return look
        }
        look.text = words(column, task)
        switch column {
        case .title:
            look.id = model.identifier(of: task)
            look.idWidth = idWidth
            look.isMedium = task.status != .done
            look.isFaint = task.status == .done
        case .status:
            if let lane = lanes[task.laneId] {
                look.symbol = lane.status.symbol
                look.color = NSColor(model.isLater(lane) ? Tone.review : lane.status.color)
            }
        case .priority:
            if task.priority == .noPriority { (look.text, look.isFaint) = ("None", true) } else {
                look.symbol = task.priority == .urgent ? "exclamationmark.square.fill" : "cellularbars"
                look.color = NSColor(task.priority == .urgent ? Tone.late : Tone.text2)
            }
        case .type:
            look.symbol = task.kind.symbol
            look.color = NSColor(task.kind.color)
        case .labels:
            look.dot = model.labels(of: task).first?.color
        case .due:
            look.text = task.dueDate.map(Day.label(for:)) ?? ""
            let tone = DueTone(task)
            (look.isLoud, look.color) = (tone.isLoud, NSColor(tone.color))
        case .start: look.text = task.startDate.map(Day.label(for:)) ?? ""
        case .created: look.text = Day.label(for: look.text)
        case .completed: look.text = look.text.isEmpty ? "" : Day.label(for: look.text)
        case .commit:
            look.isCode = true
            let day = task.commitDate.map { Day.label(for: String($0.prefix(10))) }
            look.text = ([Spreadsheet.shortCommit(task.commitId)] + (day.map { [$0] } ?? [])).joined(separator: " · ")
        case .module: break
        }
        look.spoken = "\(column.name), \(look.text.isEmpty ? "empty" : look.text), \(model.identifier(of: task))"
        return look
    }

    // MARK: The header

    func tableView(_ tableView: NSTableView, didClick tableColumn: NSTableColumn) {
        guard let column = SheetColumn(rawValue: tableColumn.identifier.rawValue) else { return }
        model.changeSheet(of: projectID) { $0.sort = Spreadsheet.nextSort($0.sort, column) }
    }

    func tableViewColumnDidResize(_ notification: Notification) {
        guard !isPlacingColumns, let made = notification.userInfo?["NSTableColumn"] as? NSTableColumn,
              let column = SheetColumn(rawValue: made.identifier.rawValue), column != .title else { return }
        frame.restWidth = restTable.tableColumns.reduce(0) { $0 + $1.width }
        frame.needsLayout = true
        placeEdge()
        let width = made.width
        choices.widths[column] = width
        model.changeSheet(of: projectID) { $0.widths[column] = width }
    }

    func tableViewColumnDidMove(_ notification: Notification) {
        guard !isPlacingColumns else { return }
        let shown = restTable.tableColumns.compactMap { SheetColumn(rawValue: $0.identifier.rawValue) }
        choices.order = shown + choices.order.filter { !shown.contains($0) }
        let order = choices.order
        model.changeSheet(of: projectID) { $0.order = order }
        placeEdge()
    }

    func tableView(_ tableView: NSTableView, sizeToFitWidthOfColumn index: Int) -> CGFloat {
        guard let column = SheetColumn(rawValue: tableView.tableColumns[index].identifier.rawValue) else { return 110 }
        let visible = tableView.rows(in: tableView.visibleRect)
        let font = NSFont.systemFont(ofSize: 13, weight: .medium)
        let texts = (visible.location..<visible.location + visible.length).map { look(of: column, $0).text } + [column.name + "   "]
        let widest = texts.map { ($0 as NSString).size(withAttributes: [.font: font]).width }.max() ?? 0
        return Double(widest + 44).clamped(to: Spreadsheet.widths)
    }

    func headerMenu(_ id: NSUserInterfaceItemIdentifier) -> NSMenu? {
        guard let column = SheetColumn(rawValue: id.rawValue) else { return nil }
        let menu = NSMenu()
        func sort(_ title: String, _ sort: SheetSort?) {
            menu.addItem(PickItem(title, isOn: choices.sort == sort) { [self] in model.changeSheet(of: projectID) { $0.sort = sort } })
        }
        sort("Sort up", SheetSort(column: column, isDescending: false))
        sort("Sort down", SheetSort(column: column, isDescending: true))
        sort("Board order", nil)
        guard column != .title else { return menu }
        menu.addItem(.separator())
        menu.addItem(PickItem("Fit to the text") { [self] in
            guard let index = restTable.tableColumns.firstIndex(where: { $0.identifier == id }) else { return }
            restTable.tableColumns[index].width = tableView(restTable, sizeToFitWidthOfColumn: index)
        })
        menu.addItem(PickItem("Hide column") { [self] in model.changeSheet(of: projectID) { $0.hidden.insert(column) } })
        return menu
    }

    @objc private func showColumns() {
        let menu = NSMenu()
        for column in Spreadsheet.columns {
            let isHidden = choices.hidden.contains(column)
            menu.addItem(PickItem(column.name, isOn: !isHidden) { [self] in
                model.changeSheet(of: projectID) { if isHidden { $0.hidden.remove(column) } else { $0.hidden.insert(column) } }
            })
        }
        menu.show(under: frame.plus)
    }

    // MARK: The active cell

    private var chosenRows: ClosedRange<Int>? {
        anchor.map { min($0, row)...max($0, row) }
    }

    private func isChosen(_ row: Int) -> Bool {
        chosenRows?.contains(row) == true || (task(at: row)?.id == model.selectedTaskID && model.selectedTaskID != nil)
    }

    private func place(of column: SheetColumn) -> (NSTableView, Int)? {
        if column == .title { return (titleTable, 0) }
        return restTable.tableColumns.firstIndex { $0.identifier.rawValue == column.rawValue }.map { (restTable, $0) }
    }

    func keyboardCame() {
        placeEdge()
        model.focusedTaskID = task(at: row)?.id
    }

    /// Puts the edge on the active cell: in 80 ms to a neighbour, at once otherwise.
    func placeEdge(glides: Bool = false) {
        guard let (table, index) = place(of: column), table.numberOfRows > row else { return edge.removeFromSuperview() }
        let to = table.frameOfCell(atColumn: index, row: row)
        let isHere = edge.superview === table
        if !isHere { table.addSubview(edge, positioned: .above, relativeTo: nil) }
        edge.color = Accent.current
        let responder = table.window?.firstResponder
        edge.isHidden = !(isEditing || responder === titleTable || responder === restTable)
        if glides && isHere && Motion.isOn {
            NSAnimationContext.runAnimationGroup { context in
                context.duration = 0.08
                edge.animator().frame = to
            }
        } else {
            edge.frame = to
        }
    }

    private func go(row to: Int, column next: SheetColumn, extends: Bool = false) {
        let before = (row, column)
        let had = chosenRows
        if extends { anchor = anchor ?? row } else { anchor = nil }
        row = min(max(to, 0), tasks.count)
        column = next
        if had != chosenRows {
            for table in [titleTable, restTable] {
                table.enumerateAvailableRowViews { view, index in (view as? SheetRow)?.isChosen = isChosen(index) }
            }
        }
        guard let (table, index) = place(of: column) else { return }
        table.scrollRowToVisible(row)
        table.scrollColumnToVisible(index)
        if table.window?.firstResponder !== table { table.window?.makeFirstResponder(table) }
        let isNear = abs(before.0 - row) <= 1 && (before.0 == row || before.1 == column)
        placeEdge(glides: isNear)
        model.focusedTaskID = task(at: row)?.id
        AppModel.announce(look(of: column, row).spoken)
    }

    private func step(_ by: Int) {
        let all = [SheetColumn.title] + choices.shown
        let index = (all.firstIndex(of: column) ?? 0) + by
        go(row: row, column: all[min(max(index, 0), all.count - 1)])
    }

    func press(_ row: Int, _ id: NSUserInterfaceItemIdentifier, _ event: NSEvent) {
        guard let pressed = SheetColumn(rawValue: id.rawValue) else { return }
        finishEditing(saves: true)
        let isActive = row == self.row && pressed == column && !edge.isHidden && edge.superview != nil
        if event.modifierFlags.contains(.shift) { return go(row: row, column: pressed, extends: true) }
        go(row: row, column: pressed)
        if event.clickCount == 2, pressed == .title, let task = task(at: row) { return model.openFull(task) }
        if isActive || task(at: row) == nil { edit() }
    }

    func menu(row: Int) -> NSMenu? {
        guard let task = task(at: row) else { return nil }
        go(row: row, column: column)
        return model.taskMenu(task)
    }

    func key(_ event: NSEvent) -> Bool {
        let flags = event.modifierFlags.intersection([.command, .control, .option])
        guard flags.isEmpty else { return false }
        let shift = event.modifierFlags.contains(.shift)
        let page = max(1, Int((restTable.enclosingScrollView?.contentView.bounds.height ?? 400) / restTable.rowHeight) - 2)
        guard let special = event.specialKey else { return typed(event) }
        switch special {
        case .upArrow: go(row: row - 1, column: column, extends: shift)
        case .downArrow: go(row: row + 1, column: column, extends: shift)
        case .leftArrow, .backTab: step(-1)
        case .rightArrow: step(1)
        case .tab: step(shift ? -1 : 1)
        case .home: go(row: 0, column: column, extends: shift)
        case .end: go(row: tasks.count - 1, column: column, extends: shift)
        case .pageUp: go(row: row - page, column: column, extends: shift)
        case .pageDown: go(row: row + page, column: column, extends: shift)
        case .carriageReturn, .enter, .newline, .f2: edit()
        case .delete, .deleteForward, .backspace: empty()
        default: return typed(event)
        }
        return true
    }

    private func typed(_ event: NSEvent) -> Bool {
        guard let text = event.characters, let first = text.unicodeScalars.first else { return false }
        if first.value == 27 {
            if anchor != nil { go(row: row, column: column) } else { model.selectedTaskID = nil }
        } else if text == " " {
            guard let task = task(at: row) else { return false }
            model.selectedTaskID = model.selectedTaskID == task.id ? nil : task.id
        } else if first.value >= 32, first.value < 0xF700 {
            edit(typed: text)
        } else {
            return false
        }
        return true
    }

    // MARK: Editing

    private func edit(typed: String? = nil) {
        guard column.isEditable else { return NSSound.beep() }
        guard let (table, index) = place(of: column) else { return }
        guard let task = task(at: row) else {
            if column == .title { startField(typed ?? "", selects: false, in: table, index) }
            return
        }
        let property: TaskProperty? = switch column {
        case .status: .status
        case .priority: .priority
        case .labels: .label
        case .module: .module
        case .type: .kind
        case .due: typed == nil ? .due : nil
        case .start: typed == nil ? .start : nil
        default: nil
        }
        guard let property else {
            return startField(typed ?? words(column, task), selects: typed == nil, in: table, index)
        }
        let menu = model.pickMenu(property, projectID: projectID, now: PickedNow([task], property)) { [self] value in
            model.put(value, on: [task.id], start: property == .start)
            if property != .label { go(row: row + 1, column: column) }
        }
        let cell = table.frameOfCell(atColumn: index, row: row)
        menu.minimumWidth = 168
        menu.popUp(positioning: nil, at: NSPoint(x: cell.minX, y: cell.maxY + 2), in: table)
    }

    private func startField(_ text: String, selects: Bool, in table: NSTableView, _ index: Int) {
        isEditing = true
        var cell = table.frameOfCell(atColumn: index, row: row)
        // The id stays beside the title that is edited.
        let indent: CGFloat = column == .title ? 22 + (task(at: row) == nil ? 0 : idWidth) : 8
        cell = NSRect(x: cell.minX + indent, y: cell.midY - 9, width: cell.width - indent - 6, height: 18)
        field.frame = cell
        field.stringValue = text
        field.placeholderString = task(at: row) == nil ? "Task title" : ""
        table.addSubview(field, positioned: .above, relativeTo: nil)
        table.window?.makeFirstResponder(field)
        if let editor = field.currentEditor() {
            editor.selectedRange = selects ? NSRange(location: 0, length: (text as NSString).length) : NSRange(location: (text as NSString).length, length: 0)
        }
        placeEdge()
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy command: Selector) -> Bool {
        switch command {
        case #selector(NSResponder.insertNewline(_:)):
            let isNew = task(at: row) == nil
            guard finishEditing(saves: true) else { return true }
            go(row: isNew ? tasks.count : row + 1, column: column)
            if isNew { edit() }
        case #selector(NSResponder.insertTab(_:)):
            if finishEditing(saves: true) { step(1) }
        case #selector(NSResponder.insertBacktab(_:)):
            if finishEditing(saves: true) { step(-1) }
        case #selector(NSResponder.cancelOperation(_:)):
            finishEditing(saves: false)
            go(row: row, column: column)
        default: return false
        }
        return true
    }

    func controlTextDidEndEditing(_ notification: Notification) { finishEditing(saves: true) }

    /// Closes the field. False when what was typed doesn't fit; the message says why and the field stays.
    @discardableResult
    private func finishEditing(saves: Bool) -> Bool {
        guard isEditing else { return true }
        let text = field.stringValue
        let edited = task(at: row)
        if saves {
            if let edited {
                if text != words(column, edited), !save([(edited, column, text)]) { return false }
            } else if !text.trimmingCharacters(in: .whitespaces).isEmpty,
                      let lane = model.lanes.first(where: { $0.status == .todo }) ?? model.lanes.first {
                model.addTask(titled: text, in: lane)
            }
        }
        isEditing = false
        field.removeFromSuperview()
        let next = waiting
        waiting = nil
        next?()
        placeEdge()
        return true
    }

    /// The chosen rows, or the one with the active cell.
    private var workedOn: [TaskItem] {
        (chosenRows ?? row...row).compactMap(task(at:))
    }

    private func empty() {
        guard ![.title, .status, .type].contains(column), column.isEditable else { return NSSound.beep() }
        save(workedOn.map { ($0, column, "") })
    }

    /// Reads each text for its column. The first that doesn't fit is named and nothing is saved; the rest
    /// is one save with one Undo.
    @discardableResult
    private func save(_ cells: [(task: TaskItem, column: SheetColumn, text: String)]) -> Bool {
        var new: [String: [String: Any]] = [:]
        var old: [String: [String: Any]] = [:]
        func edit(_ column: SheetColumn, _ text: String) throws -> (field: String, value: Any) {
            try Spreadsheet.edit(
                column, text, lanes: model.lanes.map(\.name), labels: model.labels.map(\.name), modules: model.modules.map(\.name))
        }
        for cell in cells {
            let id = model.identifier(of: cell.task)
            do {
                let change = try edit(cell.column, cell.text)
                new[id, default: ["id": id]][change.field] = change.value
                if let back = try? edit(cell.column, words(cell.column, cell.task)) { old[id, default: ["id": id]][back.field] = back.value }
            } catch {
                let reason = (error as? SheetRefusal)?.reason ?? error.userMessage
                model.toasts.show(Toast(id: "sheet-refused", title: "Nothing was changed", text: "\(id): \(reason).", look: .error, stays: 6))
                return false
            }
        }
        guard !new.isEmpty else { return true }
        let edits = new.keys.sorted().compactMap { new[$0] }
        let before = old.keys.sorted().compactMap { old[$0] }
        guard model.attempt({ try model.store.run("update_tasks", ["tasks": edits]) }) != nil else { return false }
        model.reloadTasks()
        if cells.count > 1 {
            model.happened("tasks-changed", new.count == 1 ? "1 task changed" : "\(new.count) tasks changed") { [model] in
                model.attempt { try model.store.run("update_tasks", ["tasks": before]) }
                model.reloadTasks()
            }
        }
        return true
    }

    /// The cell, or the chosen rows whole, as tab-separated text.
    func copyCells() {
        let tasks = workedOn
        guard !tasks.isEmpty else { return }
        let columns = anchor == nil ? [column] : [.title] + choices.shown
        let text = tasks.map { task in columns.map { words($0, task) }.joined(separator: "\t") }.joined(separator: "\n")
        model.copy(text, says: anchor == nil ? "Copied" : tasks.count == 1 ? "1 task copied" : "\(tasks.count) tasks copied")
    }

    /// A block from the active cell on, or one value into that column of every chosen row.
    func pasteCells() {
        guard let text = NSPasteboard.general.string(forType: .string) else { return }
        let block = Spreadsheet.block(text)
        if block.count == 1, block[0].count == 1 {
            save(workedOn.map { ($0, column, block[0][0]) })
            return
        }
        let all = [SheetColumn.title] + choices.shown
        let first = all.firstIndex(of: column) ?? 0
        let top = chosenRows?.lowerBound ?? row
        var cells: [(task: TaskItem, column: SheetColumn, text: String)] = []
        for (down, line) in block.enumerated() {
            guard let task = task(at: top + down) else { break }
            for (across, text) in line.enumerated() where all.indices.contains(first + across) {
                cells.append((task, all[first + across], text))
            }
        }
        save(cells)
    }
}
