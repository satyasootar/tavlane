using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Tavlane.Core;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The selected task's facts as controls that change them, for the task panel and the task's full
/// page (OB-56): one wrapping row of the facts that are set (`Row`), or a line a fact (`Lines`).
/// `host` is the kept panel they are drawn in. The buttons are made again by every render, so a
/// fact's list opens on the host at the button's place, and a flyout never hangs on a button that
/// has left the tree.
/// </summary>
internal sealed class TaskFacts(MainWindow shell, Panel host)
{
    private AppModel Model => shell.Model;
    /// Starts How to test, where the host has no button of its own for it and for links (the panel).
    public Action? AddHow { get; init; }
    public Func<bool>? HasHow { get; init; }

    /// The facts that are set, each a button that changes it, then Add for the ones that are not.
    public void Row(TaskItem task)
    {
        host.Children.Clear();
        var lane = Model.LanesFor(task.ProjectId).FirstOrDefault(item => item.Id == task.LaneId);
        var status = lane?.Name ?? task.Status.Title();
        Fact("panel-status", $"Status: {status}", PickStatus,
            lane is null ? Parts.StatusIcon(task.Status, 14) : Parts.LaneIcon(Model, lane, 14), Ui.Text(status));
        if (task.Priority != Priority.None)
        {
            Fact("panel-priority", $"Priority: {task.Priority.Title()}", PickPriority,
                Parts.PriorityIcon(task.Priority, 14, task.Status == TaskStatus.Done), Ui.Text(task.Priority.Title()));
        }
        if (task.DueDate is { } due)
        {
            Fact("panel-due", DueName(task, due), at => PickDate(at, due: true), Ui.Icon(LineIcon.Calendar, 14, Ui.TextSecondary), DueWords(task, due));
        }
        if (Model.ModuleOf(task) is { } module)
        {
            Fact("panel-module", $"Module: {module.Name}", PickModule, Ui.Icon(LineIcon.Modules, 14, Ui.TextSecondary), Trimmed(module.Name));
        }
        var labels = Model.LabelsOf(task);
        if (labels.Count > 0) Fact("panel-labels", LabelsName(labels), PickLabels, LabelParts(labels));
        if (task.StartDate is { } start)
        {
            Fact("panel-start", $"Start date: {Day.Label(start)}", at => PickDate(at, due: false), Ui.Text($"Starts {Day.Label(start)}"));
        }
        if (task.Kind != TaskKind.Task)
        {
            Fact("panel-type", $"Type: {task.Kind.Title()}", PickKind, Parts.KindIcon(task.Kind, 14), Ui.Text(task.Kind.Title()));
        }
        if (task.CommitId is { Length: > 0 } commit)
        {
            Fact("panel-commit", $"Commit {commit}", EditCommit, CommitWords(commit)).Tip(task.CommitDate is { } date ? $"{commit}\n{date}" : commit);
        }
        if (Missing(task, default).Count == 0) return;
        var add = Ui.Button("Add", () => { }, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id("panel-add", "Add a fact");
        add.Click += (_, _) =>
        {
            if (Model.SelectedTask is null) return;
            var at = Under(add);
            PickList.Show(host, "Add", () => Model.SelectedTask is { } current ? Missing(current, at) : Array.Empty<PickList.Row>(), at, width: 220, quiet: true);
        };
        adds = add;
        host.Children.Add(add);
    }

    /// Every fact on a line of 34 px, its name and then its value as a quiet button (the full page).
    /// One that is not set says so in the third text color.
    public void Lines(TaskItem task)
    {
        host.Children.Clear();
        var lane = Model.LanesFor(task.ProjectId).FirstOrDefault(item => item.Id == task.LaneId);
        var status = lane?.Name ?? task.Status.Title();
        Line("panel-status", "Status", $"Status: {status}", PickStatus,
            lane is null ? Parts.StatusIcon(task.Status, 14) : Parts.LaneIcon(Model, lane, 14), Ui.Text(status));
        if (task.Priority == Priority.None) Line("panel-priority", "Priority", "Priority: None", PickPriority, Parts.PriorityIcon(Priority.None, 14, false), None("No priority"));
        else
        {
            Line("panel-priority", "Priority", $"Priority: {task.Priority.Title()}", PickPriority,
                Parts.PriorityIcon(task.Priority, 14, task.Status == TaskStatus.Done), Ui.Text(task.Priority.Title()));
        }
        if (task.DueDate is { } due) Line("panel-due", "Due", DueName(task, due), at => PickDate(at, due: true), DueWords(task, due));
        else Line("panel-due", "Due", "Due date: None", at => PickDate(at, due: true), None("No date"));
        Line("panel-start", "Start", $"Start date: {(task.StartDate is { } start ? Day.Label(start) : "None")}", at => PickDate(at, due: false),
            task.StartDate is { } starts ? Ui.Text(Day.Label(starts)) : None("No date"));
        Line("panel-module", "Module", $"Module: {Model.ModuleOf(task)?.Name ?? "None"}", PickModule,
            Model.ModuleOf(task) is { } module ? Trimmed(module.Name, 160) : None("No module"));
        var labels = Model.LabelsOf(task);
        Line("panel-labels", "Labels", labels.Count == 0 ? "Labels: None" : LabelsName(labels), PickLabels, labels.Count == 0 ? new UIElement?[] { None("No label") } : LabelParts(labels, 70));
        Line("panel-type", "Type", $"Type: {task.Kind.Title()}", PickKind, Parts.KindIcon(task.Kind, 14), Ui.Text(task.Kind.Title()));
        host.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 14, 0, 14) });
        if (task.CommitId is { Length: > 0 } commit)
        {
            Line("panel-commit", "Commit", $"Commit {commit}", EditCommit, CommitWords(commit)).Tip(task.CommitDate is { } date ? $"{commit}\n{date}" : commit);
        }
        else Line("panel-commit", "Commit", "Commit: None yet", EditCommit, None("None yet"));
    }

    private static TextBlock None(string words) => Ui.Text(words, 13, null, Ui.TextTertiary);

    private static string DueName(TaskItem task, string due) =>
        $"Due date: {Day.Label(due)}" + (task.Status != TaskStatus.Done && Day.IsOverdue(due) ? ", late" : "");

    /// The due date in words: Late and Today in their colors while the task is open.
    private static TextBlock DueWords(TaskItem task, string due)
    {
        var late = task.Status != TaskStatus.Done && Day.IsOverdue(due);
        var today = task.Status != TaskStatus.Done && due == Day.DaysFromToday(0);
        return Ui.Text(Day.Label(due), 13, late || today ? FontWeights.SemiBold : null, late ? Ui.Late : today ? Ui.Today : null);
    }

    private static string LabelsName(IReadOnlyList<TaskLabel> labels) => "Labels: " + string.Join(", ", labels.Select(label => label.Name));

    private static UIElement?[] LabelParts(IReadOnlyList<TaskLabel> labels, double width = 110)
    {
        var parts = new List<UIElement?>();
        foreach (var label in labels.Take(2))
        {
            parts.Add(Ui.Dot(Theme.Label(label.Color), 8));
            parts.Add(Trimmed(label.Name, width));
        }
        if (labels.Count > 2) parts.Add(Ui.Text($"+{labels.Count - 2}", 13, null, Ui.TextSecondary));
        return parts.ToArray();
    }

    private static TextBlock CommitWords(string commit)
    {
        var name = Ui.Text(commit.Length > 7 ? commit[..7] : commit);
        name.FontFamily = Ui.Mono;
        return name;
    }

    private static TextBlock Trimmed(string text, double width = 150)
    {
        var label = Ui.Text(text);
        label.MaxWidth = width;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        return label;
    }

    private Button Fact(string id, string name, Action<Point> pick, params UIElement?[] content)
    {
        var button = new Button { Content = Ui.Row(6, content), Height = 28, MinWidth = 0, Padding = new Thickness(9, 0, 10, 0) }.Id(id, name);
        button.Click += (_, _) => pick(Under(button));
        host.Children.Add(button);
        return button;
    }

    private Button Line(string id, string title, string name, Action<Point> pick, params UIElement?[] content)
    {
        var button = Ui.Subtle(Ui.Row(6, content), () => { }).Id(id, name);
        button.Height = 28;
        button.Padding = new Thickness(9, 0, 9, 0);
        button.Margin = new Thickness(-9, 0, 0, 0);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Click += (_, _) => pick(Under(button));
        var label = Ui.Text(title, 13, null, Ui.TextSecondary);
        label.VerticalAlignment = VerticalAlignment.Center;
        var line = Ui.Columns("92,*", label, button);
        line.Height = 34;
        host.Children.Add(line);
        return button;
    }

    /// Where a fact's list opens, in the host.
    private Point Under(FrameworkElement button) =>
        button.TransformToVisual(host).TransformPoint(new Point(0, button.ActualHeight + 4));

    /// A fact's button is the host's child in a row, and a child of its line otherwise.
    private IEnumerable<Button> Buttons() =>
        host.Children.OfType<Button>().Concat(host.Children.OfType<Panel>().SelectMany(line => line.Children.OfType<Button>()));

    /// The keyboard goes back to the fact that was changed (its button is a new one), or to the first.
    private void Focus(string id) => host.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        (Buttons().FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == id) ?? Buttons().FirstOrDefault())?.Focus(FocusState.Programmatic));

    /// What the Add button offers: the facts this task doesn't have. Each opens that fact's list where Add was.
    private IReadOnlyList<PickList.Row> Missing(TaskItem task, Point at)
    {
        var rows = new List<PickList.Row>();
        void Offer(string name, LineIcon icon, Action<Point> pick, string? id = null) =>
            rows.Add(new PickList.Row(name, () => host.DispatcherQueue.TryEnqueue(() => pick(at)), Ui.Icon(icon, 14, Ui.TextSecondary)) { Id = id });
        if (task.Priority == Priority.None) Offer("Priority", LineIcon.Insights, PickPriority);
        if (task.DueDate is null) Offer("Due date", LineIcon.Calendar, point => PickDate(point, due: true));
        if (task.ModuleId is null) Offer("Module", LineIcon.Modules, PickModule);
        if (task.LabelIds.Count == 0) Offer("Labels", LineIcon.Labels, PickLabels);
        if (task.StartDate is null) Offer("Start date", LineIcon.Calendar, point => PickDate(point, due: false));
        if (AddHow is not null && HasHow?.Invoke() != true) Offer("How to test", LineIcon.TaskDone, _ => AddHow(), "panel-add-how-to-test");
        if (AddHow is not null) Offer("Link", LineIcon.Link, point => TaskLinks.Pick(shell, host, point, () => Focus("panel-add")), "panel-add-link");
        if (task.Kind == TaskKind.Task) Offer("Type", LineIcon.WorkItems, PickKind);
        if (string.IsNullOrEmpty(task.CommitId)) Offer("Commit", LineIcon.Code, EditCommit);
        return rows;
    }

    private Button? adds;

    /// The list to pick a link from, under Add, for the menu and Ctrl+L.
    public void AddLink()
    {
        if (adds is { } button) TaskLinks.Pick(shell, host, Under(button), () => Focus("panel-add"));
    }

    private void Pick(string name, Point at, Func<TaskItem, IReadOnlyList<PickList.Row>> rows, bool stays = false, bool quiet = false) =>
        PickList.Show(host, name, () => Model.SelectedTask is { } task ? rows(task) : [], at, stays, quiet: quiet);

    /// Saves a pick on the task as it is now, and the keyboard goes back to the fact.
    private void Change(string id, Action<TaskItem> change)
    {
        if (Model.SelectedTask is { } now) change(now);
        Focus(id);
    }

    private void PickStatus(Point at) => Pick("Status", at, task => Picks.Status(Model, Model.LanesFor(task.ProjectId), lane => lane.Id == task.LaneId,
        lane => Change("panel-status", now => { if (now.LaneId != lane.Id) Model.MoveWithUndo(now, lane, 0); })));

    private void PickPriority(Point at) => Pick("Priority", at, task => Picks.Priority(value => value == task.Priority,
        value => Change("panel-priority", now => Model.SetPriority(value, now))), quiet: true);

    private void PickKind(Point at) => Pick("Type", at, task => Picks.Kind(value => value == task.Kind,
        value => Change("panel-type", now => Model.Save(now with { Kind = value }))), quiet: true);

    private void PickModule(Point at) => Pick("Module", at, task => Picks.Module(shell, task.ProjectId, id => id == task.ModuleId,
        id => Change("panel-module", now => Model.Save(now with { ModuleId = id }))));

    /// Several labels can be on, so the list stays open and each pick turns one on or off.
    private void PickLabels(Point at) => Pick("Labels", at, task => Picks.Labels(shell, task.ProjectId, label => task.LabelIds.Contains(label.Id),
        label => { if (Model.SelectedTask is { } now) Model.ToggleLabel(label, now); }, task.LabelIds.Count > 0,
        () => Change("panel-labels", now => Model.SetLabels(now, [])), () => Focus("panel-labels")), stays: true);

    internal static Flyout FlyoutAt(FrameworkElement host, Point at, FrameworkElement content, Action? opened = null)
    {
        var flyout = Motion.Opens(new Flyout { Content = content, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        if (Ui.UsesTintedOverlays) flyout.FlyoutPresenterStyle = Ui.OverlayStyle<FlyoutPresenter>();
        flyout.Opened += (_, _) =>
        {
            // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
            Cursors.Watch(content);
            opened?.Invoke();
        };
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        flyout.ShowAt(host, new FlyoutShowOptions { Position = PickList.Within(host, at, content.DesiredSize.Width + 26), Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        return flyout;
    }

    private void PickDate(Point at, bool due)
    {
        if (Model.SelectedTask is not { } task) return;
        var id = due ? "panel-due" : "panel-start";
        Picks.Day(host, at, id, due ? "Due date" : "Start date", due ? task.DueDate : task.StartDate, value =>
            Change(id, now => Model.Save(due ? now with { DueDate = value } : now with { StartDate = value })));
    }

    /// The commit this task was done in: one of the last in the project's repository, or an id typed or
    /// pasted, which the core looks up there. Without a repository, or a commit in it, only the field.
    private async void EditCommit(Point at)
    {
        if (Model.SelectedTask is not { } task) return;
        var (store, project) = (Model.Store, task.ProjectId);
        List<RecentCommit> last;
        try { last = await Task.Run(() => store.RecentCommits(project)); }
        catch (CoreException) { last = new List<RecentCommit>(); }
        if (Model.SelectedTask?.Id != task.Id || host.XamlRoot is null) return;
        if (last.Count == 0)
        {
            TypeCommit(at, task);
            return;
        }
        void Set(string? commit)
        {
            if (Model.SelectedTask is { } now && now.Id == task.Id) Model.SetCommit(now, commit);
        }
        PickList.Show(host, "Commit", () =>
        {
            var rows = last.Select(commit => new PickList.Row(commit.Title, () => Set(commit.Id), Ui.Icon(LineIcon.Code, 14, Ui.TextSecondary), commit.Id == task.CommitId)
            {
                Note = commit.Id[..Math.Min(7, commit.Id.Length)],
            }).ToList();
            if (task.CommitId is { Length: > 0 }) rows.Add(new PickList.Row("Unlink the commit", () => Set(null), Ui.Icon(LineIcon.Close, 14, Ui.TextSecondary)) { Apart = true });
            return rows;
        }, at, closed: () => Focus("panel-commit"), width: 300, id: "commit",
            other: words => words.Length is >= 4 and <= 64 && words.All(char.IsAsciiHexDigit)
                ? new PickList.Row($"Link commit {words}", () => Set(words), Ui.Icon(LineIcon.Code, 14, Ui.TextSecondary)) : null,
            head: $"Last commits in {ProjectOverview.ShortPath(Model.RepositoryOf(project) ?? "")}");
    }

    private void TypeCommit(Point at, TaskItem task)
    {
        var box = new TextBox { InputScope = Ui.NoSuggestions(), PlaceholderText = "Commit ID", Text = task.CommitId ?? "", FontFamily = Ui.Mono, Width = 280 }.Id("panel-commit-input", "Commit ID");
        Flyout? flyout = null;
        box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            flyout?.Hide();
            if (Model.SelectedTask is { } now) Model.SetCommit(now, box.Text);
            Focus("panel-commit");
        };
        var hint = Ui.Small("Return links the commit. Leave it empty to unlink.");
        flyout = FlyoutAt(host, at, Ui.Column(6, box, hint), () =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        });
    }
}

/// <summary>
/// A task's title, description, and how to test in the fields of the task panel or of its full
/// page. `Load` writes what the store has into a field unless it is being typed in; what was typed
/// is saved after two seconds of rest, on leaving the field, and when another task or none is loaded.
/// </summary>
internal sealed class TaskText
{
    private readonly AppModel model;
    private readonly TextBox title;
    private readonly MarkdownEditor notes, howToTest;
    private readonly TaskAttachments pictures;
    private readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromSeconds(2) };
    private string loadedTitle = "", titleAtFocus = "", loadedNotes = "", loadedHowToTest = "";
    private bool syncing;
    /// The task as it was when its texts were put in the fields: what a save is compared with.
    private TaskItem? held;

    /// The task in the fields.
    public string? TaskId { get; private set; }
    /// Something was typed, saved, or loaded: `Unsaved` says whether a field holds what the store doesn't.
    public event Action? Changed;
    public bool Unsaved => TaskId is not null && (title.Text != loadedTitle || notes.Text != loadedNotes || howToTest.Text != loadedHowToTest);

    public TaskText(AppModel model, TextBox title, MarkdownEditor notes, MarkdownEditor howToTest, TaskAttachments pictures)
    {
        (this.model, this.title, this.notes, this.howToTest, this.pictures) = (model, title, notes, howToTest, pictures);
        Changed += pictures.ShowRest;
        pause.Tick += (_, _) => Save();
        notes.Changed += Edited;
        notes.FocusLost += () => Leave();
        howToTest.Changed += Edited;
        howToTest.FocusLost += () => Leave();
        title.TextChanged += (_, _) => Edited();
        title.GotFocus += (_, _) => titleAtFocus = loadedTitle;
        title.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                Save();
            }
            else if (e.Key == VirtualKey.Escape && title.Text != titleAtFocus)
            {
                // Escape puts back the title as it was when the field was entered; the next one closes.
                e.Handled = true;
                title.Text = titleAtFocus;
                title.SelectionStart = title.Text.Length;
                Save();
            }
        };
        title.LostFocus += (_, _) => Save();
    }

    /// The fields are left: what was typed is saved, and then a picture that was taken out of the texts
    /// is deleted. `always`: the task goes away, or the window does, even while a field has the keyboard.
    public void Leave(bool always = false)
    {
        var (id, gone) = (TaskId, pictures.TakenOut(always));
        Save();
        if (id is not null && gone.Count > 0) pictures.Delete(id, gone);
    }

    public void Load(TaskItem? task)
    {
        var isNew = task?.Id != TaskId;
        if (isNew && TaskId is not null) Leave(always: true);
        TaskId = task?.Id;
        if (task is null) return;
        held = task;
        syncing = true;
        try
        {
            if (isNew || (title.Text == loadedTitle && title.FocusState == FocusState.Unfocused))
            {
                loadedTitle = task.Title;
                title.Text = task.Title;
            }
            if (isNew || (notes.Text == loadedNotes && !notes.IsFocused))
            {
                loadedNotes = task.Notes;
                notes.Text = task.Notes;
            }
            if (isNew || (howToTest.Text == loadedHowToTest && !howToTest.IsFocused))
            {
                loadedHowToTest = task.HowToTest;
                howToTest.Text = task.HowToTest;
            }
        }
        finally
        {
            syncing = false;
        }
        if (isNew) Changed?.Invoke();
    }

    private void Edited()
    {
        if (syncing || TaskId is null) return;
        pause.Stop();
        pause.Start();
        Changed?.Invoke();
    }

    /// Writes what was typed. A text that an agent changed meanwhile is not written over: it waits
    /// for the person to pick one (`AppModel.Conflicts`), and the field keeps what is in it.
    public void Save()
    {
        pause.Stop();
        if (syncing || held is not { } was || TaskId != was.Id || model.Conflicts.Any(open => open.Task.Id == was.Id)) return;
        var titleDirty = title.Text != loadedTitle;
        var notesDirty = notes.Text != loadedNotes;
        var planDirty = howToTest.Text != loadedHowToTest;
        if (!titleDirty && !notesDirty && !planDirty)
        {
            if (model.Tasks.FirstOrDefault(item => item.Id == TaskId) is not { } task) return;
            Quietly(() =>
            {
                if (title.FocusState == FocusState.Unfocused && task.Title != loadedTitle) title.Text = loadedTitle = task.Title;
                if (!notes.IsFocused && task.Notes != loadedNotes) notes.Text = loadedNotes = task.Notes;
            });
            return;
        }
        var read = was with { Title = loadedTitle, Notes = loadedNotes, HowToTest = loadedHowToTest };
        var edited = read with { Notes = notes.Text, HowToTest = howToTest.Text };
        var newTitle = title.Text.Trim();
        if (newTitle.Length > 0) edited = edited with { Title = newTitle };
        // An empty title is refused: the task keeps the one it has.
        else if (title.FocusState == FocusState.Unfocused) Quietly(() => title.Text = loadedTitle);
        // A save that fails shows as a message; what was typed stays, since the loaded text is the old one still.
        if (model.SaveTexts(read, edited, Save, Picked) is { Task: var saved })
        {
            if (newTitle.Length > 0 && saved.Title == edited.Title) loadedTitle = title.Text;
            if (saved.Notes == edited.Notes) loadedNotes = notes.Text;
            if (saved.HowToTest == edited.HowToTest) loadedHowToTest = howToTest.Text;
        }
        Changed?.Invoke();
    }

    /// One of the two texts was picked: the field shows it, unless another task is in the fields by now.
    private void Picked(OpenConflict conflict, bool mine)
    {
        if (TaskId != conflict.Task.Id) return;
        var kept = mine ? conflict.Text.Mine : conflict.Text.Theirs;
        Quietly(() =>
        {
            switch (conflict.Text.Field)
            {
                case "notes": notes.Text = loadedNotes = kept; break;
                case "how to test": howToTest.Text = loadedHowToTest = kept; break;
                default: title.Text = loadedTitle = kept; break;
            }
        });
        Changed?.Invoke();
    }

    /// The app writes in the fields: nobody typed.
    private void Quietly(Action write)
    {
        syncing = true;
        try { write(); }
        finally { syncing = false; }
    }
}
