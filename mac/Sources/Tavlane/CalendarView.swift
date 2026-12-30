import AppKit
import TavlaneCore
import SwiftUI

/// A task on its way to another day: grabbed at one of its days, or by one end.
struct CalendarDrag: Codable, Transferable {
    enum Part: String, Codable { case whole, start, due }

    let id: String
    let part: Part
    let grabbed: String?

    static var transferRepresentation: some TransferRepresentation {
        CodableRepresentation(contentType: .data)
    }
}

/// The Calendar: a month, or a week, of whole weeks, with the open tasks without a date at the right.
struct CalendarLayoutView: View {
    let model: AppModel
    @AppStorage(SettingKey.calendarLayout) private var layout: CalendarLayout = .month
    @AppStorage(SettingKey.calendarFirstDay) private var firstDaySetting = ""
    @AppStorage(SettingKey.calendarNoDateFolded) private var isFolded = false
    @AppStorage(SettingKey.doneDisplay) private var doneDisplay: DoneDisplay = .collapsed
    @ViewState private var anchor = Gantt.calendar.startOfDay(for: Day.now())
    /// The day the keyboard is on.
    @ViewState private var cursor = Gantt.calendar.startOfDay(for: Day.now())
    @ViewState private var addingOn: Date?
    @ViewState private var listedDay: Date?
    /// A narrow page folds the list until it is opened, which isn't kept.
    @ViewState private var isNarrow = false
    @ViewState private var isOpenedHere = false
    @FocusState private var hasKeyboard: Bool

    var body: some View {
        let firstDay = CalendarPlanner.firstDay(firstDaySetting)
        let tasks = model.lanes.filter { $0.status != .done || doneDisplay != .hidden }.flatMap { model.visibleTasks(in: $0) }
        let plan = CalendarPlanner.plan(tasks, anchor: anchor, layout: layout, firstDay: firstDay)
        let title = CalendarPlanner.title(anchor, layout, firstDay: firstDay)
        VStack(spacing: 0) {
            HStack(spacing: 4) {
                Text(title).font(.system(size: 18, weight: .semibold))
                Spacer()
                Button { step(-1) } label: { Image(systemName: "chevron.left") }
                    .iconControl(layout == .month ? "Previous month" : "Previous week")
                Button("Today") { show(Gantt.calendar.startOfDay(for: Day.now())) }.control()
                Button { step(1) } label: { Image(systemName: "chevron.right") }
                    .iconControl(layout == .month ? "Next month" : "Next week")
            }
            .padding(.horizontal, 16)
            .frame(height: 52)
            HStack(spacing: 0) {
                VStack(spacing: 0) {
                    HStack(spacing: 0) {
                        ForEach(plan.weeks[0].days, id: \.self) { day in
                            Text(day.formatted(.dateTime.weekday(.abbreviated)))
                                .font(Typo.small)
                                .foregroundStyle(Tone.text3)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.leading, 10)
                        }
                    }
                    .frame(height: 28)
                    .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
                    grid(plan)
                        .modifier(PageEnter(value: title))
                }
                NoDateColumn(
                    model: model, tasks: plan.unscheduled, isFolded: isNarrow ? !isOpenedHere : isFolded,
                    fold: { if isNarrow { isOpenedHere = !$0 } else { isFolded = $0 } }, drop: { take($0, on: nil) })
            }
        }
        .focusable()
        .focusEffectDisabled()
        .focused($hasKeyboard)
        .onKeyPress(phases: [.down, .repeat]) { key($0, plan) }
        .onExitCommand { model.selectedTaskID = nil }
        .onGeometryChange(for: Bool.self) { $0.size.width < 900 } action: { isNarrow = $0 }
    }

    private func grid(_ plan: CalendarPlan) -> some View {
        GeometryReader { geometry in
            let count = CGFloat(plan.weeks.count)
            let height = max(98, geometry.size.height / count)
            ScrollView(.vertical) {
                VStack(spacing: 0) {
                    ForEach(plan.weeks) { week in
                        WeekRow(
                            model: model, week: week, size: CGSize(width: geometry.size.width, height: height),
                            month: layout == .month ? Gantt.calendar.component(.month, from: anchor) : nil,
                            cursor: hasKeyboard ? cursor : nil, addingOn: $addingOn, listedDay: $listedDay,
                            drop: { take($0, on: $1) }, press: { hasKeyboard = true; cursor = $0 })
                    }
                }
            }
            .scrollDisabled(height * count <= geometry.size.height + 1)
        }
    }

    // MARK: What it does

    private func show(_ day: Date) {
        cursor = day
        anchor = day
    }

    private func step(_ by: Int) {
        show(CalendarPlanner.step(anchor, layout, by: by))
    }

    @discardableResult
    private func take(_ items: [CalendarDrag], on day: Date?) -> Bool {
        guard let drag = items.first, let task = model.findTask(byID: drag.id) else { return false }
        guard let day else {
            guard task.dueDate != nil else { return false }
            model.setDates(of: task, to: (task.startDate, ""))
            return true
        }
        withAnimation(Motion.makeRoom) {
            switch drag.part {
            case .whole: model.setDates(of: task, to: CalendarPlanner.drop(task, grabbed: Day.date(from: drag.grabbed), on: day))
            case .start: model.setDates(of: task, to: CalendarPlanner.resize(task, start: true, to: day))
            case .due: model.setDates(of: task, to: CalendarPlanner.resize(task, start: false, to: day))
            }
        }
        return true
    }

    private func key(_ press: KeyPress, _ plan: CalendarPlan) -> KeyPress.Result {
        guard press.modifiers.isDisjoint(with: [.command, .control]) else { return .ignored }
        let days: Int? = switch press.key {
        case .leftArrow: -1
        case .rightArrow: 1
        case .upArrow: -7
        case .downArrow: 7
        default: nil
        }
        let week = plan.weeks.first { $0.days.contains(cursor) }
        let tasks = week.flatMap { week in week.days.firstIndex(of: cursor).map(week.on) } ?? []
        if let days {
            if press.modifiers.contains(.option) {
                guard let task = model.selectedTask ?? tasks.first, let due = Day.date(from: task.dueDate) else { return .ignored }
                take([CalendarDrag(id: task.id, part: .whole, grabbed: task.dueDate)], on: Gantt.day(due, plus: days))
            }
            cursor = Gantt.day(cursor, plus: days)
            if cursor < plan.from || cursor > plan.to || (layout == .month && !Gantt.calendar.isDate(cursor, equalTo: anchor, toGranularity: .month)) {
                anchor = cursor
            }
            AppModel.announce(cursor.formatted(date: .complete, time: .omitted))
            return .handled
        }
        switch press.key {
        case .pageUp: step(-1)
        case .pageDown: step(1)
        case .home: show(Gantt.calendar.startOfDay(for: Day.now()))
        case .return:
            if tasks.count == 1 { model.selectedTaskID = tasks[0].id } else if !tasks.isEmpty { listedDay = cursor }
        default:
            guard press.characters.lowercased() == "n" else { return .ignored }
            addingOn = cursor
        }
        return .handled
    }
}

/// One week: its days, the bars over them, and each day's own tasks under the bars.
private struct WeekRow: View {
    let model: AppModel
    let week: CalendarWeek
    let size: CGSize
    /// The month on show; days of other months are written quietly.
    let month: Int?
    let cursor: Date?
    @Binding var addingOn: Date?
    @Binding var listedDay: Date?
    let drop: ([CalendarDrag], Date) -> Bool
    let press: (Date) -> Void

    private static let head: CGFloat = 32
    private static let barHeight: CGFloat = 24
    private static let gap: CGFloat = 3

    var body: some View {
        let width = size.width / 7
        let limit = max(0, Int((size.height - Self.head - 22) / (Self.barHeight + Self.gap)))
        ZStack(alignment: .topLeading) {
            HStack(spacing: 0) {
                ForEach(Array(week.days.enumerated()), id: \.element) { column, day in
                    DayCell(
                        model: model, day: day, weekNumber: column == 0 ? week.number : nil,
                        isOtherMonth: month != nil && Gantt.calendar.component(.month, from: day) != month, isCursor: cursor == day,
                        isAdding: addingOn == day, tasks: week.on(column), top: CGFloat(min(limit, week.barLines(on: column))) * (Self.barHeight + Self.gap),
                        singles: week.singles(column), hiddenBars: week.bars.filter { $0.isRanged && $0.covers(column) && $0.line >= limit }.count,
                        height: size.height, addingOn: $addingOn, listedDay: $listedDay, drop: { drop($0, day) }, press: { press(day) })
                        .frame(width: width, height: size.height)
                }
            }
            ForEach(week.bars.filter { $0.isRanged && $0.line < limit }) { bar in
                RangeBar(model: model, bar: bar, days: week.days, dayWidth: width)
                    .frame(width: CGFloat(bar.span) * width - (bar.startsBefore ? 0 : 5) - (bar.endsAfter ? 0 : 5), height: Self.barHeight)
                    .offset(
                        x: CGFloat(bar.column) * width + (bar.startsBefore ? 0 : 5),
                        y: Self.head + CGFloat(bar.line) * (Self.barHeight + Self.gap))
            }
        }
        .frame(width: size.width, height: size.height, alignment: .topLeading)
    }
}

private struct DayCell: View {
    let model: AppModel
    let day: Date
    let weekNumber: Int?
    let isOtherMonth: Bool
    let isCursor: Bool
    let isAdding: Bool
    let tasks: [TaskItem]
    /// The room the bars take under the day's number.
    let top: CGFloat
    let singles: [TaskItem]
    let hiddenBars: Int
    let height: CGFloat
    @Binding var addingOn: Date?
    @Binding var listedDay: Date?
    let drop: ([CalendarDrag]) -> Bool
    let press: () -> Void
    @ViewState private var isHovered = false
    @ViewState private var isOver = false

    private var isWeekend: Bool { [1, 7].contains(Gantt.calendar.component(.weekday, from: day)) }
    private var isToday: Bool { Day.string(from: day) == Day.today }

    var body: some View {
        // Two lines a title while all of them fit, one where room is short, and "2 more" for the rest.
        let room = height - 32 - top - (isAdding ? 32 : 0)
        let isTall = CGFloat(singles.count) * 43 <= room && hiddenBars == 0
        let fit = isTall ? singles.count : hiddenBars == 0 && CGFloat(singles.count) * 29 <= room ? singles.count : max(0, Int((room - 20) / 29))
        let more = singles.count - min(fit, singles.count) + hiddenBars
        VStack(alignment: .leading, spacing: 3) {
            HStack(spacing: 6) {
                Text(CalendarPlanner.dayLabel(day))
                    .font(Typo.small.weight(isToday ? .semibold : .regular))
                    .foregroundStyle(isToday ? Tone.page : isOtherMonth ? Tone.text3 : Tone.text)
                    .padding(.horizontal, isToday ? 6 : 0)
                    .frame(minWidth: 24, minHeight: 24)
                    .background { if isToday { Capsule().fill(.tint) } }
                if let weekNumber { Text("W\(weekNumber)").font(Typo.small).foregroundStyle(Tone.text3) }
                Spacer(minLength: 0)
                Button { addingOn = day } label: { Image(systemName: "plus") }
                    .iconControl("New task on this day")
                    .controlSize(.small)
                    .opacity(isHovered || isCursor ? 1 : 0)
            }
            .frame(height: 26)
            Color.clear.frame(height: top)
            if isAdding { DayField(model: model, day: day) { addingOn = nil } }
            ForEach(singles.prefix(fit), id: \.id) { DayChip(model: model, task: $0, lines: isTall ? 2 : 1) }
            if more > 0 {
                Button("\(more) more") { listedDay = day }
                    .buttonStyle(.plain)
                    .font(Typo.small)
                    .foregroundStyle(Tone.text2)
                    .padding(.leading, 6)
            }
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 5)
        .padding(.top, 3)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(isOver ? Tone.selected : isWeekend ? Tone.sunk : Tone.page)
        .overlay(alignment: .trailing) { Rectangle().fill(Tone.line).frame(width: 1) }
        .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
        .overlay { if isCursor { RoundedRectangle(cornerRadius: 4).strokeBorder(.tint, lineWidth: 2).padding(1) } }
        .contentShape(Rectangle())
        .onHover { isHovered = $0 }
        .onTapGesture(perform: press)
        .simultaneousGesture(TapGesture(count: 2).onEnded { addingOn = day })
        .dropDestination(for: CalendarDrag.self) { items, _ in drop(items) } isTargeted: { isOver = $0 }
        .appKitPopover(isPresented: Binding(get: { listedDay == day }, set: { if !$0 { listedDay = nil } }), arrowEdge: .trailing) {
            VStack(alignment: .leading, spacing: 4) {
                Text(day.formatted(.dateTime.weekday(.wide).month().day())).font(Typo.strong).padding(.bottom, 4)
                ScrollView {
                    VStack(spacing: 4) {
                        ForEach(tasks, id: \.id) { task in
                            DayChip(model: model, task: task, lines: 2) { listedDay = nil }
                        }
                    }
                }
                .frame(maxHeight: 360)
                .fixedSize(horizontal: false, vertical: true)
            }
            .padding(12)
            .frame(width: 280)
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel("\(day.formatted(date: .complete, time: .omitted)), \(tasks.count) tasks")
    }
}

/// A new task in a day: Return adds and stays, Escape closes.
private struct DayField: View {
    let model: AppModel
    let day: Date
    let close: () -> Void
    @ViewState private var title = ""

    var body: some View {
        PlainTextField(
            placeholder: "Task title", text: $title, focusesOnAppear: true,
            onSubmit: {
                guard let lane = model.lanes.first(where: { $0.status == .todo }) ?? model.lanes.first else { return }
                if model.addTask(titled: title, in: lane, due: Day.string(from: day)) { title = "" }
            },
            onCancel: close, onEndEditing: { if title.isEmpty { close() } })
            .padding(.horizontal, 6)
            .frame(height: 28)
            .fieldFrame(isFocused: true)
    }
}

/// A task on its one day.
private struct DayChip: View {
    let model: AppModel
    let task: TaskItem
    let lines: Int
    var opened: () -> Void = {}
    @ViewState private var isHovered = false

    var body: some View {
        Button {
            model.selectedTaskID = task.id
            opened()
        } label: {
            ChipContent(model: model, task: task, lines: lines, showsID: false)
                .padding(.horizontal, 7)
                .padding(.vertical, 5)
                .frame(maxWidth: .infinity, minHeight: 26, alignment: .leading)
                .surface(Tone.raised, edge: model.selectedTaskID == task.id || isHovered ? Tone.strongLine : Tone.line, corner: 8)
        }
        .buttonStyle(.plain)
        .onHover { isHovered = $0 }
        .contextMenu { TaskMenu(model: model, task: task) }
        .draggable(CalendarDrag(id: task.id, part: .whole, grabbed: task.dueDate))
        .help("\(model.identifier(of: task))  \(task.title)")
    }
}

private struct ChipContent: View {
    let model: AppModel
    let task: TaskItem
    let lines: Int
    let showsID: Bool

    var body: some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            StatusIcon(status: task.status, isLater: model.isLater(task), size: 14)
                .alignmentGuide(.firstTextBaseline) { $0[.bottom] - 2.5 }
            if showsID { Text(model.identifier(of: task)).foregroundStyle(Tone.text3).fixedSize() }
            Text(task.title)
                .lineLimit(lines)
                .foregroundStyle(task.status == .done ? Tone.text3 : task.dueDate.map(Day.isOverdue) == true ? Tone.late : Tone.text)
        }
        .font(Typo.small)
    }
}

/// A task from its start to its due date, on one week. Its ends drag to change one date.
private struct RangeBar: View {
    let model: AppModel
    let bar: CalendarBar
    let days: [Date]
    let dayWidth: CGFloat
    @ViewState private var pointer: CGFloat = 0

    var body: some View {
        let shape = UnevenRoundedRectangle(
            topLeadingRadius: bar.startsBefore ? 0 : 8, bottomLeadingRadius: bar.startsBefore ? 0 : 8,
            bottomTrailingRadius: bar.endsAfter ? 0 : 8, topTrailingRadius: bar.endsAfter ? 0 : 8, style: .continuous)
        ChipContent(model: model, task: bar.task, lines: 1, showsID: CGFloat(bar.span) * dayWidth > 180)
            .padding(.horizontal, 7)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
            .background(Tone.raised, in: shape)
            .overlay { shape.strokeBorder(model.selectedTaskID == bar.task.id ? Tone.strongLine : Tone.line) }
            .contentShape(Rectangle())
            .onTapGesture { model.selectedTaskID = bar.task.id }
            .contextMenu { TaskMenu(model: model, task: bar.task) }
            .onContinuousHover { if case .active(let point) = $0 { pointer = point.x } }
            .draggable(CalendarDrag(id: bar.task.id, part: .whole, grabbed: Day.string(from: grabbed)))
            .overlay(alignment: .leading) { if !bar.startsBefore { grip(.start) } }
            .overlay(alignment: .trailing) { if !bar.endsAfter { grip(.due) } }
            .help("\(model.identifier(of: bar.task))  \(bar.task.title)")
            .accessibilityElement(children: .combine)
            .accessibilityAddTraits(.isButton)
    }

    /// The day under the pointer as the drag begins.
    private var grabbed: Date {
        days[min(max(bar.column + Int(pointer / dayWidth), bar.column), bar.column + bar.span - 1)]
    }

    private func grip(_ part: CalendarDrag.Part) -> some View {
        Color.clear
            .frame(width: 8)
            .contentShape(Rectangle())
            .pointerStyle(.frameResize(position: part == .start ? .leading : .trailing))
            .draggable(CalendarDrag(id: bar.task.id, part: part, grabbed: nil))
    }
}

/// The open tasks without a due date, which drag onto a day; a task dropped here loses its date.
private struct NoDateColumn: View {
    let model: AppModel
    let tasks: [TaskItem]
    let isFolded: Bool
    let fold: (Bool) -> Void
    let drop: ([CalendarDrag]) -> Bool
    @ViewState private var isOver = false

    var body: some View {
        Group {
            if isFolded {
                Button { fold(false) } label: {
                    VStack(spacing: 8) {
                        Image(systemName: "calendar.badge.minus").foregroundStyle(Tone.text2)
                        Text("\(tasks.count)").font(Typo.small).foregroundStyle(Tone.text3)
                        Spacer()
                    }
                    .padding(.top, 12)
                    .frame(width: 40)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Tasks without a date")
                .accessibilityLabel("Show \(tasks.count) tasks without a date")
            } else {
                VStack(alignment: .leading, spacing: 8) {
                    HStack(spacing: 6) {
                        Text("No date").font(Typo.textStrong)
                        Text("\(tasks.count)").font(Typo.small).foregroundStyle(Tone.text3)
                        Spacer()
                        Button { fold(true) } label: { Image(systemName: "chevron.right.2") }
                            .iconControl("Fold")
                            .controlSize(.small)
                    }
                    Text("Drag onto a day to plan it.").font(Typo.small).foregroundStyle(Tone.text2)
                    ScrollView {
                        LazyVStack(spacing: 6) {
                            ForEach(tasks, id: \.id) { DayChip(model: model, task: $0, lines: 2) }
                        }
                    }
                }
                .padding(12)
                .frame(width: 248)
            }
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .background(isOver ? Tone.selected : Tone.page)
        .overlay(alignment: .leading) { Rectangle().fill(Tone.line).frame(width: 1) }
        .dropDestination(for: CalendarDrag.self) { items, _ in drop(items) } isTargeted: { isOver = $0 }
    }
}
