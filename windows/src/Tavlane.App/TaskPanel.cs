using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The open task, laid over the right of the page (OB-50): a bar, the title, the facts as one
/// wrapping row of buttons, who is working on it, the description, how to test, what it is linked
/// to, and its history folded to a line. It is built the first time a task opens and kept; a
/// render writes the task into it.
/// </summary>
public sealed class TaskPanel
{
    public const double DefaultWidth = 400;
    public const double MinWidth = 340;
    public const double MaxWidth = 640;

    private readonly MainWindow shell;
    private readonly Border root = new()
    {
        BorderThickness = new Thickness(1, 0, 0, 0),
        Shadow = new ThemeShadow(),
        Translation = new System.Numerics.Vector3(0, 0, 32),
        Visibility = Visibility.Collapsed,
    };
    private readonly Grid layout = new();
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly StackPanel body = new() { Padding = new Thickness(20, 4, 20, 24) };
    private readonly TextBlock identifier = Ui.Small("").Id("panel-id");
    private readonly TextBox title = new()
    {
        TextWrapping = TextWrapping.Wrap,
        FontSize = 20,
        FontWeight = FontWeights.SemiBold,
        PlaceholderText = "Title",
        AcceptsReturn = false,
        Padding = new Thickness(7, 3, 7, 4),
        Margin = new Thickness(-8, 0, -8, 12),
    };
    private readonly FlowPanel facts = new() { Spacing = 6, Margin = new Thickness(0, 0, 0, 18) };
    private readonly Border agentStrip = new()
    {
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 5, 8, 5),
        Margin = new Thickness(0, 0, 0, 18),
        Visibility = Visibility.Collapsed,
    };
    private readonly StackPanel howGroup = new() { Margin = new Thickness(0, 24, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock howHeading = Heading("How to test");
    private readonly StackPanel linked = new() { Margin = new Thickness(0, 24, 0, 0) };
    private readonly StackPanel historyList = new() { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    private Button historyToggle = null!;
    private Grid historyLine = null!;
    private readonly Border historyWho = new() { VerticalAlignment = VerticalAlignment.Center };
    private MarkdownEditor notes = null!;
    private MarkdownEditor howToTest = null!;
    private TaskAttachments attachments = null!;
    private Grid? bar;
    private bool built;
    private string? taskId;
    private readonly TaskFacts pick;
    private TaskText? text;
    private bool? renderedDark;
    private bool historyOpen;
    private bool addingHow;
    private long dataRevision;
    private string? lastRenderKey;
    private string? cachedHistoryKey;
    /// Whose changes History shows: null is everyone's. Forgotten when another item opens.
    private string? historyActor;
    private IReadOnlyList<TaskChange>? cachedHistory;

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;

    public TaskPanel(MainWindow shell)
    {
        this.shell = shell;
        Model.Reloaded += () => dataRevision++;
        root.Id("task-panel", "Task");
        root.Child = layout;
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        pick = new TaskFacts(shell, facts)
        {
            HasHow = () => howGroup.Visibility == Visibility.Visible,
            AddHow = () =>
            {
                addingHow = true;
                ShowHow();
                howToTest.Edit();
            },
        };
        // Escape closes the panel from anywhere in it, once a field that takes it back first has had it.
        root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || e.Handled) return;
            e.Handled = true;
            Model.SelectedTaskId = null;
        };
    }

    /// Everything in the panel, made when the first task opens: the window starts without the two editors.
    private void Build()
    {
        built = true;
        notes = new MarkdownEditor(shell) { Placeholder = "Add a description…", ToolbarWhileEditing = true };
        howToTest = new MarkdownEditor(shell, inputId: "panel-how-to-test", inputName: "How to test")
        {
            Placeholder = "Setup, steps, expected results, and edge cases",
            MinEditorHeight = 72,
            ToolbarWhileEditing = true,
        };
        attachments = new TaskAttachments(shell, notes, howToTest);
        notes.TakeDrops(root);
        notes.Element.Id("panel-notes", "Description");
        title.Id("panel-title", "Title");
        text = new TaskText(Model, title, notes, howToTest, attachments);
        howToTest.FocusLost += () =>
        {
            addingHow = false;
            ShowHow();
        };

        historyToggle = Ui.Subtle(new Grid(), () =>
        {
            historyOpen = !historyOpen;
            if (Model.SelectedTask is { } task) RenderHistory(task);
        }).Id("panel-history-toggle");
        historyToggle.Height = 32;
        historyToggle.Padding = new Thickness(8, 0, 8, 0);
        historyLine = Ui.Columns("auto,*,auto", historyToggle, null, historyWho);
        historyLine.Margin = new Thickness(-8, 24, 0, 0);
        historyList.Id("panel-history", "Task history");

        howGroup.Children.Add(howHeading.Margin(0, 0, 0, 8));
        howGroup.Children.Add(howToTest.Element);
        attachments.Element.Margin = new Thickness(0, 12, 0, 0);
        foreach (var part in new UIElement[] { title, facts, agentStrip, notes.Element, attachments.Element, howGroup, linked, historyLine, historyList })
        {
            body.Children.Add(part);
        }
        scroll.Content = body;
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
    }

    private static TextBlock Heading(string text) => Ui.Text(text, 13, FontWeights.SemiBold);

    /// The 48 px bar: the id (a click copies it), then Hand off, More, Open full page, and Close. Made
    /// again with the theme, since its icons are drawn in the theme's ink.
    private Grid BuildBar()
    {
        var copy = Ui.Subtle(identifier, () =>
        {
            if (Model.SelectedTask is { } task) shell.CopyId(task);
        }).Tip("Copy id (Ctrl Shift C)").Id("panel-copy-id", "Copy id");
        copy.Height = 28;
        copy.Padding = new Thickness(8, 0, 8, 0);
        Button more = null!;
        var handOff = shell.HandOff.Button(() => Model.SelectedTask is { } task ? Model.Identifier(task) : null, ButtonKind.Quiet, "panel-hand-off");
        more = Ui.IconButton(LineIcon.More, "More", () =>
        {
            if (Model.SelectedTask is { } task) Parts.OpenTaskMenu(shell, task, fullPage: false).ShowAt(more);
        }).Id("panel-more");
        var expand = Ui.IconButton(LineIcon.Expand, "Open full page", () =>
        {
            if (Model.SelectedTask is { } task) Model.OpenTaskPage(task);
        }, "Ctrl O").Id("panel-expand");
        var close = Ui.IconButton(LineIcon.Close, "Close", () => Model.SelectedTaskId = null, "Esc").Id("panel-close");
        identifier.VerticalAlignment = VerticalAlignment.Center;
        var grid = Ui.Columns("auto,*,auto,auto,auto,auto", copy, null, handOff, more, expand, close);
        grid.ColumnSpacing = 2;
        grid.Padding = new Thickness(12, 0, 10, 0);
        return grid;
    }

    private void ApplyTheme()
    {
        renderedDark = Ui.IsDark;
        root.Background = Ui.Raised;
        root.BorderBrush = Ui.StrongLine;
        identifier.Foreground = Ui.TextTertiary;
        howHeading.Foreground = Ui.TextPrimary;
        // The title reads as a heading until the pointer or the caret is in it.
        title.Resources["TextControlBackground"] = Ui.Transparent;
        title.Resources["TextControlBorderBrush"] = Ui.Transparent;
        title.Resources["TextControlBackgroundPointerOver"] = Ui.Hover;
        title.Resources["TextControlBorderBrushPointerOver"] = Ui.Transparent;
        if (bar is not null)
        {
            // The id moves into the new bar's button.
            bar.Children.OfType<Button>().First().Content = null;
            layout.Children.Remove(bar);
        }
        bar = BuildBar();
        layout.Children.Add(bar);
        notes.RefreshTheme();
        howToTest.RefreshTheme();
    }

    private IReadOnlyList<TaskChange> HistoryFor(TaskItem task)
    {
        var key = $"{task.Id}|{dataRevision}";
        if (key == cachedHistoryKey && cachedHistory is not null) return cachedHistory;
        cachedHistoryKey = key;
        cachedHistory = Model.History(task);
        return cachedHistory;
    }

    public void FlushPending()
    {
        text?.Save();
    }

    /// The window closes.
    public void Leave() => text?.Leave(always: true);

    public void Render()
    {
        if (!Model.ShowsInspector || Model.SelectedTask is not { } task)
        {
            text?.Load(null);
            root.Visibility = Visibility.Collapsed;
            if (built) attachments.Render(null);
            taskId = null;
            lastRenderKey = null;
            cachedHistoryKey = null;
            cachedHistory = null;
            return;
        }
        if (!built) Build();
        var wasShown = root.Visibility == Visibility.Visible && taskId is not null;
        root.Visibility = Visibility.Visible;
        var isNew = task.Id != taskId;
        var renderKey = $"{task.Id}|{dataRevision}|{Ui.IsDark}|{Theme.HighContrast}";
        if (!isNew && renderKey == lastRenderKey) return;
        lastRenderKey = renderKey;
        taskId = task.Id;
        if (renderedDark != Ui.IsDark) ApplyTheme();
        identifier.Text = Model.Identifier(task);
        text!.Load(task);
        if (isNew)
        {
            historyActor = null;
            historyOpen = false;
            addingHow = false;
            scroll.ChangeView(null, 0, null, true);
            // Another card was chosen while the panel is open: its content comes in, the panel stays.
            if (wasShown) Motion.Reveal(body, 0, 0, 120);
        }
        pick.Row(task);
        RenderAgent(task);
        attachments.Render(task);
        RenderLinks(task);
        ShowHow();
        RenderHistory(task);
    }

    // ---- Agent ----

    /// Who holds the task, while an agent does. Agents claim; here a person can only take it back.
    private void RenderAgent(TaskItem task)
    {
        var holds = task.AgentSession.Holds();
        agentStrip.Visibility = holds ? Visibility.Visible : Visibility.Collapsed;
        agentStrip.Child = null;
        if (!holds) return;
        var blocked = task.AgentSession == AgentSession.Blocked;
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 7, Height = 7, Fill = blocked ? Ui.Today : Ui.Accent, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        if (!blocked) dot.Loaded += (_, _) => Motion.Live(dot);
        var agent = string.IsNullOrEmpty(task.Agent) ? "An agent" : task.Agent;
        var says = Ui.Text(blocked ? $"{agent} needs you" : $"{agent} is working on this").Tip(Model.ActorTitle(task.Agent)).Id("panel-agent");
        says.VerticalAlignment = VerticalAlignment.Center;
        says.TextTrimming = TextTrimming.CharacterEllipsis;
        // The task this strip was drawn for, not whatever is selected by the time of the click.
        var back = Ui.Button("Take back", () => Model.ReleaseTask(task), kind: ButtonKind.Quiet)
            .Tip($"Hand it back from {agent} so another agent can claim it").Id("panel-release-agent");
        agentStrip.Background = Ui.AccentWash;
        agentStrip.Child = Ui.Columns("auto,auto,*,auto", dot, AgentMarks.Mark(Model, agent, 15).Margin(0, 0, 8, 0), says, back);
    }

    // ---- How to test ----

    /// How to test shows once it has text, or while it is being added.
    private void ShowHow()
    {
        var shows = addingHow || howToTest.IsFocused || howToTest.Text.Length > 0;
        howGroup.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
    }

    /// The list to pick a link from, for Add link in the menu and Ctrl+L.
    public void AddLink()
    {
        if (root.Visibility == Visibility.Visible) pick.AddLink();
    }

    // ---- Linked ----

    private void RenderLinks(TaskItem task)
    {
        linked.Children.Clear();
        var items = TaskLinks.Of(Model, task, Model.Open);
        linked.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0) return;
        linked.Children.Add(Heading("Linked").Margin(0, 0, 0, 8));
        foreach (var item in items) linked.Children.Add(LinkRow(item));
    }

    /// One linked thing, 32 px: its icon, its name, and what it is at the right.
    /// Remove stands in for that while the pointer or the keyboard is on the row.
    private static FrameworkElement LinkRow(TaskLinks.Item item)
    {
        var label = Ui.Text(item.Name, 13);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.Margin = new Thickness(9, 0, 9, 0);
        var state = Ui.Small(item.State, item.Late ? Ui.Late : Ui.TextTertiary);
        var button = Ui.Subtle(Ui.Columns("auto,*,auto", item.Icon, label, state), item.Open);
        button.Height = 32;
        button.Padding = new Thickness(8, 0, 8, 0);
        AutomationProperties.SetName(button, $"{item.State}: {item.Name}");
        if (item.Id is not null) button.Id(item.Id);
        var row = new Grid { Margin = new Thickness(-8, 0, -8, 0), Background = Ui.Transparent };
        row.Children.Add(button);
        if (item.Remove is not { } remove) return row;
        var take = Ui.IconButton(LineIcon.Close, "Remove link", remove);
        take.HorizontalAlignment = HorizontalAlignment.Right;
        take.Margin = new Thickness(0, 0, 2, 0);
        take.Opacity = 0;
        row.Children.Add(take);
        var over = false;
        void Show() => (take.Opacity, state.Opacity) = over || take.FocusState != FocusState.Unfocused ? (1, 0) : (0, 1);
        take.GotFocus += (_, _) => Show();
        take.LostFocus += (_, _) => Show();
        row.PointerEntered += (_, _) => { over = true; Show(); };
        row.PointerExited += (_, _) => { over = false; Show(); };
        return row;
    }

    // ---- History ----

    /// History is one line until it is opened: who changed the task last, and when.
    private void RenderHistory(TaskItem task)
    {
        var changes = HistoryFor(task);
        var last = changes.Count == 0 ? null : changes.MaxBy(change => change.At);
        var says = "No changes yet";
        if (last is not null)
        {
            var who = last.Actor.Trim().Length == 0 ? "you" : last.Actor.Trim();
            var when = Day.Relative(last.At);
            says = $"{(last.Field == "created" ? "Made" : "Changed")} {(when == "now" ? "just now" : when)} by {who}";
        }
        historyToggle.Content = Ui.Row(6, Ui.Icon(LineIcon.History, 14, Ui.TextSecondary), Ui.Small(says, Ui.TextPrimary),
            Ui.Icon(historyOpen ? LineIcon.ChevronUp : LineIcon.ChevronDown, 12, Ui.TextSecondary));
        AutomationProperties.SetName(historyToggle, $"History. {says}");
        AutomationProperties.SetItemStatus(historyToggle, historyOpen ? "Expanded" : "Collapsed");
        historyList.Visibility = historyOpen ? Visibility.Visible : Visibility.Collapsed;
        historyList.Children.Clear();
        historyWho.Child = null;
        if (!historyOpen) return;

        // Whose changes to show: everyone's, or one actor's. Offered once two have changed the task.
        var actors = changes.Select(change => change.Actor.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (historyActor is not null && !actors.Contains(historyActor, StringComparer.OrdinalIgnoreCase)) historyActor = null;
        if (actors.Count > 1)
        {
            Button who = null!;
            void Show(string? actor)
            {
                historyActor = actor;
                if (Model.SelectedTask is { } now) RenderHistory(now);
            }
            who = Ui.Subtle(Ui.Row(4, Ui.Small(historyActor is null ? "Everyone" : Model.ActorTitle(historyActor), Ui.TextSecondary), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary)),
                () => PickList.Show(historyLine, "Show changes by", () => actors.Select(actor =>
                    new PickList.Row(Model.ActorTitle(actor), () => Show(actor), AgentMarks.Mark(Model, actor, 16), actor == historyActor))
                    .Prepend(new PickList.Row("Everyone", () => Show(null), null, historyActor is null)).ToList(),
                    who.TransformToVisual(historyLine).TransformPoint(new Point(0, who.ActualHeight + 2)), quiet: true)).Id("history-actor", "Show changes by");
            who.Height = 26;
            who.Padding = new Thickness(8, 0, 8, 0);
            historyWho.Child = who;
        }
        var newest = changes.OrderByDescending(change => change.At).ThenByDescending(change => change.Seq).ToList();
        // The entries that say who made the task and, while it is done, who finished it.
        var finished = task.Status == TaskStatus.Done ? newest.FirstOrDefault(change => change.Field is "status" or "created") : null;
        foreach (var change in TaskHistory.Entries(newest))
        {
            if (historyActor is not null && !string.Equals(change.Actor.Trim(), historyActor, StringComparison.OrdinalIgnoreCase)) continue;
            historyList.Children.Add(TaskHistory.Row(Model, task, change, changes, small: true,
                change.Field == "created" ? "panel-created-by" : change == finished ? "panel-finished-by" : null));
        }
    }
}
