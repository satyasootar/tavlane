import SwiftUI

extension SettingsTab {
    var title: String {
        switch self {
        case .general: "General"
        case .appearance: "Appearance"
        case .board: "Tasks"
        case .agents: "Agents"
        case .data: "Data"
        case .connectors: "Connectors"
        case .about: "About"
        }
    }

    var symbol: String {
        switch self {
        case .general: "gearshape"
        case .appearance: "paintpalette"
        case .board: "checkmark.circle"
        case .agents: "sparkles"
        case .data: "externaldrive"
        case .connectors: "puzzlepiece.extension"
        case .about: "info.circle"
        }
    }
}

/// A control in the Settings window as search sees it. ⌘K lists the matches under Settings and opens
/// the pane with the control highlighted (`AppModel.revealedSetting`, `settingAnchor`). The window
/// takes its labels from here, so a result reads the same as the control it points to.
struct SettingEntry: Identifiable {
    let id: String
    let pane: SettingsTab
    let title: String
    var section: String?
    /// Words people search for that the title lacks: synonyms and the control's option names.
    var keywords = ""
    /// The line under it.
    var help = ""

    var isPane: Bool { id == Self.paneID(pane) }

    static func paneID(_ pane: SettingsTab) -> String { "pane-\(pane.rawValue)" }

    /// Where the control lives, as the result shows it: "Appearance › Page frame".
    var location: String {
        [pane.title, section].compactMap(\.self).joined(separator: " › ")
    }

    /// The settings matching `query`: every word must start a word of the title, section, or keywords.
    /// Matches in the title come first. There are about 30 entries, so a scan per keystroke is enough.
    static func matching(_ query: String) -> [SettingEntry] {
        let words = Self.words(in: query)
        guard !words.isEmpty else { return [] }
        let found = all.filter { matches(words, in: $0.title + " " + ($0.section ?? "") + " " + $0.keywords) }
        let inTitle = found.filter { matches(words, in: $0.title) }
        return inTitle + found.filter { entry in !inTitle.contains { $0.id == entry.id } }
    }

    private static func matches(_ words: [String], in text: String) -> Bool {
        let haystack = Self.words(in: text)
        return words.allSatisfy { word in haystack.contains { $0.hasPrefix(word) } }
    }

    private static func words(in text: String) -> [String] {
        text.folding(options: [.caseInsensitive, .diacriticInsensitive], locale: nil)
            .split(whereSeparator: { !$0.isLetter && !$0.isNumber })
            .map(String.init)
    }
}

extension SettingEntry {
    static let sidebarSection = "Sidebar"
    static let connectSection = "Connect an agent"
    static let pageFrameSection = "Page frame"
    static let showOnCardsSection = "Show on cards"
    static let appIconSection = "App icon"

    private static func options<Option: CaseIterable>(_ type: Option.Type, _ title: (Option) -> String) -> String {
        type.allCases.map(title).joined(separator: " ")
    }

    // General
    static let launchPage = SettingEntry(
        id: SettingKey.launchPage, pane: .general, title: "Open at launch",
        keywords: "start startup open " + options(LaunchPage.self, \.title),
        help: "What you see first.")
    static let newTaskPosition = SettingEntry(
        id: SettingKey.newTaskPosition, pane: .board, title: "New tasks are added",
        keywords: "new work item task position order " + options(NewTaskPosition.self, \.title),
        help: "Where they stand in the column.")
    static let commitDestination = SettingEntry(
        id: SettingKey.commitDestination, pane: .general, title: "Open commits in",
        keywords: "git repository github gitnav viewer",
        help: "Where a commit on a task opens.")
    static let confirmDeletes = SettingEntry(
        id: SettingKey.confirmDeletes, pane: .general, title: "Ask before deleting tasks",
        keywords: "confirm delete warning alert",
        help: "Off means Undo is your only safety net.")
    static let checkForUpdates = SettingEntry(
        id: SettingKey.checkForUpdates, pane: .general, title: "Check for updates automatically",
        keywords: "update upgrade new version release download install",
        help: "When Tavlane starts, at most once a day. Nothing about you is sent.")

    // Appearance
    static let appearance = SettingEntry(
        id: SettingKey.appearance, pane: .appearance, title: "Light or dark theme",
        keywords: "appearance mode dark light night system")
    static let accent = SettingEntry(
        id: SettingKey.accent, pane: .appearance, title: "Accent color",
        keywords: "colour tint highlight " + options(AccentChoice.self, \.title),
        help: "For selection, links, and live work.")
    static let textSize = SettingEntry(
        id: SettingKey.textSize, pane: .appearance, title: "Text size",
        keywords: "font larger smaller bigger zoom scale interface 80% 90% 100% 110% 125% 150%",
        help: "Also ⌘ with + or −, or ⌘ and the mouse wheel. For the main window.")
    static let interfaceStyle = SettingEntry(
        id: SettingKey.interfaceStyle, pane: .appearance, title: "Interface style",
        keywords: "buttons panels glass solid transparent " + options(SurfaceStyle.self, \.title),
        help: "Glass lets what is behind show through.")
    static let animations = SettingEntry(
        id: SettingKey.animations, pane: .appearance, title: "Animations",
        keywords: "motion movement transition reduce",
        help: "Also off when macOS is set to reduce motion.")
    static let density = SettingEntry(
        id: SettingKey.density, pane: .appearance, title: "Card density",
        keywords: "spacing size " + options(CardDensity.self, \.title),
        help: "Compact fits more on the board and list.")
    static let pageFrame = SettingEntry(
        id: SettingKey.pageFrame, pane: .appearance, title: "Frame around the page", section: pageFrameSection,
        keywords: "border inset window show hide")
    static let pageFrameWidth = SettingEntry(
        id: SettingKey.pageFrameWidth, pane: .appearance, title: "Frame width", section: pageFrameSection,
        keywords: "border margin inset size")
    static let pageCornerRadius = SettingEntry(
        id: SettingKey.pageCornerRadius, pane: .appearance, title: "Page corners", section: pageFrameSection,
        keywords: "corner radius rounded round")
    static let pageFrameInFullScreen = SettingEntry(
        id: SettingKey.pageFrameInFullScreen, pane: .appearance, title: "In full screen", section: pageFrameSection,
        keywords: "fullscreen " + options(FullScreenFrame.self, \.title))

    // Sidebar
    static let sidebarAutoHides = SettingEntry(
        id: SettingKey.sidebarAutoHides, pane: .general, title: "Show the hidden sidebar at the left edge", section: sidebarSection,
        keywords: "peek hover auto hide reveal mouse")
    static let themeTint = SettingEntry(
        id: SettingKey.themeTint, pane: .appearance, title: "Project theme",
        keywords: "color colour tint gradient " + options(ThemeTint.self, \.title),
        help: "Where the colors and grain of a project show.")
    static let swipeBetweenProjects = SettingEntry(
        id: SettingKey.swipeBetweenProjects, pane: .general, title: "Switch projects with a swipe", section: sidebarSection,
        keywords: "two finger scroll trackpad gesture space mouse button back forward",
        help: "Over the sidebar.")
    static let sidebarShowsUpNext = SettingEntry(
        id: SettingKey.sidebarShowsUpNext, pane: .general, title: "Show Up next", section: sidebarSection,
        keywords: "agent working card next task live",
        help: "The next task, or the one an agent is working on.")
    static let sidebarShowsPlanning = SettingEntry(
        id: SettingKey.sidebarShowsPlanning, pane: .general, title: "Show modules and labels", section: sidebarSection,
        keywords: "planning hide",
        help: "Under the pages, for one-click filters.")

    // Board
    static let cardStyle = SettingEntry(
        id: SettingKey.cardStyle, pane: .board, title: "Cards",
        keywords: "card style glass solid transparent " + options(SurfaceStyle.self, \.title),
        help: "Glass cards let the project's theme show through the board.")
    static let showTaskID = SettingEntry(
        id: SettingKey.showTaskID, pane: .board, title: "ID", section: showOnCardsSection,
        keywords: "card identifier kind")
    static let showPriority = SettingEntry(
        id: SettingKey.showPriority, pane: .board, title: "Priority", section: showOnCardsSection, keywords: "card")
    static let showLabels = SettingEntry(
        id: SettingKey.showLabels, pane: .board, title: "Labels", section: showOnCardsSection, keywords: "card tags")
    static let showDueDate = SettingEntry(
        id: SettingKey.showDueDate, pane: .board, title: "Due date", section: showOnCardsSection,
        keywords: "card deadline")
    static let showModule = SettingEntry(
        id: SettingKey.showModule, pane: .board, title: "Module", section: showOnCardsSection, keywords: "card")
    static let showBacklogColumn = SettingEntry(
        id: SettingKey.showBacklogColumn, pane: .board, title: "Show the Backlog as the first column of the Board",
        keywords: "lane hide",
        help: "Off keeps it out of the board.")
    static let doneWindow = SettingEntry(
        id: SettingKey.doneWindow, pane: .board, title: "Keep done tasks for",
        keywords: "lanes show finished completed hide old " + options(DoneWindow.self, \.title),
        help: "Older ones leave the board. They stay in Insights and search.")
    static let doneDisplay = SettingEntry(
        id: SettingKey.doneDisplay, pane: .board, title: "Done columns start",
        keywords: "fold collapse finished hide " + options(DoneDisplay.self, \.title),
        help: "Folded keeps the count in sight.")
    static let showKind = SettingEntry(
        id: SettingKey.showKind, pane: .board, title: "Type", section: showOnCardsSection, keywords: "card kind bug feature")
    static let showStartDate = SettingEntry(
        id: SettingKey.showStartDate, pane: .board, title: "Start date", section: showOnCardsSection, keywords: "card begin")
    static let showCreatedBy = SettingEntry(
        id: SettingKey.showCreatedBy, pane: .board, title: "Made by", section: showOnCardsSection, keywords: "card created agent")
    static let swimlanes = SettingEntry(
        id: SettingKey.swimlanes, pane: .board, title: "Swimlanes",
        keywords: "group row kanban " + options(SwimlaneGroup.self, \.title))

    // Data
    static let dataFile = SettingEntry(
        id: "dataFile", pane: .data, title: "Where your data is",
        keywords: "file location path folder sqlite database storage show in finder")
    static let automaticBackups = SettingEntry(
        id: SettingKey.automaticBackups, pane: .data, title: "Back up automatically every day",
        keywords: "backup daily",
        help: "One file next to your data. The newest 14 are kept.")
    static let lastBackup = SettingEntry(
        id: SettingKey.lastBackupAt, pane: .data, title: "Last backup",
        keywords: "back up now backups show restore")
    static let transfer = SettingEntry(
        id: "transfer", pane: .data, title: "Import and export",
        keywords: "json move copy another mac migrate",
        help: "One file with every project, task, and design. Images and prototype files stay here.")

    static let memory = SettingEntry(
        id: "memory", pane: .data, title: "Memory in use", keywords: "ram usage resource",
        help: "The window and the core. An open prototype has processes of its own.")
    static let disk = SettingEntry(
        id: "disk", pane: .data, title: "Space on disk", keywords: "size storage usage resource images",
        help: "Your data with its images and prototypes, and the backups.")

    // Agents
    static let agentCommand = SettingEntry(
        id: "agentCommand", pane: .agents, title: "The tavlane command", keywords: "cli terminal mcp agent path install remove uninstall")
    static let agentGuide = SettingEntry(
        id: "agentGuide", pane: .agents, title: "Instructions for any other AI", section: connectSection,
        keywords: "guide help agents.md claude.md prompt copy", help: "One text that explains the command. Paste it into AGENTS.md or CLAUDE.md.")
    static let agentAccess = SettingEntry(
        id: "agentAccess", pane: .agents, title: "What an agent may do", section: connectSection,
        keywords: "permission rights allowed delete safe security",
        help: "Over MCP: read, make, change, and archive tasks, diagrams, and prototypes. It can't delete, export, or approve. The command can also delete, when told to with --yes. Each change is in the task's activity.")
    static func toolID(_ tool: String) -> String { "tool-" + tool }

    // About
    static let version = SettingEntry(id: "version", pane: .about, title: "Version", keywords: "about release update number")
    static let whatsNew = SettingEntry(
        id: "whatsNew", pane: .about, title: "What is new", keywords: "release notes changelog changes", help: "The changes in each version.")
    static let privacy = SettingEntry(
        id: "privacy", pane: .about, title: "Privacy", keywords: "data tracking telemetry analytics policy online",
        help: "What is kept where, and when the app goes online.")
    static let source = SettingEntry(id: "source", pane: .about, title: "Source code", keywords: "github links website open", help: "On GitHub.")
    static let report = SettingEntry(
        id: "report", pane: .about, title: "Report a problem", keywords: "github links issue bug feedback",
        help: "Opens a new issue with your version filled in.")
    static let licences = SettingEntry(
        id: "licences", pane: .about, title: "Licenses", keywords: "licence license mit open source trademarks legal",
        help: "Of Tavlane and the parts it uses.")

    // Icon
    static let appIconLook = SettingEntry(
        id: SettingKey.appIconLook, pane: .appearance, title: "Icon look", section: appIconSection,
        keywords: "dock icon " + options(AppIconLook.self, \.title))
    static let appIcon = SettingEntry(
        id: SettingKey.appIcon, pane: .appearance, title: "App icon", section: appIconSection,
        keywords: "dock style " + options(AppIconStyle.self, \.title))

    /// Every pane, every control, then the installed connectors' settings, in window order.
    static var all: [SettingEntry] { fixed + connectorEntries }

    /// Each installed connector's settings, so search and ⌘K find "GitHub token". Set when the
    /// connectors load (`AppModel.reloadConnectors`).
    static var connectorEntries: [SettingEntry] = []

    /// The id of a connector's setting row.
    static func connectorID(_ connector: String, _ key: String) -> String { "connector.\(connector).\(key)" }

    private static let fixed: [SettingEntry] = SettingsTab.allCases.map { pane in
        SettingEntry(id: paneID(pane), pane: pane, title: "\(pane.title) Settings", keywords: "preferences")
    } + [
        launchPage, newTaskPosition, commitDestination, confirmDeletes, checkForUpdates,
        appearance, accent, textSize, interfaceStyle, animations, density, pageFrame, pageFrameWidth, pageCornerRadius, pageFrameInFullScreen,
        sidebarAutoHides, themeTint, swipeBetweenProjects, sidebarShowsUpNext, sidebarShowsPlanning,
        cardStyle, showTaskID, showPriority, showLabels, showDueDate, showModule, showKind, showStartDate,
        showCreatedBy, showBacklogColumn, swimlanes, doneDisplay, doneWindow,
        dataFile, automaticBackups, lastBackup, transfer, memory, disk,
        appIconLook, appIcon,
        agentCommand, agentGuide, agentAccess,
        version, whatsNew, privacy, source, report, licences,
    ] + AgentTool.all.map {
        SettingEntry(id: toolID($0.id), pane: .agents, title: $0.name, section: connectSection, keywords: "mcp server agent set-up setup test json")
    }
}

private struct RevealedSettingKey: EnvironmentKey {
    static let defaultValue: String? = nil
}

extension EnvironmentValues {
    /// The setting the Settings window is pointing out, from `AppModel.revealedSetting`.
    var revealedSetting: String? {
        get { self[RevealedSettingKey.self] }
        set { self[RevealedSettingKey.self] = newValue }
    }
}

/// A setting's name over its line of help.
struct SettingLabel: View {
    let entry: SettingEntry

    init(_ entry: SettingEntry) { self.entry = entry }

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(entry.title)
            if !entry.help.isEmpty { Text(entry.help).font(.caption).foregroundStyle(.secondary) }
        }
    }
}

/// The text under a section.
struct SettingNote: View {
    let text: String

    init(_ text: String) { self.text = text }

    var body: some View {
        Text(text)
            .font(.caption)
            .multilineTextAlignment(.leading)
            .frame(maxWidth: .infinity, alignment: .leading)
            .foregroundStyle(.secondary)
    }
}

extension View {
    /// Marks the row of `entry`, so search can scroll to it and point it out with a short highlight.
    func settingAnchor(_ entry: SettingEntry) -> some View {
        modifier(SettingAnchor(id: entry.id))
            .id(entry.id)
    }

    /// The same for a row made at run time, such as a connector's setting.
    func settingAnchor(id: String) -> some View {
        modifier(SettingAnchor(id: id))
            .id(id)
    }
}

private struct SettingAnchor: ViewModifier {
    let id: String
    @Environment(\.revealedSetting) private var revealed

    func body(content: Content) -> some View {
        content.background {
            if revealed == id {
                RoundedRectangle(cornerRadius: 6, style: .continuous)
                    .fill(.tint.opacity(0.2))
                    .padding(.horizontal, -6)
                    .padding(.vertical, -4)
                    .transition(.opacity)
            }
        }
    }
}
