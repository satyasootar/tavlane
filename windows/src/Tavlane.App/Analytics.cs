using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// Insights (OB-60): one column that says whether work gets finished, what is late, and who did it,
/// in place of the Tasks page it is opened from. The core counts (`AppModel.ProjectAnalytics`), away
/// from the UI's thread; the answer is kept until the store's data or the day changes. The bar and
/// the page are kept elements, and their content is built again only when what they show differs.
/// </summary>
public sealed class InsightsPage
{
    private const double ColumnWidth = 920;
    private const double ChartHeight = 190;
    private const double TallestBar = 139;

    private readonly MainWindow shell;
    private readonly StackPanel column = new() { Spacing = 40, MaxWidth = ColumnWidth, Margin = new Thickness(24, 36, 24, 48) };
    private readonly Grid page = new();
    private Button? back, moreButton;
    private string barKey = "", drawnKey = "";
    private int revision;
    private (string Project, int Revision, string Day, bool Archived) wanted, held;
    private Analytics? answer;
    private bool showsMore, risen;

    public Grid Bar { get; } = new();
    public FrameworkElement Page => page;
    private AppModel Model => shell.Model;
    private AppSettings Settings => shell.Settings;

    public InsightsPage(MainWindow shell)
    {
        this.shell = shell;
        page.Children.Add(column);
        page.Id("analytics", "Insights");
        Model.Reloaded += () => revision++;
        page.SizeChanged += (_, e) =>
        {
            if (Model.ShowsInsights && e.PreviousSize.Width < 640 != e.NewSize.Width < 640) Draw();
        };
        foreach (var part in new FrameworkElement[] { Bar, page })
        {
            part.KeyDown += (_, e) =>
            {
                var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (e.Handled || (e.Key != VirtualKey.Escape && !(e.Key == VirtualKey.Left && alt))) return;
                e.Handled = true;
                Model.CloseInsights();
            };
        }
    }

    /// The page was just opened: the keyboard starts at Back, and the bars rise once.
    public void Focus()
    {
        risen = false;
        drawnKey = "";
        Draw();
        shell.DispatcherQueue.TryEnqueue(() => back?.Focus(FocusState.Programmatic));
    }

    public void Render(Project project)
    {
        var span = Settings.Choice(SettingKey.AnalyticsSpan, AnalyticsSpan.Week);
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        var archived = Settings.Bool(SettingKey.AnalyticsArchived);
        if (barKey != $"{look}|{span}|{archived}")
        {
            barKey = $"{look}|{span}|{archived}";
            BuildBar(span, archived);
        }
        var now = (project.Id, revision, Day.Today, archived);
        if (held.Project != project.Id) answer = null;
        if (held != now && wanted != now) Read(now);
        Draw();
    }

    private async void Read((string Project, int Revision, string Day, bool Archived) asked)
    {
        wanted = asked;
        Analytics? read = null;
        try
        {
            read = await States.Waiting(Task.Run(() => Model.ProjectAnalytics(asked.Project, asked.Archived)), shows =>
            {
                if (shows && answer is null && Model.ShowsInsights && column.Children.Count == 0)
                    column.Children.Add(States.Skeleton([64, 120], [200, 640, 640, 640], [160, 420, 360, 300]));
            });
        }
        catch (Exception error)
        {
            Model.Toasts.Show(new Toast { Id = "insights-failed", Look = ToastLook.Error, Title = "Could not read the numbers.", Details = error.Message, Stays = TimeSpan.Zero });
        }
        if (wanted != asked) return;
        // One that failed is not asked for again until something changes.
        (held, answer) = (asked, read);
        drawnKey = "";
        if (Model.ShowsInsights) Draw();
    }

    private void BuildBar(AnalyticsSpan span, bool archived)
    {
        Bar.Children.Clear();
        back = Ui.Button("Tasks", Model.CloseInsights, kind: ButtonKind.Quiet, icon: LineIcon.ChevronLeft).Tip("Back to Tasks (Esc)").Id("analytics-back", "Back to Tasks");
        var name = Ui.BodyStrong("Insights").Margin(6, 0, 0, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        var period = new Button
        {
            Content = Ui.Row(4, Ui.Text(span.Title(), 13, null, Ui.TextSecondary), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary)),
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(9, 0, 7, 0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Flyout = Ui.LazyMenu(() => Ui.Menu([.. Enum.GetValues<AnalyticsSpan>().Select(value => (MenuFlyoutItemBase)
                Ui.Radio(value.Title(), "analytics-span", value == span, () => Settings.Set(SettingKey.AnalyticsSpan, value))
                    .Id($"analytics-span-{AppSettings.RawValue(value)}")),
                Ui.Separator(),
                Ui.Toggle("Count archived tasks", archived, on => Settings.Set(SettingKey.AnalyticsArchived, on)).Id("analytics-span-archived")])),
        }.Id("analytics-span", $"Period: {span.Title()}, {(archived ? "with" : "without")} archived tasks");
        var row = Ui.Columns("auto,*,auto", back, name, period);
        row.Height = 48;
        row.Padding = new Thickness(12, 0, 16, 0);
        Bar.Children.Add(row);
    }

    private void Draw()
    {
        if (answer is not { } numbers || held.Project != Model.SelectedProject?.Id)
        {
            // The page's frame, until the numbers are read.
            if (drawnKey.Length > 0 || column.Children.Count > 0) column.Children.Clear();
            drawnKey = "";
            return;
        }
        var span = Settings.Choice(SettingKey.AnalyticsSpan, AnalyticsSpan.Week);
        var narrow = page.ActualWidth is > 0 and < 640;
        var same = $"{barKey.Split('|', 2)[0]}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{held}|{narrow}|{showsMore}";
        var key = $"{same}|{span}";
        if (key == drawnKey) return;
        // Another period only: the chart fades to it.
        var fades = drawnKey.StartsWith(same + "|", StringComparison.Ordinal);
        drawnKey = key;
        column.Children.Clear();
        column.Children.Add(Numbers(numbers));
        var periods = numbers.Periods(span);
        if (periods.Sum(period => period.Done) < 3)
        {
            column.Children.Add(Ui.Text(span == AnalyticsSpan.Week ? "Finish a few tasks and the weeks show up here." : "Finish a few tasks and the months show up here.",
                13, null, Ui.TextSecondary).Id("analytics-empty"));
            return;
        }
        var chart = Chart(periods, span, rises: !risen);
        risen = true;
        column.Children.Add(Section(span == AnalyticsSpan.Week ? "Tasks finished each week" : "Tasks finished each month", chart));
        if (fades) Motion.Reveal(chart, 0, 0, 120);
        var status = Section("Open by status", Rows("analytics-status", "Open by status", OpenByStatus(numbers), 88));
        var makers = numbers.Makers(span);
        var most = makers.Count == 0 ? 1 : makers.Max(maker => maker.Done);
        var who = Section("Who finished it", Rows("analytics-makers", "Who finished it", makers.Select(maker => new BarRow(
            $"analytics-maker-{maker.Maker.Key}", maker.Maker.Name, (double)maker.Done / most,
            maker.Maker.IsAgent ? Ui.Accent : maker.Maker.Key == "unknown" ? Ui.TextTertiary : Ui.TextSecondary,
            maker.Done.ToString(), $"{maker.Maker.Name}: {maker.Done} finished")).ToList(), 88));
        column.Children.Add(Halves(status, who, narrow, 40));
        var words = Ui.Row(6, Ui.Text(showsMore ? "Show less" : "Show priority, label, module and type", 13, null, Ui.TextSecondary),
            Ui.Icon(showsMore ? LineIcon.ChevronUp : LineIcon.ChevronDown, 12, Ui.TextSecondary));
        var more = Ui.Subtle(words, () =>
        {
            showsMore = !showsMore;
            Draw();
            shell.DispatcherQueue.TryEnqueue(() => moreButton?.Focus(FocusState.Programmatic));
        }).Id("analytics-more", showsMore ? "Show less" : "Show priority, label, module and type");
        AutomationProperties.SetItemStatus(more, showsMore ? "Expanded" : "Collapsed");
        more.HorizontalAlignment = HorizontalAlignment.Left;
        more.Height = 28;
        more.Padding = new Thickness(9, 0, 9, 0);
        more.Margin = new Thickness(-9, 0, 0, 0);
        moreButton = more;
        column.Children.Add(showsMore ? Ui.Column(20, more, More(numbers, periods, span, narrow)) : more);
    }

    private static StackPanel Section(string title, params UIElement[] body)
    {
        var section = Ui.Column(8, Ui.BodyStrong(title));
        foreach (var part in body) section.Children.Add(part);
        return section;
    }

    /// The four numbers. Each opens the Tasks page with its tasks.
    private Grid Numbers(Analytics numbers)
    {
        var project = held.Project;
        // Without the tasks that wait for review, as the rows under it count them.
        var lanes = Model.WorkingLanes.Select(lane => lane.Id).ToHashSet();
        var working = numbers.ByLane.Where(slice => lanes.Contains(slice.Key)).Sum(slice => slice.Open);
        Button Number(string id, string title, int count, Action open, bool late = false)
        {
            var value = Ui.Title(count.ToString());
            if (late && count > 0) value.Foreground = Ui.Late;
            var button = Ui.Subtle(Ui.Column(2, value, Ui.Text(title, 13, null, Ui.TextSecondary, wrap: true)), open);
            button.Padding = new Thickness(12, 8, 12, 8);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            return button.Tip("Show in Tasks").Id($"analytics-number-{id}", $"{title}: {count}. Show in Tasks");
        }
        var grid = Ui.Columns("*,*,*,*",
            Number("done", "Done this week", numbers.Weekly.LastOrDefault()?.Done ?? 0, () => Model.ShowInWorkItems(project, false, Core.TaskStatus.Done)),
            Number("open", "Open", numbers.Total - numbers.Done,
                () => Model.ShowInWorkItems(project, false, Core.TaskStatus.Backlog, Core.TaskStatus.Todo, Core.TaskStatus.Doing)),
            Number("overdue", "Late", numbers.Overdue, () => Model.ShowInWorkItems(project, true), late: true),
            Number("doing", "In progress", working, () => Model.ShowWorkingInWorkItems(project)));
        // The numbers line up with the text under them, not with their buttons' edges.
        grid.Margin = new Thickness(-12, -8, -12, -8);
        return grid.Id("analytics-numbers", "Numbers");
    }

    /// Twelve bars, each with its number above it and its first day under it, so there is no axis.
    /// A screen reader gets a table: a row a period, with what was created and finished.
    private static FrameworkElement Chart(IReadOnlyList<AnalyticsPeriod> periods, AnalyticsSpan span, bool rises)
    {
        var bars = new Grid { TabFocusNavigation = KeyboardNavigationMode.Once, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        var days = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetAccessibilityView(days, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var most = Math.Max(1, periods.Max(period => period.Done));
        for (var index = 0; index < periods.Count; index++)
        {
            var period = periods[index];
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            days.ColumnDefinitions.Add(new ColumnDefinition());
            var bar = new Border
            {
                Height = 3 + (TallestBar - 3) * period.Done / most,
                MaxWidth = 44,
                Margin = new Thickness(4, 0, 4, 0),
                CornerRadius = new CornerRadius(4, 4, 0, 0),
                Background = Ui.TextSecondary,
            };
            var count = Ui.Small(period.Done.ToString(), Ui.TextTertiary);
            count.HorizontalAlignment = HorizontalAlignment.Center;
            var words = $"{AnalyticsCharts.Long(period, span)}: {period.Created} created, {period.Done} finished";
            var slot = new ContentControl
            {
                Content = Ui.Column(6, count, bar),
                Height = ChartHeight,
                Background = Ui.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Bottom,
                IsTabStop = true,
                UseSystemFocusVisuals = true,
            }.Tip(words).Id($"analytics-point-{period.Start}", words);
            AutomationProperties.SetLocalizedControlType(slot, "row");
            AutomationProperties.SetPositionInSet(slot, index + 1);
            AutomationProperties.SetSizeOfSet(slot, periods.Count);
            bool over = false, focused = false;
            void Color() => bar.Background = over || focused ? Ui.Accent : Ui.TextSecondary;
            slot.PointerEntered += (_, _) => { over = true; Color(); };
            slot.PointerExited += (_, _) => { over = false; Color(); };
            slot.GotFocus += (_, _) => { focused = true; Color(); };
            slot.LostFocus += (_, _) => { focused = false; Color(); };
            if (rises) slot.Loaded += (_, _) => Motion.Rise(bar);
            Grid.SetColumn(slot, index);
            bars.Children.Add(slot);
            var day = Ui.Small(AnalyticsCharts.Short(period, span), Ui.TextTertiary);
            day.TextAlignment = TextAlignment.Center;
            day.TextTrimming = TextTrimming.Clip;
            Grid.SetColumn(day, index);
            days.Children.Add(day);
        }
        var name = span == AnalyticsSpan.Week ? "Created and finished each week" : "Created and finished each month";
        bars.Id("analytics-chart", name);
        AutomationProperties.SetLocalizedControlType(bars, "table");
        return Ui.Column(0, new Border { BorderBrush = Ui.StrongLine, BorderThickness = new Thickness(0, 0, 0, 1), Child = bars }, days);
    }

    /// A row of 32 px: a name, an 8 px bar as long as `Share` of the longest, and the number.
    private sealed record BarRow(string Id, string Name, double Share, Brush Ink, string Count, string Says);

    private static StackPanel Rows(string id, string name, IReadOnlyList<BarRow> rows, double nameWidth, double countWidth = 28)
    {
        var list = new StackPanel().Id(id, name);
        foreach (var row in rows)
        {
            var title = Ui.Text(row.Name);
            title.Width = nameWidth;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetToolTip(title, row.Name);
            var share = Math.Clamp(row.Share, 0, 1);
            var track = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - share, GridUnitType.Star) });
            if (share > 0) track.Children.Add(new Border { Background = row.Ink, CornerRadius = new CornerRadius(4) });
            var count = Ui.Small(row.Count, Ui.TextTertiary);
            count.MinWidth = countWidth;
            count.TextAlignment = TextAlignment.Right;
            count.VerticalAlignment = VerticalAlignment.Center;
            var line = Ui.Columns("auto,*,auto", title, track, count);
            line.Height = 32;
            list.Children.Add(line.Id(row.Id, row.Says));
        }
        return list;
    }

    private List<BarRow> OpenByStatus(Analytics numbers)
    {
        var lanes = Model.Lanes.Where(lane => lane.Status != Core.TaskStatus.Done).ToList();
        var first = lanes.FirstOrDefault(lane => lane.Status == Core.TaskStatus.Doing)?.Id;
        var open = numbers.ByLane.ToDictionary(slice => slice.Key, slice => slice.Open);
        var most = Math.Max(1, lanes.Count == 0 ? 1 : lanes.Max(lane => open.GetValueOrDefault(lane.Id)));
        return lanes.Select(lane =>
        {
            var count = open.GetValueOrDefault(lane.Id);
            var ink = lane.Status != Core.TaskStatus.Doing ? Ui.TextTertiary : lane.Id == first ? Ui.InProgress : Ui.Review;
            return new BarRow($"analytics-status-{lane.Name}", lane.Name, (double)count / most, ink, count.ToString(), $"{lane.Name}: {count} open");
        }).ToList();
    }

    // MARK: More

    /// What isn't asked every day: the open tasks by each property, and the numbers as a table to paste.
    private FrameworkElement More(Analytics numbers, IReadOnlyList<AnalyticsPeriod> periods, AnalyticsSpan span, bool narrow)
    {
        FrameworkElement By(string property, IReadOnlyList<AnalyticsSlice> slices, Func<AnalyticsSlice, Brush> ink)
        {
            var most = Math.Max(1, slices.Count == 0 ? 1 : slices.Max(slice => slice.Open));
            return Section($"Open by {property}", slices.Count == 0
                ? Ui.Text($"No open task has a {property}.", 13, null, Ui.TextSecondary)
                : Rows($"analytics-by-{property}", $"Open by {property}", slices.Select(slice => new BarRow(
                    $"analytics-{property}-{(slice.Key.Length == 0 ? "none" : slice.Name)}", slice.Name, (double)slice.Open / most,
                    slice.Key is "" or "none" ? Ui.TextTertiary : ink(slice), $"{slice.Open}", $"{slice.Name}: {slice.Open} open, {slice.Done} done")).ToList(), 88));
        }
        var labels = Model.Labels.ToDictionary(label => label.Id, label => label.Color);
        var priority = By("priority", numbers.ByPriority, slice => slice.Key == "urgent" ? Ui.Late : Ui.TextSecondary);
        var label = By("label", numbers.ByLabel.OpenFirst(), slice => new SolidColorBrush(Theme.Label(labels.GetValueOrDefault(slice.Key, ""))));
        var module = By("module", numbers.ByModule.OpenFirst(), _ => Ui.TextSecondary);
        var type = By("type", numbers.ByType.OpenFirst(), _ => Ui.TextSecondary);
        var copy = Ui.Button("Copy as a table", () => shell.Copy(AnalyticsCharts.Table(periods.Reverse(), span), "Numbers copied as a table"), icon: LineIcon.Copy)
            .Id("analytics-table-copy");
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        return Ui.Column(32, Halves(priority, label, narrow, 32), Halves(module, type, narrow, 32), copy).Id("analytics-breakdown", "Open tasks by property");
    }

    /// Two parts beside each other, or one under the other in a narrow window.
    private static FrameworkElement Halves(UIElement left, UIElement right, bool narrow, double gap)
    {
        if (narrow) return Ui.Column(gap, left, right);
        var halves = Ui.Columns("*,*", left, right);
        halves.ColumnSpacing = 64;
        return halves;
    }
}
