using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Tavlane.App;

/// <summary>
/// The New task window (OB-58): 640 px over a scrim, open while the model has a `TaskDraft`. It is
/// made once, after the first page has drawn, and kept hidden, so Ctrl+N only shows it and the
/// first key lands in the title. What is typed goes straight into the draft, which the model keeps
/// when the window closes with something written. Words of the title that are facts have an Accent
/// wash behind them (`TitleFacts`).
/// </summary>
public sealed class TaskSheet(MainWindow shell)
{
    private Grid? layer;
    private Border scrim = null!, panel = null!;
    private TextBox title = null!;
    private Canvas wash = null!;
    private MarkdownEditor notes = null!, howToTest = null!;
    private FrameworkElement how = null!;
    private ScrollViewer scroll = null!;
    private FlowPanel facts = null!;
    private Grid readLine = null!;
    private TextBlock readText = null!, missing = null!, keptFrom = null!;
    private Button project = null!, keepText = null!, addLines = null!, clear = null!, add = null!;
    private ToggleSwitch another = null!;
    /// "Added as WEB-12" in the head, while more are added.
    private StackPanel added = null!;
    private bool? addFilled;
    private TaskDraft? draft;
    private IReadOnlyList<Lane> lanes = Array.Empty<Lane>();
    private bool open;
    private int turn;
    private string look = "", factsShown = "";
    /// Lines pasted into the title, and the title they made: the offer stands while that is the title.
    private (List<string> Lines, string Title)? pasted;
    private FrameworkElement? before;

    private AppModel Model => shell.Model;
    private static string Look => $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{Ui.UsesTintedOverlays}";

    /// Makes the window and lays it out once, unseen: nothing is drawn between showing and hiding it here.
    public void Warm()
    {
        if (open || (layer is not null && look == Look)) return;
        Build();
        layer!.Visibility = Visibility.Visible;
        layer.UpdateLayout();
        layer.Visibility = Visibility.Collapsed;
    }

    /// Shows, fills, or hides the window as the model's draft says.
    public void Sync()
    {
        if (shell.Root.XamlRoot is null) return;
        if (Model.TaskDraft is not { } wanted)
        {
            if (open) Hide();
            return;
        }
        if (layer is null || look != Look)
        {
            Build();
            draft = null;
            open = false;
        }
        if (!ReferenceEquals(draft, wanted)) Load(wanted);
        else
        {
            lanes = Model.LanesFor(wanted.ProjectId);
            ShowFacts();
        }
        if (!open) Show();
    }

    private void Show()
    {
        open = true;
        turn++;
        before = FocusManager.GetFocusedElement(shell.Root.XamlRoot) as FrameworkElement;
        missing.Visibility = Visibility.Collapsed;
        another.IsOn = false;
        added.Visibility = Visibility.Collapsed;
        layer!.Visibility = Visibility.Visible;
        layer.UpdateLayout();
        FocusTitle();
        Motion.OverlayIn(panel, scrim);
        // A menu this was opened from gives the keyboard back to where it was as it closes: take it again.
        layer.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (open && !HasFocus()) FocusTitle();
        });
    }

    private void Hide()
    {
        open = false;
        draft = null;
        var hiding = ++turn;
        shell.GiveKeyboardBack(before);
        before = null;
        Motion.OverlayOut(panel, scrim, () =>
        {
            if (!open && hiding == turn) layer!.Visibility = Visibility.Collapsed;
        });
    }

    private void Close() => Model.TaskDraft = null;

    private void FocusTitle()
    {
        title.Focus(FocusState.Programmatic);
        title.SelectionStart = title.Text.Length;
    }

    private bool HasFocus()
    {
        var at = FocusManager.GetFocusedElement(shell.Root.XamlRoot) as DependencyObject;
        while (at is not null && !ReferenceEquals(at, panel)) at = VisualTreeHelper.GetParent(at);
        return at is not null;
    }

    private void Build()
    {
        look = Look;
        factsShown = "";
        if (layer is not null) shell.Root.Children.Remove(layer);

        project = Ui.Subtle(new Grid(), PickProject).Id("sheet-project");
        project.Height = 28;
        project.Padding = new Thickness(6, 0, 6, 0);
        project.VerticalAlignment = VerticalAlignment.Center;
        // One line over the panel: what this is, the project it goes to, the draft or what was added last, and at the right the window's own buttons.
        added = Ui.Row(6).Id("sheet-added");
        added.VerticalAlignment = VerticalAlignment.Center;
        keptFrom = Ui.Small("", Ui.TextSecondary).Id("sheet-draft");
        keptFrom.VerticalAlignment = VerticalAlignment.Center;
        clear = Slim(Ui.Button("Clear", () =>
        {
            Model.ClearDraft();
            FocusTitle();
        }, kind: ButtonKind.Quiet).Id("sheet-draft-clear", "Clear the draft"));
        another = new ToggleSwitch { OnContent = "Add another", OffContent = "Add another", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center }.Id("sheet-create-more", "Add another");
        var heading = Ui.Row(8, Ui.Icon(LineIcon.Plus, 16, Ui.TextSecondary), Ui.BodyStrong("New task"));
        heading.VerticalAlignment = VerticalAlignment.Center;
        var top = Ui.Columns("auto,auto,*,auto,auto,auto", heading, project, Ui.Row(6, added, keptFrom, clear).Margin(4, 0, 0, 0), another.Margin(0, 0, 8, 0),
            Ui.IconButton(LineIcon.Expand, "Add it and open its full page", AddAndOpen).Id("sheet-open-full", "Add the task and open its full page"),
            Ui.IconButton(LineIcon.Close, "Close", Close, "Esc").Id("sheet-close"));
        top.MinHeight = 44;
        top.Margin = new Thickness(16, 2, 10, 2);

        title = new TextBox
        {
            PlaceholderText = "Task title",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = -10,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 0, 0, 1),
            MinHeight = 28,
            MaxHeight = 113,
        }.Id("sheet-title", "Task title");
        title.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            title.Resources["TextControlBackground" + state] = Ui.Transparent;
            title.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
        title.TextChanged += (_, _) => TitleChanged();
        title.SizeChanged += (_, _) => DrawWash();
        title.Paste += PasteIntoTitle;
        title.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            notes.Edit();
        };
        wash = new Canvas { IsHitTestVisible = false };
        var titleRow = new Grid { Margin = new Thickness(16, 14, 16, 6) };
        titleRow.Children.Add(wash);
        titleRow.Children.Add(title);

        notes = new MarkdownEditor(shell, inputId: "sheet-description-input", inputName: "Description", plain: true)
        {
            Placeholder = "What should be true when this is done?",
            MinEditorHeight = 104,
        };
        notes.Element.Id("sheet-notes", "Description");
        notes.Changed += () => { if (draft is not null) draft.Notes = notes.Text; };
        howToTest = new MarkdownEditor(shell, inputId: "sheet-how-to-test", inputName: "How to test", plain: true)
        {
            Placeholder = "Setup, steps, expected results, and edge cases",
            MinEditorHeight = 72,
        };
        howToTest.Changed += () => { if (draft is not null) draft.HowToTest = howToTest.Text; };
        notes.Pictures = howToTest.Pictures = new DraftPictures(shell);
        how = Ui.Column(4, Ui.BodyStrong("How to test"), howToTest.Element);
        scroll = new ScrollViewer
        {
            Content = Ui.Column(12, new Border { Child = notes.Element }.Id("sheet-description-frame", "Description"), how),
            Padding = new Thickness(16, 0, 16, 0),
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }.Id("task-sheet-scroll");

        facts = new FlowPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        readText = Ui.Small("", Ui.TextSecondary);
        readText.TextWrapping = TextWrapping.Wrap;
        readText.MaxWidth = 440;
        readText.VerticalAlignment = VerticalAlignment.Center;
        readText.Id("sheet-read");
        keepText = Slim(Ui.Button("Keep as text", KeepAsText, kind: ButtonKind.Quiet).Id("sheet-keep-text"));
        addLines = Slim(Ui.Button("", AddLines).Id("sheet-add-lines"));
        readLine = Ui.Columns("auto,auto,auto,*", Ui.Icon(LineIcon.Sparkle, 14, Ui.TextSecondary).Margin(0, 0, 7, 0), readText, Ui.Row(6, addLines, keepText).Margin(7, 0, 0, 0), null);
        missing = Ui.Small("Write a title first.", Ui.Late).Margin(0, 0, 0, 6).Id("sheet-missing");
        missing.Visibility = Visibility.Collapsed;
        readLine.Margin = new Thickness(0, 0, 0, 8);
        addFilled = null;
        add = Ui.Button("Add task", () => Add()).Tip("Add task (Ctrl Enter)").Id("sheet-add", "Add task");
        add.Height = 32;
        add.Padding = new Thickness(14, 0, 12, 0);
        add.VerticalAlignment = VerticalAlignment.Bottom;
        FillAdd();
        // The facts begin where the words over them do: their buttons have 8 px of room of their own.
        var under = Ui.Column(0, missing, readLine, Ui.Columns("*,auto", facts.Margin(-8, 0, 0, 0), add.Margin(8, 0, 0, 0)));
        under.Margin = new Thickness(16, 8, 10, 10);

        // The description gives way first, so the facts stay in sight in a low window.
        static Grid Rows(params (FrameworkElement Part, GridLength Height)[] parts)
        {
            var rows = new Grid();
            foreach (var (part, height) in parts)
            {
                rows.RowDefinitions.Add(new RowDefinition { Height = height });
                Grid.SetRow(part, rows.RowDefinitions.Count - 1);
                rows.Children.Add(part);
            }
            return rows;
        }
        var star = new GridLength(1, GridUnitType.Star);
        // One frame in another: what is written and its facts are in a raised panel, 7 px inside the window.
        var inside = Ui.Card(Rows((titleRow, GridLength.Auto), (scroll, star), (under, GridLength.Auto)), 0, 8).Margin(7, 0, 7, 7);
        panel = Ui.Popover(Rows((top, GridLength.Auto), (inside, star)), 0).Id("task-sheet", "New task");
        notes.TakeDrops(panel);
        panel.Background = Ui.WindowBackground;
        panel.Translation = new System.Numerics.Vector3(0, 0, 48);
        panel.HorizontalAlignment = HorizontalAlignment.Center;
        panel.VerticalAlignment = VerticalAlignment.Top;
        // Before a field hears it: Return with Ctrl would be a new line in the description.
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || !Held(VirtualKey.Control)) return;
            e.Handled = true;
            Add();
        };

        scrim = new Border { Background = Ui.Smoke };
        scrim.Tapped += (_, _) => Close();
        layer = new Grid { Visibility = Visibility.Collapsed, TabFocusNavigation = KeyboardNavigationMode.Cycle };
        layer.Children.Add(scrim);
        layer.Children.Add(panel);
        layer.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || e.Handled) return;
            e.Handled = true;
            Close();
        };
        layer.SizeChanged += (_, e) => Fit(e.NewSize);
        Grid.SetRowSpan(layer, 2);
        Canvas.SetZIndex(layer, 50);
        shell.Root.Children.Add(layer);
        Fit(new Size(shell.Root.ActualWidth, shell.Root.ActualHeight));
    }

    private static bool Held(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static Button Slim(Button button)
    {
        button.Height = 22;
        button.Padding = new Thickness(8, 0, 8, 0);
        if (button.Content is TextBlock words) words.FontSize = 12;
        return button;
    }

    private void Fit(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        var top = Math.Clamp(size.Height - 568, 24, 132);
        panel.Width = Math.Min(640, size.Width - 32);
        panel.Margin = new Thickness(0, top, 0, 16);
        panel.MaxHeight = size.Height - top - 16;
    }

    private void Load(TaskDraft wanted)
    {
        draft = wanted;
        pasted = null;
        lanes = Model.LanesFor(wanted.ProjectId);
        title.Text = wanted.Title;
        notes.Text = wanted.Notes;
        howToTest.Text = wanted.HowToTest;
        ShowHow(wanted.HowToTest.Length > 0);
        keptFrom.Text = wanted.KeptAt is { } at ? $"Draft from {at:t}" : "";
        keptFrom.Visibility = clear.Visibility = wanted.KeptAt is null ? Visibility.Collapsed : Visibility.Visible;
        var name = Model.ProjectWithId(wanted.ProjectId);
        var into = Ui.Text($"in {name?.Name}", 13, null, Ui.TextSecondary);
        into.MaxWidth = 180;
        into.TextTrimming = TextTrimming.CharacterEllipsis;
        project.Content = into;
        AutomationProperties.SetName(project, $"Project: {name?.Name}");
        factsShown = "";
        ShowFacts();
    }

    private void ShowHow(bool shows)
    {
        how.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        scroll.MaxHeight = shows ? 420 : 280;
    }

    private void TitleChanged()
    {
        if (draft is null) return;
        draft.Title = title.Text;
        // A title that was emptied is a new one: its words are read again.
        if (title.Text.Trim().Length == 0) draft.KeepsTitle = false;
        if (title.Text.Trim().Length > 0) missing.Visibility = Visibility.Collapsed;
        FillAdd();
        ShowFacts();
    }

    /// Add task is an outline until there is a title, then it is filled; it can be pressed either way.
    private void FillAdd()
    {
        var fills = title.Text.Trim().Length > 0;
        if (fills == addFilled) return;
        addFilled = fills;
        var style = Ui.Button("Add task", () => { }, accent: fills);
        add.Style = style.Style;
        if (fills) add.ClearValue(Control.BackgroundProperty);
        else add.Background = Ui.Transparent;
        var label = Ui.Text("Add task", 13, FontWeights.SemiBold);
        if (fills) label.ClearValue(TextBlock.ForegroundProperty);
        else label.Foreground = Ui.TextSecondary;
        add.Content = Ui.Row(9, label, Ui.Icon(LineIcon.Return, 15, fills ? Ui.PageBackground : Ui.TextTertiary));
    }

    /// The buttons, the line over them, and the wash, from the draft with its title read.
    private void ShowFacts()
    {
        if (draft is null) return;
        var read = Model.ReadTitle(draft);
        var shown = Model.WithTitleRead(draft);
        DrawWash();

        var offers = pasted is { } lines && lines.Title == title.Text;
        var says = offers ? $"You pasted {pasted!.Value.Lines.Count} lines." : read.Any ? read.Says(draft.ByHand) : "";
        if (says != readText.Text)
        {
            var appears = readText.Text.Length == 0;
            readText.Text = says;
            readLine.Visibility = says.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (appears && says.Length > 0) Motion.Reveal(readLine, y: 4);
            if (says.Length > 0) Announce(says);
        }
        else if (says.Length == 0) readLine.Visibility = Visibility.Collapsed;
        addLines.Visibility = offers ? Visibility.Visible : Visibility.Collapsed;
        if (offers) addLines.Content = Ui.Small($"Add {pasted!.Value.Lines.Count} tasks", Ui.TextPrimary);
        keepText.Visibility = offers ? Visibility.Collapsed : Visibility.Visible;

        var lane = lanes.FirstOrDefault(item => item.Id == shown.LaneId);
        var modules = Model.ModulesFor(shown.ProjectId);
        var module = modules.FirstOrDefault(item => item.Id == shown.ModuleId);
        var labels = Model.LabelsFor(shown.ProjectId);
        var chosen = labels.Where(label => shown.LabelIds.Contains(label.Id)).ToList();
        var stamp = string.Join('|', lane?.Id, lane?.Name, shown.Priority, shown.DueDate, shown.StartDate, shown.Kind, module?.Name, modules.Count, labels.Count,
            string.Join(',', chosen.Select(label => label.Name + label.Color)), Day.Today);
        if (stamp == factsShown) return;
        factsShown = stamp;
        // The keyboard stays on the fact that was changed, whose button is a new one.
        var focused = FocusManager.GetFocusedElement(shell.Root.XamlRoot) is Button { Parent: FlowPanel } at && ReferenceEquals(at.Parent, facts)
            ? AutomationProperties.GetAutomationId(at) : null;
        facts.Children.Clear();
        Fact("sheet-status", $"Status: {lane?.Name}", PickStatus, lane is null ? null : Parts.LaneIcon(Model, lane, 14), Ui.Text(lane?.Name ?? "Status"));
        if (module is not null) Fact("sheet-module", $"Module: {module.Name}", PickModule, Ui.Icon(LineIcon.Modules, 14, Ui.TextPrimary), Short(module.Name));
        else if (modules.Count > 0) Unset("sheet-module", "Module", "Module", PickModule, Ui.Icon(LineIcon.Modules, 14, Ui.TextSecondary));
        if (shown.Priority == Priority.None) Unset("sheet-priority", "Priority", "Priority", PickPriority, Parts.PriorityIcon(Priority.None, 14));
        else Fact("sheet-priority", $"Priority: {shown.Priority.Title()}", PickPriority, Parts.PriorityIcon(shown.Priority, 14), Ui.Text(shown.Priority.Title()));
        if (shown.DueDate is not { } due) Unset("sheet-due", "Due date", "Due date", () => PickDay(due: true), Ui.Icon(LineIcon.Calendar, 14, Ui.TextSecondary));
        else Fact("sheet-due", $"Due date: {Day.Label(due)}", () => PickDay(due: true), Ui.Icon(LineIcon.Calendar, 14, Ui.TextSecondary), Ui.Text(Day.Label(due)));
        if (shown.StartDate is { } start) Fact("sheet-start", $"Start date: {Day.Label(start)}", () => PickDay(due: false), Ui.Text($"Starts {Day.Label(start)}"));
        if (chosen.Count > 0)
        {
            Fact("sheet-labels", "Labels: " + string.Join(", ", chosen.Select(label => label.Name)), PickLabels,
                Ui.Dot(Theme.Label(chosen[0].Color), 8), Short(chosen[0].Name), chosen.Count > 1 ? Ui.Text($"+{chosen.Count - 1}", 13, null, Ui.TextSecondary) : null);
        }
        // What is seldom changed is behind the dots until it is.
        if (shown.Kind != TaskKind.Task) Fact("sheet-type", $"Type: {shown.Kind.Title()}", PickKind, Parts.KindIcon(shown.Kind, 14), Ui.Text(shown.Kind.Title()));
        Fact("sheet-more", "More: type, labels, start date, how to test, picture", PickMore, Ui.Icon(LineIcon.More, 16, Ui.TextSecondary)).Tip("More");
        if (focused is not null) FocusFact(focused);
    }

    private static TextBlock Short(string text)
    {
        var label = Ui.Text(text);
        label.MaxWidth = 150;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }

    private Button Fact(string id, string name, Action pick, params UIElement?[] content)
    {
        var button = Ui.Subtle(Ui.Row(7, content), pick).Id(id, name);
        button.Height = 28;
        button.Padding = new Thickness(8, 0, 8, 0);
        button.CornerRadius = new CornerRadius(6);
        facts.Children.Add(button);
        return button;
    }

    private void Unset(string id, string name, string says, Action pick, UIElement icon) => Fact(id, $"{name}: None", pick, icon, Ui.Text(says, 13, null, Ui.TextSecondary));

    private void FocusFact(string id) => facts.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
    {
        if (!open) return;
        (facts.Children.OfType<Button>().FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == id) ?? facts.Children.OfType<Button>().LastOrDefault())?.Focus(FocusState.Programmatic);
    });

    /// The wash behind the words that were read, a piece a line where one wraps.
    private void DrawWash()
    {
        wash.Children.Clear();
        if (draft is null || draft.Title != title.Text) return;
        foreach (var (start, length) in Model.ReadTitle(draft).Words)
        {
            Rect? piece = null;
            for (var index = start; index < start + length; index++)
            {
                var from = title.GetRectFromCharacterIndex(index, false);
                var to = title.GetRectFromCharacterIndex(index, true);
                var box = new Rect(Math.Min(from.X, to.X), from.Y, Math.Abs(to.X - from.X), from.Height);
                if (piece is { } so && Math.Abs(so.Y - box.Y) < 1) piece = new Rect(so.X, so.Y, Math.Max(so.Width, box.Right - so.X), so.Height);
                else
                {
                    Lay(piece);
                    piece = box;
                }
            }
            Lay(piece);
        }

        void Lay(Rect? at)
        {
            if (at is not { } box) return;
            var mark = new Border { Width = box.Width + 6, Height = box.Height, CornerRadius = new CornerRadius(4), Background = Ui.AccentWash };
            Canvas.SetLeft(mark, box.X - 3);
            Canvas.SetTop(mark, box.Y);
            wash.Children.Add(mark);
        }
    }

    private void Announce(string words) => FrameworkElementAutomationPeer.CreatePeerForElement(title)?.RaiseNotificationEvent(
        AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, words, "sheet-read");

    private void KeepAsText()
    {
        if (draft is null) return;
        draft.KeepsTitle = true;
        ShowFacts();
        FocusTitle();
    }

    /// Several lines pasted into the title become one title, with the offer to make a task of each.
    private async void PasteIntoTitle(object sender, TextControlPasteEventArgs e)
    {
        var target = draft;
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text))
            {
                if (!PictureHost.CanTake(content)) return;
                e.Handled = true;
                notes.PastePicture();
                return;
            }
            // Said before the text is read: the field would paste its first line itself.
            e.Handled = true;
            var text = await content.GetTextAsync();
            if (!open || !ReferenceEquals(draft, target)) return;
            var lines = TitleFacts.Lines(text);
            var words = lines.Count > 1 ? string.Join(' ', lines) : text.ReplaceLineEndings(" ").TrimEnd();
            var at = title.SelectionStart;
            title.SelectedText = words;
            title.Select(at + words.Length, 0);
            pasted = lines.Count > 1 ? (lines, title.Text) : null;
            if (draft is not null) draft.Title = title.Text;
            ShowFacts();
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            Model.ErrorMessage = $"The clipboard can't be read. {error.Message}";
        }
    }

    /// What the fields hold, in the draft: a text change is told a moment after the key.
    private void Capture()
    {
        if (draft is null) return;
        (draft.Title, draft.Notes, draft.HowToTest) = (title.Text, notes.Text, howToTest.Text);
    }

    /// The two arrows: the full page is of a task that is there, so this one is added first.
    private void AddAndOpen()
    {
        another.IsOn = false;
        if (Add() is { } made) Model.OpenTaskPage(made);
    }

    private TaskItem? Add()
    {
        Capture();
        if (draft is not { } written) return null;
        if (Model.WithTitleRead(written).Title.Trim().Length == 0)
        {
            missing.Visibility = Visibility.Visible;
            Motion.Reveal(missing, y: 4);
            Announce(missing.Text);
            FocusTitle();
            return null;
        }
        var facts = Model.WithTitleRead(written);
        if (!Model.Create(written)) return null;
        var made = Model.TasksFor(written.ProjectId).FirstOrDefault(task => task.Id == written.MadeTaskId);
        if (another.IsOn)
        {
            Next(facts);
            if (made is not null)
            {
                added.Children.Clear();
                added.Children.Add(Parts.StatusIcon(made.Status, 14));
                added.Children.Add(Ui.Text($"Added as {Model.Identifier(made)}", 13, null, Ui.TextSecondary));
                added.Visibility = Visibility.Visible;
            }
        }
        else Close();
        Model.Toasts.Show(new Toast
        {
            Id = "task-added",
            Title = made is null ? "Task added" : $"Task added as {Model.Identifier(made)}",
            Buttons = made is null ? [] : [new ToastButton("Open", "task-added-open", () => Model.Open(made))],
        });
        return made;
    }

    private void AddLines()
    {
        Capture();
        if (draft is not { } written || pasted is not { } offer) return;
        var facts = Model.WithTitleRead(written with { Title = "" });
        var made = Model.CreateEach(written, offer.Lines);
        if (made == 0) return;
        var words = $"{Day.Counted(made, "task")} added";
        if (another.IsOn) Next(facts);
        else Close();
        Model.Toasts.Show(new Toast { Id = "task-added", Title = words });
    }

    /// Add another: the texts clear and the facts stay.
    private void Next(TaskDraft facts)
    {
        Model.TaskDraft = new TaskDraft
        {
            ProjectId = facts.ProjectId, LaneId = facts.LaneId, Kind = facts.Kind, Priority = facts.Priority, DueDate = facts.DueDate,
            StartDate = facts.StartDate, ModuleId = facts.ModuleId, LabelIds = new HashSet<string>(facts.LabelIds), ByHand = facts.ByHand,
        };
        FocusTitle();
    }

    // The lists that change a fact. They hang on the kept row, at the button's place.

    private Point Under(string id) =>
        (facts.Children.OfType<Button>().FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == id) ?? facts.Children.OfType<Button>().LastOrDefault()) is { } button
            ? button.TransformToVisual(facts).TransformPoint(new Point(0, button.ActualHeight + 4))
            : new Point(0, 32);

    private void Pick(string id, string name, Func<TaskDraft, IEnumerable<PickList.Row>> rows, bool stays = false, bool returns = true, bool quiet = false) =>
        PickList.Show(facts, name, () => draft is null ? Array.Empty<PickList.Row>() : rows(Model.WithTitleRead(draft)).ToList(), Under(id), stays, returns ? () => FocusFact(id) : null, quiet: quiet);

    /// A change by hand, which the title's words don't change afterwards.
    private void Change(Action<TaskDraft> change, DraftFacts fact = DraftFacts.None)
    {
        if (draft is null) return;
        change(draft);
        draft.ByHand |= fact;
        ShowFacts();
    }

    private void PickProject() => PickList.Show(project, "Project", () => Model.Projects.Select(item => new PickList.Row(item.Name, () =>
    {
        if (draft is null || draft.ProjectId == item.Id) return;
        Capture();
        Model.MoveDraft(draft, item.Id);
        Load(draft);
    }, Parts.ProjectIcon(item, 16), item.Id == draft?.ProjectId)).ToList(), quiet: true);

    private void PickStatus() => Pick("sheet-status", "Status", shown =>
        Picks.Status(Model, lanes, lane => lane.Id == shown.LaneId, lane => Change(now => now.LaneId = lane.Id)));

    private void PickPriority() => Pick("sheet-priority", "Priority", shown =>
        Picks.Priority(value => value == shown.Priority, value => Change(now => now.Priority = value, DraftFacts.Priority)), quiet: true);

    private void PickKind() => Pick("sheet-type", "Type", shown =>
        Picks.Kind(value => value == shown.Kind, value => Change(now => now.Kind = value)), quiet: true);

    private void PickModule() => Pick("sheet-module", "Module", shown =>
        Picks.Module(shell, shown.ProjectId, id => id == shown.ModuleId, id => Change(now => now.ModuleId = id, DraftFacts.Module)));

    private void PickLabels() => Pick("sheet-labels", "Labels", shown =>
        Picks.Labels(shell, shown.ProjectId, label => shown.LabelIds.Contains(label.Id), label => Change(now =>
        {
            // From here on the labels are the ones that show, the title's among them.
            now.LabelIds = new HashSet<string>(Model.WithTitleRead(now).LabelIds);
            if (!now.LabelIds.Remove(label.Id)) now.LabelIds.Add(label.Id);
        }, DraftFacts.Labels), shown.LabelIds.Count > 0, () => Change(now => now.LabelIds = [], DraftFacts.Labels)), stays: true);

    private void PickDay(bool due)
    {
        if (draft is null) return;
        var shown = Model.WithTitleRead(draft);
        var id = due ? "sheet-due" : "sheet-start";
        Picks.Day(facts, Under(id), id, due ? "Due date" : "Start date", due ? shown.DueDate : shown.StartDate, day =>
        {
            Change(now => { if (due) now.DueDate = day; else now.StartDate = day; }, due ? DraftFacts.Due : DraftFacts.None);
            FocusFact(id);
        });
    }

    private void PickMore()
    {
        // The next list opens once this one has closed.
        void Then(Action next) => facts.DispatcherQueue.TryEnqueue(() => next());
        Pick("sheet-more", "More", shown => new[]
        {
            new PickList.Row("Type", () => Then(PickKind), Parts.KindIcon(shown.Kind, 14)),
            Model.LabelsFor(shown.ProjectId).Count == 0 ? null : new PickList.Row("Labels", () => Then(PickLabels), Ui.Icon(LineIcon.Labels, 14, Ui.TextSecondary)),
            new PickList.Row("Start date", () => Then(() => PickDay(due: false)), Ui.Icon(LineIcon.Calendar, 14, Ui.TextSecondary)),
            new PickList.Row("How to test", () =>
            {
                ShowHow(true);
                Then(howToTest.Edit);
            }, Ui.Icon(LineIcon.Check, 14, Ui.TextSecondary)),
            new PickList.Row("Add a picture", () => Then(async () =>
            {
                await notes.PickPicture();
                notes.Edit();
            }), Ui.Icon(LineIcon.Image, 14, Ui.TextSecondary)),
        }.OfType<PickList.Row>(), returns: false, quiet: true);
    }
}
