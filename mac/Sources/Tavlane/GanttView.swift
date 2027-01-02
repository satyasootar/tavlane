import TavlaneCore
import SwiftUI

/// How wide a day is on the Timeline.
enum GanttZoom: String, CaseIterable, Identifiable {
    case days, weeks, months

    var id: Self { self }
    var title: String { rawValue.capitalized }

    var dayWidth: CGFloat {
        switch self {
        case .days: 88
        case .weeks: 44
        case .months: 15
        }
    }
}

/// Where the Timeline is scrolled to. Only the head reads it, so a scroll draws nothing else again.
@Observable private final class GanttScroll {
    var x: CGFloat = 0
    var width: CGFloat = 0
}

/// A line of the Timeline, 40 pt high.
private enum GanttLine: Identifiable {
    case module(GanttGroup)
    case bar(GanttBar)

    var id: String {
        switch self {
        case .module(let group): "module \(group.id)"
        case .bar(let bar): bar.id
        }
    }
}

/// The Timeline: names at the left, a bar a task at the right from its start to its due date. `Gantt.plan`
/// decides what goes where; this draws it and lets the bars be dragged.
struct GanttView: View {
    static let row: CGFloat = 40
    static let head: CGFloat = 44

    let model: AppModel
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    @AppStorage(SettingKey.doneDisplay) private var doneDisplay: DoneDisplay = .collapsed
    @AppStorage(SettingKey.ganttScale) private var zoom: GanttZoom = .weeks
    @ViewState private var scroll = GanttScroll()
    @ViewState private var position = ScrollPosition(edge: .leading)
    @ViewState private var folded: Set<String> = []
    @ViewState private var showsLoose = false
    @ViewState private var hovered: String?
    @ViewState private var isPlaced = false
    @ViewState private var isNarrow = false

    var body: some View {
        let today = Gantt.calendar.startOfDay(for: Day.now())
        let lanes = model.lanes.filter { $0.status != .done || doneDisplay != .hidden }
        let chart = Gantt.plan(
            lanes.flatMap { model.visibleTasks(in: $0, doneCutoff: doneWindow.cutoffMillis) }, modules: model.modules, today: today)
        let lines = chart.groups.flatMap { group in
            [GanttLine.module(group)] + (folded.contains(group.id) ? [] : group.bars.map(GanttLine.bar))
        }
        let names: CGFloat = isNarrow ? 220 : 336
        VStack(spacing: 0) {
            HStack(spacing: 0) {
                HStack(spacing: 4) {
                    MonthName(scroll: scroll, chart: chart, dayWidth: zoom.dayWidth)
                    Spacer()
                    Button("Today") { go(to: today, in: chart, glides: true) }.control(.quiet)
                    Menu(zoom.title) {
                        Picker("Scale", selection: scale(chart)) { ForEach(GanttZoom.allCases) { Text($0.title).tag($0) } }
                            .pickerStyle(.inline)
                    }
                    .menuControl()
                }
                .padding(.horizontal, 12)
                .frame(width: names, height: Self.head)
                Rectangle().fill(Tone.line).frame(width: 1, height: Self.head)
                DayHead(scroll: scroll, chart: chart, dayWidth: zoom.dayWidth, today: today)
            }
            .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
            ScrollView(.vertical) {
                HStack(alignment: .top, spacing: 0) {
                    VStack(spacing: 0) {
                        ForEach(lines) { name($0) }
                    }
                    .frame(width: names)
                    Rectangle().fill(Tone.line).frame(width: 1)
                    ScrollView(.horizontal) {
                        GanttBars(
                            model: model, chart: chart, lines: lines, today: today, dayWidth: zoom.dayWidth, page: scroll.width,
                            hovered: $hovered)
                    }
                    .scrollPosition($position)
                    .onScrollGeometryChange(for: CGFloat.self) { $0.contentOffset.x } action: { scroll.x = $1 }
                    .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width in
                        scroll.width = width
                        guard !isPlaced, width > 0 else { return }
                        isPlaced = true
                        go(to: today, in: chart, glides: false)
                    }
                }
                .frame(minHeight: CGFloat(lines.count) * Self.row)
                loose(chart.unscheduled)
            }
        }
        .focusable()
        .focusEffectDisabled()
        .onKeyPress("t") {
            go(to: today, in: chart, glides: false)
            return .handled
        }
        .simultaneousGesture(MagnifyGesture().onEnded { pinch in
            let index = GanttZoom.allCases.firstIndex(of: zoom) ?? 1
            let next = index + (pinch.magnification > 1.15 ? -1 : pinch.magnification < 0.87 ? 1 : 0)
            if GanttZoom.allCases.indices.contains(next) { scale(chart).wrappedValue = GanttZoom.allCases[next] }
        })
        .onChange(of: model.selectedProject?.id) { go(to: today, in: chart, glides: false) }
        .onGeometryChange(for: Bool.self) { $0.size.width < 900 } action: { isNarrow = $0 }
    }

    /// Today stands two fifths in from the left edge.
    private func go(to day: Date, in chart: GanttChart, glides: Bool) {
        let x = max(0, CGFloat(chart.offset(day)) * zoom.dayWidth - scroll.width * 0.4)
        withAnimation(glides ? Motion.curve(0.24) : nil) { position.scrollTo(x: x) }
    }

    /// Another scale keeps the day at the left edge.
    private func scale(_ chart: GanttChart) -> Binding<GanttZoom> {
        Binding(get: { zoom }, set: { next in
            let day = scroll.x / zoom.dayWidth
            zoom = next
            // After the bars have their new width, or the old width would hold the scroll back.
            Task { position.scrollTo(x: day * next.dayWidth) }
        })
    }

    @ViewBuilder private func name(_ line: GanttLine) -> some View {
        switch line {
        case .module(let group):
            let isFolded = folded.contains(group.id)
            Button {
                if isFolded { folded.remove(group.id) } else { folded.insert(group.id) }
            } label: {
                HStack(spacing: 8) {
                    Image(systemName: "shippingbox").foregroundStyle(Tone.text2)
                    Text(group.module?.name ?? "No module").font(Typo.textStrong).lineLimit(1)
                    Spacer(minLength: 8)
                    Text("\(group.done) of \(group.total)").font(Typo.small).foregroundStyle(Tone.text3)
                    Image(systemName: "chevron.down")
                        .font(.system(size: 9, weight: .semibold))
                        .foregroundStyle(Tone.text3)
                        .rotationEffect(.degrees(isFolded ? -90 : 0))
                }
                .padding(.horizontal, 12)
                .frame(height: Self.row)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityValue(isFolded ? "Folded" : "Open")
        case .bar(let bar):
            Button { model.selectedTaskID = bar.id } label: {
                HStack(spacing: 8) {
                    Text(model.identifier(of: bar.task)).font(Typo.small).foregroundStyle(Tone.text3).fixedSize()
                    Text(bar.task.title).lineLimit(1).foregroundStyle(bar.task.status == .done ? Tone.text3 : Tone.text)
                    Spacer(minLength: 0)
                    if hovered == bar.id || model.selectedTaskID == bar.id {
                        Text(Gantt.duration(bar.task)).font(Typo.small).foregroundStyle(Tone.text2).fixedSize()
                    }
                }
                .font(Typo.text)
                .padding(.leading, 28)
                .padding(.trailing, 12)
                .frame(height: Self.row)
                .background(model.selectedTaskID == bar.id ? Tone.selected : hovered == bar.id ? Tone.hover : .clear)
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .onHover { hovered = $0 ? bar.id : hovered == bar.id ? nil : hovered }
            .contextMenu { TaskMenu(model: model, task: bar.task) }
        }
    }

    /// The open tasks without dates, which drag onto a day.
    @ViewBuilder private func loose(_ tasks: [TaskItem]) -> some View {
        if !tasks.isEmpty {
            VStack(alignment: .leading, spacing: 0) {
                Button { showsLoose.toggle() } label: {
                    HStack(spacing: 8) {
                        Image(systemName: "chevron.right")
                            .font(.system(size: 9, weight: .semibold))
                            .rotationEffect(.degrees(showsLoose ? 90 : 0))
                        Text(tasks.count == 1 ? "1 task has no dates" : "\(tasks.count) tasks have no dates")
                    }
                    .foregroundStyle(Tone.text2)
                    .padding(.horizontal, 12)
                    .frame(height: Self.row)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                if showsLoose {
                    LazyVStack(spacing: 0) {
                        ForEach(tasks, id: \.id) { task in
                            HStack(spacing: 8) {
                                StatusIcon(status: task.status, isLater: model.isLater(task), size: 14)
                                Text(model.identifier(of: task)).font(Typo.small).foregroundStyle(Tone.text3)
                                Text(task.title).lineLimit(1)
                                PickButton { model.pick(.due, for: [task.id], under: $0) } label: { Text("Set date") }
                                    .control(.quiet)
                                Spacer(minLength: 0)
                            }
                            .padding(.leading, 28)
                            .padding(.trailing, 12)
                            .frame(height: Self.row)
                            .contentShape(Rectangle())
                            .onTapGesture { model.selectedTaskID = task.id }
                            .draggable(CalendarDrag(id: task.id, part: .whole, grabbed: nil))
                            .contextMenu { TaskMenu(model: model, task: task) }
                        }
                    }
                }
            }
            .font(Typo.text)
            .frame(maxWidth: .infinity, alignment: .leading)
            .overlay(alignment: .top) { Rectangle().fill(Tone.line).frame(height: 1) }
        }
    }
}

private struct MonthName: View {
    let scroll: GanttScroll
    let chart: GanttChart
    let dayWidth: CGFloat

    var body: some View {
        let day = Gantt.day(chart.from, plus: Int(max(0, scroll.x) / dayWidth))
        Text(day.formatted(.dateTime.month(.wide).year())).font(Typo.strong).lineLimit(1)
    }
}

/// The days over the bars: one drawing of those in view.
private struct DayHead: View {
    let scroll: GanttScroll
    let chart: GanttChart
    let dayWidth: CGFloat
    let today: Date

    var body: some View {
        let x = scroll.x
        Canvas { context, size in
            let first = max(0, Int(x / dayWidth) - 7)
            for index in first...(first + Int(size.width / dayWidth) + 14) {
                let day = Gantt.day(chart.from, plus: index)
                let weekday = Gantt.calendar.component(.weekday, from: day)
                let left = CGFloat(index) * dayWidth - x
                if weekday == 1 || weekday == 7 {
                    context.fill(Path(CGRect(x: left, y: 0, width: dayWidth, height: size.height)), with: .color(Tone.sunk))
                }
                // Narrow days are named by the week, on its Monday.
                guard dayWidth > 30 || weekday == 2 else { continue }
                let isToday = day == today
                let number = Gantt.calendar.component(.day, from: day)
                let text = number == 1 || (dayWidth < 30 && number <= 7)
                    ? day.formatted(.dateTime.month(.abbreviated).day())
                    : dayWidth > 80 ? day.formatted(.dateTime.weekday(.abbreviated).day()) : "\(number)"
                context.draw(
                    Text(text).font(Typo.small.weight(isToday ? .bold : .regular))
                        .foregroundStyle(isToday ? AnyShapeStyle(.tint) : AnyShapeStyle(Tone.text3)),
                    at: CGPoint(x: dayWidth > 30 ? left + dayWidth / 2 : left + 2, y: size.height / 2),
                    anchor: dayWidth > 30 ? .center : .leading)
            }
        }
        .frame(maxWidth: .infinity)
        .frame(height: GanttView.head)
        .clipped()
        .accessibilityHidden(true)
    }
}

/// A bar in the air: which, by which part, and how many days it moved.
private struct GanttDrag: Equatable {
    let id: String
    let part: CalendarDrag.Part
    var days: Int
}

private struct GanttBars: View {
    let model: AppModel
    let chart: GanttChart
    let lines: [GanttLine]
    let today: Date
    let dayWidth: CGFloat
    let page: CGFloat
    @Binding var hovered: String?
    @ViewState private var drag: GanttDrag?
    @FocusState private var focused: String?

    var body: some View {
        let days = Gantt.daysToDraw(chart.days, left: 0, room: page, dayWidth: dayWidth)
        let size = CGSize(width: CGFloat(days) * dayWidth, height: CGFloat(lines.count) * GanttView.row)
        ZStack(alignment: .topLeading) {
            weekends(days, height: size.height)
            Rectangle().fill(.tint).frame(width: 1.5, height: size.height)
                .offset(x: (CGFloat(chart.offset(today)) + 0.5) * dayWidth)
            if drag == nil, let id = focused ?? hovered { links(of: id) }
            // ponytail: every bar has a view, not only those in view; fine for some hundred dated tasks.
            ForEach(Array(lines.enumerated()), id: \.element.id) { index, line in
                switch line {
                case .module(let group): moduleLine(group).offset(y: CGFloat(index) * GanttView.row)
                case .bar(let bar): self.bar(bar).offset(y: CGFloat(index) * GanttView.row)
                }
            }
        }
        .frame(width: size.width, height: size.height, alignment: .topLeading)
        .contentShape(Rectangle())
        .dropDestination(for: CalendarDrag.self) { items, place in
            guard let id = items.first?.id, let task = model.findTask(byID: id) else { return false }
            model.setDates(of: task, to: CalendarPlanner.drop(task, grabbed: nil, on: Gantt.day(chart.from, plus: Int(place.x / dayWidth))))
            return true
        }
    }

    private func weekends(_ days: Int, height: CGFloat) -> some View {
        // The timeline starts on a Monday, so Saturday is its sixth day.
        Path { path in
            for day in stride(from: 5, to: days, by: 7) {
                path.addRect(CGRect(x: CGFloat(day) * dayWidth, y: 0, width: 2 * dayWidth, height: height))
            }
        }
        .fill(Tone.sunk)
    }

    private func left(_ day: Date) -> CGFloat { CGFloat(chart.offset(day)) * dayWidth }

    @ViewBuilder private func moduleLine(_ group: GanttGroup) -> some View {
        if let first = group.bars.map(\.start).min(), let last = group.bars.map(\.end).max() {
            Capsule().fill(Tone.strongLine)
                .frame(width: left(last) + dayWidth - left(first), height: 4)
                .offset(x: left(first), y: GanttView.row / 2 - 2)
                .accessibilityHidden(true)
        }
    }

    private func bar(_ bar: GanttBar) -> some View {
        let task = bar.task
        let dragged = drag.flatMap { $0.id == bar.id ? $0 : nil }
        let dates = Gantt.moved(bar, dragged?.part ?? .whole, by: dragged?.days ?? 0)
        let start = Day.date(from: dates.start ?? dates.due) ?? bar.start
        let end = Day.date(from: dates.due.isEmpty ? dates.start : dates.due) ?? bar.end
        let width = CGFloat(Gantt.days(from: start, to: end) + 1) * dayWidth - 4
        let isLate = task.status != .done && task.dueDate.map(Day.isOverdue) == true
        let shape = RoundedRectangle(cornerRadius: 7, style: .continuous)
        let label = Day.label(for: task.dueDate ?? task.startDate ?? "")
        return HStack(spacing: 6) {
            StatusIcon(status: task.status, isLater: model.isLater(task), size: 14)
            if width > 80 { Text(label).font(Typo.small).foregroundStyle(task.status == .done ? Tone.text3 : isLate ? Tone.late : Tone.text2).fixedSize() }
        }
        .padding(.leading, width < 26 ? 0 : 7)
        // The ring and the date stay in view while their bar begins before the left edge.
        .visualEffect { [room = width - (width > 80 ? 84 : 28)] content, proxy in
            content.offset(x: min(max(0, -proxy.frame(in: .scrollView(axis: .horizontal)).minX), max(0, room)))
        }
        .frame(width: max(width, 11), height: 30, alignment: width < 26 ? .center : .leading)
        .background(Tone.raised, in: shape)
        .overlay {
            shape.strokeBorder(
                focused == bar.id ? AnyShapeStyle(.tint) : AnyShapeStyle(isLate ? Tone.late : Tone.strongLine),
                lineWidth: focused == bar.id || model.selectedTaskID == bar.id ? 2 : 1)
        }
        .contentShape(shape)
        .onTapGesture { model.selectedTaskID = bar.id }
        .gesture(dragging(bar, .whole))
        .overlay(alignment: .leading) { if width > 26 { grip(bar, .start) } }
        .overlay(alignment: .trailing) { if width > 26 { grip(bar, .due) } }
        .overlay(alignment: .top) {
            if dragged != nil {
                Text(says(dates))
                    .font(Typo.small)
                    .fixedSize()
                    .padding(.horizontal, 8)
                    .frame(height: 24)
                    .overlaySurface(corner: 6)
                    .offset(y: -28)
            }
        }
        .focusable()
        .focusEffectDisabled()
        .focused($focused, equals: bar.id)
        .onKeyPress(phases: [.down, .repeat]) { key($0, bar) }
        .onHover { hovered = $0 ? bar.id : hovered == bar.id ? nil : hovered }
        .contextMenu { TaskMenu(model: model, task: task) }
        .help("\(model.identifier(of: task))  \(task.title)")
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(model.identifier(of: task)), \(task.title), \(says(dates))")
        .accessibilityAddTraits(.isButton)
        .accessibilityAdjustableAction { move(bar, .whole, by: $0 == .increment ? 1 : -1) }
        .offset(x: left(start) + 2, y: 5)
        .zIndex(dragged == nil ? 0 : 1)
        .animation(drag == nil ? Motion.makeRoom : nil, value: bar.start)
    }

    private func says(_ dates: CalendarPlanner.Dates) -> String {
        [dates.start, dates.due].compactMap { $0 }.filter { !$0.isEmpty }.map(Day.label(for:)).joined(separator: " to ")
    }

    private func grip(_ bar: GanttBar, _ part: CalendarDrag.Part) -> some View {
        Color.clear
            .frame(width: 8)
            .contentShape(Rectangle())
            .pointerStyle(.frameResize(position: part == .start ? .leading : .trailing))
            .gesture(dragging(bar, part))
    }

    private func dragging(_ bar: GanttBar, _ part: CalendarDrag.Part) -> some Gesture {
        // Measured on the screen: the bar moves under the pointer, so its own space would move too.
        DragGesture(minimumDistance: 4, coordinateSpace: .named(TextSize.space))
            .onChanged { value in
                let next = GanttDrag(id: bar.id, part: part, days: Int((value.translation.width / dayWidth).rounded()))
                if drag != next { drag = next }
            }
            .onEnded { _ in
                let days = drag?.days ?? 0
                drag = nil
                move(bar, part, by: days)
            }
    }

    private func move(_ bar: GanttBar, _ part: CalendarDrag.Part, by days: Int) {
        guard days != 0 else { return }
        let dates = Gantt.moved(bar, part, by: days)
        model.setDates(of: bar.task, to: dates)
        AppModel.announce(says(dates))
    }

    private func key(_ press: KeyPress, _ bar: GanttBar) -> KeyPress.Result {
        let bars = lines.compactMap { if case .bar(let bar) = $0 { bar.id } else { nil } }
        let index = bars.firstIndex(of: bar.id) ?? 0
        switch press.key {
        case .leftArrow, .rightArrow:
            guard press.modifiers.contains(.option) else { return .ignored }
            move(bar, press.modifiers.contains(.shift) ? .due : .whole, by: press.key == .leftArrow ? -1 : 1)
        case .upArrow: focused = bars[max(0, index - 1)]
        case .downArrow: focused = bars[min(bars.count - 1, index + 1)]
        case .return: model.selectedTaskID = bar.id
        default: return .ignored
        }
        return .handled
    }

    /// What the task blocks and what blocks it, as curves; Late where the one that waits starts too early.
    private func links(of id: String) -> some View {
        var places: [String: (bar: GanttBar, y: CGFloat)] = [:]
        for (index, line) in lines.enumerated() {
            if case .bar(let bar) = line { places[bar.id] = (bar, (CGFloat(index) + 0.5) * GanttView.row) }
        }
        let ends = model.links(for: id).filter { $0.kind == .blocks }.compactMap { link in
            link.targetItem.flatMap { places[$0] }.flatMap { to in places[link.sourceItem].map { (from: $0, to: to) } }
        }
        return ForEach(Array(ends.enumerated()), id: \.offset) { _, link in
            let isLate = link.from.bar.task.status != .done && link.to.bar.start <= link.from.bar.end
            let start = CGPoint(x: left(link.from.bar.end) + dayWidth - 2, y: link.from.y)
            let end = CGPoint(x: left(link.to.bar.start) + 2, y: link.to.y)
            let bend = max(24, abs(end.x - start.x) / 2)
            Path { path in
                path.move(to: start)
                path.addCurve(to: end, control1: CGPoint(x: start.x + bend, y: start.y), control2: CGPoint(x: end.x - bend, y: end.y))
            }
            .stroke(isLate ? Tone.late : Tone.text3, lineWidth: 1.5)
        }
        .allowsHitTesting(false)
    }
}
