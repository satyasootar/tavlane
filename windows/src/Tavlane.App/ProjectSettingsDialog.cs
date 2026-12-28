using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// Everything about one project (OB-68): a page over the project's own, in the frame Settings have.
/// Every change saves as it is made. One row at a time turns into its editor (`editing`); what is
/// typed anywhere is kept in `drafts` until it is saved, so drawing the page again, or a change the
/// core refuses, loses none of it. The page isn't drawn again under a field that is being typed in.
/// </summary>
public sealed class ProjectSettingsPage
{
    private readonly MainWindow shell;
    private readonly SettingsFrame frame;
    /// The row that is an editor now: `label:<id>`, `lane:<id>` (no id is a new one), `drop:<lane id>`, or nothing.
    private string editing = "";
    /// What is typed and not saved, and what the core said about it, by the field's AutomationId.
    private readonly Dictionary<string, string> drafts = new();
    private readonly Dictionary<string, string> errors = new();
    private string draftColor = NewColor;
    private TaskStatus draftKind = TaskStatus.Doing;
    private string draftTarget = "";
    private readonly Dictionary<string, TextBlock> refusals = [];
    private const string NoName = "Write a name first.";
    private const string NewColor = "purple";
    private bool fades;
    /// A flyout hangs on one of the page's controls.
    private bool holds;

    private string shownId = "";
    private ProjectSection shownSection;
    private string look = "";
    private string stamp = "";
    private List<ProjectAgent>? agents;

    public ProjectSettingsPage(MainWindow shell)
    {
        this.shell = shell;
        frame = new SettingsFrame("Project settings", Ui.Small("Changes save as you make them", Ui.TextTertiary),
            () => Enum.GetValues<ProjectSection>().Select(section => new SettingsFrame.Group(
                $"project-settings-{section.ToString().ToLowerInvariant()}", section.Title(), section.Icon(), section == Model.ProjectSection, () =>
                {
                    if (Model.ProjectInSettings is { } project) Model.OpenProjectSettings(project, section);
                })).ToList(),
            escape =>
            {
                if (escape && editing.Length > 0) StopEditing();
                else Model.CloseProjectSettings();
            });
        Element.Id("project-settings", "Project settings");
    }

    public Grid Element => frame.Element;
    private AppModel Model => shell.Model;
    private Project Project => Model.ProjectInSettings!;

    private static string Look => $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{Ui.UsesTintedOverlays}";

    /// Called with every render of the window. Another section, project, or theme is drawn from its
    /// top; a change to what this one shows is drawn in place.
    public void Render()
    {
        if (Model.ProjectInSettings is not { } project)
        {
            if (shownId.Length == 0) return;
            Flush();
            Forget();
            shownId = look = stamp = "";
            frame.Clear();
            return;
        }
        if (shownId != project.Id || shownSection != Model.ProjectSection || look != Look)
        {
            var opened = shownId.Length == 0;
            if (shownId != project.Id || shownSection != Model.ProjectSection)
            {
                if (!opened) Flush();
                Forget();
            }
            if (shownId != project.Id) agents = null;
            (shownId, shownSection, look) = (project.Id, Model.ProjectSection, Look);
            stamp = Stamp();
            frame.Draw();
            frame.Show(Content());
            if (opened) shell.DispatcherQueue.TryEnqueue(frame.FocusGroup);
            return;
        }
        if (holds || Typing || stamp == Stamp()) return;
        stamp = Stamp();
        frame.Refresh(Content());
    }

    /// Saves a name or description that is still being typed.
    public void Flush()
    {
        if (shownId.Length == 0 || Model.ProjectWithId(shownId) is null) return;
        SaveName();
        SaveLead();
    }

    private void Forget()
    {
        editing = "";
        drafts.Clear();
        errors.Clear();
    }

    private bool Typing => Element.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is TextBox box
        && AutomationProperties.GetAutomationId(box) is { Length: > 0 } id && ReferenceEquals(frame.Named(id), box);

    /// What the open section shows, as text: the page is drawn again when it differs.
    private string Stamp()
    {
        var project = Project;
        var tasks = Model.TasksFor(project.Id);
        return JsonSerializer.Serialize(project) + shownSection switch
        {
            ProjectSection.Columns => string.Concat(Model.LanesFor(project.Id).Select(lane => $"|{lane.Id} {lane.Name} {lane.Status} {tasks.Count(task => task.LaneId == lane.Id)}")),
            ProjectSection.Labels => string.Concat(Model.LabelsFor(project.Id).Select(label => $"|{label.Id} {label.Name} {label.Color} {tasks.Count(task => task.LabelIds.Contains(label.Id))}")),
            ProjectSection.Repository => Model.RepositoryOf(project.Id),
            ProjectSection.Agents => string.Concat((agents ?? []).Select(agent => $"|{agent}")) + tasks.Count,
            _ => "",
        };
    }

    /// Draws the section again now, after something done here; the keyboard goes to the control `focus` names.
    private void Redraw(string? focus = null)
    {
        if (Model.ProjectInSettings is null) return;
        stamp = Stamp();
        frame.Refresh(Content(), focus);
    }

    private void Edit(string what, string focus)
    {
        ClearRow();
        editing = what;
        fades = true;
        Redraw(focus);
    }

    private void StopEditing(string? focus = null)
    {
        focus ??= editing switch
        {
            "label:" => "project-settings-add-label",
            "lane:" => "project-settings-add-column",
            _ when editing.StartsWith("label:", StringComparison.Ordinal) => $"label-edit-{Model.LabelsFor(Project.Id).FirstOrDefault(label => label.Id == editing[6..])?.Name}",
            _ => $"column-edit-{Model.LanesFor(Project.Id).FirstOrDefault(lane => lane.Id == editing[5..])?.Name}",
        };
        ClearRow();
        editing = "";
        Redraw(focus);
    }

    /// Forgets what the open editor holds; the name and description of the project are not its.
    private void ClearRow()
    {
        foreach (var id in drafts.Keys.Concat(errors.Keys).Where(id => id is not (NameId or LeadId or KeyId)).ToList())
        {
            drafts.Remove(id);
            errors.Remove(id);
        }
    }

    private StackPanel Content()
    {
        var column = new StackPanel();
        switch (shownSection)
        {
            case ProjectSection.Columns: Columns(column); break;
            case ProjectSection.Labels: Labels(column); break;
            case ProjectSection.Repository: Repository(column); break;
            case ProjectSection.Agents: Agents(column); break;
            case ProjectSection.Danger: Danger(column); break;
            default: Details(column); break;
        }
        fades = false;
        return column;
    }

    private static FrameworkElement Heading(ProjectSection section, string help = "") =>
        Ui.Column(4, Ui.Subtitle(section.Title()), help.Length == 0 ? null : Ui.Text(help, 13, null, Ui.TextSecondary, wrap: true)).Margin(0, 0, 0, 12);

    /// The quiet button under a list that adds to it.
    private static Button Add(string title, string id, Action click)
    {
        var button = Ui.Button(title, click, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id(id);
        button.Margin = new Thickness(-9, 10, 0, 0);
        return button;
    }

    /// A field whose text is kept until it is saved. Return is `enter`.
    private TextBox Field(string id, string name, string saved, Action enter)
    {
        var box = new TextBox { Text = drafts.GetValueOrDefault(id, saved), MinHeight = 0 }.Id(id, name);
        box.TextChanged += (_, _) =>
        {
            if (box.Text == saved)
            {
                drafts.Remove(id);
                errors.Remove(id);
                Say(id);
            }
            else drafts[id] = box.Text;
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || box.AcceptsReturn) return;
            e.Handled = true;
            enter();
        };
        // What changed meanwhile was not drawn under the field.
        box.LostFocus += (_, _) => shell.Invalidate();
        return box;
    }

    private string Typed(string id, string saved = "") => drafts.GetValueOrDefault(id, saved).Trim();

    private TextBlock Refused(string id)
    {
        var text = refusals[id] = Ui.Text("", 12, null, Ui.Late, wrap: true).Id($"{id}-error");
        AutomationProperties.SetLiveSetting(text, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        Say(id);
        return text;
    }

    /// Writes it in place: the page is not drawn again while the next field has the keyboard.
    private void Say(string id)
    {
        if (!refusals.TryGetValue(id, out var text)) return;
        text.Text = errors.GetValueOrDefault(id, "");
        text.Visibility = text.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    // MARK: Details

    private const string NameId = "project-settings-name";
    private const string KeyId = "project-settings-key";
    private const string LeadId = "project-settings-description";

    private void Details(StackPanel column)
    {
        var project = Project;
        column.Children.Add(Heading(ProjectSection.Details));

        var icon = new Button
        {
            Content = Parts.ProjectTile(project, 38), Width = 38, Height = 38, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(0), Background = Ui.Transparent, VerticalAlignment = VerticalAlignment.Bottom,
        }.Tip("Choose an icon").Id("project-settings-icon", "Choose an icon");
        icon.Click += (_, _) =>
        {
            holds = true;
            Ui.Flyout(icon, IconPicker.Build(shell, project, picked =>
            {
                if (Model.ProjectWithId(project.Id) is not { } now || !Model.UpdateProject(now with { Icon = picked })) return;
                icon.Content = Parts.ProjectTile(Model.ProjectWithId(project.Id), 38);
            }), FlyoutPlacementMode.BottomEdgeAlignedLeft, () =>
            {
                holds = false;
                shell.Invalidate();
            });
        };
        var name = Tall(Field(NameId, "Project name", project.Name, SaveName));
        name.LostFocus += (_, _) => SaveName();

        // Another key is said in words first, and saved only when that is agreed to.
        var note = Ui.Text("", 13, wrap: true).Id("project-key-note");
        var change = Ui.Button("Change ids", SaveKey, kind: ButtonKind.Primary).Id("project-key-change");
        var keep = Ui.Button($"Keep {project.Key}", () =>
        {
            drafts.Remove(KeyId);
            errors.Remove(KeyId);
            Redraw(KeyId);
        }, kind: ButtonKind.Quiet).Id("project-key-cancel");
        var asks = Ui.Card(Ui.Columns("*,auto,auto", note.Align(vertical: VerticalAlignment.Center), keep.Margin(8, 0, 8, 0), change), 10, 8);
        asks.Padding = new Thickness(14, 10, 10, 10);
        void Says()
        {
            var typed = Typed(KeyId, project.Key).ToUpperInvariant();
            var number = Model.TasksFor(project.Id).FirstOrDefault()?.Number ?? 7;
            asks.Visibility = typed == project.Key || typed.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            note.Text = $"{project.Key}-{number} becomes {typed}-{number}. Old ids in commits keep the old key.";
        }
        var key = Tall(Field(KeyId, "Key", project.Key, () => { if (asks.Visibility == Visibility.Visible) change.Focus(FocusState.Keyboard); }));
        key.MaxLength = 5;
        key.CharacterCasing = CharacterCasing.Upper;
        key.TextChanged += (_, _) => Says();
        Says();
        var first = Ui.Columns("auto,*,96", icon, NewProjectPage.Labelled("Name", name), NewProjectPage.Labelled("Key", key));
        first.ColumnSpacing = 10;

        var lead = Field(LeadId, "What is it for?", ProjectOverview.Lead(project.Notes), () => { });
        lead.AcceptsReturn = true;
        lead.TextWrapping = TextWrapping.Wrap;
        lead.MaxLength = ProjectOverview.SummaryLimit;
        lead.PlaceholderText = "One paragraph. The Overview shows it under the name.";
        lead.Height = 84;
        lead.CornerRadius = new CornerRadius(7);
        lead.Padding = new Thickness(11, 9, 11, 9);
        ScrollViewer.SetVerticalScrollBarVisibility(lead, ScrollBarVisibility.Auto);
        lead.LostFocus += (_, _) => SaveLead();
        column.Children.Add(Ui.Column(20, Ui.Column(6, first, Refused(NameId), Refused(KeyId)), asks,
            Ui.Column(6, NewProjectPage.Labelled("What is it for?", lead), Refused(LeadId))).Margin(0, 6, 0, 0));

        var theme = Ui.Button("Edit theme", () => Model.EditTheme(Project)).Id("project-settings-theme", "Edit theme");
        theme.Content = Ui.Row(6, ThemePreview(project), Ui.Text("Edit theme", 13));
        column.Children.Add(SettingsFrame.Row("Theme", "Colours and grain of the sidebar.", theme));
    }

    private static TextBox Tall(TextBox field)
    {
        (field.Height, field.CornerRadius, field.Padding) = (38, new CornerRadius(7), new Thickness(11, 9, 11, 8));
        return field;
    }

    /// A row with something under it, over one line.
    private static Border With(Border row, params FrameworkElement?[] under)
    {
        var inside = row.Child;
        row.Child = null;
        row.Child = Ui.Column(0, [(FrameworkElement)inside, .. under]);
        return row;
    }

    /// The project's colours as the sidebar draws them, with the grain, in a circle.
    private static FrameworkElement ThemePreview(Project project)
    {
        var theme = SpaceTheme.Of(project);
        var colors = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
        for (var index = 0; index < theme.Stops.Length; index++)
            colors.GradientStops.Add(new GradientStop { Color = Ui.Hex(theme.Stops[index]), Offset = index / (double)Math.Max(1, theme.Stops.Length - 1) });
        var circle = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
        circle.Children.Add(new Border { CornerRadius = new CornerRadius(9), Background = colors, BorderBrush = Ui.Line, BorderThickness = new Thickness(1) });
        if (theme.Grain > 0)
            circle.Children.Add(new Border { CornerRadius = new CornerRadius(9), Background = new ImageBrush { ImageSource = ThemeBackdrop.Noise, Stretch = Stretch.None }, Opacity = theme.Grain * 0.3 });
        return circle;
    }

    private void SaveName() => SaveProject(NameId, (project, text) => project with { Name = text });

    /// The first paragraph of the notes; what is under it is the brief, which the Overview edits.
    private void SaveLead()
    {
        if (!drafts.TryGetValue(LeadId, out var text) || Model.ProjectWithId(shownId) is not { } project) return;
        if (ProjectOverview.WithLead(project.Notes, text) is { } notes) SaveProject(LeadId, (now, _) => now with { Notes = notes });
        else
        {
            errors[LeadId] = "Write a sentence here. Headings, lists and code go in the brief on the Overview.";
            Say(LeadId);
        }
    }

    private void SaveKey()
    {
        var before = Project;
        SaveProject(KeyId, (project, text) => project with { Key = text.ToUpperInvariant() });
        if (Model.ProjectWithId(before.Id) is { } now && now.Key != before.Key)
            Model.Happened("ids-changed", "Ids changed", () =>
            {
                if (Model.ProjectWithId(before.Id) is { } project) Model.UpdateProject(project with { Key = before.Key });
            });
        Redraw(KeyId);
    }

    /// Saves one field of the project onto the project as it is loaded now.
    private void SaveProject(string id, Func<Project, string, Project> with)
    {
        if (!drafts.TryGetValue(id, out var text) || Model.ProjectWithId(shownId) is not { } project) return;
        errors.Remove(id);
        if ((id == NameId && text.Trim().Length == 0 ? NoName : Model.Refusal(() => Model.Store.UpdateProject(with(project, text.Trim())))) is { } refused) errors[id] = refused;
        else drafts.Remove(id);
        Say(id);
        // The next render draws the row with what was refused, or without it.
        stamp = "";
    }

    // MARK: Board columns

    private void Columns(StackPanel column)
    {
        var tasks = Model.TasksFor(Project.Id);
        column.Children.Add(Heading(ProjectSection.Columns, "Work moves from the first column to the last. Each column counts as To Do, In Progress or Done."));
        foreach (var lane in Model.LanesFor(Project.Id))
        {
            var count = tasks.Count(task => task.LaneId == lane.Id);
            var row = editing == $"lane:{lane.Id}" ? LaneEditor(lane)
                : editing == $"drop:{lane.Id}" ? LaneDeletion(lane, count)
                : LaneRow(lane, count);
            row.Tag = lane.Id;
            column.Children.Add(row);
        }
        if (editing == "lane:") column.Children.Add(LaneEditor(null));
        column.Children.Add(Add("New column", "project-settings-add-column", () =>
        {
            draftKind = TaskStatus.Doing;
            Edit("lane:", "column-name");
        }));
    }

    private Border LaneRow(Lane lane, int count)
    {
        var isBacklog = lane.Status == TaskStatus.Backlog;
        var name = Ui.Text(lane.Name, 13, FontWeights.Medium);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var board = Model.BoardLanes;
        var index = board.FindIndex(item => item.Id == lane.Id);

        FrameworkElement kind = isBacklog
            ? new Border { Width = 128, Padding = new Thickness(9, 0, 9, 0), Child = Ui.Text("Backlog", 13, null, Ui.TextSecondary) }
            : KindButton($"column-kind-{lane.Name}", $"{lane.Name} counts as", lane.Status, status => Model.SetLaneStatus(status, lane));
        void Move(int by)
        {
            if (!Model.CanMoveLane(lane, by)) return;
            Model.MoveLane(lane, by);
            // The first column has no arrow.
            Redraw(index + by == 0 ? $"column-edit-{lane.Name}" : $"column-up-{lane.Name}");
        }
        void Delete()
        {
            if (count == 0)
            {
                Model.DeleteLane(lane);
                Redraw("project-settings-add-column");
                return;
            }
            draftTarget = Model.LaneReceivingTasks(lane)?.Id ?? "";
            Edit($"drop:{lane.Id}", "column-delete-to");
        }
        FrameworkElement Slot(bool shown, Func<Button> button) => shown ? button() : new Border { Width = 28 };
        var content = Ui.Columns("auto,*,auto,auto,auto,auto,auto", Parts.LaneIcon(Model, lane, 16), name, Ui.Small(Day.Counted(count, "task"), Ui.TextTertiary), kind,
            Slot(index > 0, () => Ui.IconButton(LineIcon.ArrowUp, "Move up", () => Move(-1), "Alt+Up").Id($"column-up-{lane.Name}", $"Move {lane.Name} up")),
            Ui.IconButton(LineIcon.Edit, "Rename", () => Edit($"lane:{lane.Id}", "column-name")).Id($"column-edit-{lane.Name}", $"Rename {lane.Name}"),
            Slot(!isBacklog, () => Ui.IconButton(LineIcon.Trash, "Delete", Delete).Id($"column-delete-{lane.Name}", $"Delete {lane.Name}")));
        content.ColumnSpacing = 12;
        var row = Line(content);
        row.Id($"column-{lane.Name}", $"{lane.Name}, {lane.Status.Title()}, {Day.Counted(count, "task")}");
        if (isBacklog) return row;
        row.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Up or VirtualKey.Down) || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            Move(e.Key == VirtualKey.Up ? -1 : 1);
        };
        // A row drags onto another to take its place; Alt with Up or Down does it from the keyboard.
        row.CanDrag = true;
        row.AllowDrop = true;
        row.DragStarting += (_, e) =>
        {
            e.Data.SetText("lane:" + lane.Id);
            e.Data.RequestedOperation = DataPackageOperation.Move;
        };
        row.DragOver += (_, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Move;
            row.Background = Ui.Selected;
        };
        row.DragLeave += (_, _) => row.Background = Ui.Transparent;
        row.Drop += async (_, e) =>
        {
            row.Background = Ui.Transparent;
            var text = await e.DataView.GetTextAsync();
            if (!text.StartsWith("lane:", StringComparison.Ordinal)) return;
            var from = Model.BoardLanes.FindIndex(item => item.Id == text[5..]);
            if (from >= 0 && from != index) Model.MoveLane(Model.BoardLanes[from], index - from);
        };
        return row;
    }

    /// What tasks in a column count as, as a button that opens the three kinds.
    private Button KindButton(string id, string name, TaskStatus chosen, Action<TaskStatus> pick)
    {
        var button = Ui.Subtle(Ui.Columns("*,auto", Ui.Text(chosen.Title(), 13, null, Ui.TextSecondary), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary)), () => { }).Id(id, $"{name} {chosen.Title()}");
        (button.Width, button.Height, button.Padding) = (128, 28, new Thickness(9, 0, 9, 0));
        button.Flyout = Ui.LazyMenu(() => Ui.Menu([Ui.Header("Counts as"), .. Names.BoardKinds.Select(status =>
            (MenuFlyoutItemBase)Ui.Radio(status.Title(), id, chosen == status, () => pick(status), Parts.MenuIcon(status)).Id($"column-kind-{AppSettings.RawValue(status)}"))]));
        return button;
    }

    private Border LaneEditor(Lane? lane)
    {
        const string id = "column-name";
        void Save()
        {
            var name = Typed(id, lane?.Name ?? "");
            var refused = name.Trim().Length == 0 ? NoName : Model.Refusal(() =>
            {
                if (lane is null) Model.Store.CreateLane(Project.Id, name, draftKind);
                else Model.Store.RenameLane(lane.Id, name);
            });
            Saved(id, refused, lane is null ? "project-settings-add-column" : $"column-edit-{name}");
        }
        var field = Field(id, "Column name", lane?.Name ?? "", Save);
        field.PlaceholderText = "Name";
        field.Height = 30;
        var line = Ui.Columns("*,auto,auto,auto", field,
            lane is null ? KindButton("column-new-kind", "It counts as", draftKind, kind =>
            {
                draftKind = kind;
                Redraw(id);
            }) : null,
            Ui.Button("Cancel", () => StopEditing(), kind: ButtonKind.Quiet).Id("column-cancel"),
            Ui.Button("Save", Save, kind: ButtonKind.Primary).Id("column-save"));
        line.ColumnSpacing = 12;
        line.Height = 44;
        foreach (var part in line.Children.Cast<FrameworkElement>()) part.VerticalAlignment = VerticalAlignment.Center;
        var row = Line(Ui.Column(0, line, Refused(id).Margin(0, 0, 0, 10)));
        row.Height = double.NaN;
        if (fades) row.Loaded += (_, _) => Motion.Reveal(row, y: 0);
        return row;
    }

    private Border LaneDeletion(Lane lane, int count)
    {
        var others = Model.LanesFor(Project.Id).Where(other => other.Id != lane.Id).ToList();
        var target = others.Find(other => other.Id == draftTarget) ?? others[0];
        var to = Ui.Button("", () => { }).Id("column-delete-to", $"Its tasks go to {target.Name}");
        to.Content = Ui.Row(6, Parts.LaneIcon(Model, target, 16), Ui.Text(target.Name, 13), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary));
        to.Flyout = Ui.LazyMenu(() => Ui.Menu(others.Select(other => (MenuFlyoutItemBase)Ui.Radio(other.Name, "column-delete-to", other.Id == target.Id, () =>
        {
            draftTarget = other.Id;
            Redraw("column-delete-to");
        }, Parts.MenuIcon(other.Status))).ToArray()));
        return Card(Ui.Columns("*,auto,auto,auto",
            Ui.Text($"Delete {lane.Name}. Its {Day.Counted(count, "task")} {(count == 1 ? "goes" : "go")} to", 13, FontWeights.Medium, wrap: true).Align(vertical: VerticalAlignment.Center),
            to.Margin(12, 0, 12, 0),
            Ui.Button("Cancel", () => StopEditing($"column-delete-{lane.Name}"), kind: ButtonKind.Quiet).Margin(0, 0, 8, 0),
            Ui.Button("Delete column", () =>
            {
                editing = "";
                Model.DeleteLane(lane, target);
                Redraw("project-settings-add-column");
            }, kind: ButtonKind.Danger).Id("column-delete-confirm")));
    }

    // MARK: Labels

    private void Labels(StackPanel column)
    {
        var tasks = Model.TasksFor(Project.Id);
        column.Children.Add(Heading(ProjectSection.Labels, "Use a few. A label is for finding things later."));
        var labels = Model.LabelsFor(Project.Id);
        foreach (var label in labels)
        {
            var row = editing == $"label:{label.Id}" ? LabelEditor(label) : LabelRow(label, tasks.Count(task => task.LabelIds.Contains(label.Id)));
            row.Tag = label.Id;
            column.Children.Add(row);
        }
        if (labels.Count == 0 && editing.Length == 0) column.Children.Add(Ui.Text("No labels yet. Bug, Design and Docs are common ones.", 13, null, Ui.TextSecondary, wrap: true));
        if (editing == "label:") column.Children.Add(LabelEditor(null));
        column.Children.Add(Add("New label", "project-settings-add-label", () =>
        {
            draftColor = NewColor;
            Edit("label:", "project-settings-new-label");
        }));
    }

    private Border LabelRow(TaskLabel label, int count)
    {
        var name = Ui.Text(label.Name, 13, FontWeights.Medium);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var says = Ui.Subtle(Ui.Small(Day.Counted(count, "task"), Ui.TextTertiary), () => Model.ShowWorkItems(label: label))
            .Tip("Show them in Tasks").Id($"label-count-{label.Name}", $"Show {Day.Counted(count, "task")} with {label.Name}");
        return Line(Ui.Columns("auto,*,auto,auto,auto", Ui.Dot(Theme.Label(label.Color), 11).Margin(0, 0, 12, 0), name, says.Margin(0, 0, 4, 0),
            Ui.IconButton(LineIcon.Edit, "Edit", () =>
            {
                draftColor = label.Color;
                Edit($"label:{label.Id}", $"label-name-{label.Name}");
            }).Id($"label-edit-{label.Name}", $"Edit {label.Name}").Margin(0, 0, 12, 0),
            Ui.IconButton(LineIcon.Trash, "Delete", () =>
            {
                Model.DeleteLabel(label);
                Redraw("project-settings-add-label");
            }).Id($"label-delete-{label.Name}", $"Delete {label.Name}")));
    }

    private Border LabelEditor(TaskLabel? label)
    {
        var id = label is null ? "project-settings-new-label" : $"label-name-{label.Name}";
        var others = Model.LabelsFor(Project.Id).Where(other => other.Id != label?.Id).Select(other => other.Name).ToList();
        bool Twice(string name) => others.Contains(name, StringComparer.CurrentCultureIgnoreCase);
        TextBox field = null!;
        var problem = Ui.Text("", 12, null, Ui.Late, wrap: true).Id($"{id}-error");
        AutomationProperties.SetLiveSetting(problem, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        void Say(string? says)
        {
            problem.Text = says ?? "";
            problem.Visibility = says is null ? Visibility.Collapsed : Visibility.Visible;
        }
        void Check() => Say(Twice(field.Text.Trim()) ? "There is already a label with this name." : errors.GetValueOrDefault(id));
        void Save()
        {
            var name = field.Text.Trim();
            if (name.Length == 0) Say(NoName);
            if (name.Length == 0 || Twice(name))
            {
                field.Focus(FocusState.Programmatic);
                return;
            }
            var refused = Model.Refusal(() =>
            {
                if (label is null) Model.Store.CreateLabel(Project.Id, name, draftColor);
                else Model.Store.UpdateLabel(label with { Name = name, Color = draftColor });
            });
            Saved(id, refused, label is null ? "project-settings-add-label" : $"label-edit-{name}");
        }
        // Without an edge of its own: the card is the field's.
        field = Field(id, "Label name", label?.Name ?? "", Save);
        field.PlaceholderText = "Name";
        field.FontWeight = FontWeights.Medium;
        field.BorderThickness = new Thickness(0);
        field.Padding = new Thickness(0, 5, 0, 5);
        field.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            field.Resources["TextControlBackground" + state] = Ui.Transparent;
            field.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
        field.TextChanged += (_, _) => Check();
        Check();
        var dot = new Border { VerticalAlignment = VerticalAlignment.Center, Child = Ui.Dot(Theme.Label(draftColor), 11) };
        var line = Ui.Columns("auto,*,auto,auto", dot, field,
            Ui.Button("Cancel", () => StopEditing(), kind: ButtonKind.Quiet).Id("label-cancel"), Ui.Button("Save", Save, kind: ButtonKind.Primary).Id("label-save"));
        line.ColumnSpacing = 10;
        return Card(Ui.Column(12, line, problem, Parts.Swatches(draftColor, token =>
        {
            draftColor = token;
            dot.Child = Ui.Dot(Theme.Label(token), 11);
        })));
    }

    // MARK: Repository

    private void Repository(StackPanel column)
    {
        var projectId = Project.Id;
        column.Children.Add(Heading(ProjectSection.Repository, "It goes along when you hand off work."));
        var path = Model.RepositoryOf(projectId);
        void Link(string? folder)
        {
            errors.Remove("repository");
            if (Model.LinkRepository(projectId, folder) is { } refused) errors["repository"] = refused;
            Redraw("project-repository-choose");
        }
        async void Choose()
        {
            try
            {
                if (await ProjectView.PickFolder(shell) is { } folder && Model.ProjectInSettings?.Id == projectId) Link(folder);
            }
            catch (Exception error) { shell.ShowError(error.Message); }
        }
        if (path is null)
        {
            var empty = Ui.Column(4, Ui.BodyStrong("No folder yet"), Ui.Text("Choose the folder where the code is.", 13, null, Ui.TextSecondary, wrap: true),
                Ui.Button("Choose a folder", Choose, kind: ButtonKind.Primary, icon: LineIcon.Folder).Id("project-repository-choose").Margin(0, 10, 0, 0), Refused("repository").Margin(0, 6, 0, 0));
            foreach (var part in empty.Children.Cast<FrameworkElement>()) part.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(Ui.Card(empty, 24, 8));
            return;
        }
        var says = Ui.Text("", 12, null, Ui.TextSecondary, wrap: true).Id("project-repository-state");
        // Asked on another thread: the folder may be on a drive that takes its time.
        says.Loaded += async (_, _) => says.Text = await Task.Run(() => ProjectOverview.RepositorySays(path));
        var folderName = Ui.Text(ProjectOverview.ShortPath(path), 13, FontWeights.Medium, wrap: true).Tip(path);
        folderName.FontFamily = Ui.Mono;
        column.Children.Add(With(SettingsFrame.Row(folderName, says, Ui.Row(8, Ui.Button("Unlink", () => Link(null), kind: ButtonKind.Quiet).Id("project-repository-unlink"),
            Ui.Button("Choose another", Choose).Id("project-repository-choose"))), Refused("repository")));
    }

    // MARK: Agents

    private void Agents(StackPanel column)
    {
        var project = Project;
        column.Children.Add(Heading(ProjectSection.Agents, "Who worked in this project, newest first."));
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            if (agents is { Count: 0 }) list.Children.Add(Ui.Text("No agent has worked here so far.", 13, null, Ui.TextSecondary, wrap: true).Margin(0, 4, 0, 14));
            foreach (var agent in agents ?? [])
            {
                var ago = Day.Relative(agent.At) is "now" ? "just now" : Day.Relative(agent.At);
                var name = Model.ActorTitle(agent.Actor);
                var row = Line(Ui.Columns("auto,*,auto", AgentMarks.Mark(Model, agent.Actor, 18).Margin(0, 0, 12, 0),
                    Ui.Column(0, Ui.Text(name, 13, FontWeights.Medium), Ui.Small(agent.Worked, Ui.TextSecondary)).Align(vertical: VerticalAlignment.Center),
                    Ui.Small(ago, Ui.TextTertiary).Tip(Day.Timestamp(agent.At)).Margin(12, 0, 0, 0)));
                row.Height = 52;
                list.Children.Add(row.Id($"project-agent-{agent.Actor}", $"{name}, {agent.Worked}, {ago}"));
            }
        }
        Fill();
        list.Loaded += async (_, _) =>
        {
            try
            {
                var store = Model.Store;
                var read = await Task.Run(() => store.ProjectAgents(project.Id));
                if (shownId != project.Id || (agents is not null && read.SequenceEqual(agents))) return;
                agents = read;
                Fill();
            }
            catch (CoreException error) { Program.Log($"agents of the project not read: {error.Message}"); }
        };
        column.Children.Add(list);
        column.Children.Add(SettingsFrame.Row("Project instructions", "The brief and how to use the command here.",
            Ui.Button("Copy", () => shell.Copy(ProjectSections.Instructions(Project), "Project instructions copied", "Paste them into the repository's AGENTS.md or CLAUDE.md."), icon: LineIcon.Copy)
                .Id("project-copy-instructions", "Copy the project instructions")));
    }

    // MARK: Archive or delete

    private void Danger(StackPanel column)
    {
        var project = Project;
        column.Children.Add(Heading(ProjectSection.Danger));
        column.Children.Add(SettingsFrame.Row("Archive this project", "It leaves the sidebar and search. Bring it back any time.",
            Ui.Button("Archive", () => Model.ArchiveProject(Project)).Id("project-archive", "Archive this project")));
        column.Children.Add(SettingsFrame.Row("Export this project", "One file with its tasks and designs.",
            Ui.Button("Export", () => _ = DataTransfer.ExportProject(shell, Project)).Id("project-export", "Export this project")));
        var delete = Ui.Button("Delete", () => _ = AskToDelete(project)).Id("project-delete", "Delete this project");
        ((TextBlock)delete.Content).Foreground = Ui.Late;
        column.Children.Add(SettingsFrame.Row("Delete this project", $"{Goes(project)} with it.", delete));
    }

    /// What is deleted with a project, archived items too.
    private string Goes(Project project)
    {
        var tasks = Model.TasksFor(project.Id).Count + Model.ArchivedTasks(project.Id).Count;
        var pages = Model.Canvases.Counts(project.Id).Canvases;
        return Day.Counted(tasks, "task") + (pages > 0 ? $" and {Day.Counted(pages, "design page")}" : "") + (tasks + pages == 1 ? " goes" : " go");
    }

    /// Asks for the project's key, since nothing brings a deleted project back.
    private async Task AskToDelete(Project project)
    {
        var answer = await Dialogs.DeleteProject(shell, project.Name, project.Key, Goes(project), "project-delete", canExport: true);
        if (answer == Dialogs.Deleting.Yes) Model.DeleteProject(project);
        if (answer != Dialogs.Deleting.ExportFirst) return;
        // The question is there again after the export.
        await DataTransfer.ExportProject(shell, project);
        if (Model.ProjectInSettings?.Id == project.Id) await AskToDelete(project);
    }

    // MARK: Rows and editors

    /// After a save: back to the row, or the editor again with the reason under its field.
    private void Saved(string id, string? refused, string focus)
    {
        if (refused is null)
        {
            StopEditing(focus);
            return;
        }
        errors[id] = refused;
        Redraw(id);
    }

    private static Border Line(FrameworkElement content) => new()
    {
        Child = content,
        Height = 44,
        BorderBrush = Ui.Line,
        BorderThickness = new Thickness(0, 0, 0, 1),
        Background = Ui.Transparent,
    };

    private Border Card(FrameworkElement content)
    {
        var card = Ui.Card(content, 12, 8);
        card.Margin = new Thickness(0, 6, 0, 6);
        if (fades) card.Loaded += (_, _) => Motion.Reveal(card, y: 0);
        return card;
    }
}
