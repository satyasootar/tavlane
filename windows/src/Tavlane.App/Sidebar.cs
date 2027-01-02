using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

public sealed class SidebarView
{
    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid pages = new();
    private readonly Grid bottomBar = new() { Height = 28 };
    private readonly Grid rail = new() { Width = Sidebar.RailWidth, HorizontalAlignment = HorizontalAlignment.Left };
    /// The sidebar's side padding, and a row's height.
    private const double Pad = 8;
    private const double RowHeight = 30;
    // What the sidebar is written and drawn in. Without a project theme these are the app's own
    // colors; over one they are black or white at an opacity, so the theme shows through.
    private readonly SolidColorBrush primaryInk = new();
    private readonly SolidColorBrush secondaryInk = new();
    private readonly SolidColorBrush lateInk = new();
    private readonly SolidColorBrush tertiaryInk = new();
    /// The selected row's fill, and the fill under the pointer.
    private readonly SolidColorBrush selectedFill = new();
    private readonly SolidColorBrush hoverFill = new();
    private readonly SolidColorBrush hairline = new();
    /// The edge of the New task button.
    private readonly SolidColorBrush edge = new();
    /// The New task button and the card at the bottom.
    private readonly SolidColorBrush cardFill = new();
    private readonly SolidColorBrush cardHoverFill = new();
    /// The page row that had the selection, and on which project's page: the fill slides from it.
    private (string Project, int Row) shownPage = ("", -1);
    /// The parts of a module's ring with their shares, by module id.
    private readonly Dictionary<string, List<(ProgressPart Part, double Share)>> shownRings = new(StringComparer.Ordinal);
    /// What `shownRings` held when this build began: a pinned module's ring is drawn twice in one build, and both move.
    private readonly Dictionary<string, List<(ProgressPart Part, double Share)>?> ringsBefore = new(StringComparer.Ordinal);
    /// How far a project's page was scrolled, so a rebuild doesn't jump back to the top.
    private readonly Dictionary<string, double> scrolled = new(StringComparer.Ordinal);
    /// The section a click just unfolded: its rows open when the page is rebuilt with them.
    private string? unfolding;
    /// The rows of the pages being built, by id, so a rebuild can put the keyboard back on the row it was on.
    private readonly Dictionary<string, Button> rowsById = new(StringComparer.Ordinal);
    /// Each built page's counts and bottom card, written again in place: a change to a task changes
    /// those and builds no row.
    private readonly Dictionary<string, Action> refresh = new(StringComparer.Ordinal);
    private Flyout? openFlyout;
    private string? openFlyoutKey;
    private string? lastSidebarKey;
    private string? lastCounts;

    public SidebarPager Pager { get; }
    public FrameworkElement Element => root;
    /// The 52 px strip of icons shown in place of a hidden sidebar.
    public FrameworkElement Rail => rail;
    internal Brush PrimaryInk => primaryInk;
    internal Brush SecondaryInk => secondaryInk;
    private AppModel Model => shell.Model;

    public SidebarView(MainWindow shell)
    {
        this.shell = shell;
        Pager = new SidebarPager(shell, this);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pages.Clip = new RectangleGeometry();
        pages.SizeChanged += (_, e) =>
        {
            ((RectangleGeometry)pages.Clip).Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            Pager.Width = e.NewSize.Width;
        };
        pages.Background = Ui.Transparent;
        pages.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) Pager.OnWheel(e, pages);
        }), true);
        root.Children.Add(pages);
        bottomBar.Margin = new Thickness(Pad, 0, Pad, 8);
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(updateHost, 1);
        root.Children.Add(updateHost);
        Grid.SetRow(bottomBar, 2);
        root.Children.Add(bottomBar);
        root.Id("sidebar");
        rail.Id("sidebar-rail");
    }

    public void ShowAdjacent(int step) => Pager.ShowAdjacent(step);

    /// Over the page (peeking in from the edge) the sidebar has a ground of its own and a line at its right.
    internal void Over(bool page)
    {
        root.Background = page ? Ui.WindowBackground : null;
        root.BorderBrush = page ? Ui.Line : null;
        root.BorderThickness = new Thickness(0, 0, page ? 1 : 0, 0);
        // The project's theme, as behind the pinned sidebar.
        var ground = shell.PeekGround.Element;
        if (page == root.Children.Contains(ground)) return;
        if (page)
        {
            Grid.SetRowSpan(ground, 3);
            root.Children.Insert(0, ground);
        }
        else root.Children.Remove(ground);
    }

    /// The keyboard goes on from the button that takes the place of the one just pressed.
    internal void FocusToggle(bool pinned) => (pinned ? hideButton : showButton)?.Focus(FocusState.Programmatic);
    private Button? hideButton;
    private Button? showButton;

    public void ApplyTheme()
    {
        var dark = shell.Backdrop.SidebarIsDark();
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        rail.RequestedTheme = root.RequestedTheme;
        if (shell.Backdrop.IsOn && !Theme.HighContrast)
        {
            // Over a project theme: one ink at the opacity that reads on it; fills are the same ink, thin.
            Windows.UI.Color Ink(double least) => Theme.Ink(dark, shell.Backdrop.SidebarInkOpacity(dark, least));
            primaryInk.Color = Ink(0.90);
            secondaryInk.Color = Ink(0.68);
            tertiaryInk.Color = Ink(0.56);
            hoverFill.Color = Theme.Ink(dark, 0.06);
            selectedFill.Color = Theme.Ink(dark, 0.10);
            hairline.Color = Theme.Ink(dark, 0.10);
            edge.Color = Theme.Ink(dark, 0.20);
            // The live card: white at 50 percent on a light sidebar, 8 on a dark one.
            cardFill.Color = Theme.Ink(true, dark ? 0.08 : 0.50);
            cardHoverFill.Color = Theme.Ink(true, dark ? 0.12 : 0.70);
        }
        else
        {
            primaryInk.Color = Theme.Text.Of(dark).Color;
            secondaryInk.Color = Theme.Text2.Of(dark).Color;
            tertiaryInk.Color = Theme.Text3.Of(dark).Color;
            hoverFill.Color = Theme.Hover.Of(dark).Color;
            selectedFill.Color = Theme.Selected.Of(dark).Color;
            hairline.Color = Theme.Line.Of(dark).Color;
            edge.Color = Theme.StrongLine.Of(dark).Color;
            cardFill.Color = Theme.Raised.Of(dark).Color;
            cardHoverFill.Color = Theme.Hover.Of(dark).Color;
        }
        lateInk.Color = shell.Backdrop.SidebarLate(dark);
        shell.UpdateChromeTheme();
    }

    /// Whether the rows were last built for a dark sidebar.
    private bool? drawnDark;

    /// While the theme panel is open: only the inks change with a colour, and the rows are built again
    /// when the sidebar turns light or dark, for the marks that have a colour of their own.
    public void PreviewTheme()
    {
        if (shell.Backdrop.SidebarIsDark() == drawnDark) ApplyTheme();
        else Render();
    }

    public void Render()
    {
        var dark = shell.Backdrop.SidebarIsDark();
        var saved = Ui.IsDark;
        ApplyTheme();
        // Under an open flyout the rows stay as they are. The theme panel hangs on the window, not on a row,
        // and its Light and Dark change what the rows' own colours have to read on.
        if (openFlyoutKey is not null && openFlyoutKey == RequestedFlyoutKey() && (dark == drawnDark || Model.ThemeEditorProjectId is null)) return;
        drawnDark = dark;
        var sig = ComputeSignature(dark, out var counts);
        if (sig is not null && sig == lastSidebarKey)
        {
            // The same rows: only what they count, and the card at the bottom, are written again.
            if (counts != lastCounts)
            {
                lastCounts = counts;
                var current = Pager.TargetId ?? Pager.CurrentId(Model);
                InSidebarColors(() =>
                {
                    if (current is not null && refresh.TryGetValue(current, out var write)) write();
                    RenderRail();
                });
            }
            SyncFlyouts();
            return;
        }
        lastSidebarKey = sig;
        lastCounts = counts;
        var keyboardRow = KeyboardRow();
        Ui.IsDark = dark;
        try
        {
            refresh.Clear();
            Pager.RenderPages(pages);
            RenderBottomBar();
            RenderRail();
            // Return on a row, or another project, rebuilds the page: the focus goes on from the same row, unless a dialog took it.
            KeepFocus(keyboardRow, rowsById);
        }
        finally
        {
            Ui.IsDark = saved;
            unfolding = null;
            rowsById.Clear();
            ringsBefore.Clear();
        }
        SyncFlyouts();
    }

    internal void RenderPagesOnly()
    {
        lastSidebarKey = null;
        var dark = shell.Backdrop.SidebarIsDark();
        var saved = Ui.IsDark;
        var focused = KeyboardRow();
        ApplyTheme();
        Ui.IsDark = dark;
        try
        {
            Pager.RenderPages(pages);
            KeepFocus(focused, rowsById);
        }
        finally
        {
            Ui.IsDark = saved;
            rowsById.Clear();
            ringsBefore.Clear();
        }
    }

    /// The row that gets the focus back once it is loaded. Rows may be built again before that (another project draws them twice).
    private (string Id, FocusState State)? keeping;

    private void KeepFocus((string Id, FocusState State)? focused, IReadOnlyDictionary<string, Button> rows)
    {
        if (focused is not { } was || !rows.TryGetValue(was.Id, out var row)) return;
        keeping = was;
        row.Loaded += (_, _) =>
        {
            keeping = null;
            // A page that opened meanwhile has it.
            if (Model.OpenPresentation is null && !shell.KeyboardInPage) row.Focus(was.State);
        };
    }

    /// The row with the focus, when it is one of the pages' rows or the strip's, and how it got it (a click shows no ring).
    private (string Id, FocusState State)? KeyboardRow()
    {
        if (keeping is not null) return keeping;
        if (root.XamlRoot is not { } window || FocusManager.GetFocusedElement(window) is not Button { FocusState: not FocusState.Unfocused } button) return null;
        for (DependencyObject? at = button; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, pages) || ReferenceEquals(at, rail)) return (Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(button), button.FocusState);
        }
        return null;
    }

    /// What the rows are built from (`null` builds every time), and in `counts` what they only
    /// show: a change there is written into the rows that stand (`refresh`).
    private string? ComputeSignature(bool dark, out string counts)
    {
        counts = "";
        var currentId = Pager.TargetId ?? Pager.CurrentId(Model);
        var folded = shell.Settings.String(SettingKey.FoldedSidebarSections);
        var showPlanning = shell.Settings.Bool(SettingKey.SidebarShowsPlanning);
        var parts = new System.Text.StringBuilder(256);
        var shows = new System.Text.StringBuilder(96);
        parts.Append(dark).Append('|').Append(Ui.AccentColor).Append('|').Append(shell.Backdrop.IsOn).Append('|').Append(Model.Destination).Append('|').Append(Model.ProjectTab).Append('|').Append(Model.ShowsSettings).Append(Model.ShowsArchive).Append(Model.ShowsProjectSettings).Append(Model.ShowsNewProject)
            .Append('|').Append(currentId).Append('|').Append(Pager.AnchorId).Append('|').Append(Pager.NeighborId).Append('|').Append(Pager.Direction)
            .Append('|').Append(Model.RenamingProjectId)
            .Append('|').Append(folded).Append('|').Append(showPlanning).Append('|');
        foreach (var p in Model.Projects)
        {
            parts.Append(p.Id).Append(':').Append(p.Key).Append(':').Append(p.Name).Append(':').Append(p.Icon).Append(':').Append(p.Color).Append(';');
        }
        if (currentId is null) return parts.ToString();
        var pinsModule = false;
        foreach (var item in Model.PinnedItems(currentId))
        {
            var selected = item.Task is { } pinnedTask && Model.SelectedTaskId == pinnedTask.Id;
            var title = item.Task?.Title ?? item.Module?.Name ?? "";
            pinsModule |= item.Module is not null;
            parts.Append("P").Append(item.Pin.Id).Append(':').Append(title).Append(selected ? '*' : '.').Append(item.Task?.LaneId).Append(item.Task?.Status);
        }
        foreach (var item in Model.PinnedDesigns(currentId)) parts.Append('D').Append(item.Key).Append(':').Append(item.Name).Append(IsOpen(item) ? '*' : '.');
        // Only from tasks already in memory: this runs on every render, and another project's tasks are a store read.
        var loaded = currentId == Model.SelectedProject?.Id || Model.Destination.IsHome;
        var tasks = loaded ? Model.TasksFor(currentId) : Array.Empty<TaskItem>();
        if (showPlanning || pinsModule)
        {
            // The module and label rows, with what their rings and counts show.
            parts.Append(Model.ModuleFilter).Append('|').Append(string.Join(',', Model.LaneFilter)).Append('|');
            foreach (var lf in Model.LabelFilter.OrderBy(id => id, StringComparer.Ordinal)) parts.Append(lf).Append(',');
            foreach (var m in Model.ModulesFor(currentId)) parts.Append("M").Append(m.Id).Append(':').Append(m.Name).Append(';');
            foreach (var group in tasks.Where(task => task.ModuleId is not null).GroupBy(task => (task.ModuleId, task.LaneId, task.Status)))
            {
                parts.Append("R").Append(group.Key.ModuleId).Append(':').Append(group.Key.LaneId).Append(':')
                    .Append((int)group.Key.Status).Append('=').Append(group.Count()).Append(';');
            }
            foreach (var lane in Model.Lanes) parts.Append("N").Append(lane.Id).Append(':').Append(lane.SortOrder).Append(';');
            foreach (var l in Model.LabelsFor(currentId))
            {
                parts.Append("L").Append(l.Id).Append(':').Append(l.Name).Append(':').Append(l.Color).Append('=')
                    .Append(tasks.Count(task => task.Status != TaskStatus.Done && task.LabelIds.Contains(l.Id))).Append(';');
            }
        }
        var open = 0;
        var late = 0;
        foreach (var task in tasks)
        {
            if (task.Status == TaskStatus.Done) continue;
            open++;
            if (task.DueDate is { } due && Day.IsOverdue(due)) late++;
        }
        shows.Append(open).Append('|').Append(late).Append('|').Append(Model.Canvases.Counts(currentId)).Append('|').Append(Model.PrototypeCount(currentId))
            .Append('|').Append(Model.ModulesFor(currentId).Count).Append('|').Append(Model.LabelsFor(currentId).Count).Append('|');
        if (loaded && NextFor(currentId, tasks) is { } next)
        {
            shows.Append(next.Id).Append(':').Append(next.Title).Append(':').Append(next.DueDate).Append(':')
                .Append(next.Agent).Append(':').Append((int)next.AgentSession);
        }
        counts = shows.ToString();
        return parts.ToString();
    }

    /// One row of the sidebar, 30 px: an icon, a name, and what sits at its right end (a count, a percentage).
    /// A button, so the keyboard and a screen reader reach it. The fill under the pointer comes from
    /// resources the page sets once for all its rows, not from each row.
    private Button Row(string id, string title, bool selected, Action click, FrameworkElement icon, UIElement? trailing = null, string? says = null,
        bool filled = true)
    {
        icon.Margin = new Thickness(0, 0, 9, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = Ui.Columns("auto,*,auto", icon,
            Ui.Text(title, 13, selected ? FontWeights.SemiBold : FontWeights.Normal, selected ? primaryInk : secondaryInk), trailing);
        content.Margin = new Thickness(8, 0, 8, 0);
        var row = new Button
        {
            Content = content,
            Height = RowHeight,
            MinHeight = 0,
            CornerRadius = new CornerRadius(6),
            Background = selected && filled ? selectedFill : Ui.Transparent,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        // Under the pointer a selected row keeps its fill: the lighter one would read as deselecting it.
        // A page's row has no fill of its own: the one that slides is behind it.
        if (selected) row.Resources["ButtonBackgroundPointerOver"] = filled ? selectedFill : Ui.Transparent;
        row.Click += (_, _) => click();
        row.Id(id, says ?? title);
        // The current page is built first: its row is the one kept when a neighbor has the same id.
        rowsById.TryAdd(id, row);
        return row;
    }

    /// A row's icon: in the text color on the selected row, quieter on the others.
    private FrameworkElement Glyph(LineIcon icon, bool selected) => Icons.Of(icon, selected ? primaryInk : secondaryInk);

    /// A number at a row's right end: 12 px, in the third text color.
    private TextBlock Count(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = tertiaryInk,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
    };

    public static void Hover(Border row, bool selected)
    {
        row.Hand();
        row.PointerEntered += (_, _) => row.Background = selected ? Ui.SubtleTertiary : Ui.SubtleSecondary;
        row.PointerExited += (_, _) => row.Background = selected ? Ui.SubtleSecondary : Ui.Transparent;
    }


    /// What a module's row shows, for the project of the page being built (`Page` sets it): the
    /// progress ring, the ring's numbers in words, and the share that is done.
    private Func<Module, (FrameworkElement Ring, string Summary, string Percent)> moduleLook = _ => (new Grid(), "", "");

    /// A module's row: its ring, its name, and the done share at the right end. The ring's numbers
    /// are the row's tooltip, and its help text for a screen reader, which can't see the ring.
    private Button ModuleRow(string id, Module module, bool selected, Action click)
    {
        var (ring, summary, percent) = moduleLook(module);
        var row = Row(id, module.Name, selected, click, ring, percent.Length == 0 ? null : Count(percent));
        row.Tip(summary);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(row, summary);
        return row;
    }

    /// Settings or New project lie over the page: nothing in the sidebar is chosen.
    private bool Covered => Model.ShowsSettings || Model.ShowsArchive || Model.ShowsNewProject;
    /// A project's settings belong to its Overview.
    private ProjectTab ShownTab => Model.ShowsProjectSettings ? ProjectTab.Overview : Model.ProjectTab;

    public FrameworkElement Page(string? id)
    {
        var project = id is null ? null : Model.ProjectWithId(id);
        if (project is null)
        {
            // Without a project there is no sidebar (New project is the whole window).
            return new Border();
        }
        var isCurrent = Model.Destination.ProjectId == project.Id && !Covered;
        var tasks = Model.TasksFor(project.Id);
        var lanes = Model.LanesFor(project.Id);
        var modules = Model.ModulesFor(project.Id);
        var labels = Model.LabelsFor(project.Id);
        var openTasks = tasks.Where(task => task.Status != TaskStatus.Done).ToList();

        var column = new StackPanel { Margin = new Thickness(Pad, 0, Pad, Pad) };
        column.Resources["ButtonBackgroundPointerOver"] = hoverFill;
        column.Resources["ButtonBackgroundPressed"] = selectedFill;
        // Up and Down move along the rows; Tab does too.
        column.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        var pageRows = new StackPanel();
        var onHome = Model.Destination.IsHome && !Covered;
        var selectedPage = onHome ? 0 : -1;
        pageRows.Children.Add(Row("sidebar-home", "Home", onHome, () => Model.Destination = Destination.Home,
            Glyph(LineIcon.Home, onHome), filled: false));
        pageRows.Children.Add(new Border { Height = PageGap });
        var shown = new Dictionary<ProjectTab, (Button Row, TextBlock Count)>();
        for (var index = 0; index < ProjectTabs.All.Length; index++)
        {
            var tab = ProjectTabs.All[index];
            var selected = isCurrent && ShownTab == tab;
            if (selected) selectedPage = index + 1;
            var count = Count("");
            var row = Row(tab == ProjectTab.Canvas ? "sidebar-design" : $"sidebar-tab-{AppSettings.RawValue(tab)}", tab.Title(), selected, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ProjectTab = tab;
            }, Glyph(tab.Icon(), selected), count, filled: false);
            shown[tab] = (row, count);
            pageRows.Children.Add(row);
        }
        column.Children.Add(OverSlidingFill(project.Id, pageRows, selectedPage));
        moduleLook = module =>
        {
            var own = tasks.Where(task => task.ModuleId == module.Id).ToList();
            var (ringParts, total) = ModuleProgress.Of(own, lanes);
            return (Ring(module.Id, ringParts, total), ModuleProgress.Summary(ringParts, total),
                total == 0 ? "" : Parts.Progress(own).Percent);
        };
        var pinned = Model.PinnedItems(project.Id).Select(item => PinnedRow(project, item)).Concat(Model.PinnedDesigns(project.Id).Select(PinnedRow)).ToList();
        if (pinned.Count > 0)
        {
            column.Children.Add(Section("pinned", "Pinned", pinned));
        }
        if (shell.Settings.Bool(SettingKey.SidebarShowsPlanning))
        {
            if (modules.Count > 0)
            {
                column.Children.Add(Section("modules", "Modules", modules.Select(module =>
                {
                    var selected = isCurrent && ShownTab == ProjectTab.WorkItems && Model.ModuleFilter == module.Id;
                    var row = ModuleRow($"sidebar-module-{module.Name}", module, selected, () =>
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(module: module);
                    });
                    Cursors.Menu[row] = Parts.ModuleMenu(shell, module);
                    return (FrameworkElement)row;
                }).ToList(), ("New module", "sidebar-add-module", () => Model.NewModule(project))));
            }
            if (labels.Count > 0)
            {
                column.Children.Add(Section("labels", "Labels", labels.Select(label =>
                {
                    var selected = isCurrent && ShownTab == ProjectTab.WorkItems && Model.LabelFilter.Count == 1 && Model.LabelFilter.Contains(label.Id);
                    var count = openTasks.Count(task => task.LabelIds.Contains(label.Id));
                    return (FrameworkElement)Row($"sidebar-label-{label.Name}", label.Name, selected, () =>
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(label: label);
                    }, new Grid { Width = 16, Children = { Ui.Dot(Theme.Label(label.Color), 8).Center() } }, Count(count.ToString()), $"{label.Name}, {count}");
                }).ToList(), ("Edit labels", "sidebar-edit-labels", () => Model.OpenProjectSettings(project, ProjectSection.Labels))));
            }
        }
        // The header and the button stay; what is under them scrolls.
        var scroll = Ui.Scroll(column);
        if (scrolled.TryGetValue(project.Id, out var offset) && offset > 0) scroll.Loaded += (_, _) => scroll.ChangeView(null, offset, null, true);
        scroll.ViewChanged += (_, _) => scrolled[project.Id] = scroll.VerticalOffset;
        var card = new Border();

        // What the rows count and the card says, read from the model as it is now.
        void Write()
        {
            var now = Model.TasksFor(project.Id);
            var open = 0;
            var late = 0;
            foreach (var task in now)
            {
                if (task.Status == TaskStatus.Done) continue;
                open++;
                if (task.DueDate is { } due && Day.IsOverdue(due)) late++;
            }
            void Says(ProjectTab tab, string count, string words, string? tip = null, Brush? ink = null)
            {
                var (row, text) = shown[tab];
                text.Text = count;
                text.Foreground = ink ?? tertiaryInk;
                ToolTipService.SetToolTip(text, tip);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, words);
            }
            // Late tasks: the count is in the Late color, and says how many.
            Says(ProjectTab.WorkItems, open.ToString(), $"{ProjectTab.WorkItems.Title()}, {open} open" + (late > 0 ? $", {late} late" : ""),
                late > 0 ? $"{late} late" : null, late > 0 ? lateInk : null);
            var canvases = Model.Canvases.Counts(project.Id);
            var comments = canvases.OpenComments == 0 ? "" : $", {canvases.OpenComments} open {(canvases.OpenComments == 1 ? "comment" : "comments")}";
            Says(ProjectTab.Canvas, canvases.Canvases.ToString(), $"{ProjectTab.Canvas.Title()}, {canvases.Canvases} {(canvases.Canvases == 1 ? "page" : "pages")}{comments}", comments.Length == 0 ? null : comments[2..]);
            var moduleCount = Model.ModulesFor(project.Id).Count;
            Says(ProjectTab.Modules, "", $"{ProjectTab.Modules.Title()}, {moduleCount}");
            card.Child = BottomCard(project, now);
        }
        Write();
        refresh[project.Id] = Write;

        var page = Ui.Rows("auto,auto,*,auto", Header(project), NewItemButton(), scroll, card);
        page.Background = Ui.Transparent;
        Cursors.Menu[page] = Parts.ProjectMenu(shell, project);
        return page;
    }

    /// The space between Home and the project's own pages.
    private const double PageGap = 12;

    /// The pages' rows over one fill, which slides from the row that was selected to the one that is
    /// (180 ms, on the compositor): Home is row 0, the project's pages come after the gap.
    private Grid OverSlidingFill(string projectId, StackPanel rows, int selected)
    {
        static float At(int row) => (float)(row == 0 ? 0 : PageGap + row * RowHeight);
        var fill = new Border
        {
            Height = RowHeight,
            CornerRadius = new CornerRadius(6),
            Background = selectedFill,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Visibility = selected < 0 ? Visibility.Collapsed : Visibility.Visible,
        };
        if (selected < 0) return new Grid { Children = { fill, rows } };
        fill.Translation = new System.Numerics.Vector3(0, At(selected), 0);
        // Only on the page it was on: arriving at another project, the fill is simply where it belongs.
        if (shownPage.Project == projectId && shownPage.Row != selected && shownPage.Row >= 0)
        {
            fill.Translation = new System.Numerics.Vector3(0, At(shownPage.Row), 0);
            fill.Loaded += (_, _) => Motion.Slide(fill, 0, 180, y: At(selected));
        }
        shownPage = (projectId, selected);
        return new Grid { Children = { fill, rows } };
    }

    /// A module's progress ring. When its numbers changed since the page was last built, the
    /// parts move from the shares they had to the ones they have (300 ms).
    private FrameworkElement Ring(string moduleId, IReadOnlyList<ProgressPart> parts, int total)
    {
        var now = parts.Select(part => (Part: part with { Count = 0 }, Share: total > 0 ? (double)part.Count / total : 0)).ToList();
        var host = new Border { Width = 16, Height = 16, Child = Parts.ProgressRing(parts, total, primaryInk) };
        if (!ringsBefore.TryGetValue(moduleId, out var before))
        {
            shownRings.TryGetValue(moduleId, out before);
            ringsBefore[moduleId] = before;
        }
        if (before is not null && !before.SequenceEqual(now))
        {
            // Every part of either ring, in the ring's order: Done, then the In Progress lanes from the one nearest Done.
            var all = before.Concat(now).Select(item => item.Part).Distinct()
                .OrderBy(part => part.Status == TaskStatus.Done ? 0 : 1).ThenByDescending(part => part.Step).ToList();
            static double Of(List<(ProgressPart Part, double Share)> shares, ProgressPart part) => shares.FirstOrDefault(item => item.Part == part).Share;
            // A frame is drawn outside a render: the status colors need the sidebar's own light or dark.
            void Draw(double progress) => InSidebarColors(() => host.Child = Parts.ProgressRing(
                all.Select(part => part with { Count = (int)Math.Round((Of(before, part) + (Of(now, part) - Of(before, part)) * progress) * 1000) })
                    .Where(part => part.Count > 0).ToList(), 1000, primaryInk));
            Draw(0);
            new FrameAnimation().Start(240, Draw, () => InSidebarColors(() => host.Child = Parts.ProgressRing(parts, total, primaryInk)));
        }
        shownRings[moduleId] = now;
        return host;
    }

    private void InSidebarColors(Action draw)
    {
        var saved = Ui.IsDark;
        Ui.IsDark = shell.Backdrop.SidebarIsDark();
        try
        {
            draw();
        }
        finally
        {
            Ui.IsDark = saved;
        }
    }

    /// The item the Up next card shows for a project: the one an agent is working on, when there
    /// is one, else the top To Do item, which is what `tavlane next` gives.
    // ponytail: the core's `home` call reads every project to give this one item, once per reload;
    // a `next` call for one project if reloads get slow on a store with thousands of items.
    private TaskItem? NextFor(string projectId, IReadOnlyList<TaskItem> tasks)
    {
        if (!shell.Settings.Bool(SettingKey.SidebarShowsUpNext)) return null;
        return tasks.FirstOrDefault(task => task.AgentSession == AgentSession.Working && task.Status != TaskStatus.Done)
            ?? Model.Home.Projects.FirstOrDefault(numbers => numbers.ProjectId == projectId)?.UpNext;
    }

    /// The card at the bottom: the task an agent is working on, with a dot that breathes, or else
    /// what is up next. A click opens the task. Nothing when there is neither, or the setting is off.
    private FrameworkElement? BottomCard(Project project, IReadOnlyList<TaskItem> tasks)
    {
        if (NextFor(project.Id, tasks) is not { } task) return null;
        var working = task.AgentSession == AgentSession.Working;
        var id = $"{project.Key}-{task.Number}";
        FrameworkElement caption;
        if (working)
        {
            caption = Ui.Row(7, LiveDot(), Ui.Text($"{task.Agent} is working", 12, null, secondaryInk).Id("sidebar-up-next-agent", Model.ActorTitle(task.Agent)));
        }
        else
        {
            var late = task.DueDate is { } day && Day.IsOverdue(day);
            caption = Ui.Text("Up next" + (task.DueDate is { } due ? $" \u00B7 {(late ? "late, " : "due ")}{Day.Label(due)}" : ""), 12, null,
                late ? lateInk : secondaryInk);
        }
        var says = $"{(working ? "Working now" : "Up next")}: {id} {task.Title}"
            + (working ? $", {Model.ActorTitle(task.Agent)}" : task.DueDate is { } date ? $", due {Day.Label(date)}" : "");
        var card = new Button
        {
            Content = Ui.Column(4, caption, Ui.Text(task.Title, 13, FontWeights.SemiBold, primaryInk)),
            Background = cardFill,
            BorderBrush = hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 9),
            Margin = new Thickness(Pad, 4, Pad, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.Id("sidebar-up-next", says).Tip($"Open {id}");
        card.Resources["ButtonBackgroundPointerOver"] = cardHoverFill;
        card.Resources["ButtonBackgroundPressed"] = cardHoverFill;
        card.Resources["ButtonBorderBrushPointerOver"] = hairline;
        card.Resources["ButtonBorderBrushPressed"] = hairline;
        card.Click += (_, _) => Model.Open(task);
        return card;
    }

    /// The 7 px dot of an agent at work, in the accent; it breathes while it is on screen (`Motion.Live`).
    private static FrameworkElement LiveDot()
    {
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 7, Height = 7, Fill = Ui.Accent, VerticalAlignment = VerticalAlignment.Center };
        dot.Loaded += (_, _) => Motion.Live(dot);
        return dot;
    }

    /// The project switcher, 44 px: the project's tile (a click changes the icon), its name, which
    /// opens the list of projects, and Search at the right. A right-click is the project's menu.
    private FrameworkElement Header(Project project)
    {
        var tile = Parts.ProjectTile(project, 20);
        if (Model.CreatedProjectId == project.Id)
        {
            Model.CreatedProjectId = null;
            tile.Loaded += (_, _) => Motion.Arrive(tile, 0.9f);
        }
        var icon = new Button
        {
            Content = tile,
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
        }.Tip("Change icon").Id("sidebar-project-icon", $"{project.Name}, change icon");
        icon.Click += (_, _) => Model.ChangeIcon(project);
        iconAnchors[project.Id] = icon;

        FrameworkElement name;
        if (Model.RenamingProjectId == project.Id)
        {
            var box = new TextBox { Text = project.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }.Id("sidebar-rename-project");
            var done = false;
            void Commit()
            {
                if (done) return;
                done = true;
                var text = box.Text.Trim();
                if (text.Length > 0 && text != project.Name) Model.RenameProject(project, text);
                else Model.RenamingProjectId = null;
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter) { Commit(); e.Handled = true; }
                if (e.Key == VirtualKey.Escape) { done = true; Model.RenamingProjectId = null; e.Handled = true; }
            };
            box.LostFocus += (_, _) => Commit();
            box.Loaded += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            };
            name = box;
        }
        else
        {
            var shown = project.Name.Length == 0 ? "Untitled" : project.Name;
            var switcher = new Button
            {
                Content = Ui.Columns("*,auto",
                    Ui.Text(shown, 13, FontWeights.SemiBold, primaryInk).Id("sidebar-project-name"),
                    Icons.Of(LineIcon.ChevronUpDown, tertiaryInk, 14).Margin(4, 0, 0, 0)),
                Height = 32,
                MinHeight = 0,
                Padding = new Thickness(4, 0, 6, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            }.Id("sidebar-project-switch", $"{shown}, projects").Tip("Projects (Ctrl P)");
            switcher.Click += (_, _) => Model.ShowProjectList();
            rowsById.TryAdd("sidebar-project-switch", switcher);
            name = switcher;
        }
        listAnchors[project.Id] = name;
        var header = Ui.Columns("auto,*,auto", icon, name,
            Quiet(LineIcon.Search, "Search (Ctrl K)", () => Model.IsSearching = true, "sidebar-search").Margin(2, 0, 0, 0));
        header.Height = 44;
        header.Margin = new Thickness(Pad - 2, 0, Pad, 0);
        header.Background = Ui.Transparent;
        header.Resources["ButtonBackgroundPointerOver"] = hoverFill;
        header.Resources["ButtonBackgroundPressed"] = selectedFill;
        Cursors.Menu[header] = Parts.ProjectMenu(shell, project);
        headerAnchors[project.Id] = header;
        return header;
    }

    /// An icon button, 28 by 28, in the second text color: the header's, the bottom row's, a section's.
    private Button Quiet(LineIcon icon, string tip, Action click, string id, double size = LineIcons.Grid)
    {
        var button = new Button
        {
            Content = Icons.Of(icon, secondaryInk, size),
            Width = 28,
            Height = 28,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            VerticalAlignment = VerticalAlignment.Center,
        }.Tip(tip).Id(id, tip);
        button.Resources["ButtonBackgroundPointerOver"] = hoverFill;
        button.Resources["ButtonBackgroundPressed"] = selectedFill;
        button.Click += (_, _) => click();
        return button;
    }

    /// New task: an edge button, 30 px, with its shortcut written at the right.
    private Button NewItemButton()
    {
        var shortcut = new Border
        {
            BorderBrush = hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Ctrl N", FontSize = 11, LineHeight = 16, Foreground = tertiaryInk },
        };
        var button = new Button
        {
            Content = Ui.Columns("auto,*,auto",
                Icons.Of(LineIcon.Plus, primaryInk).Margin(0, 0, 6, 0),
                Ui.Text("New task", 13, null, primaryInk),
                shortcut),
            Height = RowHeight,
            MinHeight = 0,
            CornerRadius = new CornerRadius(6),
            Background = cardFill,
            BorderBrush = edge,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 0, 6, 0),
            Margin = new Thickness(Pad, 4, Pad, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.Id("sidebar-new-item", "New task").Tip("New task (Ctrl N)");
        button.Resources["ButtonBackgroundPointerOver"] = cardHoverFill;
        button.Resources["ButtonBackgroundPressed"] = cardHoverFill;
        button.Resources["ButtonBorderBrushPointerOver"] = edge;
        button.Resources["ButtonBorderBrushPressed"] = edge;
        button.Click += (_, _) => Model.BeginNewTask();
        rowsById.TryAdd("sidebar-new-item", button);
        return button;
    }

    /// Where the icon picker opens for the project that isn't there yet: the New project page's tile.
    public void RegisterDraftIcon(FrameworkElement icon) => iconAnchors[AppModel.DraftId] = icon;

    private readonly Dictionary<string, FrameworkElement> iconAnchors = new();
    private readonly Dictionary<string, FrameworkElement> headerAnchors = new();
    /// Where the list of all projects opens from: each page's project name.
    private readonly Dictionary<string, FrameworkElement> listAnchors = new();

    private FrameworkElement PinnedRow(Project project, PinnedItem item)
    {
        FrameworkElement row;
        if (item.Task is { } task)
        {
            var selected = Model.SelectedTaskId == task.Id;
            row = Row($"sidebar-pin-{Model.Identifier(task)}", task.Title, selected, () => Model.Open(task), PinIcon(task));
            Cursors.Menu[row] = Ui.Menu(
                Ui.Item("Open", () => Model.Open(task), LineIcon.Expand),
                Ui.Item("Unpin from sidebar", () => Model.Unpin(PinKind.Task, task.Id), LineIcon.Pin),
                Ui.Separator(),
                Ui.Item("Move up", () => Model.MovePin(item.Pin.Id, Index(project, item) - 1), LineIcon.ChevronUp),
                Ui.Item("Move down", () => Model.MovePin(item.Pin.Id, Index(project, item) + 1), LineIcon.ChevronDown));
        }
        else
        {
            var module = item.Module!;
            row = ModuleRow($"sidebar-pin-module-{module.Name}", module, false, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ShowWorkItems(module: module);
            });
            Cursors.Menu[row] = Ui.Menu(
                Ui.Item("Show its tasks", () =>
                {
                    Model.Destination = Destination.Project(project.Id);
                    Model.ShowWorkItems(module: module);
                }, LineIcon.WorkItems),
                Ui.Item("Unpin from sidebar", () => Model.Unpin(PinKind.Module, module.Id), LineIcon.Pin),
                Ui.Separator(),
                Ui.Item("Move up", () => Model.MovePin(item.Pin.Id, Index(project, item) - 1), LineIcon.ChevronUp),
                Ui.Item("Move down", () => Model.MovePin(item.Pin.Id, Index(project, item) + 1), LineIcon.ChevronDown));
        }
        row.CanDrag = true;
        row.AllowDrop = true;
        row.DragStarting += (_, e) =>
        {
            e.Data.SetText("pin:" + item.Pin.Id);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        row.DragOver += (_, e) => e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        row.Drop += async (_, e) =>
        {
            var text = await e.DataView.GetTextAsync();
            if (text.StartsWith("pin:", StringComparison.Ordinal)) Model.MovePin(text[4..], Index(project, item));
        };
        return row;
    }

    private bool IsOpen(PinnedDesign item) => Model.ProjectTab == ProjectTab.Canvas && !Model.Destination.IsHome
        && (item.IsPage ? !Model.ShowsPrototype && Model.OpenCanvasId == item.Id : Model.ShowsPrototype && Model.OpenPrototype is { } open && Model.Identifier(open) == item.Id);

    /// A pinned design page or prototype. They come after the tasks and modules, in the order they were pinned.
    private FrameworkElement PinnedRow(PinnedDesign item)
    {
        var row = Row($"sidebar-pin-{item.Id}", item.Name, IsOpen(item), item.Open, Icons.Of(item.IsPage ? LineIcon.Canvas : LineIcon.Prototypes, secondaryInk, 16));
        Cursors.Menu[row] = Ui.Menu(
            Ui.Item("Open", item.Open, LineIcon.Expand),
            Ui.Item("Unpin from sidebar", () => Parts.TogglePin(Model, item.Key), LineIcon.Pin));
        return row;
    }

    /// A pinned task shows its status, so the sidebar says how far it is.
    private FrameworkElement PinIcon(TaskItem task) =>
        Model.LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Id == task.LaneId) is { } lane ? Parts.LaneIcon(Model, lane) : Parts.StatusIcon(task.Status);

    private int Index(Project project, PinnedItem item) =>
        Model.PinsFor(project.Id).ToList().FindIndex(pin => pin.Id == item.Pin.Id);

    /// A folding group of rows: its title with a chevron that shows while it is folded or under the pointer or the keyboard, an action that
    /// does the same, and the rows, in line with the pages above.
    private FrameworkElement Section(string key, string title, List<FrameworkElement> rows, (string Tip, string Id, Action Run)? add = null)
    {
        HashSet<string> Folded() => shell.Settings.String(SettingKey.FoldedSidebarSections).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var isFolded = Folded().Contains(key);
        var chevron = Icons.Of(LineIcon.ChevronDown, tertiaryInk, 12);
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        chevron.RenderTransform = new RotateTransform { Angle = isFolded ? -90 : 0 };
        var caption = new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = tertiaryInk,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var fold = new Button
        {
            Content = Ui.Row(6, caption, chevron),
            Height = 26,
            MinHeight = 0,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(6),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        }.Id($"sidebar-section-{key}", $"{title}, {(isFolded ? "collapsed" : "expanded")}");
        rowsById.TryAdd($"sidebar-section-{key}", fold);
        if (!isFolded)
        {
            chevron.Opacity = 0;
            fold.PointerEntered += (_, _) => chevron.Opacity = 1;
            fold.PointerExited += (_, _) => chevron.Opacity = 0;
            fold.GotFocus += (_, _) => chevron.Opacity = 1;
            fold.LostFocus += (_, _) => chevron.Opacity = 0;
        }
        // Folding: the rows close by height with a fade and the chevron turns with them (200 ms), then
        // the page is rebuilt without them. Unfolding: the page is rebuilt with them, and they open.
        Border? hanging = null;
        var turn = (RotateTransform)chevron.RenderTransform;
        var full = rows.Count * RowHeight;
        void Lay(double open)
        {
            turn.Angle = -90 * (1 - open);
            if (hanging is null) return;
            hanging.Opacity = open;
            if (open >= 1)
            {
                hanging.ClearValue(FrameworkElement.HeightProperty);
                hanging.Clip = null;
                return;
            }
            hanging.Height = full * open;
            hanging.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 4000, full * open) };
        }
        var busy = false;
        fold.Click += (_, _) =>
        {
            if (busy) return;
            busy = true;
            void Save()
            {
                // Read again: another section may have folded while this one was closing.
                var folded = Folded();
                if (isFolded ? !folded.Remove(key) : !folded.Add(key)) return;
                shell.Settings.Set(SettingKey.FoldedSidebarSections, string.Join(",", folded));
            }
            if (isFolded)
            {
                unfolding = key;
                Save();
                return;
            }
            new FrameAnimation().Start(200, progress => Lay(1 - progress), Save);
        };
        Button? action = null;
        if (add is { } does)
        {
            action = Quiet(LineIcon.Plus, does.Tip, does.Run, does.Id, 14);
        }
        var header = Ui.Columns("*,auto", fold, action);
        header.Margin = new Thickness(0, 12, 0, 1);
        header.Background = Ui.Transparent;
        if (action is not null) TaskChips.RevealOnHover(header, new[] { action });
        var column = Ui.Column(0, header);
        if (isFolded) return column;
        var list = new StackPanel();
        foreach (var row in rows) list.Children.Add(row);
        hanging = new Border { Child = list };
        column.Children.Add(hanging);
        if (unfolding == key)
        {
            Lay(0);
            new FrameAnimation().Start(200, Lay);
        }
        return column;
    }


    private readonly Border updateHost = new();
    private ProgressBar? updateLine;

    /// The news of an update, over the bottom icons on every page.
    internal void ShowUpdate()
    {
        var isNew = updateHost.Child is null;
        updateHost.Child = shell.Update is { } news ? UpdateCard(news) : null;
        if (isNew && updateHost.Child is not null) Motion.Reveal(updateHost, 0, 8, 160);
        RenderRail();
    }

    internal void ShowUpdateProgress(double value)
    {
        if (updateLine is not null) updateLine.Value = value;
    }

    private FrameworkElement UpdateCard(UpdateNews news)
    {
        updateLine = null;
        var title = Ui.Text(news.Title, 13, FontWeights.SemiBold, primaryInk, wrap: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        FrameworkElement more = new Border();
        if (!news.IsUnderWay || news.IsReady)
        {
            var button = Quiet(LineIcon.More, "When", () => { }, "update-more");
            button.Flyout = Ui.LazyMenu(() => Ui.Menu(
                Ui.Item("Later", shell.UpdateLater, id: "update-later"),
                Ui.Item("Not until I open the app again", shell.HideUpdates, id: "update-hide")));
            more = button;
        }
        var column = Ui.Column(6, Ui.Columns("*,auto", title, more));
        if (news.Text.Length > 0) column.Children.Add(Ui.Text(news.Text, 12, null, secondaryInk, wrap: true));
        if (news.Progress is { } progress)
        {
            updateLine = new ProgressBar { Minimum = 0, Maximum = 1, Value = progress, MinHeight = 2 }.Id("toast-progress", news.Title);
            column.Children.Add(updateLine);
        }
        var action = Ui.Button(news.Action, news.Run).Id(news.ActionId);
        action.HorizontalAlignment = HorizontalAlignment.Left;
        column.Children.Add(action.Margin(0, 2, 0, 0));
        var card = new Border
        {
            Child = column, Background = cardFill, BorderBrush = hairline, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 6, 10), Margin = new Thickness(Pad, 0, Pad, 8),
        }.Id("update-available", news.Text.Length > 0 ? $"{news.Title}. {news.Text}" : news.Title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(card, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        return card;
    }

    /// The row under every project's page: Settings, Archive, and at the right Hide sidebar. Icons only.
    private void RenderBottomBar()
    {
        bottomBar.Children.Clear();
        bottomBar.ColumnDefinitions.Clear();
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            bottomBar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var settings = Quiet(LineIcon.Settings, "Settings (Ctrl ,)", () =>
        {
            if (Model.ShowsSettings) Model.CloseSettings();
            else shell.OpenSettings();
        }, "spacebar-settings");
        var archive = Quiet(LineIcon.Archive, "Archive", () =>
        {
            if (Model.ShowsArchive) Model.CloseArchive();
            else shell.OpenArchive();
        }, "sidebar-archive");
        var hide = Quiet(LineIcon.Sidebar, "Hide sidebar (Ctrl S)", shell.ToggleSidebar, "sidebar-hide");
        Grid.SetColumn(archive, 1);
        Grid.SetColumn(hide, 3);
        bottomBar.Children.Add(settings);
        bottomBar.Children.Add(archive);
        bottomBar.Children.Add(hide);
        hideButton = hide;
    }

    /// The strip shown in place of a hidden sidebar: Search, New task, Home, the project's pages, what
    /// is pinned, and at the bottom the dot of an agent at work over Settings, Archive, and Show sidebar.
    private void RenderRail()
    {
        var focused = KeyboardRow();
        var made = new Dictionary<string, Button>(StringComparer.Ordinal);
        rail.Children.Clear();
        rail.RowDefinitions.Clear();
        rail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Button Icon(LineIcon icon, string tip, Action click, string id, bool selected = false)
        {
            var button = new Button
            {
                Content = Icons.Of(icon, selected ? primaryInk : secondaryInk),
                Width = 36,
                Height = RowHeight,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Background = selected ? selectedFill : Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Center,
            }.Tip(tip).Id(id, tip);
            button.Resources["ButtonBackgroundPointerOver"] = selected ? selectedFill : hoverFill;
            button.Resources["ButtonBackgroundPressed"] = selectedFill;
            button.Click += (_, _) => click();
            made[id] = button;
            return button;
        }
        // The first button sits in the title strip's height, like the switcher it stands in for.
        var column = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
        column.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        column.Children.Add(Icon(LineIcon.Search, "Search (Ctrl K)", () => Model.IsSearching = true, "rail-search"));
        var add = Icon(LineIcon.Plus, "New task (Ctrl N)", () => Model.BeginNewTask(), "rail-new-item").Margin(0, 5, 0, 12);
        // The same edge as New task has in the full sidebar.
        add.Background = cardFill;
        add.BorderBrush = edge;
        add.BorderThickness = new Thickness(1);
        add.Resources["ButtonBackgroundPointerOver"] = cardHoverFill;
        add.Resources["ButtonBorderBrushPointerOver"] = edge;
        add.Resources["ButtonBorderBrushPressed"] = edge;
        column.Children.Add(add);
        column.Children.Add(Icon(LineIcon.Home, "Home", () => Model.Destination = Destination.Home, "rail-home", Model.Destination.IsHome && !Covered).Margin(0, 0, 0, 12));
        var current = Pager.TargetId ?? Pager.CurrentId(Model);
        var project = current is null ? null : Model.ProjectWithId(current);
        if (project is not null)
        {
            var isCurrent = Model.Destination.ProjectId == project.Id && !Covered;
            foreach (var tab in ProjectTabs.All)
            {
                var opens = tab;
                column.Children.Add(Icon(tab.Icon(), tab.Title(), () =>
                {
                    Model.Destination = Destination.Project(project.Id);
                    Model.ProjectTab = opens;
                }, $"rail-tab-{AppSettings.RawValue(tab)}", isCurrent && ShownTab == tab));
            }
        }
        if (project is not null)
        {
            foreach (var item in Model.PinnedItems(project.Id).Take(6))
            {
                var title = item.Task?.Title ?? item.Module!.Name;
                var pin = Icon(LineIcon.Modules, title, () =>
                {
                    if (item.Task is { } task) Model.Open(task);
                    else
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(module: item.Module);
                    }
                }, $"rail-pin-{item.Pin.Id}");
                if (item.Task is { } pinned) pin.Content = PinIcon(pinned);
                column.Children.Add(pin);
            }
            foreach (var item in Model.PinnedDesigns(project.Id).Take(3)) column.Children.Add(Icon(item.IsPage ? LineIcon.Canvas : LineIcon.Prototypes, item.Name, item.Open, $"rail-pin-{item.Id}"));
        }
        rail.Children.Add(column);
        var atBottom = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 0, 8) };
        Grid.SetRow(atBottom, 1);
        rail.Children.Add(atBottom);
        if (shell.Update is { } news)
        {
            // The strip has no room for the card: it opens beside the icon.
            Button update = null!;
            update = Icon(LineIcon.Refresh, news.Title, () => Ui.Flyout(update, UpdateCard(news).Width(240), FlyoutPlacementMode.Right), "rail-update");
            atBottom.Children.Add(update);
        }
        var loaded = project is not null && (project.Id == Model.SelectedProject?.Id || Model.Destination.IsHome);
        var working = loaded ? Model.TasksFor(project!.Id).FirstOrDefault(task => task.AgentSession == AgentSession.Working && task.Status != TaskStatus.Done) : null;
        if (working is not null) atBottom.Children.Add(RailLive(working));
        atBottom.Children.Add(Icon(LineIcon.Settings, "Settings (Ctrl ,)", () =>
        {
            if (Model.ShowsSettings) Model.CloseSettings();
            else shell.OpenSettings();
        }, "rail-settings", Model.ShowsSettings));
        atBottom.Children.Add(Icon(LineIcon.Archive, "Archive", () =>
        {
            if (Model.ShowsArchive) Model.CloseArchive();
            else shell.OpenArchive();
        }, "rail-archive", Model.ShowsArchive));
        showButton = Icon(LineIcon.Sidebar, "Show sidebar (Ctrl S)", shell.ToggleSidebar, "rail-show");
        atBottom.Children.Add(showButton);
        KeepFocus(focused, made);
    }

    private Button RailLive(TaskItem working)
    {
        var live = new Button
        {
            Content = LiveDot(),
            Width = 32,
            Height = 32,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center,
        }.Tip($"{working.Agent} is working: {working.Title}").Id("rail-live", $"{working.Agent} is working: {working.Title}");
        live.Resources["ButtonBackgroundPointerOver"] = hoverFill;
        live.Click += (_, _) => Model.Open(working);
        return live;
    }


    private string? RequestedFlyoutKey()
    {
        if (Model.ThemeEditorProjectId is { } themeId) return "theme:" + themeId;
        if (Model.IconEditorProjectId is { } iconId) return "icon:" + iconId;
        return Model.IsShowingProjectList ? "list" : null;
    }

    private void SyncFlyouts()
    {
        var key = RequestedFlyoutKey();
        Func<(FrameworkElement Anchor, UIElement Content, FlyoutPlacementMode Placement)?>? build = null;
        // The theme panel is always in one place, whatever it was opened from: right of the sidebar,
        // 4 px under the title strip. The window's own overlay is its anchor, which is there with the sidebar hidden too.
        Windows.Foundation.Point? at = null;
        if (Model.ThemeEditorProjectId is { } themeId)
        {
            at = new Windows.Foundation.Point(Model.Projects.Count == 0 ? 12 :
                Math.Clamp(shell.Settings.Double(SettingKey.SidebarWidth), Tavlane.Core.Sidebar.MinWidth, Tavlane.Core.Sidebar.MaxWidth) + 6, 48);
            build = () => Model.ProjectWithId(themeId) is { } project
                ? (shell.Overlay, ThemeEditor.Build(shell, project), FlyoutPlacementMode.BottomEdgeAlignedLeft)
                : null;
        }
        else if (Model.IconEditorProjectId is { } iconId)
        {
            build = () => iconAnchors.TryGetValue(iconId, out var anchor) && Model.ProjectWithId(iconId) is { } project
                ? (anchor, IconPicker.Build(shell, project, icon => ApplyIcon(project.Id, icon)), FlyoutPlacementMode.RightEdgeAlignedTop)
                : null;
        }
        else if (Model.IsShowingProjectList)
        {
            // Under the project's name; from the sidebar itself on a page without one (no projects).
            var shown = Pager.TargetId ?? Pager.CurrentId(Model);
            var anchor = shown is not null && listAnchors.TryGetValue(shown, out var name) && name.IsLoaded ? name : root.IsLoaded ? root : rail;
            build = () => (anchor, ProjectList.Build(shell), ReferenceEquals(anchor, root) || ReferenceEquals(anchor, rail) ? FlyoutPlacementMode.RightEdgeAlignedTop : FlyoutPlacementMode.BottomEdgeAlignedLeft);
        }
        if (key == openFlyoutKey) return;
        if (openFlyout is not null)
        {
            var closing = openFlyout;
            var closingKey = openFlyoutKey;
            openFlyout = null;
            openFlyoutKey = null;
            closing.Hide();
            if (closingKey?.StartsWith("theme:", StringComparison.Ordinal) == true)
                Model.SaveTheme(closingKey["theme:".Length..]);
        }
        if (key is null || build is null) return;
        var parts = build();
        if (parts is null) return;
        var (anchorElement, content, placement) = parts.Value;
        if (!anchorElement.IsLoaded)
        {
            anchorElement.Loaded += Retry;
            void Retry(object sender, RoutedEventArgs e)
            {
                anchorElement.Loaded -= Retry;
                SyncFlyouts();
            }
            return;
        }
        var flyout = new Flyout
        {
            // Kept inside the window: in a window of its own a popup never shows the hand (OB-27).
            Content = content, Placement = placement, ShowMode = FlyoutShowMode.Standard,
        };
        Cursors.Watch(content);
        flyout.FlyoutPresenterStyle = FlyoutStyle();
        var flyoutKey = key;
        flyout.Opened += (_, _) => shell.LieOverTitleBar((FrameworkElement)content);
        ((FrameworkElement)content).SizeChanged += (_, _) => { if (openFlyout == flyout && flyout.IsOpen) shell.LieOverTitleBar((FrameworkElement)content); };
        flyout.Closed += (_, _) =>
        {
            // Another one may have opened in its place.
            if (openFlyout is null || openFlyout == flyout) shell.LieOverTitleBar(null);
            if (openFlyoutKey != flyoutKey) return;
            openFlyout = null;
            openFlyoutKey = null;
            Closed(flyoutKey);
        };
        openFlyout = flyout;
        openFlyoutKey = key;
        if (at is { } place)
        {
            // It grows from its top left corner, by our own movement and not the system's.
            flyout.AreOpenCloseAnimationsEnabled = false;
            flyout.Opened += (_, _) => Motion.PopIn((FrameworkElement)content);
            flyout.ShowAt(anchorElement, new FlyoutShowOptions { Position = place, Placement = placement });
        }
        else flyout.ShowAt(anchorElement);
    }

    private static Style FlyoutStyle()
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 640.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 720.0));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        return style;
    }

    private void Closed(string key)
    {
        if (key.StartsWith("theme:", StringComparison.Ordinal))
        {
            var id = key["theme:".Length..];
            if (Model.ThemeEditorProjectId == id)
            {
                Model.SaveTheme(id);
                Model.ThemeEditorProjectId = null;
            }
        }
        else if (key.StartsWith("icon:", StringComparison.Ordinal))
        {
            if (Model.IconEditorProjectId == key["icon:".Length..]) Model.IconEditorProjectId = null;
        }
        else if (key == "list")
        {
            Model.IsShowingProjectList = false;
        }
    }

    private void ApplyIcon(string projectId, string icon)
    {
        if (projectId == AppModel.DraftId)
        {
            Model.EditDraft(draft => draft with { Icon = icon });
            return;
        }
        if (Model.ProjectWithId(projectId) is { } project) Model.UpdateProject(project with { Icon = icon });
    }
}

public sealed class SidebarPager : IPager
{
    private readonly MainWindow shell;
    private readonly SidebarView sidebar;
    private readonly TranslateTransform currentShift = new();
    private readonly TranslateTransform neighborShift = new();
    private string? anchorId;
    private string? neighborId;
    private double side = 1;
    private double offset;
    private string? pendingTarget;
    private bool landed;
    private readonly SpringAnimation slide = new();
    private bool committingSlide;
    private long lastShiftWheel;
    private int shiftDelta;
    private bool shiftCommitted;
    private double velocity;
    private long lastWheel;
    private DispatcherTimer? release;
    private FrameworkElement? currentPage;
    private FrameworkElement? neighborPage;

    public double Width { get; set; } = 250;
    public int Direction => Math.Sign(side);
    public string? TargetId => pendingTarget;
    internal string? AnchorId => anchorId;
    internal string? NeighborId => neighborId;

    public SidebarPager(MainWindow shell, SidebarView sidebar)
    {
        this.shell = shell;
        this.sidebar = sidebar;
    }

    public string? CurrentId(AppModel model) => anchorId ?? model.SpaceId;

    public void Hold(string? id) => anchorId = id;

    private static List<string> Ids(AppModel model) => model.Projects.Select(project => project.Id).ToList();

    public void Show(string id, AppModel model)
    {
        release?.Stop();
        FinishPending(model);
        var current = CurrentId(model);
        if (current is null || current == id)
        {
            model.LandPager(id);
            shell.Invalidate();
            return;
        }
        var ids = Ids(model);
        var forward = ids.IndexOf(id) > ids.IndexOf(current);
        anchorId = current;
        neighborId = id;
        side = forward ? 1 : -1;
        offset = 0;
        pendingTarget = id;
        landed = true;
        model.LandPager(id);
        Animate(-side * Width, SpringParameters.Snappy);
        shell.Invalidate();
    }

    public void ShowAdjacent(int step)
    {
        var model = shell.Model;
        var ids = Ids(model);
        var current = pendingTarget ?? CurrentId(model);
        var index = current is null ? -1 : ids.IndexOf(current);
        if (index < 0 || index + step < 0 || index + step >= ids.Count) return;
        Show(ids[index + step], model);
    }

    public void FinishPending(AppModel model)
    {
        if (!slide.IsRunning && pendingTarget is null && anchorId is null) return;
        var target = pendingTarget;
        slide.Stop();
        if (target is not null && !landed) model.LandPager(target);
        Reset();
    }

    private void Reset()
    {
        anchorId = null;
        neighborId = null;
        pendingTarget = null;
        offset = 0;
        committingSlide = false;
        currentShift.X = 0;
        neighborShift.X = 0;
        shell.Backdrop.Blend = (null, 0);
    }

    public void RenderPages(Grid pages)
    {
        var model = shell.Model;
        var current = sidebar.Page(CurrentId(model));
        if (neighborId is null && pages.Children.Count == 1 && ReferenceEquals(pages.Children[0], current))
        {
            Apply();
            return;
        }
        pages.Children.Clear();
        current.RenderTransform = currentShift;
        pages.Children.Add(current);
        currentPage = current;
        neighborPage = null;
        if (neighborId is not null)
        {
            var neighbor = sidebar.Page(neighborId);
            neighbor.RenderTransform = neighborShift;
            pages.Children.Add(neighbor);
            neighborPage = neighbor;
        }
        Apply();
    }

    private void Apply()
    {
        currentShift.X = offset;
        neighborShift.X = offset + side * Width;
        var progress = Width > 0 ? Math.Min(1, Math.Abs(offset) / Width) : 0;
        // The pages cross-fade as they slide: the one leaving thins out late, the one arriving fills in early.
        if (currentPage is not null) currentPage.Opacity = neighborId is null ? 1 : 1 - progress * progress;
        if (neighborPage is not null) neighborPage.Opacity = 1 - (1 - progress) * (1 - progress);
        var neighbor = neighborId is null ? null : shell.Model.ProjectWithId(neighborId);
        shell.Backdrop.Blend = (neighbor, neighborId is null ? 0 : progress);
        shell.Backdrop.Render();
        sidebar.ApplyTheme();
    }


    private void Animate(double target, SpringParameters spring, double? initialVelocity = null)
    {
        committingSlide = target != 0;
        slide.Snap(offset);
        slide.AnimateTo(target, spring, value =>
        {
            offset = value;
            Apply();
            if (!landed && pendingTarget is { } next && Width > 0 && Math.Abs(offset) >= Width * 0.85)
            {
                landed = true;
                shell.Model.LandPager(next);
            }
        }, () =>
        {
            var wasLanded = landed;
            Reset();
            if (wasLanded) sidebar.RenderPagesOnly();
            else shell.Invalidate();
        }, initialVelocity);
    }


    public void OnWheel(PointerRoutedEventArgs e, UIElement over)
    {
        var point = e.GetCurrentPoint(over);
        var shifted = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftShift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.RightShift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var horizontal = point.Properties.IsHorizontalMouseWheel;
        if ((!shifted && !horizontal) || !shell.Settings.Bool(SettingKey.SwipeBetweenProjects)) return;
        var delta = horizontal ? point.Properties.MouseWheelDelta : -point.Properties.MouseWheelDelta;
        if (delta == 0) return;
        e.Handled = true;
        var now = Environment.TickCount64;
        if (shifted || !Motion.Enabled)
        {
            if (now - lastShiftWheel >= 140) EndShiftScroll();
            lastShiftWheel = now;
            if (shiftCommitted) return;
            shiftDelta += delta;
            if (Math.Abs(shiftDelta) < 24) return;
            CommitShiftScroll(Math.Sign(shiftDelta));
            return;
        }

        var model = shell.Model;
        if (slide.IsRunning && committingSlide) return;
        var nextOffset = offset - delta * 0.65;
        var step = nextOffset <= 0 ? 1 : -1;
        if (anchorId is null || side != step)
        {
            var ids = Ids(model);
            var current = CurrentId(model);
            var index = current is null ? -1 : ids.IndexOf(current);
            if (index < 0) return;
            var next = index + step;
            anchorId = current;
            side = step;
            neighborId = next >= 0 && next < ids.Count ? ids[next] : null;
            shell.Invalidate();
        }
        slide.Stop();
        var elapsed = Math.Clamp(now - lastWheel, 12, 120);
        lastWheel = now;
        var move = -delta * 0.65;
        velocity = move / elapsed;
        var limit = neighborId is null ? Width * 0.12 : Width;
        offset = Math.Clamp(offset + (neighborId is null ? move * 0.4 : move), -limit, limit);
        if (neighborId is not null && Math.Sign(offset) == Math.Sign(side)) offset = 0;
        Apply();
        release ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(115) };
        release.Stop();
        release.Tick -= OnRelease;
        release.Tick += OnRelease;
        release.Start();
    }

    internal void EndShiftScroll()
    {
        shiftDelta = 0;
        shiftCommitted = false;
    }

    internal void CommitShiftScroll(int direction)
    {
        if (shiftCommitted) return;
        shiftCommitted = true;
        ShowAdjacent(direction);
    }

    private void OnRelease(object? sender, object e)
    {
        release?.Stop();
        var fraction = Width > 0 ? Math.Abs(offset) / Width : 0;
        var flick = Math.Abs(velocity) > 4 && Math.Sign(-velocity) == Math.Sign(side);
        var releaseVelocity = Math.Clamp(velocity * 1000, -3000, 3000);
        if (neighborId is not null && (fraction > 0.3 || flick))
        {
            pendingTarget = neighborId;
            landed = false;
            Animate(-side * Width, SpringParameters.Snappy, releaseVelocity);
        }
        else
        {
            pendingTarget = null;
            Animate(0, SpringParameters.Snappy, releaseVelocity);
        }
    }
}
