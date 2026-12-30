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
                // Setting this tab opens the project's settings at Labels.
                case .labels: EmptyView()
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

/// The open tab's actions, on the right of the bar. (The project menu is a right-click in the sidebar.)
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
        default:
            EmptyView()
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
            view.overlay {
                // The Calendar's empty month says enough.
                if model.tasks.isEmpty, model.addingTaskInLaneID == nil, layout != .calendar, let project = model.selectedProject {
                    NoTasks(model: model, project: project)
                }
            }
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
