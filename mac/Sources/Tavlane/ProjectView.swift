import TavlaneCore
import SwiftUI

/// A project's open page under its bar. Which page it is stands in the title strip and the sidebar.
struct ProjectView: View {
    @Bindable var model: AppModel
    let project: Project

    var body: some View {
        VStack(spacing: 0) {
            switch model.projectTab {
            case .workItems: if !model.showsInsights { WorkBar(model: model) }
            // These draw their own.
            case .design, .modules: EmptyView()
            default: ProjectHeader(model: model, project: project)
            }
            Group {
                switch model.projectTab {
                case .overview: OverviewView(model: model, project: project)
                case .workItems:
                    if model.showsInsights { InsightsView(model: model, project: project) } else { WorkItemsView(model: model) }
                case .modules: ModulesView(model: model)
                case .labels: LabelsView(model: model)
                case .design: DesignPage(model: model, project: project)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        }
    }
}

private struct ProjectHeader: View {
    @Bindable var model: AppModel
    let project: Project

    var body: some View {
        HStack(spacing: 14) {
            Text(model.projectTab.title).font(Typo.strong)
            Spacer()
            TabActions(model: model, project: project)
        }
        .controlSize(.regular)
        .pageBar()
    }
}

/// The open tab's actions, on the right of the bar: New Module; Edit Labels; Edit Project. (The project menu is a right-click in the sidebar.)
private struct TabActions: View {
    @Bindable var model: AppModel
    let project: Project

    var body: some View {
        switch model.projectTab {
        case .overview:
            HStack(spacing: 6) {
                Button("Project settings", systemImage: "slider.horizontal.3") { model.projectBeingEdited = project }.control(.quiet)
                HandOffButton(model: model, request: HandOffRequest(id: project.key))
            }
        case .workItems, .design, .modules:
            EmptyView()
        case .labels:
            Button("Edit Labels") { model.projectBeingEdited = project }
                .glassButton(prominent: true)
        }
    }
}

/// The work items as a board, a list, or a timeline; their controls sit in `WorkBar`.
struct WorkItemsView: View {
    @Bindable var model: AppModel
    @AppStorage(SettingKey.workLayout) private var layout: WorkLayout = .kanban

    var body: some View {
        if model.hasActiveFilters && !model.tasks.contains(where: model.matchesFilters) {
            NoMatches(model: model)
        } else {
            view
        }
    }

    @ViewBuilder
    private var view: some View {
        switch layout {
        case .kanban: BoardView(model: model)
        case .list: ListLayoutView(model: model)
        case .spreadsheet: TableLayoutView(model: model)
        case .calendar: CalendarLayoutView(model: model)
        case .gantt: GanttView(model: model)
        }
    }
}

struct ProgressBar: View {
    let fraction: Double
    var tint: Color = Tone.text2

    var body: some View {
        GeometryReader { geometry in
            ZStack(alignment: .leading) {
                Capsule().fill(.quaternary.opacity(0.7))
                Capsule()
                    .fill(tint.gradient)
                    .frame(width: max(geometry.size.width * min(max(fraction, 0), 1), fraction > 0 ? 6 : 0))
            }
        }
        .frame(height: 6)
        .accessibilityValue("\(Int(fraction * 100)) percent")
    }
}

/// Done and total counts for a set of tasks.
struct TaskProgress {
    let done: Int
    let total: Int

    init(_ tasks: [TaskItem]) {
        done = tasks.filter { $0.status == .done }.count
        total = tasks.count
    }

    var fraction: Double {
        total == 0 ? 0 : Double(done) / Double(total)
    }

    var percent: String {
        "\(Int((fraction * 100).rounded()))%"
    }
}
