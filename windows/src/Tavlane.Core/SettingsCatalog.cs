using System.Globalization;
using System.Text;

namespace Tavlane.Core;

/// <summary>
/// Every setting of the app, once: its group, its name, the line of help under it, and other words
/// to find it by. The Settings page is made from this list, so an entry can't be left out
/// (`SettingsPage.Control` throws for one it has no control for, which a test run writes to its log).
/// </summary>
public sealed record SettingEntry(string Id, SettingsTab Pane, string Title, string? Section = null, string Keywords = "", string Help = "")
{
    public const string SidebarSection = "Sidebar";
    public const string PageFrameSection = "Page frame";
    public const string ConnectSection = "Connect an agent";
    public const string BackupsSection = "Backups";

    public bool IsPane => Id == PaneId(Pane);

    public string Location => Section is null ? Pane.ToString() : $"{Pane} › {Section}";

    public static string PaneId(SettingsTab pane) => $"pane-{AppSettings.RawValue(pane)}";

    /// The group kept as the last one open. Before OB-67 there were Sidebar, Board, and Icon too.
    public static SettingsTab SavedPane(string saved) => saved switch
    {
        "board" => SettingsTab.Tasks,
        "icon" => SettingsTab.Appearance,
        _ => Enum.TryParse<SettingsTab>(saved, ignoreCase: true, out var tab) && Enum.IsDefined(tab) ? tab : SettingsTab.General,
    };

    public static LineIcon PaneIcon(SettingsTab pane) => pane switch
    {
        SettingsTab.General => LineIcon.Settings,
        SettingsTab.Appearance => LineIcon.Moon,
        SettingsTab.Tasks => LineIcon.TaskDone,
        SettingsTab.Agents => LineIcon.Sparkle,
        SettingsTab.Data => LineIcon.Database,
        _ => LineIcon.Book,
    };

    private static string Options<T>(Func<T, string> title) where T : struct, Enum =>
        string.Join(' ', Enum.GetValues<T>().Select(title));

    public static readonly SettingEntry LaunchPage = new(
        SettingKey.LaunchPage, SettingsTab.General, "Open at start",
        Keywords: "start startup with page " + Options<Tavlane.Core.LaunchPage>(v => v.Title()),
        Help: "What you see first.");
    public static readonly SettingEntry NewTaskPosition = new(
        SettingKey.NewTaskPosition, SettingsTab.Tasks, "New tasks are added",
        Keywords: "new work item task position order lane top bottom",
        Help: "Where they stand in the column.");
    public static readonly SettingEntry ConfirmDeletes = new(
        SettingKey.ConfirmDeletes, SettingsTab.General, "Ask before deleting",
        Keywords: "confirm delete tasks warning alert",
        Help: "Off means Undo is your only safety net.");
    public static readonly SettingEntry CheckForUpdates = new(
        SettingKey.CheckForUpdates, SettingsTab.General, "Check for updates",
        Keywords: "update upgrade new version release download install",
        Help: "At start and every hour. Nothing about you is sent.");
    public static readonly SettingEntry CommandPath = new(
        "commandPath", SettingsTab.Agents, "The tavlane command",
        Keywords: "cli command terminal mcp agent path install remove uninstall");
    public static readonly SettingEntry CopyMcpCommand = new(
        "copyMcpCommand", SettingsTab.Agents, "Claude Code", ConnectSection,
        Keywords: "mcp server agent wsl windows clipboard set-up setup test check works",
        Help: "Run it once in a terminal.");

    public static readonly SettingEntry Appearance = new(
        SettingKey.Appearance, SettingsTab.Appearance, "Light or dark theme",
        Keywords: "appearance mode night system");
    public static readonly SettingEntry Accent = new(
        SettingKey.Accent, SettingsTab.Appearance, "Accent colour",
        Keywords: "colour highlight tint " + Options<AccentChoice>(v => v.Title()),
        Help: "For selection, links and live work.");
    public static readonly SettingEntry Density = new(
        SettingKey.Density, SettingsTab.Appearance, "Density",
        Keywords: "spacing size " + Options<CardDensity>(v => v.Title()),
        Help: "Compact fits more on the board and list.");
    public static readonly SettingEntry TextSize = new(
        SettingKey.TextSize, SettingsTab.Appearance, "Text size",
        Keywords: "font larger smaller bigger zoom scale interface " + string.Join(" ", Core.TextSize.Steps.Select(Core.TextSize.Title)),
        Help: "Also Ctrl with + or \u2212, or Ctrl and the mouse wheel.");
    public static readonly SettingEntry TintedOverlays = new(
        SettingKey.TintedOverlays, SettingsTab.Appearance, "Tinted search and menus",
        Keywords: "overlay palette menu experimental appearance",
        Help: "Menus take a little of the project theme.");
    public static readonly SettingEntry Animations = new(
        SettingKey.Animations, SettingsTab.Appearance, "Animations",
        Keywords: "motion movement reduce transitions effects",
        Help: "Also off when Windows is set to show less movement.");
    public static readonly SettingEntry PageFrame = new(
        SettingKey.PageFrame, SettingsTab.Appearance, "Frame around the page",
        Keywords: "border inset card rounded",
        Help: "Shows the project theme on all four sides.");
    public static readonly SettingEntry PageFrameWidth = new(
        SettingKey.PageFrameWidth, SettingsTab.Appearance, "Frame width", PageFrameSection,
        Keywords: "border size padding inset");
    public static readonly SettingEntry PageCornerRadius = new(
        SettingKey.PageCornerRadius, SettingsTab.Appearance, "Page corners", PageFrameSection,
        Keywords: "radius round rounded");
    public static readonly SettingEntry PageFrameInFullScreen = new(
        SettingKey.PageFrameInFullScreen, SettingsTab.Appearance, "In full screen", PageFrameSection,
        Keywords: "fullscreen " + Options<FullScreenFrame>(v => v.Title()));

    public static readonly SettingEntry SidebarAutoHides = new(
        SettingKey.SidebarAutoHides, SettingsTab.General, "Show it at the left edge when hidden", SidebarSection,
        Keywords: "peek hover auto hide",
        Help: "Move the pointer to the edge and it slides in.");
    public static readonly SettingEntry ThemeTint = new(
        SettingKey.ThemeTint, SettingsTab.Appearance, "Project theme",
        Keywords: "color colour tint gradient " + Options<Tavlane.Core.ThemeTint>(v => v.Title()),
        Help: "Where the colours and grain of a project show.");
    public static readonly SettingEntry SwipeBetweenProjects = new(
        SettingKey.SwipeBetweenProjects, SettingsTab.General, "Switch projects by scrolling", SidebarSection,
        Keywords: "swipe touchpad trackpad gesture space shift",
        Help: "Scroll sideways over the sidebar, or hold Shift and scroll.");
    public static readonly SettingEntry SidebarShowsPlanning = new(
        SettingKey.SidebarShowsPlanning, SettingsTab.General, "Show modules and labels", SidebarSection,
        Keywords: "planning hide",
        Help: "Under the pages, for one click filters.");
    public static readonly SettingEntry SidebarShowsUpNext = new(
        SettingKey.SidebarShowsUpNext, SettingsTab.General, "Show Up next", SidebarSection,
        Keywords: "card next item agent working hide",
        Help: "The next task, or the one an agent is working on.");

    public static readonly SettingEntry CardStyle = new(
        SettingKey.CardStyle, SettingsTab.Tasks, "Cards",
        Keywords: "card style acrylic transparent " + Options<Tavlane.Core.CardStyle>(v => v.Title()),
        Help: "Glass lets the project theme shine through.");
    public static readonly SettingEntry CardsShow = new(
        "cardsShow", SettingsTab.Tasks, "Cards show",
        Keywords: "card type id identifier kind priority labels tags due date deadline module agents ai provider logo created finished claude codex gemini",
        Help: "What you see on the board before you open a task.");
    public static readonly SettingEntry ShowBacklogColumn = new(
        SettingKey.ShowBacklogColumn, SettingsTab.Tasks, "Backlog as the first column",
        Keywords: "lane hide",
        Help: "Off keeps it out of the board.");
    public static readonly SettingEntry DoneDisplay = new(
        SettingKey.DoneDisplay, SettingsTab.Tasks, "Done column",
        Keywords: "lanes finished completed settled minimize collapse expand rail hide " + Options<Tavlane.Core.DoneDisplay>(v => v.Title()),
        Help: "Folded keeps the count in sight.");
    public static readonly SettingEntry DoneWindow = new(
        SettingKey.DoneWindow, SettingsTab.Tasks, "Keep done tasks for",
        Keywords: "finished completed hide old stay days " + Options<Tavlane.Core.DoneWindow>(v => v.Title()),
        Help: "Older ones leave the board. They stay in Insights and search.");

    public static readonly SettingEntry DataFile = new(
        "dataFile", SettingsTab.Data, "Where your data is",
        Keywords: "location path folder sqlite database storage show in explorer open size");
    public static readonly SettingEntry AutomaticBackups = new(
        SettingKey.AutomaticBackups, SettingsTab.Data, "Back up every day", BackupsSection,
        Keywords: "backup daily",
        Help: $"One file next to your data. The newest {Backups.Kept} are kept.");
    public static readonly SettingEntry LastBackup = new(
        SettingKey.LastBackupAt, SettingsTab.Data, "Last backup", BackupsSection,
        Keywords: "back up now backups show restore");
    public static readonly SettingEntry Export = new(
        "export", SettingsTab.Data, "Export",
        Keywords: "json save copy another computer mac migrate",
        Help: "One file with every project, task and design. Images and prototype files stay here.");
    public static readonly SettingEntry Import = new(
        "import", SettingsTab.Data, "Import",
        Keywords: "json move restore another computer mac migrate replace merge",
        Help: "From a Tavlane export. It asks before anything changes.");

    public static readonly SettingEntry PrototypeData = new(
        "prototypeData", SettingsTab.Data, "Prototype pages",
        Keywords: "clear web view webview2 cache stored data pictures storage delete free space",
        Help: "What prototypes saved while you tried them.");

    public static readonly SettingEntry McpWsl = new(
        "mcpWsl", SettingsTab.Agents, "Claude Code in WSL", ConnectSection,
        Keywords: "mcp server agent linux wsl clipboard set-up setup test",
        Help: "Run it once in the WSL terminal. It uses this app's data.");
    public static readonly SettingEntry McpCodex = new(
        "mcpCodex", SettingsTab.Agents, "Codex", ConnectSection,
        Keywords: "openai mcp server agent clipboard set-up setup test",
        Help: "Run it once in a terminal.");
    public static readonly SettingEntry McpGemini = new(
        "mcpGemini", SettingsTab.Agents, "Gemini CLI", ConnectSection,
        Keywords: "google mcp server agent clipboard set-up setup test",
        Help: "Run it once in a terminal.");
    public static readonly SettingEntry McpAntigravity = new(
        "mcpAntigravity", SettingsTab.Agents, "Antigravity", ConnectSection,
        Keywords: "google agy json mcp server agent clipboard set-up setup test",
        Help: "Paste it into .gemini\\config\\mcp_config.json in your user folder.");
    public static readonly SettingEntry McpJson = new(
        "mcpJson", SettingsTab.Agents, "Cursor and others", ConnectSection,
        Keywords: "json mcp server agent clipboard set-up setup test",
        Help: "Paste it into the tool's mcp.json.");
    public static readonly SettingEntry McpVsCode = new(
        "mcpVsCode", SettingsTab.Agents, "VS Code", ConnectSection,
        Keywords: "github copilot visual studio code json mcp server agent clipboard set-up setup test",
        Help: "Run MCP: Open User Configuration in VS Code and paste it there.");
    public static readonly SettingEntry McpCopilot = new(
        "mcpCopilot", SettingsTab.Agents, "Copilot CLI", ConnectSection,
        Keywords: "github mcp server agent clipboard set-up setup test",
        Help: "Run it once in a terminal.");
    public static readonly SettingEntry McpClaudeDesktop = new(
        "mcpClaudeDesktop", SettingsTab.Agents, "Claude Desktop", ConnectSection,
        Keywords: "anthropic json mcp server agent clipboard set-up setup test",
        Help: "Paste it into claude_desktop_config.json (Settings, Developer, Edit Config), then restart Claude.");
    public static readonly SettingEntry McpWindsurf = new(
        "mcpWindsurf", SettingsTab.Agents, "Windsurf", ConnectSection,
        Keywords: "codeium cascade json mcp server agent clipboard set-up setup test",
        Help: "Paste it into .codeium\\windsurf\\mcp_config.json in your user folder.");
    public static readonly SettingEntry McpOpenCode = new(
        "mcpOpenCode", SettingsTab.Agents, "OpenCode", ConnectSection,
        Keywords: "json mcp server agent clipboard set-up setup test",
        Help: "Paste it into opencode.json or opencode.jsonc in .config\\opencode in your user folder.");
    public static readonly SettingEntry McpKiro = new(
        "mcpKiro", SettingsTab.Agents, "Kiro", ConnectSection,
        Keywords: "aws amazon json mcp server agent clipboard set-up setup test",
        Help: "Paste it into .kiro\\settings\\mcp.json in your user folder.");
    public static readonly SettingEntry McpQwen = new(
        "mcpQwen", SettingsTab.Agents, "Qwen Code", ConnectSection,
        Keywords: "alibaba mcp server agent clipboard set-up setup test",
        Help: "Run it once in a terminal.");
    public static readonly SettingEntry AgentAccess = new(
        "agentAccess", SettingsTab.Agents, "What an agent may do",
        Keywords: "permission rights allowed delete safe security",
        Help: "Over MCP: read, make, change and archive tasks, diagrams and prototypes. It can't delete, export or approve. The command can also delete, when told to with --yes. Each change is in the task's activity.");
    public static readonly SettingEntry AgentInstructions = new(
        "agentInstructions", SettingsTab.Agents, "Instructions for any other AI",
        Keywords: "guide help agents.md claude.md prompt copy",
        Help: "One text that explains the command. Paste it into AGENTS.md or CLAUDE.md.");
    public static readonly SettingEntry ResourceUse = new(
        "resourceUse", SettingsTab.Data, "Memory in use",
        Keywords: "ram cpu processor usage resource",
        Help: "The window, the core and open prototypes.");
    public static readonly SettingEntry DiskUse = new(
        "diskUse", SettingsTab.Data, "Space on disk",
        Keywords: "size storage usage resource images project",
        Help: "The app and your data, project by project.");
    public static readonly SettingEntry Version = new(
        "version", SettingsTab.About, "Version",
        Keywords: "about release update number");
    public static readonly SettingEntry WhatsNew = new(
        "whatsNew", SettingsTab.About, "What is new",
        Keywords: "release notes changelog changes",
        Help: "The changes in each version.");
    public static readonly SettingEntry Licences = new(
        "licences", SettingsTab.About, "Licences",
        Keywords: "license mit open source trademarks legal",
        Help: "Of Tavlane and the parts it uses.");
    public static readonly SettingEntry Privacy = new(
        "privacy", SettingsTab.About, "Privacy",
        Keywords: "data tracking telemetry analytics policy online",
        Help: "What is kept where, and when the app goes online.");
    public static readonly SettingEntry SourceCode = new(
        "sourceCode", SettingsTab.About, "Source code",
        Keywords: "github links website open",
        Help: "On GitHub.");
    public static readonly SettingEntry Report = new(
        "report", SettingsTab.About, "Report a problem",
        Keywords: "github links issue bug feedback",
        Help: "Opens a new issue with your version filled in.");

    /// In the order the page shows them.
    /// The Microsoft Store updates its version, so there is no switch for that there.
    public static IReadOnlyList<SettingEntry> All => ProjectStore.IsStoreVersion ? storeVersion ??= Every.Where(entry => entry != CheckForUpdates).ToList() : Every;
    private static IReadOnlyList<SettingEntry>? storeVersion;

    private static readonly IReadOnlyList<SettingEntry> Every = Enum.GetValues<SettingsTab>()
        .Select(pane => new SettingEntry(PaneId(pane), pane, $"{pane} Settings", Keywords: "preferences"))
        .Concat(new[]
        {
            LaunchPage, ConfirmDeletes, CheckForUpdates, SidebarAutoHides, SwipeBetweenProjects, SidebarShowsPlanning, SidebarShowsUpNext,
            Appearance, Accent, TextSize, Density, ThemeTint, PageFrame, PageFrameWidth, PageCornerRadius, PageFrameInFullScreen, TintedOverlays, Animations,
            NewTaskPosition, CardStyle, CardsShow, ShowBacklogColumn, DoneDisplay, DoneWindow,
            CommandPath, CopyMcpCommand, McpWsl, McpCodex, McpGemini, McpAntigravity, McpJson, McpVsCode, McpCopilot, McpClaudeDesktop, McpWindsurf, McpOpenCode, McpKiro, McpQwen, AgentInstructions, AgentAccess,
            DataFile, Export, Import, PrototypeData, ResourceUse, DiskUse, AutomaticBackups, LastBackup,
            Version, WhatsNew, Privacy, SourceCode, Report, Licences,
        })
        .ToList();

    public static List<SettingEntry> Matching(string query)
    {
        var words = Words(query);
        if (words.Count == 0) return new List<SettingEntry>();
        var found = All.Where(entry => Matches(words, $"{entry.Title} {entry.Section ?? ""} {entry.Keywords}")).ToList();
        var inTitle = found.Where(entry => Matches(words, entry.Title)).ToList();
        var inTitleIds = inTitle.Select(entry => entry.Id).ToHashSet();
        return inTitle.Concat(found.Where(entry => !inTitleIds.Contains(entry.Id))).ToList();
    }

    private static bool Matches(IReadOnlyList<string> words, string text)
    {
        var haystack = Words(text);
        return words.All(word => haystack.Any(token => token.StartsWith(word, StringComparison.Ordinal)));
    }

    private static List<string> Words(string text)
    {
        var folded = Fold(text);
        var result = new List<string>();
        var start = -1;
        for (var i = 0; i < folded.Length; i++)
        {
            var isWordChar = char.IsLetterOrDigit(folded[i]);
            if (isWordChar && start < 0) start = i;
            else if (!isWordChar && start >= 0)
            {
                result.Add(folded[start..i]);
                start = -1;
            }
        }
        if (start >= 0) result.Add(folded[start..]);
        return result;
    }

    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(ch));
        }
        return builder.ToString();
    }
}
