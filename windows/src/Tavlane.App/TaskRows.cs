using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// A list's title: 14 px semibold with the number of its rows.
public sealed partial class Heading : Grid
{
    private readonly TextBlock count = Ui.Small("", Ui.TextTertiary);

    /// `action` is a quiet button at the right end, like All tasks.
    public Heading(string id, string title, Button? action = null)
    {
        Height = 32;
        Margin = new Thickness(0, 0, 0, 4);
        var text = Ui.BodyStrong(title).Id(id);
        AutomationProperties.SetHeadingLevel(text, AutomationHeadingLevel.Level2);
        count.VerticalAlignment = VerticalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(Ui.Columns("*,auto", Ui.Row(8, text, count), action?.Align(HorizontalAlignment.Right, VerticalAlignment.Center)));
    }

    public int Count { set => count.Text = value > 0 ? $"{value}" : ""; }
}

/// <summary>
/// The rows of 36 px that Home's lists and the Overview's Next are made of (OB-64, OB-65): kept by
/// their task, so a list brought to its new state touches only what differs and a row keeps the
/// keyboard. One for a page: it also moves the rows up when one leaves.
/// </summary>
public sealed partial class TaskRows
{
    /// What one row shows. A design has `Icon` where a task has its ring.
    public sealed record Line(string Id, string Key, string Title, string Trailing, Brush Ink, string Tip, TaskItem? Task, LineIcon Icon, bool Muted, bool ShowsPriority, Action Open);

    private readonly Dictionary<string, TaskRow> taskRows = new();
    /// Tasks whose ring was just clicked: the tick plays, the row fades, then the task is moved.
    private readonly HashSet<string> finishing = new();
    private readonly MainWindow shell;
    private readonly Func<IEnumerable<UIElement>> alsoMoves;

    private AppModel Model => shell.Model;

    /// `alsoMoves`: what else of the page is under or between the lists, and slides up with the rows.
    public TaskRows(MainWindow shell, Func<IEnumerable<UIElement>> alsoMoves)
    {
        this.shell = shell;
        this.alsoMoves = alsoMoves;
    }

    /// The row of a task: a click runs `open`.
    public Line Of(string prefix, TaskItem task, string trailing, Brush ink, Action open) =>
        new($"{prefix}-{Model.Identifier(task)}", Model.Identifier(task), task.Title, trailing, ink, "", task, default, false, true, open);

    /// The task that is open in the panel, marked in its rows.
    public void Select(string? taskId)
    {
        foreach (var row in taskRows.Values) row.Select(taskId is not null && row.Task?.Id == taskId);
    }

    public void Fill(string list, StackPanel panel, IReadOnlyList<Line> lines)
    {
        var wanted = new List<TaskRow>(lines.Count);
        foreach (var line in lines)
        {
            var key = $"{list}|{line.Key}";
            if (!taskRows.TryGetValue(key, out var row)) taskRows[key] = row = new TaskRow(this);
            row.Fill(line);
            wanted.Add(row);
        }
        var gone = panel.Children.Cast<TaskRow>().Where(row => !wanted.Contains(row)).ToList();
        // A row that leaves lets the ones under it slide up.
        if (gone.Count > 0 && Motion.Moves) SlideUp();
        foreach (var row in gone)
        {
            panel.Children.Remove(row);
            taskRows.Remove($"{list}|{row.Key}");
        }
        Sync(panel.Children, wanted);
    }

    private bool sliding;

    private void SlideUp()
    {
        if (sliding) return;
        sliding = true;
        var moving = taskRows.Values.Cast<UIElement>().Concat(alsoMoves()).ToList();
        foreach (var element in moving) Motion.MakeRoom(element);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            sliding = false;
            foreach (var element in moving) Motion.HoldRoom(element);
        };
        timer.Start();
    }

    /// The panel's children become `wanted`; what is in its place already isn't touched, so it keeps the keyboard.
    public static void Sync(UIElementCollection children, IReadOnlyList<FrameworkElement> wanted)
    {
        for (var index = children.Count - 1; index >= 0; index--)
        {
            if (!wanted.Contains(children[index])) children.RemoveAt(index);
        }
        for (var index = 0; index < wanted.Count; index++)
        {
            if (index < children.Count && ReferenceEquals(children[index], wanted[index])) continue;
            var at = children.IndexOf(wanted[index]);
            if (at >= 0) children.RemoveAt(at);
            children.Insert(index, wanted[index]);
        }
    }

    /// A click on a ring, or Ctrl+Return on a row: the tick plays, the row fades, and the task goes to Done, with Undo.
    private void Finish(TaskRow row)
    {
        if (row.Task is not { } task || task.Status == TaskStatus.Done || !finishing.Add(task.Id)) return;
        row.Tick();
        void Move()
        {
            finishing.Remove(task.Id);
            if (Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now && now.Status != TaskStatus.Done
                && Model.LanesFor(now.ProjectId).FirstOrDefault(lane => lane.Status == TaskStatus.Done) is { } done)
            {
                Model.MoveWithUndo(now, done, 0);
            }
            // The row played its part: a task that comes back (Undo, a refused move) gets a new one.
            if (Motion.Moves) SlideUp();
            foreach (var (key, played) in taskRows.Where(entry => ReferenceEquals(entry.Value, row)).ToList())
            {
                taskRows.Remove(key);
                if (VisualTreeHelper.GetParent(played) is not Panel list) continue;
                // The keyboard goes on to the next row, not to the top of the window.
                var at = list.Children.IndexOf(played);
                if (played.HasKeyboard && list.Children.ElementAtOrDefault(at + 1 < list.Children.Count ? at + 1 : at - 1) is TaskRow neighbour) neighbour.TakeKeyboard();
                list.Children.Remove(played);
            }
            shell.Invalidate();
        }
        if (!Motion.Moves)
        {
            Move();
            return;
        }
        After(300, () =>
        {
            Motion.FadeOut(row);
            After(130, Move);
        });
    }

    private static void After(int milliseconds, Action then)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            then();
        };
        timer.Start();
    }

    /// A row of 36 px: the ring, the id, the title, the priority, and the date in words. The row is
    /// one button; the ring is its own over it, and not a Tab stop (Ctrl+Return does the same).
    private sealed partial class TaskRow : Grid
    {
        private readonly TaskRows view;
        private readonly Button open, ring;
        private readonly Border icon = new() { Width = 16, Height = 16, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border priority = new() { Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock id = Ui.Small("", Ui.TextTertiary), title = Ui.Text(""), trailing = Ui.Small("", Ui.TextTertiary);
        private string shown = "";
        private Line? line;

        public string Key => line?.Key ?? "";
        public TaskItem? Task => line?.Task;

        public TaskRow(TaskRows view)
        {
            this.view = view;
            Height = 36;
            // The row's ground reaches 8 px past the column on both sides; its text lines up with the title.
            Margin = new Thickness(-8, 0, -8, 0);
            id.Width = 58;
            id.Margin = new Thickness(0, 0, 9, 0);
            trailing.Margin = new Thickness(9, 0, 0, 0);
            open = Ui.Subtle(Ui.Columns("auto,*,auto,auto", id, title, priority, trailing), () => line?.Open());
            open.Padding = new Thickness(33, 0, 8, 0);
            open.VerticalAlignment = VerticalAlignment.Stretch;
            open.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter || Task is null
                    || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                e.Handled = true;
                view.Finish(this);
            };
            ring = Ui.IconButton(LineIcon.Check, "Finish", () => view.Finish(this));
            ring.Content = icon;
            ring.IsTabStop = false;
            ring.HorizontalAlignment = HorizontalAlignment.Left;
            ring.VerticalAlignment = VerticalAlignment.Center;
            ring.Margin = new Thickness(2, 0, 0, 0);
            Children.Add(open);
            Children.Add(ring);
        }

        public void Fill(Line to)
        {
            line = to;
            var stamp = $"{to.Id}|{to.Title}|{to.Trailing}|{to.Tip}|{to.Task?.LaneId}|{to.Task?.Status}|{to.Task?.Priority}|{to.Icon}";
            if (stamp == shown) return;
            shown = stamp;
            id.Text = to.Key;
            title.Text = to.Title;
            title.Foreground = to.Muted ? Ui.TextSecondary : Ui.TextPrimary;
            trailing.Text = to.Trailing;
            trailing.Foreground = to.Ink;
            open.Id(to.Id, $"{to.Key} {to.Title}, {to.Trailing}");
            ToolTipService.SetToolTip(open, to.Tip.Length > 0 ? to.Tip : null);
            var task = to.Task;
            priority.Child = to.ShowsPriority && task is { Priority: not Priority.None } ? Parts.PriorityIcon(task.Priority) : null;
            priority.Visibility = priority.Child is null ? Visibility.Collapsed : Visibility.Visible;
            icon.Child = task is null ? Ui.Icon(to.Icon, 16, Ui.TextSecondary)
                : task.Status == TaskStatus.Doing && view.Model.LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Id == task.LaneId) is { } lane ? Parts.LaneIcon(view.Model, lane)
                : Parts.StatusIcon(task.Status);
            var finishes = task is not null && task.Status != TaskStatus.Done;
            ring.IsHitTestVisible = finishes;
            ring.Id($"home-finish-{to.Key}", $"Finish {to.Key}");
            AutomationProperties.SetAccessibilityView(ring, finishes ? AccessibilityView.Content : AccessibilityView.Raw);
            open.ContextFlyout ??= task is null ? null : Parts.TaskMenu(view.shell, () => Task!);
        }

        public bool HasKeyboard => open.FocusState != FocusState.Unfocused || ring.FocusState != FocusState.Unfocused;
        public void TakeKeyboard() => open.Focus(FocusState.Programmatic);

        public void Select(bool on) => open.Background = on ? Ui.Selected : Ui.Transparent;

        public void Tick()
        {
            title.Foreground = Ui.TextSecondary;
            ring.IsHitTestVisible = false;
            Motion.Tick(icon, Theme.Done.Color, Theme.Page.Color);
        }
    }
}
