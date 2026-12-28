using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Tavlane.App;

/// <summary>
/// The Overview (OB-65): what the project is, what is next, and its brief at the left; progress,
/// modules, designs, and the repository at the right. The page and its three parts are kept. The
/// project's notes are two texts here: their first paragraph is the line under the name (written in
/// the project's settings) and the rest is the Brief, which becomes a field in its place.
/// </summary>
public sealed partial class ProjectView
{
    // The brief's card is a child of this page for good (OB-43): it is never put in another panel,
    // and no render takes it out. Only what is in the two other parts is built again.
    private readonly OverviewPanel overviewPage;
    private readonly StackPanel overviewHead = new() { Spacing = 28 }, overviewSide = new() { Spacing = 28 };
    private readonly MarkdownEditor description;
    private readonly Border descriptionCard, descriptionTitle = new();
    private readonly TextBlock descriptionHint = Ui.Text("Every AI you hand work to reads this first. Keep it short and true.", 13, null, null, wrap: true);
    private readonly ScrollViewer descriptionClip;
    private readonly Border descriptionFade = new() { Height = 64, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
    private readonly Button descriptionMore;
    private readonly FlowPanel briefHelp = new() { Spacing = 6 };
    /// The frame that makes the text a field while it is edited, and the line with Cancel and Save under it.
    private readonly Border briefField = new() { HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = TextWidth, CornerRadius = new CornerRadius(6) };
    private readonly Border briefActions = new() { HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private Button briefEdit = null!;
    /// The notes before the brief, the brief as last loaded or saved, and the notes as editing began.
    private string briefSummary = "", briefSaved = "", briefNotes = "";
    private string? briefBefore;
    private readonly List<(Button Button, string Heading)> briefHeadings = new();
    /// A long brief is cut here with a fade and Show all; it doesn't scroll in itself.
    private const double DescriptionFold = 400;
    /// More lines than the fold can show, so a brief of any length opens at once.
    private const int FoldedLines = 40;
    private const double TextWidth = 600;
    /// The projects whose brief is shown whole (Show all, or it was edited), until the app closes.
    private readonly HashSet<string> descriptionOpen = new();
    private readonly DispatcherTimer descriptionPause = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? descriptionProjectId;
    /// The brief was empty when it was last at rest: the headings to start from stay while it is written.
    private bool offersHeadings;

    private string? overviewLook, overviewProjectId, progressShown, modulesShown, designsShown, repositoryShown;
    private TextBlock overviewName = null!, overviewSummary = null!, nextNote = null!, progressSays = null!;
    private Heading nextTitle = null!, modulesTitle = null!, designsTitle = null!;
    private StackPanel nextList = null!;
    private Button nextNew = null!;
    private Grid progressLine = null!, modulesList = null!, designsList = null!, repositoryBox = null!;
    private FlowPanel progressLegend = null!;
    private TaskRows overviewRows = null!;

    /// The parts of the page: the name with Next, the brief, and the side column. Under 1,000 px the
    /// side column goes under Next, and the brief comes last.
    private sealed partial class OverviewPanel : Panel
    {
        private const double Side = 340, Between = 64, Gap = 28, Top = 36;

        private static (double Edge, bool Wide, double Left) At(double width)
        {
            var (edge, wide) = (width < 760 ? 24 : 48, width >= 1000);
            return (edge, wide, Math.Max(0, width - 2 * edge - (wide ? Side + Between : 0)));
        }

        protected override Size MeasureOverride(Size available)
        {
            var (_, wide, left) = At(available.Width);
            Children[0].Measure(new Size(left, double.PositiveInfinity));
            Children[1].Measure(new Size(left, double.PositiveInfinity));
            Children[2].Measure(new Size(wide ? Side : left, double.PositiveInfinity));
            var (head, brief, side) = (Children[0].DesiredSize.Height, Children[1].DesiredSize.Height, Children[2].DesiredSize.Height);
            return new Size(available.Width, 2 * Top + (wide ? Math.Max(head + Gap + brief, side) : head + side + brief + 2 * Gap));
        }

        protected override Size ArrangeOverride(Size final)
        {
            var (edge, wide, left) = At(final.Width);
            var (head, brief, side) = (Children[0].DesiredSize.Height, Children[1].DesiredSize.Height, Children[2].DesiredSize.Height);
            var under = Top + head + Gap;
            Children[0].Arrange(new Rect(edge, Top, left, head));
            Children[1].Arrange(new Rect(edge, wide ? under : under + side + Gap, left, brief));
            Children[2].Arrange(wide ? new Rect(edge + left + Between, Top, Side, side) : new Rect(edge, under, left, side));
            return final;
        }
    }

    private void OverviewHeader(Project project) => PageBar("Overview",
        Ui.Button("Project settings", () => Model.OpenProjectSettings(project), kind: ButtonKind.Quiet, icon: LineIcon.Settings).Id("overview-edit-project"),
        shell.HandOff.Button(() => Model.SelectedProject?.Key));

    private void RenderOverview(Project project, bool keepScroll)
    {
        var look = Look;
        if (overviewLook != look)
        {
            overviewLook = look;
            BuildOverview();
        }
        var enters = !keepScroll || overviewProjectId != project.Id;
        overviewProjectId = project.Id;

        overviewName.Text = project.Name;
        // The line under the name stays while the brief is written, so the text doesn't move under the caret.
        var (summary, _) = ProjectOverview.Split(description.IsFocused && descriptionProjectId == project.Id ? briefSummary : project.Notes);
        overviewSummary.Text = summary;
        overviewSummary.Visibility = summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        var next = ProjectOverview.Next(Model.Tasks);
        overviewRows.Fill("overview-task", nextList, next.Select(task => overviewRows.Of("overview-task", task, HomeText.Due(task.DueDate),
            task.DueDate is not { } due ? Ui.TextTertiary : Day.IsOverdue(due) ? Ui.Late : due == Day.Today ? Ui.Today : Ui.TextTertiary,
            () => Model.SelectedTaskId = task.Id)).ToList());
        overviewRows.Select(Model.SelectedTaskId);
        nextTitle.Count = next.Count;
        nextNote.Text = Model.Tasks.Count == 0 ? "No tasks yet." : "Nothing is waiting in To Do.";
        nextNote.Visibility = nextNew.Visibility = next.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        FillAccess(project);
        FillProgress(enters);
        FillModules();
        FillDesigns(project);
        FillRepository(project);
        FillBrief(project);
        if (!keepScroll || !ReferenceEquals(content.Content, scroll) || !ReferenceEquals(scroll.Content, overviewPage)) Show(overviewPage, keepScroll);
    }

    /// What is around the brief's editor, made again only for another theme or accent.
    private void BuildOverview()
    {
        progressShown = modulesShown = designsShown = repositoryShown = null;
        accessShown = "";
        overviewRows = new TaskRows(shell, () => new UIElement[] { descriptionCard });

        overviewName = Ui.Title("").Id("project-title");
        overviewName.TextWrapping = TextWrapping.Wrap;
        AutomationProperties.SetHeadingLevel(overviewName, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        overviewSummary = Ui.Text("", 14, null, Ui.TextSecondary, wrap: true).Id("overview-summary");
        overviewSummary.LineHeight = 22;
        overviewSummary.MaxWidth = 560;
        overviewSummary.HorizontalAlignment = HorizontalAlignment.Left;
        nextTitle = new Heading("overview-due-soon", "Next",
            Ui.Button("All tasks", () => Model.ShowWorkItems(), kind: ButtonKind.Quiet).Id("overview-open-board"));
        nextList = Ui.Column(0);
        nextList.XYFocusKeyboardNavigation = Microsoft.UI.Xaml.Input.XYFocusKeyboardNavigationMode.Enabled;
        nextNote = Ui.Text("", 13, null, Ui.TextTertiary);
        nextNew = AddQuiet("New task", "overview-new-task", () => Model.BeginNewTask());
        overviewHead.Children.Clear();
        overviewHead.Children.Add(Ui.Column(8, overviewName, overviewSummary));
        overviewHead.Children.Add(accessBox);
        overviewHead.Children.Add(Ui.Column(0, nextTitle, nextList, nextNote, nextNew));

        progressSays = Ui.Text("", 13, null, Ui.TextSecondary).Id("overview-stats");
        progressLine = new Grid { Height = 8, ColumnSpacing = 3 };
        progressLegend = new FlowPanel { Spacing = 4, Margin = new Thickness(-6, 0, 0, 0) };
        var progressTitle = Ui.BodyStrong("Progress");
        AutomationProperties.SetHeadingLevel(progressTitle, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        modulesTitle = new Heading("overview-modules", "Modules");
        designsTitle = new Heading("overview-designs", "Design",
            Ui.Button("All", () => Model.ProjectTab = ProjectTab.Canvas, kind: ButtonKind.Quiet).Id("overview-designs-all", "All designs"));
        (modulesList, designsList, repositoryBox) = (new Grid(), new Grid(), new Grid());
        overviewSide.Children.Clear();
        overviewSide.Children.Add(Ui.Column(12, Ui.Columns("*,auto", progressTitle, progressSays), progressLine, progressLegend));
        overviewSide.Children.Add(Ui.Column(0, modulesTitle, modulesList));
        overviewSide.Children.Add(Ui.Column(0, designsTitle, designsList));
        overviewSide.Children.Add(Ui.Column(0, new Heading("overview-repository", "Repository"), repositoryBox));

        briefEdit = Ui.Button("Edit", description.Edit, kind: ButtonKind.Quiet, icon: LineIcon.Edit).Id("overview-description-edit", "Edit the brief");
        descriptionTitle.Child = new Heading("overview-brief", "Brief", briefEdit);
        descriptionHint.Foreground = Ui.TextTertiary;
        var cancel = Ui.Button("Cancel", () => EndBrief(saves: false), kind: ButtonKind.Quiet).Id("overview-description-cancel");
        var save = Ui.Button("Save", () => EndBrief(saves: true), kind: ButtonKind.Primary).Id("overview-description-save");
        // The caret stays in the text until the click has done its work.
        cancel.AllowFocusOnInteraction = save.AllowFocusOnInteraction = false;
        var markdown = Ui.Small("Markdown works here.", Ui.TextSecondary);
        markdown.VerticalAlignment = VerticalAlignment.Center;
        var actions = Ui.Columns("*,auto,auto", markdown, cancel, save);
        actions.ColumnSpacing = 8;
        briefActions.Child = actions;
        ShowBriefField();
        description.RefreshTheme();
    }

    /// A quiet button where a list has nothing yet: its text lines up with the page's.
    private static Button AddQuiet(string text, string id, Action click)
    {
        var button = Ui.Button(text, click, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id(id);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(-8, 0, 0, 0);
        return button;
    }

    // ---- The side column ----

    private void FillProgress(bool enters)
    {
        var parts = ProjectOverview.Parts(Model.Lanes, Model.Tasks);
        var stamp = string.Join('|', parts.Select(part => $"{part.Lane.Id},{part.Lane.Name},{part.Lane.Status},{part.Count}"));
        if (stamp == progressShown && !enters) return;
        progressShown = stamp;
        var done = parts.Where(part => part.Lane.Status == TaskStatus.Done).Sum(part => part.Count);
        progressSays.Text = Model.Tasks.Count == 0 ? "No tasks yet" : $"{done} of {Model.Tasks.Count} done";
        progressLine.Children.Clear();
        progressLine.ColumnDefinitions.Clear();
        progressLegend.Children.Clear();
        if (parts.Count == 0) progressLine.Children.Add(new Border { Background = Ui.Selected, CornerRadius = new CornerRadius(4) });
        var working = Model.Lanes.Where(lane => lane.Status == TaskStatus.Doing).MinBy(lane => lane.SortOrder)?.Id;
        foreach (var (lane, count) in parts)
        {
            var ink = lane.Status switch
            {
                TaskStatus.Done => Ui.Done,
                TaskStatus.Doing => lane.Id == working ? Ui.InProgress : Ui.Review,
                TaskStatus.Todo => Ui.TextTertiary,
                _ => Ui.StrongLine,
            };
            void Open() => Model.ShowWorkItems(lane: lane);
            var part = new Border { Background = ink, CornerRadius = new CornerRadius(4) }.Hand().Tip($"{lane.Name}, {count}");
            part.Tapped += (_, _) => Open();
            Grid.SetColumn(part, progressLine.ColumnDefinitions.Count);
            progressLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star), MinWidth = 4 });
            progressLine.Children.Add(part);
            if (enters) Motion.Grow(part, 0, 1);
            // The line's parts are 8 px high: the legend does the same for the keyboard and a less steady hand.
            var name = Ui.Subtle(Ui.Row(5, CanvasDot(ink), Ui.Small($"{lane.Name} {count}", Ui.TextSecondary)), Open);
            name.Padding = new Thickness(6, 3, 6, 3);
            progressLegend.Children.Add(name.Id($"overview-part-{lane.Name}", $"{lane.Name}, {Day.Counted(count, "task")}"));
        }
    }

    private void FillModules()
    {
        var plans = ModulePlan.Of(Model.Modules, Model.Tasks, Model.Lanes).Where(plan => plan.Module is not null).ToList();
        int Late(ModulePlan plan) => plan.Open.Count(task => task.DueDate is { } due && Day.IsOverdue(due));
        var stamp = string.Join('|', plans.Select(plan => $"{plan.Module!.Id},{plan.Name},{plan.Done},{plan.Total},{Late(plan)}"));
        modulesTitle.Count = plans.Count;
        if (stamp == modulesShown) return;
        modulesShown = stamp;
        Rebuild(modulesList, () =>
        {
            var rows = Ui.Column(0);
            foreach (var plan in plans)
            {
                var late = Late(plan);
                var count = Ui.Small($"{plan.Done}/{plan.Total}", Ui.TextTertiary);
                count.Width = 34;
                count.TextAlignment = TextAlignment.Right;
                var says = Ui.Columns("auto,*,auto,auto,auto", Ui.Icon(LineIcon.Modules, 16, Ui.TextSecondary), Ui.Text(plan.Name, 13),
                    late > 0 ? Ui.Small($"{late} late", Ui.TextTertiary) : null, Parts.ProgressBar(plan.Fraction, Ui.TextSecondary, 4).Width(90), count);
                says.ColumnSpacing = 12;
                rows.Children.Add(SideRow(says, 40, $"progress-{plan.Name}", $"{plan.Name}, {plan.Says} done{(late > 0 ? $", {late} late" : "")}",
                    () => Model.ShowWorkItems(module: plan.Module)));
            }
            if (plans.Count == 0) rows.Children.Add(AddQuiet("New module", "overview-new-module", () =>
            {
                Model.ProjectTab = ProjectTab.Modules;
                OpenModuleForm(null);
            }));
            modulesList.Children.Add(rows);
        });
    }

    /// The two pages or prototypes changed last.
    private void FillDesigns(Project project)
    {
        var all = Model.Prototypes.Select(prototype => (Id: Model.Identifier(prototype), prototype.Name, State: prototype.StateTitle, prototype.UpdatedAt,
                Icon: LineIcon.Prototypes, Open: (Action)(() => Model.ShowPrototype(prototype))))
            .Concat(Model.Canvases.List(project).Select(page => (page.Id, page.Name, State: "Diagram", page.UpdatedAt,
                Icon: LineIcon.Canvas, Open: (Action)(() => Model.Canvases.Show(page))))).ToList();
        var designs = all.OrderByDescending(design => design.UpdatedAt).Take(2).ToList();
        designsTitle.Count = all.Count;
        var stamp = string.Join('|', designs.Select(design => $"{design.Id},{design.Name},{design.State}"));
        if (stamp == designsShown) return;
        designsShown = stamp;
        Rebuild(designsList, () =>
        {
            var rows = Ui.Column(0);
            foreach (var design in designs)
            {
                var says = Ui.Columns("auto,*,auto", Ui.Icon(design.Icon, 16, Ui.TextSecondary), Ui.Text(design.Name, 13), Ui.Small(design.State, Ui.TextTertiary));
                says.ColumnSpacing = 9;
                rows.Children.Add(SideRow(says, 36, $"overview-design-{design.Id}", $"{design.Id} {design.Name}, {design.State}", design.Open));
            }
            if (designs.Count == 0) rows.Children.Add(AddQuiet("Add a design", "overview-new-design", () => Model.ProjectTab = ProjectTab.Canvas));
            designsList.Children.Add(rows);
        });
    }

    private void FillRepository(Project project)
    {
        var path = Model.RepositoryOf(project.Id);
        if ($"{project.Id}|{path}" == repositoryShown) return;
        repositoryShown = $"{project.Id}|{path}";
        Rebuild(repositoryBox, () =>
        {
            if (path is null)
            {
                repositoryBox.Children.Add(AddQuiet("Link a folder", "overview-link-repository", () => _ = LinkRepository(project.Id)));
                return;
            }
            // The folder's own name is at the end: a path too long for the column loses its start.
            var name = ProjectOverview.ShortPath(path);
            var shown = Ui.Text(name.Length > 36 && name.LastIndexOf('/') is > 0 and var last ? $"…{name[Math.Min(last, name.Length - 35)..]}" : name, 13);
            shown.FontFamily = Ui.Mono;
            shown.TextTrimming = TextTrimming.CharacterEllipsis;
            var says = Ui.Columns("auto,*,auto", Ui.Icon(LineIcon.Folder, 16, Ui.TextSecondary), shown, Ui.Icon(LineIcon.More, 16, Ui.TextTertiary));
            says.ColumnSpacing = 9;
            var row = SideRow(says, 36, "overview-repository-more", $"Folder {path}", () => { }).Tip(path);
            row.Flyout = Ui.LazyMenu(() => Ui.Menu(
                Ui.Item("Open folder", () => InRepository(path, Explorer.Open), LineIcon.Folder, id: "repository-open"),
                Ui.Item("Open terminal", () => InRepository(path, OpenTerminal), LineIcon.Terminal, id: "repository-terminal"),
                Ui.Item("Copy path", () => shell.Copy(Path.GetFullPath(path), "Path copied"), LineIcon.Copy, id: "repository-copy"),
                Ui.Item("Choose another folder", () => _ = LinkRepository(project.Id), LineIcon.Edit, id: "repository-choose"),
                Ui.Separator(),
                Ui.Item("Unlink", () => Model.SetRepository(project.Id, null), LineIcon.Close, id: "repository-unlink")));
            repositoryBox.Children.Add(row);
        });
    }

    private static Button SideRow(FrameworkElement says, double height, string id, string name, Action open)
    {
        var row = OverviewLink(says, id, name, open);
        row.Height = height;
        row.Padding = new Thickness(8, 0, 8, 0);
        row.Margin = new Thickness(-8, 0, -8, 0);
        return row;
    }

    /// The folder may have been moved or be on a drive that isn't there: said when it is asked for, not looked up while drawing.
    private void InRepository(string path, Action<string> open)
    {
        try
        {
            var folder = Path.GetFullPath(path);
            if (Directory.Exists(folder)) open(folder);
            else shell.ShowError($"The folder {folder} isn't there any more. Unlink it, then link the one the project is in now.");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            shell.ShowError(error.Message);
        }
    }

    private static void OpenTerminal(string folder)
    {
        static void Start(string program, string folder, params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo(program) { WorkingDirectory = folder, UseShellExecute = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            System.Diagnostics.Process.Start(start);
        }
        // Windows Terminal where it is installed, else PowerShell in its own window.
        try { Start("wt.exe", folder, "-d", "."); }
        catch (System.ComponentModel.Win32Exception) { Start("powershell.exe", folder); }
    }

    private async Task LinkRepository(string projectId)
    {
        try
        {
            if (await PickFolder(shell) is { } folder) Model.SetRepository(projectId, folder);
        }
        catch (Exception error)
        {
            shell.ShowError(error.Message);
        }
    }

    /// A folder the person picks; a test run gives it in APP_PICK_FILE.
    internal static async Task<string?> PickFolder(MainWindow shell)
    {
        if (shell.Launch.IsTest) return Environment.GetEnvironmentVariable("APP_PICK_FILE") is { Length: > 0 } given ? given : null;
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, shell.Handle);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    // ---- The brief ----

    private Border BuildDescription()
    {
        // The field has the text's width whatever is in it: left to size itself it was only as wide
        // as its text while that was being edited.
        briefField.Child = description.Element;
        descriptionClip.Content = briefField;
        descriptionClip.SizeChanged += (_, e) => briefField.Width = briefActions.Width = Math.Min(TextWidth, e.NewSize.Width);
        description.AddPart(briefActions);
        // Escape leaves the field and keeps what was typed; Cancel is what drops it.
        briefField.KeyDown += LeaveBrief;
        briefActions.KeyDown += LeaveBrief;
        descriptionMore.HorizontalAlignment = HorizontalAlignment.Left;
        descriptionHint.Margin = new Thickness(0, 0, 0, 4);
        foreach (var (id, heading) in new[] { ("what", "What it is"), ("how", "How it is built"), ("rules", "Rules to follow") })
        {
            var button = Ui.Button(heading, () => description.Append($"## {heading}\n\n")).Id($"overview-brief-{id}");
            button.AllowFocusOnInteraction = false;
            briefHeadings.Add((button, heading));
            briefHelp.Children.Add(button);
        }
        briefHelp.Children.Add(Ui.Button("Ask your AI to write it", () =>
        {
            if (Model.SelectedProject is not { } project) return;
            CopyText(ProjectOverview.BriefRequest(project.Name, project.Key, Model.RepositoryOf(project.Id)), "Request copied", "Paste it into your AI. The brief shows here when it is saved.");
        }, kind: ButtonKind.Quiet, icon: LineIcon.Copy).Id("overview-brief-ask"));
        var text = new Grid();
        text.Children.Add(descriptionClip);
        text.Children.Add(descriptionFade);
        description.Element.SizeChanged += (_, _) => RefreshDescriptionFold();
        // The field is as tall as the text was: a folded one scrolls in it.
        description.Element.GotFocus += (_, _) =>
        {
            if (!description.IsFocused) return;
            RefreshDescriptionFold();
            briefBefore ??= WrittenNotes();
            ShowBriefField();
            RefreshBriefHelp();
            // Save is in view too, unless a long text is shown whole.
            root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (description.IsFocused && briefField.ActualHeight < scroll.ViewportHeight - 60) briefActions.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            });
        };
        // Saved like a task's notes: after a pause in typing and on leaving the field.
        description.Changed += () =>
        {
            RefreshBriefHelp();
            descriptionPause.Stop();
            descriptionPause.Start();
        };
        description.FocusLost += () =>
        {
            SaveDescription();
            briefBefore = null;
            ShowBriefField();
            RefreshDescriptionFold();
            // A first paragraph written here is the line under the name from now on.
            shell.Invalidate();
        };
        descriptionPause.Tick += (_, _) => SaveDescription();
        accessCloses.Tick += (_, _) => CloseAccess();
        return new Border { Child = Ui.Column(0, descriptionTitle, descriptionHint, text, briefActions, descriptionMore, briefHelp) }.Id("overview-description", "Brief");
    }

    /// The brief in its place: text on the page, or a field around the same text while it is edited.
    private void ShowBriefField()
    {
        var editing = description.IsFocused;
        briefField.BorderBrush = Ui.StrongLine;
        briefField.Background = editing ? Ui.Raised : Ui.Transparent;
        briefField.BorderThickness = new Thickness(editing ? 1 : 0);
        briefField.Padding = editing ? new Thickness(13, 7, 13, 7) : default;
        briefField.MinHeight = editing ? 148 : 0;
        briefActions.Margin = new Thickness(0, 10, 0, 0);
        briefActions.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        briefEdit.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
    }

    private void LeaveBrief(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape || !description.IsFocused) return;
        e.Handled = true;
        description.EndEditing();
        briefEdit.Focus(FocusState.Programmatic);
    }

    /// Save and Cancel. What was typed may be saved already, after a pause: Cancel puts back what was there.
    private void EndBrief(bool saves)
    {
        if (briefBefore is not { } before || Model.Projects.FirstOrDefault(project => project.Id == descriptionProjectId) is not { } project) return;
        if (!saves) description.Text = before[Math.Min(briefSummary.Length, before.Length)..];
        var changed = WrittenNotes() != before;
        description.EndEditing();
        briefEdit.Focus(FocusState.Programmatic);
        if (saves && changed) Model.Happened("brief-saved", "Brief saved", () =>
        {
            if (Model.ProjectWithId(project.Id) is { } now) Model.UpdateProject(now with { Notes = before });
        });
    }

    /// The project's notes with the brief as it is in the field; the very notes while nothing was typed.
    private string WrittenNotes() => description.Text == briefSaved ? briefNotes : ProjectOverview.Join(briefSummary, description.Text);

    private void FillBrief(Project project)
    {
        if (descriptionProjectId != project.Id)
        {
            // Another project's page: what was typed for the last one is saved once this render is over.
            var before = briefNotes;
            if (EditedDescription() is { } pending) root.DispatcherQueue.TryEnqueue(() => SaveBrief(pending, before));
            descriptionPause.Stop();
            descriptionProjectId = project.Id;
            offersHeadings = false;
            briefBefore = null;
            RefreshDescriptionFold();
            LoadBrief(project.Notes);
            // The field that was open belonged to the other project.
            if (description.IsFocused)
            {
                description.EndEditing();
                root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, shell.FocusPage);
            }
        }
        // What is being typed stays, whatever an agent changes meanwhile.
        else if (!description.IsFocused) LoadBrief(project.Notes);
        RefreshDescriptionFold();
        RefreshBriefHelp();
    }

    private void LoadBrief(string notes)
    {
        var (_, start) = ProjectOverview.Split(notes);
        (briefNotes, briefSummary, briefSaved) = (notes, notes[..start], notes[start..]);
        description.Text = briefSaved;
    }

    /// The hint and the headings show while the brief is empty, and until it is left when it began empty.
    private void RefreshBriefHelp()
    {
        var text = description.Text;
        if (!ProjectOverview.HasBrief(ProjectOverview.Join(briefSummary, text))) offersHeadings = true;
        else if (!description.IsFocused) offersHeadings = false;
        descriptionHint.Visibility = offersHeadings ? Visibility.Visible : Visibility.Collapsed;
        briefHelp.Visibility = offersHeadings ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (button, heading) in briefHeadings)
            button.Visibility = text.Contains($"# {heading}", StringComparison.OrdinalIgnoreCase) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// Cuts a long brief at the fold, or shows it whole, and names the button for what it does.
    private void RefreshDescriptionFold()
    {
        var open = descriptionProjectId is { } id && descriptionOpen.Contains(id);
        description.PreviewLines = open ? 0 : FoldedLines;
        description.MaxEditorHeight = open ? double.PositiveInfinity : DescriptionFold;
        // A text a line or so over the fold is shown whole: no button to reveal one line.
        var tall = !description.IsFocused && (description.PreviewIsCut || briefField.ActualHeight > DescriptionFold + 24);
        var cut = tall && !open;
        descriptionClip.MaxHeight = cut ? DescriptionFold : double.PositiveInfinity;
        descriptionFade.Visibility = cut ? Visibility.Visible : Visibility.Collapsed;
        descriptionMore.Visibility = tall ? Visibility.Visible : Visibility.Collapsed;
        if (descriptionMore.Content is TextBlock label) label.Text = open ? "Show less" : "Show all";
        AutomationProperties.SetName(descriptionMore, open ? "Show less of the brief" : "Show all of the brief");
        if (!cut) return;
        // The fade ends in the page's own colour, which is opaque, so it is no mask over the text.
        var surface = Theme.Page.Color;
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fade.GradientStops.Add(new GradientStop { Color = surface with { A = 0 }, Offset = 0 });
        fade.GradientStops.Add(new GradientStop { Color = surface, Offset = 1 });
        descriptionFade.Background = fade;
    }

    private void ToggleDescription()
    {
        if (descriptionProjectId is not { } id) return;
        var folds = descriptionOpen.Remove(id);
        if (!folds) descriptionOpen.Add(id);
        // Show less: the text from its top again.
        else descriptionClip.ChangeView(null, 0, null, true);
        RefreshDescriptionFold();
        if (!folds) return;
        // And the page where the brief begins. The page is laid out at its shorter height first and
        // then sent there: a page that gets shorter is left at its new end (OB-43).
        scroll.UpdateLayout();
        var top = descriptionCard.TransformToVisual(overviewPage).TransformPoint(default).Y - 16;
        scroll.ChangeView(null, Math.Clamp(top, 0, Math.Max(scroll.VerticalOffset, 0)), null, true);
    }

    private Project? EditedDescription() =>
        Model.Projects.FirstOrDefault(project => project.Id == descriptionProjectId) is { } project && description.Text != briefSaved
            ? project with { Notes = WrittenNotes() }
            : null;

    internal void SaveDescription()
    {
        descriptionPause.Stop();
        if (EditedDescription() is not { } edited || !SaveBrief(edited, briefNotes)) return;
        (briefNotes, briefSaved) = (edited.Notes, description.Text);
    }

    /// Saves the brief as it was typed. `before` is what the field was filled with: notes that differ from it
    /// were written by an agent meanwhile, and a project's notes have no History, so the message can bring them back.
    private bool SaveBrief(Project edited, string? before)
    {
        var theirs = Model.ProjectWithId(edited.Id)?.Notes;
        if (!Model.UpdateProject(edited)) return false;
        if (theirs is null || theirs == before || theirs == edited.Notes) return true;
        Model.Toasts.Show(new Toast
        {
            Id = "brief-changed",
            Look = ToastLook.Agent,
            Title = "The brief changed while you typed. Yours is saved.",
            Details = theirs,
            Buttons = [new ToastButton("Use the other", "brief-changed-theirs", () =>
            {
                if (Model.ProjectWithId(edited.Id) is { } now) Model.UpdateProject(now with { Notes = theirs });
            })],
            Stays = TimeSpan.Zero,
        });
        return true;
    }
}
