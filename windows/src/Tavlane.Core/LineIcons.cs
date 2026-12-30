namespace Tavlane.Core;

/// <summary>
/// The app's own line icons: one family for the whole app, so they share a weight. Drawn for this
/// app (no font, no licensed set): each is an outline on a 16 px grid, stroked 1.4 px with round
/// ends and joins in the text color. The Windows app draws them
/// (<c>Icons.cs</c>); the outlines are here so a test reads every one.
/// </summary>
public enum LineIcon
{
    Home, Overview, WorkItems, Modules, Labels, Pin, Search, Sidebar, Plus, More, Settings,
    ChevronDown, ChevronUpDown, ArrowUpRight, List, Kanban, Calendar, Spreadsheet, Gantt, Canvas, Prototypes,
    // The redesign's set (OB-46).
    Archive, HandOff, Copy, Comment, Desktop, Tablet, Phone, Code, Undo, Redo, Pointer, Rectangle, TextTool, Arrow,
    Frame, Table, Image, Link, Trash, Edit, Insights, Terminal, Folder,
    ChevronRight, ChevronLeft, ChevronUp, Close, Check, Filter, Menu, Collapse, Expand, Bug, Sparkle, Refresh, Play, Diamond,
    Columns, Warning, ArrowUp, TaskDone, Minimize, Maximize, Moon, Book, Globe, Display, History, Database, Server, ArrowDown, Pill, Circle, Return,
}

/// <summary>
/// One step of an outline: <c>M</c> starts a stroke at a point, <c>L</c> draws a line to one,
/// <c>A</c> an arc of a circle to one, and <c>Z</c> closes the stroke back to its start.
/// </summary>
public readonly record struct IconStep(char Kind, double X = 0, double Y = 0, double Radius = 0, bool Large = false, bool Clockwise = false);

public static class LineIcons
{
    public const double Grid = 16;
    public const double Stroke = 1.4;

    public static LineIcon Icon(this ProjectTab tab) => tab switch
    {
        ProjectTab.Overview => LineIcon.Overview,
        ProjectTab.WorkItems => LineIcon.WorkItems,
        ProjectTab.Canvas or ProjectTab.Prototypes => LineIcon.Canvas,
        ProjectTab.Modules => LineIcon.Modules,
        _ => LineIcon.Labels,
    };

    public static LineIcon Icon(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => LineIcon.Sparkle,
        TaskKind.Improvement => LineIcon.ArrowUp,
        TaskKind.Bug => LineIcon.Bug,
        _ => LineIcon.TaskDone,
    };

    public static LineIcon Icon(this WorkLayout layout) => layout switch
    {
        WorkLayout.List => LineIcon.List,
        WorkLayout.Calendar => LineIcon.Calendar,
        WorkLayout.Spreadsheet => LineIcon.Spreadsheet,
        WorkLayout.Gantt => LineIcon.Gantt,
        _ => LineIcon.Kanban,
    };

    /// <summary>
    /// An icon's outline in the letters of an SVG path, absolute coordinates only: M, L, H, V,
    /// A (circles only: both radii the same, no rotation), Z. Most lines sit on quarter pixels.
    /// </summary>
    public static string Outline(this LineIcon icon) => icon switch
    {
        LineIcon.Home => "M2.5,7.25 L8,2.5 L13.5,7.25 M4,6.25 V13.25 H12 V6.25 M6.75,13.25 V9.75 H9.25 V13.25",
        LineIcon.Overview => "M3.75,2.75 H5.75 A1,1 0 0 1 6.75,3.75 V5.75 A1,1 0 0 1 5.75,6.75 H3.75 A1,1 0 0 1 2.75,5.75 V3.75 A1,1 0 0 1 3.75,2.75 Z M10.25,2.75 H12.25 A1,1 0 0 1 13.25,3.75 V5.75 A1,1 0 0 1 12.25,6.75 H10.25 A1,1 0 0 1 9.25,5.75 V3.75 A1,1 0 0 1 10.25,2.75 Z M3.75,9.25 H5.75 A1,1 0 0 1 6.75,10.25 V12.25 A1,1 0 0 1 5.75,13.25 H3.75 A1,1 0 0 1 2.75,12.25 V10.25 A1,1 0 0 1 3.75,9.25 Z M10.25,9.25 H12.25 A1,1 0 0 1 13.25,10.25 V12.25 A1,1 0 0 1 12.25,13.25 H10.25 A1,1 0 0 1 9.25,12.25 V10.25 A1,1 0 0 1 10.25,9.25 Z",
        LineIcon.WorkItems => "M5.25,2.75 H10.75 A2.5,2.5 0 0 1 13.25,5.25 V10.75 A2.5,2.5 0 0 1 10.75,13.25 H5.25 A2.5,2.5 0 0 1 2.75,10.75 V5.25 A2.5,2.5 0 0 1 5.25,2.75 Z M5.5,8.25 L7.25,10 L10.5,6.25",
        LineIcon.Canvas => "M2.75,2.75 H6.75 V6.25 H2.75 Z M9.25,9.75 H13.25 V13.25 H9.25 Z M6.75,4.5 H11.25 V9.75",
        LineIcon.Modules => "M8,2.5 L13.5,5.5 L8,8.5 L2.5,5.5 Z M2.5,8.25 L8,11.25 L13.5,8.25 M2.5,11 L8,14 L13.5,11",
        LineIcon.Labels => "M2.75,3.75 A1,1 0 0 1 3.75,2.75 H7.35 A1,1 0 0 1 8.05,3.05 L13.2,8.2 A1,1 0 0 1 13.2,9.6 L9.6,13.2 A1,1 0 0 1 8.2,13.2 L3.05,8.05 A1,1 0 0 1 2.75,7.35 Z M5.25,5.5 A0.25,0.25 0 1 0 5.75,5.5 A0.25,0.25 0 1 0 5.25,5.5 Z",
        LineIcon.Pin => "M5.5,2.75 H10.5 M6.5,2.75 V6.75 L4.5,9.75 H11.5 L9.5,6.75 V2.75 M8,9.75 V13.5",
        LineIcon.Search => "M2.75,7 A4.25,4.25 0 1 0 11.25,7 A4.25,4.25 0 1 0 2.75,7 Z M10.25,10.25 L13.5,13.5",
        LineIcon.Sidebar => "M4.25,3.25 H11.75 A2,2 0 0 1 13.75,5.25 V10.75 A2,2 0 0 1 11.75,12.75 H4.25 A2,2 0 0 1 2.25,10.75 V5.25 A2,2 0 0 1 4.25,3.25 Z M6.25,3.25 V12.75",
        LineIcon.Plus => "M8,3.25 V12.75 M3.25,8 H12.75",
        LineIcon.More => "M3.25,8 A0.25,0.25 0 1 0 3.75,8 A0.25,0.25 0 1 0 3.25,8 Z M7.75,8 A0.25,0.25 0 1 0 8.25,8 A0.25,0.25 0 1 0 7.75,8 Z M12.25,8 A0.25,0.25 0 1 0 12.75,8 A0.25,0.25 0 1 0 12.25,8 Z",
        LineIcon.Settings => "M7.1,2.5 H8.9 L9.3,4.2 L10.6,4.95 L12.25,4.4 L13.15,5.95 L11.9,7.2 V8.8 L13.15,10.05 L12.25,11.6 L10.6,11.05 L9.3,11.8 L8.9,13.5 H7.1 L6.7,11.8 L5.4,11.05 L3.75,11.6 L2.85,10.05 L4.1,8.8 V7.2 L2.85,5.95 L3.75,4.4 L5.4,4.95 L6.7,4.2 Z M6.25,8 A1.75,1.75 0 1 0 9.75,8 A1.75,1.75 0 1 0 6.25,8 Z",
        // A window with its title bar and a play mark: a page that runs.
        LineIcon.Prototypes => "M4.75,2.75 H11.25 A2,2 0 0 1 13.25,4.75 V11.25 A2,2 0 0 1 11.25,13.25 H4.75 A2,2 0 0 1 2.75,11.25 V4.75 A2,2 0 0 1 4.75,2.75 Z M2.75,6 H13.25 M7,8.25 L9.5,9.75 L7,11.25 Z",
        LineIcon.ChevronDown => "M4.25,6.25 L8,10 L11.75,6.25",
        LineIcon.ChevronUpDown => "M5,6.25 L8,3.25 L11,6.25 M5,9.75 L8,12.75 L11,9.75",
        LineIcon.ArrowUpRight => "M4.75,11.25 L11.25,4.75 M6,4.75 H11.25 V10",
        LineIcon.List => "M3,4.25 A0.25,0.25 0 1 0 3.5,4.25 A0.25,0.25 0 1 0 3,4.25 Z M3,8 A0.25,0.25 0 1 0 3.5,8 A0.25,0.25 0 1 0 3,8 Z M3,11.75 A0.25,0.25 0 1 0 3.5,11.75 A0.25,0.25 0 1 0 3,11.75 Z M6.25,4.25 H13.25 M6.25,8 H13.25 M6.25,11.75 H13.25",
        LineIcon.Kanban => "M5.25,2.75 H10.75 A2.5,2.5 0 0 1 13.25,5.25 V10.75 A2.5,2.5 0 0 1 10.75,13.25 H5.25 A2.5,2.5 0 0 1 2.75,10.75 V5.25 A2.5,2.5 0 0 1 5.25,2.75 Z M6.25,5.75 V10.25 M9.75,5.75 V8",
        LineIcon.Calendar => "M4.75,3.5 H11.25 A2,2 0 0 1 13.25,5.5 V11.25 A2,2 0 0 1 11.25,13.25 H4.75 A2,2 0 0 1 2.75,11.25 V5.5 A2,2 0 0 1 4.75,3.5 Z M2.75,7 H13.25 M5.5,2.25 V4.5 M10.5,2.25 V4.5",
        LineIcon.Spreadsheet => "M4.75,2.75 H11.25 A2,2 0 0 1 13.25,4.75 V11.25 A2,2 0 0 1 11.25,13.25 H4.75 A2,2 0 0 1 2.75,11.25 V4.75 A2,2 0 0 1 4.75,2.75 Z M2.75,6.5 H13.25 M2.75,9.75 H13.25 M6.5,6.5 V13.25",
        LineIcon.Archive => "M2.75,3.5 H13.25 V6 H2.75 Z M3.75,6 V12.5 H12.25 V6 M6.5,8.5 H9.5",
        // A paper plane: what is handed off.
        LineIcon.HandOff => "M13.5,2.5 L2.5,6.75 L7,9 L9.25,13.5 Z M7,9 L13.5,2.5",
        LineIcon.Copy => "M6.5,5.5 H12 A1,1 0 0 1 13,6.5 V12 A1,1 0 0 1 12,13 H6.5 A1,1 0 0 1 5.5,12 V6.5 A1,1 0 0 1 6.5,5.5 Z M3.5,10 A1,1 0 0 1 3,9 V4 A1,1 0 0 1 4,3 H9 A1,1 0 0 1 10,3.5",
        LineIcon.Comment => "M4.5,3 H11.5 A2,2 0 0 1 13.5,5 V9 A2,2 0 0 1 11.5,11 H8 L5,13.5 V11 H4.5 A2,2 0 0 1 2.5,9 V5 A2,2 0 0 1 4.5,3 Z",
        LineIcon.Desktop => "M3.5,3.25 H12.5 A1,1 0 0 1 13.5,4.25 V9.75 A1,1 0 0 1 12.5,10.75 H3.5 A1,1 0 0 1 2.5,9.75 V4.25 A1,1 0 0 1 3.5,3.25 Z M6,13.25 H10 M8,10.75 V13.25",
        LineIcon.Tablet => "M5,2.5 H11 A1.25,1.25 0 0 1 12.25,3.75 V12.25 A1.25,1.25 0 0 1 11,13.5 H5 A1.25,1.25 0 0 1 3.75,12.25 V3.75 A1.25,1.25 0 0 1 5,2.5 Z M7.25,11.5 H8.75",
        LineIcon.Phone => "M6,2.5 H10 A1.25,1.25 0 0 1 11.25,3.75 V12.25 A1.25,1.25 0 0 1 10,13.5 H6 A1.25,1.25 0 0 1 4.75,12.25 V3.75 A1.25,1.25 0 0 1 6,2.5 Z M7.5,11.5 H8.5",
        LineIcon.Code => "M5.5,5 L2.5,8 L5.5,11 M10.5,5 L13.5,8 L10.5,11",
        LineIcon.Undo => "M5.5,3.5 L2.75,6.25 L5.5,9 M2.75,6.25 H9.5 A3.25,3.25 0 0 1 9.5,12.75 H7",
        LineIcon.Redo => "M10.5,3.5 L13.25,6.25 L10.5,9 M13.25,6.25 H6.5 A3.25,3.25 0 0 0 6.5,12.75 H9",
        LineIcon.Pointer => "M4,3 L12.5,7 L8.75,8.5 L7.25,12.25 Z",
        LineIcon.Rectangle => "M4,4 H12 A1,1 0 0 1 13,5 V11 A1,1 0 0 1 12,12 H4 A1,1 0 0 1 3,11 V5 A1,1 0 0 1 4,4 Z",
        LineIcon.Pill => "M5.75,4.5 H10.25 A3.5,3.5 0 0 1 10.25,11.5 H5.75 A3.5,3.5 0 0 1 5.75,4.5 Z",
        LineIcon.Circle => "M2.75,8 A5.25,5.25 0 1 0 13.25,8 A5.25,5.25 0 1 0 2.75,8 Z",
        LineIcon.TextTool => "M4,4.5 V3.25 H12 V4.5 M8,3.25 V12.75 M6.5,12.75 H9.5",
        LineIcon.Arrow => "M3,13 L13,3 M7.5,3 H13 V8.5",
        LineIcon.Frame => "M5,2.5 V13.5 M11,2.5 V13.5 M2.5,5 H13.5 M2.5,11 H13.5",
        LineIcon.Table => "M3.75,3 H12.25 A1,1 0 0 1 13.25,4 V12 A1,1 0 0 1 12.25,13 H3.75 A1,1 0 0 1 2.75,12 V4 A1,1 0 0 1 3.75,3 Z M2.75,6.25 H13.25 M8,6.25 V13",
        LineIcon.Image => "M3.75,3 H12.25 A1,1 0 0 1 13.25,4 V12 A1,1 0 0 1 12.25,13 H3.75 A1,1 0 0 1 2.75,12 V4 A1,1 0 0 1 3.75,3 Z M3,11 L6.25,8 L8.5,10 L10.25,8.5 L13,11 M9.5,5.75 H9.6",
        LineIcon.Link => "M7,9 A2.55,2.55 0 0 0 10.6,9 L12.4,7.2 A2.55,2.55 0 0 0 8.8,3.6 L8,4.4 M9,7 A2.55,2.55 0 0 0 5.4,7 L3.6,8.8 A2.55,2.55 0 0 0 7.2,12.4 L8,11.6",
        LineIcon.Trash => "M3.5,4.5 H12.5 M6,4.5 V3 H10 V4.5 M4.5,4.5 L5,13 H11 L11.5,4.5",
        LineIcon.Edit => "M3,13 L3.5,10.5 L10.75,3.25 L12.75,5.25 L5.5,12.5 Z",
        LineIcon.Insights => "M3,13 V9.5 M8,13 V3.5 M13,13 V6.5",
        LineIcon.Terminal => "M3.5,4.5 L7,8 L3.5,11.5 M8.5,11.5 H12.5",
        LineIcon.Folder => "M2.75,4.5 A1,1 0 0 1 3.75,3.5 H6.5 L8,5 H12.25 A1,1 0 0 1 13.25,6 V11.5 A1,1 0 0 1 12.25,12.5 H3.75 A1,1 0 0 1 2.75,11.5 Z",
        LineIcon.ChevronRight => "M6.25,4.25 L10,8 L6.25,11.75",
        LineIcon.ChevronLeft => "M9.75,4.25 L6,8 L9.75,11.75",
        LineIcon.ChevronUp => "M4.25,9.75 L8,6 L11.75,9.75",
        LineIcon.Close => "M4.5,4.5 L11.5,11.5 M11.5,4.5 L4.5,11.5",
        LineIcon.Check => "M3.5,8.5 L6.5,11.5 L12.5,5",
        LineIcon.Filter => "M2.75,4.5 H13.25 M4.75,8 H11.25 M6.75,11.5 H9.25",
        LineIcon.Menu => "M3,5 H13 M3,8 H13 M3,11 H13",
        // Two arrows towards each other, and two apart: a lane or a panel made small, and made whole.
        LineIcon.Collapse => "M13,3 L9.25,6.75 M9.25,3.5 V6.75 H12.5 M3,13 L6.75,9.25 M6.75,12.5 V9.25 H3.5",
        LineIcon.Expand => "M9.5,3 H13 V6.5 M13,3 L9,7 M6.5,13 H3 V9.5 M3,13 L7,9",
        LineIcon.Bug => "M5.5,6.5 H10.5 V10 A2.5,2.5 0 0 1 5.5,10 Z M6,6.5 A2,2 0 0 1 10,6.5 M2.75,8.75 H5.5 M10.5,8.75 H13.25 M3.5,4.5 L5.5,6.75 M12.5,4.5 L10.5,6.75 M3.75,13 L6,11.25 M12.25,13 L10,11.25",
        LineIcon.Sparkle => "M8,2.5 L9.4,6.6 L13.5,8 L9.4,9.4 L8,13.5 L6.6,9.4 L2.5,8 L6.6,6.6 Z",
        LineIcon.Refresh => "M13,8 A5,5 0 1 1 11.25,4.2 M13,3 V5.25 H10.75",
        LineIcon.Play => "M5.5,3.75 L12,8 L5.5,12.25 Z",
        LineIcon.Diamond => "M8,2.75 L13.25,8 L8,13.25 L2.75,8 Z",
        LineIcon.Columns => "M3,3 H6 V13 H3 Z M8,3 H11 V10 H8 Z M13,3 V13",
        LineIcon.Warning => "M8,3 L13.75,12.75 H2.25 Z M8,6.5 V9.5 M8,11.1 H8.1",
        LineIcon.ArrowUp => "M8,12.75 V3.5 M4,7.25 L8,3.25 L12,7.25",
        LineIcon.TaskDone => "M5,3 H11 A2,2 0 0 1 13,5 V11 A2,2 0 0 1 11,13 H5 A2,2 0 0 1 3,11 V5 A2,2 0 0 1 5,3 Z M5.75,8.25 L7.25,9.75 L10.25,6.5",
        LineIcon.Minimize => "M4,8 H12",
        LineIcon.Maximize => "M4.5,4.5 H11.5 V11.5 H4.5 Z",
        LineIcon.Moon => "M13,9.5 A5.5,5.5 0 1 1 6.5,3 A4.6,4.6 0 0 0 13,9.5 Z",
        LineIcon.Book => "M4.5,2.75 H12.5 V13.25 H4.5 A1,1 0 0 1 3.5,12.25 V3.75 A1,1 0 0 1 4.5,2.75 Z M3.5,11 H12.5",
        LineIcon.Globe => "M2.5,8 A5.5,5.5 0 1 0 13.5,8 A5.5,5.5 0 1 0 2.5,8 Z M2.5,8 H13.5 M8,2.5 A7.85,7.85 0 0 1 8,13.5 M8,2.5 A7.85,7.85 0 0 0 8,13.5",
        // Two sliders: what a view shows.
        LineIcon.Display => "M2.75,5 H8 M11,5 H13.25 M8,5 A1.5,1.5 0 1 0 11,5 A1.5,1.5 0 1 0 8,5 Z M2.75,11 H5 M8,11 H13.25 M5,11 A1.5,1.5 0 1 0 8,11 A1.5,1.5 0 1 0 5,11 Z",
        LineIcon.History => "M3,8 A5,5 0 1 0 4.75,4.2 M3,3 V5.25 H5.25 M8,5.5 V8 L9.75,9.25",
        LineIcon.Database => "M3,4.5 A7.25,7.25 0 0 1 13,4.5 A7.25,7.25 0 0 1 3,4.5 Z M3,4.5 V11.5 A7.25,7.25 0 0 0 13,11.5 V4.5 M3,8 A7.25,7.25 0 0 0 13,8",
        LineIcon.Server => "M3.5,3 H12.5 V7 H3.5 Z M3.5,9 H12.5 V13 H3.5 Z M5.5,5 H5.6 M5.5,11 H5.6",
        LineIcon.Return => "M12.75,4 V7.5 A2,2 0 0 1 10.75,9.5 H3.5 M6.5,6.5 L3.5,9.5 L6.5,12.5",
        LineIcon.ArrowDown => "M8,3.25 V12.5 M4,8.75 L8,12.75 L12,8.75",
        // Gantt, the Timeline: three bars, each starting later.
        _ => "M2.75,4 H8.5 M5.5,8 H12 M8.5,12 H13.25",
    };

    public static IReadOnlyList<IconStep> Steps(this LineIcon icon) => Parse(icon.Outline());

    /// <summary>
    /// The outline as shapes to fill instead of a line to draw, for the one place that takes no line:
    /// a menu's icon. Each step is one closed figure as wide as the line with round ends, all
    /// clockwise, so filled together (non-zero) they are the line.
    /// </summary>
    public static List<IconStep> Filled(IEnumerable<IconStep> outline)
    {
        const double half = Stroke / 2;
        var steps = new List<IconStep>();
        double startX = 0, startY = 0, x = 0, y = 0;
        void Line(double toX, double toY)
        {
            var length = Math.Sqrt((toX - x) * (toX - x) + (toY - y) * (toY - y));
            if (length < 0.001) return;
            // To the right of the way it goes, half the line's width.
            var (sideX, sideY) = (-(toY - y) / length * half, (toX - x) / length * half);
            steps.Add(new IconStep('M', x + sideX, y + sideY));
            steps.Add(new IconStep('A', x - sideX, y - sideY, half, Clockwise: true));
            steps.Add(new IconStep('L', toX - sideX, toY - sideY));
            steps.Add(new IconStep('A', toX + sideX, toY + sideY, half, Clockwise: true));
            steps.Add(new IconStep('Z'));
        }
        void Arc(IconStep arc)
        {
            var (fromX, fromY, toX, toY) = arc.Clockwise ? (x, y, arc.X, arc.Y) : (arc.X, arc.Y, x, y);
            var chord = Math.Sqrt((toX - fromX) * (toX - fromX) + (toY - fromY) * (toY - fromY));
            var away = Math.Sqrt(Math.Max(0, arc.Radius * arc.Radius - chord * chord / 4)) * (arc.Large ? -1 : 1);
            var (centerX, centerY) = ((fromX + toX) / 2 - (toY - fromY) / chord * away, (fromY + toY) / 2 + (toX - fromX) / chord * away);
            var (outer, inner) = (arc.Radius + half, arc.Radius - half);
            (double X, double Y) At(double px, double py, double radius) =>
                (centerX + (px - centerX) / arc.Radius * radius, centerY + (py - centerY) / arc.Radius * radius);
            if (inner <= 0)
            {
                // A dot: smaller than the line is wide.
                steps.Add(new IconStep('M', centerX - outer, centerY));
                steps.Add(new IconStep('A', centerX + outer, centerY, outer, Clockwise: true));
                steps.Add(new IconStep('A', centerX - outer, centerY, outer, Clockwise: true));
                steps.Add(new IconStep('Z'));
                return;
            }
            var (a, d, e, f) = (At(fromX, fromY, outer), At(toX, toY, outer), At(toX, toY, inner), At(fromX, fromY, inner));
            steps.Add(new IconStep('M', a.X, a.Y));
            steps.Add(new IconStep('A', d.X, d.Y, outer, arc.Large, true));
            steps.Add(new IconStep('A', e.X, e.Y, half, Clockwise: true));
            steps.Add(new IconStep('A', f.X, f.Y, inner, arc.Large, false));
            steps.Add(new IconStep('A', a.X, a.Y, half, Clockwise: true));
            steps.Add(new IconStep('Z'));
        }
        foreach (var step in outline)
        {
            if (step.Kind == 'L') Line(step.X, step.Y);
            else if (step.Kind == 'A') Arc(step);
            else if (step.Kind == 'Z') Line(startX, startY);
            if (step.Kind == 'M') (startX, startY) = (step.X, step.Y);
            (x, y) = step.Kind == 'Z' ? (startX, startY) : (step.X, step.Y);
        }
        return steps;
    }

    /// <summary>Reads an outline into steps; H and V become lines. Anything else it meets is a mistake in the outline, and it says where.</summary>
    public static List<IconStep> Parse(string outline)
    {
        var steps = new List<IconStep>();
        var at = 0;
        double x = 0, y = 0;
        double Number()
        {
            while (at < outline.Length && (outline[at] == ' ' || outline[at] == ',')) at++;
            var start = at;
            while (at < outline.Length && (char.IsDigit(outline[at]) || outline[at] is '.' or '-')) at++;
            if (start == at) throw new FormatException($"A number is missing at {start} in \"{outline}\".");
            return double.Parse(outline.AsSpan(start, at - start), System.Globalization.CultureInfo.InvariantCulture);
        }
        while (at < outline.Length)
        {
            var letter = outline[at++];
            switch (letter)
            {
                case ' ':
                    break;
                case 'M':
                case 'L':
                    (x, y) = (Number(), Number());
                    steps.Add(new IconStep(letter, x, y));
                    break;
                case 'H':
                    x = Number();
                    steps.Add(new IconStep('L', x, y));
                    break;
                case 'V':
                    y = Number();
                    steps.Add(new IconStep('L', x, y));
                    break;
                case 'A':
                    var (radius, other, turn) = (Number(), Number(), Number());
                    if (radius != other || turn != 0) throw new FormatException($"Only arcs of a circle are drawn, in \"{outline}\".");
                    var (large, clockwise) = (Number() != 0, Number() != 0);
                    (x, y) = (Number(), Number());
                    steps.Add(new IconStep('A', x, y, radius, large, clockwise));
                    break;
                case 'Z':
                    steps.Add(new IconStep('Z'));
                    break;
                default:
                    throw new FormatException($"\"{letter}\" at {at - 1} is not a step, in \"{outline}\".");
            }
        }
        return steps;
    }
}
