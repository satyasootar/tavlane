using System.Globalization;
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

public sealed partial class ProjectView
{
    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid header = new() { Padding = new Thickness(24, 14, 16, 12) };
    private readonly ContentControl content = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly BoardView board;
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Left,
    };
    private (string?, ProjectTab) lastPage;
    private InsightsPage? insights;

    public FrameworkElement Element => root;

    /// How much of the page's right the open task panel lies over (0 when it is closed).
    internal void Covered(double width)
    {
        board.Covered(width);
        ListCovered(width);
        SheetCovered(width);
        CalendarCovered(width);
        GanttCovered(width);
    }
    private AppModel Model => shell.Model;
    private AppSettings Settings => shell.Settings;

    public bool TryUpdateSelection(string? taskId)
    {
        if (Model.ProjectTab == ProjectTab.Modules) return SelectInModules();
        if (Model.ProjectTab == ProjectTab.Overview && ReferenceEquals(content.Content, scroll) && ReferenceEquals(scroll.Content, overviewPage))
        {
            overviewRows.Select(taskId);
            return true;
        }
        if (Model.ProjectTab != ProjectTab.WorkItems || Model.ShowsInsights) return false;
        var layout = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        if (layout == WorkLayout.List && listRoot is not null && ReferenceEquals(content.Content, listRoot))
        {
            // The List's rows are kept: the ones in view take the selection, and nothing is built.
            ListRefresh();
            return true;
        }
        if (layout == WorkLayout.Gantt && ganttRoot is not null && ReferenceEquals(content.Content, ganttRoot))
        {
            // The Timeline's lines are kept too: the ones in view are written again.
            GanttRealize(refill: true);
            return true;
        }
        if (layout != WorkLayout.Kanban) return false;
        if (!ReferenceEquals(content.Content, board.Element)) return false;
        board.UpdateSelection(taskId);
        return true;
    }

    private int headerTier;

    public ProjectView(MainWindow shell)
    {
        this.shell = shell;
        board = new BoardView(shell);
        description = new MarkdownEditor(shell, inputId: "overview-description-input", inputName: "Brief", plain: true) { Placeholder = "What the project is, in a sentence or two." };
        // A viewer that never scrolls: it measures the whole text and shows the top of it, so the
        // text's own height says whether there is more.
        descriptionClip = new ScrollViewer
        {
            Content = description.Element,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        descriptionMore = Ui.Button("Show all", ToggleDescription, kind: ButtonKind.Quiet).Id("overview-description-more", "Show all of the brief");
        descriptionCard = BuildDescription();
        overviewPage = new OverviewPanel { Children = { overviewHead, descriptionCard, overviewSide } };
        header.SizeChanged += (_, e) =>
        {
            var tier = HeaderTier(e.NewSize.Width);
            if (tier == headerTier) return;
            headerTier = tier;
            if (Model.SelectedProject is { } current) RenderHeader(current);
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(header);
        var divider = new Border { Background = Ui.Divider };
        Grid.SetRow(divider, 1);
        root.Children.Add(divider);
        Grid.SetRow(content, 2);
        root.Children.Add(content);
        root.Id("project-page");
    }

    public void Render()
    {
        if (Model.SelectedProject is not { } project) return;
        ((Border)root.Children[1]).Background = Ui.Divider;
        if (Model.ShowsInsights)
        {
            insights ??= new InsightsPage(shell);
            insights.Render(project);
            if (header.Children.Count != 1 || !ReferenceEquals(header.Children[0], insights.Bar))
            {
                header.Children.Clear();
                header.ColumnDefinitions.Clear();
                header.RowDefinitions.Clear();
                header.Padding = new Thickness(0);
                header.Children.Add(insights.Bar);
            }
            var stays = ReferenceEquals(content.Content, scroll) && ReferenceEquals(scroll.Content, insights.Page);
            if (!stays) Show(insights.Page, false);
            if (!stays) insights.Focus();
            lastPage = default;
            return;
        }
        // Design opens on a page before its bar is drawn: the one the project was on, else its first.
        if (Model.ProjectTab == ProjectTab.Canvas && !Model.ShowsPrototype) Model.Canvases.Enter(project);
        var page = (project.Id, Model.ProjectTab);
        var keepScroll = page == lastPage;
        RenderHeader(project);
        lastPage = page;
        switch (Model.ProjectTab)
        {
            case ProjectTab.Overview:
                RenderOverview(project, keepScroll);
                break;
            case ProjectTab.WorkItems:
                var workLayout = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
                if (workLayout == WorkLayout.List) content.Content = ListLayout();
                else if (workLayout == WorkLayout.Gantt) content.Content = GanttPage();
                else if (workLayout == WorkLayout.Calendar) content.Content = CalendarPage();
                else if (workLayout == WorkLayout.Spreadsheet) content.Content = SpreadsheetLayout();
                else
                {
                    content.Content = board.Element;
                    board.Render();
                }
                break;
            case ProjectTab.Modules:
                RenderModules(project, keepScroll);
                break;
            case ProjectTab.Canvas:
                // The viewer of a prototype is over the canvas, which stays as it was left.
                if (Model.ShowsPrototype && Model.OpenPrototype is { } open) RenderPrototype(open);
                else RenderCanvas();
                break;
        }
    }

    private void Show(FrameworkElement page, bool keepScroll)
    {
        var offset = keepScroll ? scroll.VerticalOffset : 0;
        scroll.Content = page;
        content.Content = scroll;
        if (offset > 0) scroll.ChangeView(null, offset, null, true);
        else scroll.ChangeView(null, 0, null, true);
    }


    // 1: the text buttons of Work Items fold to icons. 2: every tab is compact. 3: Work Items takes two rows.
    private static int HeaderTier(double width) => width <= 0 ? 0 : width < 480 ? 4 : width < 680 ? 3 : width < 880 ? 2 : width < 1000 ? 1 : 0;

    // The parts of the Work Items header that follow the filters. They are kept so a filter set in the
    // open Filters flyout shows at once, without rebuilding the header under the flyout.
    private Border? filterRow;
    private Button? filtersButton;
    private bool filtersIconOnly;

    // The Tasks page bar (OB-49) is built once and kept: a render sets the chosen tab and the filters.
    private Grid? workBar;
    private string? workBarKey;
    private readonly Dictionary<WorkLayout, (Button Tab, Microsoft.UI.Xaml.Shapes.Path Icon, TextBlock? Word)> viewTabs = new();
    /// The open view's tab, while Tasks shows: where the keyboard starts there.
    internal Control? ChosenTab => viewTabs.TryGetValue(Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban), out var chosen) && chosen.Tab.IsLoaded ? chosen.Tab : null;
    internal bool KeyboardOnTabs => viewTabs.Values.Any(view => view.Tab.FocusState != FocusState.Unfocused);
    // Made again with the bar: a kept one would still be the child of the bar that was dropped.

    /// <summary>
    /// The 48 px bar of Tasks: the views as tabs at the left (an icon and a word, the chosen one on
    /// a Selected pill), and at the right Filter, View, and Insights. The project's name and the
    /// count are in the title strip's path and the sidebar.
    /// </summary>
    private void RenderWorkBar(Project project)
    {
        var words = HeaderTier(header.ActualWidth) < 3;
        var key = $"{Ui.IsDark}|{Ui.AccentColor}|{Theme.HighContrast}|{words}";
        if (workBar is null || workBarKey != key)
        {
            workBarKey = key;
            viewTabs.Clear();
            var tabs = Ui.Row(2);
            foreach (var layout in WorkLayouts.All)
            {
                var icon = Ui.Icon(layout.Icon(), 16, Ui.TextSecondary);
                var word = words ? Ui.Text(layout.Title(), 13) : null;
                var tab = new Button
                {
                    Content = Ui.Row(6, icon, word),
                    Height = 28,
                    MinWidth = 28,
                    Padding = new Thickness(words ? 9 : 6, 0, words ? 9 : 6, 0),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(0),
                }.Id($"view-{AppSettings.RawValue(layout)}", $"{layout.Title()} view").Tip($"{layout.Title()} ({layout.Shortcut()})");
                tab.Click += (_, _) => Settings.Set(SettingKey.WorkLayout, layout);
                viewTabs[layout] = (tab, icon, word);
                tabs.Children.Add(tab);
            }
            filtersIconOnly = !words;
            filtersButton = FiltersButton();
            var view = new Button
            {
                Content = Ui.Row(6, Ui.Icon(LineIcon.Display, 16, Ui.TextSecondary), words ? Ui.Text("Display", 13, null, Ui.TextSecondary) : null),
                Height = 28,
                MinWidth = 28,
                Padding = new Thickness(words ? 9 : 6, 0, words ? 9 : 6, 0),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                Background = Ui.Transparent,
                Flyout = Ui.LazyMenu(DisplayMenu),
            }.Id("display-menu", "Display").Tip("What the view shows");
            var insights = Ui.IconButton(LineIcon.Insights, "Insights", () =>
            {
                if (Model.SelectedProject is { } current) Model.OpenInsights(current.Id);
            }).Id("analytics-button", "Insights");
            var actions = Ui.Row(2, filtersButton, view, insights);
            var bar = Ui.Columns("auto,*,auto", tabs.Id("view-switcher", "View"), null, actions);
            bar.Height = 48;
            bar.Padding = new Thickness(10, 0, 12, 0);
            filterRow = new Border { Padding = new Thickness(12, 9, 12, 9), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0) }.Id("filter-row", "Filters in use");
            workBar = Ui.Rows("auto,auto", bar, filterRow);
        }
        if (header.Children.Count != 1 || !ReferenceEquals(header.Children[0], workBar))
        {
            header.Children.Clear();
            header.ColumnDefinitions.Clear();
            header.RowDefinitions.Clear();
            header.Padding = new Thickness(0);
            header.Children.Add(workBar);
        }
        var chosen = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        foreach (var (layout, (tab, icon, word)) in viewTabs)
        {
            var current = layout == chosen;
            tab.Background = current ? Ui.Selected : Ui.Transparent;
            icon.Stroke = current ? Ui.TextPrimary : Ui.TextSecondary;
            if (word is not null) word.Foreground = current ? Ui.TextPrimary : Ui.TextSecondary;
            // What a screen reader says for the pill.
            AutomationProperties.SetItemStatus(tab, current ? "Current" : "");
        }
        RefreshFilterState();
    }

    private void RenderHeader(Project project)
    {
        if (Model.ProjectTab == ProjectTab.WorkItems)
        {
            RenderWorkBar(project);
            return;
        }
        if (Model.ProjectTab == ProjectTab.Canvas && !Model.ShowsPrototype)
        {
            RenderDesignBar(project);
            return;
        }
        header.Children.Clear();
        header.ColumnDefinitions.Clear();
        header.RowDefinitions.Clear();
        if (Model.ProjectTab == ProjectTab.Canvas)
        {
            // The prototype's own toolbar is the bar.
            header.Padding = new Thickness(0);
            return;
        }
        if (Model.ProjectTab == ProjectTab.Overview)
        {
            OverviewHeader(project);
            return;
        }
        if (Model.ProjectTab == ProjectTab.Modules)
        {
            PageBar("Modules", ModulesViewMenu(), Ui.Button("New module", () => OpenModuleForm(null), accent: true, icon: LineIcon.Plus).Id("modules-new"));
            return;
        }
    }

    /// A page's 48 px bar: its name at the left, what it offers at the right (the primary button last).
    private void PageBar(string name, params UIElement[] actions)
    {
        header.Padding = new Thickness(0);
        var title = Ui.BodyStrong(name).Id("project-tab-title");
        title.VerticalAlignment = VerticalAlignment.Center;
        var bar = Ui.Columns("*,auto", title, Ui.Row(6, actions));
        bar.Height = 48;
        bar.Padding = new Thickness(24, 0, 16, 0);
        header.Children.Add(bar);
    }

    /// The one place a view's icon comes from, so a drawn icon set only has to change this.
    private static FrameworkElement ViewIcon(WorkLayout layout, Brush brush) => Icons.Of(layout.Icon(), brush);

    private sealed record Segment(string Id, string Name, string Tip, UIElement Content, bool Current, Action Click);

    /// Buttons drawn as one control, of which the current one is filled: the view switcher, a prototype's widths.
    private static Border Segments(string id, string name, IEnumerable<Segment> segments)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var segment in segments)
        {
            var button = new Button
            {
                Content = segment.Content,
                Height = 24,
                Padding = new Thickness(9, 0, 9, 0),
                MinWidth = 32,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(0),
                Background = segment.Current ? Ui.Raised : Ui.Transparent,
            }.Id(segment.Id, segment.Name);
            ToolTipService.SetToolTip(button, segment.Tip);
            // What a screen reader says for the pressed look.
            if (segment.Current) AutomationProperties.SetItemStatus(button, "Current");
            var click = segment.Click;
            button.Click += (_, _) => click();
            group.Children.Add(button);
        }
        return new Border
        {
            Child = group,
            Padding = new Thickness(2),
            CornerRadius = new CornerRadius(7),
            Background = Ui.Hover,
            VerticalAlignment = VerticalAlignment.Center,
        }.Id(id, name);
    }

    /// The Filter command: the button's own menu. After the window it was chosen in has given the keyboard back.
    public void ShowFilters() => DispatcherQueue.GetForCurrentThread().TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (filtersButton is { IsLoaded: true } button) button.Flyout.ShowAt(button);
    });

    private Button FiltersButton() => new Button
    {
        Height = 28, MinWidth = 28, Padding = new Thickness(9, 0, 9, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(0),
        Flyout = Ui.LazyMenu(FilterMenu),
    }.Id("filters-button", "Filter");

    /// Show only: a submenu a property, whose lines turn on and off. A project with many labels or
    /// modules gets a list to type in instead, since a menu can't be typed in.
    private MenuFlyout FilterMenu()
    {
        const int Long = 12;
        MenuFlyoutItemBase Property<T>(string group, string title, LineIcon icon, IReadOnlyList<(string Title, T Value, string Id, PathIcon? Icon)> options, Func<T, bool> isOn, Action<T> toggle)
        {
            if (options.Count > Long)
                return Ui.Item(title, () => PickList.Show(filtersButton!, $"Filter by {title.ToLowerInvariant()}", () => options.Select(option =>
                    new PickList.Row(option.Title, () => toggle(option.Value), option.Icon, isOn(option.Value))).ToList(), stays: true), icon, $"filter-{group}");
            return Ui.Submenu(title, icon, options.Select(option =>
                (MenuFlyoutItemBase)Ui.Toggle(option.Title, isOn(option.Value), _ => toggle(option.Value), option.Icon).Id($"filter-{group}-{option.Id}")).ToArray()).Id($"filter-{group}");
        }
        static HashSet<T> With<T>(HashSet<T> chosen, T value)
        {
            var next = new HashSet<T>(chosen);
            if (!next.Remove(value)) next.Add(value);
            return next;
        }
        return Ui.Menu(
            Ui.Header("Show only"),
            Property("status", "Status", LineIcon.WorkItems, Model.Lanes.Select(lane => (lane.Name, lane.Id, lane.Name, (PathIcon?)Parts.MenuIcon(Model, lane))).ToList(),
                Model.LaneFilter.Contains, id => Model.LaneFilter = With(Model.LaneFilter, id)),
            Property("priority", "Priority", LineIcon.Insights, Names.Priorities.Reverse().Select(value => (value.Title(), value, AppSettings.RawValue(value), (PathIcon?)Parts.MenuIcon(value))).ToList(),
                Model.PriorityFilter.Contains, value => Model.PriorityFilter = With(Model.PriorityFilter, value)),
            Model.Labels.Count == 0 ? null : Property("label", "Label", LineIcon.Labels, Model.Labels.Select(label => (label.Name, label.Id, label.Name, (PathIcon?)Parts.MenuIcon(label))).ToList(),
                Model.LabelFilter.Contains, id => Model.LabelFilter = With(Model.LabelFilter, id)),
            Model.Modules.Count == 0 ? null : Property("module", "Module", LineIcon.Modules,
                Model.Modules.Select(module => (module.Name, module.Id, module.Name, (PathIcon?)Icons.ForMenu(LineIcon.Modules))).Append(("No module", "", "none", null)).ToList(),
                id => Model.ModuleFilter == id, id => Model.ModuleFilter = Model.ModuleFilter == id ? null : id),
            Property("kind", "Type", LineIcon.TaskDone, Names.Kinds.Select(kind => (kind.Title(), kind, AppSettings.RawValue(kind), (PathIcon?)Parts.MenuIcon(kind))).ToList(),
                Model.KindFilter.Contains, kind => Model.KindFilter = With(Model.KindFilter, kind)),
            Ui.Separator(),
            Ui.Item("Clear all filters", Model.ClearFilters, LineIcon.Close, "filters-clear", enabled: Model.HasActiveFilters));
    }

    /// The Filter button's color and the second bar, from the filters as they are now.
    private void RefreshFilterState()
    {
        if (filtersButton is null || filterRow is null) return;
        var filters = Model.ActiveFilters();
        var active = filters.Count > 0;
        // The word, and how many filters are on.
        var brush = active ? Ui.TextPrimary : Ui.TextSecondary;
        filtersButton.Content = Ui.Row(6, Ui.Icon(LineIcon.Filter, 16, brush), filtersIconOnly ? null : Ui.Text("Filter", 13, null, brush),
            active ? Ui.Small(filters.Count.ToString(CultureInfo.InvariantCulture), Ui.AccentText) : null);
        filtersButton.Background = active ? Ui.Selected : Ui.Transparent;
        ToolTipService.SetToolTip(filtersButton, active ? $"Filter ({filters.Count} on)" : "Filter");
        AutomationProperties.SetItemStatus(filtersButton, active ? $"{filters.Count} on" : "");

        filterRow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active)
        {
            filterRow.Child = null;
            return;
        }
        var chips = new FlowPanel { Spacing = 6 };
        foreach (var filter in filters)
        {
            var remove = Ui.IconButton(LineIcon.Close, "Remove this filter", filter.Remove).Id($"filter-chip-remove-{filter.Id}", $"Remove the filter {filter.Kind}: {filter.Title}");
            remove.Width = remove.Height = remove.MinWidth = remove.MinHeight = 22;
            remove.Content = Ui.Icon(LineIcon.Close, 11, Ui.TextSecondary);
            var title = Ui.Text(filter.Title, 12, FontWeights.SemiBold);
            title.MaxWidth = 180;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            chips.Children.Add(new Border
            {
                Child = Ui.Row(5, Ui.Small(filter.Kind), title, remove),
                BorderBrush = Ui.StrongLine,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 0, 1, 0),
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
            }.Id($"filter-chip-{filter.Id}", $"{filter.Kind}: {filter.Title}"));
        }
        var add = Ui.Button("Add", () => { }, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id("filters-add", "Add a filter");
        add.Height = add.MinHeight = 24;
        add.Padding = new Thickness(7, 0, 7, 0);
        add.Flyout = Ui.LazyMenu(FilterMenu);
        chips.Children.Add(add);
        var clear = Ui.Button("Clear", Model.ClearFilters, kind: ButtonKind.Quiet).Id("filters-clear-all", "Clear all filters");
        clear.Height = clear.MinHeight = 24;
        filterRow.Child = Ui.Columns("*,auto,auto", chips,
            Ui.Small($"{Model.Tasks.Count(Model.MatchesFilters)} of {Day.Counted(Model.Tasks.Count, "task")}", Ui.TextSecondary).Align(vertical: VerticalAlignment.Center).Margin(12, 0, 4, 0), clear);
    }

    /// The Display menu: what the open view shows, and only what it has.
    private MenuFlyout DisplayMenu()
    {
        var density = Settings.Choice(SettingKey.Density, CardDensity.Comfortable);
        var showsDone = Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed) != DoneDisplay.Hidden;
        var layout = Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban);
        var menu = Ui.Menu();
        void Add(MenuFlyoutItemBase item) => menu.Items.Add(item);
        void DoneTasks(string title) => Add(Ui.Toggle(title, showsDone, on => Settings.Set(SettingKey.DoneDisplay, on ? DoneDisplay.Expanded : DoneDisplay.Hidden)).Id("display-done"));
        void Density() => Add(Ui.Submenu("Density", LineIcon.Menu,
            Ui.Radio("Comfortable", "density", density == CardDensity.Comfortable, () => Settings.Set(SettingKey.Density, CardDensity.Comfortable)),
            Ui.Radio("Compact", "density", density == CardDensity.Compact, () => Settings.Set(SettingKey.Density, CardDensity.Compact))));
        switch (layout)
        {
            case WorkLayout.Calendar:
                var calendar = Settings.Choice(SettingKey.CalendarLayout, CalendarLayout.Month);
                var firstDay = Settings.String(SettingKey.CalendarFirstDay);
                if (firstDay is not ("monday" or "sunday" or "saturday")) firstDay = "";
                Add(Ui.Radio("Month", "calendar-layout", calendar == CalendarLayout.Month, () => Settings.Set(SettingKey.CalendarLayout, CalendarLayout.Month)).Id("calendar-layout-month"));
                Add(Ui.Radio("Week", "calendar-layout", calendar == CalendarLayout.Week, () => Settings.Set(SettingKey.CalendarLayout, CalendarLayout.Week)).Id("calendar-layout-week"));
                Add(Ui.Separator());
                DoneTasks("Done tasks");
                Add(Ui.Submenu("First day of the week", LineIcon.Calendar, new[] { ("", "From the region"), ("monday", "Monday"), ("sunday", "Sunday"), ("saturday", "Saturday") }.Select(choice =>
                    (MenuFlyoutItemBase)Ui.Radio(choice.Item2, "calendar-first-day", choice.Item1 == firstDay, () => Settings.Set(SettingKey.CalendarFirstDay, choice.Item1))
                        .Id($"calendar-first-{(choice.Item1.Length > 0 ? choice.Item1 : "region")}")).ToArray()).Id("calendar-first-day"));
                return menu;
            case WorkLayout.Gantt:
                var scale = Settings.Choice(SettingKey.GanttScale, GanttScale.Month);
                Add(Ui.Submenu("Scale", LineIcon.Gantt, Enum.GetValues<GanttScale>().Select(value =>
                    (MenuFlyoutItemBase)Ui.Radio(GanttScaleName(value), "display-scale", value == scale, () => GanttSetScale(value))).ToArray()));
                DoneTasks("Done tasks");
                return menu;
            case WorkLayout.Spreadsheet:
                Add(Ui.Header("Columns"));
                foreach (var toggle in SheetColumnToggles()) Add(toggle);
                Add(Ui.Separator());
                DoneTasks("Done tasks");
                Density();
                return menu;
        }
        var board = layout == WorkLayout.Kanban;
        Add(Ui.Header(board ? "Show on cards" : "Show on rows"));
        // A row has no place for the last three, which are off on a card unless asked for.
        foreach (var (key, title) in board ? CardProperties : CardProperties[..6]) Add(Ui.Toggle(title, Settings.Bool(key), on => Settings.Set(key, on)));
        Add(Ui.Separator());
        if (board) Add(Ui.Toggle("Backlog column", Settings.Bool(SettingKey.ShowBacklogColumn), on => Settings.Set(SettingKey.ShowBacklogColumn, on)));
        DoneTasks(board ? "Done column" : "Done tasks");
        if (board)
        {
            var swimlanes = Settings.Choice(SettingKey.Swimlanes, SwimlaneGroup.None);
            Add(Ui.Submenu("Swimlanes", LineIcon.Columns, Enum.GetValues<SwimlaneGroup>().Select(value =>
                (MenuFlyoutItemBase)Ui.Radio(value.Title(), "swimlanes", swimlanes == value, () => Settings.Set(SettingKey.Swimlanes, value))).ToArray()));
        }
        Density();
        return menu;
    }

    public static readonly (string Key, string Title)[] CardProperties =
    {
        (SettingKey.ShowTaskId, "Type and id"),
        (SettingKey.ShowPriority, "Priority"),
        (SettingKey.ShowDueDate, "Due date"),
        (SettingKey.ShowLabels, "Labels"),
        (SettingKey.ShowModule, "Module"),
        (SettingKey.ShowAgents, "Agents"),
        // Off unless asked for (OB-49): a Board card says four things at most.
        (SettingKey.ShowKind, "Type icon"),
        (SettingKey.ShowStartDate, "Start date"),
        (SettingKey.ShowCreatedBy, "Made by"),
    };


    private static Button OverviewLink(FrameworkElement content, string id, string name, Action action)
    {
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 7, 8, 7),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
        }.Id(id, name);
        button.Click += (_, _) => action();
        return button;
    }

    // The List's quick-add field is kept while it is open and moved into each rebuilt page, so a
    // render under it (another program wrote, a setting changed) keeps what was typed.
    private TextBox? listDraft;
    private string? listDraftLaneId;
    private long listDraftMovedAt;
    /// The panel the kept field was last put in. It is remembered, not asked of the field: once the
    /// page that held it has been dropped, the field's `Parent` reads null while it is still that
    /// page's child, and adding it to the next page then throws (OB-43).
    private Panel? listDraftIn;

    /// `+` on a band and New work item under a group: the quick-add field in that lane, or the full form with Shift held.
    private void StartListAdd(Lane lane)
    {
        if (lane.Status != TaskStatus.Done) Model.SetLaneFolded(lane, false);
        else if (Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed) != DoneDisplay.Expanded) Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        Model.BeginTaskFromLane(lane, MainWindow.ShiftIsDown());
    }

    /// Puts the lane's quick-add field at the end of `panel`: the List's line for it, the Spreadsheet's
    /// last row. A kept field is taken out of the panel it was put in last; taking it out of a panel
    /// it has already left (the footer is cleared first) does nothing.
    private void AddListQuickAdd(Panel panel, Lane lane)
    {
        var box = ListQuickAdd(lane);
        listDraftIn?.Children.Remove(box);
        panel.Children.Add(box);
        listDraftIn = panel;
    }

    private FrameworkElement ListQuickAdd(Lane lane)
    {
        if (listDraft is { } kept && listDraftLaneId == lane.Id)
        {
            // The focus it loses on the way to the new page comes back as it loads there.
            listDraftMovedAt = Environment.TickCount64;
            return kept;
        }
        var box = new TextBox
        {
            PlaceholderText = "Task title, then Enter",
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 6, 0, 6),
            VerticalAlignment = VerticalAlignment.Center,
        }.Id($"list-new-field-{lane.Name}", $"New task in {lane.Name}");
        // The line it stands in is its frame.
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            box.Resources["TextControlBackground" + state] = Ui.Transparent;
            box.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
        listDraft = box;
        listDraftLaneId = lane.Id;
        void Close()
        {
            if (ReferenceEquals(listDraft, box)) (listDraft, listDraftLaneId, listDraftIn) = (null, null, null);
            Model.AddingTaskInLaneId = null;
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                box.Text = "";
                Close();
            }
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            var title = box.Text.Trim();
            box.Text = "";
            if (MainWindow.ShiftIsDown())
            {
                // The full form, with what was typed as its title.
                Close();
                Model.BeginNewTask(lane, title.Length == 0 ? null : draft => draft.Title = title);
            }
            else if (title.Length == 0) Close();
            else Model.AddTask(title, lane);
        };
        box.LostFocus += (_, _) =>
        {
            if (!ReferenceEquals(listDraft, box) || Environment.TickCount64 - listDraftMovedAt < 400) return;
            var title = box.Text.Trim();
            box.Text = "";
            if (title.Length > 0) Model.AddTask(title, lane);
            Close();
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return box;
    }


}

/// A row that stays packed to the left, in which one child (`Flexible`, by index) gives way: the
/// others take the width they ask for, it takes what is left and trims its text.
public sealed class CrumbPanel : Panel
{
    public int Flexible { get; set; }

    private double Fixed() => Children.Where((_, index) => index != Flexible).Sum(child => child.DesiredSize.Width);

    protected override Size MeasureOverride(Size availableSize)
    {
        for (var index = 0; index < Children.Count; index++)
        {
            if (index != Flexible) Children[index].Measure(new Size(double.PositiveInfinity, availableSize.Height));
        }
        var rest = Fixed();
        if (Flexible < Children.Count) Children[Flexible].Measure(new Size(Math.Max(0, availableSize.Width - rest), availableSize.Height));
        return new Size(Children.Sum(child => child.DesiredSize.Width), Children.Count == 0 ? 0 : Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rest = Fixed();
        double x = 0;
        for (var index = 0; index < Children.Count; index++)
        {
            var width = Children[index].DesiredSize.Width;
            if (index == Flexible) width = Math.Min(width, Math.Max(0, finalSize.Width - rest));
            Children[index].Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }
        return finalSize;
    }
}
