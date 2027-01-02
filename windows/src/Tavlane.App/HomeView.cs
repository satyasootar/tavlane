using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// Home (OB-64): what to do now, across all projects. It draws what the core's one `home` call
/// returns (`Model.Home`), in the words of <see cref="HomeText"/>, and decides nothing itself: one
/// sentence, what agents finished and what they hold, Today and Up next beside Since yesterday, and the projects.
/// The page is built once and kept; a render writes the lists into it by what differs, so a row
/// keeps its element, and with it the keyboard. It is made again only for another theme or accent.
/// </summary>
public sealed class HomeView
{
    private const double Widest = 1024;
    /// The page's width from which Today and Since yesterday sit side by side.
    private const double TwoColumns = 860;
    /// How many rows Today shows before "Show all".
    private const int Shown = 8;

    private readonly MainWindow shell;
    private readonly ContentControl host = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ScrollViewer scroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly Dictionary<string, WorkingRow> workingRows = new();
    private TaskRows rows = null!;
    private readonly Dictionary<string, ProjectCard> projectCards = new();

    private string builtFor = "";
    private bool showsAllToday;
    private TextBlock greeting = null!, sentence = null!, todayNote = null!, recentNote = null!;
    private StackPanel page = null!, working = null!, todayRows = null!, nextRows = null!, recentRows = null!, left = null!, right = null!;
    private Border workingCard = null!;
    private Grid lists = null!, projects = null!;
    private Button allToday = null!;
    private Heading today = null!, next = null!, recent = null!, projectsTitle = null!;

    public FrameworkElement Element => host;
    private AppModel Model => shell.Model;

    public HomeView(MainWindow shell)
    {
        this.shell = shell;
        host.Id("home");
        scroll.SizeChanged += (_, e) =>
        {
            if (page is not null && e.NewSize.Width != e.PreviousSize.Width) Arrange();
        };
    }

    public void Render()
    {
        // Without a project the window shows New project (`NewProjectPage`).
        if (Model.Projects.Count == 0) return;
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        if (look != builtFor)
        {
            builtFor = look;
            Build();
        }
        if (!ReferenceEquals(host.Content, scroll)) host.Content = scroll;

        var home = Model.Home;
        greeting.Text = Day.Greeting(Day.Now());
        sentence.Text = HomeText.Sentence(home.Today);

        // A project deleted since the answer was kept is gone from these lists at once.
        bool Lives(TaskItem task) => Model.ProjectOf(task) is not null;
        FillWorking(home.Waiting.Where(item => Lives(item.Task)).ToList(), home.Working.Where(item => Lives(item.Task)).ToList());

        var due = home.Today.Where(item => Lives(item.Task)).ToList();
        var showing = showsAllToday || due.Count <= Shown + 1 ? due : due.Take(Shown).ToList();
        rows.Fill("home-task", todayRows, showing.Select(item => TaskLine("home-task", item.Task,
            item.Reason == HomeReason.Review ? "Waiting for you" : HomeText.Due(item.Task.DueDate),
            item.Reason switch { HomeReason.Late => Ui.Late, HomeReason.Due => Ui.Today, _ => Ui.TextTertiary })).ToList());
        today.Count = due.Count;
        todayNote.Visibility = due.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        allToday.Visibility = due.Count > Shown + 1 ? Visibility.Visible : Visibility.Collapsed;
        allToday.Content = showsAllToday ? "Show fewer" : $"Show all {due.Count}";

        var upNext = home.UpNext.Where(Lives).ToList();
        rows.Fill("home-next", nextRows, upNext.Select(task => TaskLine("home-next", task, HomeText.Due(task.DueDate), Ui.TextTertiary)).ToList());
        next.Count = upNext.Count;
        next.Visibility = upNext.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var changes = home.Recent.Where(item => Model.ProjectWithId(item.ProjectId) is not null).ToList();
        rows.Fill("home-recent", recentRows, changes.Select(ChangeLine).ToList());
        recent.Count = changes.Count;
        recentNote.Visibility = changes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        FillProjects(home.Projects.ToDictionary(project => project.ProjectId, StringComparer.Ordinal));
        projectsTitle.Count = Model.Projects.Count;
        Arrange();
    }

    // ---- The page ----

    private void Build()
    {
        workingRows.Clear();
        projectCards.Clear();
        rows = new TaskRows(shell, () => new UIElement[] { next, nextRows, allToday, right });

        greeting = Ui.Title("").Id("home-greeting");
        AutomationProperties.SetHeadingLevel(greeting, AutomationHeadingLevel.Level1);
        sentence = Ui.Text("", 13, null, Ui.TextSecondary, wrap: true).Id("home-sentence");
        var add = Ui.Button("New project", Model.BeginNewProject, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id("home-new-project");
        var header = Ui.Columns("*,auto", Ui.Column(4, greeting, sentence), add.Align(HorizontalAlignment.Right, VerticalAlignment.Center));

        working = Ui.Column(0);
        working.Padding = new Thickness(0, 4, 0, 4);
        workingCard = new Border
        {
            Child = working,
            Background = Ui.Raised,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        }.Id("home-working", "Working now");

        (today, next, recent, projectsTitle) = (new("home-today", "Today"), new("home-up-next", "Up next"), new("home-recent", "Since yesterday"), new("home-projects", "Projects"));
        (todayRows, nextRows, recentRows) = (Ui.Column(0), Ui.Column(0), Ui.Column(0));
        TextBlock Note(string text)
        {
            var note = Ui.Text(text, 13, null, Ui.TextTertiary);
            note.Height = 28;
            note.Padding = new Thickness(0, 5, 0, 0);
            return note;
        }
        todayNote = Note("Nothing is due today.").Id("home-nothing-today");
        recentNote = Note("Nothing has changed.");
        allToday = Ui.Button("", () =>
        {
            showsAllToday = !showsAllToday;
            Render();
        }, kind: ButtonKind.Quiet).Id("home-today-all");
        next.Margin = new Thickness(0, 24, 0, 4);
        left = Ui.Column(0, today, todayRows, todayNote, allToday, next, nextRows);
        right = Ui.Column(0, recent, recentRows, recentNote);
        lists = new Grid { ColumnSpacing = 48, RowSpacing = 32 };
        lists.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lists.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        lists.ColumnDefinitions.Add(new ColumnDefinition());
        lists.ColumnDefinitions.Add(new ColumnDefinition());
        lists.Children.Add(left);
        lists.Children.Add(right);

        projects = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        page = Ui.Column(32, header, workingCard, lists, Ui.Column(0, projectsTitle, projects));
        page.HorizontalAlignment = HorizontalAlignment.Center;
        // Up and Down go from row to row, Left and Right between the two columns.
        page.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        scroll.Content = page;
    }

    /// Two columns, or one on a narrow page: Today, Up next, Since yesterday, Projects.
    private void Arrange()
    {
        if (scroll.ActualWidth <= 0) return;
        var side = scroll.ActualWidth < TwoColumns ? 24 : 48;
        page.Padding = new Thickness(side, 40, side, 48);
        page.Width = Math.Min(scroll.ActualWidth, Widest + 2 * side);
        var wide = scroll.ActualWidth >= TwoColumns;
        Grid.SetColumnSpan(left, wide ? 1 : 2);
        Grid.SetColumnSpan(right, wide ? 1 : 2);
        Grid.SetColumn(right, wide ? 1 : 0);
        Grid.SetRow(right, wide ? 0 : 1);
        foreach (var row in workingRows.Values) row.Narrow(scroll.ActualWidth < 640);

        var columns = page.Width - 2 * side is var room && room >= 700 ? 3 : room >= 460 ? 2 : 1;
        var lines = (projects.Children.Count + columns - 1) / columns;
        while (projects.ColumnDefinitions.Count > columns) projects.ColumnDefinitions.RemoveAt(columns);
        while (projects.ColumnDefinitions.Count < columns) projects.ColumnDefinitions.Add(new ColumnDefinition());
        while (projects.RowDefinitions.Count > lines) projects.RowDefinitions.RemoveAt(lines);
        while (projects.RowDefinitions.Count < lines) projects.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var index = 0; index < projects.Children.Count; index++)
        {
            Grid.SetColumn((FrameworkElement)projects.Children[index], index % columns);
            Grid.SetRow((FrameworkElement)projects.Children[index], index / columns);
        }
    }

    // ---- Rows ----

    private TaskRows.Line TaskLine(string prefix, TaskItem task, string trailing, Brush ink) => rows.Of(prefix, task, trailing, ink, () => Model.OpenTaskPage(task));

    private TaskRows.Line ChangeLine(HomeRecent item)
    {
        var design = item.Task is null;
        // An agent by the name it gave, as everywhere on this page.
        var by = item.Actor is "" ? "" : $" by {(Model.ProviderOf(item.Actor).Id is "you" or "cli" ? Model.ActorTitle(item.Actor) : item.Actor)}";
        var done = item.Task?.Status == TaskStatus.Done;
        return new($"{(done ? "home-done" : "home-recent")}-{item.Key}", item.Key,
            design ? $"{item.Title} {item.Change}{(item.Change is "changed" or "added" ? by : "")}" : item.Title,
            HomeText.When(item.At), Ui.TextTertiary, $"{char.ToUpper(item.Change[0])}{item.Change[1..]}{by}, {Day.Timestamp(item.At)}", item.Task,
            item.Kind == HomeKind.Prototype ? LineIcon.Prototypes : LineIcon.Canvas, done, false, () => Model.Open(item));
    }

    // ---- Working now ----

    /// What an agent finished stands first: it waits for the user.
    private void FillWorking(IReadOnlyList<HomeWaiting> finished, IReadOnlyList<HomeWorking> held)
    {
        workingCard.Visibility = finished.Count + held.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var wanted = new List<WorkingRow>(finished.Count + held.Count);
        WorkingRow Row(TaskItem task, bool waits)
        {
            // The first Review is the page's one primary button.
            var primary = waits && wanted.Count == 0;
            var key = $"{task.Id}|{waits}|{primary}";
            if (!workingRows.TryGetValue(key, out var row)) workingRows[key] = row = new WorkingRow(this, waits, primary);
            wanted.Add(row);
            return row;
        }
        foreach (var item in finished) Row(item.Task, true).Fill(item);
        foreach (var item in held) Row(item.Task, false).Fill(item);
        for (var index = 0; index < wanted.Count; index++) wanted[index].BorderThickness = new Thickness(0, index > 0 ? 1 : 0, 0, 0);
        foreach (var (key, _) in workingRows.Where(entry => !wanted.Contains(entry.Value)).ToList()) workingRows.Remove(key);
        TaskRows.Sync(working.Children, wanted);
    }

    /// One agent's task: the dot (it breathes while the agent works), who and since when, the title,
    /// how far its checklist is, and Open task; or one it finished: the lane's ring, the steps to
    /// test, and Review.
    private sealed partial class WorkingRow : Grid
    {
        private readonly Ellipse dot = new() { Width = 7, Height = 7 };
        private readonly Border mark = new() { Width = 16, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock says = Ui.Small("", Ui.TextSecondary), title = Ui.Text("", 15, FontWeights.SemiBold), steps = Ui.Small("", Ui.TextSecondary);
        private readonly Border fill = new() { Background = Ui.Accent };
        private readonly Grid track = new() { Width = 120, Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.Selected, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button open;
        private double fraction;
        private bool? blocked;
        private bool narrow, hasSteps;
        private readonly HomeView view;
        private TaskItem task = new();

        public WorkingRow(HomeView view, bool waits, bool primary)
        {
            this.view = view;
            Padding = new Thickness(16, 14, 16, 14);
            mark.Child = dot;
            BorderBrush = Ui.Line;
            title.LineHeight = 22;
            track.Children.Add(fill);
            steps.VerticalAlignment = VerticalAlignment.Center;
            open = Ui.Button(waits ? "Review" : "Open task", () => view.Model.OpenTaskPage(task), kind: primary ? ButtonKind.Primary : ButtonKind.Second);
            open.VerticalAlignment = VerticalAlignment.Center;
            Cursors.Menu[open] = Parts.TaskMenu(view.shell, () => task);
            var row = Ui.Columns("auto,*,auto,auto,auto", mark, Ui.Column(2, says, title), steps, track, open);
            row.ColumnSpacing = 12;
            open.Margin = steps.Margin = new Thickness(4, 0, 0, 0);
            Children.Add(row);
            dot.Loaded += (_, _) =>
            {
                if (blocked == false) Motion.Live(dot);
            };
        }

        public void Fill(HomeWaiting item)
        {
            task = item.Task;
            if (view.Model.LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Id == task.LaneId) is { } lane) mark.Child = Parts.LaneIcon(view.Model, lane, 16);
            says.Text = HomeText.Waiting(item);
            title.Text = task.Title;
            steps.Text = HomeText.ToTest(task.HowToTest);
            var key = view.Model.Identifier(task);
            open.Id($"home-review-{key}", $"Review {key} {task.Title}");
            track.Visibility = Visibility.Collapsed;
            steps.Visibility = steps.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        public void Fill(HomeWorking item)
        {
            task = item.Task;
            var stuck = task.AgentSession == AgentSession.Blocked;
            if (stuck != blocked)
            {
                blocked = stuck;
                dot.Fill = stuck ? Ui.Today : Ui.Accent;
                says.Foreground = stuck ? Ui.Today : Ui.TextSecondary;
                if (stuck) Motion.StopLive(dot);
                else if (dot.IsLoaded) Motion.Live(dot);
            }
            says.Text = HomeText.Working(item);
            title.Text = task.Title;
            var (done, total) = HomeText.Steps(task.Notes);
            hasSteps = total > 0;
            steps.Text = $"{done} of {Day.Counted(total, "step")}";
            var now = total == 0 ? 0 : (double)done / total;
            if (Math.Abs(now - fraction) > 0.001 || total == 0)
            {
                Motion.Grow(fill, fraction, now);
                fraction = now;
            }
            var key = view.Model.Identifier(task);
            open.Id($"home-doing-{key}", $"Open {key} {task.Title}");
            Narrow(narrow);
        }

        public void Narrow(bool isNarrow)
        {
            narrow = isNarrow;
            if (blocked is null) return;
            track.Visibility = hasSteps && !narrow ? Visibility.Visible : Visibility.Collapsed;
            steps.Visibility = hasSteps ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ---- Projects ----

    private void FillProjects(Dictionary<string, HomeProject> numbers)
    {
        var wanted = new List<ProjectCard>(Model.Projects.Count);
        foreach (var project in Model.Projects)
        {
            if (!projectCards.TryGetValue(project.Id, out var card)) projectCards[project.Id] = card = new ProjectCard(shell);
            card.Fill(project, numbers.GetValueOrDefault(project.Id) ?? new HomeProject());
            wanted.Add(card);
        }
        foreach (var (key, _) in projectCards.Where(entry => !wanted.Contains(entry.Value)).ToList()) projectCards.Remove(key);
        TaskRows.Sync(projects.Children, wanted);
    }

    /// A project: its tile, name, and key, the one fact that matters most, and how much is done. Opens its Overview.
    private sealed partial class ProjectCard : ContentControl
    {
        private readonly MainWindow shell;
        private readonly Button button;
        private readonly Border tile = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock name = Ui.Text("", 14, FontWeights.SemiBold), key = Ui.Small("", Ui.TextTertiary);
        private readonly TextBlock fact = Ui.Small("", Ui.TextSecondary), done = Ui.Small("", Ui.TextSecondary);
        private readonly Border fill = new() { Background = Ui.TextSecondary };
        private string shown = "";
        private double fraction;
        private Project project = new();

        public ProjectCard(MainWindow shell)
        {
            this.shell = shell;
            IsTabStop = false;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            var track = new Grid { Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.Selected, Children = { fill } };
            var top = Ui.Columns("auto,*,auto", tile, name, key);
            top.ColumnSpacing = 9;
            key.VerticalAlignment = VerticalAlignment.Center;
            var middle = Ui.Columns("*,auto", fact, done);
            middle.ColumnSpacing = 9;
            button = new Button
            {
                Content = Ui.Column(10, top, middle, track),
                Padding = new Thickness(16, 14, 16, 14),
                Background = Ui.Raised,
                BorderBrush = Ui.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            foreach (var state in new[] { "PointerOver", "Pressed" })
            {
                button.Resources[$"ButtonBackground{state}"] = Ui.Raised;
                button.Resources[$"ButtonBorderBrush{state}"] = Ui.StrongLine;
            }
            button.Click += (_, _) =>
            {
                shell.Model.ProjectTab = ProjectTab.Overview;
                shell.Model.Pager.Show(project.Id, shell.Model);
            };
            button.PointerEntered += (_, _) => Motion.Raise(button, true);
            button.PointerExited += (_, _) => Motion.Raise(button, false);
            button.PointerCanceled += (_, _) => Motion.Raise(button, false);
            Content = button;
        }

        public void Fill(Project of, HomeProject numbers)
        {
            project = of;
            var (total, says) = (numbers.Open + numbers.Done, HomeText.Fact(numbers));
            var stamp = $"{of.Name}|{of.Key}|{of.Icon}|{of.Color}|{says}|{numbers.Done}|{total}";
            if (stamp == shown) return;
            shown = stamp;
            tile.Child = Parts.ProjectTile(of, 20);
            name.Text = of.Name;
            key.Text = of.Key;
            fact.Text = says;
            fact.Foreground = Ui.TextSecondary;
            done.Text = total == 0 ? "" : $"{numbers.Done} of {total} done";
            var now = total == 0 ? 0 : (double)numbers.Done / total;
            Motion.Grow(fill, fraction, now);
            fraction = now;
            button.Id($"home-project-{of.Key}", $"{of.Name}, {says}{(total == 0 ? "" : $", {done.Text}")}");
            Cursors.Menu[button] = Parts.ProjectMenu(shell, of);
        }
    }
}
