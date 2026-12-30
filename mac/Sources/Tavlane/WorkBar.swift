import TavlaneCore
import SwiftUI

/// The Tasks page's bar: its views as tabs at the left, Filter and Display at the right, and while a
/// filter is on a second bar with a chip for each.
struct WorkBar: View {
    @Bindable var model: AppModel
    @AppStorage(SettingKey.workLayout) private var layout: WorkLayout = .kanban
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    @ViewState private var isNarrow = false
    @Namespace private var pill

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                HStack(spacing: 2) {
                    ForEach(WorkLayout.allCases) { tab($0) }
                }
                Spacer(minLength: 8)
                Menu { FilterMenu(model: model) } label: { Label("Filter", systemImage: "line.3.horizontal.decrease") }
                    .menuControl(.quiet)
                    .help("Show only some tasks")
                DisplayMenu(model: model)
                Button { model.openInsights() } label: { Image(systemName: "chart.bar") }.iconControl("Insights")
            }
            .pageBar()
            if model.hasActiveFilters { chips }
        }
        .onGeometryChange(for: Bool.self) { $0.size.width < 680 } action: { isNarrow = $0 }
    }

    private func tab(_ view: WorkLayout) -> some View {
        let isOn = view == layout
        return Button {
            withAnimation(Motion.slide) { layout = view }
        } label: {
            HStack(spacing: 6) {
                Image(systemName: view.symbol).frame(width: 16)
                if !isNarrow { Text(view.title) }
            }
            .font(isOn ? Typo.textMedium : Typo.text)
            .foregroundStyle(isOn ? Tone.text : Tone.text2)
            .padding(.horizontal, 10)
            .frame(height: 28)
            .background {
                if isOn {
                    RoundedRectangle(cornerRadius: 6, style: .continuous)
                        .fill(Tone.selected)
                        .matchedGeometryEffect(id: "pill", in: pill)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .help(view.title)
        .accessibilityLabel(view.title)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }

    private var chips: some View {
        let all = model.lanes.flatMap { model.visibleTasks(in: $0) }.count
        return HStack(spacing: 6) {
            ScrollView(.horizontal) {
                HStack(spacing: 6) {
                    ForEach(model.activeFilters) { filter in
                        HStack(spacing: 4) {
                            Text(filter.property).foregroundStyle(Tone.text2)
                            Text(filter.value).font(Typo.textMedium).lineLimit(1)
                            Button(action: filter.clear) { Image(systemName: "xmark").font(.system(size: 9, weight: .semibold)) }
                                .buttonStyle(.plain)
                                .foregroundStyle(Tone.text2)
                                .help("Take this filter away")
                                .accessibilityLabel("Remove \(filter.property) \(filter.value)")
                        }
                        .padding(.horizontal, 8)
                        .frame(height: 24)
                        .surface(Tone.raised, edge: Tone.strongLine, corner: 6)
                    }
                    Menu { FilterMenu(model: model) } label: { Label("Add", systemImage: "plus") }
                        .menuControl(.quiet)
                        .help("Add a filter")
                        .controlSize(.small)
                }
            }
            .scrollIndicators(.never)
            Text("\(all) of \(model.tasks.count) tasks").foregroundStyle(Tone.text2).fixedSize()
            Button("Clear") { model.clearFilters() }
                .control(.quiet)
                .controlSize(.small)
        }
        .padding(.horizontal, 16)
        .frame(height: 40)
        .overlay(alignment: .bottom) { Rectangle().fill(Tone.line).frame(height: 1) }
    }
}

/// A filter that is on, as its chip shows it.
struct ActiveFilter: Identifiable {
    let id: String
    let property: String
    let value: String
    let clear: () -> Void
}

extension AppModel {
    var activeFilters: [ActiveFilter] {
        var filters: [ActiveFilter] = []
        if !textFilter.isEmpty {
            filters.append(ActiveFilter(id: "text", property: "Text", value: textFilter) { [self] in textFilter = "" })
        }
        for lane in lanes where laneFilter.contains(lane.id) {
            filters.append(ActiveFilter(id: lane.id, property: "Status", value: lane.name) { [self] in laneFilter.remove(lane.id) })
        }
        if overdueFilter {
            filters.append(ActiveFilter(id: "overdue", property: "Due", value: "Overdue") { [self] in overdueFilter = false })
        }
        for kind in TaskKind.all where kindFilter.contains(kind) {
            filters.append(ActiveFilter(id: kind.word, property: "Type", value: kind.title) { [self] in kindFilter.remove(kind) })
        }
        for priority in Priority.all where priorityFilter.contains(priority) {
            filters.append(ActiveFilter(id: priority.word, property: "Priority", value: priority.title) { [self] in
                priorityFilter.remove(priority)
            })
        }
        for label in labels where labelFilter.contains(label.id) {
            filters.append(ActiveFilter(id: label.id, property: "Label", value: label.name) { [self] in labelFilter.remove(label.id) })
        }
        if let id = moduleFilter {
            let name = modules.first { $0.id == id }?.name ?? "None"
            filters.append(ActiveFilter(id: "module", property: "Module", value: name) { [self] in moduleFilter = nil })
        }
        return filters
    }
}

/// Show only: a submenu a property, whose lines turn on and off.
private struct FilterMenu: View {
    @Bindable var model: AppModel

    var body: some View {
        Section("Show only") {
            Menu("Status") {
                ForEach(model.lanes, id: \.id) { lane in Toggle(lane.name, isOn: membership(\.laneFilter, lane.id)) }
            }
            Menu("Priority") {
                ForEach(Priority.all, id: \.self) { Toggle($0.title, isOn: membership(\.priorityFilter, $0)) }
            }
            if !model.labels.isEmpty {
                Menu("Label") {
                    ForEach(model.labels, id: \.id) { label in Toggle(label.name, isOn: membership(\.labelFilter, label.id)) }
                }
            }
            if !model.modules.isEmpty {
                Menu("Module") {
                    Picker("Module", selection: $model.moduleFilter) {
                        Text("Any").tag(String?.none)
                        ForEach(model.modules, id: \.id) { Text($0.name).tag(Optional($0.id)) }
                        Text("No module").tag(Optional(""))
                    }
                    .pickerStyle(.inline)
                    .labelsHidden()
                }
            }
            Menu("Type") {
                ForEach(TaskKind.all, id: \.self) { Toggle($0.title, isOn: membership(\.kindFilter, $0)) }
            }
            Toggle("Overdue", isOn: $model.overdueFilter)
        }
        if model.hasActiveFilters {
            Divider()
            Button("Clear filters") { model.clearFilters() }
        }
    }

    private func membership<Value: Hashable>(_ keyPath: ReferenceWritableKeyPath<AppModel, Set<Value>>, _ value: Value) -> Binding<Bool> {
        Binding(
            get: { model[keyPath: keyPath].contains(value) },
            set: { isOn in
                if isOn { model[keyPath: keyPath].insert(value) } else { model[keyPath: keyPath].remove(value) }
            }
        )
    }
}

/// Only what the open view has: what cards or rows show, columns, swimlanes, density.
struct DisplayMenu: View {
    let model: AppModel
    @AppStorage(SettingKey.workLayout) private var layout: WorkLayout = .kanban
    @AppStorage(SettingKey.density) private var density: CardDensity = .comfortable
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    @AppStorage(SettingKey.doneDisplay) private var doneDisplay: DoneDisplay = .collapsed
    @AppStorage(SettingKey.swimlanes) private var swimlanes: SwimlaneGroup = .none
    @AppStorage(SettingKey.showBacklogColumn) private var showsBacklog = true
    @AppStorage(SettingKey.calendarLayout) private var calendar: CalendarLayout = .month
    @AppStorage(SettingKey.calendarFirstDay) private var firstDay = ""
    @AppStorage(SettingKey.ganttScale) private var scale: GanttZoom = .weeks

    var body: some View {
        Menu {
            switch layout {
            case .kanban:
                Section("Show on cards") {
                    CardPropertyToggles()
                    CardExtraToggles()
                }
                Divider()
                Toggle("Backlog column", isOn: $showsBacklog)
                done("Done column")
                Picker("Swimlanes", selection: $swimlanes) {
                    ForEach(SwimlaneGroup.allCases) { Text($0.title).tag($0) }
                }
                densities
                Divider()
                Button("Add a column") { model.isAddingLane = true }
            case .list:
                Section("Show on rows") { CardPropertyToggles() }
                Divider()
                done("Done tasks")
                densities
            case .spreadsheet:
                Section("Columns") {
                    ForEach(Spreadsheet.columns, id: \.self) { column in
                        Toggle(column.name, isOn: shows(column))
                    }
                }
                Divider()
                done("Done tasks")
                densities
            case .calendar:
                Picker("Shows", selection: $calendar) {
                    ForEach(CalendarLayout.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                .pickerStyle(.inline)
                Picker("First day of the week", selection: $firstDay) {
                    Text("From the region").tag("")
                    Text("Monday").tag("monday")
                    Text("Sunday").tag("sunday")
                    Text("Saturday").tag("saturday")
                }
                Toggle("Done tasks", isOn: Binding(
                    get: { doneDisplay != .hidden }, set: { model.setDoneDisplay($0 ? .expanded : .hidden) }))
            case .gantt:
                Picker("Scale", selection: $scale) {
                    ForEach(GanttZoom.allCases) { Text($0.title).tag($0) }
                }
                done("Done tasks")
            }
        } label: {
            Label("Display", systemImage: "slider.horizontal.3")
        }
        .menuControl(.quiet)
        .help("What this view shows")
    }

    @ViewBuilder
    private func done(_ title: String) -> some View {
        Toggle(title, isOn: Binding(
            get: { doneDisplay != .hidden }, set: { model.setDoneDisplay($0 ? .expanded : .hidden) }))
        Picker("Finished tasks", selection: $doneWindow) {
            ForEach(DoneWindow.allCases) { Text($0.title).tag($0) }
        }
    }

    private func shows(_ column: SheetColumn) -> Binding<Bool> {
        let id = model.selectedProject?.id ?? ""
        return Binding(
            get: { !model.sheet(of: id).hidden.contains(column) },
            set: { isOn in model.changeSheet(of: id) { if isOn { $0.hidden.remove(column) } else { $0.hidden.insert(column) } } })
    }

    private var densities: some View {
        Picker("Density", selection: $density) {
            ForEach(CardDensity.allCases) { Text($0.title).tag($0) }
        }
    }
}

/// The page when the filters leave nothing.
struct NoMatches: View {
    let model: AppModel

    var body: some View {
        VStack(spacing: 8) {
            Text("No task fits the filters").font(Typo.strong)
            Text("Take a filter away to see more.").foregroundStyle(Tone.text2)
            Button("Clear filters") { model.clearFilters() }
                .control()
                .padding(.top, 8)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
