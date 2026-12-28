using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// Ctrl K (OB-66): the window that finds anything and runs any command. `PaletteSearch` in Core
/// decides the rows and the chosen one; this draws them in 14 kept rows and asks the core, off the
/// UI thread, once typing has rested. Made once after the first page and kept.
/// </summary>
public sealed class SearchPalette(MainWindow shell)
{
    private const int RowCount = PaletteSearch.InAll + 2;
    private const int Rest = 40;

    private Grid? layer;
    private Border scrim = null!, panel = null!;
    private TextBox field = null!;
    private ScrollViewer scroll = null!;
    private StackPanel list = null!, foot = null!;
    private readonly List<Row> rows = new();
    private PaletteSearch search = null!;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer rest = null!;
    private bool open, asking, opensNext;
    private int turn;
    /// `typed` is the text the rows are for: WinUI tells of a text the app set itself too, and later.
    private string look = "", footShown = "", typed = "";
    private FrameworkElement? before;

    private AppModel Model => shell.Model;
    private static string Look => $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{Ui.UsesTintedOverlays}";

    /// One kept row: its group's name over it, when it is the first of the group.
    private sealed class Row
    {
        public required StackPanel Element;
        public required TextBlock Group, Title, Fact;
        public required Border Icon;
        public required Button Button;
        public Found? Shown;
        public string IconShown = "";
    }

    /// Makes the window and lays it out once, unseen: nothing is drawn between showing and hiding it here.
    public void Warm()
    {
        if (open || (layer is not null && look == Look)) return;
        Build();
        layer!.Visibility = Visibility.Visible;
        layer.UpdateLayout();
        layer.Visibility = Visibility.Collapsed;
    }

    /// Shows or hides the window as the model says.
    public void Sync()
    {
        if (shell.Root.XamlRoot is null || Model.IsSearching == open) return;
        if (open) Hide();
        else Show();
    }

    /// The text was set from outside while the window is open: Ctrl+Shift+P's `>`.
    public void TakeText()
    {
        if (!open || field.Text == Model.SearchQuery) return;
        field.Text = Model.SearchQuery;
        field.Select(field.Text.Length, 0);
        field.Focus(FocusState.Programmatic);
    }

    private void Build()
    {
        look = Look;
        if (layer is not null) shell.Root.Children.Remove(layer);
        rows.Clear();
        footShown = "";
        search ??= new PaletteSearch(Model, () => Commands.ForSearch(shell));

        field = new TextBox
        {
            // Windows' typing suggestions would take the first Escape.
            InputScope = Ui.NoSuggestions(),
            FontSize = 15,
            BorderThickness = new Thickness(0),
            Background = Ui.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 6, 0, 6),
        }.Id("search-field", "Search");
        // The window itself shows where the keyboard is: the field has no fill or edge of its own.
        foreach (var key in new[] { "TextControlBackgroundFocused", "TextControlBackgroundPointerOver", "TextControlBorderBrushFocused", "TextControlBorderBrushPointerOver" })
            field.Resources[key] = Ui.Transparent;
        field.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        // Close is the one cross: the field's own would be a second beside it.
        field.Loaded += (_, _) =>
        {
            if (Presenter.FindNamedDescendant(field, "DeleteButton") is { } cross) cross.MaxWidth = 0;
        };
        field.TextChanged += (_, _) =>
        {
            if (!open || field.Text == typed) return;
            typed = field.Text;
            Model.SearchQuery = typed;
            opensNext = false;
            search.Type(field.Text);
            Render();
            scroll.ChangeView(null, 0, null, true);
            Announce();
            AskSoon();
        };
        var top = Ui.Columns("auto,*,auto", Ui.Icon(LineIcon.Search, 16, Ui.TextSecondary).Margin(0, 0, 11, 0), field,
            Ui.IconButton(LineIcon.Close, "Close", Close).Id("search-close"));
        top.Height = 52;
        top.Padding = new Thickness(18, 0, 12, 0);
        top.BorderBrush = Ui.Line;
        top.BorderThickness = new Thickness(0, 0, 0, 1);

        list = new StackPanel { Padding = new Thickness(8, 6, 8, 8) }.Id("search-results", "Results");
        for (var index = 0; index < RowCount; index++)
        {
            rows.Add(NewRow());
            list.Children.Add(rows[index].Element);
        }
        scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };

        foot = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 }.Id("search-keys", "Keys");
        var bottom = new Border
        {
            Height = 36,
            Padding = new Thickness(16, 0, 16, 0),
            Background = Ui.Sunk,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = Ui.Columns("*,auto", foot, Hint("Esc", "Close")),
        };

        panel = Ui.Popover(Ui.Rows("auto,*,auto", top, scroll, bottom), 0).Id("search-palette", "Search and commands");
        panel.Background = Ui.OverlayBackground();
        panel.Translation = new System.Numerics.Vector3(0, 0, 48);
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Top;
        // Before the field and the window's own shortcuts hear them: Ctrl+Enter also marks a task as done.
        panel.PreviewKeyDown += OnKey;

        scrim = new Border { Background = Ui.Smoke };
        scrim.Tapped += (_, _) => Close();
        layer = new Grid { Visibility = Visibility.Collapsed, TabFocusNavigation = KeyboardNavigationMode.Cycle };
        layer.Children.Add(scrim);
        layer.Children.Add(panel);
        layer.SizeChanged += (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
        Grid.SetRowSpan(layer, 2);
        Canvas.SetZIndex(layer, 50);
        shell.Root.Children.Add(layer);
        Fit(shell.Root.ActualWidth, shell.Root.ActualHeight);

        if (rest is not null) return;
        rest = shell.DispatcherQueue.CreateTimer();
        rest.Interval = TimeSpan.FromMilliseconds(Rest);
        rest.IsRepeating = false;
        rest.Tick += (_, _) => Ask();
    }

    private void Fit(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        var top = Math.Clamp(height * 0.14, 24, 112);
        panel.Width = Math.Min(640, width - 32);
        panel.Margin = new Thickness(0, top, 0, 16);
        panel.MaxHeight = height - top - 16;
    }

    private void Show()
    {
        if (layer is null || look != Look) Build();
        before = FocusManager.GetFocusedElement(shell.Root.XamlRoot) as FrameworkElement;
        (asking, opensNext) = (false, false);
        turn++;
        field.Text = typed = Model.SearchQuery;
        field.Select(typed.Length, 0);
        search.Open(typed);
        open = true;
        Render();
        AskSoon();
        layer!.Visibility = Visibility.Visible;
        layer.UpdateLayout();
        field.Focus(FocusState.Programmatic);
        Motion.OverlayIn(panel, scrim);
        // A menu this was opened from gives the keyboard back to where it was as it closes: take it again.
        layer.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (open && !ReferenceEquals(FocusManager.GetFocusedElement(shell.Root.XamlRoot), field)) field.Focus(FocusState.Programmatic);
        });
    }

    private void Hide()
    {
        open = false;
        rest.Stop();
        var hiding = ++turn;
        shell.GiveKeyboardBack(before);
        before = null;
        Motion.OverlayOut(panel, scrim, () =>
        {
            if (!open && hiding == turn) layer!.Visibility = Visibility.Collapsed;
        });
    }

    private void Close() => Model.IsSearching = false;

    // ---- The core's answer ----

    private void AskSoon()
    {
        rest.Stop();
        if (search.Waits) rest.Start();
    }

    /// One question at a time: the core answers them one after the other, and only the last text counts.
    private async void Ask()
    {
        if (!open || asking || search.Question is not { } question) return;
        asking = true;
        var asked = turn;
        var (store, projects) = (Model.Store, Model.Projects);
        FarAnswer? answer = null;
        try { answer = await Task.Run(() => PaletteSearch.Ask(store, question, projects)); }
        catch (Exception error) { Program.Log($"search failed: {error.Message}"); }
        // Closed, or closed and opened again, while the core was looking.
        if (asked != turn) return;
        asking = false;
        if (!search.Take(answer, question))
        {
            Ask();
            return;
        }
        Render();
        Announce();
        if (!opensNext) return;
        opensNext = false;
        if (search.Current is { } found) Open(found);
    }

    // ---- Rows ----

    private Row NewRow()
    {
        var group = Ui.Text("", 12, FontWeights.SemiBold, Ui.TextTertiary).Margin(10, 10, 10, 5);
        var title = Ui.Text("");
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var fact = Ui.Small("", Ui.TextTertiary).Margin(12, 0, 0, 0);
        fact.VerticalAlignment = VerticalAlignment.Center;
        var icon = new Border { Width = 16, Height = 16, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        var button = new Button
        {
            Content = Ui.Columns("auto,*,auto", icon, title, fact),
            Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(6),
            Background = Ui.Transparent,
            // The keyboard stays in the field: the arrows move the choice.
            IsTabStop = false,
            AllowFocusOnInteraction = false,
        };
        // The chosen row is the one under the pointer too, so there is one fill.
        button.Resources["ButtonBackgroundPointerOver"] = Ui.Selected;
        var row = new Row { Element = Ui.Column(0, group, button), Group = group, Title = title, Fact = fact, Icon = icon, Button = button };
        button.Click += (_, _) =>
        {
            if (row.Shown is { } found) Open(found);
        };
        // Moved, not entered: a list that changes under a pointer at rest chooses nothing.
        button.PointerMoved += (_, _) =>
        {
            if (row.Shown is not { } found || found.Id == search.Chosen) return;
            search.Choose(found.Id);
            Mark();
        };
        return row;
    }

    private void Render()
    {
        field.PlaceholderText = search.Step is { } step ? step.Title : "Search, or type a command";
        var shown = search.Rows;
        var group = "";
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (index >= shown.Count)
            {
                row.Element.Visibility = Visibility.Collapsed;
                row.Shown = null;
                AutomationProperties.SetAutomationId(row.Button, "");
                continue;
            }
            var found = shown[index];
            row.Element.Visibility = Visibility.Visible;
            row.Group.Text = found.Group;
            row.Group.Visibility = found.Group.Length > 0 && found.Group != group ? Visibility.Visible : Visibility.Collapsed;
            group = found.Group;
            Fill(row, found, index, shown.Count);
        }
        list.Visibility = shown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Mark();
    }

    private void Fill(Row row, Found found, int index, int count)
    {
        row.Shown = found;
        row.Button.Height = found.Id == Found.Add ? 44 : 36;
        row.Title.Inlines.Clear();
        // The words of a row that isn't a match (the last ones) are not marked.
        var words = found.Group.Length == 0 ? [] : search.Words;
        foreach (var (text, matched) in SearchRank.Pieces(found.Title, words))
            row.Title.Inlines.Add(new Run { Text = text, FontWeight = matched ? FontWeights.SemiBold : FontWeights.Normal });
        row.Title.Foreground = found.Done ? Ui.TextSecondary : Ui.TextPrimary;
        row.Fact.Text = found.Fact;
        var (key, icon) = IconOf(found);
        if (key != row.IconShown)
        {
            row.IconShown = key;
            row.Icon.Child = icon();
        }
        AutomationProperties.SetAutomationId(row.Button, "search-" + found.Id);
        AutomationProperties.SetName(row.Button, Says(found));
        AutomationProperties.SetPositionInSet(row.Button, index + 1);
        AutomationProperties.SetSizeOfSet(row.Button, count);
    }

    /// The chosen row's fill and the keys at the foot.
    private void Mark()
    {
        foreach (var row in rows)
        {
            var chosen = row.Shown is not null && row.Shown.Id == search.Chosen;
            row.Button.Background = chosen ? Ui.Selected : Ui.Transparent;
            AutomationProperties.SetItemStatus(row.Button, chosen ? "Chosen" : "");
        }
        ShowKeys();
    }

    private void ShowKeys()
    {
        var hints = new List<(string Key, string Does)>();
        if (search.Current is { } found)
        {
            hints.Add(("Enter", found.Target switch
            {
                PaletteCommand { Choices: not null } => "Choose",
                PaletteCommand when search.Step is not null => "Choose",
                PaletteCommand => "Run",
                null when found.Id == Found.Add => "Add",
                null => "Show",
                _ => "Open",
            }));
            if (search.HandOff(found) is not null) hints.Add(("Ctrl Enter", "Hand off"));
        }
        if (search.Step is not null) hints.Add(("Backspace", "Back"));
        else if (field.Text.Length == 0) hints.AddRange([(">", "Commands"), ("#", "Labels"), ("@", "Agents")]);
        var stamp = string.Join('|', hints);
        if (stamp == footShown) return;
        footShown = stamp;
        foot.Children.Clear();
        foreach (var (key, does) in hints) foot.Children.Add(Hint(key, does));
    }

    private static FrameworkElement Hint(string key, string does)
    {
        var cap = new Border
        {
            Background = Ui.PageBackground,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.Text(key, 11, null, Ui.TextTertiary),
        };
        var hint = Ui.Row(6, cap, Ui.Small(does, Ui.TextSecondary));
        hint.VerticalAlignment = VerticalAlignment.Center;
        return hint;
    }

    /// The row's icon, made only when `Key` differs from the one the kept row shows.
    private (string Key, Func<UIElement> Make) IconOf(Found found)
    {
        (string, Func<UIElement>) Line(LineIcon icon) => (icon.ToString(), () => Ui.Icon(icon, 16, Ui.TextSecondary));
        return found.Target switch
        {
            TaskItem { Number: 0 } => Line(LineIcon.WorkItems),
            TaskItem task => ($"status-{task.Status}", () => Parts.StatusIcon(task.Status)),
            Prototype => Line(LineIcon.Prototypes),
            CanvasInfo => Line(LineIcon.Canvas),
            Project project => ($"project-{project.Id}-{project.Icon}-{project.Color}", () => Parts.ProjectIcon(project, 16)),
            Module => Line(LineIcon.Modules),
            TaskLabel label => ($"label-{label.Color}", () => Ui.Dot(Theme.Label(label.Color), 8)),
            SettingEntry => Line(LineIcon.Settings),
            PaletteCommand { Shows: Lane lane } => ($"lane-{lane.Id}", () => Parts.LaneIcon(Model, lane)),
            PaletteCommand { Shows: Priority priority } => ($"priority-{priority}", () => Parts.PriorityIcon(priority, 16)),
            PaletteCommand { Shows: Module } => Line(LineIcon.Modules),
            PaletteCommand command => Line(command.Icon ?? IconOf(command.Id)),
            _ => Line(found.Id == Found.Add ? LineIcon.Plus : LineIcon.List),
        };
    }

    /// The commands only Ctrl K has; the others bring their menu's icon.
    private static LineIcon IconOf(string command) => command switch
    {
        "task-pin" => LineIcon.Pin,
        "change-status" => LineIcon.Circle,
        "set-priority" => LineIcon.ArrowUp,
        "modules-list" => LineIcon.List,
        "modules-cards" or "move-to-module" => LineIcon.Modules,
        _ when command.StartsWith("appearance-", StringComparison.Ordinal) => LineIcon.Moon,
        _ => LineIcon.ArrowUpRight,
    };

    // ---- Keys ----

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        // Return and Space on Close press it.
        if (e.Key is VirtualKey.Enter && !ReferenceEquals(FocusManager.GetFocusedElement(shell.Root.XamlRoot), field)) return;
        switch (e.Key)
        {
            case VirtualKey.Down: Move(1); break;
            case VirtualKey.Up: Move(-1); break;
            case VirtualKey.PageDown: Move(5); break;
            case VirtualKey.PageUp: Move(-5); break;
            // With Shift they choose text in the field, as anywhere.
            case VirtualKey.Home when !MainWindow.ShiftIsDown(): Move(-RowCount); break;
            case VirtualKey.End when !MainWindow.ShiftIsDown(): Move(RowCount); break;
            case VirtualKey.Enter when Held(VirtualKey.Control): HandOff(); break;
            case VirtualKey.Enter when search.Current is { } found: Open(found); break;
            // Typed faster than the core answers: its first row is opened as it comes.
            case VirtualKey.Enter: opensNext = search.Waits; break;
            case VirtualKey.Back when field.Text.Length == 0 && search.Back():
                Render();
                Announce();
                break;
            case VirtualKey.Escape: Close(); break;
            default: return;
        }
        e.Handled = true;
    }

    private static bool Held(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void Move(int by)
    {
        search.Move(by);
        Mark();
        rows.FirstOrDefault(row => row.Shown is not null && row.Shown.Id == search.Chosen)?.Element
            .StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        Announce();
    }

    private static string Says(Found found) => found.Fact.Length > 0 ? $"{found.Title}, {found.Fact}" : found.Title;

    /// The keyboard stays in the field, so a screen reader is told the chosen row and how many there are.
    private void Announce()
    {
        if (search.Current is not { } found) return;
        var at = search.Rows.ToList().IndexOf(found) + 1;
        FrameworkElementAutomationPeer.CreatePeerForElement(field)?.RaiseNotificationEvent(
            AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, $"{Says(found)}, {at} of {search.Rows.Count}", "search-row");
    }

    private void HandOff()
    {
        if (search.HandOff(search.Current) is not { } id) return;
        Close();
        shell.HandOff.Show(id);
    }

    private void Open(Found found)
    {
        if (found.Target is PaletteCommand { Choices: not null } asks)
        {
            Model.Used(asks);
            search.Into(asks);
            // Its text is of the list before: the choice starts with an empty field.
            field.Text = typed = "";
            Render();
            Announce();
            field.Focus(FocusState.Programmatic);
            return;
        }
        var text = search.Text;
        if (found.Target is PaletteCommand used && search.Step is null) Model.Used(used);
        Close();
        switch (found.Target)
        {
            case TaskItem task: Model.Open(task); break;
            case CanvasInfo page: Model.Canvases.Show(page); break;
            case Prototype prototype: Model.ShowPrototype(prototype); break;
            case Project project: Model.Pager.Show(project.Id, Model); break;
            case Module module:
                Model.Destination = Destination.Project(module.ProjectId);
                Model.ShowWorkItems(module);
                break;
            case TaskLabel label: Model.ShowWorkItems(label: label); break;
            case PaletteCommand command: command.Run(Model); break;
            case SettingEntry setting: shell.OpenSettings(setting.Pane, setting.IsPane ? null : setting.Id); break;
            case null when found.Id == Found.Add: Model.BeginNewTask(null, draft => draft.Title = text); break;
            case null: Model.ShowTasksWith(text); break;
        }
    }
}
