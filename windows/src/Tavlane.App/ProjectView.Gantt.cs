using System.Globalization;
using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Tavlane.App;

/// The Timeline view of Tasks (OB-55; the code keeps its older name, Gantt): a line per dated task
/// under its module, the names at the left and a bar from the start date to the due date at the
/// right. `Gantt` (Core) decides what goes where; this draws it and changes dates by a drag.
///
/// The page is kept. The bars scroll both ways in one ScrollViewer; the names follow it up and
/// down and the day head sideways through the scroller's own offset in the compositor, so no
/// frame has one part ahead of another. Only the lines and the days near the view exist.
public sealed partial class ProjectView
{
    private const double GanttRow = 40, GanttHead = 44, GanttBarHeight = 30;

    /// One line of the page. `Kind`: 'm' a module (a button that folds it), 't' a dated task, 'f' the line that says how
    /// many tasks have no dates, 'l' one of those tasks while that line is open.
    private sealed record GanttLine(char Kind, GanttGroup? Group = null, GanttBar? Bar = null, TaskItem? Loose = null);

    private Grid? ganttRoot;
    private string? ganttLook, ganttProjectId, ganttPlaced, ganttCellsFor, ganttHoverId, ganttFocusId;
    private ScrollViewer ganttScroll = null!;
    private Canvas ganttTime = null!, ganttNames = null!, ganttHeadMove = null!, ganttHeadCells = null!, ganttArrows = null!;
    private TextBlock ganttMonth = null!, ganttScaleText = null!, ganttTagText = null!;
    private Path ganttWeekends = null!, ganttHeadWeekends = null!;
    private Rectangle ganttTodayLine = null!, ganttHeadToday = null!;
    private Path ganttLinks = null!, ganttLateLinks = null!;
    private Border ganttTag = null!;
    /// The day (and the part of it) at the timeline's left edge, kept at any width and scale. Null
    /// goes to today. A day, not a scroll offset: a wide window has less to scroll (OB-22).
    private DateTime? ganttLeft;
    private GanttChart? ganttChart;
    private GanttScale ganttScale;
    private double ganttDay = 44, ganttDays, ganttNamesWidth = 336, ganttSizedFor, ganttWeekendsFor, ganttCovered, ganttWheel;
    private int ganttToday;
    private (double From, double To) ganttHeadDrawn = (0, -1);
    private readonly List<GanttLine> ganttLines = new();
    private readonly Dictionary<int, GanttRowView> ganttViews = new();
    private readonly Dictionary<string, int> ganttLineOf = new();
    private readonly Dictionary<string, List<ItemLink>> ganttLinkCache = new();
    /// The modules folded to their line, by id ("" for the tasks without one), until another project shows.
    private readonly HashSet<string> ganttFolded = new();
    private bool ganttLooseOpen, ganttToTop, ganttGlides;
    private TaskItem? ganttLooseDrag;
    /// The bar that is being dragged: by which end ('s', 'e', or 'm' for the whole bar), where the
    /// pointer went down on the timeline, and how many days it is moved by now.
    private (GanttRowView View, char End, double From, int Days, bool Moved)? ganttDrag;

    private static double GanttDayWidth(GanttScale scale) => scale switch { GanttScale.Week => 88.0, GanttScale.Month => 44.0, _ => 15.0 };

    private static string GanttScaleName(GanttScale scale) => scale switch { GanttScale.Week => "Days", GanttScale.Month => "Weeks", _ => "Months" };

    private FrameworkElement GanttPage()
    {
        var today = Day.Now().Date;
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        if (ganttRoot is null || look != ganttLook)
        {
            // Other brushes: the kept parts are made again in them.
            ganttLook = look;
            GanttSetup();
        }
        GanttDragEnd(save: false);
        if (ganttProjectId != Model.SelectedProject?.Id)
        {
            ganttFolded.Clear();
            (ganttProjectId, ganttLeft, ganttLooseOpen, ganttPlaced, ganttToTop) = (Model.SelectedProject?.Id, null, false, null, true);
        }
        var chart = ganttChart = Gantt.Plan(Model.Lanes.SelectMany(lane => Model.VisibleTasks(lane)).ToList(), Model.Modules, today);
        if (chart.Groups.Count == 0 && chart.Unscheduled.Count == 0)
            return States.NoTasks(shell).Id("gantt", "Timeline");

        ganttLines.Clear();
        ganttLineOf.Clear();
        ganttLinkCache.Clear();
        foreach (var group in chart.Groups)
        {
            ganttLines.Add(new GanttLine('m', group));
            if (ganttFolded.Contains(group.Module?.Id ?? "")) continue;
            foreach (var bar in group.Bars)
            {
                ganttLineOf[bar.Task.Id] = ganttLines.Count;
                ganttLines.Add(new GanttLine('t', group, bar));
            }
        }
        ganttLines.Add(new GanttLine('f'));
        if (ganttLooseOpen)
            foreach (var task in chart.Unscheduled) ganttLines.Add(new GanttLine('l', Loose: task));

        ganttScale = Settings.Choice(SettingKey.GanttScale, GanttScale.Month);
        ganttDay = GanttDayWidth(ganttScale);
        ganttToday = chart.Offset(today);
        ganttScaleText.Text = GanttScaleName(ganttScale);
        // The view goes to its day again only when what places it changed: a render for an agent's
        // edit leaves a scroll alone, and only then does a bar glide to a new date.
        var placed = $"{ganttProjectId}|{ganttScale}|{Day.String(chart.From)}";
        var place = placed != ganttPlaced;
        ganttPlaced = placed;
        GanttExtent(place);
        ganttGlides = !place;
        GanttRealize(refill: true);
        ganttGlides = false;
        GanttShowLinks();
        return ganttRoot!;
    }

    private void GanttCovered(double width)
    {
        ganttCovered = width;
        if (ganttRoot is not null) ganttRoot.Padding = new Thickness(0, 0, width, 0);
    }

    private static void GanttClip(FrameworkElement host) =>
        host.SizeChanged += (_, e) => host.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

    /// Builds the kept page: the month and the scale over the names, the day head over the bars.
    private void GanttSetup()
    {
        ganttViews.Clear();
        (ganttCellsFor, ganttPlaced, ganttDrag, ganttSizedFor) = (null, null, null, 0);

        ganttMonth = Ui.BodyStrong("");
        (ganttMonth.TextTrimming, ganttMonth.VerticalAlignment) = (TextTrimming.CharacterEllipsis, VerticalAlignment.Center);
        ganttScaleText = Ui.Text("", 13);
        var scale = new Button
        {
            Content = Ui.Row(4, ganttScaleText, Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary)),
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(9, 0, 7, 0),
            Flyout = Ui.LazyMenu(() => Ui.Menu(Enum.GetValues<GanttScale>().Select(value => (MenuFlyoutItemBase?)Ui
                .Radio(GanttScaleName(value), "gantt-scale", value == ganttScale, () => GanttSetScale(value))
                .Id($"gantt-scale-{AppSettings.RawValue(value)}").Tip(value.Tip())).ToArray())),
        }.Id("gantt-scale", "Scale").Tip("How much time the page shows (Ctrl with the wheel)");
        var goToday = Ui.Button("Today", GanttToday, kind: ButtonKind.Quiet).Id("gantt-today").Tip("Back to today (T)");
        var head = Ui.Columns("*,auto,auto", ganttMonth, goToday, scale);
        (head.ColumnSpacing, head.Padding) = (4, new Thickness(20, 0, 12, 0));
        var headBox = new Border { Child = head, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 1, 1) };

        // The names: one Tab stop, arrows between the lines.
        ganttNames = new Canvas
        {
            VerticalAlignment = VerticalAlignment.Top,
            TabFocusNavigation = KeyboardNavigationMode.Once,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };
        var namesHost = new Grid { Background = Ui.Transparent, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 1, 0) };
        namesHost.Children.Add(ganttNames);
        GanttClip(namesHost);
        // The names are not in the scroller: the wheel over them scrolls it.
        namesHost.PointerWheelChanged += (_, e) =>
        {
            ganttScroll.ChangeView(null, ganttScroll.VerticalOffset - e.GetCurrentPoint(namesHost).Properties.MouseWheelDelta, null, true);
            e.Handled = true;
        };

        ganttHeadWeekends = new Path { Fill = Ui.Sunk };
        ganttHeadToday = new Rectangle { Width = 1.5, Height = 8, Fill = Ui.Accent };
        Canvas.SetTop(ganttHeadToday, GanttHead - 8);
        ganttHeadCells = new Canvas();
        ganttHeadMove = new Canvas { Height = GanttHead, HorizontalAlignment = HorizontalAlignment.Left };
        ganttHeadMove.Children.Add(ganttHeadWeekends);
        ganttHeadMove.Children.Add(ganttHeadCells);
        ganttHeadMove.Children.Add(ganttHeadToday);
        var headHost = new Grid { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        headHost.Children.Add(ganttHeadMove);
        GanttClip(headHost);

        ganttWeekends = new Path { Fill = Ui.Sunk, IsHitTestVisible = false };
        ganttTodayLine = new Rectangle { Width = 1.5, Fill = Ui.Accent, IsHitTestVisible = false };
        ganttLinks = new Path { Stroke = Ui.TextTertiary, StrokeThickness = 1.25, IsHitTestVisible = false };
        ganttLateLinks = new Path { Stroke = Ui.Late, StrokeThickness = 1.25, IsHitTestVisible = false };
        ganttTagText = Ui.Small("", Ui.PageBackground);
        ganttTag = new Border
        {
            Child = ganttTagText,
            Background = Ui.TextPrimary,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        Canvas.SetZIndex(ganttLinks, 2);
        Canvas.SetZIndex(ganttLateLinks, 2);
        Canvas.SetZIndex(ganttTag, 3);
        ganttTime = new Canvas
        {
            Background = Ui.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            AllowDrop = true,
            TabFocusNavigation = KeyboardNavigationMode.Once,
        };
        foreach (var part in new UIElement[] { ganttWeekends, ganttTodayLine, ganttLinks, ganttLateLinks, ganttTag }) ganttTime.Children.Add(part);
        // Ctrl with the wheel: another scale, with the day under the pointer still under it.
        ganttTime.PointerWheelChanged += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) || ganttChart is not { } chart) return;
            e.Handled = true;
            var point = e.GetCurrentPoint(ganttTime);
            // A touchpad sends many small steps: one scale a notch.
            ganttWheel += point.Properties.MouseWheelDelta;
            if (Math.Abs(ganttWheel) < 120) return;
            var next = (int)ganttScale + (ganttWheel > 0 ? -1 : 1);
            ganttWheel = 0;
            if (next < (int)GanttScale.Week || next > (int)GanttScale.Quarter) return;
            var width = GanttDayWidth((GanttScale)next);
            var left = point.Position.X / ganttDay * width - (point.Position.X - ganttScroll.HorizontalOffset);
            ganttLeft = chart.From.AddDays(Math.Max(0, left) / width);
            Settings.Set(SettingKey.GanttScale, (GanttScale)next);
        };
        // A task without dates, dragged in from its line under the last module.
        ganttTime.DragOver += (_, e) =>
        {
            if (ganttLooseDrag is null || ganttChart is not { } chart) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            var day = chart.From.AddDays(Math.Floor(e.GetPosition(ganttTime).X / ganttDay));
            (e.DragUIOverride.Caption, e.DragUIOverride.IsCaptionVisible, e.DragUIOverride.IsGlyphVisible) =
                ($"Due {day.ToString("MMM d", CultureInfo.CurrentCulture)}", true, false);
        };
        ganttTime.Drop += (_, e) =>
        {
            if (ganttLooseDrag is not { } dragged || ganttChart is not { } chart) return;
            ganttLooseDrag = null;
            var day = chart.From.AddDays(Math.Floor(e.GetPosition(ganttTime).X / ganttDay));
            if (Model.Tasks.FirstOrDefault(item => item.Id == dragged.Id) is { } task) CalendarSetDates(task, task.StartDate, Day.String(day));
        };

        ganttScroll = new ScrollViewer
        {
            Content = ganttTime,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ZoomMode = ZoomMode.Disabled,
            IsTabStop = false,
            // A click on a long bar must not scroll to its start: `GanttReveal` brings a bar the keyboard is on into view.
            BringIntoViewOnFocusChange = false,
        }.Id("gantt-timeline", "Timeline");
        ganttScroll.Loaded += (_, _) =>
        {
            GanttFollow();
            GanttExtent(place: true);
            GanttRealize(refill: false);
        };
        ganttScroll.SizeChanged += (_, _) =>
        {
            GanttExtent(place: false);
            GanttRealize(refill: false);
        };
        ganttScroll.ViewChanged += (_, _) =>
        {
            GanttRealize(refill: false);
            // A resize changes the width before the timeline is sized for it, and the place that cut short is not where the user scrolled to.
            if (ganttChart is { } chart && ganttSizedFor > 0 && Math.Abs(ganttScroll.ViewportWidth - ganttSizedFor) <= 1)
                ganttLeft = chart.From.AddDays(ganttScroll.HorizontalOffset / ganttDay);
        };

        // Over the timeline, moving up and down with it: the arrows of the lines whose bar is out of view.
        ganttArrows = new Canvas { VerticalAlignment = VerticalAlignment.Top };
        var arrowsHost = new Grid();
        arrowsHost.Children.Add(ganttArrows);
        GanttClip(arrowsHost);

        var root = new Grid { Padding = new Thickness(0, 0, ganttCovered, 0) }.Id("gantt", "Timeline");
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ganttNamesWidth) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(GanttHead) });
        root.RowDefinitions.Add(new RowDefinition());
        void Put(FrameworkElement element, int row, int column)
        {
            Grid.SetRow(element, row);
            Grid.SetColumn(element, column);
            root.Children.Add(element);
        }
        Put(headBox, 0, 0);
        Put(headHost, 0, 1);
        Put(namesHost, 1, 0);
        Put(ganttScroll, 1, 1);
        Put(arrowsHost, 1, 1);
        // The names take 336 px where the page has them, less on a narrow one so the bars keep some room.
        root.SizeChanged += (_, e) =>
        {
            var names = Math.Clamp(Math.Floor((e.NewSize.Width - ganttCovered) * 0.4), 200, 336);
            if (names == ganttNamesWidth) return;
            ganttNamesWidth = names;
            root.ColumnDefinitions[0].Width = new GridLength(names);
            GanttRealize(refill: true);
        };
        root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.T || e.OriginalSource is TextBox || ListHeld(VirtualKey.Control) || ListHeld(VirtualKey.Menu)) return;
            GanttToday();
            e.Handled = true;
        };
        ganttRoot = root;
    }

    /// The names and the arrows move up and down with the bars, and the day head sideways, by the
    /// scroller's own offset in the compositor.
    private void GanttFollow()
    {
        var set = ElementCompositionPreview.GetScrollViewerManipulationPropertySet(ganttScroll);
        void Follow(UIElement element, string expression)
        {
            var move = set.Compositor.CreateExpressionAnimation(expression);
            move.SetReferenceParameter("scroll", set);
            move.Target = "Translation";
            element.StartAnimation(move);
        }
        Follow(ganttNames, "Vector3(0, scroll.Translation.Y, 0)");
        Follow(ganttArrows, "Vector3(0, scroll.Translation.Y, 0)");
        Follow(ganttHeadMove, "Vector3(scroll.Translation.X, 0, 0)");
    }

    /// Where the left edge goes, in pixels: the day it was on, or whole days before today, so that
    /// what led up to it has two fifths of the page.
    private double GanttOffset() => ganttChart is not { } chart ? 0
        : ganttLeft is { } left ? Math.Max(0, (left - chart.From).TotalDays * ganttDay)
        : Math.Max(0, ganttToday - Math.Floor((ganttScroll.ViewportWidth > 0 ? ganttScroll.ViewportWidth : 900) * 0.4 / ganttDay)) * ganttDay;

    /// Sizes the timeline: its own days and enough more to fill the page from where its left edge
    /// is, so the edge can stay on its day however wide the window gets. `place` scrolls there, as
    /// another width does.
    private void GanttExtent(bool place)
    {
        if (ganttChart is not { } chart) return;
        var offset = GanttOffset();
        var days = Gantt.DaysToDraw(chart.Days, offset, ganttScroll.ViewportWidth > 0 ? ganttScroll.ViewportWidth : 1600, ganttDay);
        var stamp = $"{ganttPlaced}|{days}|{ganttToday}";
        if (stamp != ganttCellsFor)
        {
            ganttCellsFor = stamp;
            ganttDays = days;
            ganttHeadCells.Children.Clear();
            ganttHeadDrawn = (0, -1);
            var width = days * ganttDay;
            (ganttTime.Width, ganttHeadMove.Width) = (width, width);
            ganttHeadWeekends.Data = GanttWeekends(GanttHead - 1);
            ganttWeekendsFor = 0;
            // Today: a line down the middle of its day, behind the bars.
            var x = ganttToday * ganttDay + ganttDay / 2 - 0.75;
            Canvas.SetLeft(ganttTodayLine, x);
            Canvas.SetLeft(ganttHeadToday, x);
        }
        var lines = ganttLines.Count * GanttRow;
        var height = Math.Max(lines, ganttScroll.ViewportHeight);
        (ganttTime.Height, ganttTodayLine.Height, ganttNames.Height, ganttArrows.Height) = (height, height, lines, lines);
        if (ganttWeekendsFor != height) ganttWeekends.Data = GanttWeekends(ganttWeekendsFor = height);

        var resized = ganttScroll.ViewportWidth > 0 && Math.Abs(ganttScroll.ViewportWidth - ganttSizedFor) > 1;
        if (ganttScroll.ViewportWidth > 0) ganttSizedFor = ganttScroll.ViewportWidth;
        if (!place && !resized) return;
        // Opening is at today, or where it was, with no scroll animation.
        ganttScroll.UpdateLayout();
        ganttScroll.ChangeView(offset, ganttToTop ? 0 : null, null, true);
        if (ganttScroll.IsLoaded) ganttToTop = false;
    }

    /// Saturdays and Sundays as one shape: a box a week, from the timeline's first day, a Monday.
    /// Not a repeating gradient brush: it made everything drawn over it look washed out.
    private Geometry GanttWeekends(double height)
    {
        var weekends = new GeometryGroup();
        for (var day = 5; day < ganttDays; day += 7)
            weekends.Children.Add(new RectangleGeometry { Rect = new Rect(day * ganttDay, 0, Math.Min(2, ganttDays - day) * ganttDay, height) });
        return weekends;
    }

    /// Makes the lines near the view, and lets go of the ones that left it. `refill` writes the
    /// lines that stay again, after the data changed.
    private void GanttRealize(bool refill)
    {
        if (ganttRoot is null || ganttChart is null) return;
        var height = ganttScroll.ViewportHeight > 0 ? ganttScroll.ViewportHeight : 1200;
        var first = Math.Max(0, (int)(ganttScroll.VerticalOffset / GanttRow) - 8);
        var last = Math.Min(ganttLines.Count - 1, (int)((ganttScroll.VerticalOffset + height) / GanttRow) + 8);
        foreach (var index in ganttViews.Keys.Where(index => index < first || index > last || ganttViews[index].Kind != ganttLines[index].Kind).ToList())
        {
            ganttViews[index].Remove();
            ganttViews.Remove(index);
        }
        for (var index = first; index <= last; index++)
        {
            var made = !ganttViews.TryGetValue(index, out var row);
            if (made) ganttViews[index] = row = new GanttRowView(this, ganttLines[index].Kind);
            if (made || refill) row!.Fill(index, ganttLines[index]);
        }
        GanttHeadRealize();
        GanttEdges();
        // The month a third into the view: the one most of it shows.
        var month = ganttChart.From.AddDays((ganttScroll.HorizontalOffset + ganttScroll.ViewportWidth / 3) / ganttDay).ToString(ganttNamesWidth < 260 ? "MMM" : "MMMM yyyy", CultureInfo.CurrentCulture);
        if (ganttMonth.Text != month) ganttMonth.Text = month;
    }

    /// The day head's numbers near the view: a day each, or in Months the day each week starts.
    private void GanttHeadRealize()
    {
        if (ganttChart is not { } chart) return;
        var (from, to) = (ganttScroll.HorizontalOffset, ganttScroll.HorizontalOffset + (ganttScroll.ViewportWidth > 0 ? ganttScroll.ViewportWidth : 1600));
        if (from >= ganttHeadDrawn.From && to <= ganttHeadDrawn.To) return;
        ganttHeadDrawn = (from - 600, to + 600);
        ganttHeadCells.Children.Clear();
        var culture = CultureInfo.CurrentCulture;
        // The timeline starts on a Monday, so every seventh day is one.
        var step = ganttScale == GanttScale.Quarter ? 7 : 1;
        for (var at = Math.Max(0, (int)(ganttHeadDrawn.From / ganttDay) / step * step); at < ganttDays && at * ganttDay <= ganttHeadDrawn.To; at += step)
        {
            var day = chart.From.AddDays(at);
            // The month is said where it changes, so a week's number is never read as the month before's.
            var text = step > 1 && day.Day <= 7 ? day.ToString("MMM d", culture) : day.Day.ToString(culture);
            var label = Ui.Text(text, 12, at == ganttToday ? FontWeights.Bold : null, at == ganttToday ? Ui.Accent : Ui.TextTertiary);
            var width = Math.Max(ganttDay, 44);
            (label.Width, label.TextAlignment) = (width, TextAlignment.Center);
            // The head shows numbers only; the day's name and the week's number are a pointer away.
            ToolTipService.SetToolTip(label, $"{day.ToString("dddd, MMMM d", culture)} \u00B7 Week {Gantt.Week(day).Week}");
            Canvas.SetLeft(label, at * ganttDay + (ganttDay - width) / 2);
            Canvas.SetTop(label, (GanttHead - 16) / 2);
            ganttHeadCells.Children.Add(label);
        }
    }

    /// An arrow shows on a line while its bar is out of view, at the edge the bar is past.
    private void GanttEdges()
    {
        var (offset, viewport) = (ganttScroll.HorizontalOffset, ganttScroll.ViewportWidth);
        if (viewport <= 0) return;
        foreach (var row in ganttViews.Values)
        {
            if (row.Arrow is not { } arrow) continue;
            row.KeepInView(offset);
            var side = Gantt.OutOfView(row.Left, row.Width, offset, viewport);
            arrow.Visibility = side == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (side == 0) continue;
            Canvas.SetLeft(arrow, side < 0 ? 6 : Math.Max(6, viewport - 46));
            if (side == row.Side) continue;
            row.Side = side;
            arrow.Content = Ui.Icon(side < 0 ? LineIcon.ChevronLeft : LineIcon.ChevronRight, 12, Ui.TextSecondary);
        }
    }

    /// A bar's place on the timeline: its days, less a gap at each end, and never too short for its ring.
    private (double Left, double Width) GanttPlace(DateTime start, DateTime end) =>
        (ganttChart!.Offset(start) * ganttDay + 4, Math.Max(((end - start).Days + 1) * ganttDay - 8, 28));

    /// Scrolls until a line's bar shows: up or down when the line is out of view, and sideways
    /// when the bar is (`always`: to the bar's start, from its arrow).
    private void GanttReveal(GanttRowView row, bool always)
    {
        var (viewWidth, viewHeight) = (ganttScroll.ViewportWidth, ganttScroll.ViewportHeight);
        double? x = always || Gantt.OutOfView(row.Left, row.Width, ganttScroll.HorizontalOffset, viewWidth) != 0
            ? Math.Max(0, row.Left - 2 * ganttDay - 24) : null;
        var top = row.Index * GanttRow;
        double? y = top < ganttScroll.VerticalOffset ? top
            : top + GanttRow > ganttScroll.VerticalOffset + viewHeight ? top + GanttRow - viewHeight : null;
        if (x is not null || y is not null) ganttScroll.ChangeView(x, y, null, !Motion.Enabled);
    }

    /// Another scale from a menu: today keeps its place when it is in view, else the left edge its day.
    private void GanttSetScale(GanttScale scale)
    {
        var at = ganttToday * ganttDay - ganttScroll.HorizontalOffset;
        if (at >= 0 && at < ganttScroll.ViewportWidth) ganttLeft = null;
        Settings.Set(SettingKey.GanttScale, scale);
    }

    /// Back to today, with the scroller's own glide.
    private void GanttToday()
    {
        ganttLeft = null;
        GanttExtent(place: false);
        ganttScroll.UpdateLayout();
        ganttScroll.ChangeView(GanttOffset(), null, null, !Motion.Enabled);
    }

    /// The `blocks` links of the task under the pointer, or else the one with the keyboard, as thin
    /// curves from the end of what blocks to the start of what waits; in the Late color where the
    /// one that waits starts before the other, still open, ends.
    private void GanttShowLinks()
    {
        (ganttLinks.Data, ganttLateLinks.Data) = (null, null);
        if ((ganttHoverId ?? ganttFocusId) is not { } id || !ganttLineOf.ContainsKey(id)) return;
        if (!ganttLinkCache.TryGetValue(id, out var links)) ganttLinkCache[id] = links = Model.LinksFor(id);
        var (plain, late) = (new GeometryGroup(), new GeometryGroup());
        foreach (var link in links)
        {
            if (link.Kind != LinkKind.Blocks || link.TargetItem is not { } target) continue;
            if (!ganttLineOf.TryGetValue(link.SourceItem, out var a) || !ganttLineOf.TryGetValue(target, out var b)) continue;
            var (first, then) = (ganttLines[a].Bar!, ganttLines[b].Bar!);
            var (from, to) = (GanttPlace(first.Start, first.End), GanttPlace(then.Start, then.End));
            var (x1, y1, x2, y2) = (from.Left + from.Width, a * GanttRow + GanttRow / 2, to.Left, b * GanttRow + GanttRow / 2);
            var bend = Math.Max(24, Math.Abs(x2 - x1) / 2);
            var figure = new PathFigure { StartPoint = new Point(x1, y1), IsClosed = false, IsFilled = false };
            figure.Segments.Add(new BezierSegment { Point1 = new Point(x1 + bend, y1), Point2 = new Point(x2 - bend, y2), Point3 = new Point(x2, y2) });
            var curve = new PathGeometry();
            curve.Figures.Add(figure);
            (first.Task.Status != TaskStatus.Done && then.Start <= first.End ? late : plain).Children.Add(curve);
        }
        (ganttLinks.Data, ganttLateLinks.Data) = (plain, late);
    }

    // Dragging a bar. Only the bar moves, by its Translation; an end changes its width at once.

    private void GanttPress(GanttRowView row, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(row.Bar);
        // A finger scrolls the timeline; the mouse and the pen drag.
        if (!point.Properties.IsLeftButtonPressed || e.Pointer.PointerDeviceType == PointerDeviceType.Touch || row.Plan is null) return;
        var x = point.Position.X;
        var end = x < 8 ? 's' : x > row.Width - 8 ? 'e' : 'm';
        ganttDrag = (row, end, e.GetCurrentPoint(ganttTime).Position.X, 0, false);
        row.Bar!.Focus(FocusState.Pointer);
        row.Bar.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private static (DateTime Start, DateTime End) GanttDragged(GanttBar plan, char end, int days) => end switch
    {
        's' => (plan.Start.AddDays(days), plan.End),
        'e' => (plan.Start, plan.End.AddDays(days)),
        _ => (plan.Start.AddDays(days), plan.End.AddDays(days)),
    };

    private void GanttDragMove(GanttRowView row, PointerRoutedEventArgs e)
    {
        if (ganttDrag is not { } drag || !ReferenceEquals(drag.View, row) || row.Plan is not { } plan || row.Bar is not { } bar) return;
        var by = e.GetCurrentPoint(ganttTime).Position.X - drag.From;
        if (!drag.Moved && Math.Abs(by) < 4) return;
        // Whole days, and an end stops on the day of the other one.
        var length = (plan.End - plan.Start).Days + 1;
        var days = (int)Math.Round(by / ganttDay);
        days = drag.End switch { 's' => Math.Min(days, length - 1), 'e' => Math.Max(days, 1 - length), _ => days };
        ganttDrag = (drag.View, drag.End, drag.From, days, true);
        var shift = days * ganttDay;
        bar.Translation = new Vector3(drag.End == 'e' ? 0 : (float)shift, 0, 0);
        bar.Width = drag.End switch { 's' => row.Width - shift, 'e' => row.Width + shift, _ => row.Width };
        // The date under the pointer, in a small tag above the bar.
        var (start, end) = GanttDragged(plan, drag.End, days);
        static string Short(DateTime day) => day.ToString("MMM d", CultureInfo.CurrentCulture);
        ganttTagText.Text = drag.End switch { 's' => Short(start), 'e' => Short(end), _ => start == end ? Short(start) : $"{Short(start)} – {Short(end)}" };
        ganttTag.Visibility = Visibility.Visible;
        Canvas.SetLeft(ganttTag, drag.End == 'e' ? Math.Max(row.Left, row.Left + bar.Width - 48) : row.Left + shift);
        Canvas.SetTop(ganttTag, row.Index * GanttRow - 18);
    }

    /// Ends a drag: the bar goes where it was, or with `save` and a move of a day or more, where
    /// it was let go, and the dates are saved at once with Undo (the Calendar's save). `glide` is
    /// a move by the keyboard, which has no pointer to follow.
    private void GanttDragEnd(bool save, bool glide = false)
    {
        if (ganttDrag is not { } drag) return;
        ganttDrag = null;
        ganttTag.Visibility = Visibility.Collapsed;
        var row = drag.View;
        if (row.Bar is not { } bar || row.Plan is not { } plan || row.Task is not { } task) return;
        bar.Translation = default;
        bar.Width = row.Width;
        if (!save || !drag.Moved || drag.Days == 0) return;
        var (start, end) = GanttDragged(plan, drag.End, drag.Days);
        // Where it will be once the store has answered, so nothing jumps back in between.
        var was = row.Left;
        row.Place(GanttPlace(start, end));
        if (glide) Motion.Settle(bar, (float)(was - row.Left));
        // A task with one date keeps one, unless an end was pulled away from the other.
        var ranged = start < end;
        CalendarSetDates(task, task.StartDate is not null || ranged ? Day.String(start) : null, task.DueDate is not null || ranged ? Day.String(end) : null);
        // A change the store refused: the bar goes back.
        shell.Invalidate();
    }

    private void GanttKey(GanttRowView row, KeyRoutedEventArgs e)
    {
        if (row.Task is not { } task || row.Plan is not { } plan || row.Bar is not { } bar) return;
        if (e.Key == VirtualKey.Escape && ganttDrag is not null)
        {
            bar.ReleasePointerCaptures();
            GanttDragEnd(save: false);
            e.Handled = true;
            return;
        }
        var step = e.Key switch { VirtualKey.Left => -1, VirtualKey.Right => 1, _ => 0 };
        if (step != 0 && ListHeld(VirtualKey.Menu))
        {
            // Alt with an arrow moves the task by a day; with Shift too, only its due date.
            var end = ListHeld(VirtualKey.Shift) ? 'e' : 'm';
            e.Handled = true;
            if (end == 'e' && plan.End.AddDays(step) < plan.Start) return;
            ganttDrag = (row, end, 0, step, true);
            GanttDragEnd(save: true, glide: true);
        }
        else if (e.Key is VirtualKey.Up or VirtualKey.Down)
        {
            var by = e.Key == VirtualKey.Up ? -1 : 1;
            var next = row.Index + by;
            while (next >= 0 && next < ganttLines.Count && ganttLines[next].Kind != 't') next += by;
            if (ganttViews.TryGetValue(next, out var other)) other.Bar?.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
        else if (e.Key is VirtualKey.Enter or VirtualKey.Space)
        {
            Model.SelectedTaskId = task.Id;
            e.Handled = true;
        }
    }

    /// The elements of one line: its name at the left and, for a task, its bar and the arrow that
    /// shows while the bar is out of view; for a module, the line over its dates. Built once for
    /// a kind of line and written again as the line's task changes.
    private sealed class GanttRowView
    {
        private readonly ProjectView view;
        public readonly char Kind;
        private readonly FrameworkElement name;
        private readonly TextBlock id = Ui.Small(""), title = Ui.Text("", 13), note = Ui.Small(""), date = Ui.Small("");
        private readonly Border ring = new() { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        private readonly Rectangle? span;
        private readonly Border? shape;
        /// The ring and the date in a bar.
        private readonly Grid? body;
        private readonly Button? button, setDate;
        private readonly FrameworkElement? chevron;
        /// A task's duration, on a ground of its own.
        private readonly Border? length;
        /// The module of a module's line, "" for the tasks without one.
        private string? moduleId;
        private bool? open;
        public readonly ContentControl? Bar;
        public readonly Button? Arrow;
        public TaskItem? Task;
        public GanttBar? Plan;
        /// The bar's place on the timeline.
        public double Left, Width;
        public int Index, Side;
        private string ringKey = "";
        private bool selected;

        public GanttRowView(ProjectView view, char kind)
        {
            (this.view, Kind) = (view, kind);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            (id.VerticalAlignment, title.VerticalAlignment, note.VerticalAlignment, date.VerticalAlignment) =
                (VerticalAlignment.Center, VerticalAlignment.Center, VerticalAlignment.Center, VerticalAlignment.Center);
            switch (kind)
            {
                case 'm':
                {
                    title.FontWeight = FontWeights.SemiBold;
                    var icon = Ui.Icon(LineIcon.Modules, 16, Ui.TextSecondary);
                    icon.VerticalAlignment = VerticalAlignment.Center;
                    chevron = Ui.Icon(LineIcon.ChevronRight, 12, Ui.TextSecondary);
                    chevron.VerticalAlignment = VerticalAlignment.Center;
                    var line = Ui.Columns("auto,auto,*,auto", chevron, icon, title, note);
                    line.ColumnSpacing = 8;
                    name = button = Line(line, 20);
                    button.Click += (_, _) =>
                    {
                        if (moduleId is null) return;
                        if (!view.ganttFolded.Remove(moduleId)) view.ganttFolded.Add(moduleId);
                        view.Render();
                    };
                    span = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = Ui.StrongLine, IsHitTestVisible = false };
                    view.ganttTime.Children.Add(span);
                    break;
                }
                case 't':
                {
                    id.Width = 52;
                    var line = Ui.Columns("auto,*", id, title);
                    line.ColumnSpacing = 8;
                    // How long it takes, over the end of the title while the pointer or the panel is on the task.
                    length = new Border { Child = note, Padding = new Thickness(10, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0 };
                    Grid.SetColumn(length, 1);
                    line.Children.Add(length);
                    button = Line(line, 28);
                    button.Padding = new Thickness(28, 0, 6, 0);
                    Cursors.Menu[button] = Parts.TaskMenu(view.shell, () => Task!);
                    button.Click += (_, _) => Open();
                    button.DoubleTapped += (_, _) => OpenWhole();
                    // The pointer on a name marks its bar, and on a bar its name.
                    button.PointerEntered += (_, _) => Hover(true);
                    button.PointerExited += (_, _) => Hover(false);
                    name = button;

                    body = Ui.Columns("auto,*", ring, date);
                    (body.ColumnSpacing, body.Margin) = (6, new Thickness(6, 0, 6, 0));
                    var inner = new Grid();
                    foreach (var part in new UIElement[] { body, new SheetGrip { HorizontalAlignment = HorizontalAlignment.Left }, new SheetGrip() }) inner.Children.Add(part);
                    shape = new Border
                    {
                        Child = inner,
                        Background = Ui.Raised,
                        BorderBrush = Ui.StrongLine,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(7),
                    };
                    var bar = Bar = new ContentControl
                    {
                        Content = shape,
                        Height = GanttBarHeight,
                        IsTabStop = true,
                        UseSystemFocusVisuals = true,
                        CornerRadius = new CornerRadius(7),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        VerticalContentAlignment = VerticalAlignment.Stretch,
                    };
                    bar.Hand();
                    Cursors.Menu[bar] = Parts.TaskMenu(view.shell, () => Task!);
                    bar.Tapped += (_, _) => Open();
                    bar.DoubleTapped += (_, _) => OpenWhole();
                    bar.PointerEntered += (_, _) => Hover(true);
                    bar.PointerExited += (_, _) => Hover(false);
                    bar.PointerPressed += (_, e) => view.GanttPress(this, e);
                    bar.PointerMoved += (_, e) => view.GanttDragMove(this, e);
                    bar.PointerReleased += (_, e) =>
                    {
                        // A press let go where it went down is a click, whatever became of the tap.
                        var clicked = view.ganttDrag is { } drag && !drag.Moved;
                        view.GanttDragEnd(save: true);
                        bar.ReleasePointerCapture(e.Pointer);
                        if (clicked) Open();
                    };
                    bar.PointerCaptureLost += (_, _) => view.GanttDragEnd(save: false);
                    bar.KeyDown += (_, e) => view.GanttKey(this, e);
                    bar.GotFocus += (_, _) =>
                    {
                        view.ganttFocusId = Task?.Id;
                        view.GanttShowLinks();
                        if (bar.FocusState == FocusState.Keyboard) view.GanttReveal(this, always: false);
                    };
                    bar.LostFocus += (_, _) =>
                    {
                        if (view.ganttFocusId == Task?.Id) view.ganttFocusId = null;
                        view.GanttShowLinks();
                    };
                    view.ganttTime.Children.Add(bar);

                    Arrow = new Button
                    {
                        Width = 24,
                        Height = 24,
                        MinWidth = 0,
                        MinHeight = 0,
                        Padding = new Thickness(0),
                        Background = Ui.Raised,
                        BorderBrush = Ui.StrongLine,
                        IsTabStop = false,
                        Visibility = Visibility.Collapsed,
                    }.Tip("Scroll to this task's bar");
                    Arrow.Click += (_, _) => view.GanttReveal(this, always: true);
                    view.ganttArrows.Children.Add(Arrow);
                    break;
                }
                case 'f':
                {
                    title.Foreground = Ui.TextTertiary;
                    chevron = Ui.Icon(LineIcon.ChevronRight, 12, Ui.TextSecondary);
                    chevron.VerticalAlignment = VerticalAlignment.Center;
                    title.Id("gantt-count");
                    name = button = Line(Ui.Row(6, title, chevron), 20).Id("gantt-unscheduled").Tip("Give them a date, or drag them onto a day");
                    button.Click += (_, _) =>
                    {
                        view.ganttLooseOpen = !view.ganttLooseOpen;
                        view.Render();
                    };
                    break;
                }
                default:
                {
                    id.Width = 52;
                    setDate = new Button
                    {
                        Content = Ui.Row(6, Ui.Icon(LineIcon.Calendar, 16, Ui.TextSecondary), Ui.Text("Set date", 13)),
                        Height = 28,
                        MinWidth = 0,
                        Padding = new Thickness(9, 0, 9, 0),
                        Background = Ui.Transparent,
                        BorderThickness = new Thickness(0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    setDate.Click += (_, _) =>
                    {
                        if (Task is not { } task) return;
                        var at = setDate.TransformToVisual(view.ganttRoot!).TransformPoint(new Point(0, setDate.ActualHeight + 4));
                        Picks.Day(view.ganttRoot!, at, "gantt-date", "Due date", null, day =>
                        {
                            if (day is not null && view.Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now) view.CalendarSetDates(now, now.StartDate, day);
                        }, () => view.ganttTime.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            // Its line is gone: the keyboard goes to the bar it became.
                            if (view.ganttLineOf.TryGetValue(task.Id, out var line) && view.ganttViews.TryGetValue(line, out var row)) row.Bar?.Focus(FocusState.Keyboard);
                        }));
                    };
                    // The button's click is not one on its line.
                    setDate.Tapped += (_, e) => e.Handled = true;
                    setDate.DoubleTapped += (_, e) => e.Handled = true;
                    var line = Ui.Columns("auto,*,auto", id, title, setDate);
                    (line.ColumnSpacing, line.Padding, line.Background) = (8, new Thickness(28, 0, 10, 0), Ui.Transparent);
                    // Not a button: a button keeps the pointer, and this line is dragged onto a day.
                    var row = new ContentControl
                    {
                        Content = line,
                        Height = GanttRow,
                        IsTabStop = true,
                        UseSystemFocusVisuals = true,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        VerticalContentAlignment = VerticalAlignment.Stretch,
                        CanDrag = true,
                    }.Tip("Drag onto a day to set the due date");
                    row.Hand();
                    Cursors.Menu[row] = Parts.TaskMenu(view.shell, () => Task!);
                    row.Tapped += (_, _) => Open();
                    row.DoubleTapped += (_, _) => OpenWhole();
                    row.KeyDown += (_, e) =>
                    {
                        if (e.Key is not (VirtualKey.Enter or VirtualKey.Space) || !ReferenceEquals(e.OriginalSource, row)) return;
                        Open();
                        e.Handled = true;
                    };
                    row.DragStarting += (_, args) =>
                    {
                        if (Task is null) return;
                        view.ganttLooseDrag = Task;
                        args.Data.SetText(view.Model.Identifier(Task));
                        args.Data.RequestedOperation = DataPackageOperation.Move;
                    };
                    row.DropCompleted += (_, _) => view.ganttLooseDrag = null;
                    name = row;
                    break;
                }
            }
            view.ganttNames.Children.Add(name);
        }

        /// The button that is one whole line at the left.
        private static Button Line(FrameworkElement content, double left) => new()
        {
            Content = content,
            Height = GanttRow,
            Padding = new Thickness(left, 0, 16, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        };

        private void Open()
        {
            if (Task is not null) view.Model.SelectedTaskId = Task.Id;
        }

        private void OpenWhole()
        {
            if (Task is not null) view.Model.OpenTaskPage(Task);
        }

        private void Hover(bool over)
        {
            view.ganttHoverId = over ? Task?.Id : null;
            Paint(over);
            view.GanttShowLinks();
        }

        private void Paint(bool over)
        {
            button!.Background = selected ? Ui.Selected : over ? Ui.Hover : Ui.Transparent;
            (length!.Background, length.Opacity) = (selected ? Ui.Selected : Ui.Hover, note.Text.Length > 0 && (selected || over) ? 1 : 0);
            if (shape is not null) shape.Background = selected ? Ui.Selected : over ? Ui.Hover : Ui.Raised;
        }

        /// The chevron points down while the line is open; it turns when that changes, not on the first fill.
        private void Turn(bool now)
        {
            if (open == now) return;
            Motion.Turn(chevron!, now ? 90 : 0, open is null ? 1 : 160);
            open = now;
        }

        public void Place((double Left, double Width) at)
        {
            (Left, Width) = at;
            Canvas.SetLeft(Bar!, Left);
            Bar!.Width = Width;
        }

        /// The ring and the date of a bar that begins left of the view stay at the view's edge: the
        /// date shows whole or not at all, and the ring alone where only that has room (OB-33).
        public void KeepInView(double scrolledTo)
        {
            if (body is null) return;
            const double ringWidth = 14;
            double? shift = null;
            if (date.Text.Length > 0)
            {
                date.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                shift = Gantt.TitleShift(Left, Gantt.TitleRoom(ringWidth + 6 + date.DesiredSize.Width, Width), scrolledTo);
            }
            date.Opacity = shift is null ? 0 : 1;
            shift ??= Gantt.TitleShift(Left, Gantt.TitleRoom(ringWidth, Width), scrolledTo);
            body.Opacity = shift is null && scrolledTo > Left ? 0 : 1;
            body.Translation = new System.Numerics.Vector3((float)(shift ?? 0), 0, 0);
        }

        public void Remove()
        {
            view.ganttNames.Children.Remove(name);
            if (span is not null) view.ganttTime.Children.Remove(span);
            if (Bar is not null) view.ganttTime.Children.Remove(Bar);
            if (Arrow is not null) view.ganttArrows.Children.Remove(Arrow);
        }

        public void Fill(int index, GanttLine line)
        {
            Index = index;
            var y = index * GanttRow;
            Canvas.SetTop(name, y);
            // Less the line at the names' right edge.
            name.Width = view.ganttNamesWidth - 1;
            var chart = view.ganttChart!;
            switch (Kind)
            {
                case 'm':
                {
                    var bars = line.Group!.Bars;
                    title.Text = line.Group.Module?.Name ?? "No module";
                    note.Text = $"{line.Group.Done} of {line.Group.Total}";
                    var next = line.Group.Module?.Id ?? "";
                    // A line handed to another module shows its fold at once.
                    if (next != moduleId) (moduleId, open) = (next, null);
                    var folded = view.ganttFolded.Contains(next);
                    Turn(!folded);
                    name.Id($"gantt-module-{title.Text}", $"{title.Text}, {line.Group.Done} of {line.Group.Total} done, {(folded ? "folded" : "open")}");
                    // A line from the module's first date to its last.
                    var (left, width) = view.GanttPlace(bars.Min(bar => bar.Start), bars.Max(bar => bar.End));
                    Canvas.SetLeft(span!, left);
                    Canvas.SetTop(span!, y + (GanttRow - 4) / 2);
                    span!.Width = width;
                    break;
                }
                case 't':
                {
                    var task = line.Bar!.Task;
                    var same = Task?.Id == task.Id;
                    (Task, Plan) = (task, line.Bar);
                    var key = view.Model.Identifier(task);
                    var done = task.Status == TaskStatus.Done;
                    var late = !done && task.DueDate is { } due && Day.IsOverdue(due);
                    selected = view.Model.SelectedTaskId == task.Id;
                    (id.Text, title.Text) = (key, task.Title);
                    note.Text = Gantt.Duration(task);
                    note.Id($"gantt-duration-{key}");
                    var dates = GanttDates(task);
                    var says = string.Join("\n", new[] { $"{key} {task.Title}", dates + (late ? " (late)" : ""), Gantt.Duration(task) }.Where(text => text.Length > 0));
                    button!.Id($"gantt-row-{key}", $"{key} {task.Title}");
                    ToolTipService.SetToolTip(button, says);

                    var was = Left;
                    Place(view.GanttPlace(line.Bar.Start, line.Bar.End));
                    Canvas.SetTop(Bar!, y + (GanttRow - GanttBarHeight) / 2);
                    // A bar an edit moved glides to its new place; its width changes at once.
                    if (same && view.ganttGlides && Math.Abs(was - Left) > 0.5) Motion.Settle(Bar!, (float)(was - Left));
                    // A late open task has a Late edge; the bar holds only the ring and the date, as far as it has room.
                    shape!.BorderBrush = late ? Ui.Late : Ui.StrongLine;
                    date.Text = Width < 72 || view.ganttScale == GanttScale.Quarter ? "" : task.DueDate == Day.Today ? "Today" : CalendarDate(task.DueDate ?? task.StartDate ?? "");
                    date.Foreground = done ? Ui.TextTertiary : Ui.TextSecondary;
                    var ringNow = $"{task.LaneId}|{task.Status}";
                    if (ringNow != ringKey)
                    {
                        ringKey = ringNow;
                        ring.Child = view.CalendarRing(task);
                    }
                    Bar!.Id($"gantt-bar-{key}", $"{key} {task.Title}, {dates}" + (late ? ", overdue" : ""));
                    ToolTipService.SetToolTip(Bar, says);
                    Paint(view.ganttHoverId == task.Id);

                    Arrow!.Id($"gantt-reveal-{key}", $"Scroll to the bar of {key}");
                    Canvas.SetTop(Arrow, y + (GanttRow - 24) / 2);
                    // Its side is found again: the bar may be elsewhere now.
                    (Side, Arrow!.Visibility) = (0, Visibility.Collapsed);
                    break;
                }
                case 'f':
                {
                    var loose = chart.Unscheduled.Count;
                    button!.Visibility = loose > 0 ? Visibility.Visible : Visibility.Collapsed;
                    title.Text = loose == 1 ? "1 task has no dates" : $"{loose} tasks have no dates";
                    Turn(view.ganttLooseOpen);
                    break;
                }
                default:
                {
                    var task = Task = line.Loose!;
                    var key = view.Model.Identifier(task);
                    (id.Text, title.Text) = (key, task.Title);
                    setDate!.Id($"gantt-set-date-{key}", $"Set a date for {key}");
                    name.Id($"gantt-loose-{key}", $"{key} {task.Title}, no dates");
                    break;
                }
            }
        }
    }

    private static string GanttDates(TaskItem task) => (task.StartDate, task.DueDate) switch
    {
        ({ } start, { } due) => $"{Day.Label(start)} – {Day.Label(due)}",
        ({ } start, null) => $"Starts {Day.Label(start)}",
        (null, { } due) => $"Due {Day.Label(due)}",
        _ => "",
    };
}
