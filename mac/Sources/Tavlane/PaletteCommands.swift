import TavlaneCore
import SwiftUI

/// An action ⌘K can run: app commands, the current project's commands, and commands for the selected
/// task. One with `choices` asks a second thing in the same window. A query matches a command when every word starts a word of
/// its title (or its extra keywords).
struct PaletteCommand: Identifiable {
    let id: String
    let title: String
    let symbol: String
    var shortcut: String?
    var keywords = ""
    let run: (AppModel) -> Void
    var choices: ((AppModel) -> [PaletteCommand])?
    /// What a choice stands for, for its icon.
    var lane: Lane?
    var priority: Priority?

    func matches(_ words: [String]) -> Bool {
        let haystack = (title + " " + keywords).lowercased()
            .split(whereSeparator: { !$0.isLetter && !$0.isNumber })
        return words.allSatisfy { word in haystack.contains { $0.hasPrefix(word) } }
    }

    /// Every command that makes sense right now.
    static func available(in model: AppModel) -> [PaletteCommand] {
        var commands: [PaletteCommand] = [
            PaletteCommand(id: "new-task", title: "New Task…", symbol: "square.and.pencil", shortcut: "⌘N",
                           keywords: "create add task issue") { $0.beginNewTask() },
            PaletteCommand(id: "new-project", title: "New Project…", symbol: "plus.square", shortcut: "⇧⌘N",
                           keywords: "create add space") { $0.beginNewProject() },
            PaletteCommand(id: "sample", title: "Look Around with Sample Tasks", symbol: "globe", keywords: "example demo project") { $0.addSampleProject() },
            PaletteCommand(id: "import", title: "Import…", symbol: "square.and.arrow.down", shortcut: "⇧⌘I",
                           keywords: "load file jira linear github csv json") { DataTransfer.importFile(into: $0) },
            PaletteCommand(id: "export", title: "Export…", symbol: "square.and.arrow.up", shortcut: "⇧⌘E",
                           keywords: "save file json") { DataTransfer.exportFile(from: $0) },
            PaletteCommand(id: "home", title: "Go to Home", symbol: "house", shortcut: "⌘0") { $0.destination = .home },
            PaletteCommand(id: "all-projects", title: "All Projects…", symbol: "list.bullet", shortcut: "⌘P",
                           keywords: "list switch go projects") { $0.showProjectList() },
            PaletteCommand(id: "archive-page", title: "Open the Archive", symbol: "archivebox", shortcut: "⌥⌘P",
                           keywords: "archived restore deleted projects tasks designs manage") { $0.openArchive() },
            PaletteCommand(
                id: "sidebar", title: model.isSidebarVisible ? "Hide Sidebar" : "Show Sidebar",
                symbol: "sidebar.left", shortcut: "⌘S", keywords: "toggle"
            ) { $0.toggleSidebar() },
            PaletteCommand(
                id: "frame", title: model.showsPageFrame ? "Hide Page Frame" : "Show Page Frame",
                symbol: "rectangle.inset.filled", shortcut: "⌥⌘F", keywords: "toggle border window"
            ) { $0.showsPageFrame.toggle() },
            PaletteCommand(id: "connectors", title: "Show Connectors", symbol: "puzzlepiece.extension", shortcut: "⇧⌘K",
                           keywords: "sync integration settings") { $0.showConnectors() },
            PaletteCommand(id: "check-updates", title: "Check for Updates…", symbol: "arrow.down.circle",
                           keywords: "update upgrade new version release download install") { $0.checkForUpdates(quiet: false) },
        ]
        let textSize = model.textSize
        if textSize != TextSize.steps.last {
            commands.append(PaletteCommand(id: "text-larger", title: "Larger Text", symbol: "textformat.size.larger", shortcut: "⌘+",
                                           keywords: "font size zoom in bigger increase") { $0.stepTextSize(1) })
        }
        if textSize != TextSize.steps.first {
            commands.append(PaletteCommand(id: "text-smaller", title: "Smaller Text", symbol: "textformat.size.smaller", shortcut: "⌘-",
                                           keywords: "font size zoom out decrease") { $0.stepTextSize(-1) })
        }
        if textSize != 100 {
            commands.append(PaletteCommand(id: "text-reset", title: "Normal Text Size", symbol: "textformat.size",
                                           keywords: "font default 100%") { $0.setTextSize(100) })
        }
        let appearance = model.defaults.choice(SettingKey.appearance, default: AppAppearance.system)
        for one in AppAppearance.allCases where one != appearance {
            commands.append(PaletteCommand(id: "appearance-\(one.rawValue)", title: one == .system ? "Use the System's Theme" : "Use \(one.title) Theme",
                                           symbol: "circle.lefthalf.filled", keywords: "appearance mode night day") {
                $0.defaults.set(one.rawValue, forKey: SettingKey.appearance)
            })
        }
        if model.spaceProject != nil {
            let name = model.commandTask.map(model.identifier(of:)) ?? model.spaceProject?.name ?? ""
            commands.append(PaletteCommand(id: "hand-off", title: "Hand Off \(name)…", symbol: "paperplane", shortcut: "⇧⌘H",
                                           keywords: "copy context ai agent markdown") { $0.beginHandOff() })
        }
        if model.runsConnectors, !model.connectors.isEmpty {
            commands.append(PaletteCommand(id: "run-connectors", title: "Run All Connectors", symbol: "arrow.triangle.2.circlepath",
                                           shortcut: "⌥⌘R", keywords: "sync now") { $0.runAllConnectors() })
        }

        if let project = model.spaceProject {
            let name = project.name
            commands += [
                PaletteCommand(id: "theme", title: "Edit Theme of \(name)…", symbol: "paintpalette", shortcut: "⇧⌘T",
                               keywords: "color colour gradient grain") { $0.editTheme(of: project) },
                PaletteCommand(id: "icon", title: "Change Icon of \(name)…", symbol: "face.smiling", shortcut: "⌃⌘I",
                               keywords: "emoji symbol") { $0.changeIcon(of: project) },
                PaletteCommand(id: "rename-project", title: "Rename \(name)", symbol: "pencil", shortcut: "⌃⌘R",
                               keywords: "project") { $0.beginRename(project) },
                PaletteCommand(id: "settings", title: "Project Settings for \(name)…", symbol: "gearshape", shortcut: "⌥⌘,",
                               keywords: "key labels") { $0.projectBeingEdited = project },
                PaletteCommand(id: "module", title: "New Module in \(name)…", symbol: "shippingbox", shortcut: "⌃⌘M",
                               keywords: "create") { $0.newModule(in: project) },
                PaletteCommand(id: "archive", title: "Archive \(name)", symbol: "archivebox", shortcut: "⌃⌘A") {
                    $0.archiveProject(project)
                },
            ]
            commands.append(PaletteCommand(id: "hide-done", title: "Fold or Open the Done Columns", symbol: "checkmark.circle", shortcut: "⇧⌘D",
                                           keywords: "lanes finished show hide") { model in
                let isOpen = model.lanes.contains { $0.status == .done && !model.isFolded($0) }
                model.setDoneDisplay(isOpen ? .collapsed : .expanded)
            })
            for (index, tab) in ProjectTab.allCases.enumerated() {
                commands.append(PaletteCommand(id: "tab-\(tab)", title: "Go to \(tab.title)", symbol: tab.symbol,
                                               shortcut: "⌘\(index + 1)", keywords: name) { model in
                    model.destination = .project(project.id)
                    model.projectTab = tab
                })
            }
            commands.append(PaletteCommand(id: "new-page", title: "New Design Page in \(name)", symbol: "plus.rectangle.on.rectangle",
                                           keywords: "canvas diagram flow er") { model in
                model.destination = .project(project.id)
                model.projectTab = .design
                model.canvases.create(project)
            })
            commands.append(PaletteCommand(id: "add-prototype", title: "Add Prototype to \(name)…", symbol: "macwindow", shortcut: "⌘6",
                                           keywords: "design html") { model in
                model.destination = .project(project.id)
                model.projectTab = .design
                model.isAddingPrototype = true
            })
            commands.append(PaletteCommand(id: "insights", title: "Insights of \(name)", symbol: "chart.bar", shortcut: "⇧⌘Y",
                                           keywords: "analytics numbers finished weeks chart") { model in
                model.destination = .project(project.id)
                model.openInsights()
            })
            for layout in WorkLayout.allCases {
                commands.append(PaletteCommand(id: "layout-\(layout)", title: "Show Tasks as \(layout.title)",
                                               symbol: layout.symbol,
                                               keywords: layout == .gantt ? "board view layout timeline chart" : "board view layout") { model in
                    model.defaults.set(layout.rawValue, forKey: SettingKey.workLayout)
                    model.destination = .project(project.id)
                    model.projectTab = .workItems
                })
            }
            for layout in ModulesLayout.allCases {
                commands.append(PaletteCommand(id: "modules-\(layout)", title: "Show Modules as \(layout.title)",
                                               symbol: layout.symbol, keywords: "modules view cards list") { model in
                    model.defaults.set(layout.rawValue, forKey: SettingKey.modulesView)
                    model.destination = .project(project.id)
                    model.projectTab = .modules
                })
            }
            for (index, group) in SwimlaneGroup.allCases.enumerated() {
                commands.append(PaletteCommand(id: "swimlanes-\(group)", title: "Swimlanes: \(group.title)",
                                               symbol: "rectangle.grid.1x2", shortcut: "⌃⌥\(index + 1)",
                                               keywords: "board group rows") { model in
                    model.defaults.set(group.rawValue, forKey: SettingKey.swimlanes)
                    model.defaults.set(WorkLayout.kanban.rawValue, forKey: SettingKey.workLayout)
                    model.destination = .project(project.id)
                    model.projectTab = .workItems
                })
            }
        }

        if let task = model.selectedTask {
            let id = model.identifier(of: task)
            commands += [
                PaletteCommand(id: "open-task", title: "Open \(id) as a Page", symbol: "arrow.up.left.and.arrow.down.right", shortcut: "⌘O",
                               keywords: "full") { $0.openFull(task) },
                PaletteCommand(id: "copy-id", title: "Copy Id of \(id)", symbol: "doc.on.doc", keywords: "clipboard") { $0.copy(id, says: "\(id) copied") },
                PaletteCommand(id: "task-rename", title: "Rename \(id)", symbol: "pencil", shortcut: "⇧⌘R",
                               keywords: "title task") { $0.renamingTaskID = task.id },
                PaletteCommand(id: "task-add-link", title: "Add Link to \(id)…", symbol: "link", shortcut: "⌘L",
                               keywords: "blocks relates evidence dependency") { $0.taskAddingLink = task },
                PaletteCommand(id: "task-done", title: "Mark \(id) as Done", symbol: "checkmark.circle", shortcut: "⌘↩",
                               keywords: "complete finish close") { $0.setStatus(.done, of: task) },
                PaletteCommand(id: "task-pin", title: model.isPinned(.task, task.id, in: task.projectId)
                                   ? "Unpin \(id) from Sidebar" : "Pin \(id) to Sidebar",
                               symbol: "pin", keywords: "task") { model in
                    if model.isPinned(.task, task.id, in: task.projectId) {
                        model.unpin(.task, task.id)
                    } else {
                        model.pin(.task, task.id)
                    }
                },
                PaletteCommand(id: "task-archive", title: "Archive \(id)", symbol: "archivebox",
                               keywords: "hide remove task") { $0.archiveTask(task) },
                PaletteCommand(id: "task-delete", title: "Delete \(id)…", symbol: "trash", keywords: "remove task") {
                    $0.requestDelete(task)
                },
            ]
            if task.agentSession.holds {
                commands.append(PaletteCommand(id: "task-release", title: "Release \(id) from \(task.agent)",
                                               symbol: "sparkles", shortcut: "⌥⌘L", keywords: "agent claim unclaim") {
                    $0.releaseTask(task)
                })
            }
            // The task as it is when the choice is made: an agent may have changed it since the window opened.
            func now(_ model: AppModel) -> TaskItem { model.findTask(byID: task.id) ?? task }
            commands.append(PaletteCommand(id: "change-status", title: "Change Status of \(id)", symbol: "circle.lefthalf.filled",
                                           keywords: "move lane board", run: { _ in }, choices: { model in
                model.lanes(forProject: task.projectId).filter { $0.id != now(model).laneId }.map { lane in
                    PaletteCommand(id: "lane-\(lane.id)", title: lane.name, symbol: lane.status.symbol, keywords: lane.status.title,
                                   run: { $0.move(now($0), to: lane, at: 0) }, lane: lane)
                }
            }))
            commands.append(PaletteCommand(id: "set-priority", title: "Set Priority of \(id)", symbol: "chart.bar",
                                           keywords: "urgent high medium low important", run: { _ in }, choices: { model in
                Priority.all.filter { $0 != now(model).priority }.map { priority in
                    PaletteCommand(id: "priority-\(priority.word)", title: priority.title, symbol: "chart.bar",
                                   run: { $0.setPriority(priority, of: now($0)) }, priority: priority)
                }
            }))
            let modules = model.modules(forProject: task.projectId).filter { !$0.archived }
            if !modules.isEmpty {
                commands.append(PaletteCommand(id: "move-to-module", title: "Move \(id) to a Module", symbol: "shippingbox", keywords: "module change",
                                               run: { _ in }, choices: { model in
                    let current = now(model).moduleId
                    return modules.filter { $0.id != current }.map { module in
                        PaletteCommand(id: "module-\(module.id)", title: module.name, symbol: "shippingbox", run: { $0.put(.module(module), on: [task.id]) })
                    } + (current == nil ? [] : [
                        PaletteCommand(id: "module-none", title: "No module", symbol: "tray", run: { $0.put(.module(nil), on: [task.id]) }),
                    ])
                }))
            }
        }
        return commands
    }

    /// The commands offered before anything is typed, best first. The ones that can't run now are passed over.
    static func forPage(_ model: AppModel) -> [String] {
        if model.selectedTask != nil { return ["hand-off", "change-status", "copy-id", "task-done", "open-task", "set-priority"] }
        if model.selectedProject == nil { return ["new-task", "new-project", "all-projects", "import", "export"] }
        return switch model.projectTab {
        case .workItems: ["new-task", "hide-done", "insights", "hand-off", "layout-list"]
        case .design: ["add-prototype", "new-page", "hand-off", "new-task", "sidebar"]
        case .modules: ["module", "new-task", "modules-list", "modules-cards", "hand-off"]
        default: ["new-task", "hand-off", "settings", "module", "theme"]
        }
    }
}
