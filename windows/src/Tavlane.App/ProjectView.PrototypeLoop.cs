using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// The loop around a prototype's page: the side column with its comments (pins in the page, the list
/// beside it, Ask for these changes), its state and Approve, its versions, the errors of its last run,
/// and its task.
public sealed partial class ProjectView
{
    private Grid? sidePane;
    private readonly Grid sideTabs = new() { Height = 44, Padding = new Thickness(10, 0, 10, 0) };
    private string? sideTabsStamp;
    /// Whether the side column shows; null until the user says, and then a wide window shows it.
    private bool? prototypeSide;
    /// The side column's tab: Adjust, or Comments.
    private bool prototypeAdjusting;

    private Grid? commentsPane;
    /// Kept, so what is typed survives every redraw of the list around it.
    private readonly TextBox commentBox = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MaxLength = 2000,
        MinHeight = 32,
        MaxHeight = 160,
    };
    private readonly StackPanel commentTarget = new();
    private readonly StackPanel commentsList = new() { Spacing = 4, Padding = new Thickness(8, 4, 8, 8) };
    private readonly StackPanel resolvedList = new() { Spacing = 4, Padding = new Thickness(8, 0, 8, 12) };
    private readonly Dictionary<long, Border> commentCards = new();
    private string? commentsStamp;
    private Button? commentAdd;
    private Button? commentAsk;
    private readonly DispatcherTimer commentAsked = new() { Interval = TimeSpan.FromSeconds(4) };
    /// The element picked in the page for the comment being written; null is the whole prototype.
    private PageMessage? commentPick;
    private HashSet<long> goneComments = new();
    private bool resolvedShown;

    private bool SideShown => prototypeSide ?? prototypeBar.ActualWidth is 0 or >= PrototypeWide;

    /// View › Prototype Comments (Ctrl+Shift+C): folds the side column, or brings it back.
    public void TogglePrototypeSide()
    {
        prototypeSide = !SideShown;
        RedrawPrototype();
        if (SideShown && sidePane is not null) Motion.PanelIn(sidePane);
    }

    /// Comment mode, by the button, C, or Esc. On, the page has the keyboard: Tab goes through its elements.
    private void SetCommenting(bool on)
    {
        if (prototypeWeb is not { } web || (on && prototypeMode != PrototypeMode.Page)) return;
        web.Commenting = on;
        if (on)
        {
            prototypeSide = true;
            prototypeAdjusting = false;
            web.Focus();
        }
        RedrawPrototype();
    }

    // MARK: Bar parts

    private Button VersionButton(Prototype prototype, (string Id, long Version, string Variant) shown)
    {
        var button = Ui.Button($"Version {shown.Version}", () => { }, kind: ButtonKind.Quiet);
        button.Content = Ui.Row(5, Ui.Text($"Version {shown.Version}", 13, null, Ui.TextSecondary), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextTertiary));
        button.Flyout = Ui.LazyMenu(() => VersionsMenu(Model.OpenPrototype ?? prototype));
        return button.Tip("Versions: the last 20 are kept")
            .Id("prototype-version", $"Version {shown.Version}" + (prototype.Variants.Count > 1 ? $", option {shown.Variant}" : ""));
    }

    private MenuFlyout VersionsMenu(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var menu = Ui.Menu();
        var versions = Model.Attempt(() => Model.Store.PrototypeVersions(prototype.Id)) ?? new List<PrototypeVersion>();
        foreach (var group in versions.GroupBy(version => version.Number).OrderByDescending(group => group.Key))
        {
            var first = group.OrderBy(version => version.Variant, StringComparer.Ordinal).First();
            var number = group.Key;
            var item = new CheckItem(number == shown.Version, $"{Day.Label(Day.String(Day.FromMillis(first.At)))}, {(first.Actor.Length > 0 ? first.Actor : "you")}") { Text = $"Version {number}", Icon = Icons.ForMenu(LineIcon.Prototypes) };
            item.Click += (_, _) => ShowPrototypeVersion(number);
            menu.Items.Add(item.Tip(Day.Timestamp(first.At) + (first.Note.Length > 0 ? $". {first.Note}" : "")).Id($"prototype-version-{number}"));
        }
        return menu;
    }

    private Button StateButton(Prototype prototype, (string Id, long Version, string Variant) shown)
    {
        // The colours its frame has on a design page.
        var ink = prototype.State switch { "approved" => Ui.Done, "review" => Ui.InProgress, _ => Ui.TextTertiary };
        var button = Ui.Button(prototype.StateTitle, () => { }, kind: ButtonKind.Quiet);
        button.Content = Ui.Row(6, CanvasDot(ink), Ui.Text(prototype.StateTitle, 12, FontWeights.SemiBold, prototype.State == "draft" ? Ui.TextSecondary : ink));
        button.Flyout = Ui.LazyMenu(() =>
        {
            MenuFlyoutItemBase Choice(string state, string title) =>
                Ui.Radio(title, "prototype-state", prototype.State == state, () =>
                {
                    if (state == "approved") ApprovePrototype(prototype);
                    else SetPrototypeState(prototype, state);
                }).Id($"prototype-state-{state}");
            return Ui.Menu(Choice("draft", "Draft"), Choice("review", "In review"), Choice("approved", "Approved"));
        });
        return button.Tip("State. Only you approve a prototype; agents can't.").Id("prototype-state", $"State: {prototype.StateTitle}");
    }

    private void SetPrototypeState(Prototype prototype, string state)
    {
        if (Model.Attempt(() => { Model.Store.SetPrototypeState(prototype.Id, state); })) Model.PrototypesChanged();
    }

    /// Approve marks the version and the option on screen; what Adjust is at is kept with them.
    private void ApprovePrototype(Prototype prototype)
    {
        // Approving marks the newest version: it has to be the one on screen.
        if (ShownOf(prototype).Version != prototype.Version)
        {
            Model.Toasts.Show(new Toast { Id = "prototype-old", Title = "Press Use this one first, then approve it" });
            return;
        }
        SavePrototypeTweaks();
        PickShownOption(prototype);
        SetPrototypeState(prototype, "approved");
    }

    /// The option on screen is the one to go on from, when the newest version has several.
    private void PickShownOption(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        if (prototype.Variants.Count < 2 || shown.Version != prototype.Version || prototype.Variant == shown.Variant) return;
        Model.Attempt(() => { Model.Store.PickPrototypeVariant(prototype.Id, shown.Variant); });
    }

    private Button ApproveButton(Prototype prototype, (string Id, long Version, string Variant) shown)
    {
        if (prototype.State == "approved")
        {
            return Ui.Button("Reopen", () => SetPrototypeState(prototype, "review"))
                .Tip("Back to In review").Id("prototype-variant-pick", "Reopen");
        }
        var words = prototype.Variants.Count > 1 ? $"Approve {shown.Variant}" : "Approve";
        return Ui.Button(words, () => ApprovePrototype(prototype)).Id("prototype-variant-pick", words)
            .Tip($"Approve version {prototype.Version}{(prototype.Variants.Count > 1 ? $", option {shown.Variant}" : "")}. Only you can.");
    }

    /// "2 problems": the errors of the last run, which agents read too. Nothing while there are none.
    private Button? ErrorsButton(Prototype prototype)
    {
        var messages = prototype.ErrorMessages;
        if (messages.Count == 0) return null;
        var title = messages.Count == 1 ? "1 problem" : $"{messages.Count} problems";
        Button button = null!;
        button = Ui.Button(title, () =>
        {
            var list = Ui.Column(8, Ui.BodyStrong(messages.Count == 1 ? "A problem in the page's last run" : "Problems in the page's last run"));
            foreach (var message in messages)
            {
                var line = Ui.Text(message, 12, null, Ui.TextPrimary, wrap: true);
                line.FontFamily = Ui.Mono;
                line.IsTextSelectionEnabled = true;
                list.Children.Add(line);
            }
            list.Children.Add(Ui.Small("Your AI reads these with the prototype."));
            list.Width = 420;
            Ui.Flyout(button, list.Id("prototype-errors-list", title));
        }, kind: ButtonKind.Quiet);
        button.Content = Ui.Text(title, 12, null, Ui.Late);
        return button.Tip("Problems in the page's last run").Id("prototype-errors", title);
    }

    /// Kept beside the prototype for agents, and only written when a run's errors differ from the last one's.
    private void SavePrototypeErrors(IReadOnlyList<string> messages)
    {
        if (Model.OpenPrototype is not { } open || prototypeWeb?.Shown is not { } shown || shown.Id != open.Id) return;
        if (messages.SequenceEqual(open.ErrorMessages)) return;
        if (Model.Attempt(() => { Model.Store.SetPrototypeErrors(open.Id, shown.Version, shown.Variant, messages); })) Model.PrototypesChanged();
    }

    // MARK: The side column

    private Grid PrototypeSide()
    {
        if (sidePane is not null) return sidePane;
        var pane = Ui.Rows("auto,*", sideTabs, new Grid { Children = { CommentsPane(), adjustPane } });
        pane.Width = 300;
        Grid.SetColumn(pane, 1);
        return sidePane = pane.Id("prototype-side", "Review");
    }

    private void RenderPrototypeSide(Prototype prototype)
    {
        var pane = PrototypeSide();
        pane.Visibility = SideShown ? Visibility.Visible : Visibility.Collapsed;
        // Before the fold: the pins are in the page whether or not the list shows.
        var comments = Model.Attempt(() => Model.Store.PrototypeComments(prototype.Id)) ?? new List<PrototypeComment>();
        ShowPins(comments);
        if (!SideShown) return;
        // A kept panel takes the theme's colors on each render.
        pane.Background = Ui.PageBackground;
        pane.BorderBrush = Ui.Line;
        pane.BorderThickness = new Thickness(1, 0, 0, 0);
        var stamp = $"{Look}|{prototype.OpenComments}|{prototypeAdjusting}";
        if (stamp != sideTabsStamp)
        {
            sideTabsStamp = stamp;
            Rebuild(sideTabs, () =>
            {
                Brush Ink(bool on) => on ? Ui.TextPrimary : Ui.TextSecondary;
                var count = prototype.OpenComments == 0 ? null : Ui.Small(prototype.OpenComments.ToString()).Align(vertical: VerticalAlignment.Center);
                sideTabs.Children.Add(Ui.Columns("auto,auto,*,auto",
                    BarToggle(Ui.Row(6, Ui.Text("Comments", 13, null, Ink(!prototypeAdjusting)), count), !prototypeAdjusting, () => ShowSideTab(adjust: false))
                        .Id("prototype-comments", $"Comments, {prototype.OpenComments} open"),
                    BarToggle(Ui.Text("Adjust", 13, null, Ink(prototypeAdjusting)), prototypeAdjusting, () => ShowSideTab(adjust: true)).Margin(2, 0, 0, 0)
                        .Tip("Move the values this prototype offers").Id("prototype-tweaks", "Adjust"),
                    null,
                    Ui.IconButton(LineIcon.ChevronRight, "Hide", TogglePrototypeSide, "Ctrl Shift C").Id("prototype-side-close", "Hide comments and Adjust")));
            });
        }
        CommentsPane().Visibility = prototypeAdjusting ? Visibility.Collapsed : Visibility.Visible;
        adjustPane.Visibility = prototypeAdjusting ? Visibility.Visible : Visibility.Collapsed;
        if (prototypeAdjusting) RenderAdjust(prototype);
        else RenderComments(prototype, comments);
    }

    private void ShowSideTab(bool adjust)
    {
        if (adjust == prototypeAdjusting) return;
        prototypeAdjusting = adjust;
        RedrawPrototype();
        Motion.Reveal(adjust ? adjustPane : CommentsPane(), y: 0);
    }

    // MARK: Comments

    private Grid CommentsPane()
    {
        if (commentsPane is not null) return commentsPane;
        commentBox.Id("prototype-comment-text", "New comment");
        ScrollViewer.SetVerticalScrollBarVisibility(commentBox, ScrollBarVisibility.Auto);
        commentBox.TextChanged += (_, _) => ShowCommentAdd();
        // Before the box takes Return for a new line.
        commentBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && !MainWindow.ShiftIsDown())
            {
                e.Handled = true;
                AddPrototypeComment();
            }
            else if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                // The pin goes first; what was typed stays, about the whole prototype.
                if (commentPick is null) prototypeCommentButton?.Focus(FocusState.Keyboard);
                else Unpin();
            }
        };
        commentAdd = Ui.Button("Add comment", AddPrototypeComment).Tip("Add comment (Enter)").Id("prototype-comment-add");
        commentAdd.HorizontalAlignment = HorizontalAlignment.Right;
        ShowCommentAdd();
        commentAsk = Ui.Button("Ask for these changes", AskForChanges, icon: LineIcon.HandOff).Id("prototype-ask", "Ask for these changes");
        commentAsk.HorizontalAlignment = HorizontalAlignment.Stretch;
        commentAsked.Tick += (_, _) =>
        {
            commentAsked.Stop();
            RedrawPrototype();
        };
        // A new comment is written where it will be, under the last one.
        var write = Ui.Column(8, commentTarget, commentBox, commentAdd);
        write.Padding = new Thickness(16, 0, 16, 12);
        var foot = new Border { Child = commentAsk, Padding = new Thickness(16, 8, 16, 16) };
        return commentsPane = Ui.Rows("*,auto", Ui.Scroll(Ui.Column(0, commentsList, write, resolvedList)), foot).Id("prototype-comments-pane", "Comments");
    }

    /// There is something to add only once something is written.
    private void ShowCommentAdd()
    {
        if (commentAdd is not null) commentAdd.Visibility = commentBox.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Unpin()
    {
        commentPick = null;
        RedrawPrototype();
    }

    /// The pins of the open comments, and of the one being written.
    private void ShowPins(IReadOnlyList<PrototypeComment> comments)
    {
        var pins = comments.Where(comment => comment.State == "open" && comment.Selector.Length > 0)
            .Select(comment => new PrototypeWeb.Pin(comment.Number, comment.Selector, comment.Place)).ToList();
        if (commentPick is { } pick) pins.Add(new PrototypeWeb.Pin(NextComment(comments), pick.Selector, pick.Place, Drop: true));
        prototypeWeb!.SetPins(pins);
        if (pins.Count == 0) goneComments.Clear();
    }

    private static long NextComment(IReadOnlyList<PrototypeComment> comments) => comments.Count == 0 ? 1 : comments.Max(comment => comment.Number) + 1;

    private void RenderComments(Prototype prototype, IReadOnlyList<PrototypeComment> comments)
    {
        commentTarget.Children.Clear();
        if (commentPick is { } pick)
        {
            var about = Ui.Small(pick.ElementText.Length > 0 ? $"\u201C{pick.ElementText}\u201D" : pick.Selector, Ui.TextSecondary).Id("prototype-comment-target");
            about.TextTrimming = TextTrimming.CharacterEllipsis;
            about.VerticalAlignment = VerticalAlignment.Center;
            commentTarget.Children.Add(Ui.Columns("auto,*,auto", CommentNumber(NextComment(comments)).Margin(0, 0, 10, 0), about,
                Ui.IconButton(LineIcon.Close, "Remove the pin", Unpin, "Esc").Id("prototype-comment-untarget")));
        }
        commentBox.PlaceholderText = commentPick is null ? "Comment on the whole prototype" : "Write it, then Enter";
        commentBox.Margin = new Thickness(commentPick is null ? 0 : 34, 0, 0, 0);
        var asked = commentAsked.IsEnabled;
        commentAsk!.Content = Ui.Row(6, Ui.Icon(asked ? LineIcon.Check : LineIcon.HandOff, 16, Ui.TextPrimary), Ui.Text(asked ? "Changes copied for your AI" : "Ask for these changes", 13));
        commentAsk.Tip("Copies the prototype with its open comments for your AI, and sets it to Draft");

        // Built again only when it says something else, so Resolve is still there under the pointer.
        var stamp = $"{Look}|{prototype.Id}|{ShownOf(prototype).Version}|{resolvedShown}|{string.Join(',', goneComments.Order())}|"
            + string.Join('|', comments.Select(comment => $"{comment.Number} {comment.State} {comment.Text} {comment.Reply}"));
        if (stamp == commentsStamp) return;
        commentsStamp = stamp;
        commentsList.Children.Clear();
        resolvedList.Children.Clear();
        commentCards.Clear();
        if (comments.Count == 0)
        {
            commentsList.Children.Add(Ui.Text("No comments yet. Press C, then click what should change.", 13, null, Ui.TextSecondary, wrap: true)
                .Margin(8, 4, 8, 0).Id("prototype-comments-empty"));
        }
        foreach (var comment in comments.Where(comment => comment.State == "open").OrderBy(comment => comment.Number)) commentsList.Children.Add(CommentCard(prototype, comment));
        var resolved = comments.Where(comment => comment.State != "open").OrderBy(comment => comment.Number).ToList();
        if (resolved.Count == 0) return;
        var fold = Ui.Subtle(Ui.Row(6, Ui.Icon(resolvedShown ? LineIcon.ChevronDown : LineIcon.ChevronRight, 12, Ui.TextTertiary), Ui.Small($"{resolved.Count} resolved", Ui.TextSecondary)), () =>
        {
            resolvedShown = !resolvedShown;
            RedrawPrototype();
        }).Id("prototype-comments-resolved", $"Resolved comments, {resolved.Count}");
        AutomationProperties.SetItemStatus(fold, resolvedShown ? "Expanded" : "Collapsed");
        resolvedList.Children.Add(fold);
        if (!resolvedShown) return;
        foreach (var comment in resolved) resolvedList.Children.Add(CommentCard(prototype, comment));
    }

    /// The mark a comment has in the page too: round, with one sharp corner at the bottom left.
    private static Border CommentNumber(long number, bool open = true) => new()
    {
        Width = 24,
        Height = 24,
        CornerRadius = new CornerRadius(12, 12, 12, 3),
        Background = open ? Ui.Accent : Ui.Selected,
        VerticalAlignment = VerticalAlignment.Top,
        Child = Ui.Text(number.ToString(), 12, FontWeights.Bold, open ? Ui.PageBackground : Ui.TextSecondary).Center(),
    };

    private Border CommentCard(Prototype prototype, PrototypeComment comment)
    {
        var open = comment.State == "open";
        var action = Ui.Button(open ? "Resolve" : "Reopen", () =>
        {
            void Resolve(bool resolved)
            {
                if (Model.Attempt(() => { Model.Store.ResolvePrototypeComment(prototype.Id, comment.Number, resolved, comment.Reply); })) Model.PrototypesChanged();
            }
            Resolve(open);
            if (open) Model.Happened("prototype-comment-resolved", "Comment resolved", () => Resolve(false));
        }, kind: ButtonKind.Quiet).Id($"prototype-comment-{(open ? "resolve" : "reopen")}-{comment.Number}");
        action.Content = Ui.Small(open ? "Resolve" : "Reopen", Ui.TextSecondary);
        (action.Height, action.MinHeight, action.Padding) = (20, 20, new Thickness(8, 0, 8, 0));
        action.Margin = new Thickness(0, 0, -8, 0);

        FrameworkElement number = CommentNumber(comment.Number, open);
        if (comment.Selector.Length > 0)
        {
            // Its number is where to find it: the page goes there and marks the element.
            var point = new Button
            {
                Content = number, Width = 24, Height = 24, MinWidth = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                Background = Ui.Transparent, CornerRadius = new CornerRadius(12, 12, 12, 3), VerticalAlignment = VerticalAlignment.Top,
            };
            point.Click += (_, _) =>
            {
                ShowPrototypeMode(PrototypeMode.Page);
                prototypeWeb?.Point(comment.Selector);
            };
            number = point.Tip("Show it in the page").Id($"prototype-comment-point-{comment.Number}", $"Show comment {comment.Number} in the page");
        }
        var when = Day.Relative(comment.CreatedAt);
        var who = Ui.Small($"{Model.ActorTitle(comment.Actor)}, {(when == "now" ? "just now" : when)}").Tip($"Version {comment.Version}, {Day.Timestamp(comment.CreatedAt)}");
        who.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = Ui.Text(comment.Text, 13, null, open ? Ui.TextPrimary : Ui.TextSecondary, wrap: true);
        text.IsTextSelectionEnabled = true;
        // On the version it was made on, the element is only on another screen of the prototype.
        var gone = open && goneComments.Contains(comment.Number)
            ? Ui.Small(comment.Version == ShownOf(prototype).Version ? "Not on this screen" : "Not on this version").Id($"prototype-comment-gone-{comment.Number}")
            : null;
        TextBlock? reply = null;
        if (comment.Reply.Length > 0)
        {
            reply = Ui.Text($"{(comment.ResolvedBy.Length > 0 ? Model.ActorTitle(comment.ResolvedBy) : "Reply")}: {comment.Reply}", 13, null, Ui.TextSecondary, wrap: true);
            reply.IsTextSelectionEnabled = true;
        }
        var card = new Border
        {
            Child = Ui.Columns("auto,*", number, Ui.Column(2, Ui.Columns("*,auto", who, action), text, gone, reply).Margin(10, 0, 0, 0)),
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(6),
            Background = Ui.Transparent,
        }.Id($"prototype-comment-{comment.Number}", $"Comment {comment.Number}, {(open ? "open" : "resolved")}: {comment.Text}");
        // The pointer on the comment makes its pin larger.
        card.PointerEntered += (_, _) =>
        {
            card.Background = Ui.Hover;
            prototypeWeb?.Hover(comment.Number);
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = Ui.Transparent;
            prototypeWeb?.Hover(0);
        };
        commentCards[comment.Number] = card;
        return card;
    }

    /// The pointer is on a pin in the page: its comment lights up in the list.
    private void HoverComment(long number)
    {
        foreach (var (key, card) in commentCards) card.Background = key == number ? Ui.Hover : Ui.Transparent;
        if (commentCards.TryGetValue(number, out var on)) on.StartBringIntoView();
    }

    private void AddPrototypeComment()
    {
        var text = commentBox.Text.Trim();
        if (text.Length == 0 || Model.OpenPrototype is not { } open) return;
        var shown = ShownOf(open);
        var pick = commentPick;
        if (Model.Attempt(() => Model.Store.AddPrototypeComment(open.Id, text, shown.Version, shown.Variant,
                pick?.Selector ?? "", pick?.ElementText ?? "", pick?.Place ?? "")) is null) return;
        commentBox.Text = "";
        commentPick = null;
        Model.PrototypesChanged();
    }

    /// Ask for these changes: the hand-off with the open comments and the adjusted values goes to the
    /// clipboard, about the option on screen, and the prototype is a draft again until the next version.
    private void AskForChanges()
    {
        if (Model.OpenPrototype is not { } open) return;
        // Nothing is asked for yet: the caret goes to where it is written.
        if (open.OpenComments == 0)
        {
            commentBox.Focus(FocusState.Programmatic);
            return;
        }
        SavePrototypeTweaks();
        PickShownOption(open);
        if (open.State != "draft" && !Model.Attempt(() => { Model.Store.SetPrototypeState(open.Id, "draft"); })) return;
        if (Model.HandOff(Model.Identifier(open), [], full: false) is { } text)
        {
            Ui.PutOnClipboard(text.Markdown);
            commentAsked.Stop();
            commentAsked.Start();
            Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(commentAsk!)?.RaiseNotificationEvent(
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
                Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, "Changes copied for your AI", "prototype-asked");
        }
        Model.PrototypesChanged();
        RedrawPrototype();
    }

    // MARK: Task

    private void SetPrototypeTask(Prototype prototype, string? taskId)
    {
        if (Model.Attempt(() => { Model.Store.SetPrototypeTask(prototype.Id, taskId); })) Model.PrototypesChanged();
    }

    /// Under More: the project's tasks to pick from. Your AI gets the task with the hand-off.
    private void LinkPrototype(Prototype prototype)
    {
        if (prototypeMore is not { } anchor) return;
        // After the More menu has closed: two flyouts don't open from one button at once.
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => PickList.Show(anchor, "Link to a task", () =>
            Model.TasksFor(prototype.ProjectId).OrderBy(task => task.Status == TaskStatus.Done).Select(task => new PickList.Row(task.Title, () => Model.LinkPrototype(prototype, task),
                Parts.StatusIcon(task.Status, 14), task.Id == prototype.TaskId) { Note = Model.Identifier(task) }).ToList(), width: 320));
    }
}
