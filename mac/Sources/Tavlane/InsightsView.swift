import SwiftUI
import TavlaneCore

/// The words for a week or a month, and the numbers as text: the rules of `AnalyticsCharts` in the Windows app, with
/// its tests. Change both.
enum InsightsText {
    static func short(_ start: String, months: Bool) -> String {
        guard let day = Day.date(from: start) else { return start }
        guard months else { return day.formatted(.dateTime.month(.abbreviated).day()) }
        // The year where it changes.
        return Gantt.calendar.component(.month, from: day) == 1
            ? day.formatted(.dateTime.month(.abbreviated).year()) : day.formatted(.dateTime.month(.abbreviated))
    }

    /// "W52 · Dec 21 – 27, 2026" for a week, "December 2026" for a month.
    static func long(_ start: String, months: Bool) -> String {
        guard let day = Day.date(from: start) else { return start }
        if months { return day.formatted(.dateTime.month(.wide).year()) }
        let days = (day..<Gantt.day(day, plus: 6)).formatted(.interval.month(.abbreviated).day().year())
        return "W\(Gantt.week(day)) · \(days)"
    }

    /// Tab-separated, the newest first.
    static func table(_ periods: [AnalyticsPeriod], months: Bool) -> String {
        ([(months ? "Month" : "Week") + "\tCreated\tFinished"]
            + periods.reversed().map { "\(long($0.start, months: months))\t\($0.created)\t\($0.done)" }).joined(separator: "\n")
    }

    /// What has open tasks, the most first, the tasks without the property last.
    static func openFirst(_ slices: [AnalyticsSlice]) -> [AnalyticsSlice] {
        slices.filter { $0.open > 0 }.sorted { ($0.key.isEmpty ? 1 : 0, -Int($0.open)) < ($1.key.isEmpty ? 1 : 0, -Int($1.open)) }
    }
}

/// Whether work gets finished, what is late, and who did it. In place of the Tasks page; the core counts.
struct InsightsView: View {
    let model: AppModel
    let project: Project
    @AppStorage(SettingKey.insightsMonths) private var months = false
    @AppStorage(SettingKey.insightsArchived) private var withArchived = true
    @ViewState private var numbers: Analytics?
    @ViewState private var showsMore = false
    @ViewState private var width: CGFloat = 1000

    /// What the numbers depend on: read again only when it changes.
    private struct Source: Equatable {
        let project: String
        let revision: UInt64
        let withArchived: Bool
        let day: String
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Button("Tasks", systemImage: "chevron.left") { model.closeInsights() }
                    .control(.quiet)
                    .keyboardShortcut(.cancelAction)
                    .help("Back to Tasks (Esc)")
                Text("Insights").font(Typo.strong)
                Spacer()
                Menu {
                    Picker("Period", selection: $months) {
                        Text("Last 12 weeks").tag(false)
                        Text("Last 12 months").tag(true)
                    }
                    .pickerStyle(.inline)
                    Toggle("Count archived tasks", isOn: $withArchived)
                } label: {
                    Text("Last 12 \(months ? "months" : "weeks"), \(withArchived ? "with" : "without") archived")
                }
                .menuControl(.quiet)
            }
            .pageBar()
            ScrollView {
                if let numbers {
                    content(numbers)
                        .frame(maxWidth: 920, alignment: .leading)
                        .padding(.horizontal, 24)
                        .padding(.top, 36)
                        .padding(.bottom, 48)
                        .frame(maxWidth: .infinity)
                }
            }
        }
        .font(Typo.text)
        .foregroundStyle(Tone.text)
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .task(id: Source(project: project.id, revision: model.storeRevision, withArchived: withArchived, day: Day.today)) {
            let (store, id, archived) = (model.store, project.id, withArchived)
            let now = Date.now
            let (millis, offset) = (Int64(now.timeIntervalSince1970 * 1000), Int32(TimeZone.current.secondsFromGMT(for: now) / 60))
            // It reads every task of the project, so not on the main thread.
            let answer = await Task.detached {
                Result { try store.projectAnalytics(projectId: id, now: millis, utcOffsetMinutes: offset, withArchived: archived) }
            }.value
            guard !Task.isCancelled else { return }
            if let read = model.attempt({ try answer.get() }) { numbers = read }
        }
    }

    private func content(_ numbers: Analytics) -> some View {
        let periods = months ? numbers.monthly : numbers.weekly
        return VStack(alignment: .leading, spacing: 40) {
            four(numbers)
            if periods.reduce(0, { $0 + $1.done }) < 3 {
                Text("Finish a few tasks and the \(months ? "months" : "weeks") show up here.").foregroundStyle(Tone.text2)
            } else {
                section(months ? "Tasks finished each month" : "Tasks finished each week") {
                    PeriodBars(periods: periods, months: months).id(months)
                }
                halves {
                    section("Open by status") { ShareBars(bars: status(numbers)) }
                } right: {
                    section("Who finished it") { ShareBars(bars: makers(numbers)) }
                }
                more(numbers, periods)
            }
        }
    }

    // MARK: The four numbers

    /// The In Progress lanes work is done in: the last of several waits for review.
    private var working: [Lane] {
        let doing = model.lanes.filter { $0.status == .doing }.sorted { $0.sortOrder < $1.sortOrder }
        return doing.count > 1 ? Array(doing.dropLast()) : doing
    }

    private func four(_ numbers: Analytics) -> some View {
        let working = working
        let ids = Set(working.map(\.id))
        let doing = numbers.byLane.filter { ids.contains($0.key) }.reduce(0) { $0 + $1.open }
        return HStack(alignment: .top, spacing: 0) {
            number("Done this week", numbers.weekly.last?.done ?? 0) { model.showWorkItems(lanes: model.lanes.filter { $0.status == .done }) }
            number("Open", numbers.total - numbers.done) { model.showWorkItems(lanes: model.lanes.filter { $0.status != .done }) }
            number("Late", numbers.overdue, isLate: numbers.overdue > 0) { model.showWorkItems(lanes: [], late: true) }
            number("In progress", doing) { model.showWorkItems(lanes: working) }
        }
    }

    private func number(_ title: String, _ count: UInt32, isLate: Bool = false, show: @escaping () -> Void) -> some View {
        Button(action: show) {
            VStack(alignment: .leading, spacing: 2) {
                Text("\(count)").title().foregroundStyle(isLate ? Tone.late : Tone.text)
                Text(title).foregroundStyle(Tone.text2)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help("Show in Tasks")
        .accessibilityLabel("\(title): \(count). Show in Tasks")
    }

    // MARK: Breakdowns

    private func status(_ numbers: Analytics) -> [ShareBars.Bar] {
        model.lanes.filter { $0.status != .done }.map { lane in
            let ink: Color = lane.status == .doing ? (model.isLater(lane) ? Tone.review : Tone.inProgress) : Tone.text3
            let open = numbers.byLane.first { $0.key == lane.id }?.open ?? 0
            return ShareBars.Bar(id: lane.id, name: lane.name, count: open, ink: AnyShapeStyle(ink), says: "\(lane.name): \(open) open")
        }
    }

    private func makers(_ numbers: Analytics) -> [ShareBars.Bar] {
        numbers.byMaker.map { maker in
            let count = months ? maker.monthly : maker.weekly
            let ink = switch maker.key {
            case "you", "cli": AnyShapeStyle(Tone.text2)
            case "unknown": AnyShapeStyle(Tone.text3)
            default: AnyShapeStyle(.tint)
            }
            return ShareBars.Bar(id: maker.key + maker.name, name: maker.name, count: count, ink: ink, says: "\(maker.name): \(count) finished")
        }
        .filter { $0.count > 0 }
        .sorted { $0.count > $1.count }
    }

    private func by(_ title: String, _ slices: [AnalyticsSlice], ink: @escaping (AnalyticsSlice) -> Color = { _ in Tone.text2 }) -> some View {
        let bars = slices.map { slice in
            ShareBars.Bar(id: slice.key, name: slice.name, count: slice.open, ink: AnyShapeStyle(["", "none"].contains(slice.key) ? Tone.text3 : ink(slice)),
                          says: "\(slice.name): \(slice.open) open, \(slice.done) done")
        }
        return section("Open by \(title)") {
            if bars.isEmpty { Text("No open task has a \(title).").foregroundStyle(Tone.text2) } else { ShareBars(bars: bars) }
        }
    }

    private func more(_ numbers: Analytics, _ periods: [AnalyticsPeriod]) -> some View {
        VStack(alignment: .leading, spacing: 28) {
            Button(showsMore ? "Show less" : "Show priority, label, module and type", systemImage: showsMore ? "chevron.up" : "chevron.down") { showsMore.toggle() }
                .control()
            if showsMore {
                halves {
                    by("priority", numbers.byPriority) { $0.key == "urgent" ? Tone.late : Tone.text2 }
                } right: {
                    by("label", InsightsText.openFirst(numbers.byLabel)) { slice in
                        model.labels.first { $0.id == slice.key }.map { Palette.color($0.color) } ?? Tone.text2
                    }
                }
                halves {
                    by("module", InsightsText.openFirst(numbers.byModule))
                } right: {
                    by("type", InsightsText.openFirst(numbers.byType))
                }
                Button("Copy as a table", systemImage: "doc.on.doc") {
                    model.copy(InsightsText.table(periods, months: months), says: "Numbers copied as a table")
                }
                .control()
            }
        }
    }

    private func section(_ title: String, @ViewBuilder _ content: () -> some View) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(title).font(Typo.strong)
            content()
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func halves(@ViewBuilder _ left: () -> some View, @ViewBuilder right: () -> some View) -> some View {
        let layout = width < 720 ? AnyLayout(VStackLayout(alignment: .leading, spacing: 32)) : AnyLayout(HStackLayout(alignment: .top, spacing: 64))
        return layout {
            left()
            right()
        }
    }
}

/// Twelve bars, each with its number above it and its first day under it, so there is no axis.
private struct PeriodBars: View {
    let periods: [AnalyticsPeriod]
    let months: Bool
    @ViewState private var isGrown = false
    @ViewState private var hovered: String?
    private static let tallest: CGFloat = 139

    var body: some View {
        let most = CGFloat(max(periods.map(\.done).max() ?? 0, 1))
        VStack(spacing: 6) {
            HStack(alignment: .bottom, spacing: 0) {
                ForEach(periods, id: \.start) { period in
                    VStack(spacing: 6) {
                        Text("\(period.done)").font(Typo.small).foregroundStyle(Tone.text3)
                        UnevenRoundedRectangle(topLeadingRadius: 4, topTrailingRadius: 4)
                            .fill(hovered == period.start ? AnyShapeStyle(.tint) : AnyShapeStyle(Tone.text2))
                            .frame(height: 3 + (Self.tallest - 3) * CGFloat(period.done) / most)
                            .frame(maxWidth: 44)
                            .scaleEffect(y: isGrown ? 1 : 0, anchor: .bottom)
                    }
                    .padding(.horizontal, 4)
                    .frame(maxWidth: .infinity, minHeight: 180, alignment: .bottom)
                    .contentShape(Rectangle())
                    .onHover { inside in
                        if inside { hovered = period.start } else if hovered == period.start { hovered = nil }
                    }
                    .help(says(period))
                    .accessibilityElement()
                    .accessibilityLabel(says(period))
                }
            }
            .overlay(alignment: .bottom) { Rectangle().fill(Tone.strongLine).frame(height: 1) }
            HStack(spacing: 0) {
                ForEach(periods, id: \.start) { period in
                    Text(InsightsText.short(period.start, months: months)).font(Typo.small).foregroundStyle(Tone.text3).lineLimit(1).frame(maxWidth: .infinity)
                }
            }
            .accessibilityHidden(true)
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(months ? "Created and finished each month" : "Created and finished each week")
        .onAppear { withAnimation(Motion.curve(0.24)) { isGrown = true } }
    }

    private func says(_ period: AnalyticsPeriod) -> String {
        "\(InsightsText.long(period.start, months: months)): \(period.created) created, \(period.done) finished"
    }
}

/// Rows of 32 pt: a name, an 8 pt bar as long as its share of the longest, and the number.
private struct ShareBars: View {
    struct Bar: Identifiable {
        let id: String
        let name: String
        let count: UInt32
        let ink: AnyShapeStyle
        let says: String
    }

    let bars: [Bar]

    var body: some View {
        let most = CGFloat(max(bars.map(\.count).max() ?? 0, 1))
        VStack(spacing: 0) {
            ForEach(bars) { bar in
                HStack(spacing: 12) {
                    Text(bar.name).lineLimit(1).frame(width: 88, alignment: .leading).help(bar.name)
                    GeometryReader { space in
                        RoundedRectangle(cornerRadius: 2)
                            .fill(bar.ink)
                            .frame(width: bar.count == 0 ? 0 : max(space.size.width * CGFloat(bar.count) / most, 4))
                    }
                    .frame(height: 8)
                    Text("\(bar.count)").font(Typo.small).foregroundStyle(Tone.text3).frame(minWidth: 28, alignment: .trailing)
                }
                .frame(height: 32)
                .accessibilityElement()
                .accessibilityLabel(bar.says)
            }
        }
    }
}
