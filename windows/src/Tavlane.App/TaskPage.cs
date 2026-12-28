using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The selected task as a page of its own (OB-56), in place of the Tasks page while
/// `AppModel.ShowsTaskPage`: a 48 px bar (back, Saved, Pin, More), the text in a column of at most
/// 640 px (id, title, description with its pictures, how to test, linked, activity), and the facts in a
/// 288 px column at the right, or as the task panel's wrapping row under 1,000 px of page. It is
/// built the first time a task opens this way and kept; a render writes the task into it, and the
/// history and the pictures come after the first frame.
/// </summary>
public sealed class TaskPage
{
    private const double WideFrom = 1000;
    private const int ActivityStep = 20;

    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid body = new();
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly StackPanel column = new() { MaxWidth = 640 };
    private readonly Border barLine = new() { BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly Border side = new() { Width = 288, BorderThickness = new Thickness(1, 0, 0, 0) };
    private readonly StackPanel sideLines = new();
    private readonly FlowPanel rowFacts = new() { Spacing = 6, Margin = new Thickness(0, 0, 0, 18) };
    private readonly Border agentWide = Soft();
    private readonly Border agentNarrow = Soft();
    private readonly TextBlock identifier = Ui.Small("").Id("task-page-id");
    private readonly TextBlock saved = Ui.Small("Saved").Id("task-saved").Margin(0, 0, 8, 0);
    private readonly TextBlock added = Ui.Small("").Margin(0, 10, 0, 0);
    private readonly TextBox title = new()
    {
        TextWrapping = TextWrapping.Wrap,
        FontSize = 26,
        FontWeight = FontWeights.SemiBold,
        CharacterSpacing = -15,
        PlaceholderText = "Title",
        AcceptsReturn = false,
        Padding = new Thickness(7, 3, 7, 4),
        Margin = new Thickness(-8, 2, -8, 14),
    };
    private readonly StackPanel howGroup = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock howCount = Ui.Small("", Ui.TextSecondary).Id("task-how-count");
    private readonly StackPanel linkedGroup = new() { Visibility = Visibility.Collapsed };
    private readonly Grid cards = new() { ColumnSpacing = 10, RowSpacing = 10 };
    private readonly StackPanel activityGroup = new();
    private readonly StackPanel activity = new();
    private readonly FlowPanel missing = new() { Spacing = 2, Margin = new Thickness(-9, 20, 0, 0) };
    private readonly DispatcherTimer savingAfter = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly TaskFacts lines;
    private readonly TaskFacts facts;
    private MarkdownEditor notes = null!;
    private MarkdownEditor howToTest = null!;
    private TaskAttachments files = null!;
    private TaskText text = null!;
    private Grid? bar;
    private Button pin = null!;
    private Button? back;
    private bool built;
    private bool addingHow;
    private bool shownWide;
    private bool hasLinks;
    private int activityShown = ActivityStep;
    private long revision;
    private string? shownTask;
    private string? shownLook;
    private string? lastKey;
    private string? historyKey;
    private List<TaskChange> history = new();

    public FrameworkElement Element => root;
    private AppModel Model => shell.Model;

    public TaskPage(MainWindow shell)
    {
        this.shell = shell;
        lines = new TaskFacts(shell, sideLines);
        facts = new TaskFacts(shell, rowFacts);
        Model.Reloaded += () => revision++;
        root.Id("task-page", "Task");
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(barLine);
        root.SizeChanged += (_, e) =>
        {
            // The facts change places at 1,000 px of page.
            if (Model.ShowsTaskPage && shownWide != e.NewSize.Width >= WideFrom) Render();
        };
        savingAfter.Tick += (_, _) =>
        {
            savingAfter.Stop();
            if (built && text.Unsaved) saved.Text = "Saving";
        };
        // Before a text field hears them: the task before and after in the list the page came from, and back.
        root.PreviewKeyDown += (_, e) =>
        {
            var by = e.Key == VirtualKey.Up ? -1 : e.Key == VirtualKey.Down ? 1 : 0;
            if (by != 0 && Held(VirtualKey.Control) && !Held(VirtualKey.Shift) && !Held(VirtualKey.Menu))
            {
                e.Handled = true;
                Model.StepTaskPage(by);
            }
            else if (e.Key == VirtualKey.Left && Held(VirtualKey.Menu) && !Held(VirtualKey.Control))
            {
                e.Handled = true;
                Model.CloseTaskPage();
            }
        };
        root.KeyDown += (_, e) =>
        {
            if (e.Handled) return;
            if (e.Key == VirtualKey.Escape)
            {
                // Once a field that takes Escape back first has had it.
                e.Handled = true;
                Model.CloseTaskPage();
            }
            else if (e.Key == VirtualKey.V && Held(VirtualKey.Control) && built && PictureHost.CanTake(Clipboard.GetContent()))
            {
                // A copied picture pasted anywhere on the page goes into the description.
                e.Handled = true;
                notes.PastePicture();
            }
        };
    }

    private static bool Held(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static Border Soft() => new()
    {
        CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 16), Visibility = Visibility.Collapsed,
    };

    private static Grid Section(string name, UIElement? right)
    {
        var heading = Ui.BodyStrong(name);
        heading.VerticalAlignment = VerticalAlignment.Center;
        var header = Ui.Columns("*,auto", heading, right);
        header.MinHeight = 28;
        header.Margin = new Thickness(0, 28, 0, 8);
        return header;
    }

    /// Everything on the page, made when the first task opens this way.
    private void Build()
    {
        built = true;
        notes = new MarkdownEditor(shell, inputId: "sheet-description-input", inputName: "Description", plain: true) { Placeholder = "Add a description…" };
        howToTest = new MarkdownEditor(shell, inputId: "sheet-how-to-test", inputName: "How to test", plain: true)
        {
            Placeholder = "Setup, steps, expected results, and edge cases",
        };
        files = new TaskAttachments(shell, notes, howToTest);
        notes.TakeDrops(root);
        notes.Element.Id("sheet-notes", "Description");
        title.Id("sheet-title", "Title");
        text = new TaskText(Model, title, notes, howToTest, files);
        text.Changed += ShowSaved;
        howToTest.Changed += ShowHow;
        howToTest.FocusLost += () =>
        {
            addingHow = false;
            ShowHow();
        };

        howGroup.Children.Add(Section("How to test", howCount));
        howGroup.Children.Add(howToTest.Element);
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        cards.ColumnDefinitions.Add(new ColumnDefinition());
        files.Element.Margin = new Thickness(0, 12, 0, 0);
        activityGroup.Children.Add(Section("Activity", null));
        activityGroup.Children.Add(activity);
        activity.Id("task-activity", "Activity");
        var frame = new Border { Child = notes.Element }.Id("sheet-description-frame", "Description");
        foreach (var part in new UIElement[] { identifier, title, rowFacts, agentNarrow, frame, files.Element, howGroup, linkedGroup, activityGroup, missing })
        {
            column.Children.Add(part);
        }
        // In a grid of its own: a scroller puts content with a MaxWidth where its text would be centred,
        // so a task with short lines ran off the right edge of a narrow page.
        scroll.Content = new Grid { Children = { column } };
        scroll.Id("task-page-scroll");
        side.Child = new ScrollViewer
        {
            Content = Ui.Column(0, agentWide, sideLines, added),
            Padding = new Thickness(20),
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(scroll);
        Grid.SetColumn(side, 1);
        body.Children.Add(side);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
    }

    /// The bar: back to Tasks, whether the text is saved, Pin, and More. Made again with the theme,
    /// since its icons are drawn in the theme's ink.
    /// The page was opened from Tasks, Home, or another page: Back names it.
    private void ShowBack()
    {
        var name = Model.BeforeTaskPage;
        if (back is null) return;
        ((TextBlock)((Panel)back.Content).Children[1]).Text = name;
        back.Tip($"Back to {name} (Esc)");
        AutomationProperties.SetName(back, $"Back to {name}");
    }

    private Grid BuildBar()
    {
        back = Ui.Button(Model.BeforeTaskPage, Model.CloseTaskPage, kind: ButtonKind.Quiet, icon: LineIcon.ChevronLeft).Id("task-back");
        ShowBack();
        pin = Ui.IconButton(LineIcon.Pin, "Pin", () =>
        {
            if (Model.SelectedTask is not { } task) return;
            Parts.TogglePin(Model, PinKind.Task, task.Id, task.ProjectId);
        }).Id("task-pin");
        Button more = null!;
        more = Ui.IconButton(LineIcon.More, "More", () =>
        {
            if (Model.SelectedTask is { } task) Parts.OpenTaskMenu(shell, task, fullPage: true).ShowAt(more);
        }).Id("task-more");
        saved.VerticalAlignment = VerticalAlignment.Center;
        var handOff = shell.HandOff.Button(() => Model.SelectedTask is { } task ? Model.Identifier(task) : null);
        var grid = Ui.Columns("auto,*,auto,auto,auto,auto", back, null, saved, pin, more, handOff);
        grid.ColumnSpacing = 4;
        grid.Padding = new Thickness(12, 0, 16, 0);
        return grid;
    }

    private void ApplyTheme(string look)
    {
        shownLook = look;
        barLine.BorderBrush = side.BorderBrush = Ui.Line;
        identifier.Foreground = saved.Foreground = added.Foreground = Ui.TextTertiary;
        howCount.Foreground = Ui.TextSecondary;
        // The title reads as a heading until the pointer or the caret is in it.
        title.Resources["TextControlBackground"] = Ui.Transparent;
        title.Resources["TextControlBorderBrush"] = Ui.Transparent;
        title.Resources["TextControlBackgroundPointerOver"] = Ui.Hover;
        title.Resources["TextControlBorderBrushPointerOver"] = Ui.Transparent;
        if (bar is not null)
        {
            bar.Children.Remove(saved);
            root.Children.Remove(bar);
        }
        bar = BuildBar();
        root.Children.Add(bar);
        notes.RefreshTheme();
        howToTest.RefreshTheme();
        // The headings and buttons made once are in the theme's ink too.
        ((Grid)howGroup.Children[0]).Children.OfType<TextBlock>().First().Foreground = Ui.TextPrimary;
        ((Grid)activityGroup.Children[0]).Children.OfType<TextBlock>().First().Foreground = Ui.TextPrimary;
    }

    /// Saves what is typed and not saved yet, for whoever is about to read the task or close the app.
    public void FlushPending()
    {
        if (built) text.Save();
    }

    /// The window closes.
    public void Leave()
    {
        if (built) text.Leave(always: true);
    }

    public void Render()
    {
        if (!Model.ShowsTaskPage || Model.SelectedTask is not { } task)
        {
            if (built && shownTask is not null)
            {
                // Leaving saves what was typed.
                text.Load(null);
                files.Render(null);
            }
            shownTask = lastKey = historyKey = null;
            return;
        }
        if (!built) Build();
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        var wide = root.ActualWidth <= 0 || root.ActualWidth >= WideFrom;
        var pinned = Model.IsPinned(PinKind.Task, task.Id, task.ProjectId);
        var isNew = task.Id != shownTask;
        var opening = shownTask is null;
        var key = $"{task.Id}|{revision}|{look}|{wide}|{pinned}";
        if (key == lastKey) return;
        lastKey = key;
        shownWide = wide;
        if (look != shownLook) ApplyTheme(look);
        shownTask = task.Id;
        ShowBack();
        identifier.Text = Model.Identifier(task);
        text.Load(task);
        if (isNew)
        {
            activityShown = ActivityStep;
            addingHow = false;
            activity.Children.Clear();
            scroll.ChangeView(null, 0, null, true);
        }
        pin.Tip(pinned ? "Unpin from the sidebar" : "Pin to the sidebar");
        AutomationProperties.SetName(pin, pinned ? "Unpin" : "Pin");
        column.Margin = wide ? new Thickness(56, 32, 56, 48) : new Thickness(24, 24, 24, 32);
        side.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        rowFacts.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
        if (wide)
        {
            rowFacts.Children.Clear();
            lines.Lines(task);
        }
        else
        {
            sideLines.Children.Clear();
            facts.Row(task);
        }
        ShowAdded(task);
        RenderAgent(task, wide);
        RenderLinks(task);
        ShowHow();
        ShowSaved();
        // History and the pictures come after the first frame. The keyboard comes onto the page with it,
        // on Back, so Escape and the page's keys work from the start and nothing is typed by accident.
        var id = task.Id;
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Later(id, opening));
    }

    private void Later(string id, bool opening)
    {
        if (shownTask != id || !Model.ShowsTaskPage || Model.SelectedTask is not { } task) return;
        try
        {
            if (opening) back?.Focus(FocusState.Programmatic);
            files.Render(task);
            RenderActivity(task);
        }
        catch (Exception error)
        {
            // Nothing may leave a dispatcher callback: it would end the app.
            Model.ErrorMessage = error.Message;
        }
    }

    /// Saved, and Saving once what was typed has waited 400 ms to be saved.
    private void ShowSaved()
    {
        if (text.Unsaved)
        {
            if (saved.Text != "Saving" && !savingAfter.IsEnabled) savingAfter.Start();
            return;
        }
        savingAfter.Stop();
        saved.Text = "Saved";
    }

    private void ShowAdded(TaskItem task)
    {
        var words = $"Added {TaskHistory.Words(Day.String(Day.FromMillis(task.CreatedAt)))}.";
        if (historyKey == $"{task.Id}|{revision}" && history.Count > 0)
        {
            var when = Day.Relative(history[0].At);
            words += $" Changed {(when == "now" ? "just now" : when)}.";
        }
        added.Text = words;
    }

    // ---- Who is working on it ----

    /// Whose turn it is, over the facts or under the title on a narrow page: the agent that holds the
    /// task; a task that waits in review, with Send back and Approve; else nobody, with Hand off (only
    /// on a wide page, where it takes no room from the text).
    private void RenderAgent(TaskItem task, bool wide)
    {
        agentWide.Child = agentNarrow.Child = null;
        var holds = task.AgentSession.Holds();
        var review = Model.WaitsForReview(task);
        var box = wide ? agentWide : agentNarrow;
        (wide ? agentNarrow : agentWide).Visibility = Visibility.Collapsed;
        box.Visibility = holds || review || wide ? Visibility.Visible : Visibility.Collapsed;
        box.Background = holds ? Ui.AccentWash : review ? Ui.Transparent : Ui.Sunk;
        box.BorderBrush = Ui.StrongLine;
        box.BorderThickness = new Thickness(review ? 1 : 0);
        var known = historyKey == $"{task.Id}|{revision}";
        box.Child = holds ? Held(task, known) : review ? Review(task, known) : wide ? Free(task) : null;
    }

    /// The pressed button goes with its box. The keyboard goes to Back and not into the description next
    /// to it, where Ctrl+Z would be the text's own.
    private void Answered() =>
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => back?.Focus(FocusState.Programmatic));

    private FrameworkElement Held(TaskItem task, bool known)
    {
        var blocked = task.AgentSession == AgentSession.Blocked;
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 7, Height = 7, Fill = blocked ? Ui.Today : Ui.Accent, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        if (!blocked) dot.Loaded += (_, _) => Motion.Live(dot);
        var agent = string.IsNullOrEmpty(task.Agent) ? "An agent" : task.Agent;
        var says = Ui.Text(blocked ? $"{agent} needs you" : $"{agent} is working", 13, FontWeights.SemiBold).Tip(Model.ActorTitle(task.Agent)).Id("panel-agent");
        says.TextTrimming = TextTrimming.CharacterEllipsis;
        // Since the last entry in which the task went from nobody, or another agent, to this one.
        var claimed = known ? history.FirstOrDefault(change => change.Field == "agent" && change.NewValue.StartsWith(task.Agent + " ", StringComparison.Ordinal)
            && !change.OldValue.StartsWith(task.Agent + " ", StringComparison.Ordinal)) : null;
        var since = Ui.Small(claimed is null ? "" : HomeText.When(claimed.At), Ui.TextSecondary).Align(vertical: VerticalAlignment.Center);
        if (claimed is not null) since.Tip($"Since {Day.Timestamp(claimed.At)}");
        var id = task.Id;
        var back = Ui.Button("Take back", () => { if (Model.Tasks.FirstOrDefault(item => item.Id == id) is { } now) Model.ReleaseTask(now); Answered(); }, kind: ButtonKind.Second)
            .Tip($"Hand it back from {agent} so another agent can claim it").Id("panel-release-agent");
        back.HorizontalAlignment = HorizontalAlignment.Stretch;
        return Ui.Column(8, Ui.Columns("auto,auto,*,auto", dot, AgentMarks.Mark(Model, agent, 15).Margin(0, 0, 8, 0), says, since), back);
    }

    /// A finished task that waits for the user: who finished it and when, and the two answers.
    private FrameworkElement Review(TaskItem task, bool known)
    {
        var lane = Model.LanesFor(task.ProjectId).First(item => item.Id == task.LaneId);
        var moved = known ? TaskHistory.Finished(history) : null;
        var by = moved?.Actor.Trim() ?? "";
        var steps = HomeText.Steps(howToTest.Text).Total;
        var words = moved is null ? "" : $"{(by.Length > 0 ? $"{by} finished" : $"You moved it to {lane.Name}")} {(Day.Relative(moved.At) is var when && when == "now" ? "just now" : when)}.";
        if (steps > 0) words += $" Try the {(steps == 1 ? "step" : $"{HomeText.Count(steps)} steps")} under How to test.";
        var icon = Parts.LaneIcon(Model, lane, 16);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var head = Ui.Columns("auto,*", icon, Ui.Text("Ready for you to check", 13, FontWeights.SemiBold).Id("task-review"));
        head.ColumnSpacing = 8;
        var id = task.Id;
        var send = Ui.Button("Send back", async () =>
        {
            await shell.ShowDialog(Dialogs.SendBack(shell, task, by));
            if (Model.SelectedTask is not { } now || !Model.WaitsForReview(now)) Answered();
        }, kind: ButtonKind.Second)
            .Tip("Say what is missing, and move it to In Progress").Id("task-send-back");
        var approve = Ui.Button("Approve", () => { if (Model.Tasks.FirstOrDefault(item => item.Id == id) is { } now) Model.Approve(now); Answered(); }, kind: ButtonKind.Primary, icon: LineIcon.Check)
            .Tip("It is right: move it to Done").Id("task-approve");
        send.HorizontalAlignment = approve.HorizontalAlignment = HorizontalAlignment.Stretch;
        var buttons = Ui.Columns("*,*", send, approve);
        buttons.ColumnSpacing = 6;
        var who = Ui.Small(words.Trim(), Ui.TextSecondary).Id("task-review-by");
        who.TextWrapping = TextWrapping.Wrap;
        return Ui.Column(8, head, who, buttons);
    }

    private FrameworkElement Free(TaskItem task)
    {
        var hand = Ui.Button("Hand off", () => { }, kind: ButtonKind.Second, icon: LineIcon.HandOff).Tip("Give it to an AI").Id("task-hand-off");
        var name = Model.Identifier(task);
        hand.Click += (_, _) => shell.HandOff.Show(name, hand);
        hand.HorizontalAlignment = HorizontalAlignment.Stretch;
        return Ui.Column(8, Ui.Text(task.Status == TaskStatus.Done ? "This task is done." : "No agent is working on this.", 13, null, Ui.TextSecondary), hand);
    }

    // ---- How to test, and what the page offers to add ----

    private void ShowHow()
    {
        var has = howToTest.Text.Length > 0 || addingHow || howToTest.IsFocused;
        howGroup.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        var (ticked, steps) = HomeText.Steps(howToTest.Text);
        howCount.Text = steps == 0 ? "" : $"{ticked} of {steps} checked";
        ShowMissing();
    }

    /// A section with nothing in it is one quiet button at the end of the page.
    private void ShowMissing()
    {
        if (!built) return;
        missing.Children.Clear();
        if (howGroup.Visibility == Visibility.Collapsed)
        {
            missing.Children.Add(Ui.Button("Add how to test", () =>
            {
                addingHow = true;
                ShowHow();
                howToTest.Edit();
            }, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id("task-add-how-to-test"));
        }
        if (!hasLinks) missing.Children.Add(LinkButton());
        missing.Children.Add(Ui.Button("Picture", () => _ = notes.PickPicture(), kind: ButtonKind.Quiet, icon: LineIcon.Plus).Tip("Add a picture to the description").Id("task-attach"));
        missing.Visibility = missing.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- Linked ----

    private Button LinkButton()
    {
        Button button = null!;
        button = linkButton = Ui.Button("Link", () => PickLink(button), kind: ButtonKind.Quiet, icon: LineIcon.Plus)
            .Tip("Link a task, a design page, a prototype, or a web address").Id("task-link");
        return button;
    }

    private Button? linkButton;

    /// The list to pick a link from, for Add link in the menu and Ctrl+L.
    public void AddLink()
    {
        if (built && linkButton is { } button) PickLink(button);
    }

    private void PickLink(FrameworkElement from) =>
        TaskLinks.Pick(shell, column, from.TransformToVisual(column).TransformPoint(new Point(0, from.ActualHeight + 4)));

    private void RenderLinks(TaskItem task)
    {
        linkedGroup.Children.Clear();
        cards.Children.Clear();
        cards.RowDefinitions.Clear();
        var made = TaskLinks.Of(Model, task, Model.OpenTaskPage).Select(Card).ToList();
        hasLinks = made.Count > 0;
        linkedGroup.Visibility = hasLinks ? Visibility.Visible : Visibility.Collapsed;
        if (!hasLinks) return;
        linkedGroup.Children.Add(Section("Linked", LinkButton()));
        for (var index = 0; index < made.Count; index++)
        {
            if (index % 2 == 0) cards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(made[index], index / 2);
            Grid.SetColumn(made[index], index % 2);
            cards.Children.Add(made[index]);
        }
        linkedGroup.Children.Add(cards);
    }

    /// One linked thing, 56 px: its icon on a tile, its name, and what it is.
    private static FrameworkElement Card(TaskLinks.Item item)
    {
        var (icon, name, state, open, remove, id, late) = item;
        var label = Ui.Text(name, 13, FontWeights.SemiBold);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        var tile = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(6), Background = Ui.Sunk, Child = icon, Margin = new Thickness(0, 0, 10, 0) };
        var words = Ui.Column(0, label, Ui.Small(state, late ? Ui.Late : Ui.TextTertiary));
        words.VerticalAlignment = VerticalAlignment.Center;
        var button = Ui.Subtle(Ui.Columns("auto,*", tile, words), open);
        button.Height = 56;
        button.Padding = new Thickness(11, 0, remove is null ? 11 : 40, 0);
        button.BorderBrush = Ui.Line;
        button.BorderThickness = new Thickness(1);
        button.CornerRadius = new CornerRadius(8);
        AutomationProperties.SetName(button, $"{state}: {name}");
        if (id is not null) button.Id(id);
        if (remove is null) return button;
        var take = Ui.IconButton(LineIcon.Close, "Remove link", remove);
        take.HorizontalAlignment = HorizontalAlignment.Right;
        take.Margin = new Thickness(0, 0, 8, 0);
        var card = new Grid();
        card.Children.Add(button);
        card.Children.Add(take);
        return card;
    }

    // ---- Activity ----

    /// The task's history, newest first and in plain words: 20 entries, then Show older.
    private void RenderActivity(TaskItem task)
    {
        var key = $"{task.Id}|{revision}";
        if (key != historyKey)
        {
            historyKey = key;
            history = Model.History(task).OrderByDescending(change => change.At).ThenByDescending(change => change.Seq).ToList();
            ShowAdded(task);
            // Who finished it, and since when an agent has it, are in the history.
            RenderAgent(task, shownWide);
        }
        activity.Children.Clear();
        var entries = TaskHistory.Entries(history);
        foreach (var change in entries.Take(activityShown)) activity.Children.Add(TaskHistory.Row(Model, task, change, history, small: false));
        if (entries.Count <= activityShown) return;
        var older = Ui.Button("Show older", () =>
        {
            activityShown += ActivityStep;
            if (Model.SelectedTask is { } now) RenderActivity(now);
        }, kind: ButtonKind.Quiet).Id("task-activity-older");
        older.Margin = new Thickness(-9, 6, 0, 0);
        older.HorizontalAlignment = HorizontalAlignment.Left;
        activity.Children.Add(older);
    }
}
