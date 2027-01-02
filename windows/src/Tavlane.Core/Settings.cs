using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tavlane.Core;

public static class SettingKey
{
    public const string Appearance = "appearance";
    public const string Accent = "accent";
    public const string TintedOverlays = "tintedOverlays";
    public const string Density = "cardDensity";
    public const string ShowTaskId = "showTaskID";
    public const string ShowPriority = "showPriority";
    public const string ShowDueDate = "showDueDate";
    public const string ShowLabels = "showLabels";
    public const string ShowModule = "showModule";
    public const string ShowAgents = "showAgents";
    /// On a Board card, off unless View turns them on: the type's icon (a bug always shows), the start date, who made the task.
    public const string ShowKind = "showKind";
    public const string ShowStartDate = "showStartDate";
    public const string ShowCreatedBy = "showCreatedBy";
    public const string ShowBacklogColumn = "showBacklogColumn";
    public const string DoneDisplay = "doneDisplay";
    public const string WorkLayout = "workLayout";
    public const string GanttScale = "ganttScale";
    public const string FoldedLanes = "foldedLanes";
    /// Design pages and prototypes in the sidebar, as `<project id>/C1` and `/P3`, for all projects: like their files, on this device only.
    public const string PinnedDesigns = "pinnedDesigns";
    public const string RecentFolders = "recentFolders";
    /// What was opened last, for Ctrl K.
    public const string RecentlyOpened = "recentlyOpened";
    public const string CalendarLayout = "calendarLayout";
    public const string CalendarFirstDay = "calendarFirstDay";
    /// The Calendar's No date column folded to a strip.
    public const string CalendarNoDateFolded = "calendarNoDateFolded";
    public const string SheetSort = "sheetSort";
    public const string SheetHidden = "sheetHidden";
    public const string SheetWidths = "sheetWidths";
    public const string SheetOrder = "sheetOrder";
    // The Insights page's two choices, for every project: it also opens from Home, where no board is in use.
    public const string AnalyticsSpan = "analyticsSpan";
    public const string AnalyticsArchived = "analyticsArchived";
    public const string DoneWindow = "doneWindow";
    public const string Swimlanes = "swimlanes";
    public const string LaunchPage = "launchPage";
    public const string ModulesView = "modulesView";
    public const string LastProjectId = "lastProjectID";
    /// The new project whose Overview shows Give your AI access, until the card is closed.
    public const string AccessCard = "accessCardProjectID";
    public const string NewTaskPosition = "newTaskPosition";
    public const string ConfirmDeletes = "confirmDeletes";
    public const string AutomaticBackups = "automaticBackups";
    public const string LastBackupAt = "lastBackupAt";
    public const string CheckForUpdates = "checkForUpdates";
    public const string LastUpdateCheckAt = "lastUpdateCheckAt";
    /// For test runs: the seconds between automatic update checks, in place of an hour.
    public const string UpdateCheckSeconds = "updateCheckSeconds";
    public const string SettingsTab = "settingsTab";
    public const string SwipeBetweenProjects = "swipeBetweenProjects";
    /// Movement in the app: off, everything lands at once (Windows' own Animation effects setting does the same).
    public const string Animations = "animations";
    /// How large the app is drawn, text and everything around it: 1 is 100% (`TextSize`).
    public const string TextSize = "textSize";
    public const string ThemeTint = "themeTint";
    public const string SidebarShowsPlanning = "sidebarShowsPlanning";
    public const string SidebarShowsUpNext = "sidebarShowsUpNext";
    public const string SidebarWidth = "sidebarWidth";
    /// The task panel's width, as it was last dragged to (340 to 640).
    public const string PanelWidth = "panelWidth";
    /// The parts of a hand-off turned off, by kind: `handOffOff.task`, `.project`, `.diagram`, each a list with commas.
    public const string HandOffOff = "handOffOff";
    public const string FoldedSidebarSections = "foldedSidebarSections";
    public const string SidebarAutoHides = "sidebarAutoHides";
    public const string CardStyle = "cardStyle";
    public const string BoardPrefs = "boardPrefs";
    public const string PageFrame = "pageFrame";
    public const string PageFrameWidth = "pageFrameWidth";
    public const string PageCornerRadius = "pageCornerRadius";
    public const string PageFrameInFullScreen = "pageFrameInFullScreen";
    public const string WindowBounds = "windowBounds";
}

public static class Sidebar
{
    public const double DefaultWidth = 224;
    public const double MinWidth = 200;
    public const double MaxWidth = 320;
    /// The strip of icons that stands in for a hidden sidebar.
    public const double RailWidth = 52;
    /// Under this window width the sidebar is the strip, whatever the setting says.
    public const double RailBelow = 860;
}

/// The sizes the app's text can have. The whole window is drawn larger or smaller, so rows, cards, and
/// icons keep their proportions, and a page with less room adapts as it does in a narrower window.
public static class TextSize
{
    public static readonly double[] Steps = [0.8, 0.9, 1, 1.1, 1.25, 1.5];

    /// The step nearest to what is stored: a file edited by hand can say anything.
    public static double Of(AppSettings settings)
    {
        var stored = settings.Double(SettingKey.TextSize);
        return double.IsFinite(stored) && stored > 0 ? Steps.MinBy(step => Math.Abs(step - stored)) : 1;
    }

    /// The next larger (`by` 1) or smaller (-1) size; the last one stays.
    public static double Next(double size, int by) => Steps[Math.Clamp(Array.IndexOf(Steps, size) + by, 0, Steps.Length - 1)];

    public static string Title(double size) => $"{Math.Round(size * 100)}%";
}

public static class PageFrame
{
    public const double DefaultWidth = 8;
    public const double DefaultCornerRadius = 10;
    public const double MinWidth = 2, MaxWidth = 16;
    public const double MinCorner = 0, MaxCorner = 20;
}

public static class BoardSettings
{
    public static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
    {
        SettingKey.Density,
        SettingKey.ShowTaskId,
        SettingKey.ShowPriority,
        SettingKey.ShowDueDate,
        SettingKey.ShowLabels,
        SettingKey.ShowModule,
        SettingKey.ShowAgents,
        SettingKey.ShowKind,
        SettingKey.ShowStartDate,
        SettingKey.ShowCreatedBy,
        SettingKey.ShowBacklogColumn,
        SettingKey.DoneDisplay,
        SettingKey.WorkLayout,
        SettingKey.GanttScale,
        SettingKey.FoldedLanes,
        SettingKey.CalendarLayout,
        SettingKey.CalendarFirstDay,
        SettingKey.SheetSort,
        SettingKey.SheetHidden,
        SettingKey.SheetWidths,
        SettingKey.SheetOrder,
        SettingKey.DoneWindow,
        SettingKey.Swimlanes,
        SettingKey.CardStyle,
    };

    public static bool IsKey(string key) => Keys.Contains(key);
}

public sealed class AppSettings
{
    private static readonly Dictionary<string, JsonNode> Defaults = new()
    {
        [SettingKey.Appearance] = "system",
        [SettingKey.Accent] = "project",
        [SettingKey.TintedOverlays] = false,
        [SettingKey.AnalyticsArchived] = true,
        [SettingKey.Density] = "comfortable",
        [SettingKey.ShowTaskId] = true,
        [SettingKey.ShowPriority] = true,
        [SettingKey.ShowDueDate] = true,
        [SettingKey.ShowLabels] = true,
        [SettingKey.ShowModule] = true,
        [SettingKey.ShowAgents] = true,
        [SettingKey.ShowKind] = false,
        [SettingKey.ShowStartDate] = false,
        [SettingKey.ShowCreatedBy] = false,
        [SettingKey.ShowBacklogColumn] = true,
        [SettingKey.DoneDisplay] = "collapsed",
        [SettingKey.WorkLayout] = "kanban",
        [SettingKey.DoneWindow] = "month",
        [SettingKey.Swimlanes] = "none",
        [SettingKey.LaunchPage] = "lastProject",
        [SettingKey.ModulesView] = "cards",
        [SettingKey.NewTaskPosition] = "bottom",
        [SettingKey.ConfirmDeletes] = true,
        [SettingKey.AutomaticBackups] = true,
        [SettingKey.CheckForUpdates] = true,
        [SettingKey.SwipeBetweenProjects] = true,
        [SettingKey.ThemeTint] = "window",
        [SettingKey.Animations] = true,
        [SettingKey.TextSize] = 1.0,
        [SettingKey.SidebarShowsPlanning] = true,
        [SettingKey.SidebarShowsUpNext] = false,
        [SettingKey.SidebarWidth] = Sidebar.DefaultWidth,
        [SettingKey.PanelWidth] = 400.0,
        [SettingKey.FoldedSidebarSections] = "",
        [SettingKey.SidebarAutoHides] = true,
        [SettingKey.CardStyle] = "glass",
        [SettingKey.PageFrame] = false,
        [SettingKey.PageFrameWidth] = PageFrame.DefaultWidth,
        [SettingKey.PageCornerRadius] = PageFrame.DefaultCornerRadius,
        [SettingKey.PageFrameInFullScreen] = "keep",
        [SettingKey.SettingsTab] = "general",
        [SettingKey.SheetHidden] = Spreadsheet.DefaultHidden,
    };

    private readonly string? path;
    private readonly JsonObject values;
    private readonly object gate = new();
    private string? boardProjectId;

    public event Action<string>? Changed;

    public string? BoardProjectId
    {
        get { lock (gate) return boardProjectId; }
    }

    private AppSettings(string? path, JsonObject values)
    {
        this.path = path;
        this.values = values;
    }

    public void UseBoardProject(string? projectId)
    {
        lock (gate)
        {
            if (boardProjectId == projectId) return;
            boardProjectId = projectId;
        }
        Changed?.Invoke(SettingKey.BoardPrefs);
    }

    public static AppSettings Load(string path)
    {
        JsonObject values;
        try
        {
            values = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            values = new JsonObject();
        }
        return new AppSettings(path, values);
    }

    public static AppSettings ForTest(string path, string? assignments)
    {
        var settings = new AppSettings(path, new JsonObject());
        foreach (var pair in (assignments ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length != 2) continue;
            JsonNode value = bool.TryParse(parts[1], out var flag) ? flag
                : double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number
                : parts[1];
            settings.values[parts[0]] = value;
        }
        settings.Save();
        return settings;
    }

    public static AppSettings InMemory() => new(null, new JsonObject());

    public string String(string key)
    {
        var node = Node(key);
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node?.ToString() ?? "";
    }

    public bool Bool(string key)
    {
        var node = Node(key);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag)) return flag;
            if (value.TryGetValue<string>(out var text)) return text == "true" || text == "1";
            if (value.TryGetValue<double>(out var number)) return number != 0;
        }
        return false;
    }

    public double Double(string key)
    {
        var node = Node(key);
        if (node is JsonValue value)
        {
            if (value.TryGetValue<double>(out var number)) return number;
            if (value.TryGetValue<string>(out var text) && double.TryParse(text, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)) return parsed;
        }
        return 0;
    }

    public T Choice<T>(string key, T fallback) where T : struct, Enum =>
        Enum.TryParse<T>(String(key), ignoreCase: true, out var value) && Enum.IsDefined(value) ? value : fallback;

    public bool Has(string key)
    {
        lock (gate)
        {
            if (BoardSettings.IsKey(key) && boardProjectId is { } id && ProjectBoard(id, create: false) is { } prefs && prefs.ContainsKey(key))
                return true;
            return values.ContainsKey(key);
        }
    }

    public void Set(string key, string value) => Put(key, value);
    public void Set(string key, bool value) => Put(key, value);
    public void Set(string key, double value) => Put(key, value);
    public void Set<T>(string key, T value) where T : struct, Enum => Put(key, RawValue(value));

    public static string RawValue<T>(T value) where T : struct, Enum
    {
        var name = value.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private JsonNode? Node(string key)
    {
        lock (gate)
        {
            if (BoardSettings.IsKey(key) && boardProjectId is { } id
                && ProjectBoard(id, create: false) is { } prefs
                && prefs.TryGetPropertyValue(key, out var projectNode) && projectNode is not null)
                return projectNode;
            if (values.TryGetPropertyValue(key, out var node) && node is not null) return node;
        }
        return Defaults.TryGetValue(key, out var fallback) ? fallback : null;
    }

    private JsonObject? ProjectBoard(string projectId, bool create)
    {
        if (values[SettingKey.BoardPrefs] is not JsonObject prefs)
        {
            if (!create) return null;
            prefs = new JsonObject();
            values[SettingKey.BoardPrefs] = prefs;
        }
        if (prefs[projectId] is JsonObject project) return project;
        if (!create) return null;
        project = new JsonObject();
        prefs[projectId] = project;
        return project;
    }

    private void Put(string key, JsonNode value)
    {
        lock (gate)
        {
            if (BoardSettings.IsKey(key) && boardProjectId is { } id)
            {
                var prefs = ProjectBoard(id, create: true)!;
                if (prefs.TryGetPropertyValue(key, out var old) && JsonNode.DeepEquals(old, value)) return;
                prefs[key] = value;
            }
            else
            {
                if (values.TryGetPropertyValue(key, out var old) && JsonNode.DeepEquals(old, value)) return;
                values[key] = value;
            }
        }
        Save();
        Changed?.Invoke(key);
    }

    private void Save()
    {
        if (path is null) return;
        string text;
        lock (gate) text = values.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public enum AppAppearance { System, Light, Dark }

/// Where the accent comes from: the open project's own colour (the default), Windows, or one colour.
public enum AccentChoice { System, Indigo, Blue, Purple, Pink, Red, Orange, Green, Teal, Graphite, Project }

public enum CardDensity { Comfortable, Compact }

public enum DoneWindow { Week, Month, All }

public enum DoneDisplay { Expanded, Collapsed, Hidden }

public enum SwimlaneGroup { None, Module, Priority, Label }

public enum LaunchPage { Home, LastProject }
/// How the Modules tab shows a project's modules.
public enum ModulesView { Cards, List }

public enum WorkLayout { Kanban, List, Gantt, Calendar, Spreadsheet }

public static class GanttScales
{
    public static string Tip(this GanttScale scale) => scale switch
    {
        GanttScale.Week => "About a week and a half",
        GanttScale.Month => "About three weeks",
        _ => "About two months",
    };
}

public static class WorkLayouts
{
    /// The views of Tasks in the order the page bar shows them (Board, List, Table, Calendar, Timeline): Ctrl+Shift+1 is the first.
    /// Not Ctrl+Alt: that is AltGr, which types a character with a number key on many keyboard
    /// layouts (German ² ³ { [ ] }, Turkish # $, Czech and Hungarian accents), and the shortcut would eat it.
    public static readonly WorkLayout[] All = { WorkLayout.Kanban, WorkLayout.List, WorkLayout.Spreadsheet, WorkLayout.Calendar, WorkLayout.Gantt };

    public static string Shortcut(this WorkLayout layout) => $"Ctrl Shift {Array.IndexOf(All, layout) + 1}";
}

public enum CardStyle { Solid, Glass }

public enum FullScreenFrame { Keep, Hide }

public enum NewTaskPosition { Top, Bottom }

public enum ThemeTint { Window, Sidebar, Off }

public enum SettingsTab { General, Appearance, Tasks, Agents, Data, About }

public static class SettingTitles
{
    public static string Title(this AppAppearance value) => value switch { AppAppearance.Light => "Light", AppAppearance.Dark => "Dark", _ => "System" };
    public static string Title(this AccentChoice value) => value switch
    {
        AccentChoice.System => "Windows accent colour",
        AccentChoice.Project => "Project colour",
        _ => value.ToString(),
    };
    public static string? Hex(this AccentChoice value) => value switch
    {
        AccentChoice.System or AccentChoice.Project => null,
        AccentChoice.Graphite => "#69797E",
        _ => Palette.Hex(SettingsRaw(value)),
    };
    public static string Title(this CardDensity value) => value == CardDensity.Compact ? "Compact" : "Comfortable";
    public static double Padding(this CardDensity value) => value == CardDensity.Compact ? 8 : 12;
    public static double Spacing(this CardDensity value) => value == CardDensity.Compact ? 6 : 8;
    public static string Title(this DoneWindow value) => value switch { DoneWindow.Week => "A week", DoneWindow.Month => "A month", _ => "Always" };
    public static string Title(this DoneDisplay value) => value switch
    {
        DoneDisplay.Collapsed => "Folded",
        DoneDisplay.Hidden => "Hidden",
        _ => "Open",
    };

    public static string Title(this SwimlaneGroup value) => value switch
    {
        SwimlaneGroup.Module => "Module",
        SwimlaneGroup.Priority => "Priority",
        SwimlaneGroup.Label => "Label",
        _ => "None",
    };

    public static long? CutoffMillis(this DoneWindow value) => value switch
    {
        DoneWindow.Week => Day.NowMillis - 7L * 86_400_000,
        DoneWindow.Month => Day.NowMillis - 30L * 86_400_000,
        _ => null,
    };

    public static string Title(this LaunchPage value) => value == LaunchPage.Home ? "Home" : "Last project";
    public static string Title(this WorkLayout value) => value switch { WorkLayout.List => "List", WorkLayout.Gantt => "Timeline", WorkLayout.Calendar => "Calendar", WorkLayout.Spreadsheet => "Table", _ => "Board" };
    public static string Title(this CardStyle value) => value == CardStyle.Solid ? "Solid" : "Glass";
    public static string Title(this FullScreenFrame value) => value == FullScreenFrame.Hide ? "Off in full screen" : "Same in full screen";
    public static string Title(this NewTaskPosition value) => value == NewTaskPosition.Top ? "At the top" : "At the bottom";
    public static string Title(this ThemeTint value) => value switch { ThemeTint.Sidebar => "Sidebar", ThemeTint.Off => "Off", _ => "Sidebar and window" };

    private static string SettingsRaw<T>(T value) where T : struct, Enum => AppSettings.RawValue(value);
}
