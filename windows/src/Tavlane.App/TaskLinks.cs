using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// What a task is linked to, and the list a link is picked from: the same in the task panel (as
/// rows) and on its full page (as cards).
/// </summary>
internal static class TaskLinks
{
    /// One linked thing. `State` is what it is to the task; `Late` marks an open task this one waits for.
    /// A prototype has no `Remove`: that link is the prototype's own.
    public sealed record Item(FrameworkElement Icon, string Name, string State, Action Open, Action? Remove = null, string? Id = null, bool Late = false);

    public static List<Item> Of(AppModel model, TaskItem task, Action<TaskItem> open, double icon = 16)
    {
        FrameworkElement Icon(LineIcon shape) => Ui.Icon(shape, icon, Ui.TextSecondary);
        var items = model.PrototypesFor(task).Select(prototype => new Item(Icon(LineIcon.Prototypes), prototype.Name,
            $"Prototype, {(prototype.State == "review" ? "in review" : prototype.State)}", () => model.ShowPrototype(prototype), null, $"panel-prototype-{prototype.Number}")).ToList();
        var links = model.LinksFor(task.Id);
        var diagrams = links.Any(link => link.Kind == LinkKind.Evidence) && model.ProjectOf(task) is { } project ? model.Canvases.List(project) : [];
        foreach (var link in links)
        {
            void Remove() => model.DeleteItemLink(link);
            if (link.Kind == LinkKind.Evidence)
            {
                var target = link.TargetRef ?? "";
                // A diagram is linked by its id (`WEB-C1`) as the link's text.
                if (diagrams.FirstOrDefault(canvas => canvas.Id == target) is { } diagram)
                {
                    items.Add(new Item(Icon(LineIcon.Canvas), diagram.Name, diagram.Count == 0 ? "Diagram" : $"Diagram, {Day.Counted(diagram.Count, "shape")}", () =>
                    {
                        model.ProjectTab = ProjectTab.Canvas;
                        model.OpenCanvasId = diagram.Id;
                    }, Remove));
                }
                else
                {
                    items.Add(new Item(Icon(LineIcon.Globe), target, "Link", () =>
                    {
                        if (IsWeb(target)) _ = Launcher.LaunchUriAsync(new Uri(target));
                    }, Remove));
                }
                continue;
            }
            var outgoing = link.SourceItem == task.Id;
            var otherId = outgoing ? link.TargetItem : link.SourceItem;
            var other = string.IsNullOrEmpty(otherId) ? null : model.FindTaskById(otherId);
            var waits = link.Kind == LinkKind.Blocks && !outgoing;
            items.Add(new Item(other is null ? Icon(LineIcon.Link) : Parts.StatusIcon(other.Status, icon),
                other is null ? otherId ?? "" : $"{model.Identifier(other)} {other.Title}",
                link.Kind == LinkKind.Relates ? "Relates to" : waits ? "Blocked by" : "Blocks",
                () => { if (other is not null) open(other); }, Remove, null, waits && other?.Status != TaskStatus.Done));
        }
        return items;
    }

    private static bool IsWeb(string words) => Uri.TryCreate(words, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// The project's other tasks, its prototypes, and its diagrams, found by name or id: a pick links
    /// them at once. Which task waits for which is a second list, and a web address is typed or pasted.
    public static void Pick(MainWindow shell, FrameworkElement host, Point at, Action? closed = null)
    {
        var model = shell.Model;
        if (model.SelectedTask is not { } task || model.ProjectOf(task) is not { } project) return;
        var taken = model.LinksFor(task.Id).SelectMany(link => new[] { link.SourceItem, link.TargetItem ?? "", link.TargetRef ?? "" }).ToHashSet();
        FrameworkElement Icon(LineIcon shape) => Ui.Icon(shape, 14, Ui.TextSecondary);
        // Open tasks first: a finished one is seldom what is meant.
        // ponytail: every task of the project is a row; a project of thousands wants a list that draws only the rows in view.
        var others = model.TasksFor(project.Id).Where(other => other.Id != task.Id && !taken.Contains(other.Id)).OrderBy(other => other.Status == TaskStatus.Done).ToList();
        List<PickList.Row> Tasks(Action<TaskItem> pick) =>
            others.Select(other => new PickList.Row(other.Title, () => pick(other), Parts.StatusIcon(other.Status, 14)) { Note = model.Identifier(other) }).ToList();
        void Web(string address) => model.Link(task.Id, LinkKind.Evidence, null, address, "Link added");
        Action<FrameworkElement, Action> Second(string name, Action<TaskItem> pick) => (row, close) => PickList.Show(row, name, () => Tasks(other =>
        {
            close();
            pick(other);
        }), width: 300, placement: FlyoutPlacementMode.RightEdgeAlignedTop, id: "link");
        PickList.Show(host, "Link", () =>
        {
            var rows = Tasks(other => model.Link(task.Id, LinkKind.Relates, other.Id, null, $"Linked to {model.Identifier(other)}"));
            rows.AddRange(model.Prototypes.Where(prototype => prototype.ProjectId == project.Id && prototype.TaskId != task.Id).Select(prototype =>
                new PickList.Row(prototype.Name, () => model.LinkPrototype(prototype, task), Icon(LineIcon.Prototypes)) { Note = "Prototype" }));
            rows.AddRange(model.Canvases.List(project).Where(diagram => !diagram.Archived && !taken.Contains(diagram.Id)).Select(diagram =>
                new PickList.Row(diagram.Name, () => model.Link(task.Id, LinkKind.Evidence, null, diagram.Id, $"Linked to {diagram.Name}"), Icon(LineIcon.Canvas)) { Note = "Diagram" }));
            if (others.Count > 0)
            {
                rows.Add(new PickList.Row("This task blocks", () => { }, Icon(LineIcon.Warning))
                {
                    Apart = true,
                    Beside = Second("This task blocks", other => model.Link(task.Id, LinkKind.Blocks, other.Id, null, $"{model.Identifier(other)} now waits for this task")),
                });
                rows.Add(new PickList.Row("This task waits for", () => { }, Icon(LineIcon.History))
                {
                    Beside = Second("This task waits for", other => model.Link(other.Id, LinkKind.Blocks, task.Id, null, $"This task now waits for {model.Identifier(other)}")),
                });
            }
            rows.Add(new PickList.Row("Paste a web address", () =>
            {
                // The keyboard goes back once the field it opens has closed, too.
                var then = closed;
                closed = null;
                host.DispatcherQueue.TryEnqueue(() => Address(host, at, Web, then));
            }, Icon(LineIcon.Globe)) { Apart = others.Count == 0 });
            return rows;
        }, at, closed: () => closed?.Invoke(), width: 290, other: words => IsWeb(words) ? new PickList.Row($"Link {words}", () => Web(words), Icon(LineIcon.Globe)) : null);
    }

    /// A field for a web address or a file's path.
    private static void Address(FrameworkElement host, Point at, Action<string> save, Action? closed)
    {
        var box = new TextBox { InputScope = Ui.NoSuggestions(), PlaceholderText = "https://", Width = 300 }.Id("link-address", "Web address");
        var says = Ui.Small("Enter links it.");
        Flyout? flyout = null;
        box.TextChanged += (_, _) => (says.Text, says.Foreground) = ("Enter links it.", Ui.TextTertiary);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            var words = box.Text.Trim();
            // "example.com/page" is how an address is said.
            if (!IsWeb(words) && !Path.IsPathFullyQualified(words) && words.Contains('.') && !words.Contains(' ')) words = "https://" + words;
            if (IsWeb(words) || Path.IsPathFullyQualified(words))
            {
                flyout?.Hide();
                save(words);
            }
            else (says.Text, says.Foreground) = ("Type a web address, or the whole path of a file.", Ui.Late);
        };
        flyout = TaskFacts.FlyoutAt(host, at, Ui.Column(6, box, says), () => box.Focus(FocusState.Programmatic));
        flyout.Closed += (_, _) => closed?.Invoke();
    }
}

/// <summary>A task's History in plain words, for the panel and the full page.</summary>
internal static class TaskHistory
{
    /// One entry: who with their mark, what they did, and when. Restore stands in for the time while the
    /// pointer or the keyboard is on the row, and sets the field back to what it was before the entry.
    public static FrameworkElement Row(AppModel model, TaskItem task, TaskChange change, IReadOnlyList<TaskChange> history, bool small, string? id = null)
    {
        // A claim is one thing to the reader: the hold and the move it made.
        var moved = Claim(change, history) is { } move ? $" and moved it to {move.NewValue}" : "";
        var name = change.Actor.Trim().Length == 0 ? "You" : change.Actor.Trim();
        var says = new TextBlock
        {
            FontSize = small ? 12 : 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Foreground = small ? Ui.TextSecondary : Ui.TextPrimary,
        };
        says.Inlines.Add(new Run { Text = name, FontWeight = small ? FontWeights.Normal : FontWeights.SemiBold });
        says.Inlines.Add(new Run { Text = " " + Says(change) + moved });
        if (id is not null) says.Id(id, $"{name} {Says(change)}{moved}");
        var when = Day.Relative(change.At);
        var time = Ui.Small(small ? HomeText.When(change.At) : when == "now" ? "just now" : when).Tip($"{model.ActorTitle(change.Actor)} · {Day.Timestamp(change.At)}");
        time.Align(HorizontalAlignment.Right, VerticalAlignment.Center);
        var mark = AgentMarks.Mark(model, change.Actor, small ? 16 : 18);
        mark.VerticalAlignment = VerticalAlignment.Center;
        var end = new Grid();
        end.Children.Add(time);
        var row = Ui.Columns("auto,*,auto", mark, says, end);
        row.ColumnSpacing = small ? 8 : 10;
        row.MinHeight = small ? 24 : 30;
        row.Background = Ui.Transparent;
        if (model.RestoreOf(task, change, history) is not { } set) return row;
        var restore = Ui.Button("Restore", set, kind: ButtonKind.Quiet)
            .Tip($"Set the {Field(change)} back to what it was before this change").Id($"task-activity-restore-{change.Seq}", $"Restore the {Field(change)} from before this change");
        restore.Height = small ? 22 : 28;
        restore.Padding = new Thickness(6, 0, 6, 0);
        restore.Margin = new Thickness(0, 0, -6, 0);
        restore.HorizontalAlignment = HorizontalAlignment.Right;
        restore.Opacity = 0;
        end.Children.Add(restore);
        var over = false;
        void Show() => (restore.Opacity, time.Opacity) = over || restore.FocusState != FocusState.Unfocused ? (1, 0) : (0, 1);
        restore.GotFocus += (_, _) => Show();
        restore.LostFocus += (_, _) => Show();
        row.PointerEntered += (_, _) => { over = true; Show(); };
        row.PointerExited += (_, _) => { over = false; Show(); };
        return row;
    }

    /// The move a claim made, which is told with the claim and not on a line of its own.
    private static TaskChange? Claim(TaskChange change, IReadOnlyList<TaskChange> history) =>
        change.Field != "agent" || !change.NewValue.EndsWith("Working", StringComparison.Ordinal) ? null
            : history.FirstOrDefault(other => other.Field == "status" && other.Actor == change.Actor && Math.Abs(other.At - change.At) < 1000);

    /// The entries that get a line: a claim's move is told with the claim, and a commit's date with the commit.
    public static List<TaskChange> Entries(IReadOnlyList<TaskChange> history)
    {
        var told = history.Select(change => Claim(change, history)?.Seq).OfType<long>().ToHashSet();
        static bool Holds(string value) => value.EndsWith("Working", StringComparison.Ordinal) || value.EndsWith("Blocked", StringComparison.Ordinal);
        // An agent entry in which nobody held it before or after only forgets who held it last.
        return history.Where(change => change.Field != "commit date" && !told.Contains(change.Seq)
            && (change.Field != "agent" || Holds(change.OldValue) || Holds(change.NewValue))).ToList();
    }

    /// The entry that brought the task where it is, from its history, newest first. One the user made
    /// and took back within a minute (Approve or Send back, then Undo) doesn't count.
    public static TaskChange? Finished(IReadOnlyList<TaskChange> history)
    {
        var moves = history.Where(change => change.Field is "status" or "created").ToList();
        var at = 0;
        while (at + 2 < moves.Count && moves[at].Actor.Length == 0 && moves[at + 1].Actor.Length == 0
            && moves[at].NewValue == moves[at + 1].OldValue && moves[at].At - moves[at + 1].At < 60_000) at += 2;
        return moves.ElementAtOrDefault(at);
    }

    private static string Field(TaskChange change) => change.Field == "notes" ? "description" : change.Field;

    /// A day inside a sentence: "today", "Dec 21".
    public static string Words(string day) =>
        Day.Label(day) is "Today" or "Tomorrow" or "Yesterday" ? Day.Label(day).ToLowerInvariant() : Day.Label(day);

    /// A History entry in plain words, after the name of who made it.
    private static string Says(TaskChange change)
    {
        var value = change.NewValue;
        string Set(string what) => value.Length == 0 ? $"removed the {what}" : $"set the {what} to {value}";
        return change.Field switch
        {
            "created" => value.Length == 0 ? "made this task" : $"made this task in {value}",
            "archived" => "archived it",
            "restored" => "brought it back from the archive",
            "status" => $"moved it to {value}",
            "title" => "renamed it",
            "notes" => "changed the description",
            "how to test" => "changed how to test",
            "type" or "priority" or "module" or "cycle" => Set(change.Field),
            "due date" => value.Length == 0 ? "removed the due date" : $"set it due {Words(value)}",
            "start date" => value.Length == 0 ? "removed the start date" : $"set it to start {Words(value)}",
            "labels" => "changed the labels",
            "agent" when value.Length == 0 => "handed it back",
            "agent" when value.EndsWith("Working", StringComparison.Ordinal) => "took this",
            "agent" when value.EndsWith("Blocked", StringComparison.Ordinal) => "is stuck and needs you",
            // The app never holds a task, so there it is the user who ends an agent's hold.
            "agent" => change.Actor.Trim().Length == 0 ? "took it back" : "stopped working on it",
            "attachment" => value.Length == 0 ? "removed a picture" : "attached a picture",
            "links" or "outside link" => value.Length == 0 ? "removed a link" : "linked it",
            "commit ID" or "commit date" => value.Length == 0 ? "unlinked the commit" : "linked a commit",
            var field => $"changed the {field}",
        };
    }
}
