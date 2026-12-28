using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// New project (OB-69): one column of 460 px over the page it was opened from, or the whole window
/// while there is no project yet. What is written is in the model's draft (`NewProjectDraft.cs`),
/// so leaving the page keeps it; the page is built again only for another theme or accent.
/// Create is never disabled: it goes to the first field that needs something and says why under it.
/// </summary>
public sealed class NewProjectPage
{
    private readonly MainWindow shell;
    private readonly ScrollViewer scroll = new() { HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer keyPause, folderPause;
    private string builtFor = "";
    private bool shown, creating;

    private TextBox name = null!, key = null!, folder = null!, notes = null!;
    private Button icon = null!, theme = null!, create = null!, cancel = null!, readme = null!, browse = null!;
    private StackPanel nameProblem = null!, folderSays = null!, brand = null!;
    private Button empty = null!, import = null!, choose = null!;
    private Border fileRow = null!;
    private TextBlock fileName = null!;
    private StackPanel fileSays = null!;
    /// The key as the page wrote it: a text that differs was typed.
    private string writtenKey = "";
    private string askedFolder = "";
    private FolderLook? look;

    public FrameworkElement Element => scroll;
    private AppModel Model => shell.Model;

    public NewProjectPage(MainWindow shell)
    {
        this.shell = shell;
        scroll.Id("new-project");
        keyPause = Pause(() => Say(nameProblem, Model.DraftKeyProblem()));
        folderPause = Pause(() => _ = LookAtFolder());
        scroll.KeyDown += (_, e) =>
        {
            var alt = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (e.Handled || Model.Projects.Count == 0 || (e.Key != VirtualKey.Escape && !(e.Key == VirtualKey.Left && alt))) return;
            e.Handled = true;
            Model.CancelNewProject();
        };
    }

    /// 200 ms after the last key.
    private Microsoft.UI.Dispatching.DispatcherQueueTimer Pause(Action then)
    {
        var timer = shell.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(200);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => then();
        return timer;
    }

    public void Render()
    {
        if (!Model.ShowsNewProject)
        {
            shown = false;
            return;
        }
        var now = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        var enters = !shown;
        shown = true;
        if (now != builtFor)
        {
            builtFor = now;
            Build();
            Load();
        }
        else if (enters) Load();
        brand.Visibility = Model.Projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        cancel.Visibility = Model.Projects.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!enters) return;
        scroll.ChangeView(null, 0, null, true);
        if (name.IsLoaded) name.Focus(FocusState.Programmatic);
    }

    // ---- The page ----

    private void Build()
    {
        var title = Ui.Title("Start a project").Id("new-project-title");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var says = Ui.Text("Point it at a folder and any AI you use there can read and update the same tasks.", 14, null, Ui.TextSecondary, wrap: true);
        says.LineHeight = 22;

        icon = new Button
        {
            Width = 38, Height = 38, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(0), Background = Ui.Transparent, VerticalAlignment = VerticalAlignment.Bottom,
        }.Id("new-project-icon", "Project icon").Tip("Choose an icon");
        icon.Click += (_, _) => Model.IconEditorProjectId = AppModel.DraftId;
        shell.Sidebar.RegisterDraftIcon(icon);

        name = Field("new-project-name", "Name");
        name.PlaceholderText = "Field Notes";
        name.TextChanged += (_, _) =>
        {
            if (name.Text == Model.ProjectDraft?.Name) return;
            Model.EditDraft(project => project with { Name = name.Text });
            Say(nameProblem, null);
        };
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        key = Field("new-project-key", "Key");
        key.MaxLength = 5;
        key.CharacterCasing = CharacterCasing.Upper;
        key.TextChanged += (_, _) =>
        {
            if (key.Text == writtenKey) return;
            writtenKey = key.Text;
            // Emptied, it follows the name again.
            Model.DraftKeyEdited = key.Text.Length > 0;
            Model.EditDraft(project => project with { Key = key.Text });
            Say(nameProblem, null);
            keyPause.Stop();
            keyPause.Start();
        };
        key.LostFocus += (_, _) => Update();
        theme = Ui.Button("Theme", () => Model.ThemeEditorProjectId = AppModel.DraftId, kind: ButtonKind.Second).Id("new-project-theme", "Theme");
        theme.Height = 38;
        theme.CornerRadius = new CornerRadius(7);
        theme.VerticalAlignment = VerticalAlignment.Bottom;
        var first = Ui.Columns("auto,*,92,auto", icon, Labelled("Name", name), Labelled("Key", key), theme);
        first.ColumnSpacing = 10;
        nameProblem = Ui.Column(0);

        folder = Field("new-project-folder", "Folder");
        folder.FontFamily = Ui.Mono;
        folder.PlaceholderText = "Optional";
        folder.Padding = new Thickness(11, 9, 84, 8);
        folder.TextChanged += (_, _) =>
        {
            if (folder.Text == Model.DraftFolder) return;
            Model.DraftFolder = folder.Text;
            Say(folderSays, null);
            folderPause.Stop();
            folderPause.Start();
        };
        browse = Ui.Button("Browse", OpenFolders, kind: ButtonKind.Quiet).Id("new-project-browse", "Browse for a folder");
        browse.HorizontalAlignment = HorizontalAlignment.Right;
        browse.VerticalAlignment = VerticalAlignment.Center;
        browse.Margin = new Thickness(0, 0, 5, 0);
        folderSays = Ui.Column(4);
        AutomationProperties.SetLiveSetting(folderSays, AutomationLiveSetting.Polite);

        notes = Field("new-project-notes", "What is it for?");
        notes.Height = 84;
        notes.AcceptsReturn = true;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.VerticalContentAlignment = VerticalAlignment.Top;
        notes.PlaceholderText = "One or two sentences. Every AI reads this first.";
        notes.TextChanged += (_, _) =>
        {
            // A text box keeps its lines apart with \r.
            var text = notes.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (text != Model.ProjectDraft?.Notes) Model.EditDraft(project => project with { Notes = text });
        };
        readme = Ui.Button("Use the first lines of README.md", () => _ = UseReadme(), kind: ButtonKind.Quiet).Id("new-project-readme");
        readme.HorizontalAlignment = HorizontalAlignment.Left;
        readme.Margin = new Thickness(-8, 0, 0, 0);
        readme.Visibility = Visibility.Collapsed;

        empty = StartCard("Empty board", "Five columns, no tasks", false).Id("new-project-empty");
        import = StartCard("Import a file", "Tavlane or CSV", true).Id("new-project-import");
        var start = Ui.Columns("*,*", empty, import);
        start.ColumnSpacing = 8;
        fileName = Ui.Text("", 13).Id("new-project-file");
        fileName.TextTrimming = TextTrimming.CharacterEllipsis;
        choose = Ui.Button("Choose", () => _ = ChooseFile(), kind: ButtonKind.Quiet).Id("new-project-choose", "Choose the file");
        fileRow = new Border
        {
            Child = Ui.Columns("*,auto", fileName.Align(vertical: VerticalAlignment.Center), choose.Align(vertical: VerticalAlignment.Center)),
            Height = 38, CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 0, 4, 0),
            Background = Ui.Raised, BorderBrush = Ui.StrongLine, BorderThickness = new Thickness(1),
        };
        fileSays = Ui.Column(4);
        AutomationProperties.SetLiveSetting(fileSays, AutomationLiveSetting.Polite);

        cancel = Ui.Button("Cancel", Model.CancelNewProject, kind: ButtonKind.Quiet).Id("new-project-cancel");
        cancel.Height = 32;
        create = Ui.Button("Create project", () => _ = Create(), kind: ButtonKind.Primary).Id("new-project-create", "Create project");
        create.Height = 32;
        var footer = Ui.Columns("*,auto,auto", Ui.Small("You can change all of this later.", Ui.TextSecondary).Align(vertical: VerticalAlignment.Center), cancel, create);
        footer.ColumnSpacing = 8;

        // The first start: whose window this is. The logo stands nowhere else in it.
        var named = Ui.Text("tavlane", 20, FontWeights.SemiBold);
        named.CharacterSpacing = -20;
        named.VerticalAlignment = VerticalAlignment.Center;
        brand = Ui.Row(10, AppIcon.Mark(24), named).Id("new-project-brand", "Tavlane");

        var column = Ui.Column(22,
            brand,
            Ui.Column(6, title, says),
            Ui.Column(6, first, nameProblem),
            Ui.Column(6, Labelled("Folder", new Grid { Children = { folder, browse } }), folderSays),
            Ui.Column(6, Labelled("What is it for?", notes), readme),
            Ui.Column(8, Ui.Text("Start with", 13, FontWeights.Medium), start, fileRow, fileSays),
            footer);
        column.MaxWidth = 460;
        column.Margin = new Thickness(24, 72, 24, 48);
        // As wide as there is room, up to 460 px, in the middle.
        var middle = new Grid();
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star), MaxWidth = 508 });
        middle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(column, 1);
        middle.Children.Add(column);
        scroll.Content = middle;
    }

    private TextBox Field(string id, string label)
    {
        var box = new TextBox
        {
            Height = 38, CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 9, 11, 8),
        }.Id(id, label);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || box.AcceptsReturn) return;
            e.Handled = true;
            _ = Create();
        };
        return box;
    }

    internal static StackPanel Labelled(string label, FrameworkElement field) => Ui.Column(6, Ui.Text(label, 13, FontWeights.Medium), field);

    private Button StartCard(string title, string says, bool imports)
    {
        var card = new Button
        {
            Content = Ui.Column(2, Ui.BodyStrong(title), Ui.Small(says, Ui.TextSecondary)),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(8),
        };
        card.Click += (_, _) =>
        {
            Model.DraftImports = imports;
            ShowStart();
        };
        return card;
    }

    /// Which of the two is chosen, and the file's row under them.
    private void ShowStart()
    {
        foreach (var (card, chosen) in new[] { (empty, !Model.DraftImports), (import, Model.DraftImports) })
        {
            card.BorderBrush = chosen ? Ui.TextPrimary : Ui.Line;
            card.BorderThickness = new Thickness(chosen ? 2 : 1);
            card.Padding = chosen ? new Thickness(13, 9, 13, 9) : new Thickness(14, 10, 14, 10);
            // The control's own states would put their edge over it.
            foreach (var state in new[] { "PointerOver", "Pressed" }) card.Resources["ButtonBorderBrush" + state] = card.BorderBrush;
            AutomationProperties.SetName(card, (card == empty ? "Empty board, five columns, no tasks" : "Import a file, a Tavlane export or CSV") + (chosen ? ", chosen" : ""));
        }
        fileRow.Visibility = Model.DraftImports ? Visibility.Visible : Visibility.Collapsed;
        fileName.Text = Model.DraftFile?.Says ?? "No file chosen";
        fileName.Foreground = Model.DraftFile is null ? Ui.TextSecondary : Ui.TextPrimary;
        choose.Content = Model.DraftFile is null ? "Choose" : "Change";
        Say(fileSays, null, Model.DraftImports && Model.DraftFile?.Has.Projects > 0 ? "Its projects keep their own names and keys." : "");
    }

    private async Task ChooseFile()
    {
        try
        {
            if (await DataTransfer.PickImport(shell, ".csv", ".json") is not { } path) return;
            var problem = await Model.ChooseDraftFile(path);
            ShowStart();
            if (problem is not null) Say(fileSays, problem);
            else if (Model.DraftFile is { Has.Projects: 0 } && name.Text.Trim().Length == 0) TakeName(Path.GetFileNameWithoutExtension(path));
        }
        catch (Exception error) { shell.ShowError(error.Message); }
    }

    private void TakeName(string from)
    {
        name.Text = ProjectStart.NameOf(from);
        name.Select(name.Text.Length, 0);
    }

    // ---- What it shows ----

    /// Writes the draft into the fields, as the page opens.
    private void Load()
    {
        if (Model.ProjectDraft is not { } draft) return;
        name.Text = draft.Name;
        name.Select(name.Text.Length, 0);
        key.Text = writtenKey = Model.DraftKey;
        folder.Text = Model.DraftFolder;
        notes.Text = draft.Notes;
        Say(nameProblem, Model.DraftKeyProblem());
        Say(folderSays, null);
        look = null;
        askedFolder = "";
        readme.Visibility = Visibility.Collapsed;
        if (Model.DraftFolder.Trim().Length > 0) _ = LookAtFolder();
        ShowStart();
        Update();
    }

    /// The parts that follow what is written: the key, the icon, and the theme's colours.
    public void Update()
    {
        if (builtFor.Length == 0 || Model.ProjectDraft is not { } draft) return;
        if (!Model.DraftKeyEdited && key.FocusState == FocusState.Unfocused && key.Text != Model.DraftKey) key.Text = writtenKey = Model.DraftKey;
        icon.Content = Parts.ProjectTile(draft, 38);
        var colors = draft.ThemeColors.Count > 0 ? draft.ThemeColors.Select(hex => Ui.Hex(hex)).ToList() : new() { Ui.Token(draft.Color) };
        var preview = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
        for (var index = 0; index < colors.Count; index++)
            preview.GradientStops.Add(new GradientStop { Color = colors[index], Offset = index / (double)Math.Max(1, colors.Count - 1) });
        theme.Content = Ui.Row(8, new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 18, Height = 18, Fill = preview, VerticalAlignment = VerticalAlignment.Center }, Ui.Text("Theme", 13));
    }

    /// A reason under a field, in Late; nothing takes it away.
    private static void Say(StackPanel under, string? problem, string note = "")
    {
        under.Children.Clear();
        if (problem is { Length: > 0 }) under.Children.Add(Line(problem, Ui.Late, "new-project-problem"));
        if (note.Length > 0) under.Children.Add(Line(note, Ui.TextSecondary, "new-project-note"));
        under.Visibility = under.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        static FrameworkElement Line(string text, Brush ink, string id) => Ui.Text(text, 12, null, ink, wrap: true).Id(id);
    }

    // ---- The folder ----

    /// The folders used lately; the system's own window while there are none.
    private void OpenFolders()
    {
        var recent = Model.RecentFolders();
        if (recent.Count == 0 && Model.DraftFolder.Trim().Length == 0)
        {
            _ = Browse();
            return;
        }
        var now = ProjectOverview.ShortPath(ProjectStart.Full(Model.DraftFolder));
        var items = new List<MenuFlyoutItemBase>();
        if (recent.Count > 0) items.Add(Ui.Header("Folders you used lately"));
        items.AddRange(recent.Select((path, index) => Ui.Radio(ProjectOverview.ShortPath(path), "folder", ProjectOverview.ShortPath(path).Equals(now, StringComparison.OrdinalIgnoreCase),
            () => Take(ProjectOverview.ShortPath(path)), Icons.ForMenu(LineIcon.Folder)).Id($"new-project-folder-{index}")));
        if (recent.Count > 0) items.Add(new MenuFlyoutSeparator());
        items.Add(Ui.Item("Choose a folder", () => _ = Browse(), LineIcon.Plus, id: "new-project-folder-choose"));
        if (now.Length > 0) items.Add(Ui.Item("No folder", () => Take(""), LineIcon.Close, id: "new-project-folder-none"));
        var menu = Ui.Menu(items.ToArray());
        menu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight;
        menu.ShowAt(browse);
    }

    private void Take(string path)
    {
        folder.Text = Model.DraftFolder = path;
        _ = LookAtFolder();
    }

    private async Task Browse()
    {
        try
        {
            if (await ProjectView.PickFolder(shell) is not { } picked) return;
            Take(ProjectOverview.ShortPath(picked));
        }
        catch (Exception error) { shell.ShowError(error.Message); }
    }

    /// Asks the core about the folder on another thread and says what it found. An answer to a path that changed meanwhile is dropped.
    private async Task<FolderLook?> LookAtFolder()
    {
        folderPause.Stop();
        var asked = ProjectStart.Full(Model.DraftFolder);
        if (asked.Length == 0)
        {
            (askedFolder, look) = ("", null);
            Say(folderSays, null);
            readme.Visibility = Visibility.Collapsed;
            return null;
        }
        if (asked == askedFolder && look is not null) return look;
        askedFolder = asked;
        look = null;
        var found = await Task.Run(() => ProjectStart.Look(Model.Store, asked));
        if (askedFolder != asked) return null;
        look = found;
        var linked = found.Folder?.LinkedTo is { } other ? $"{other} is linked to this folder already." : "";
        Say(folderSays, found.Problem, string.Join(' ', new[] { linked, found.Note }.Where(text => text.Length > 0)));
        readme.Visibility = found.HasReadme ? Visibility.Visible : Visibility.Collapsed;
        if (found.Folder is not null && name.Text.Trim().Length == 0)
        {
            TakeName(asked);
        }
        return found;
    }

    private async Task UseReadme()
    {
        var from = askedFolder;
        var lines = await Task.Run(() => ProjectStart.ReadReadme(from));
        if (lines.Length == 0) Say(folderSays, null, "README.md has no text to take.");
        else notes.Text = notes.Text.Trim().Length == 0 ? lines : $"{notes.Text.TrimEnd()}\n\n{lines}";
        notes.Focus(FocusState.Programmatic);
        notes.Select(notes.Text.Length, 0);
    }

    // ---- Create ----

    private async Task Create()
    {
        if (creating || Model.ProjectDraft is null) return;
        creating = true;
        var ring = shell.DispatcherQueue.CreateTimer();
        ring.Interval = TimeSpan.FromMilliseconds(300);
        ring.IsRepeating = false;
        ring.Tick += (_, _) =>
        {
            create.MinWidth = create.ActualWidth;
            create.Content = new ProgressRing { Width = 16, Height = 16, MinWidth = 0, MinHeight = 0, IsActive = true, Foreground = create.Foreground };
        };
        ring.Start();
        try
        {
            // The fields' own change events come a moment later than the last key.
            Model.EditDraft(project => project with { Name = name.Text });
            Model.DraftFolder = folder.Text;
            keyPause.Stop();
            if (Model.DraftImports && Model.DraftFile is null)
            {
                Say(fileSays, "Choose the file to import first.");
                choose.Focus(FocusState.Keyboard);
                return;
            }
            // An export has projects of its own: they come in, and the first new one opens.
            if (Model is { DraftImports: true, DraftFile: { Has.Projects: > 0 } export })
            {
                var before = Model.Projects.Select(project => project.Id).ToHashSet();
                if (!await DataTransfer.Import(shell, export.Path, export.Content)) return;
                if ((Model.Projects.FirstOrDefault(project => !before.Contains(project.Id)) ?? Model.Projects.FirstOrDefault()) is { } opens) Model.OpenStarted(opens.Id, ProjectTab.Overview);
                return;
            }
            if (name.Text.Trim().Length == 0 && folder.Text.Trim().Length > 0) await LookAtFolder();
            if (name.Text.Trim().Length == 0)
            {
                Say(nameProblem, "Give the project a name.");
                name.Focus(FocusState.Programmatic);
            }
            else if (Model.DraftKeyProblem() is { } reason)
            {
                Say(nameProblem, reason);
                key.Focus(FocusState.Programmatic);
                key.SelectAll();
            }
            else if (await LookAtFolder() is { Problem.Length: > 0 })
            {
                folder.Focus(FocusState.Programmatic);
            }
            else
            {
                Model.EditDraft(project => project with { Name = name.Text.Trim() });
                await Model.CreateDraftProject();
            }
        }
        finally
        {
            ring.Stop();
            create.Content = "Create project";
            creating = false;
        }
    }
}
