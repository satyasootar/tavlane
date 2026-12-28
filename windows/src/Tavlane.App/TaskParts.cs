using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;

namespace Tavlane.App;

public static class Parts
{
    public static FrameworkElement ProjectIcon(Project? project, double size = 16, bool dotWhenEmpty = false, Brush? foreground = null) =>
        ProjectIconGlyph(project?.Icon ?? "", project?.Color ?? "gray", size, dotWhenEmpty, foreground);

    /// A project's mark in lists and the switcher: its icon on a small tile of its own color, in the
    /// ink that reads on that color. A picture is shown as it is, with the tile's corners.
    public static FrameworkElement ProjectTile(Project? project, double size = 20)
    {
        var color = Ui.Token(project?.Color ?? "gray");
        var isPicture = project?.Icon.StartsWith(ProjectImage.Prefix, StringComparison.Ordinal) == true;
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(Math.Round(size * 0.3)),
            Background = isPicture ? Ui.Transparent : Ui.Solid(color),
            VerticalAlignment = VerticalAlignment.Center,
            Child = isPicture ? ProjectIcon(project, size) : ProjectIcon(project, Math.Round(size * 0.6), foreground: Ui.Solid(Ui.ContrastInk(color))),
        };
    }

    public static FrameworkElement ProjectIconGlyph(string icon, string colorToken = "gray", double size = 16, bool dotWhenEmpty = false, Brush? foreground = null)
    {
        if (icon.StartsWith(ProjectImage.Prefix, StringComparison.Ordinal))
        {
            try
            {
                return new Image
                {
                    Source = ProjectImage.Decode(icon),
                    Width = size,
                    Height = size,
                    Stretch = Stretch.Uniform,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
            }
            catch (Exception error) when (error is FormatException or IOException or System.Runtime.InteropServices.COMException)
            {
                return Ui.Icon(ProjectIcons.Glyph(""), size, foreground ?? Ui.TextPrimary).Center();
            }
        }
        if (icon.Length == 0 && dotWhenEmpty) return Ui.Dot(Ui.Token(colorToken), size * 0.5).Center();
        if (ProjectIcons.IsEmoji(icon))
        {
            return new TextBlock
            {
                Text = icon,
                FontSize = size * 0.95,
                FontFamily = new FontFamily("Segoe UI Emoji"),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                LineHeight = size,
            };
        }
        if (ProjectIcons.VectorPath(icon) is { } svgPath)
        {
            var path = new Microsoft.UI.Xaml.Shapes.Path
            {
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), svgPath),
                Stroke = foreground ?? Ui.TextPrimary,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Ui.Transparent,
            };
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(path);
            return new Viewbox
            {
                Width = size,
                Height = size,
                Child = canvas,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
        }
        return Ui.Icon(ProjectIcons.Glyph(icon), size, foreground ?? Ui.TextPrimary).Center();
    }

    private const string Ring = "M2.5,8 A5.5,5.5 0 1 0 13.5,8 A5.5,5.5 0 1 0 2.5,8 Z";

    private static readonly IReadOnlyList<IconStep>[] Bars =
    {
        LineIcons.Parse(Bar(2, 10, 4)), LineIcons.Parse(Bar(6.5, 6.5, 7.5)), LineIcons.Parse(Bar(11, 3, 11)),
    };

    /// One bar of the priority mark: 3 wide, standing on the 14 line, with 1 px corners.
    private static string Bar(double x, double y, double height) => FormattableString.Invariant(
        $"M{x + 1},{y} H{x + 2} A1,1 0 0 1 {x + 3},{y + 1} V{y + height - 1} A1,1 0 0 1 {x + 2},{y + height} H{x + 1} A1,1 0 0 1 {x},{y + height - 1} V{y + 1} A1,1 0 0 1 {x + 1},{y} Z");

    private static Microsoft.UI.Xaml.Shapes.Path Mark(string outline, double size, Brush? stroke = null, Brush? fill = null, double thickness = LineIcons.Stroke) =>
        Icons.Drawn(LineIcons.Parse(outline), size, stroke, fill, thickness);

    private static FrameworkElement Layers(double size, string name, params UIElement[] parts)
    {
        FrameworkElement mark;
        if (parts.Length == 1)
        {
            mark = (FrameworkElement)parts[0];
        }
        else
        {
            var grid = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            foreach (var part in parts) grid.Children.Add(part);
            mark = grid;
        }
        return mark.Tip(name);
    }

    /// <summary>
    /// A status as a ring on the 16 px grid: Backlog dashed, To Do empty, In Progress half filled in
    /// orange (`later`, a second In Progress lane, three quarters in teal), Done a green disc with a
    /// tick. `name` is what a screen reader and the tooltip say: the lane's name where there is one.
    /// </summary>
    public static FrameworkElement StatusIcon(TaskStatus status, double size = 16, bool later = false, string? name = null)
    {
        name ??= status.Title();
        switch (status)
        {
            case TaskStatus.Done:
                return Layers(size, name,
                    Mark("M1.8,8 A6.2,6.2 0 1 0 14.2,8 A6.2,6.2 0 1 0 1.8,8 Z", size, fill: Ui.Done),
                    Mark("M5.4,8.3 L7.2,10.1 L10.7,6.3", size, Ui.PageBackground, thickness: 1.6));
            case TaskStatus.Doing:
                var brush = later ? Ui.Review : Ui.InProgress;
                return Layers(size, name,
                    Mark(Ring, size, brush),
                    Mark(later ? "M8,8 V5 A3,3 0 1 1 5,8 Z" : "M8,5 A3,3 0 0 1 8,11 Z", size, fill: brush));
            case TaskStatus.Backlog:
                var dashed = Mark(Ring, size, Ui.TextTertiary);
                // Eight dashes around the ring; a dash array counts in stroke widths.
                var unit = size / LineIcons.Grid / LineIcons.Stroke;
                dashed.StrokeDashArray = new DoubleCollection { 1.9 * unit, 2.42 * unit };
                dashed.StrokeDashCap = PenLineCap.Round;
                return Layers(size, name, dashed);
            default:
                return Layers(size, name, Mark(Ring, size, Ui.TextTertiary));
        }
    }

    /// A lane's status ring: a project's second and later In Progress lanes show as review.
    public static FrameworkElement LaneIcon(AppModel model, Lane lane, double size = 16)
    {
        return StatusIcon(lane.Status, size, IsLater(model, lane), lane.Name);
    }

    private static bool IsLater(AppModel model, Lane lane) => lane.Status == TaskStatus.Doing
        && model.LanesFor(lane.ProjectId).FirstOrDefault(other => other.Status == TaskStatus.Doing)?.Id != lane.Id;

    /// The same marks for a menu's lines, where an icon is one shape in one color.
    public static PathIcon MenuIcon(TaskStatus status, bool later = false)
    {
        const string half = "M8,5 A3,3 0 0 1 8,11 Z", most = "M8,8 V5 A3,3 0 1 1 5,8 Z";
        var ring = LineIcons.Filled(LineIcons.Parse(Ring));
        return status switch
        {
            // The tick goes round the other way than the disc, which leaves it out.
            TaskStatus.Done => Icons.ForMenu(LineIcons.Parse("M1.8,8 A6.2,6.2 0 1 0 14.2,8 A6.2,6.2 0 1 0 1.8,8 Z M4.87,8.83 L5.93,7.77 L7.17,9.02 L10.15,5.79 L11.25,6.81 L7.2,11.16 Z"), Ui.Done),
            TaskStatus.Doing => Icons.ForMenu(ring.Concat(LineIcons.Parse(later ? most : half)), later ? Ui.Review : Ui.InProgress),
            TaskStatus.Backlog => Icons.ForMenu(LineIcons.Filled(LineIcons.Parse(string.Join(" ", Enumerable.Range(0, 8).Select(Dash)))), Ui.TextTertiary),
            _ => Icons.ForMenu(ring, Ui.TextTertiary),
        };

        static string Dash(int index)
        {
            (double X, double Y) At(double turn) => (8 + 5.5 * Math.Cos(turn), 8 + 5.5 * Math.Sin(turn));
            var (from, to) = (At(index * Math.PI / 4), At((index + 0.34) * Math.PI / 4));
            return FormattableString.Invariant($"M{from.X:0.###},{from.Y:0.###} A5.5,5.5 0 0 1 {to.X:0.###},{to.Y:0.###}");
        }
    }

    public static PathIcon MenuIcon(AppModel model, Lane lane) => MenuIcon(lane.Status, IsLater(model, lane));

    /// The bars that are not filled are short stubs here.
    public static PathIcon MenuIcon(Priority priority) => priority == Priority.Urgent
        ? Icons.ForMenu(LineIcons.Parse("M4,2 H12 A2,2 0 0 1 14,4 V12 A2,2 0 0 1 12,14 H4 A2,2 0 0 1 2,12 V4 A2,2 0 0 1 4,2 Z M7.1,4.6 V9 H8.9 V4.6 Z M7.1,10.2 V12 H8.9 V10.2 Z"), Ui.Late)
        : Icons.ForMenu(Bars.SelectMany((bar, index) => index < priority.Bars() ? bar : LineIcons.Parse(FormattableString.Invariant($"M{2 + 4.5 * index},12.5 H{5 + 4.5 * index} V14 H{2 + 4.5 * index} Z"))), Ui.TextSecondary);

    public static PathIcon MenuIcon(TaskLabel label) =>
        Icons.ForMenu(LineIcons.Parse("M4,8 A4,4 0 1 1 12,8 A4,4 0 1 1 4,8 Z"), new SolidColorBrush(Theme.Label(label.Color)));

    public static PathIcon MenuIcon(TaskKind kind) => Icons.ForMenu(LineIcons.Filled(kind.Icon().Steps()), kind == TaskKind.Bug ? Ui.Late : null);

    public static FrameworkElement KindIcon(TaskKind kind, double size = 14) =>
        Ui.Icon(kind.Icon(), size, kind == TaskKind.Bug ? Ui.Late : Ui.TextSecondary).Tip(kind.Title());

    /// <summary>
    /// A priority as three rising bars, 1 to 3 of them filled; Urgent is a red square with an
    /// exclamation mark. A done item's mark is gray, as its title is.
    /// </summary>
    public static FrameworkElement PriorityIcon(Priority priority, double size = 14, bool done = false)
    {
        if (priority == Priority.Urgent)
        {
            return Layers(size, priority.Title(),
                Mark("M4,2 H12 A2,2 0 0 1 14,4 V12 A2,2 0 0 1 12,14 H4 A2,2 0 0 1 2,12 V4 A2,2 0 0 1 4,2 Z", size, fill: done ? Ui.TextTertiary : Ui.Late),
                Mark("M8,5 V8.6 M8,11 H8.05", size, Ui.PageBackground, thickness: 1.8));
        }
        var filled = priority.Bars();
        var parts = new List<UIElement>(2);
        if (filled > 0) parts.Add(Icons.Drawn(Bars.Take(filled).SelectMany(bar => bar), size, fill: done ? Ui.TextTertiary : Ui.TextSecondary));
        if (filled < 3) parts.Add(Icons.Drawn(Bars.Skip(filled).SelectMany(bar => bar), size, fill: Ui.StrongLine));
        return Layers(size, priority.Title(), parts.ToArray());
    }

    public static Border Chip(UIElement? leading, string text, Brush? foreground = null, string? tip = null, double maxTextWidth = 152)
    {
        var label = Ui.Text(text, 11.5, null, foreground ?? Ui.TextSecondary);
        label.MaxWidth = maxTextWidth;
        var chip = new Border
        {
            BorderBrush = Ui.Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 2),
            Child = Ui.Row(4, leading, label),
            VerticalAlignment = VerticalAlignment.Center,
        };
        chip.Tip(tip ?? text);
        return chip;
    }

    public static Border LabelChip(TaskLabel label) => Chip(Ui.Dot(Theme.Label(label.Color), 7), label.Name);

    /// Who holds a work item: the agent's name, in the caution color while it's blocked.
    public static Border AgentChip(TaskItem task)
    {
        var blocked = task.AgentSession == AgentSession.Blocked;
        var brush = blocked ? Ui.Caution : Ui.TextSecondary;
        return Chip(Ui.Icon(blocked ? "\uE7BA" : "\uE945", 11, brush), task.Agent, brush, $"Held by {task.Agent} · {task.AgentSession.Title()}");
    }

    public static Border ModuleChip(Module module) => Chip(Ui.Icon("", 11, Ui.TextSecondary), module.Name, tip: "Module");

    public static FrameworkElement ProgressBar(double fraction, Brush tint, double height = 4)
    {
        var track = new Grid { Height = height, CornerRadius = new CornerRadius(height / 2), Background = Ui.Divider };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, fraction), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1 - fraction), GridUnitType.Star) });
        var fill = new Border { Background = tint, CornerRadius = new CornerRadius(height / 2) };
        if (fraction > 0) track.Children.Add(fill);
        return track;
    }

    /// Cards in equal columns that fill `width`: as many as fit at `minWidth`, never more than
    /// there are cards unless they would get wider than a card reads well. A row is as tall as its tallest card.
    public static Grid CardGrid(IReadOnlyList<FrameworkElement> cards, double minWidth, double width)
    {
        const double gap = 12;
        const double widest = 560;
        var grid = new Grid { ColumnSpacing = gap, RowSpacing = gap };
        foreach (var card in cards) grid.Children.Add(card);
        var shown = 0;
        void Arrange(double available)
        {
            var fit = Math.Max(1, (int)((available + gap) / (minWidth + gap)));
            var columns = Math.Max(Math.Min(fit, cards.Count), Math.Min(fit, (int)Math.Ceiling(available / widest)));
            if (columns == shown) return;
            shown = columns;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (var column = 0; column < columns; column++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var row = 0; row < (cards.Count + columns - 1) / columns; row++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var index = 0; index < cards.Count; index++)
            {
                Grid.SetColumn(cards[index], index % columns);
                Grid.SetRow(cards[index], index / columns);
            }
        }
        Arrange(Math.Max(width, 0));
        grid.SizeChanged += (_, args) => Arrange(args.NewSize.Width);
        return grid;
    }

    /// A module's progress as a ring the size of an icon: Done in green from the top, then each
    /// In Progress lane (see `ModuleProgress`), on a faint track for what hasn't started.
    public static FrameworkElement ProgressRing(IReadOnlyList<ProgressPart> parts, int total, Brush ink, double size = 16)
    {
        const double thickness = 2.5;
        var radius = (size - thickness) / 2;
        var ring = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        ring.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Stroke = ink, StrokeThickness = thickness, Opacity = 0.22 });
        Windows.Foundation.Point At(double turn)
        {
            var angle = turn * 2 * Math.PI;
            return new(size / 2 + radius * Math.Sin(angle), size / 2 - radius * Math.Cos(angle));
        }
        var start = 0.0;
        foreach (var part in parts)
        {
            var share = total > 0 ? (double)part.Count / total : 0;
            // The first In Progress lane takes the accent, the lanes after it toward Done the caution color.
            var brush = part.Status == TaskStatus.Done ? Ui.Success : part.Step == 0 ? Ui.Accent : Ui.Caution;
            var opacity = part.Step > 1 ? 0.6 : 1;
            if (share >= 0.999)
            {
                // An arc can't close on its own start.
                ring.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Stroke = brush, StrokeThickness = thickness, Opacity = opacity });
                break;
            }
            var figure = new PathFigure { StartPoint = At(start), IsClosed = false };
            figure.Segments.Add(new ArcSegment
            {
                Point = At(start + share),
                Size = new Windows.Foundation.Size(radius, radius),
                SweepDirection = SweepDirection.Clockwise,
                IsLargeArc = share > 0.5,
            });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            ring.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = brush, StrokeThickness = thickness, Opacity = opacity });
            start += share;
        }
        return ring;
    }

    public static MenuFlyout ProjectMenu(MainWindow shell, Project project) =>
        Ui.LazyMenu(() => BuildProjectMenu(shell, project));

    private static MenuFlyout BuildProjectMenu(MainWindow shell, Project project)
    {
        var model = shell.Model;
        var index = model.Projects.ToList().FindIndex(item => item.Id == project.Id);
        return Ui.Menu(
            Ui.Item("Edit theme", () => model.EditTheme(project), LineIcon.Moon, "project-menu-theme", keys: "Ctrl Shift T"),
            Ui.Item("Project settings", () => model.OpenProjectSettings(project), LineIcon.Settings, "project-menu-settings", keys: "Ctrl Alt ,"),
            Ui.Item("New module", () => model.NewModule(project), LineIcon.Modules, "project-menu-module", keys: "Ctrl Alt M"),
            Ui.Item("Export project", () => _ = DataTransfer.ExportProject(shell, project), LineIcon.HandOff, "project-menu-export", keys: "Ctrl Alt E"),
            Ui.Separator(),
            Ui.Item("Rename", () => model.BeginRename(project), LineIcon.Edit, "project-menu-rename", keys: "Ctrl Alt R"),
            Ui.Item("Change icon", () => model.ChangeIcon(project), LineIcon.Sparkle, "project-menu-icon", keys: "Ctrl Alt I"),
            index > 0 ? Ui.Item("Move up", () => model.MoveProject(project.Id, index - 1), LineIcon.ChevronUp, "project-menu-up") : null,
            index < model.Projects.Count - 1 ? Ui.Item("Move down", () => model.MoveProject(project.Id, index + 1), LineIcon.ChevronDown, "project-menu-down") : null,
            Ui.Separator(),
            Ui.Item("Archive project", () => model.ArchiveProject(project), LineIcon.Archive, "project-menu-archive", keys: "Ctrl Alt A"),
            Ui.Item("Delete project", () => model.OpenProjectSettings(project, ProjectSection.Danger), LineIcon.Trash, "project-menu-delete"));
    }

    public static MenuFlyout TaskMenu(MainWindow shell, TaskItem task) =>
        Ui.LazyMenu(() => BuildTaskMenu(shell, task));

    /// For an element that outlives edits of its task: the menu is about the task as it is when it opens.
    public static MenuFlyout TaskMenu(MainWindow shell, Func<TaskItem> task) =>
        Ui.LazyMenu(() => BuildTaskMenu(shell, task()));

    private static MenuFlyout BuildTaskMenu(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        var lanes = model.LanesFor(task.ProjectId);
        var status = Ui.Submenu("Status", LineIcon.WorkItems, lanes.Select(lane =>
            (MenuFlyoutItemBase)Ui.Radio(lane.Name, $"lane-{task.Id}", lane.Id == task.LaneId, () => model.MoveWithUndo(task, lane, 0), MenuIcon(model, lane))).ToArray());
        var priority = Ui.Submenu("Priority", LineIcon.Insights, Names.Priorities.Select(value =>
            (MenuFlyoutItemBase)Ui.Radio(value.Title(), $"priority-{task.Id}", value == task.Priority, () => model.SetPriority(value, task), MenuIcon(value))).ToArray());
        var kind = Ui.Submenu("Type", LineIcon.List, Names.Kinds.Select(value =>
            (MenuFlyoutItemBase)Ui.Radio(value.Title(), $"kind-{task.Id}", value == task.Kind, () => model.Save(task with { Kind = value }), MenuIcon(value))).ToArray());
        var labels = model.LabelsFor(task.ProjectId);
        var labelMenu = labels.Count == 0 ? null : Ui.Submenu("Labels", LineIcon.Labels, labels.Select(label =>
            (MenuFlyoutItemBase)Ui.Toggle(label.Name, task.LabelIds.Contains(label.Id), _ => model.ToggleLabel(label, task), MenuIcon(label))).ToArray());
        var pinned = model.IsPinned(PinKind.Task, task.Id, task.ProjectId);
        return Ui.Menu(
            Ui.Item("Open full page", () => model.OpenTaskPage(task), LineIcon.Expand, "task-menu-open", keys: "Ctrl O"),
            Ui.Item("Hand off", () => shell.HandOff.Show(model.Identifier(task)), LineIcon.HandOff, "task-menu-hand-off", keys: "Ctrl Shift H"),
            Ui.Item("Rename", () =>
            {
                model.SelectedTaskId = task.Id;
                model.RenamingTaskId = task.Id;
            }, LineIcon.Edit, "task-menu-rename", keys: "Ctrl Shift R"),
            Ui.Separator(),
            status, priority, kind, labelMenu,
            Ui.Separator(),
            Ui.Item(pinned ? "Unpin from sidebar" : "Pin to sidebar", () => TogglePin(model, PinKind.Task, task.Id, task.ProjectId), LineIcon.Pin, "task-menu-pin"),
            Ui.Item("Copy id", () => shell.CopyId(task), LineIcon.Copy, "task-menu-copy-id", keys: "Ctrl Shift C"),
            Ui.Item("Add link", () => shell.AddLink(task), LineIcon.Link, "task-menu-add-link", keys: "Ctrl L"),
            task.AgentSession.Holds() ? Ui.Item($"Take back from {task.Agent}", () => model.ReleaseTask(task), LineIcon.Sparkle, "task-menu-release", keys: "Ctrl Alt L") : null,
            Ui.Item("Clean up pictures", () => TaskAttachments.CleanUp(shell, task), LineIcon.Image, "cleanup-screenshots"),
            Ui.Separator(),
            Ui.Item("Archive", () => model.ArchiveTask(task), LineIcon.Archive, "task-menu-archive"),
            Ui.Item("Delete", () => model.RequestDelete(task), LineIcon.Trash, "task-menu-delete", keys: "Del"));
    }

    /// The dots of an open task (the panel, the full page): what its own page doesn't show already.
    public static MenuFlyout OpenTaskMenu(MainWindow shell, TaskItem task, bool fullPage)
    {
        var model = shell.Model;
        return Ui.Menu(
            fullPage ? null : Ui.Item("Open full page", () => model.OpenTaskPage(task), LineIcon.Expand, "task-menu-open", keys: "Ctrl O"),
            Ui.Item("Hand off", () => shell.HandOff.Show(model.Identifier(task)), LineIcon.HandOff, "task-menu-hand-off", keys: "Ctrl Shift H"),
            Ui.Separator(),
            fullPage ? null : Ui.Item(model.IsPinned(PinKind.Task, task.Id, task.ProjectId) ? "Unpin from sidebar" : "Pin to sidebar",
                () => TogglePin(model, PinKind.Task, task.Id, task.ProjectId), LineIcon.Pin, "task-menu-pin"),
            Ui.Item("Copy id", () => shell.CopyId(task), LineIcon.Copy, "task-menu-copy-id", keys: "Ctrl Shift C"),
            Ui.Item("Add link", () => shell.AddLink(task), LineIcon.Link, "task-menu-add-link", keys: "Ctrl L"),
            Ui.Separator(),
            Ui.Item("Archive", () => model.ArchiveTask(task), LineIcon.Archive, "task-menu-archive"),
            Ui.Item("Delete", () => model.RequestDelete(task), LineIcon.Trash, "task-menu-delete", keys: "Del"));
    }

    /// Pins or unpins, and says so with Undo.
    public static void TogglePin(AppModel model, PinKind kind, string id, string projectId)
    {
        if (model.IsPinned(kind, id, projectId))
        {
            model.Unpin(kind, id);
            model.Happened("pin-changed", "Unpinned", () => model.PinItem(kind, id));
            return;
        }
        model.PinItem(kind, id);
        if (model.IsPinned(kind, id, projectId)) model.Happened("pin-changed", "Pinned. It is in the sidebar now.", () => model.Unpin(kind, id));
    }

    /// The same for a design page or a prototype.
    public static void TogglePin(AppModel model, string design)
    {
        var pin = !model.IsDesignPinned(design);
        model.PinDesign(design, pin);
        model.Happened("pin-changed", pin ? "Pinned. It is in the sidebar now." : "Unpinned", () => model.PinDesign(design, !pin));
    }

    /// The eight colours of a label; the chosen one, or the nearest to an older one, has a ring, or a check with `checks`.
    public static FrameworkElement Swatches(string chosen, Action<string> pick, bool checks = false)
    {
        var row = Ui.Row(checks ? 6 : 8);
        var rings = new List<(string Token, Border Ring, UIElement? Check, Button Button)>();
        void Mark(string token)
        {
            foreach (var (its, ring, check, button) in rings)
            {
                if (check is null) ring.BorderBrush = its == token ? Ui.TextPrimary : Ui.Transparent;
                else check.Opacity = its == token ? 1 : 0;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, its == token ? "Selected" : "");
            }
        }
        foreach (var token in Palette.LabelTokens)
        {
            var dot = new Grid { Width = 26, Height = 26 };
            dot.Children.Add(Ui.Dot(Theme.Label(token), checks ? 22 : 18).Center());
            var check = checks ? Ui.Icon(LineIcon.Check, 14, Ui.Raised).Center() : null;
            if (check is not null) dot.Children.Add(check);
            var ring = new Border { CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(checks ? 0 : 2), Child = dot };
            if (!checks) dot.Width = dot.Height = 22;
            var button = new Button { Content = ring, Padding = new Thickness(0), MinWidth = 0, Background = Ui.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(15) }
                .Tip(Palette.LabelTitle(token)).Id($"swatch-{token}", Palette.LabelTitle(token));
            button.Click += (_, _) =>
            {
                Mark(token);
                pick(token);
            };
            rings.Add((token, ring, check, button));
            row.Children.Add(button);
        }
        Mark(Palette.NearestLabelToken(chosen));
        return row;
    }

    public static MenuFlyout ModuleMenu(MainWindow shell, Module module) =>
        Ui.LazyMenu(() => BuildModuleMenu(shell, module));

    private static async void AskToDelete(MainWindow shell, Module module)
    {
        if (await shell.Confirm("Delete this module?", "Its tasks stay. They only lose the module.", "Delete module")) shell.Model.DeleteModule(module);
    }

    internal static MenuFlyout BuildModuleMenu(MainWindow shell, Module module, Action? edit = null)
    {
        var model = shell.Model;
        var pinned = model.IsPinned(PinKind.Module, module.Id, module.ProjectId);
        return Ui.Menu(
            // On the Modules page a click on the name does this.
            edit is not null ? null : Ui.Item("Show its tasks", () =>
            {
                model.Destination = Destination.Project(module.ProjectId);
                model.ShowWorkItems(module: module);
            }, LineIcon.List),
            Ui.Item("Edit", edit ?? (() => model.ModuleBeingEdited = module), LineIcon.Edit),
            Ui.Item(pinned ? "Unpin from sidebar" : "Pin to sidebar", () => TogglePin(model, PinKind.Module, module.Id, module.ProjectId), LineIcon.Pin),
            Ui.Item("Hand off", () =>
            {
                if (model.ProjectWithId(module.ProjectId) is { } project) shell.HandOff.Show(project.Key, module: module.Name);
            }, LineIcon.HandOff),
            Ui.Separator(),
            Ui.Item("Delete", () => AskToDelete(shell, module), LineIcon.Trash, "module-delete"));
    }

    public static (int Done, int Total, double Fraction, string Percent) Progress(IEnumerable<TaskItem> tasks)
    {
        var list = tasks.ToList();
        var done = list.Count(task => task.Status == TaskStatus.Done);
        var fraction = list.Count == 0 ? 0 : done / (double)list.Count;
        return (done, list.Count, fraction, $"{Math.Round(fraction * 100)}%");
    }
}
