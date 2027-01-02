using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The Archive (OB-70): everything put away, over the page it was opened from. One list from the
/// core (`AppModel.Archive`), read 100 rows at a time as they come near the view, in an
/// <see cref="ItemsRepeater"/> whose rows are filled again as it scrolls. Opening an item shows it
/// for reading in the list's place: nothing can be changed until it is restored.
/// </summary>
public sealed class ArchivePage
{
    private const int PageSize = 100;
    /// The search field is there from this many items on.
    private const int SearchFrom = 21;

    /// A line of the list: an item, or the heading over the other projects' (`Item` is null).
    private sealed record Line(ArchivedItem? Item)
    {
        public string Key => Item is null ? "other" : $"{Item.Kind}:{Item.Id}";
    }

    private readonly MainWindow shell;
    private readonly Border bar = new() { Height = 48, Padding = new Thickness(24, 0, 16, 0), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly Grid body = new();
    private readonly ScrollViewer scroll = Scroller();
    private readonly ScrollViewer reader = Scroller();
    private readonly TextBox search = new() { PlaceholderText = "Search the archive", Width = 220, Height = 28, MinHeight = 0, Padding = new Thickness(30, 4, 8, 4) };
    private readonly Grid searchBox;
    private readonly DispatcherTimer pause = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer glide = new() { Interval = TimeSpan.FromMilliseconds(240) };
    private Button filter = null!;
    private Border chosenBar = null!;
    private TextBlock chosenCount = null!;
    private Border empty = null!;
    private ItemsRepeater repeater = null!;
    private Rows rows = null!;
    private ObservableCollection<Line> source = new();
    private List<ArchivedItem> items = new();
    private int total;
    /// As wide as the longest id, so names line up.
    private double idWidth = 56;
    private bool stale = true, shown, more;
    private string look = "", asked = "";
    private readonly HashSet<string> chosen = new();
    private string? anchor;
    private ArchivedItem? reading;

    public Grid Element { get; } = new();
    private AppModel Model => shell.Model;

    public ArchivePage(MainWindow shell)
    {
        this.shell = shell;
        Element.Id("archived-items", "Archive");
        Element.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Element.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Element.Children.Add(bar);
        Grid.SetRow(body, 1);
        Element.Children.Add(body);
        search.Id("archive-search", "Search the archive");
        searchBox = Ui.WithSearchIcon(search);
        search.TextChanged += (_, _) => { pause.Stop(); pause.Start(); };
        pause.Tick += (_, _) =>
        {
            pause.Stop();
            if (search.Text.Trim() == asked) return;
            (stale, asked) = (true, search.Text.Trim());
            chosen.Clear();
            Render();
        };
        glide.Tick += (_, _) =>
        {
            glide.Stop();
            foreach (var row in rows.Live) Motion.HoldRoom(row);
        };
        Element.KeyDown += (_, e) =>
        {
            if (e.Handled || (e.Key != VirtualKey.Escape && !(e.Key == VirtualKey.Left && Held(VirtualKey.Menu)))) return;
            e.Handled = true;
            Back(e.Key == VirtualKey.Escape);
        };
        Model.Reloaded += () => stale = true;
    }

    private static ScrollViewer Scroller() => new()
    {
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    private static bool Held(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// One step out: the item that is read, the chosen rows, the search, then the page.
    public void Back(bool steps = true)
    {
        if (reading is { } was)
        {
            reading = null;
            ShowReader();
            FocusRow(was.Id);
        }
        else if (steps && chosen.Count > 0) Choose(() => chosen.Clear());
        else if (steps && search.Text.Length > 0) search.Text = "";
        else Model.CloseArchive();
    }

    public void Render()
    {
        if (!Model.ShowsArchive)
        {
            if (!shown) return;
            shown = false;
            reading = null;
            chosen.Clear();
            asked = search.Text = "";
            source = new();
            repeater.ItemsSource = source;
            return;
        }
        var now = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        var enters = !shown;
        // A row that is another element after this loses the keyboard: it goes to the row's new one.
        var had = enters ? null : rows.Live.OfType<Row>().FirstOrDefault(row => row.Parts.Any(part => part.FocusState != FocusState.Unfocused))?.Item?.Id;
        if (now != look)
        {
            look = now;
            Build();
            stale = true;
        }
        if (enters || stale)
        {
            Read(enters);
            // After the layout, which is when the old one goes.
            if (had is not null) shell.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (shown && reading is null && Model.OpenPresentation is null && !shell.KeyboardInPage) FocusRow(had, FocusState.Programmatic);
            });
            if (enters) scroll.ChangeView(null, 0, null, true);
        }
        shown = true;
        if (enters) shell.DispatcherQueue.TryEnqueue(() =>
        {
            // Without its ring when the page was opened with the mouse.
            FocusRow(items.FirstOrDefault()?.Id, FocusState.Programmatic);
        });
    }

    // ---- The page ----

    private void Build()
    {
        bar.BorderBrush = Ui.Line;
        filter = Ui.Button("", () => { }, kind: ButtonKind.Quiet);
        filter.Flyout = Ui.LazyMenu(() =>
        {
            var menu = Ui.Menu();
            foreach (var (choice, icon) in new (ArchiveFilter, LineIcon?)[] { (ArchiveFilter.Everything, null), (ArchiveFilter.Projects, LineIcon.Folder), (ArchiveFilter.Tasks, LineIcon.WorkItems), (ArchiveFilter.Designs, LineIcon.Canvas) })
            {
                var item = Ui.Radio($"{choice}", "archive-filter", choice == Model.ArchiveFilter, () =>
                {
                    Model.ArchiveFilter = choice;
                    chosen.Clear();
                    stale = true;
                    Render();
                    scroll.ChangeView(null, 0, null, true);
                }, icon is { } drawn ? Icons.ForMenu(drawn) : null);
                menu.Items.Add(item.Id($"archive-filter-{choice.ToString().ToLowerInvariant()}", $"{choice}"));
            }
            return menu;
        });
        if (searchBox.Parent is Panel old) old.Children.Remove(searchBox);
        var title = Ui.BodyStrong("Archive").Align(vertical: VerticalAlignment.Center);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        bar.Child = Ui.Columns("*,auto,auto", title, searchBox.Margin(0, 0, 8, 0), filter.Align(vertical: VerticalAlignment.Center));

        rows = new Rows(this);
        repeater = new ItemsRepeater
        {
            Layout = new StackLayout { Orientation = Orientation.Vertical, Spacing = 6 },
            ItemTemplate = rows,
            ItemsSource = source,
            TabFocusNavigation = KeyboardNavigationMode.Once,
        };
        repeater.PreviewKeyDown += OnKey;
        empty = new Border { Padding = new Thickness(0, 120, 0, 0) }.Id("archive-empty");
        // A Grid and not a StackPanel, so the repeater knows how much of it is in view.
        var column = Ui.Rows("auto,auto,auto",
            Ui.Text("Hidden from every view. Agents see it only when they ask for the archive.", 13, null, Ui.TextSecondary, wrap: true).Margin(12, 0, 12, 16),
            empty, repeater);
        column.MaxWidth = 880;
        column.Margin = new Thickness(24, 28, 24, 28);
        // In a Grid: alone, a column without rows was as wide as its first line and not in the middle.
        scroll.Content = new Grid { Children = { column } };

        chosenCount = Ui.BodyStrong("").Align(vertical: VerticalAlignment.Center);
        chosenBar = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16),
            Background = Ui.Raised, BorderBrush = Ui.StrongLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 6, 6, 6), Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 16),
            Visibility = Visibility.Collapsed,
            Child = Ui.Row(4,
                chosenCount.Margin(0, 0, 10, 0),
                Ui.Button("Restore", () => Restore(Chosen()), kind: ButtonKind.Quiet).Id("archive-bulk-restore", "Restore the selected items"),
                Ui.Button("Delete for ever", () => _ = Delete(Chosen()), kind: ButtonKind.Quiet).Id("archive-bulk-delete", "Delete the selected items for ever"),
                Ui.IconButton(LineIcon.Close, "Clear the selection", () => Choose(() => chosen.Clear()), "Esc").Id("archive-bulk-clear")),
        }.Id("archive-bulk", "Selected items");
        body.Children.Clear();
        body.Children.Add(scroll);
        body.Children.Add(reader);
        body.Children.Add(chosenBar);
        ShowReader();
    }

    /// Reads the list again, as far as it was read, and brings the rows to it by what differs.
    private void Read(bool reset)
    {
        stale = false;
        var list = Model.Archive(asked, 0, Math.Max(PageSize, reset ? 0 : items.Count));
        (items, total) = (list.Items, list.Total);
        chosen.IntersectWith(items.Select(item => item.Id));
        idWidth = Math.Max(56, 7.2 * items.Select(item => item.Key.Length).DefaultIfEmpty().Max());
        filter.Content = Ui.Row(4, Ui.Text($"{Model.ArchiveFilter}", 13), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary));
        filter.Id("archive-filter", $"Show: {Model.ArchiveFilter}");
        searchBox.Visibility = asked.Length > 0 || total >= SearchFrom || search.FocusState != FocusState.Unfocused ? Visibility.Visible : Visibility.Collapsed;
        empty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (total == 0) empty.Child = asked.Length > 0
            ? States.Empty(LineIcon.Search, $"Nothing in the archive matches \u201C{asked}\u201D", "Try another word, or fewer of them.")
            : States.Empty(LineIcon.Archive, "Nothing here", "Archive a task or project and it waits here until you want it back.");
        if (empty.Child is FrameworkElement says) says.Width = 420;

        var next = Lines();
        var (keys, have) = (next.Select(line => line.Key).ToHashSet(), source.Select(line => line.Key).ToHashSet());
        if (reset || source.Count(line => !keys.Contains(line.Key)) + next.Count(line => !have.Contains(line.Key)) > PageSize)
        {
            source = new ObservableCollection<Line>(next);
            repeater.ItemsSource = source;
        }
        else
        {
            for (var index = source.Count - 1; index >= 0; index--)
                if (!keys.Contains(source[index].Key)) source.RemoveAt(index);
            for (var index = 0; index < next.Count; index++)
            {
                if (index < source.Count && source[index].Key == next[index].Key)
                {
                    if (source[index] != next[index]) source[index] = next[index];
                    continue;
                }
                var from = -1;
                for (var at = index + 1; at < source.Count && from < 0; at++) if (source[at].Key == next[index].Key) from = at;
                if (from >= 0) source.RemoveAt(from);
                source.Insert(index, next[index]);
            }
        }
        Dress();
        // The item that is read is gone from the archive: it was restored or deleted elsewhere.
        if (reading is { } open && items.All(item => item.Id != open.Id)) { reading = null; ShowReader(); }
    }

    private List<Line> Lines()
    {
        var lines = new List<Line>(items.Count + 1);
        foreach (var item in items)
        {
            if (item.Elsewhere && lines.Count > 0 && lines[^1].Item is { Elsewhere: false }) lines.Add(new Line((ArchivedItem?)null));
            lines.Add(new Line(item));
        }
        return lines;
    }

    /// The next hundred, once the view is near the end of what was read.
    private void Near(Line line)
    {
        if (more || items.Count >= total || source.IndexOf(line) < source.Count - 20) return;
        more = true;
        shell.DispatcherQueue.TryEnqueue(() =>
        {
            more = false;
            if (!shown || stale) return;
            var list = Model.Archive(asked, items.Count, PageSize);
            total = list.Total;
            if (list.Items.Count == 0) return;
            items.AddRange(list.Items);
            foreach (var line in Lines().Skip(source.Count).ToList()) source.Add(line);
        });
    }

    // ---- Choosing rows ----

    private List<ArchivedItem> Chosen() => items.Where(item => chosen.Contains(item.Id)).ToList();

    private void Choose(Action change)
    {
        change();
        Dress();
    }

    private void Choose(ArchivedItem item, bool range) => Choose(() =>
    {
        var (from, to) = (items.FindIndex(one => one.Id == anchor), items.FindIndex(one => one.Id == item.Id));
        if (range && from >= 0 && to >= 0)
        {
            foreach (var one in items.GetRange(Math.Min(from, to), Math.Abs(to - from) + 1)) chosen.Add(one.Id);
            return;
        }
        if (!chosen.Remove(item.Id)) chosen.Add(item.Id);
        anchor = item.Id;
    });

    private void Dress()
    {
        chosenCount.Text = $"{chosen.Count} selected";
        chosenBar.Visibility = chosen.Count > 0 && reading is null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in rows.Live.OfType<Row>()) row.Dress();
    }

    // ---- What the rows do ----

    private bool leaving;

    /// The rows fade, then the change is made and the rows under them slide up.
    private void Leave(IReadOnlyList<ArchivedItem> gone, Func<bool> change)
    {
        if (leaving || gone.Count == 0) return;
        leaving = true;
        var ids = gone.Select(item => item.Id).ToHashSet();
        var next = items.SkipWhile(item => !ids.Contains(item.Id)).FirstOrDefault(item => !ids.Contains(item.Id)) ?? items.LastOrDefault(item => !ids.Contains(item.Id));
        foreach (var row in rows.Live.OfType<Row>().Where(row => row.Item is { } item && ids.Contains(item.Id))) row.FadeAway();
        void Change()
        {
            leaving = false;
            reading = null;
            foreach (var row in rows.Live) Motion.MakeRoom(row);
            glide.Stop();
            glide.Start();
            var done = change();
            ShowReader();
            // Refused: the rows are there as they were.
            if (!Model.ShowsArchive) return;
            Read(reset: !done);
            FocusRow(next?.Id);
        }
        if (!Motion.Moves)
        {
            Change();
            return;
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) => { timer.Stop(); Change(); };
        timer.Start();
    }

    private void Restore(IReadOnlyList<ArchivedItem> back) => Leave(back, () => Model.RestoreArchived(back) is not null);

    private async Task Delete(IReadOnlyList<ArchivedItem> gone)
    {
        if (gone.Count == 0) return;
        var projects = gone.Where(item => item.Kind == ArchivedKind.Project).ToList();
        if (projects.Count > 0 && gone.Count > 1)
        {
            shell.ShowError("Delete a project by itself: it asks for the project's key.");
            return;
        }
        var item = gone[0];
        var sure = projects.Count == 1
            ? await Dialogs.DeleteProject(shell, item.Name, item.Key, $"{Day.Counted(item.Tasks, "task")} {(item.Tasks == 1 ? "goes" : "go")}", "archive-delete") == Dialogs.Deleting.Yes
            : gone.Count == 1 ? await shell.Confirm($"Delete {item.Key} for ever?", "Its history and files go too. This cannot be undone.", "Delete for ever")
            : await shell.Confirm($"Delete {gone.Count} items for ever?", $"{string.Join(", ", gone.Take(6).Select(one => one.Key))}{(gone.Count > 6 ? $" and {gone.Count - 6} more" : "")}. Their history and files go too. This cannot be undone.", "Delete for ever");
        if (!sure) return;
        Leave(gone, () =>
        {
            var deleted = Model.DeleteArchived(gone);
            if (deleted) Model.Toasts.Show(new Toast { Id = "archive-deleted", Title = gone.Count == 1 ? $"{item.Called} is deleted" : $"{gone.Count} items are deleted" });
            return deleted;
        });
    }

    // ---- Keyboard ----

    private void FocusRow(string? id, FocusState how = FocusState.Keyboard)
    {
        var index = id is null ? -1 : source.ToList().FindIndex(line => line.Item?.Id == id);
        if (index < 0 && id is not null) index = source.Count - 1;
        if (index < 0)
        {
            filter.Focus(FocusState.Programmatic);
            return;
        }
        FocusLine(index, how: how);
    }

    private void FocusLine(int index, int part = 0, FocusState how = FocusState.Keyboard)
    {
        if (repeater.GetOrCreateElement(index) is not Row row) return;
        repeater.UpdateLayout();
        row.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        row.Parts[Math.Min(part, row.Parts.Length - 1)].Focus(how);
    }

    /// Up and Down go between rows, Left and Right between a row's buttons.
    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        Row? row = null;
        for (var at = e.OriginalSource as DependencyObject; at is not null && row is null && !ReferenceEquals(at, repeater); at = VisualTreeHelper.GetParent(at)) row = at as Row;
        if (row?.Item is not { } item || Held(VirtualKey.Menu)) return;
        var index = repeater.GetElementIndex(row);
        var part = Math.Max(0, Array.FindIndex(row.Parts, button => button.FocusState != FocusState.Unfocused));
        switch (e.Key)
        {
            case VirtualKey.Up or VirtualKey.Down:
                var step = e.Key == VirtualKey.Down ? 1 : -1;
                var to = index + step;
                if (to >= 0 && to < source.Count && source[to].Item is null) to += step;
                if (to < 0 || to >= source.Count) break;
                FocusLine(to, part);
                if (Held(VirtualKey.Shift) && source[to].Item is { } reached)
                {
                    if (chosen.Count == 0) Choose(item, range: false);
                    Choose(reached, range: true);
                }
                break;
            case VirtualKey.Left when part > 0: row.Parts[part - 1].Focus(FocusState.Keyboard); break;
            case VirtualKey.Right when part < row.Parts.Length - 1: row.Parts[part + 1].Focus(FocusState.Keyboard); break;
            case VirtualKey.Space when part == 0: Choose(item, Held(VirtualKey.Shift)); break;
            case VirtualKey.Delete: _ = Delete(chosen.Contains(item.Id) ? Chosen() : [item]); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---- Reading ----

    private void ShowReader()
    {
        scroll.Visibility = reading is null ? Visibility.Visible : Visibility.Collapsed;
        reader.Visibility = reading is null ? Visibility.Collapsed : Visibility.Visible;
        reader.Content = reading is { } item ? Reader(item) : null;
        if (rows.Live.Count > 0 || chosen.Count > 0) Dress();
        if (reading is null) return;
        reader.ChangeView(null, 0, null, true);
        Motion.Enter(reader);
    }

    private void Open(ArchivedItem item)
    {
        reading = item;
        ShowReader();
    }

    /// The item as it was put away, as text and pictures.
    private FrameworkElement Reader(ArchivedItem item)
    {
        var back = Ui.IconButton(LineIcon.ChevronLeft, "Back to the archive", () => Back(false), "Esc").Id("archive-reader-back");
        back.Loaded += (_, _) => back.Focus(FocusState.Programmatic);
        var line = new Border
        {
            Background = Ui.Sunk, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 6, 6, 6), Margin = new Thickness(0, 0, 0, 20),
            Child = Ui.Columns("auto,*,auto", back,
                Ui.Text(item.Since, 13, null, Ui.TextSecondary).Align(vertical: VerticalAlignment.Center).Margin(8, 0, 8, 0),
                Ui.Button("Restore", () => Restore([item]), kind: ButtonKind.Primary).Id("archive-reader-restore", $"Restore {item.Called}")),
        };
        var title = Ui.Title(item.Name).Id("archive-reader-title");
        title.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var column = Ui.Column(8, line, Ui.Small(item.Kind == ArchivedKind.Project ? item.Key : $"{item.Key}, {item.ProjectName}"), title);
        column.MaxWidth = 640;
        column.Margin = new Thickness(24, 28, 24, 48);
        switch (item.Kind)
        {
            case ArchivedKind.Task when Model.Attempt(() => Model.Store.Task(item.Id)) is { } task: Task(column, task); break;
            case ArchivedKind.Prototype: Prototype(column, item); break;
            // ponytail: a design page is read as its outline, tables, and comments; draw it once an archived page can be opened locked.
            case ArchivedKind.Canvas: Text(column, Body(Model.HandOff(item.Key, ["brief"], full: true)?.Markdown)); break;
            case ArchivedKind.Project: Text(column, Body(Model.HandOff(item.Key, ["repo"], full: false)?.Markdown)); break;
        }
        return column;

        // The text's own first heading is the title above it.
        static string Body(string? markdown) => markdown is null ? "" : string.Join('\n', markdown.Split('\n').SkipWhile(row => row.StartsWith("# ", StringComparison.Ordinal))).Trim();
    }

    private void Text(StackPanel column, string markdown, string? heading = null, PictureHost? pictures = null)
    {
        if (markdown.Trim().Length == 0) return;
        if (heading is not null) column.Children.Add(Ui.BodyStrong(heading).Margin(0, 16, 0, 0));
        column.Children.Add(MarkdownEditor.ReadOnly(shell, markdown, pictures).Margin(0, 8, 0, 0));
    }

    private void Task(StackPanel column, TaskItem task)
    {
        var lane = Model.Attempt(() => Model.Store.Lanes(task.ProjectId))?.FirstOrDefault(one => one.Id == task.LaneId);
        var labels = Model.Attempt(() => Model.Store.Labels(task.ProjectId)) ?? [];
        var module = task.ModuleId is null ? null : Model.Attempt(() => Model.Store.Modules(task.ProjectId))?.FirstOrDefault(one => one.Id == task.ModuleId);
        var facts = new List<string?> { lane?.Name, task.Priority == Priority.None ? null : $"{task.Priority.Title()} priority", Day.Range(task.StartDate, task.DueDate), module?.Name };
        facts.AddRange(labels.Where(label => task.LabelIds.Contains(label.Id)).Select(label => label.Name));
        column.Children.Add(Ui.Row(8, Parts.StatusIcon(task.Status), Ui.Text(string.Join(", ", facts.Where(fact => !string.IsNullOrEmpty(fact))), 13, null, Ui.TextSecondary, wrap: true)));
        var files = Model.Attempt(() => Model.Store.Attachments(task.Id)) ?? [];
        var pictures = new ReadPictures(shell, files);
        Text(column, task.Notes, pictures: pictures);
        var shown = Pictures.Shown(task.Notes).Concat(Pictures.Shown(task.HowToTest)).ToHashSet();
        // The ones no text mentions, at the end of the description, oldest first.
        foreach (var file in files.Where(file => !shown.Contains(file.Name)).Reverse()) column.Children.Add(pictures.View(file.Name, "").Margin(0, 12, 0, 0));
        Text(column, task.HowToTest, "How to test", pictures);
    }

    private void Prototype(StackPanel column, ArchivedItem item)
    {
        if (Model.Attempt(() => Model.Store.Prototypes(item.ProjectId, archived: true))?.FirstOrDefault(one => one.Id == item.Id) is not { } prototype) return;
        column.Children.Add(Ui.Text($"Version {prototype.Version}", 13, null, Ui.TextSecondary));
        if ((PrototypePictures.Kept(shell.Launch, item.Id, large: true) ?? PrototypePictures.Kept(shell.Launch, item.Id)) is { } file) column.Children.Add(Picture(file, item.Name));
        Text(column, prototype.Description);
    }

    private static Border Picture(string file, string name)
    {
        var image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, MaxHeight = 480 };
        AutomationProperties.SetName(image, name);
        _ = PrototypePictures.Load(image, file, 1280);
        return new Border { Child = image, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    }

    // ---- Rows ----

    private sealed class Rows(ArchivePage page) : IElementFactory
    {
        private readonly Stack<Row> resting = new();
        /// The elements that show a line now.
        public readonly HashSet<UIElement> Live = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var line = (Line)args.Data;
            UIElement element;
            if (line.Item is { } item)
            {
                var row = resting.Count > 0 ? resting.Pop() : new Row(page);
                row.Fill(item);
                element = row;
            }
            else
            {
                var heading = Ui.BodyStrong("Other projects").Margin(12, 20, 12, 8);
                AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
                element = heading;
            }
            Live.Add(element);
            page.Near(line);
            return element;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            Motion.HoldRoom(args.Element);
            Live.Remove(args.Element);
            // A row that faded away is not used again.
            if (args.Element is not Row { Faded: false } row)
            {
                args.Element.Visibility = Visibility.Collapsed;
                return;
            }
            row.Rest();
            resting.Push(row);
        }
    }

    /// 44 px: the item's icon or ring, its id, its name, one fact, Restore, and Delete for ever.
    private sealed partial class Row : Grid
    {
        private readonly ArchivePage page;
        private readonly Border icon = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock id = Ui.Small("", Ui.TextTertiary), name = Ui.Text(""), fact = Ui.Small("", Ui.TextSecondary);
        private readonly Button open, delete, restore;
        private bool over;

        public ArchivedItem? Item { get; private set; }
        public bool Faded { get; private set; }
        /// What Left and Right go through.
        public Button[] Parts { get; }

        public Row(ArchivePage page)
        {
            this.page = page;
            Height = 44;
            Padding = new Thickness(0, 0, 12, 0);
            CornerRadius = new CornerRadius(6);
            id.Margin = new Thickness(0, 0, 12, 0);
            id.VerticalAlignment = name.VerticalAlignment = fact.VerticalAlignment = VerticalAlignment.Center;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.Margin = fact.Margin = new Thickness(0, 0, 12, 0);
            open = new Button
            {
                Content = Ui.Columns("28,auto,*,auto", icon.Align(HorizontalAlignment.Left, VerticalAlignment.Center), id, name, fact),
                Padding = new Thickness(12, 0, 0, 0), MinHeight = 0, Background = Ui.Transparent, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            // The row shows the hover, not the button inside it.
            open.Resources["ButtonBackgroundPointerOver"] = Ui.Transparent;
            open.Resources["ButtonBackgroundPressed"] = Ui.Transparent;
            open.Click += (_, _) =>
            {
                if (Item is not { } item) return;
                if (Held(VirtualKey.Shift)) page.Choose(item, range: true);
                else if (Held(VirtualKey.Control)) page.Choose(item, range: false);
                else page.Open(item);
            };
            delete = Ui.IconButton(LineIcon.Trash, "Delete for ever", () => { if (Item is { } item) _ = page.Delete([item]); }, "Del");
            Cursors.Menu[this] = Menu();
            restore = Ui.Button("Restore", () => { if (Item is { } item) page.Restore([item]); }, kind: ButtonKind.Quiet);
            restore.VerticalAlignment = delete.VerticalAlignment = VerticalAlignment.Center;
            restore.Margin = new Thickness(0, 0, 12, 0);
            Parts = [open, restore, delete];
            Children.Add(Ui.Columns("*,auto,auto", open, restore, delete));
            PointerEntered += (_, _) => { over = true; Dress(); };
            PointerExited += (_, _) => { over = false; Dress(); };
        }

        private MenuFlyout Menu() => Ui.LazyMenu(() =>
        {
            var item = Item!;
            return Ui.Menu(
                Ui.Item("Open", () => page.Open(item), LineIcon.Expand, id: $"archived-open-{item.Key}"),
                Ui.Item("Restore", () => page.Restore([item]), LineIcon.Undo, id: $"archived-menu-restore-{item.Key}"),
                Ui.Separator(),
                Ui.Item("Delete for ever", () => _ = page.Delete([item]), LineIcon.Trash, id: $"archived-menu-delete-{item.Key}", keys: "Del"));
        });

        public void Fill(ArchivedItem item)
        {
            Item = item;
            Visibility = Visibility.Visible;
            icon.Child = item.Kind == ArchivedKind.Task && item.Status is { } status ? Tavlane.App.Parts.StatusIcon(status)
                : Ui.Icon(item.Kind switch { ArchivedKind.Canvas => LineIcon.Canvas, ArchivedKind.Prototype => LineIcon.Prototypes, _ => LineIcon.Folder }, 16);
            id.Text = item.Key;
            name.Text = item.Name;
            fact.Text = item.Fact;
            open.Id($"archived-row-{item.Key}", $"{item.Key} {item.Name}, {item.Fact}");
            delete.Id($"archived-delete-{item.Key}", $"Delete {item.Called} for ever");
            // A design page and a project keep the names their own lists gave this button.
            restore.Id(item.Kind switch
            {
                ArchivedKind.Canvas => $"canvas-restore-{item.Key}",
                ArchivedKind.Project => $"manage-restore-{item.Key}",
                _ => $"archived-restore-{item.Key}",
            }, $"Restore {item.Called}");
            Dress();
        }

        public void Dress()
        {
            var chosen = Item is { } item && page.chosen.Contains(item.Id);
            id.Width = page.idWidth;
            Background = chosen ? Ui.AccentWash : over ? Ui.Hover : Ui.Transparent;
            AutomationProperties.SetItemStatus(open, chosen ? "Selected" : "");
        }

        public void FadeAway()
        {
            Faded = true;
            // The question before it gives the keyboard back as it closes, and the list would hold on to the row.
            foreach (var part in Parts) part.IsTabStop = false;
            IsHitTestVisible = false;
            Motion.FadeOut(this);
        }

        /// Out of use: a test or a screen reader doesn't find a row that isn't shown.
        public void Rest()
        {
            (Item, over) = (null, false);
            Visibility = Visibility.Collapsed;
        }
    }
}
