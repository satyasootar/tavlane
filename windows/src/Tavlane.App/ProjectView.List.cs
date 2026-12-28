using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.Numerics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The List (OB-52): every task of the project on one line, grouped by lane. The page is kept
/// between renders and scrolls itself. Its rows are one flat list (band, row, row, the next
/// band) in an <see cref="ItemsRepeater"/>, so only the rows in view exist; a row is built once
/// and filled again as it is handed the next task. A render changes the list by what differs and
/// fills the rows whose task changed.
/// </summary>
public sealed partial class ProjectView
{
    private enum ListKind { Empty, Band, Row, Add, ShowDone }

    /// One line of the flat list. A render writes the new values into the entry a line already
    /// has, so the element that shows it stays the same one.
    private sealed class ListEntry
    {
        public required ListKind Kind;
        public required string Key;
        public Lane? Lane;
        public TaskItem? Task;
        /// A band: how many tasks its lane shows. Show Done: how many are hidden.
        public int Count;
        public bool Folded;
    }

    /// What the repeater makes for an entry: filled with it, and put to rest when it leaves the view.
    private interface IListItem
    {
        ListEntry? Entry { get; }
        /// What takes the keyboard when the arrows arrive on this line.
        Control? Target { get; }
        void Fill(ListEntry entry);
        void Rest();
    }

    private const double ListBandHeight = 36, ListGap = 6, ListTop = 4, ListBandSlot = ListBandHeight + ListGap;

    private Grid? listRoot;
    private ScrollViewer listScroll = null!;
    private ItemsRepeater listRepeater = null!;
    private ListStack listStack = null!;
    private ListFactory listFactory = null!;
    private ObservableCollection<ListEntry> listSource = new();
    private Canvas listOverlay = null!;
    private Border listBar = null!;
    private TextBlock? listBarCount;
    private ListBandView? listSticky;
    private Border listDropLine = null!;
    private Border? listGhost;
    private string? listLook;
    private string? listProjectId;
    private int listTier;
    private double listCovered;
    private bool listCompact;
    /// The rows with their box ticked, by task id, and the one a Shift-click counts from.
    private readonly HashSet<string> listChosen = new();
    private string? listAnchorId;
    /// Tasks on their way to Done: the ring has its tick and the row has faded, 400 ms before the move.
    private readonly HashSet<string> listFinishing = new();
    /// The lane whose fold was just asked for: the rows under its band glide to their new place.
    private string? listGlideLaneId;
    private readonly DispatcherTimer listGlideTimer = new() { Interval = TimeSpan.FromMilliseconds(240) };
    private string? listAddingShown;
    private ListDrag? listDrag;

    private sealed class ListDrag
    {
        public required ListRowView Row;
        public required TaskItem Task;
        public required Point From;
        public bool Active;
        public Lane? Lane;
        /// The place among the lane's rows as the list shows them.
        public int Slot;
    }

    private double ListRowHeight => listCompact ? 32 : 40;

    private double ListHeight(ListEntry entry) => entry.Kind switch
    {
        ListKind.Band => ListBandSlot,
        ListKind.Empty => 240,
        ListKind.ShowDone => 44,
        _ => ListRowHeight,
    };

    private static bool ListHeld(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // Lanes in the order the page reads: what is being worked on, what is next, what waits, what is done.
    private static int ListRank(Lane lane) => lane.Status switch
    {
        TaskStatus.Doing => 0,
        TaskStatus.Todo => 1,
        TaskStatus.Backlog => 2,
        _ => 3,
    };

    private bool ListFolded(Lane lane) => lane.Status == TaskStatus.Done
        ? Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed) == DoneDisplay.Collapsed
        : Model.IsLaneFolded(lane);

    // ── The page ────────────────────────────────────────────────────────────────────────────────

    private void ListSetup()
    {
        listScroll = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            // The arrows keep the row in view themselves, under the band that stays at the top.
            BringIntoViewOnFocusChange = false,
            IsTabStop = false,
        };
        listScroll.ViewChanged += (_, _) => ListStickyBand();
        listScroll.SizeChanged += (_, e) =>
        {
            var tier = e.NewSize.Width < 700 ? 3 : e.NewSize.Width < 800 ? 2 : e.NewSize.Width < 900 ? 1 : 0;
            if (tier != listTier)
            {
                listTier = tier;
                ListRefresh();
            }
            ListStickyBand();
        };
        listOverlay = new Canvas { IsHitTestVisible = false };
        listBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16, 0, 16, 16),
            Visibility = Visibility.Collapsed,
        }.Id("list-bulk", "Chosen tasks");
        listRoot = new Grid { Padding = new Thickness(0, 0, listCovered, 0) }.Id("list-layout", "Task list");
        // The box and the ring take no keyboard, so Escape is heard wherever it is on the page.
        root.KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != VirtualKey.Escape || listChosen.Count == 0 || listRoot is not { IsLoaded: true }) return;
            ListClearChosen();
            e.Handled = true;
        };
        listRoot.Children.Add(listScroll);
        listRoot.Children.Add(listOverlay);
        listRoot.Children.Add(listBar);
        listGlideTimer.Tick += (_, _) =>
        {
            listGlideTimer.Stop();
            foreach (var item in listFactory.Live) Motion.HoldRoom((UIElement)item);
        };
    }

    /// Everything that is drawn in the theme's own brushes is made again when the theme, the accent,
    /// or the density changes: a new repeater with new rows, the band at the top, the bar, the drop line.
    private void ListDress()
    {
        listCompact = Settings.Choice(SettingKey.Density, CardDensity.Comfortable) == CardDensity.Compact;
        listFactory = new ListFactory(this);
        listStack = new ListStack { HeightOf = ListHeight, Source = listSource, InUse = element => listRepeater.GetElementIndex(element) >= 0 };
        listRepeater = new ItemsRepeater
        {
            Layout = listStack,
            ItemTemplate = listFactory,
            ItemsSource = listSource,
            Margin = new Thickness(8, ListTop, 8, 24),
            // Tab stops once on the list; the arrows move through it.
            TabFocusNavigation = KeyboardNavigationMode.Once,
        };
        listRepeater.PreviewKeyDown += ListKey;
        listScroll.Content = listRepeater;

        if (listSticky is not null) listRoot!.Children.Remove(listSticky);
        listSticky = new ListBandView(this, sticky: true)
        {
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 8, 0),
            Background = Ui.PageBackground,
            Visibility = Visibility.Collapsed,
        };
        listRoot!.Children.Insert(1, listSticky);

        listOverlay.Children.Clear();
        listGhost = null;
        listDropLine = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = Ui.TextPrimary, Visibility = Visibility.Collapsed };
        listOverlay.Children.Add(listDropLine);

        Button Pick(string text, string id, char what)
        {
            Button button = null!;
            button = Ui.Button(text, () => ListPick(what, ListUnder(button), ListChosenIds(), null), kind: ButtonKind.Quiet).Id(id, $"{text} of the chosen tasks");
            return button;
        }
        listBarCount = Ui.Text("", 13, FontWeights.SemiBold);
        listBarCount.VerticalAlignment = VerticalAlignment.Center;
        listBar.Background = Ui.Raised;
        listBar.BorderBrush = Ui.StrongLine;
        listBar.BorderThickness = new Thickness(1);
        listBar.CornerRadius = new CornerRadius(10);
        listBar.Padding = new Thickness(16, 6, 6, 6);
        listBar.Shadow = new ThemeShadow();
        listBar.Translation = new Vector3(0, 0, 16);
        listBar.Child = Ui.Row(2,
            listBarCount.Margin(0, 0, 60, 0),
            Pick("Status", "list-bulk-status", 'S'),
            Pick("Priority", "list-bulk-priority", 'P'),
            Pick("Label", "list-bulk-label", 'L'),
            Pick("Module", "list-bulk-module", 'M'),
            Pick("Date", "list-bulk-date", 'D'),
            Ui.Button("Archive", ListArchiveChosen, icon: LineIcon.Archive, kind: ButtonKind.Quiet).Id("list-bulk-archive", "Archive the chosen tasks"),
            Ui.IconButton(LineIcon.Close, "Clear the choice", ListClearChosen, "Esc").Id("list-bulk-clear"));
    }

    private FrameworkElement ListLayout()
    {
        if (listRoot is null) ListSetup();
        var project = Model.SelectedProject?.Id;
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{Settings.Choice(SettingKey.Density, CardDensity.Comfortable)}";
        var reset = project != listProjectId || look != listLook;
        if (project != listProjectId)
        {
            listChosen.Clear();
            listAnchorId = null;
            listFinishing.Clear();
        }
        if (look != listLook)
        {
            listSource = new ObservableCollection<ListEntry>();
            ListDress();
        }
        var movedProject = project != listProjectId;
        (listProjectId, listLook) = (project, look);
        if (Model.AddingTaskInLaneId is null) (listDraft, listDraftLaneId, listDraftIn) = (null, null, null);

        ListSync(ListEntries(), reset);
        ListRefresh();
        ListBar();
        if (movedProject) listScroll.ChangeView(null, 0, null, true);
        ListStickyBand();

        // The field of New task has just opened: its line comes into view.
        var adding = Model.AddingTaskInLaneId;
        if (adding is not null && adding != listAddingShown)
        {
            var index = ListIndexOf(entry => entry.Kind == ListKind.Add && entry.Lane?.Id == adding);
            if (index >= 0) ListKeepInView(index);
        }
        listAddingShown = adding;
        return listRoot!;
    }

    private double listIdWidth = 52;

    /// The ids' column of the List and the Table: WEB-12 fits, and WEB-1234 makes it wider for every row.
    private double IdWidth()
    {
        var longest = Model.Tasks.Count == 0 ? 0 : (Model.SelectedProject?.Key.Length ?? 0) + 1 + Model.Tasks.Max(task => task.Number).ToString().Length;
        return Math.Max(52, 7.6 * longest);
    }

    private List<ListEntry> ListEntries()
    {
        listIdWidth = IdWidth();
        var entries = new List<ListEntry>();
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var hidesDone = Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed) == DoneDisplay.Hidden;
        if (!Model.Tasks.Any(Model.MatchesFilters)) entries.Add(new ListEntry { Kind = ListKind.Empty, Key = "empty" });
        var (hidden, anyHidden) = (0, false);
        foreach (var lane in Model.Lanes.OrderBy(ListRank))
        {
            var tasks = Model.VisibleTasks(lane, cutoff);
            if (lane.Status == TaskStatus.Done && hidesDone)
            {
                (hidden, anyHidden) = (hidden + tasks.Count, true);
                continue;
            }
            var folded = ListFolded(lane);
            entries.Add(new ListEntry { Kind = ListKind.Band, Key = "band:" + lane.Id, Lane = lane, Count = tasks.Count, Folded = folded });
            if (folded) continue;
            if (Model.AddingTaskInLaneId == lane.Id) entries.Add(new ListEntry { Kind = ListKind.Add, Key = "add:" + lane.Id, Lane = lane });
            foreach (var task in tasks) entries.Add(new ListEntry { Kind = ListKind.Row, Key = task.Id, Lane = lane, Task = task });
        }
        if (anyHidden) entries.Add(new ListEntry { Kind = ListKind.ShowDone, Key = "show-done", Count = hidden });
        return entries;
    }

    /// Brings the list to `next`. Lines that stay keep their entry, and so their element; the others
    /// are taken out and put in one at a time, which is what lets the rows under a fold glide. A
    /// change of many hundred lines (a filter, another project) is one new list instead.
    private void ListSync(List<ListEntry> next, bool reset)
    {
        var source = listSource;
        var keys = new HashSet<string>(next.Select(entry => entry.Key));
        var have = new HashSet<string>(source.Select(entry => entry.Key));
        if (!reset && source.Count(entry => !keys.Contains(entry.Key)) + next.Count(entry => !have.Contains(entry.Key)) > 600) reset = true;
        if (reset)
        {
            var focused = ListFocusedKey();
            listSource = new ObservableCollection<ListEntry>(next);
            listStack.Source = listSource;
            listRepeater.ItemsSource = listSource;
            listStack.Changed();
            listGlideLaneId = null;
            if (focused is not null && ListIndexOf(entry => entry.Key == focused) is >= 0 and var index) ListFocusAt(index);
            return;
        }

        if (listGlideLaneId is { } glide && ListIndexOf(entry => entry.Kind == ListKind.Band && entry.Lane?.Id == glide) is >= 0 and var band)
        {
            // What is under the band slides to its new place; what leaves the view lands at once (`ListFactory`).
            foreach (var item in listFactory.Live)
            {
                if (listRepeater.GetElementIndex((UIElement)item) > band) Motion.MakeRoom((UIElement)item);
            }
            listGlideTimer.Stop();
            listGlideTimer.Start();
        }
        listGlideLaneId = null;

        for (var index = source.Count - 1; index >= 0; index--)
        {
            if (!keys.Contains(source[index].Key)) source.RemoveAt(index);
        }
        for (var index = 0; index < next.Count; index++)
        {
            var entry = next[index];
            if (index < source.Count && source[index].Key == entry.Key)
            {
                var kept = source[index];
                (kept.Lane, kept.Task, kept.Count, kept.Folded) = (entry.Lane, entry.Task, entry.Count, entry.Folded);
                continue;
            }
            if (have.Contains(entry.Key))
            {
                // It is further down: a task that moved up. It is taken out there and put in here.
                for (var at = index + 1; at < source.Count; at++)
                {
                    if (source[at].Key != entry.Key) continue;
                    source.RemoveAt(at);
                    break;
                }
            }
            source.Insert(index, entry);
        }
        while (source.Count > next.Count) source.RemoveAt(source.Count - 1);
    }

    private int ListIndexOf(Func<ListEntry, bool> match)
    {
        for (var index = 0; index < listSource.Count; index++)
        {
            if (match(listSource[index])) return index;
        }
        return -1;
    }

    /// Fills the lines in view whose task, selection, or width changed. The others are left alone.
    private void ListRefresh()
    {
        if (listRoot is null) return;
        foreach (var item in listFactory.Live.ToList())
        {
            if (item.Entry is { } entry) item.Fill(entry);
        }
    }

    /// Everything a row shows, as one text: a row is filled again only when this differs.
    private string ListStamp(ListEntry entry)
    {
        switch (entry.Kind)
        {
            case ListKind.Row:
                var task = entry.Task!;
                var label = Model.LabelsOf(task).FirstOrDefault();
                return string.Join('|', task.Id, task.Number, task.Title, task.LaneId, entry.Lane?.Name, task.Status, task.Priority, task.DueDate,
                    task.LabelIds.Count, label?.Name, label?.Color, Model.ModuleOf(task)?.Name, task.Agent, task.AgentSession, task.Kind,
                    Model.SelectedTaskId == task.Id, listChosen.Contains(task.Id), listIdWidth, listFinishing.Contains(task.Id), listTier, Day.Today,
                    Settings.Bool(SettingKey.ShowTaskId), Settings.Bool(SettingKey.ShowPriority), Settings.Bool(SettingKey.ShowDueDate),
                    Settings.Bool(SettingKey.ShowModule), Settings.Bool(SettingKey.ShowLabels), Settings.Bool(SettingKey.ShowAgents));
            case ListKind.Band:
                return $"{entry.Lane!.Id}|{entry.Lane.Name}|{entry.Lane.Status}|{entry.Count}|{entry.Folded}";
            case ListKind.Add:
                return $"{entry.Lane!.Id}|{entry.Lane.Name}|{entry.Lane.Status}";
            case ListKind.ShowDone:
                return entry.Count.ToString(CultureInfo.InvariantCulture);
            default:
                return Model.HasActiveFilters.ToString();
        }
    }

    /// How much of the page's right the open task panel lies over: the list ends before it.
    private void ListCovered(double width)
    {
        listCovered = width;
        if (listRoot is not null) listRoot.Padding = new Thickness(0, 0, width, 0);
    }

    // ── The band that stays at the top ──────────────────────────────────────────────────────────

    /// While a group's rows scroll, its band stays at the top of the page, and gives way to the
    /// next group's band as that one arrives. Rows are placed by this page's own layout, so where a
    /// band is comes from a sum and nothing is measured.
    private void ListStickyBand()
    {
        if (listRoot is null || listSticky is null) return;
        var top = listScroll.VerticalOffset - ListTop;
        var band = listStack.BandAt(top);
        if (band < 0 || band >= listSource.Count || listStack.Top(band) >= top)
        {
            listSticky.Visibility = Visibility.Collapsed;
            return;
        }
        listSticky.Fill(listSource[band]);
        var next = listStack.NextBand(band);
        var push = next < 0 ? 0 : Math.Min(0, listStack.Top(next) - top - ListBandSlot);
        listSticky.Translation = new Vector3(0, (float)push, 0);
        listSticky.Visibility = Visibility.Visible;
    }

    private void ListFold(Lane lane, bool folded)
    {
        // Folded from the band at the top: the page goes back to where the group begins.
        var band = ListIndexOf(entry => entry.Kind == ListKind.Band && entry.Lane?.Id == lane.Id);
        if (folded && band >= 0 && listStack.Top(band) + ListTop < listScroll.VerticalOffset)
            listScroll.ChangeView(null, Math.Max(0, listStack.Top(band)), null, true);
        listGlideLaneId = lane.Id;
        if (lane.Status == TaskStatus.Done) Settings.Set(SettingKey.DoneDisplay, folded ? DoneDisplay.Collapsed : DoneDisplay.Expanded);
        else Model.SetLaneFolded(lane, folded);
    }

    // ── Selecting several, and the bar ──────────────────────────────────────────────────────────

    private IReadOnlyList<string> ListChosenIds() => listChosen.ToList();

    private void ListChoose(TaskItem task, bool range)
    {
        var from = listAnchorId ?? Model.SelectedTaskId;
        var rows = range && from is not null && from != task.Id
            ? listSource.Where(entry => entry.Kind == ListKind.Row).Select(entry => entry.Task!.Id).ToList()
            : null;
        var (a, b) = rows is null ? (-1, -1) : (rows.IndexOf(from!), rows.IndexOf(task.Id));
        if (rows is not null && a >= 0 && b >= 0)
        {
            // Every row between the two, as the list shows them.
            foreach (var id in rows.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1)) listChosen.Add(id);
        }
        else if (!listChosen.Remove(task.Id)) listChosen.Add(task.Id);
        listAnchorId = task.Id;
        ListRefresh();
        ListBar();
        // The arrows and Space go on from this row.
        ListKeepKeyboard(task.Id);
    }

    private void ListClearChosen()
    {
        if (listChosen.Count == 0) return;
        listChosen.Clear();
        // The bar goes, and the keyboard with it, unless a row takes it.
        ListKeepKeyboard(listAnchorId);
        ListRefresh();
        ListBar();
    }

    /// The keyboard is on no line of the list (a click on a box leaves it where it was): it goes to this task's row.
    private void ListKeepKeyboard(string? taskId)
    {
        if (ListFocusedKey() is null && ListIndexOf(entry => entry.Key == taskId) is >= 0 and var row)
            (listRepeater.TryGetElement(row) as IListItem)?.Target?.Focus(FocusState.Programmatic);
    }

    private void ListBar()
    {
        // A task that is gone (archived, deleted, another project) is no longer chosen.
        listChosen.IntersectWith(Model.Tasks.Select(task => task.Id));
        var shown = listBar.Visibility == Visibility.Visible;
        if (listChosen.Count == 0)
        {
            listBar.Visibility = Visibility.Collapsed;
            if (shown) ListRefresh();
            return;
        }
        var says = listChosen.Count == 1 ? "1 task chosen" : $"{listChosen.Count} tasks chosen";
        if (listBarCount is not null) listBarCount.Text = says;
        AutomationProperties.SetItemStatus(listBar, says);
        if (shown) return;
        listBar.Visibility = Visibility.Visible;
        Motion.Reveal(listBar, 0, 12, 160);
    }

    // ── Changing a value: one row, or every chosen one ──────────────────────────────────────────

    /// Where a list opens for `from`, in the page: the page is kept, the row is handed to another task.
    private Point ListUnder(FrameworkElement from) =>
        from.TransformToVisual(listRoot).TransformPoint(new Point(0, from.ActualHeight + 4));

    /// The tasks a key or the ring on `task`'s row is about: all the chosen ones when it is one of them.
    private IReadOnlyList<string> ListAbout(TaskItem task) =>
        listChosen.Count > 1 && listChosen.Contains(task.Id) ? ListChosenIds() : new[] { task.Id };

    /// `what` is S, P, L, M, or D: the list for status, priority, label, module, or date.
    private void ListPick(char what, Point at, IReadOnlyList<string> ids, Action? closed)
    {
        List<TaskItem> Now() => Model.Tasks.Where(task => ids.Contains(task.Id)).ToList();
        if (Now().FirstOrDefault() is not { } first) return;
        var project = first.ProjectId;
        switch (what)
        {
            case 'S':
                PickList.Show(listRoot!, "Status", () => Picks.Status(Model, Model.LanesFor(project), lane => Now().All(task => task.LaneId == lane.Id), lane => ListSetStatus(Now(), lane)), at, closed: closed);
                break;
            case 'P':
                PickList.Show(listRoot!, "Priority", () => Picks.Priority(value => Now().All(task => task.Priority == value), value => ListSetPriority(Now(), value)), at, closed: closed, quiet: true);
                break;
            case 'M':
                PickList.Show(listRoot!, "Module", () => Picks.Module(shell, project, id => Now().All(task => task.ModuleId == id),
                    id => ListSetModule(Now(), Model.ModulesFor(project).FirstOrDefault(module => module.Id == id))), at, closed: closed);
                break;
            case 'L':
                // Several labels can be on, so the list stays open and each pick turns one on or off.
                PickList.Show(listRoot!, "Label", () => Picks.Labels(shell, project, label => Now().All(task => task.LabelIds.Contains(label.Id)),
                    label => ListToggleLabel(Now(), label), Now().Any(task => task.LabelIds.Count > 0), () => ListClearLabels(Now())), at, stays: true, closed: closed);
                break;
            case 'D':
                ListPickDate(at, Now, closed);
                break;
        }
    }

    private void ListPickDate(Point at, Func<List<TaskItem>> now, Action? closed)
    {
        var tasks = now();
        Picks.Day(listRoot!, at, "list-due", "Due date", tasks.Count == 1 ? tasks[0].DueDate : null, day => ListSetDue(now(), day), closed);
    }

    /// One change on several tasks: the core saves them together or not at all (`update_tasks`), and
    /// one message offers to take all of it back.
    private void ListBulk(IReadOnlyList<TaskItem> tasks, Func<TaskItem, Dictionary<string, object?>> edit, string what, Action undo)
    {
        Dictionary<string, object?> For(TaskItem task)
        {
            var one = edit(task);
            one["id"] = Model.Identifier(task);
            return one;
        }
        if (!Model.UpdateTasks(tasks.Select(For).ToList())) return;
        ListSaid($"{tasks.Count} tasks {what}", undo);
    }

    private void ListSaid(string title, Action undo) => Model.Toasts.Show(new Toast
    {
        Id = "list-bulk",
        Title = title,
        Buttons = [new ToastButton("Undo", "list-bulk-undo", undo)],
        Stays = TimeSpan.FromSeconds(5),
    });

    /// The same tasks with the values they had: the Undo of a change on several.
    private Action ListBack(IReadOnlyList<TaskItem> tasks, Func<TaskItem, Dictionary<string, object?>> was) => () =>
        Model.UpdateTasks(tasks.Select(task =>
        {
            var one = was(task);
            one["id"] = Model.Identifier(task);
            return one;
        }).ToList());

    private void ListSetStatus(IReadOnlyList<TaskItem> tasks, Lane lane)
    {
        tasks = tasks.Where(task => task.LaneId != lane.Id).ToList();
        if (tasks.Count == 0) return;
        if (tasks.Count == 1)
        {
            board.MoveWithUndo(tasks[0], lane, 0);
            return;
        }
        var places = tasks.Select(task => (task.Id, task.LaneId,
            Model.Lanes.FirstOrDefault(other => other.Id == task.LaneId) is { } from ? Math.Max(0, Model.TasksIn(from).ToList().FindIndex(item => item.Id == task.Id)) : 0)).ToList();
        ListBulk(tasks, _ => new() { ["status"] = lane.Name }, $"moved to {lane.Name}", () => Model.RestorePlaces(places));
    }

    private void ListSetPriority(IReadOnlyList<TaskItem> tasks, Priority value)
    {
        static string Word(Priority priority) => priority.ToString().ToLowerInvariant();
        tasks = tasks.Where(task => task.Priority != value).ToList();
        if (tasks.Count == 1) Model.SetPriority(value, tasks[0]);
        else if (tasks.Count > 1)
            ListBulk(tasks, _ => new() { ["priority"] = Word(value) }, $"set to {value.Title()}", ListBack(tasks, task => new() { ["priority"] = Word(task.Priority) }));
    }

    private void ListSetModule(IReadOnlyList<TaskItem> tasks, Module? module)
    {
        tasks = tasks.Where(task => task.ModuleId != module?.Id).ToList();
        if (tasks.Count == 1) Model.Save(tasks[0] with { ModuleId = module?.Id });
        else if (tasks.Count > 1)
            ListBulk(tasks, _ => new() { ["module"] = module?.Name ?? "" }, module is null ? "taken out of their module" : $"put in {module.Name}",
                ListBack(tasks, task => new() { ["module"] = Model.ModuleOf(task)?.Name ?? "" }));
    }

    private void ListClearLabels(IReadOnlyList<TaskItem> tasks)
    {
        tasks = tasks.Where(task => task.LabelIds.Count > 0).ToList();
        if (tasks.Count == 1) Model.SetLabels(tasks[0], []);
        else if (tasks.Count > 1)
            ListBulk(tasks, _ => new() { ["labels"] = Array.Empty<string>() }, "without a label",
                ListBack(tasks, task => new() { ["labels"] = Model.LabelsOf(task).Select(item => item.Name).ToArray() }));
    }

    /// On every one of them when one is without it; off every one when they all have it.
    private void ListToggleLabel(IReadOnlyList<TaskItem> tasks, TaskLabel label)
    {
        if (tasks.Count == 1)
        {
            Model.ToggleLabel(label, tasks[0]);
            return;
        }
        var all = tasks.All(task => task.LabelIds.Contains(label.Id));
        var names = new[] { label.Name };
        ListBulk(tasks, _ => new() { [all ? "remove_labels" : "add_labels"] = names }, all ? $"no longer {label.Name}" : $"labeled {label.Name}",
            ListBack(tasks, task => new() { ["labels"] = Model.LabelsOf(task).Select(item => item.Name).ToArray() }));
    }

    private void ListSetDue(IReadOnlyList<TaskItem> tasks, string? day)
    {
        tasks = tasks.Where(task => task.DueDate != day).ToList();
        if (tasks.Count == 1) Model.Save(tasks[0] with { DueDate = day });
        else if (tasks.Count > 1)
            ListBulk(tasks, _ => new() { ["due"] = day ?? "" }, day is null ? "without a due date" : $"due {Day.Label(day)}",
                ListBack(tasks, task => new() { ["due"] = task.DueDate ?? "" }));
    }

    private void ListArchiveChosen()
    {
        var ids = ListChosenIds();
        if (ids.Count == 0 || !Model.SetTasksArchived(ids, true)) return;
        listChosen.Clear();
        ListSaid(ids.Count == 1 ? "1 task archived" : $"{ids.Count} tasks archived", () => Model.SetTasksArchived(ids, false));
    }

    /// The tick, or Ctrl+Return: the ring turns to done, the row fades, and 400 ms later the task is in Done.
    private void ListFinish(TaskItem task)
    {
        if (task.Status == TaskStatus.Done || listFinishing.Contains(task.Id)) return;
        if (Model.Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Done) is not { } done) return;
        listFinishing.Add(task.Id);
        ListRefresh();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Motion.Moves ? 400 : 1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            listFinishing.Remove(task.Id);
            // The keyboard goes on to the next row of the group, or the one before the last.
            // Once the row is gone: the repeater puts the keyboard on the page's first line as it goes.
            if (ListFocusedKey() == task.Id && ListIndexOf(entry => entry.Key == task.Id) is var at and >= 0)
            {
                var next = listSource[at + 1 < listSource.Count && listSource[at + 1].Kind == ListKind.Row ? at + 1 : at - 1].Key;
                listRoot!.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    listScroll.UpdateLayout();
                    if (ListIndexOf(entry => entry.Key == next) is >= 0 and var there) ListFocusAt(there);
                });
            }
            if (Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now && now.Status != TaskStatus.Done) board.MoveWithUndo(now, done, 0, tick: false);
            else ListRefresh();
        };
        timer.Start();
    }

    // ── Keyboard ────────────────────────────────────────────────────────────────────────────────

    private IListItem? ListItemAt(object? source)
    {
        for (var at = source as DependencyObject; at is not null && !ReferenceEquals(at, listRepeater); at = VisualTreeHelper.GetParent(at))
        {
            if (at is IListItem item) return item;
        }
        return null;
    }

    private string? ListFocusedKey() =>
        listRoot?.XamlRoot is { } xamlRoot && ListItemAt(FocusManager.GetFocusedElement(xamlRoot)) is { Entry: { } entry } ? entry.Key : null;

    private void ListKey(object sender, KeyRoutedEventArgs e)
    {
        // Typing in New task is the field's own. The letter keys below are for a row.
        if (e.OriginalSource is TextBox) return;
        if (e.Key == VirtualKey.Escape && listDrag is { Active: true })
        {
            ListDragEnd(drop: false);
            e.Handled = true;
            return;
        }
        if (ListItemAt(e.OriginalSource) is not { Entry: { } entry } item) return;
        var index = listSource.IndexOf(entry);
        if (index < 0) return;
        var (ctrl, shift, alt) = (ListHeld(VirtualKey.Control), ListHeld(VirtualKey.Shift), ListHeld(VirtualKey.Menu));
        var task = entry.Kind == ListKind.Row ? entry.Task : null;
        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Down when !ctrl && !alt:
            case VirtualKey.Up when !ctrl && !alt:
                var step = e.Key == VirtualKey.Down ? 1 : -1;
                for (var at = index + step; at >= 0 && at < listSource.Count; at += step)
                {
                    if (listSource[at].Kind == ListKind.Empty) continue;
                    ListFocusAt(at);
                    break;
                }
                break;
            case VirtualKey.Left when entry.Lane is { } lane && !ListFolded(lane):
                // On a row the keyboard goes to the band it folds under.
                ListFold(lane, true);
                if (ListIndexOf(other => other.Kind == ListKind.Band && other.Lane?.Id == lane.Id) is >= 0 and var band) ListFocusAt(band);
                break;
            case VirtualKey.Right when entry.Kind == ListKind.Band && entry.Folded:
                ListFold(entry.Lane!, false);
                break;
            case VirtualKey.Space when task is not null:
                ListChoose(task, shift);
                break;
            case VirtualKey.Enter when task is not null && ctrl:
                ListFinish(task);
                break;
            case VirtualKey.Delete when task is not null:
                Model.RequestDelete(task);
                break;
            case VirtualKey.S or VirtualKey.P or VirtualKey.L or VirtualKey.M or VirtualKey.D when task is not null && !ctrl && !alt && !shift && item is ListRowView row:
                var key = entry.Key;
                ListPick((char)('A' + (e.Key - VirtualKey.A)), ListUnder(row.Ring), ListAbout(task), () =>
                {
                    // The keyboard goes back to the row the list was opened from.
                    if (ListIndexOf(other => other.Key == key) is >= 0 and var back) ListFocusAt(back);
                });
                break;
            default:
                handled = false;
                break;
        }
        e.Handled = handled;
    }

    private void ListFocusAt(int index)
    {
        ListKeepInView(index);
        if (listRepeater.TryGetElement(index) is IListItem { Target: { } target })
        {
            target.Focus(FocusState.Keyboard);
            return;
        }
        // Not in view yet: the page scrolls there first, and the row is made by the layout that follows.
        listRoot!.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            listScroll.UpdateLayout();
            if (index < listSource.Count && listRepeater.TryGetElement(index) is IListItem { Target: { } late }) late.Focus(FocusState.Keyboard);
        });
    }

    private void ListKeepInView(int index)
    {
        if (index < 0 || index >= listSource.Count) return;
        var top = listStack.Top(index) + ListTop;
        var bottom = top + ListHeight(listSource[index]);
        var view = listScroll.VerticalOffset;
        // A row is not left under the band at the top, or under the bar of a selection.
        var head = listSource[index].Kind == ListKind.Band ? 0 : ListBandSlot;
        var foot = listBar.Visibility == Visibility.Visible ? 64 : 8;
        if (top - head < view) listScroll.ChangeView(null, Math.Max(0, top - head), null, true);
        else if (bottom + foot > view + listScroll.ViewportHeight) listScroll.ChangeView(null, bottom + foot - listScroll.ViewportHeight, null, true);
    }

    // ── Dragging a row ──────────────────────────────────────────────────────────────────────────

    private void ListPress(ListRowView row, PointerRoutedEventArgs e)
    {
        if (row.Entry?.Task is not { } task || e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Touch) return;
        if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
        listDrag = new ListDrag { Row = row, Task = task, From = e.GetCurrentPoint(listOverlay).Position };
    }

    private void ListDragMove(ListRowView row, PointerRoutedEventArgs e)
    {
        if (listDrag is not { } drag || !ReferenceEquals(drag.Row, row)) return;
        var at = e.GetCurrentPoint(listOverlay).Position;
        if (!drag.Active)
        {
            // A press that ended somewhere else is not a drag when the pointer comes back.
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            {
                listDrag = null;
                return;
            }
            if (Math.Abs(at.X - drag.From.X) < 5 && Math.Abs(at.Y - drag.From.Y) < 5) return;
            if (!row.CapturePointer(e.Pointer))
            {
                listDrag = null;
                return;
            }
            drag.Active = true;
            row.Opacity = 0.35;
            var title = Ui.Text(drag.Task.Title, 13, FontWeights.Medium);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            listGhost = new Border
            {
                Child = Ui.Row(10, Ui.Small(Model.Identifier(drag.Task)), title),
                Background = Ui.Raised,
                BorderBrush = Ui.StrongLine,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 0, 12, 0),
                Height = ListRowHeight,
                MaxWidth = 420,
                Shadow = new ThemeShadow(),
            };
            listOverlay.Children.Add(listGhost);
        }
        if (listGhost is not null) listGhost.Translation = new Vector3((float)at.X + 12, (float)(at.Y - ListRowHeight / 2), 24);

        // Near the top or the bottom edge the page scrolls under the pointer.
        // ponytail: it scrolls only while the pointer moves; a timer if holding still at the edge is missed.
        if (at.Y < 40) listScroll.ChangeView(null, Math.Max(0, listScroll.VerticalOffset - 16), null, true);
        else if (at.Y > listScroll.ViewportHeight - 40) listScroll.ChangeView(null, listScroll.VerticalOffset + 16, null, true);

        var y = at.Y + listScroll.VerticalOffset - ListTop;
        var index = Math.Clamp(listStack.IndexAt(y), 0, Math.Max(0, listSource.Count - 1));
        var entry = listSource.Count == 0 ? null : listSource[index];
        double? line = null;
        (drag.Lane, drag.Slot) = (null, 0);
        if (entry?.Lane is { } lane)
        {
            var band = listStack.BandAt(y);
            switch (entry.Kind)
            {
                case ListKind.Band:
                    // On a band, folded or not: the top of its lane.
                    (drag.Lane, drag.Slot, line) = (lane, 0, listStack.Top(index) + ListBandSlot);
                    break;
                case ListKind.Row:
                    var after = y > listStack.Top(index) + ListRowHeight / 2;
                    (drag.Lane, drag.Slot, line) = (lane, index - band - 1 + (after ? 1 : 0), listStack.Top(index) + (after ? ListRowHeight : 0));
                    break;
                case ListKind.Add:
                    (drag.Lane, drag.Slot, line) = (lane, index - band - 1, listStack.Top(index));
                    break;
            }
        }
        if (line is { } where)
        {
            listDropLine.Width = Math.Max(0, listScroll.ActualWidth - 48);
            listDropLine.Translation = new Vector3(24, (float)(where + ListTop - listScroll.VerticalOffset - 1), 0);
            listDropLine.Visibility = Visibility.Visible;
        }
        else listDropLine.Visibility = Visibility.Collapsed;
    }

    private void ListDragEnd(bool drop)
    {
        if (listDrag is not { } drag) return;
        listDrag = null;
        if (!drag.Active) return;
        drag.Row.ReleasePointerCaptures();
        drag.Row.Opacity = 1;
        listDropLine.Visibility = Visibility.Collapsed;
        if (listGhost is not null) listOverlay.Children.Remove(listGhost);
        listGhost = null;
        if (!drop || drag.Lane is not { } lane || Model.Tasks.FirstOrDefault(task => task.Id == drag.Task.Id) is not { } task) return;

        // The slot counts the rows the list shows; the lane may hold more (a filter, older Done tasks).
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        var shown = Model.VisibleTasks(lane, cutoff);
        var all = Model.TasksIn(lane).ToList();
        var target = shown.Count == 0 ? 0
            : drag.Slot < shown.Count ? all.FindIndex(item => item.Id == shown[drag.Slot].Id)
            : all.FindIndex(item => item.Id == shown[^1].Id) + 1;
        var from = all.FindIndex(item => item.Id == task.Id);
        // Taking it out of its own lane moves what is under it up by one.
        if (from >= 0 && from < target) target--;
        if (task.LaneId == lane.Id && from == target) return;
        board.MoveWithUndo(task, lane, Math.Max(0, target), tick: false);
    }

    // ── The layout ──────────────────────────────────────────────────────────────────────────────

    /// Lines of known heights, one under the other: where a line is comes from a sum, so the scroll
    /// bar's length is right from the start and a far jump lands where it should.
    private sealed class ListStack : VirtualizingLayout
    {
        public IReadOnlyList<ListEntry> Source = Array.Empty<ListEntry>();
        public Func<ListEntry, double> HeightOf = _ => 40;
        public Func<UIElement, bool> InUse = _ => true;
        private double[] tops = { 0 };
        private readonly List<int> bands = new();
        private bool stale = true;
        private int first, last = -1;
        /// The elements of the last pass.
        private readonly List<UIElement> held = new();

        public void Changed()
        {
            stale = true;
            InvalidateMeasure();
        }

        private void Fix()
        {
            if (!stale) return;
            stale = false;
            tops = new double[Source.Count + 1];
            bands.Clear();
            for (var index = 0; index < Source.Count; index++)
            {
                if (Source[index].Kind == ListKind.Band) bands.Add(index);
                tops[index + 1] = tops[index] + HeightOf(Source[index]);
            }
        }

        public double Top(int index)
        {
            Fix();
            return tops[Math.Clamp(index, 0, tops.Length - 1)];
        }

        /// The line at `y`: the last one that begins at or above it.
        public int IndexAt(double y)
        {
            Fix();
            var (low, high) = (0, tops.Length - 2);
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (tops[middle] <= y) low = middle;
                else high = middle - 1;
            }
            return Math.Max(0, low);
        }

        /// The band of the group at `y`, or -1 above the first.
        public int BandAt(double y)
        {
            var index = IndexAt(y);
            var at = bands.BinarySearch(index);
            if (at < 0) at = ~at - 1;
            return at < 0 ? -1 : bands[at];
        }

        public int NextBand(int band)
        {
            Fix();
            var at = bands.BinarySearch(band);
            return at >= 0 && at + 1 < bands.Count ? bands[at + 1] : -1;
        }

        protected override void OnItemsChangedCore(VirtualizingLayoutContext context, object source, NotifyCollectionChangedEventArgs args)
        {
            stale = true;
            // Another list: the repeater leaves it to the layout to give the old list's elements back.
            // Kept, they would stand for the lines that now have their places.
            if (args.Action == NotifyCollectionChangedAction.Reset)
            {
                // One a change before this took out is back already.
                foreach (var element in held.Where(InUse)) context.RecycleElement(element);
                held.Clear();
            }
            base.OnItemsChangedCore(context, source, args);
        }

        protected override Size MeasureOverride(VirtualizingLayoutContext context, Size availableSize)
        {
            Fix();
            var count = Math.Min(context.ItemCount, tops.Length - 1);
            var rect = context.RealizationRect;
            var width = double.IsInfinity(availableSize.Width) ? rect.Width : availableSize.Width;
            (first, last) = count == 0 ? (0, -1) : (IndexAt(rect.Top), Math.Min(count - 1, IndexAt(rect.Bottom)));
            held.Clear();
            for (var index = first; index <= last; index++)
            {
                var element = context.GetOrCreateElementAt(index);
                element.Measure(new Size(width, tops[index + 1] - tops[index]));
                held.Add(element);
            }
            return new Size(width, tops[count]);
        }

        protected override Size ArrangeOverride(VirtualizingLayoutContext context, Size finalSize)
        {
            var count = Math.Min(context.ItemCount, tops.Length - 1);
            for (var index = first; index <= last && index < count; index++)
                context.GetOrCreateElementAt(index).Arrange(new Rect(0, tops[index], finalSize.Width, tops[index + 1] - tops[index]));
            return finalSize;
        }
    }

    /// Hands the repeater an element for a line: one that left the view where there is one, a new
    /// one where not. Rows, bands, and the add line each have their own pool.
    private sealed class ListFactory(ProjectView view) : IElementFactory
    {
        private readonly Stack<ListRowView> rows = new();
        private readonly Stack<ListBandView> bands = new();
        private readonly Stack<ListAddView> adds = new();
        private ListNote? empty, showDone;
        /// The elements that show a line now.
        public readonly HashSet<IListItem> Live = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var entry = (ListEntry)args.Data;
            IListItem item = entry.Kind switch
            {
                ListKind.Row => rows.Count > 0 ? rows.Pop() : new ListRowView(view),
                ListKind.Band => bands.Count > 0 ? bands.Pop() : new ListBandView(view, sticky: false),
                ListKind.Add => adds.Count > 0 ? adds.Pop() : new ListAddView(view),
                ListKind.ShowDone => showDone ??= new ListNote(view),
                _ => empty ??= new ListNote(view),
            };
            item.Fill(entry);
            Live.Add(item);
            return (UIElement)item;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            // It lands where the repeater parks it at once, not in a glide across the page.
            Motion.HoldRoom(args.Element);
            if (args.Element is not IListItem item) return;
            Live.Remove(item);
            item.Rest();
            switch (item)
            {
                case ListRowView row: rows.Push(row); break;
                case ListBandView band: bands.Push(band); break;
                case ListAddView add: adds.Push(add); break;
            }
        }
    }

    // ── A group's band ──────────────────────────────────────────────────────────────────────────

    private sealed class ListBandView : Grid, IListItem
    {
        private readonly ProjectView view;
        private readonly bool sticky;
        private readonly Button fold, add;
        private readonly FrameworkElement chevron;
        private readonly Border ring = new() { Width = 16, Height = 16 };
        private readonly TextBlock name, count;
        private string stamp = "";
        private string? ringKey, laneId;
        private bool? folded;

        public ListEntry? Entry { get; private set; }
        public Control? Target => fold;

        public ListBandView(ProjectView view, bool sticky)
        {
            (this.view, this.sticky) = (view, sticky);
            Height = ListBandSlot;
            Padding = new Thickness(8, ListGap, 8, 0);
            chevron = Ui.Icon(LineIcon.ChevronRight, 12, Ui.TextSecondary);
            (chevron.Width, chevron.Height) = (12, 12);
            name = Ui.BodyStrong("");
            count = Ui.Small("");
            fold = new Button
            {
                Content = Ui.Row(8, chevron, ring, name, count),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 0, 10, 0),
                Height = ListBandHeight,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(6),
            };
            fold.Click += (_, _) =>
            {
                if (Entry is { Lane: { } lane } entry) view.ListFold(lane, !entry.Folded);
            };
            add = Ui.IconButton(LineIcon.Plus, "New task", () =>
            {
                if (Entry?.Lane is { } lane) view.StartListAdd(lane);
            });
            add.IsTabStop = false;
            add.Margin = new Thickness(0, 0, 4, 0);
            Children.Add(new Border
            {
                Height = ListBandHeight,
                Background = Ui.Sunk,
                CornerRadius = new CornerRadius(6),
                Child = Ui.Columns("*,auto", fold, add),
            });
            // The band at the top repeats one in the list: a screen reader is told of that one only.
            if (sticky) AutomationProperties.SetAccessibilityView(this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        }

        public void Fill(ListEntry entry)
        {
            var now = view.ListStamp(entry);
            if (ReferenceEquals(Entry, entry) && now == stamp) return;
            (Entry, stamp) = (entry, now);
            Visibility = Visibility.Visible;
            var lane = entry.Lane!;
            name.Text = lane.Name;
            name.Foreground = entry.Folded ? Ui.TextSecondary : Ui.TextPrimary;
            count.Text = entry.Count.ToString(CultureInfo.InvariantCulture);
            var key = $"{lane.Id}|{lane.Status}";
            if (key != ringKey)
            {
                ringKey = key;
                ring.Child = Parts.LaneIcon(view.Model, lane);
            }
            // The chevron turns when this lane is folded or opened; handed another lane, it is just set.
            if (folded != entry.Folded || laneId != lane.Id)
                Motion.Turn(chevron, entry.Folded ? 0 : 90, laneId == lane.Id && folded is not null ? 160 : 1);
            (folded, laneId) = (entry.Folded, lane.Id);
            var tasks = entry.Count == 1 ? "1 task" : $"{entry.Count} tasks";
            ToolTipService.SetToolTip(fold, entry.Folded ? $"Unfold {lane.Name}" : $"Fold {lane.Name}");
            ToolTipService.SetToolTip(add, $"New task in {lane.Name}");
            if (sticky) return;
            this.Id($"list-lane-{lane.Name}", lane.Name);
            fold.Id(entry.Folded ? $"list-lane-collapsed-{lane.Name}" : $"list-collapse-{lane.Name}",
                entry.Folded ? $"Unfold {lane.Name}, {tasks}" : $"Fold {lane.Name}, {tasks}");
            add.Id($"list-add-{lane.Name}", $"New task in {lane.Name}");
        }

        public void Rest()
        {
            Entry = null;
            // Out of the view it is out of the tree a test or a screen reader walks, too.
            Visibility = Visibility.Collapsed;
        }
    }

    // ── A task's row ────────────────────────────────────────────────────────────────────────────

    private sealed class ListRowView : Grid, IListItem
    {
        private readonly ProjectView view;
        private readonly Button check, open, finish, more;
        private readonly Border box = new() { Width = 15, Height = 15, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.4) };
        private readonly Border ringHost = new() { Width = 16, Height = 16 };
        private readonly TextBlock id, title, agentName, labelName, module, date;
        private readonly Microsoft.UI.Xaml.Shapes.Ellipse agentDot = new() { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        private readonly Microsoft.UI.Xaml.Shapes.Ellipse labelDot = new() { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center };
        private readonly StackPanel agent, actions;
        private readonly Border priorityHost = new() { Height = 16 };
        /// The values of a row: each opens its list there, and the rest of the row opens the panel.
        private readonly Button labelValue, moduleValue, priorityValue, dateValue;
        private string stamp = "";
        private string? ringKey, priorityKey;
        private bool hovered, within, selected, chosen, ticking, live, labelEmpty, moduleEmpty, dateEmpty;

        public readonly Button Ring;
        public ListEntry? Entry { get; private set; }
        public Control? Target => open;

        public ListRowView(ProjectView view)
        {
            this.view = view;
            Height = view.ListRowHeight;
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(14, 0, 16, 0);
            ColumnSpacing = 10;
            Background = Ui.Transparent;
            foreach (var width in new[] { new GridLength(20), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
                ColumnDefinitions.Add(new ColumnDefinition { Width = width });

            Button Bare(UIElement content, Action click)
            {
                var button = new Button
                {
                    Content = content,
                    Padding = new Thickness(0),
                    MinWidth = 0,
                    MinHeight = 0,
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    // The arrows move between rows; the keys S, P, L, M, D and the menu reach what these do.
                    IsTabStop = false,
                };
                button.Click += (_, _) => click();
                return button;
            }

            box.Child = Ui.Icon(LineIcon.Check, 10, Ui.PageBackground);
            check = Bare(box, () =>
            {
                if (Task is { } task) view.ListChoose(task, MainWindow.ShiftIsDown());
            });
            (check.Width, check.Height) = (20, 20);
            Children.Add(check);

            Ring = Bare(ringHost, () =>
            {
                if (Task is { } task) view.ListPick('S', view.ListUnder(Ring!), view.ListAbout(task), null);
            });
            (Ring.Width, Ring.Height) = (20, 20);
            SetColumn(Ring, 1);
            Children.Add(Ring);

            id = Ui.Small("");
            id.Margin = new Thickness(0, 0, 10, 0);
            id.VerticalAlignment = VerticalAlignment.Center;
            title = Ui.Text("", 13.5, FontWeights.Medium);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.VerticalAlignment = VerticalAlignment.Center;
            open = new Button
            {
                Content = Ui.Columns("auto,*", id, title),
                Padding = new Thickness(0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            // The row shows the hover, not the button inside it.
            open.Resources["ButtonBackgroundPointerOver"] = Ui.Transparent;
            open.Resources["ButtonBackgroundPressed"] = Ui.Transparent;
            open.Click += (_, _) => Activate();
            SetColumn(open, 2);
            Children.Add(open);

            // Finish and the menu lie over the end of the title while the pointer or the keyboard is on the row.
            finish = Ui.IconButton(LineIcon.Check, "Finish", () =>
            {
                if (Task is { } task) view.ListFinish(task);
            }, "Ctrl Enter");
            more = Ui.IconButton(LineIcon.More, "More", () => { });
            more.Flyout = Parts.TaskMenu(view.shell, () => Task!);
            finish.IsTabStop = more.IsTabStop = false;
            actions = Ui.Row(2, finish, more);
            actions.HorizontalAlignment = HorizontalAlignment.Right;
            actions.VerticalAlignment = VerticalAlignment.Center;
            actions.Padding = new Thickness(6, 0, 0, 0);
            actions.Visibility = Visibility.Collapsed;
            SetColumn(actions, 2);
            Children.Add(actions);

            agentName = Ui.Small("");
            agent = Ui.Row(7, agentDot, agentName);
            labelName = Ui.Small("", Ui.TextSecondary);
            labelName.TextTrimming = TextTrimming.CharacterEllipsis;
            module = Ui.Small("", Ui.TextSecondary);
            module.TextTrimming = TextTrimming.CharacterEllipsis;
            date = Ui.Small("");
            // A value and the 6 px beside it that show its hover: the texts stand where they would without it.
            Button Value(double width, UIElement content, char what, HorizontalAlignment side)
            {
                Button button = null!;
                button = Bare(content, () =>
                {
                    if (Task is { } task) view.ListPick(what, view.ListUnder(button), view.ListAbout(task), null);
                });
                (button.Width, button.Height, button.Padding, button.Margin) = (width + 12, 24, new Thickness(6, 0, 6, 0), new Thickness(-6, 0, -6, 0));
                (button.HorizontalContentAlignment, button.CornerRadius) = (side, new CornerRadius(5));
                button.Resources["ButtonBackgroundPointerOver"] = button.Resources["ButtonBackgroundPressed"] = Ui.Selected;
                return button;
            }
            labelValue = Value(78, Ui.Columns("auto,*", labelDot.Margin(0, 0, 5, 0), labelName), 'L', HorizontalAlignment.Left);
            moduleValue = Value(66, module, 'M', HorizontalAlignment.Left);
            priorityValue = Value(20, priorityHost, 'P', HorizontalAlignment.Left);
            dateValue = Value(50, date, 'D', HorizontalAlignment.Right);
            var facts = Ui.Row(10, agent, labelValue, moduleValue, priorityValue, dateValue);
            facts.VerticalAlignment = VerticalAlignment.Center;
            SetColumn(facts, 3);
            Children.Add(facts);

            this.Hand();
            PointerEntered += (_, _) => Dress(hovered = true, within);
            PointerExited += (_, _) => Dress(hovered = false, within);
            GotFocus += (_, _) => Dress(hovered, within = true);
            LostFocus += (_, _) => Dress(hovered, within = false);
            // A press on the title is the button's own: these still hear of it, for the drag.
            AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
            {
                if (TaskChips.ButtonAt(e.OriginalSource, this) is { } button && !ReferenceEquals(button, open)) return;
                view.ListPress(this, e);
            }), true);
            AddHandler(PointerMovedEvent, new PointerEventHandler((_, e) => view.ListDragMove(this, e)), true);
            AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => view.ListDragEnd(drop: true)), true);
            PointerCaptureLost += (_, e) =>
            {
                // The title's button gives the pointer up as the row takes it: that is not the drag's end.
                if (PointerCaptures?.Any(held => held.PointerId == e.Pointer.PointerId) == true) return;
                view.ListDragEnd(drop: false);
            };
            // A tap on the ring, the box, or the menu is that button's own; anywhere else is the row's.
            Tapped += (_, e) =>
            {
                if (TaskChips.ButtonAt(e.OriginalSource, this) is null) Activate();
            };
            DoubleTapped += (_, e) =>
            {
                var button = TaskChips.ButtonAt(e.OriginalSource, this);
                if ((button is null || ReferenceEquals(button, open)) && Task is { } task) view.Model.OpenTaskPage(task);
            };
            ContextFlyout = Parts.TaskMenu(view.shell, () => Task!);
        }

        private TaskItem? Task => Entry?.Task;

        /// A click, or Return: with Shift every row from the last chosen one to this, with Ctrl this one more, else the panel.
        private void Activate()
        {
            // Ctrl and Return finish the row, and its button hears them too.
            if (Task is not { } task || view.listFinishing.Contains(task.Id)) return;
            if (MainWindow.ShiftIsDown()) view.ListChoose(task, range: true);
            else if (ListHeld(VirtualKey.Control)) view.ListChoose(task, range: false);
            else
            {
                view.listAnchorId = task.Id;
                view.Model.SelectedTaskId = task.Id;
            }
        }

        private void Dress(bool hover, bool focus)
        {
            Background = chosen ? Ui.AccentWash : selected ? Ui.Selected : hover ? Ui.Hover : Ui.Transparent;
            box.BorderBrush = chosen ? Ui.Accent : hover || focus ? Ui.TextTertiary : Ui.StrongLine;
            // What isn't set says its name with the pointer or the keyboard on the row.
            var offers = hover || focus;
            if (labelEmpty) labelName.Opacity = offers ? 1 : 0;
            if (moduleEmpty) module.Opacity = offers ? 1 : 0;
            if (dateEmpty) date.Opacity = offers ? 1 : 0;
            actions.Visibility = hover || focus ? Visibility.Visible : Visibility.Collapsed;
            actions.Background = chosen ? Ui.AccentWash : selected ? Ui.Selected : hover ? Ui.Hover : Ui.PageBackground;
        }

        public void Fill(ListEntry entry)
        {
            var now = view.ListStamp(entry);
            if (ReferenceEquals(Entry, entry) && now == stamp) return;
            (Entry, stamp) = (entry, now);
            Visibility = Visibility.Visible;
            var (model, settings) = (view.Model, view.Settings);
            var task = entry.Task!;
            var lane = entry.Lane!;
            var key = model.Identifier(task);
            var done = task.Status == TaskStatus.Done;
            var finishing = view.listFinishing.Contains(task.Id);
            (selected, chosen) = (model.SelectedTaskId == task.Id, view.listChosen.Contains(task.Id));

            id.Text = key;
            id.Width = view.listIdWidth;
            id.Visibility = settings.Bool(SettingKey.ShowTaskId) ? Visibility.Visible : Visibility.Collapsed;
            title.Text = task.Title;
            title.FontWeight = done ? FontWeights.Normal : FontWeights.Medium;
            title.Foreground = done || finishing ? Ui.TextSecondary : Ui.TextPrimary;
            box.Background = chosen ? Ui.Accent : Ui.Transparent;
            box.Child.Opacity = chosen ? 1 : 0;

            var ring = $"{lane.Id}|{lane.Status}";
            if (ring != ringKey)
            {
                ringKey = ring;
                ringHost.Child = Parts.LaneIcon(model, lane);
            }
            if (finishing && !ticking) Motion.Tick(ringHost, Theme.Done.Color, Theme.Page.Color);
            else if (!finishing && ticking) Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(ringHost, null);
            ticking = finishing;
            finish.Visibility = done || finishing ? Visibility.Collapsed : Visibility.Visible;

            // Who is working on it: the dot always, the name while there is room.
            var held = settings.Bool(SettingKey.ShowAgents) && task.AgentSession.Holds();
            var blocked = task.AgentSession == AgentSession.Blocked;
            agent.Visibility = held ? Visibility.Visible : Visibility.Collapsed;
            if (held)
            {
                var ink = blocked ? Ui.Today : Ui.Accent;
                agentDot.Fill = ink;
                agentName.Foreground = ink;
                agentName.Text = string.IsNullOrEmpty(task.Agent) ? "agent" : task.Agent;
                agentName.Visibility = view.listTier >= 3 ? Visibility.Collapsed : Visibility.Visible;
            }
            if ((held && !blocked) != live)
            {
                live = held && !blocked;
                if (live) Motion.Live(agentDot);
                else Motion.StopLive(agentDot);
            }

            // The columns keep their widths with nothing in them, so the ones after them line up.
            var labels = model.LabelsOf(task);
            (labelEmpty, moduleEmpty, dateEmpty) = (labels.Count == 0, model.ModuleOf(task) is null, task.DueDate is null);
            (labelName.Opacity, module.Opacity, date.Opacity) = (1, 1, 1);
            labelValue.Visibility = settings.Bool(SettingKey.ShowLabels) && view.listTier < 2 ? Visibility.Visible : Visibility.Collapsed;
            labelDot.Visibility = labels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (labels.Count > 0) labelDot.Fill = Ui.Solid(Theme.Label(labels[0].Color));
            labelName.Foreground = labelEmpty ? Ui.TextTertiary : Ui.TextSecondary;
            labelName.Text = labelEmpty ? "Label" : labels.Count > 1 ? $"{labels[0].Name} +{labels.Count - 1}" : labels[0].Name;
            ToolTipService.SetToolTip(labelValue, labels.Count > 1 ? string.Join(", ", labels.Select(item => item.Name)) : null);
            moduleValue.Visibility = settings.Bool(SettingKey.ShowModule) && view.listTier < 1 ? Visibility.Visible : Visibility.Collapsed;
            module.Text = model.ModuleOf(task)?.Name ?? "Module";
            module.Foreground = moduleEmpty ? Ui.TextTertiary : Ui.TextSecondary;
            priorityValue.Visibility = settings.Bool(SettingKey.ShowPriority) ? Visibility.Visible : Visibility.Collapsed;
            var rank = $"{task.Priority}|{done}";
            if (rank != priorityKey)
            {
                priorityKey = rank;
                priorityHost.Child = Parts.PriorityIcon(task.Priority, 14, done);
            }
            var late = !done && task.DueDate is { } due && Day.IsOverdue(due);
            var today = !done && task.DueDate == Day.Today;
            dateValue.Visibility = settings.Bool(SettingKey.ShowDueDate) ? Visibility.Visible : Visibility.Collapsed;
            date.Text = task.DueDate is not { } day ? "Date"
                : day == Day.Today ? "Today"
                : Day.Date(day) is { } on ? on.ToString("MMM d", CultureInfo.CurrentCulture) : day;
            date.Foreground = late ? Ui.Late : today ? Ui.Today : Ui.TextTertiary;
            date.FontWeight = late || today ? FontWeights.SemiBold : FontWeights.Normal;
            ToolTipService.SetToolTip(dateValue, task.DueDate is null ? null : Day.Range(task.StartDate, task.DueDate));

            // What a screen reader says: `WEB-4, Fix the HTTPS redirect loop, To Do, Urgent, due Dec 20, late`.
            var said = new List<string> { key, task.Title, lane.Name };
            if (task.Priority != Priority.None) said.Add(task.Priority.Title());
            if (task.DueDate is not null) said.Add(late ? $"due {date.Text}, late" : $"due {date.Text}");
            if (task.AgentSession.Holds()) said.Add(blocked ? $"{task.Agent} needs you" : $"{task.Agent} is working");
            if (chosen) said.Add("chosen");
            this.Id($"row-{key}", task.Title);
            open.Id($"row-open-{key}", string.Join(", ", said));
            check.Id($"row-check-{key}", chosen ? $"Don't choose {key}" : $"Choose {key}");
            labelValue.Id($"row-label-{key}", $"Label of {key}: {(labelEmpty ? "none" : string.Join(", ", labels.Select(item => item.Name)))}");
            moduleValue.Id($"row-module-{key}", $"Module of {key}: {(moduleEmpty ? "none" : module.Text)}");
            priorityValue.Id($"row-priority-{key}", $"Priority of {key}: {task.Priority.Title()}");
            dateValue.Id($"row-date-{key}", $"Due date of {key}: {(dateEmpty ? "none" : date.Text)}");
            Ring.Id($"row-status-{key}", $"Status of {key}: {lane.Name}");
            finish.Id($"row-done-{key}", $"Finish {key}");
            more.Id($"row-menu-{key}", $"More for {key}");
            Dress(hovered, within);
        }

        public void Rest()
        {
            Entry = null;
            if (live) Motion.StopLive(agentDot);
            if (ticking) Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(ringHost, null);
            (live, ticking, hovered, within) = (false, false, false, false);
            Opacity = 1;
            // Out of the view it is out of the tree a test or a screen reader walks, too.
            Visibility = Visibility.Collapsed;
        }
    }

    // ── The line a new task is written in ───────────────────────────────────────────────────────

    /// Opens at the top of a group, from the plus on its band: the lane's ring, the field, and what its keys do.
    private sealed class ListAddView : Grid, IListItem
    {
        private readonly ProjectView view;
        private readonly Border ring = new() { Width = 16, Height = 16 };
        private readonly Grid field = new();
        private string stamp = "";

        public ListEntry? Entry { get; private set; }
        public Control? Target => ReferenceEquals(view.listDraftIn, field) ? view.listDraft : null;

        public ListAddView(ProjectView view)
        {
            this.view = view;
            Height = view.ListRowHeight;
            Padding = new Thickness(44, 0, 16, 0);
            var keys = Ui.Small("Enter adds, Esc closes");
            keys.VerticalAlignment = VerticalAlignment.Center;
            Children.Add(Ui.Columns("auto,*,auto", ring.Margin(0, 0, 10, 0), field, keys.Margin(10, 0, 0, 0)));
        }

        public void Fill(ListEntry entry)
        {
            var now = view.ListStamp(entry);
            var lane = entry.Lane!;
            var has = ReferenceEquals(view.listDraftIn, field) && view.listDraftLaneId == lane.Id && view.listDraft is not null;
            if (ReferenceEquals(Entry, entry) && now == stamp && has) return;
            (Entry, stamp) = (entry, now);
            Visibility = Visibility.Visible;
            ring.Child = Parts.LaneIcon(view.Model, lane);
            if (has) return;
            // A field left here by an add that has ended, or by the lane this element showed before.
            field.Children.Clear();
            if (ReferenceEquals(view.listDraftIn, field)) view.listDraftIn = null;
            view.AddListQuickAdd(field, lane);
            view.listDraft!.Margin = new Thickness(0);
        }

        public void Rest()
        {
            Entry = null;
            Visibility = Visibility.Collapsed;
        }
    }

    // ── The message of an empty list, and Done hidden ───────────────────────────────────────────

    private sealed class ListNote(ProjectView view) : Grid, IListItem
    {
        private string stamp = "";
        private Button? show;

        public ListEntry? Entry { get; private set; }
        public Control? Target => show;

        public void Fill(ListEntry entry)
        {
            var now = view.ListStamp(entry);
            if (ReferenceEquals(Entry, entry) && now == stamp) return;
            (Entry, stamp) = (entry, now);
            Visibility = Visibility.Visible;
            Children.Clear();
            show = null;
            if (entry.Kind == ListKind.ShowDone)
            {
                show = new Button
                {
                    Content = Ui.Row(8, Parts.StatusIcon(TaskStatus.Done), Ui.Small($"Done hidden ({entry.Count}) · Show", Ui.TextSecondary)),
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(16, 6, 12, 6),
                    Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                }.Tip("Show Done lanes").Id("list-show-done");
                show.Click += (_, _) => view.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
                Children.Add(show);
                return;
            }
            Children.Add(States.NoTasks(view.shell).Margin(0, 48, 0, 8).Id("list-empty"));
        }

        public void Rest()
        {
            Entry = null;
            Visibility = Visibility.Collapsed;
        }
    }
}
