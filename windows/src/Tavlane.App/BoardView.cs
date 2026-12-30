using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Tavlane.Core;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

public sealed class BoardView
{
    public const double LaneSpacing = 12;
    /// Lanes are one width; a wide window leaves room at the right, a narrow one scrolls sideways.
    public const double LaneSize = 268;
    public const double CollapsedLaneWidth = 40;
    private const double EdgeZone = 64;
    private const double EdgeStep = 22;
    private const string NewTaskTooltip = "New task · Shift-click for details";
    private const int InitialCardWindow = 24;
    private const int CardWindowBatch = 20;

    private readonly MainWindow shell;
    // No ground of its own, so what is under it (a lane's drop) still gets the pointer.
    private readonly Grid empty = new() { Margin = new Thickness(0, 64, 0, 0) };
    private readonly Grid root = new() { Background = Ui.Solid(Microsoft.UI.Colors.Transparent) };
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    };
    private readonly StackPanel lanesPanel = new() { Orientation = Orientation.Horizontal, Spacing = LaneSpacing, Padding = new Thickness(16, 12, 16, 0) };
    private readonly Dictionary<string, (Lane Lane, StackPanel Items, ScrollViewer Scroll, Border Column, bool Collapsed)> laneViews = new();
    private readonly Dictionary<string, List<WorkItemCard>> cardViews = new();
    private readonly List<(Lane Lane, SwimlaneRow Row, StackPanel Items, Border Cell, bool Collapsed)> swimlaneCells = new();
    private readonly List<(Lane Lane, FrameworkElement Column)> swimlaneHeaderColumns = new();
    private readonly HashSet<string> collapsedSwimlanes = new(StringComparer.Ordinal);
    private ScrollViewer? swimlaneVerticalScroll;
    private double swimlaneVerticalOffset;
    private readonly Dictionary<string, double> laneOffsets = new();
    private readonly Dictionary<string, int> laneRealizedCounts = new(StringComparer.Ordinal);
    /// The open lanes as they are drawn, kept from render to render: a render changes the cards that differ.
    private readonly Dictionary<string, LaneView> cachedLanes = new(StringComparer.Ordinal);
    /// Where each lane stood after the last render, so a lane that folds lets the others slide.
    private readonly Dictionary<string, (double X, bool Collapsed)> lanePlaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> laneRings = new(StringComparer.Ordinal);
    private string? renderedProjectId;
    private string? selectedCardId;
    /// The lane whose Collapse button, or strip, takes the keyboard after the next render.
    private string? focusLaneId;
    /// The Done lane whose ring plays the tick after the next render.
    private string? tickLaneId;
    /// The card the keyboard picked up with Space, and where it was.
    private (string TaskId, string LaneId, int Index)? carried;

    private sealed class LaneView
    {
        public required string Frame;
        public required Border Column;
        public required StackPanel Items;
        public required ScrollViewer Scroll;
        public required TextBlock Count;
        public required Button Collapse;
        public readonly Dictionary<string, (string Signature, WorkItemCard Card)> Cards = new(StringComparer.Ordinal);
        public TextBox? Field;
        public Button? More;
        public TextBlock? Note;
        public int Shown;
        public int Total;
    }

    private sealed record SwimlaneRow(
        string Key,
        string Title,
        SwimlaneGroup Mode,
        string? ValueId,
        Priority? PriorityValue,
        string? DotHex);
    private bool addingLane;
    /// The plus of each lane by its id: the keyboard goes there as the lane's New task field closes.
    private readonly Dictionary<string, Button> laneAdds = new();
    /// Each lane's number on screen, and how many cards it says: while a card is in the air it counts where it would land.
    private readonly Dictionary<string, (TextBlock Text, int Count)> laneCounts = new(StringComparer.Ordinal);
    private (Lane Lane, TextBox Box)? inlineDraft;
    private Drag? drag;
    private bool rendering;

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;
    private AppSettings Settings => shell.Settings;

    public BoardView(MainWindow shell)
    {
        this.shell = shell;
        scroll.Content = lanesPanel;
        root.Children.Add(scroll);
        root.Children.Add(empty);
        root.Id("board", "Board");
        root.Unloaded += (_, _) => CancelDrag();
        scroll.SizeChanged += (_, _) =>
        {
            if (swimlaneCells.Count > 0 && drag is null && SwimlaneSize(Columns) != swimlaneWidth) shell.Invalidate();
        };
        root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) => MoveDrag(e)), true);
        root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, e) => Release(e)), true);
        root.PointerCaptureLost += (_, e) => CaptureLost(e);
        root.Tapped += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, root) || ReferenceEquals(e.OriginalSource, lanesPanel) || ReferenceEquals(e.OriginalSource, scroll)) Model.SelectedTaskId = null;
        };
        root.IsTabStop = true;
        root.KeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox) return;
            if (e.Key == VirtualKey.Escape && drag is { Lifted: true, Landing: false } current)
            {
                // The card goes back to where it was.
                ResetDropSlot(current);
                Land();
                e.Handled = true;
                return;
            }
            if (e.Key == VirtualKey.Delete && Model.SelectedTask is { } task)
            {
                Model.RequestDelete(task);
                e.Handled = true;
            }
            if (e.Key == VirtualKey.Escape)
            {
                Model.SelectedTaskId = null;
                e.Handled = true;
            }
        };
    }

    private DoneDisplay DoneMode => Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed);

    /// A folded lane is a narrow strip. The List view shares which lanes are folded.
    private bool IsLaneCollapsed(Lane lane) => Model.IsLaneFolded(lane);

    private void SetLaneCollapsed(Lane lane, bool collapsed)
    {
        // The keyboard goes with it: from the Collapse button to the strip, and back.
        if (root.XamlRoot is { } xaml && FocusManager.GetFocusedElement(xaml) is Control { FocusState: FocusState.Keyboard }) focusLaneId = lane.Id;
        Model.SetLaneFolded(lane, collapsed);
    }

    private List<Lane> Columns
    {
        get
        {
            var lanes = Settings.Bool(SettingKey.ShowBacklogColumn) ? Model.Lanes.ToList() : Model.BoardLanes;
            if (DoneMode == DoneDisplay.Hidden) lanes = lanes.Where(lane => lane.Status != TaskStatus.Done).ToList();
            return lanes;
        }
    }

    /// Under the lanes' headers when there is no task to show. The lanes stay: a task may be added to one.
    private void ShowEmpty()
    {
        empty.Children.Clear();
        if (inlineDraft is null && !addingLane && Model.Lanes.All(lane => Model.VisibleTasks(lane).Count == 0))
            empty.Children.Add(States.NoTasks(shell).Id("board-empty"));
    }

    /// a column's menu, Add a column: a field for its name after the last lane.
    public void BeginAddLane()
    {
        addingLane = true;
        shell.Invalidate();
    }

    public void Render()
    {
        var swimlanes = Settings.Choice(SettingKey.Swimlanes, SwimlaneGroup.None);
        // A change from outside (an agent's) is drawn while a card is in the air; with swimlanes it waits for the drop.
        if (drag is not null && (swimlanes != SwimlaneGroup.None || swimlaneCells.Count > 0)) return;
        var projectId = Model.SelectedProject?.Id;
        var focused = root.XamlRoot is { } xaml ? (FocusManager.GetFocusedElement(xaml) as WorkItemCard)?.Tag as string : null;
        rendering = true;
        try
        {
            if (projectId != renderedProjectId)
            {
                renderedProjectId = projectId;
                laneRealizedCounts.Clear();
                cachedLanes.Clear();
                lanePlaces.Clear();
                carried = null;
            }
            foreach (var (id, view) in laneViews)
            {
                if (!view.Collapsed) laneOffsets[id] = view.Scroll.VerticalOffset;
            }
            if (swimlaneVerticalScroll is not null) swimlaneVerticalOffset = swimlaneVerticalScroll.VerticalOffset;
            var horizontal = scroll.HorizontalOffset;
            laneViews.Clear();
            cardViews.Clear();
            laneRings.Clear();
            laneCounts.Clear();
            swimlaneCells.Clear();
            swimlaneHeaderColumns.Clear();
            swimlaneVerticalScroll = null;
            var columns = Columns;
            if (swimlanes == SwimlaneGroup.None)
            {
                scroll.Content = lanesPanel;
                var activeIds = new HashSet<string>(columns.Select(c => c.Id), StringComparer.Ordinal);
                foreach (var stale in cachedLanes.Keys.Where(id => !activeIds.Contains(id)).ToList()) cachedLanes.Remove(stale);
                var wanted = columns.Select(lane => (UIElement)LaneColumn(lane, LaneSize)).ToList();
                if (addingLane) wanted.Add(AddLaneField());
                Sync(lanesPanel.Children, wanted);
                SettleLanes(columns);
            }
            else
            {
                cachedLanes.Clear();
                lanePlaces.Clear();
                inlineDraft = null;
                lanesPanel.Children.Clear();
                scroll.Content = BuildSwimlanesBoard(columns, SwimlaneSize(columns), swimlanes);
            }
            ShowEmpty();
            if (horizontal > 0) scroll.ChangeView(horizontal, null, null, true);
            selectedCardId = Model.SelectedTaskId;
            foreach (var (id, cards) in cardViews)
            {
                foreach (var card in cards) card.Ring.Visibility = id == selectedCardId || id == carried?.TaskId ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            rendering = false;
        }
        if (drag is { } current)
        {
            // The card in the air may have been drawn again: the new one is the one that waits, unseen.
            if (cardViews.TryGetValue(current.Task.Id, out var again))
            {
                current.Card = again[0];
                current.Card.Opacity = 0;
                current.Card.Visibility = current.Landing || current.Placeholder?.Parent is null ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (!current.Landing) CancelDrag();
        }
        if (focused is not null && cardViews.TryGetValue(focused, out var back)) FocusWhenReady(back[0], FocusState.Keyboard);
        if (focusLaneId is { } laneId)
        {
            focusLaneId = null;
            if (cachedLanes.TryGetValue(laneId, out var open)) FocusWhenReady(open.Collapse, FocusState.Keyboard);
            else if (laneViews.TryGetValue(laneId, out var strip) && strip.Column.Child is Button button) FocusWhenReady(button, FocusState.Keyboard);
        }
        if (tickLaneId is { } done)
        {
            tickLaneId = null;
            if (laneRings.TryGetValue(done, out var ring)) Motion.Tick(ring, Theme.Done.Color, Theme.Page.Color);
        }
    }

    private static void FocusWhenReady(UIElement element, FocusState state)
    {
        if (element is not FrameworkElement { IsLoaded: false } waiting)
        {
            element.Focus(state);
            return;
        }
        void Loaded(object sender, RoutedEventArgs e)
        {
            waiting.Loaded -= Loaded;
            waiting.Focus(state);
        }
        waiting.Loaded += Loaded;
    }

    /// Makes a panel's children the wanted ones in that order. What is already in its place stays
    /// there, so it keeps the keyboard and is not loaded again.
    private static void Sync(UIElementCollection children, IReadOnlyList<UIElement> wanted)
    {
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(children[i])) children.RemoveAt(i);
        }
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < children.Count && ReferenceEquals(children[i], wanted[i])) continue;
            var at = children.IndexOf(wanted[i]);
            if (at >= 0) children.RemoveAt(at);
            children.Insert(i, wanted[i]);
        }
    }

    /// A lane folded or opened: its width was set at once (OB-47), the lanes to its right slide
    /// to their new place in 200 ms, and what the lane now shows fades in.
    private void SettleLanes(IReadOnlyList<Lane> columns)
    {
        var x = lanesPanel.Padding.Left;
        var known = lanePlaces.Count > 0;
        var next = new Dictionary<string, (double X, bool Collapsed)>(StringComparer.Ordinal);
        foreach (var lane in columns)
        {
            if (!laneViews.TryGetValue(lane.Id, out var view)) continue;
            if (known && lanePlaces.TryGetValue(lane.Id, out var was))
            {
                if (Math.Abs(was.X - x) > 0.5) Motion.Settle(view.Column, (float)(was.X - x), 0, 200);
                if (was.Collapsed != view.Collapsed && view.Column.Child is { } inside) Motion.Reveal(inside, 0, 0, 200);
            }
            next[lane.Id] = (x, view.Collapsed);
            x += (view.Collapsed ? CollapsedLaneWidth : LaneSize) + LaneSpacing;
        }
        lanePlaces.Clear();
        foreach (var (id, place) in next) lanePlaces[id] = place;
    }

    /// What a lane's frame is drawn from: when it differs the lane is built again, else only its cards are looked at.
    private string LaneFrame(Lane lane) => string.Join('|', lane.Id, lane.Name, lane.Status, string.Join(',', Model.Lanes.Select(other => other.Id)),
        Settings.Choice(SettingKey.Density, CardDensity.Comfortable),
        string.Concat(ProjectView.CardProperties.Select(property => Settings.Bool(property.Key) ? '1' : '0')),
        Ui.IsDark, Ui.AccentColor, Theme.HighContrast, Day.Today);

    /// What one card is drawn from. A card whose signature is the same is the same element after a render.
    private string CardSignature(TaskItem task)
    {
        var text = new System.Text.StringBuilder(128);
        text.Append(task.Title).Append('|').Append(task.Kind).Append(task.Priority).Append(task.Status).Append('|')
            .Append(task.StartDate).Append('|').Append(task.DueDate).Append('|').Append(Model.ModuleOf(task)?.Name).Append('|')
            .Append(task.Agent).Append(task.AgentSession).Append('|').Append(task.CreatedBy).Append('|').Append(task.CompletedBy)
            .Append(Model.RenamingTaskId == task.Id).Append(Model.IsBlocked(task.Id)).Append('|');
        foreach (var label in Model.LabelsOf(task)) text.Append(label.Name).Append(label.Color).Append(',');
        return text.ToString();
    }

    private void Register(WorkItemCard card, string taskId)
    {
        if (!cardViews.TryGetValue(taskId, out var list))
        {
            list = new List<WorkItemCard>(1);
            cardViews[taskId] = list;
        }
        list.Add(card);
    }

    private FrameworkElement LaneColumn(Lane lane, double width)
    {
        if (IsLaneCollapsed(lane))
        {
            cachedLanes.Remove(lane.Id);
            return CollapsedLaneColumn(lane);
        }
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var tasks = Model.VisibleTasks(lane, cutoff);
        var hidden = lane.Status == TaskStatus.Done ? Model.TasksIn(lane).Count(Model.MatchesFilters) - tasks.Count : 0;
        var frame = LaneFrame(lane);
        if (!cachedLanes.TryGetValue(lane.Id, out var view) || view.Frame != frame)
        {
            view = BuildLane(lane, frame, width);
            cachedLanes[lane.Id] = view;
        }
        FillLane(view, lane, tasks, hidden);
        laneViews[lane.Id] = (lane, view.Items, view.Scroll, view.Column, false);
        return view.Column;
    }

    /// The lane without its cards: the header, the scrolling list, and the column that takes a drop.
    private LaneView BuildLane(Lane lane, string frame, double width)
    {
        var compact = Settings.Choice(SettingKey.Density, CardDensity.Comfortable) == CardDensity.Compact;
        // Tab stops on the lane's cards once; the arrow keys move between them.
        var items = new StackPanel { Spacing = compact ? 6 : 8, Padding = new Thickness(4, 4, 4, 16), MinHeight = 72, TabFocusNavigation = KeyboardNavigationMode.Once };
        var laneScroll = new ScrollViewer
        {
            Content = items,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        var header = LaneHeader(lane, 0, out var count, out var collapse);
        var column = new Border
        {
            Width = width,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Transparent,
            Child = Ui.Rows("auto,*", header, laneScroll),
            VerticalAlignment = VerticalAlignment.Stretch,
        }.Id($"lane-{lane.Name}", lane.Name);
        var view = new LaneView { Frame = frame, Column = column, Items = items, Scroll = laneScroll, Count = count, Collapse = collapse };
        laneScroll.ViewChanged += (_, _) =>
        {
            // Near the end of the cards that are there: the next ones are made.
            if (view.Shown >= view.Total || laneScroll.ScrollableHeight <= 0 || laneScroll.VerticalOffset < laneScroll.ScrollableHeight - 280) return;
            laneRealizedCounts[lane.Id] = view.Shown + CardWindowBatch;
            shell.Invalidate();
        };
        if (laneOffsets.TryGetValue(lane.Id, out var offset) && offset > 0) laneScroll.Loaded += (_, _) => laneScroll.ChangeView(null, offset, null, true);
        return view;
    }

    /// The lane's cards as they are now: a card that didn't change stays the element it was.
    private void FillLane(LaneView view, Lane lane, List<TaskItem> tasks, int hidden)
    {
        var adding = Model.AddingTaskInLaneId == lane.Id;
        var limit = laneRealizedCounts.TryGetValue(lane.Id, out var savedLimit) ? Math.Max(InitialCardWindow, savedLimit) : InitialCardWindow;
        if ((Model.RenamingTaskId ?? Model.SelectedTaskId) is { } focusId)
        {
            var focusIndex = tasks.FindIndex(t => t.Id == focusId);
            if (focusIndex >= limit) limit = focusIndex + 4;
        }
        var shown = Math.Min(tasks.Count, limit);
        laneRealizedCounts[lane.Id] = shown;
        view.Shown = shown;
        view.Total = tasks.Count;
        laneCounts[lane.Id] = (view.Count, tasks.Count);
        ShowCount(lane.Id);
        if (view.Column.Child is Grid { Children.Count: > 0 } layout && layout.Children[0] is Grid header && header.Tag is FrameworkElement ring) laneRings[lane.Id] = ring;

        var wanted = new List<UIElement>(shown + 3);
        // The plus opens a field at the top of the lane; it stays while tasks are added one after another.
        if (adding) wanted.Add(view.Field ??= NewTaskField(lane));
        else if (view.Field is { } closed)
        {
            if (inlineDraft?.Box == closed) inlineDraft = null;
            view.Field = null;
        }

        var kept = new HashSet<string>(StringComparer.Ordinal);
        var slot = 0;
        for (var i = 0; i < shown; i++)
        {
            var task = tasks[i];
            // The gap of a card in the air stays where it is while the lane is drawn again.
            if (drag is { Landing: false, Placeholder: { } gap } && ReferenceEquals(gap.Parent, view.Items) && task.Id != drag.Task.Id && slot++ == drag.Slot) wanted.Add(gap);
            var signature = CardSignature(task);
            if (!view.Cards.TryGetValue(task.Id, out var known) || known.Signature != signature)
            {
                known = (signature, Card(task, isGhost: false, null));
                view.Cards[task.Id] = known;
            }
            else Register(known.Card, task.Id);
            kept.Add(task.Id);
            wanted.Add(known.Card);
        }
        if (drag is { Landing: false, Placeholder: { } last } && ReferenceEquals(last.Parent, view.Items) && !wanted.Contains(last)) wanted.Add(last);
        foreach (var gone in view.Cards.Keys.Where(id => !kept.Contains(id)).ToList()) view.Cards.Remove(gone);

        if (shown < tasks.Count)
        {
            if (view.More is null)
            {
                view.More = Ui.Button("", () =>
                {
                    laneRealizedCounts[lane.Id] = view.Shown + CardWindowBatch;
                    shell.Invalidate();
                }, kind: ButtonKind.Quiet);
                view.More.HorizontalAlignment = HorizontalAlignment.Left;
            }
            view.More.Content = Ui.Small($"Show more ({tasks.Count - shown} remaining)", Ui.TextSecondary);
            wanted.Add(view.More);
        }
        var note = tasks.Count == 0 && !adding && Model.HasActiveFilters ? "No matching tasks"
            : hidden > 0 ? $"{hidden} older hidden · last {(Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month) == DoneWindow.Week ? 7 : 30)} days shown"
            : null;
        if (note is not null)
        {
            view.Note ??= Ui.Small("").Margin(8, 4, 8, 0);
            view.Note.Text = note;
            wanted.Add(view.Note);
        }
        Sync(view.Items.Children, wanted);
    }

    private FrameworkElement CollapsedLaneColumn(Lane lane)
    {
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var count = Model.VisibleTasks(lane, cutoff).Count;
        var ring = Parts.LaneIcon(Model, lane);
        laneRings[lane.Id] = ring;
        // The lane's name, turned to read down the strip.
        var label = new TextBlock
        {
            Text = lane.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Width = 180,
            Height = 20,
            TextTrimming = TextTrimming.CharacterEllipsis,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = new RotateTransform { Angle = 90 },
        };
        label.ClearValue(TextBlock.ForegroundProperty);
        Canvas.SetLeft(label, 30);
        var labelHost = new Canvas { Width = 40, Height = 184, HorizontalAlignment = HorizontalAlignment.Center };
        labelHost.Children.Add(label);
        var body = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(ring.Center());
        var number = Ui.Small("").Center();
        laneCounts[lane.Id] = (number, count);
        ShowCount(lane.Id);
        body.Children.Add(number);
        body.Children.Add(labelHost);

        // A button: a click anywhere on it, Enter, or Space opens the lane again.
        var says = $"Expand {lane.Name}";
        var strip = new Button
        {
            Content = body,
            Padding = new Thickness(0, 8, 0, 0),
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Ui.TextSecondary,
            CornerRadius = new CornerRadius(8),
        }.Id($"lane-collapsed-{lane.Name}", $"{says}, {count} tasks").Tip(says);
        strip.Click += (_, _) =>
        {
            if (drag is null) SetLaneCollapsed(lane, false);
        };
        strip.ContextFlyout = LaneMenu(lane);
        var column = new Border
        {
            Width = CollapsedLaneWidth,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Sunk,
            Child = strip,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 12),
        };
        laneViews[lane.Id] = (lane, new StackPanel(), new ScrollViewer(), column, true);
        return column;
    }

    private double swimlaneWidth;

    /// With swimlanes the columns share the page, 200 to 268 px wide, so all of them are in sight; the bands run over them.
    private double SwimlaneSize(IReadOnlyList<Lane> columns)
    {
        var folded = columns.Count(IsLaneCollapsed);
        var open = Math.Max(1, columns.Count - folded);
        return Math.Clamp(Math.Floor((scroll.ActualWidth - 32 - folded * CollapsedLaneWidth - (columns.Count - 1) * LaneSpacing) / open), 200, LaneSize);
    }

    private FrameworkElement BuildSwimlanesBoard(IReadOnlyList<Lane> columns, double width, SwimlaneGroup mode)
    {
        swimlaneWidth = width;
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var tasksByLane = columns.ToDictionary(l => l.Id, l => Model.VisibleTasks(l, cutoff));
        var allVisible = tasksByLane.Values.SelectMany(list => list).ToList();
        var density = Settings.Choice(SettingKey.Density, CardDensity.Comfortable);
        var spacing = density.Spacing();

        var headerRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = LaneSpacing };
        foreach (var lane in columns)
        {
            var collapsed = IsLaneCollapsed(lane);
            FrameworkElement headerCard;
            if (collapsed)
            {
                var count = tasksByLane[lane.Id].Count;
                var collapsedHeader = Ui.Subtle(Parts.LaneIcon(Model, lane), () => { if (drag is null) SetLaneCollapsed(lane, false); })
                    .Tip($"Expand {lane.Name} ({count})")
                    .Id($"lane-collapsed-{lane.Name}", $"{lane.Name} (collapsed, {count})");
                collapsedHeader.Width = CollapsedLaneWidth;
                collapsedHeader.Height = 32;
                collapsedHeader.Padding = new Thickness(0);
                collapsedHeader.HorizontalContentAlignment = HorizontalAlignment.Center;
                collapsedHeader.ContextFlyout = LaneMenu(lane);
                headerCard = collapsedHeader;
            }
            else
            {
                var expandedHeader = new Border
                {
                    Width = width,
                    Child = LaneHeader(lane, tasksByLane[lane.Id].Count),
                }.Id($"lane-{lane.Name}", lane.Name);
                expandedHeader.ContextFlyout = LaneMenu(lane);
                headerCard = expandedHeader;
            }
            swimlaneHeaderColumns.Add((lane, headerCard));
            headerRow.Children.Add(headerCard);
        }
        if (addingLane) headerRow.Children.Add(AddLaneField());

        var rows = SwimlaneRows(mode);
        var rowsHost = new StackPanel { Spacing = 12, Padding = new Thickness(0, 4, 0, 16) };
        foreach (var row in rows)
        {
            var rowTasks = allVisible.Where(task => MatchesSwimlane(task, row)).ToList();
            var isCollapsed = collapsedSwimlanes.Contains(row.Key);
            var section = new StackPanel { Spacing = 8 };
            section.Children.Add(SwimlaneRowHeader(row, rowTasks.Count, isCollapsed));
            if (!isCollapsed)
            {
                var cellsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = LaneSpacing };
                foreach (var lane in columns)
                {
                    var laneCollapsed = IsLaneCollapsed(lane);
                    var cellTasks = tasksByLane[lane.Id].Where(task => MatchesSwimlane(task, row)).ToList();
                    var items = new StackPanel { Spacing = spacing };
                    Border cell;
                    if (laneCollapsed)
                    {
                        cell = new Border
                        {
                            Width = CollapsedLaneWidth,
                            MinHeight = 64,
                            CornerRadius = new CornerRadius(8),
                            Background = Ui.Sunk,
                            Child = cellTasks.Count == 0 ? null : Ui.Small(cellTasks.Count.ToString(CultureInfo.InvariantCulture), Ui.TextTertiary).Center(),
                        }.Tip($"Expand {lane.Name} ({cellTasks.Count} in {row.Title})");
                        cell.Hand();
                        cell.Tapped += (_, e) =>
                        {
                            if (drag is not null) return;
                            SetLaneCollapsed(lane, false);
                            e.Handled = true;
                        };
                    }
                    else
                    {
                        foreach (var task in cellTasks) items.Children.Add(Card(task, false, row));
                        cell = new Border
                        {
                            Width = width,
                            MinHeight = 44,
                            CornerRadius = new CornerRadius(8),
                            Background = Ui.Transparent,
                            Child = items,
                        };
                    }
                    swimlaneCells.Add((lane, row, items, cell, laneCollapsed));
                    cellsRow.Children.Add(cell);
                }
                section.Children.Add(cellsRow);
            }
            rowsHost.Children.Add(section);
        }

        swimlaneVerticalScroll = new ScrollViewer
        {
            Content = rowsHost,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        if (swimlaneVerticalOffset > 0)
        {
            var savedOffset = swimlaneVerticalOffset;
            swimlaneVerticalScroll.Loaded += (_, _) => swimlaneVerticalScroll.ChangeView(null, savedOffset, null, true);
        }

        var boardGrid = Ui.Rows("auto,*", headerRow, swimlaneVerticalScroll);
        boardGrid.Padding = new Thickness(16, 16, 16, 0);
        return boardGrid;
    }

    private List<SwimlaneRow> SwimlaneRows(SwimlaneGroup mode)
    {
        var rows = new List<SwimlaneRow>();
        if (mode == SwimlaneGroup.Priority)
        {
            foreach (var p in new[] { Priority.Urgent, Priority.High, Priority.Medium, Priority.Low, Priority.None })
                rows.Add(new SwimlaneRow($"priority:{p}", p.Title(), mode, null, p, null));
            return rows;
        }
        if (mode == SwimlaneGroup.Label)
        {
            foreach (var label in Model.Labels)
                rows.Add(new SwimlaneRow($"label:{label.Id}", label.Name, mode, label.Id, null, label.Color));
            rows.Add(new SwimlaneRow("label:none", "No label", mode, null, null, null));
            return rows;
        }
        foreach (var module in Model.Modules)
            rows.Add(new SwimlaneRow($"module:{module.Id}", module.Name, mode, module.Id, null, null));
        rows.Add(new SwimlaneRow("module:none", "No module", mode, null, null, null));
        return rows;
    }

    private static bool MatchesSwimlane(TaskItem task, SwimlaneRow row) => row.Mode switch
    {
        SwimlaneGroup.Priority => task.Priority == row.PriorityValue,
        SwimlaneGroup.Label => row.ValueId is null ? task.LabelIds.Count == 0 : task.LabelIds.Contains(row.ValueId),
        _ => task.ModuleId == row.ValueId,
    };

    private FrameworkElement SwimlaneRowHeader(SwimlaneRow row, int count, bool collapsed)
    {
        var chevron = Ui.Icon(collapsed ? LineIcon.ChevronRight : LineIcon.ChevronDown, 12, Ui.TextSecondary);
        var leading = new List<FrameworkElement> { chevron };
        if (row.PriorityValue is { } p) leading.Add(Parts.PriorityIcon(p, 12));
        else if (row.DotHex is { } hex) leading.Add(Ui.Dot(Theme.Label(hex), 8));
        leading.Add(Ui.Text(row.Title, 13, FontWeights.SemiBold, Ui.TextPrimary));
        leading.Add(Ui.Small(count.ToString(CultureInfo.InvariantCulture), Ui.TextTertiary));
        var button = new Button
        {
            Content = Ui.Row(8, leading.ToArray()),
            Height = 32,
            Background = Ui.Sunk,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 0, 8, 0),
        }.Id($"swimlane-row-{row.Key}", row.Title);
        button.Click += (_, _) =>
        {
            if (!collapsedSwimlanes.Add(row.Key)) collapsedSwimlanes.Remove(row.Key);
            Render();
        };
        return button;
    }

    private Grid LaneHeader(Lane lane, int count) => LaneHeader(lane, count, out _, out _);

    /// 32 px: the status ring, the name, the count, and at the right Collapse and New task. The
    /// lane's menu is on its button and a right-click away; a double click on the name renames it.
    private Grid LaneHeader(Lane lane, int count, out TextBlock countText, out Button collapse)
    {
        var ring = Parts.LaneIcon(Model, lane);
        var name = Ui.Text(lane.Name, 13, FontWeights.SemiBold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.IsDoubleTapEnabled = true;
        name.DoubleTapped += (_, _) => Model.LaneBeingRenamed = lane;
        countText = Ui.Small("");
        laneCounts[lane.Id] = (countText, count);
        ShowCount(lane.Id);
        var more = Ui.IconButton(LineIcon.More, "Lane options", () => { }).Id($"lane-menu-{lane.Name}", $"{lane.Name} options");
        more.Flyout = LaneMenu(lane);
        collapse = Ui.IconButton(LineIcon.Collapse, $"Collapse {lane.Name}", () => SetLaneCollapsed(lane, true), lane.Status == TaskStatus.Done && Model.Lanes.Count(item => item.Status == TaskStatus.Done) == 1 ? "Ctrl Shift D" : null)
            .Id($"lane-collapse-{lane.Name}", $"Collapse {lane.Name}");
        var add = Ui.IconButton(LineIcon.Plus, "New task", () => ActivateLaneAdd(lane)).Id($"lane-add-{lane.Name}", $"New task in {lane.Name}").Tip(NewTaskTooltip);
        add.AllowFocusOnInteraction = false;
        laneAdds[lane.Id] = add;
        var header = Ui.Columns("auto,auto,*,auto,auto,auto", ring.Margin(0, 0, 8, 0), name.Margin(0, 0, 8, 0), countText, more, collapse, add);
        header.Height = 32;
        header.Padding = new Thickness(6, 0, 4, 0);
        header.Background = Ui.Transparent;
        header.Tag = ring;
        header.ContextFlyout = LaneMenu(lane);
        return header;
    }

    private void ShowCount(string laneId)
    {
        if (!laneCounts.TryGetValue(laneId, out var shown)) return;
        var count = shown.Count;
        // Once it is let go the task is saved, and a lane that is drawn again counts it itself.
        if (drag is { Lifted: true, Landing: false, TargetLane: { } to } current && to != current.Task.LaneId)
            count += laneId == to ? 1 : laneId == current.Task.LaneId ? -1 : 0;
        shown.Text.Text = Math.Max(0, count).ToString(CultureInfo.InvariantCulture);
    }

    private void ShowCounts()
    {
        foreach (var laneId in laneCounts.Keys) ShowCount(laneId);
    }

    public void UpdateSelection(string? taskId)
    {
        if (selectedCardId == taskId) return;
        if (selectedCardId is { } prev && prev != carried?.TaskId && cardViews.TryGetValue(prev, out var prevCards))
        {
            foreach (var prevCard in prevCards) prevCard.Ring.Visibility = Visibility.Collapsed;
        }
        selectedCardId = taskId;
        if (taskId is { } next && cardViews.TryGetValue(next, out var nextCards))
        {
            foreach (var nextCard in nextCards) nextCard.Ring.Visibility = Visibility.Visible;
        }
        else if (taskId is not null)
        {
            shell.Invalidate();
        }
    }

    private MenuFlyout LaneMenu(Lane lane) => Ui.LazyMenu(() => BuildLaneMenu(lane));

    /// The Backlog stays first and always counts as Backlog, so its menu has no line that would change that.
    private MenuFlyout BuildLaneMenu(Lane lane)
    {
        var fixedLane = lane.Status == TaskStatus.Backlog;
        return Ui.Menu(
            Ui.Item("New task with details", () => ActivateLaneAdd(lane, openDetails: true), LineIcon.Plus, "lane-new-task-details"),
            Ui.Item("Rename", () => Model.LaneBeingRenamed = lane, LineIcon.Edit, "lane-rename"),
            fixedLane ? null : Ui.Submenu("Counts as", LineIcon.WorkItems, Names.BoardKinds.Select(status =>
                (MenuFlyoutItemBase)Ui.Radio(status.Title(), $"counts-{lane.Id}", lane.Status == status, () => Model.SetLaneStatus(status, lane), Parts.MenuIcon(status))).ToArray()),
            Ui.Separator(),
            Model.CanMoveLane(lane, -1) ? Ui.Item("Move left", () => Model.MoveLane(lane, -1), LineIcon.ChevronLeft, "lane-move-left") : null,
            Model.CanMoveLane(lane, 1) ? Ui.Item("Move right", () => Model.MoveLane(lane, 1), LineIcon.ChevronRight, "lane-move-right") : null,
            Ui.Item("Add a column", BeginAddLane, LineIcon.Columns, "lane-add-column"),
            fixedLane ? null : Ui.Separator(),
            fixedLane ? null : Ui.Item("Delete column", () => Model.LanePendingDeletion = lane, LineIcon.Trash, "lane-delete"));
    }

    /// The name of a new lane, typed after the last lane (a column's menu, Add a column).
    private FrameworkElement AddLaneField()
    {
        var box = new TextBox { PlaceholderText = "Column name", Width = LaneSize }.Id("add-lane-name", "Column name");
        var done = false;
        void Finish(bool save)
        {
            if (done) return;
            done = true;
            addingLane = false;
            if (save && box.Text.Trim().Length > 0) Model.CreateLane(box.Text.Trim());
            shell.Invalidate();
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { Finish(true); e.Handled = true; }
            if (e.Key == VirtualKey.Escape) { Finish(false); e.Handled = true; }
        };
        box.LostFocus += (_, _) =>
        {
            if (!rendering) Finish(true);
        };
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.StartBringIntoView();
        };
        return box.Align(vertical: VerticalAlignment.Top);
    }

    private void FlushInlineDraft()
    {
        if (inlineDraft is not { } draft) return;
        inlineDraft = null;
        var title = draft.Box.Text.Trim();
        draft.Box.Text = "";
        if (title.Length > 0) Model.AddTask(title, draft.Lane);
    }

    private void ActivateLaneAdd(Lane lane, bool? openDetails = null)
    {
        var wantsDetails = openDetails ?? MainWindow.ShiftIsDown();
        if (!wantsDetails && inlineDraft is { } current && current.Lane.Id == lane.Id)
        {
            current.Box.Focus(FocusState.Programmatic);
            return;
        }
        FlushInlineDraft();
        Model.BeginTaskFromLane(lane, wantsDetails);
    }

    /// The field at the top of a lane. Return saves and leaves it open for the next task, Escape
    /// closes it, and so does leaving it (what was typed is saved first).
    private TextBox NewTaskField(Lane lane)
    {
        var box = new TextBox
        {
            PlaceholderText = "Task title",
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
        }.Id($"new-task-field-{lane.Name}", $"New task in {lane.Name}");
        inlineDraft = (lane, box);
        void Close()
        {
            if (inlineDraft?.Box == box) inlineDraft = null;
            if (Model.AddingTaskInLaneId == lane.Id) Model.AddingTaskInLaneId = null;
        }
        void CloseByKey()
        {
            Close();
            // Once the lane is drawn without the field.
            box.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (inlineDraft is null && Model.OpenPresentation is null && laneAdds.TryGetValue(lane.Id, out var add)) add.Focus(FocusState.Keyboard);
            });
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                var title = box.Text.Trim();
                box.Text = "";
                if (title.Length == 0) CloseByKey();
                else Model.AddTask(title, lane);
            }
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                box.Text = "";
                CloseByKey();
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (rendering || box.XamlRoot is null || inlineDraft?.Box != box) return;
            var title = box.Text.Trim();
            box.Text = "";
            inlineDraft = null;
            if (title.Length > 0) Model.AddTask(title, lane);
            Close();
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return box;
    }


    public FrameworkElement Card(TaskItem task, bool isGhost = false) => Card(task, isGhost, null);

    /// <summary>
    /// A card says four things at most: its id with a bug mark and the priority, its title, one
    /// line of label, module, and due date, and who is working on it. The rest is in View, off.
    /// </summary>
    private WorkItemCard Card(TaskItem task, bool isGhost, SwimlaneRow? swimlane)
    {
        // The card outlives edits that don't change what it shows, so what it does reads the task as it is then.
        TaskItem Now() => Model.Tasks.FirstOrDefault(item => item.Id == task.Id) ?? task;
        var compact = Settings.Choice(SettingKey.Density, CardDensity.Comfortable) == CardDensity.Compact;
        var isDone = task.Status == TaskStatus.Done;
        var column = new StackPanel { Spacing = compact ? 4 : 6 };

        var left = Ui.Row(6);
        if (Settings.Bool(SettingKey.ShowKind) && task.Kind != TaskKind.Bug) left.Children.Add(Parts.KindIcon(task.Kind, 12));
        if (Settings.Bool(SettingKey.ShowTaskId)) left.Children.Add(Ui.Small(Model.Identifier(task)));
        if (Settings.Bool(SettingKey.ShowCreatedBy) && AgentMarks.OnCard(Model, task) is { } maker) left.Children.Add(maker);
        var right = Ui.Row(6);
        if (!isDone && Model.IsBlocked(task.Id)) right.Children.Add(Ui.Small("Blocked", Ui.Late));
        if (task.Kind == TaskKind.Bug)
        {
            var bug = Ui.Icon(LineIcon.Bug, 14, Ui.Late);
            AutomationProperties.SetName(bug, "Bug");
            ToolTipService.SetToolTip(bug, "Bug");
            right.Children.Add(bug);
        }
        if (Settings.Bool(SettingKey.ShowPriority) && task.Priority != Priority.None) right.Children.Add(Parts.PriorityIcon(task.Priority, 14, isDone));
        if (left.Children.Count + right.Children.Count > 0)
        {
            var top = Ui.Columns("*,auto", left, right);
            top.Height = 16;
            column.Children.Add(top);
        }

        if (!isGhost && Model.RenamingTaskId == task.Id)
        {
            column.Children.Add(TitleField(task));
        }
        else
        {
            var title = new TextBlock
            {
                Text = task.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                LineHeight = 19,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Foreground = isDone ? Ui.TextSecondary : Ui.TextPrimary,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 3,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }.Tip(task.Title);
            if (!isGhost)
            {
                title.Tapped += (_, e) =>
                {
                    if (drag is not null) return;
                    Model.ClickTitle(Now());
                    e.Handled = true;
                };
            }
            column.Children.Add(title);
        }

        // The first label as a dot and a word, the module, and at the right the date.
        var facts = Ui.Row(10);
        var labels = Model.LabelsOf(task);
        if (Settings.Bool(SettingKey.ShowLabels) && labels.Count > 0)
        {
            var word = labels.Count > 1 ? $"{labels[0].Name} +{labels.Count - 1}" : labels[0].Name;
            var label = Ui.Row(5, Ui.Dot(Theme.Label(labels[0].Color), 7), Ui.Small(word, Ui.TextSecondary));
            ToolTipService.SetToolTip(label, string.Join(", ", labels.Select(item => item.Name)));
            facts.Children.Add(label);
        }
        if (Settings.Bool(SettingKey.ShowModule) && Model.ModuleOf(task) is { } module) facts.Children.Add(Ui.Small(module.Name, Ui.TextSecondary));
        TextBlock? date = null;
        if (Settings.Bool(SettingKey.ShowDueDate) && (task.DueDate is not null || (Settings.Bool(SettingKey.ShowStartDate) && task.StartDate is not null)))
        {
            var today = task.DueDate == Day.Today;
            var late = !isDone && task.DueDate is { } due && Day.IsOverdue(due);
            var text = Settings.Bool(SettingKey.ShowStartDate) && task.StartDate is not null ? Day.Range(task.StartDate, task.DueDate) : Day.Label(task.DueDate!);
            date = Ui.Small(text, late ? Ui.Late : today && !isDone ? Ui.Today : Ui.TextTertiary);
            if (!isDone && (late || today)) date.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetName(date, late ? $"Late, due {text}" : $"Due {text}");
        }
        if (facts.Children.Count > 0 || date is not null)
        {
            var line = Ui.Columns("*,auto", facts, date);
            line.Height = 16;
            column.Children.Add(line);
        }

        // Only when an agent holds the task: a line across the card, and who.
        if (Settings.Bool(SettingKey.ShowAgents) && task.AgentSession.Holds())
        {
            var blocked = task.AgentSession == AgentSession.Blocked;
            var ink = blocked ? Ui.Today : Ui.Accent;
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = ink, VerticalAlignment = VerticalAlignment.Center };
            if (!blocked && !isGhost) dot.Loaded += (_, _) => Motion.Live(dot);
            var agent = string.IsNullOrEmpty(task.Agent) ? "An agent" : task.Agent;
            column.Children.Add(new Border
            {
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(-12, 2, -12, 0),
                Padding = new Thickness(12, 8, 12, 0),
                Child = string.IsNullOrEmpty(task.Agent) ? Ui.Row(7, dot, Ui.Small("An agent is working", ink))
                    : Ui.Row(7, dot, AgentMarks.Mark(Model, task.Agent, 13), Ui.Small(blocked ? $"{agent} needs you" : $"{agent} is working", ink)),
            });
        }

        var face = new Border
        {
            Child = column,
            Padding = compact ? new Thickness(10, 7, 10, 7) : new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(8),
            Background = Ui.Raised,
            BorderBrush = isGhost ? Ui.StrongLine : Ui.Line,
            BorderThickness = new Thickness(1),
        };
        // Selection is drawn over the card, so nothing in it moves by the thicker edge.
        var ring = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderBrush = Ui.Accent,
            BorderThickness = new Thickness(2),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        var card = new WorkItemCard { Face = face, Ring = ring, Tag = task.Id };
        card.Children.Add(face);
        card.Children.Add(ring);
        if (isGhost)
        {
            card.Shadow = new ThemeShadow();
            card.Translation = new System.Numerics.Vector3(0, 0, 24);
            return card;
        }
        card.Id($"card-{Model.Identifier(task)}", task.Title);
        card.IsTabStop = true;
        card.UseSystemFocusVisuals = true;
        card.Activate = () =>
        {
            if (drag is not null) return;
            Model.SelectedTaskId = task.Id;
        };
        card.PointerEntered += (_, _) =>
        {
            if (drag is not null) return;
            face.BorderBrush = Ui.StrongLine;
            card.Grab();
        };
        card.PointerExited += (_, _) => face.BorderBrush = Ui.Line;
        card.Tapped += (_, _) => card.Activate?.Invoke();
        card.DoubleTapped += (_, _) => Model.OpenTaskPage(Now());
        card.ContextFlyout = Parts.TaskMenu(shell, Now);
        card.PointerPressed += (_, e) => Press(card, Now(), swimlane, e);
        card.KeyDown += (_, e) => CardKey(card, Now(), e);
        Register(card, task.Id);
        return card;
    }

    /// <summary>
    /// The keyboard on a card. Arrows go to the next card or lane, Return opens the panel, Ctrl+O the
    /// full page, Ctrl+[ and Ctrl+] move the card a lane, Ctrl+Return finishes it. Space picks the
    /// card up: then the arrows move it, Space drops it, Escape puts it back, and each step is said.
    /// </summary>
    private void CardKey(WorkItemCard card, TaskItem task, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox || drag is not null) return;
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var step = e.Key switch { VirtualKey.Up => (0, -1), VirtualKey.Down => (0, 1), VirtualKey.Left => (-1, 0), VirtualKey.Right => (1, 0), _ => (0, 0) };
        var id = Model.Identifier(task);
        if (carried is { } held && held.TaskId == task.Id)
        {
            if (step != (0, 0)) Carry(task, step.Item1, step.Item2);
            else if (e.Key == VirtualKey.Space || e.Key == VirtualKey.Enter)
            {
                carried = null;
                card.Ring.Visibility = selectedCardId == task.Id ? Visibility.Visible : Visibility.Collapsed;
                Announce($"{id} dropped in {LaneName(task.LaneId)}, {PlaceOf(task)}.");
                if (held.LaneId != task.LaneId && Model.Lanes.FirstOrDefault(lane => lane.Id == held.LaneId) is { } before)
                    Model.Happened("task-moved", $"{id} moved to {LaneName(task.LaneId)}", () => Model.MoveTask(task.Id, before, held.Index));
            }
            else if (e.Key == VirtualKey.Escape)
            {
                carried = null;
                if (Model.Lanes.FirstOrDefault(lane => lane.Id == held.LaneId) is { } home) Model.MoveTask(task.Id, home, held.Index);
                Announce($"{id} put back in {LaneName(held.LaneId)}.");
                shell.Invalidate();
            }
            else return;
            e.Handled = true;
            return;
        }
        if (step != (0, 0) && !ctrl) FocusNeighbor(card, task, step.Item1, step.Item2);
        else if (e.Key == VirtualKey.Enter && ctrl) Finish(task);
        else if (e.Key == VirtualKey.Enter) card.Activate?.Invoke();
        else if (e.Key == VirtualKey.O && ctrl) Model.OpenTaskPage(task);
        else if (e.Key == (VirtualKey)219 && ctrl) Model.MoveTaskByLanes(task, -1);
        else if (e.Key == (VirtualKey)221 && ctrl) Model.MoveTaskByLanes(task, 1);
        else if (e.Key == VirtualKey.Space && swimlaneCells.Count == 0)
        {
            carried = (task.Id, task.LaneId, Model.TasksIn(Model.Lanes.First(lane => lane.Id == task.LaneId)).ToList().FindIndex(item => item.Id == task.Id));
            card.Ring.Visibility = Visibility.Visible;
            Announce($"{id} picked up in {LaneName(task.LaneId)}, {PlaceOf(task)}. Arrows move it, Space drops it, Escape puts it back.");
        }
        else return;
        e.Handled = true;
    }

    private string LaneName(string laneId) => Model.Lanes.FirstOrDefault(lane => lane.Id == laneId)?.Name ?? "";

    private string PlaceOf(TaskItem task)
    {
        if (Model.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId) is not { } lane) return "";
        var all = Model.TasksIn(lane).ToList();
        return $"place {all.FindIndex(item => item.Id == task.Id) + 1} of {all.Count}";
    }

    /// What a screen reader says for a step that shows only as movement.
    private void Announce(string text) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(root)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "board-move");

    /// The picked-up card goes a place up or down, or to the lane beside it at the same height.
    private void Carry(TaskItem task, int lanes, int places)
    {
        var columns = Columns;
        var at = columns.FindIndex(lane => lane.Id == task.LaneId);
        if (at < 0 || at + lanes < 0 || at + lanes >= columns.Count) return;
        var target = columns[at + lanes];
        var index = Model.TasksIn(columns[at]).ToList().FindIndex(item => item.Id == task.Id);
        var others = Model.TasksIn(target).Count(item => item.Id != task.Id);
        var next = Math.Clamp(index + places, 0, others);
        if (lanes == 0 && next == index) return;
        Model.MoveTask(task.Id, target, next);
        Announce($"{target.Name}, place {next + 1} of {others + 1}.");
        shell.Invalidate();
    }

    private void FocusNeighbor(WorkItemCard card, TaskItem task, int lanes, int places)
    {
        if (card.Parent is not StackPanel items) return;
        var cards = items.Children.OfType<WorkItemCard>().ToList();
        var index = cards.IndexOf(card);
        if (lanes == 0)
        {
            if (index + places >= 0 && index + places < cards.Count) cards[index + places].Focus(FocusState.Keyboard);
            return;
        }
        // The next open lane that way with a card in it, at the same height or its last card.
        var columns = Columns;
        for (var at = columns.FindIndex(lane => lane.Id == task.LaneId) + lanes; at >= 0 && at < columns.Count; at += lanes)
        {
            if (!laneViews.TryGetValue(columns[at].Id, out var view) || view.Collapsed) continue;
            var there = view.Items.Children.OfType<WorkItemCard>().ToList();
            if (there.Count == 0) continue;
            there[Math.Min(index, there.Count - 1)].Focus(FocusState.Keyboard);
            return;
        }
    }

    /// Ctrl+Return on a card: it goes to the top of the first Done lane, with Undo.
    private void Finish(TaskItem task)
    {
        if (task.Status == TaskStatus.Done || Model.Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Done) is not { } done) return;
        MoveWithUndo(task, done, 0);
    }

    /// Moves a card and offers Undo; into a Done lane the lane's ring plays its tick.
    /// `tick` false where the caller has shown the tick itself (a row of the List).
    internal void MoveWithUndo(TaskItem task, Lane lane, int index, bool tick = true)
    {
        if (tick && lane.Status == TaskStatus.Done && task.Status != TaskStatus.Done) tickLaneId = lane.Id;
        Model.MoveWithUndo(task, lane, index);
    }

    private sealed class WorkItemCard : Grid
    {
        public Action? Activate { get; set; }
        /// The card's surface: its fill and its 1 px edge.
        public required Border Face;
        /// The selection, drawn over the card.
        public required Border Ring;

        protected override AutomationPeer OnCreateAutomationPeer() =>
            Activate is null ? base.OnCreateAutomationPeer() : new CardPeer(this);

        private sealed class CardPeer(WorkItemCard card) : FrameworkElementAutomationPeer(card), IInvokeProvider
        {
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Button;

            protected override object GetPatternCore(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.Invoke ? this : base.GetPatternCore(patternInterface);

            public void Invoke() => card.DispatcherQueue.TryEnqueue(() => card.Activate?.Invoke());
        }
    }

    private FrameworkElement TitleField(TaskItem task)
    {
        var box = new TextBox { Text = task.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium }.Id("card-rename");
        var done = false;
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                done = true;
                e.Handled = true;
                Model.RenameTask(task, box.Text);
            }
            if (e.Key == VirtualKey.Escape)
            {
                done = true;
                e.Handled = true;
                Model.RenamingTaskId = null;
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (done || rendering) return;
            done = true;
            Model.RenameTask(task, box.Text);
        };
        box.Loaded += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        return box;
    }


    private sealed class Drag
    {
        public required TaskItem Task;
        public required WorkItemCard Card;
        public required Point Start;
        public required Point Grab;
        public required Pointer Pointer;
        public required UIElement CaptureOwner;
        public FrameworkElement? Ghost;
        /// The room in a lane for the card; what is seen of it is `Slot`, over the board, which glides.
        public Border? Placeholder;
        public required Border Outline;
        public Point? OutlineAt;
        public Point Last;
        public long LastAt;
        public double Speed;
        public DispatcherTimer? Level;
        public Border? HighlightedTarget;
        public Brush? HighlightRest;
        public string? TargetLane;
        public SwimlaneRow? SourceSwimlane;
        public SwimlaneRow? TargetSwimlane;
        public int Slot;
        public bool Lifted;
        public bool Landing;
    }

    private void Press(WorkItemCard card, TaskItem task, SwimlaneRow? swimlane, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(card);
        if (!point.Properties.IsLeftButtonPressed || drag is not null || Model.RenamingTaskId == task.Id) return;
        drag = new Drag
        {
            Task = task,
            Card = card,
            Start = e.GetCurrentPoint(shell.Overlay).Position,
            Grab = point.Position,
            Pointer = e.Pointer,
            CaptureOwner = card,
            SourceSwimlane = swimlane,
            Outline = new Border { IsHitTestVisible = false, CornerRadius = new CornerRadius(8), BorderBrush = Ui.StrongLine, BorderThickness = new Thickness(1) },
            Last = e.GetCurrentPoint(shell.Overlay).Position,
            LastAt = Environment.TickCount64,
        };
        if (!card.CapturePointer(e.Pointer)) drag = null;
    }

    private void MoveDrag(PointerRoutedEventArgs e)
    {
        if (drag is not { Landing: false } current || current.Pointer.PointerId != e.Pointer.PointerId) return;
        var position = e.GetCurrentPoint(shell.Overlay).Position;
        if (!current.Lifted)
        {
            // A drag starts after 5 px; less is a click.
            if (Math.Abs(position.X - current.Start.X) < 5 && Math.Abs(position.Y - current.Start.Y) < 5) return;
            current.CaptureOwner = root;
            current.Card.ReleasePointerCapture(e.Pointer);
            if (!root.CapturePointer(e.Pointer))
            {
                drag = null;
                return;
            }
            Lift();
        }
        // The lifted card follows the pointer on the compositor: one Translation a pointer event, no layout.
        if (current.Ghost is { } ghost)
            ghost.Translation = new System.Numerics.Vector3((float)(position.X - current.Grab.X), (float)(position.Y - current.Grab.Y), 24);
        Swing(current, position);
        AutoScroll(position);
        UpdateTarget(position);
        PlaceOutline(current);
    }

    /// The card hangs from the pointer: it leans by how fast it is moved sideways, 5 degrees at most,
    /// and comes back to level once it is held still.
    private static void Swing(Drag current, Point position)
    {
        if (current.Ghost is not { } ghost || !Motion.Moves) return;
        var now = Environment.TickCount64;
        if (now - current.LastAt < 12) return;
        // Pixels a millisecond, smoothed: one uneven step of the mouse doesn't shake the card.
        var speed = (position.X - current.Last.X) / (now - current.LastAt);
        current.Speed = current.Speed * 0.6 + speed * 0.4;
        (current.Last, current.LastAt) = (position, now);
        Motion.Tilt(ghost, (float)Math.Clamp(current.Speed * 4, -5, 5), 120);
        if (current.Level is null)
        {
            current.Level = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            current.Level.Tick += (_, _) =>
            {
                current.Level.Stop();
                current.Speed = 0;
                if (!current.Landing) Motion.Tilt(ghost, 0, 200);
            };
        }
        current.Level.Stop();
        current.Level.Start();
    }

    /// The outline goes to where the gap is now: it glides to another place, and follows a scroll at once.
    private void PlaceOutline(Drag current)
    {
        if (current.Placeholder is not { Parent: not null } gap)
        {
            if (current.OutlineAt is not null) Motion.FadeTo(current.Outline, 0, 100);
            current.OutlineAt = null;
            return;
        }
        root.UpdateLayout();
        var at = gap.TransformToVisual(shell.Overlay).TransformPoint(new Point(0, 0));
        if (current.OutlineAt is { } was && Math.Abs(was.X - at.X) < 0.5 && Math.Abs(was.Y - at.Y) < 0.5) return;
        if (current.OutlineAt is null)
        {
            Motion.Slide(current.Outline, (float)at.X, 1, y: (float)at.Y);
            Motion.FadeTo(current.Outline, 1, 100);
        }
        else Motion.Slide(current.Outline, (float)at.X, 180, y: (float)at.Y);
        current.OutlineAt = at;
    }

    /// A faint hatch: lines at 45 degrees, 7 px apart, cut to the card's size.
    private static Microsoft.UI.Xaml.Shapes.Path Hatch(double width, double height)
    {
        var lines = new GeometryGroup();
        for (var x = -height; x < width; x += 7)
            lines.Children.Add(new LineGeometry { StartPoint = new Point(x, height), EndPoint = new Point(x + height, 0) });
        return new Microsoft.UI.Xaml.Shapes.Path { Data = lines, Stroke = Ui.Line, StrokeThickness = 1, Clip = new RectangleGeometry { Rect = new Rect(0, 0, width, height) } };
    }

    private IEnumerable<WorkItemCard> AllCards => cardViews.Values.SelectMany(cards => cards);

    private string? coveredFor;

    /// The task panel lies over `width` of the board's right (OB-50): the lanes get that much more
    /// room to scroll, and the open card is brought out from under it.
    public void Covered(double width)
    {
        var right = 16 + width;
        if (Math.Abs(lanesPanel.Padding.Right - right) > 0.5) lanesPanel.Padding = new Thickness(16, 12, right, 0);
        var key = width <= 0 ? null : $"{Model.SelectedTaskId}|{width:0}";
        if (key == coveredFor) return;
        coveredFor = key;
        // After the layout that gives the lanes their new room.
        if (key is not null) root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => KeepInView(width));
    }

    private void KeepInView(double covered)
    {
        if (!ReferenceEquals(scroll.Content, lanesPanel) || Model.SelectedTaskId is not { } id) return;
        if (!cardViews.TryGetValue(id, out var cards) || cards.FirstOrDefault(item => item.IsLoaded) is not { } card) return;
        var room = scroll.ViewportWidth - covered;
        // Too little of the board shows beside the panel to bring a card into it.
        if (room < card.ActualWidth + 32) return;
        var left = card.TransformToVisual(scroll).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        var by = left + card.ActualWidth + 16 > room ? left + card.ActualWidth + 16 - room : left < 16 ? left - 16 : 0;
        if (Math.Abs(by) > 0.5) scroll.ChangeView(scroll.HorizontalOffset + by, null, null);
    }

    private void Lift()
    {
        if (drag is null) return;
        drag.Lifted = true;
        carried = null;
        Model.IsDragging = true;
        // Escape reaches the board while the card is in the air.
        root.Focus(FocusState.Programmatic);
        // The other cards slide to make room, each by its own implicit animation.
        foreach (var card in AllCards) Motion.MakeRoom(card);
        var ghost = Card(drag.Task, isGhost: true);
        ghost.Width = drag.Card.ActualWidth;
        ghost.IsHitTestVisible = false;
        ghost.Id("drag-ghost");
        ghost.CenterPoint = new System.Numerics.Vector3((float)(drag.Card.ActualWidth / 2), (float)(drag.Card.ActualHeight / 2), 0);
        var from = drag.Card.TransformToVisual(shell.Overlay).TransformPoint(new Point(0, 0));
        drag.Outline.Width = drag.Card.ActualWidth;
        drag.Outline.Height = Math.Max(drag.Card.ActualHeight, 44);
        drag.Outline.Child = Hatch(drag.Outline.Width, drag.Outline.Height);
        drag.Outline.Opacity = 0;
        shell.Overlay.Children.Add(drag.Outline);
        root.Grab(closed: true);
        ghost.Translation = new System.Numerics.Vector3((float)from.X, (float)from.Y, 24);
        shell.Overlay.Children.Add(ghost);
        Motion.Lift(ghost, true);
        drag.Ghost = ghost;
        drag.Card.Opacity = 0;
        // The gap: as high as the card. The outline lies over it.
        drag.Placeholder = new Border
        {
            Height = Math.Max(drag.Card.ActualHeight, 44),
            Tag = "placeholder",
        }.Id("drop-placeholder");
    }

    private void UpdateTarget(Point position)
    {
        if (drag?.Placeholder is not { } placeholder) return;
        var before = drag.TargetLane;
        FindTarget(position, placeholder);
        if (drag.TargetLane != before) ShowCounts();
    }

    private void FindTarget(Point position, Border placeholder)
    {
        if (drag is null) return;
        var viewport = scroll.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight));
        if (!viewport.Contains(position))
        {
            ResetDropSlot(drag);
            return;
        }
        if (swimlaneCells.Count > 0)
        {
            UpdateSwimlaneTarget(position, placeholder);
            return;
        }
        string? laneId = null;
        var bestDistance = double.MaxValue;
        foreach (var (id, view) in laneViews)
        {
            var bounds = view.Column.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, view.Column.ActualWidth, view.Column.ActualHeight));
            if (position.X >= bounds.Left - LaneSpacing / 2 && position.X <= bounds.Right + LaneSpacing / 2)
            {
                laneId = id;
                break;
            }
            var centerX = bounds.Left + bounds.Width / 2;
            var distance = Math.Abs(position.X - centerX);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                laneId = id;
            }
        }
        if (laneId is null)
        {
            ResetDropSlot(drag);
            return;
        }
        var targetView = laneViews[laneId];
        if (targetView.Collapsed)
        {
            // Over a strip: it turns Selected and stays a strip; the card will go to the top of the lane.
            if (drag.TargetLane == laneId && ReferenceEquals(drag.HighlightedTarget, targetView.Column)) return;
            drag.TargetLane = laneId;
            drag.Slot = 0;
            (placeholder.Parent as Panel)?.Children.Remove(placeholder);
            HighlightDropTarget(drag, targetView.Column, Ui.Selected);
            drag.Card.Visibility = Visibility.Collapsed;
            return;
        }
        HighlightDropTarget(drag, targetView.Column, Ui.Sunk);
        var items = targetView.Items;
        var slot = 0;
        foreach (var child in items.Children.OfType<WorkItemCard>())
        {
            if (child.Tag is not string id || id == drag.Task.Id) continue;
            var bounds = child.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, child.ActualWidth, child.ActualHeight));
            if (position.Y > bounds.Top + bounds.Height / 2) slot++;
        }
        if (laneId == drag.TargetLane && slot == drag.Slot && placeholder.Parent is not null) return;
        drag.TargetLane = laneId;
        drag.Slot = slot;
        (placeholder.Parent as Panel)?.Children.Remove(placeholder);
        var index = items.Children.Count;
        var seen = 0;
        for (var i = 0; i < items.Children.Count; i++)
        {
            var child = items.Children[i];
            if (child is TextBox) continue;
            if (child is WorkItemCard { Tag: string id })
            {
                if (id == drag.Task.Id) continue;
                if (seen == slot)
                {
                    index = i;
                    break;
                }
                seen++;
                continue;
            }
            index = i;
            break;
        }
        items.Children.Insert(Math.Min(index, items.Children.Count), placeholder);
        drag.Card.Visibility = Visibility.Collapsed;
    }

    private void UpdateSwimlaneTarget(Point position, Border placeholder)
    {
        if (drag is null) return;
        (Lane Lane, SwimlaneRow Row, StackPanel Items, Border Cell, bool Collapsed)? best = null;
        var bestDistance = double.MaxValue;
        foreach (var cell in swimlaneCells)
        {
            var bounds = cell.Cell.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, cell.Cell.ActualWidth, cell.Cell.ActualHeight));
            if (bounds.Contains(position))
            {
                best = cell;
                break;
            }
            var dx = position.X < bounds.Left ? bounds.Left - position.X : position.X > bounds.Right ? position.X - bounds.Right : 0;
            var dy = position.Y < bounds.Top ? bounds.Top - position.Y : position.Y > bounds.Bottom ? position.Y - bounds.Bottom : 0;
            var dist = dx * dx + dy * dy;
            if (dist < bestDistance)
            {
                bestDistance = dist;
                best = cell;
            }
        }
        if (best is not { } target)
        {
            ResetDropSlot(drag);
            return;
        }
        if (target.Collapsed)
        {
            if (target.Lane.Id == drag.TargetLane && target.Row.Key == drag.TargetSwimlane?.Key && ReferenceEquals(drag.HighlightedTarget, target.Cell)) return;
            drag.TargetLane = target.Lane.Id;
            drag.TargetSwimlane = target.Row;
            drag.Slot = 0;
            (placeholder.Parent as Panel)?.Children.Remove(placeholder);
            HighlightDropTarget(drag, target.Cell, Ui.Selected);
            drag.Card.Visibility = Visibility.Collapsed;
            return;
        }
        HighlightDropTarget(drag, target.Cell, Ui.Sunk);
        var items = target.Items;
        var slot = 0;
        foreach (var child in items.Children.OfType<WorkItemCard>())
        {
            if (child.Tag is not string id || id == drag.Task.Id) continue;
            var bounds = child.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, child.ActualWidth, child.ActualHeight));
            if (position.Y > bounds.Top + bounds.Height / 2) slot++;
        }
        if (target.Lane.Id == drag.TargetLane && target.Row.Key == drag.TargetSwimlane?.Key && slot == drag.Slot && placeholder.Parent is not null) return;
        drag.TargetLane = target.Lane.Id;
        drag.TargetSwimlane = target.Row;
        drag.Slot = slot;
        (placeholder.Parent as Panel)?.Children.Remove(placeholder);
        var index = items.Children.Count;
        var seen = 0;
        for (var i = 0; i < items.Children.Count; i++)
        {
            var child = items.Children[i];
            if (child is WorkItemCard { Tag: string id })
            {
                if (id == drag.Task.Id) continue;
                if (seen == slot)
                {
                    index = i;
                    break;
                }
                seen++;
                continue;
            }
            index = i;
            break;
        }
        items.Children.Insert(Math.Min(index, items.Children.Count), placeholder);
        drag.Card.Visibility = Visibility.Collapsed;
    }

    /// The lane, strip, or cell a card is over takes `fill`; the one it left gets back what it had.
    private static void HighlightDropTarget(Drag current, Border? target, Brush? fill = null)
    {
        if (ReferenceEquals(current.HighlightedTarget, target)) return;
        // The ground fades in and out as the card goes from lane to lane.
        if (target is not null) target.BackgroundTransition = Motion.Enabled ? new BrushTransition { Duration = TimeSpan.FromMilliseconds(150) } : null;
        if (current.HighlightedTarget is { } previous) previous.Background = current.HighlightRest;
        current.HighlightedTarget = target;
        if (target is null) return;
        current.HighlightRest = target.Background;
        target.Background = fill ?? Ui.Sunk;
    }

    private static void ResetDropSlot(Drag current)
    {
        current.TargetLane = null;
        current.TargetSwimlane = null;
        HighlightDropTarget(current, null);
        if (current.Placeholder?.Parent is Panel panel) panel.Children.Remove(current.Placeholder);
        current.Card.Visibility = Visibility.Visible;
    }

    private void EndDrag(Drag ended, bool changed = false)
    {
        Model.IsDragging = false;
        HighlightDropTarget(ended, null);
        if (ended.Placeholder?.Parent is Panel panel) panel.Children.Remove(ended.Placeholder);
        foreach (var card in AllCards) Motion.HoldRoom(card);
        Motion.HoldRoom(ended.Card);
        ended.Card.Opacity = 1;
        ended.Card.Visibility = Visibility.Visible;
        ended.Level?.Stop();
        root.Clear();
        ShowCounts();
        shell.Overlay.Children.Remove(ended.Outline);
        if (ended.Ghost is not { } ghost) return;
        if (!changed || !Motion.Moves)
        {
            shell.Overlay.Children.Remove(ghost);
            return;
        }
        // The card looks another way in its new lane (its ink, its tick): the old look fades from over it.
        Motion.FadeOut(ghost);
        root.DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(130);
            shell.Overlay.Children.Remove(ghost);
        });
    }

    private void CancelDrag()
    {
        if (drag is not { } current) return;
        drag = null;
        current.CaptureOwner.ReleasePointerCapture(current.Pointer);
        EndDrag(current);
    }

    private void AutoScroll(Point position)
    {
        var bounds = scroll.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, scroll.ActualWidth, scroll.ActualHeight));
        if (!bounds.Contains(position)) return;
        if (position.X < bounds.Left + EdgeZone)
        {
            var ratio = Math.Clamp((bounds.Left + EdgeZone - position.X) / EdgeZone, 0.25, 1.5);
            scroll.ChangeView(Math.Max(0, scroll.HorizontalOffset - EdgeStep * ratio), null, null, true);
        }
        else if (position.X > bounds.Right - EdgeZone)
        {
            var ratio = Math.Clamp((position.X - (bounds.Right - EdgeZone)) / EdgeZone, 0.25, 1.5);
            scroll.ChangeView(scroll.HorizontalOffset + EdgeStep * ratio, null, null, true);
        }
        if (drag?.TargetLane is { } laneId && laneViews.TryGetValue(laneId, out var laneView) && !laneView.Collapsed)
        {
            var laneBounds = laneView.Scroll.TransformToVisual(shell.Overlay).TransformBounds(new Rect(0, 0, laneView.Scroll.ActualWidth, laneView.Scroll.ActualHeight));
            if (position.Y < laneBounds.Top + EdgeZone)
            {
                laneView.Scroll.ChangeView(null, Math.Max(0, laneView.Scroll.VerticalOffset - EdgeStep), null, true);
            }
            else if (position.Y > laneBounds.Bottom - EdgeZone)
            {
                laneView.Scroll.ChangeView(null, laneView.Scroll.VerticalOffset + EdgeStep, null, true);
            }
        }
    }

    private void Release(PointerRoutedEventArgs e)
    {
        if (drag is not { } current || current.Pointer.PointerId != e.Pointer.PointerId) return;
        if (current.Lifted)
        {
            UpdateTarget(e.GetCurrentPoint(shell.Overlay).Position);
            PlaceOutline(current);
            Land();
        }
        else drag = null;
        current.CaptureOwner.ReleasePointerCapture(e.Pointer);
    }

    private void CaptureLost(PointerRoutedEventArgs e)
    {
        if (drag is not { Landing: false } current || !ReferenceEquals(e.OriginalSource, current.CaptureOwner) ||
            current.Pointer.PointerId != e.Pointer.PointerId) return;
        if (!current.Lifted)
        {
            drag = null;
            return;
        }
        // The card goes back to where it was.
        ResetDropSlot(current);
        PlaceOutline(current);
        ShowCounts();
        Land();
    }

    /// <summary>
    /// The card is let go. The task is saved at once, the lifted card glides into the gap in
    /// 170 ms on the compositor, and the real card, waiting unseen in its place, takes over in the
    /// frame the glide ends.
    /// </summary>
    private void Land()
    {
        if (drag is not { Landing: false, Ghost: { } ghost } current) return;
        current.Landing = true;
        root.UpdateLayout();
        var target = current.Placeholder is { Parent: not null } slot
            ? slot.TransformToVisual(shell.Overlay).TransformPoint(new Point(0, 0))
            : current.HighlightedTarget is { } collapsedTarget && current.TargetLane is not null
                ? collapsedTarget.TransformToVisual(shell.Overlay).TransformPoint(new Point(4, 12))
                : current.Card.Visibility == Visibility.Visible
                    ? current.Card.TransformToVisual(shell.Overlay).TransformPoint(new Point(0, 0))
                    : new Point(ghost.Translation.X, ghost.Translation.Y);
        Motion.HoldRoom(current.Card);
        Save(current);
        Motion.Lift(ghost, false);
        Motion.Slide(ghost, (float)target.X, 170, () => Finish(current), (float)target.Y, z: 0);
    }

    /// Writes what the drop means: the lane and place, and with swimlanes the row's value.
    private void Save(Drag finished)
    {
        if (finished.TargetSwimlane is { } targetRow && finished.TargetLane is { } targetLaneId)
        {
            var task = finished.Task;
            switch (targetRow.Mode)
            {
                case SwimlaneGroup.Priority when targetRow.PriorityValue is { } p && task.Priority != p:
                    Model.SetPriority(p, task);
                    break;
                case SwimlaneGroup.Module when task.ModuleId != targetRow.ValueId:
                    Model.Save(task with { ModuleId = targetRow.ValueId });
                    break;
                case SwimlaneGroup.Label when finished.SourceSwimlane?.ValueId != targetRow.ValueId:
                    Model.MoveTaskToLabel(task, finished.SourceSwimlane?.ValueId, targetRow.ValueId);
                    break;
            }
            if (Model.Lanes.FirstOrDefault(l => l.Id == targetLaneId) is { } targetLane && targetLane.Id != task.LaneId)
                MoveWithUndo(task, targetLane, finished.Slot);
        }
        else if (finished.TargetLane is { } laneId && laneViews.TryGetValue(laneId, out var view))
        {
            var lane = view.Lane;
            var others = Model.TasksIn(lane).Where(task => task.Id != finished.Task.Id).ToList();
            var visible = Model.VisibleTasks(lane, Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis())
                .Where(task => task.Id != finished.Task.Id).ToList();
            var index = finished.Slot >= visible.Count ? others.Count : others.FindIndex(task => task.Id == visible[finished.Slot].Id);
            var unchanged = lane.Id == finished.Task.LaneId && Model.TasksIn(lane).ToList().FindIndex(task => task.Id == finished.Task.Id) == index;
            if (!unchanged) MoveWithUndo(finished.Task, lane, index);
        }
    }

    private void Finish(Drag finished)
    {
        if (!ReferenceEquals(drag, finished)) return;
        drag = null;
        shell.RenderNow();
        if (cardViews.TryGetValue(finished.Task.Id, out var cards))
        {
            foreach (var card in cards)
            {
                card.Opacity = 1;
                card.Visibility = Visibility.Visible;
            }
        }
        EndDrag(finished, changed: Model.Tasks.FirstOrDefault(task => task.Id == finished.Task.Id) is { } now && now.Status != finished.Task.Status);
    }
}

public sealed class FlowPanel : Panel
{
    public double Spacing { get; set; } = 4;

    protected override Size MeasureOverride(Size availableSize)
    {
        double x = 0, y = 0, line = 0, widest = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > availableSize.Width)
            {
                y += line + Spacing;
                x = 0;
                line = 0;
            }
            x += size.Width + Spacing;
            line = Math.Max(line, size.Height);
            widest = Math.Max(widest, x - Spacing);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? widest : Math.Min(widest, availableSize.Width), y + line);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, line = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            // Half a pixel: the size given is the measured one, rounded.
            if (x > 0 && x + size.Width > finalSize.Width + 0.5)
            {
                y += line + Spacing;
                x = 0;
                line = 0;
            }
            child.Arrange(new Rect(x, y, Math.Min(size.Width, finalSize.Width), size.Height));
            x += size.Width + Spacing;
            line = Math.Max(line, size.Height);
        }
        return finalSize;
    }
}
