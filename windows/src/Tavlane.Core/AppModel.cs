using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Tavlane.Core;


public sealed record Destination(string? ProjectId)
{
    public static readonly Destination Home = new((string?)null);
    public static Destination Project(string id) => new(id);
    public bool IsHome => ProjectId is null;
}

public enum ProjectTab { Overview, WorkItems, Modules, Labels, Canvas, Prototypes }

public static class ProjectTabs
{
    /// Labels has no row either: it opens the project's settings at its labels (OB-68), with the shortcut it always had.
    /// Canvas and Prototypes are one page, Design (OB-61): `Prototypes` is still a name for it, and has no row of its own.
    public static readonly ProjectTab[] All = { ProjectTab.Overview, ProjectTab.WorkItems, ProjectTab.Canvas, ProjectTab.Modules };

    /// The tabs by their Ctrl+number shortcut: a new tab takes the next free number, so the others keep theirs.
    private static readonly ProjectTab[] ShortcutOrder = { ProjectTab.Overview, ProjectTab.WorkItems, ProjectTab.Modules, ProjectTab.Labels, ProjectTab.Canvas, ProjectTab.Prototypes };

    /// The number of the tab's shortcut, from 1.
    public static int ShortcutNumber(this ProjectTab tab) => Array.IndexOf(ShortcutOrder, tab) + 1;

    public static string Title(this ProjectTab tab) => tab switch
    {
        ProjectTab.Overview => "Overview",
        ProjectTab.WorkItems => "Tasks",
        ProjectTab.Canvas or ProjectTab.Prototypes => "Design",
        ProjectTab.Modules => "Modules",
        _ => "Labels",
    };

}

/// The sections of a project's settings, in their order.
public enum ProjectSection { Details, Columns, Labels, Repository, Agents, Danger }

public static class ProjectSections
{
    public static string Title(this ProjectSection section) => section switch
    {
        ProjectSection.Columns => "Board columns",
        ProjectSection.Danger => "Archive or delete",
        _ => section.ToString(),
    };

    public static LineIcon Icon(this ProjectSection section) => section switch
    {
        ProjectSection.Details => LineIcon.Globe,
        ProjectSection.Columns => LineIcon.Columns,
        ProjectSection.Labels => LineIcon.Labels,
        ProjectSection.Repository => LineIcon.Folder,
        ProjectSection.Agents => LineIcon.Sparkle,
        _ => LineIcon.Archive,
    };

    /// What to tell an AI that works in the project, to paste into its AGENTS.md or CLAUDE.md.
    public static string Instructions(Project project) =>
        (string.IsNullOrWhiteSpace(project.Notes) ? "" : $"# {project.Name}\n\n{project.Notes.Trim()}\n\n") + $"""
        # Tasks

        The tasks of {project.Name} are in Tavlane, project `{project.Key}`. Use the `tavlane` command or its MCP server.

        - `tavlane tasks {project.Key}` lists the open tasks, `tavlane show {project.Key}-1` one of them with its notes.
        - Before you start: `tavlane claim {project.Key}-1 --agent <your name>`, or `tavlane claim {project.Key} --agent <your name>` for the next one. Keep the claim key it answers with.
        - Say what you did with `tavlane edit {project.Key}-1 --append-notes "…"`, and finish with `tavlane done {project.Key}-1`.
        - `tavlane handoff {project.Key}` gives the project's brief, `tavlane help` every command.
        """;
}

public sealed record PinnedItem(Pin Pin, TaskItem? Task, Module? Module);

/// A design page or a prototype in the sidebar; `Id` is its name for people (`WEB-C1`), `Key` what the setting holds.
public sealed record PinnedDesign(string Key, string Id, string Name, bool IsPage, Action Open);

/// A filter in use on Work Items, as its chip shows it: "Priority: Urgent", and `Remove` takes it off.
public sealed record ActiveFilter(string Id, string Kind, string Title, Action Remove);

public enum Presentation
{
    Search, NewTask, ThemeEditor, IconEditor,
    LaneRename, LaneDeletion, TaskDeletion, ModuleEditor, NewModule, ProjectList,
}

public interface IPager
{
    void Show(string id, AppModel model);
    void FinishPending(AppModel model);
    void Hold(string? id);
    string? CurrentId(AppModel model);
}

public sealed class InstantPager : IPager
{
    private string? anchor;
    public void Show(string id, AppModel model)
    {
        anchor = null;
        model.LandPager(id);
    }
    public void FinishPending(AppModel model) { }
    public void Hold(string? id) => anchor = id;
    public string? CurrentId(AppModel model) => anchor ?? model.SpaceId;
}

public sealed partial class AppModel : INotifyPropertyChanged
{
    public const string DraftId = "new-project";

    public ProjectStore Store { get; }
    public string StorePath { get; }
    public AppSettings Settings { get; }
    public IPager Pager { get; set; } = new InstantPager();

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Reloaded;
    /// <summary>The toasts the window shows in its corner, one at a time.</summary>
    public ToastQueue Toasts { get; } = new();

    public IReadOnlyList<Project> Projects { get; private set; } = Array.Empty<Project>();
    public IReadOnlyList<Lane> Lanes { get; private set; } = Array.Empty<Lane>();
    public IReadOnlyList<TaskLabel> Labels { get; private set; } = Array.Empty<TaskLabel>();
    public IReadOnlyList<Module> Modules { get; private set; } = Array.Empty<Module>();
    public IReadOnlyList<TaskItem> Tasks { get; private set; } = Array.Empty<TaskItem>();
    private Dictionary<string, List<TaskItem>> tasksByLane = new();
    private Dictionary<string, List<TaskItem>> tasksByProject = new();
    private Dictionary<string, Project> projectsById = new(StringComparer.Ordinal);
    private Dictionary<string, TaskLabel> labelsById = new(StringComparer.Ordinal);
    private Dictionary<string, Module> modulesById = new(StringComparer.Ordinal);
    private Dictionary<string, IReadOnlyList<TaskLabel>> cachedLabelsByProject = new(StringComparer.Ordinal);
    private Dictionary<string, IReadOnlyList<Module>> cachedModulesByProject = new(StringComparer.Ordinal);
    private Dictionary<string, List<Pin>> pinsByProject = new();
    private HashSet<string> blockedTaskIds = new();
    private string? lastSpaceId;
    private long seenDataVersion;

    public AppModel(ProjectStore store, string storePath, AppSettings settings)
    {
        Store = store;
        StorePath = storePath;
        Settings = settings;
        settings.Changed += key => { if (key == SettingKey.DoneDisplay) ForgetDoneFolds(); };
        Reloaded += () => (home, repository) = (null, null);
        Canvases = new CanvasModel(this);
        Projects = Attempt(() => store.Projects(false)) ?? new List<Project>();
        IndexProjects();
        var last = settings.String(SettingKey.LastProjectId);
        lastSpaceId = last.Length > 0 ? last : null;
        if (settings.Choice(SettingKey.LaunchPage, LaunchPage.LastProject) == LaunchPage.LastProject
            && lastSpaceId is { } id && projectsById.ContainsKey(id))
        {
            destination = Destination.Project(id);
        }
        ReloadPins();
        BindBoardProject();
        if (destination.IsHome && SavedHome() is { } saved)
        {
            (home, homeDay, IsStarting) = (saved, Day.Today, true);
        }
        else
        {
            ReloadTasks();
        }
        seenDataVersion = Attempt(() => store.DataVersion());
    }

    private void IndexProjects() =>
        projectsById = Projects.ToDictionary(project => project.Id, StringComparer.Ordinal);

    private void BindBoardProject() => Settings.UseBoardProject(SpaceId);

    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));


    private Destination destination = Destination.Home;
    public Destination Destination
    {
        get => destination;
        set
        {
            CloseInsights();
            if (!Set(ref destination, value)) return;
            OpenPrototypeId = null;
            SelectedTaskId = null;
            AddingTaskInLaneId = null;
            ClearFilters();
            if (value.ProjectId is { } id)
            {
                Settings.Set(SettingKey.LastProjectId, id);
                lastSpaceId = id;
                if (ProjectWithId(id) is { } opened) Opened("project", id, opened.Key, id, opened.Name);
            }
            BindBoardProject();
            ReloadTasks();
        }
    }

    private ProjectTab projectTab = ProjectTab.WorkItems;
    public ProjectTab ProjectTab
    {
        get => projectTab;
        set
        {
            CloseInsights();
            if (value == ProjectTab.Labels)
            {
                if (SelectedProject is { } project) OpenProjectSettings(project, ProjectSection.Labels);
                return;
            }
            // Design is the canvas; the viewer of a prototype is over it until Design is asked for again.
            if (value == ProjectTab.Prototypes) value = ProjectTab.Canvas;
            if (value == ProjectTab.Canvas) OpenPrototypeId = null;
            if (!Set(ref projectTab, value)) return;
            OpenPrototypeId = null;
            SelectedTaskId = null;
            AddingTaskInLaneId = null;
        }
    }

    /// The page (canvas) that Design shows (`WEB-C1`); null until one is chosen (`CanvasModel.Enter`), or when the project has none.
    private string? openCanvasId;
    public string? OpenCanvasId
    {
        get => openCanvasId;
        set
        {
            if (Set(ref openCanvasId, value) && value is not null && SelectedProject is { } project && Canvases.List(project).FirstOrDefault(page => page.Id == value) is { } opened)
                Opened("canvas", opened.Id, opened.Id, project.Id, opened.Name);
        }
    }
    /// The canvases' lists, counts, and the open canvas's document (Canvas.cs).
    public CanvasModel Canvases { get; }

    private string? selectedTaskId;
    public string? SelectedTaskId
    {
        get => selectedTaskId;
        set
        {
            if (!Set(ref selectedTaskId, value)) return;
            // Nothing selected (another page, or the task is gone): its full page closes with it.
            if (value is null) showsTaskPage = false;
            else CloseInsights();
            if (RenamingTaskId is not null && RenamingTaskId != value) RenamingTaskId = null;
            if (SelectedTask is { } opened) Opened("task", opened.Id, Identifier(opened), opened.ProjectId, opened.Title);
            Changed(nameof(SelectedTask));
            Changed(nameof(ShowsInspector));
        }
    }

    private string? renamingTaskId;
    public string? RenamingTaskId { get => renamingTaskId; set => Set(ref renamingTaskId, value); }

    private string? addingTaskInLaneId;
    public string? AddingTaskInLaneId { get => addingTaskInLaneId; set => Set(ref addingTaskInLaneId, value); }

    private bool isDragging;
    public bool IsDragging { get => isDragging; set => Set(ref isDragging, value); }

    private bool isSidebarVisible = true;
    public bool IsSidebarVisible { get => isSidebarVisible; set => Set(ref isSidebarVisible, value); }

    public void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    public bool ShowsPageFrame
    {
        get => Settings.Bool(SettingKey.PageFrame);
        set
        {
            Settings.Set(SettingKey.PageFrame, value);
            Changed(nameof(ShowsPageFrame));
        }
    }

    public Project? SelectedProject => destination.ProjectId is { } id && projectsById.TryGetValue(id, out var project) ? project : null;

    public string? SpaceId
    {
        get
        {
            if (destination.ProjectId is { } id) return id;
            if (lastSpaceId is { } last && projectsById.ContainsKey(last)) return last;
            return Projects.FirstOrDefault()?.Id;
        }
    }

    public Project? SpaceProject => SpaceId is { } id ? ProjectWithId(id) : null;

    public bool ShowsInspector => !showsSettings && !showsArchive && projectDraft is null && projectSettingsId is null && !showsTaskPage && !destination.IsHome && projectTab is ProjectTab.WorkItems or ProjectTab.Modules or ProjectTab.Overview && SelectedTask is not null;

    /// The selected task shows as a page of its own, in place of the Tasks page under it (OB-56).
    private bool showsTaskPage;
    private string? selectedBeforeTaskPage;
    /// The page a task's full page was opened from, which Back returns to.
    private (Destination Destination, ProjectTab Tab) beforeTaskPage;
    /// Its name, as the Back button says it: Tasks, Home, Overview.
    public string BeforeTaskPage => beforeTaskPage.Destination.IsHome ? "Home" : beforeTaskPage.Tab.Title();
    private List<string> taskPageList = new();
    public bool ShowsTaskPage => showsTaskPage && !destination.IsHome && projectTab == ProjectTab.WorkItems && SelectedTask is not null;

    /// Opens a task as a page of its own. `CloseTaskPage` goes back to the page under it as it was.
    public void OpenTaskPage(TaskItem task)
    {
        CloseSettings();
        CancelNewProject();
        if (!showsTaskPage) (beforeTaskPage, selectedBeforeTaskPage) = ((destination, projectTab), selectedTaskId);
        if (destination.ProjectId != task.ProjectId || projectTab != ProjectTab.WorkItems)
        {
            Destination = Destination.Project(task.ProjectId);
            ProjectTab = ProjectTab.WorkItems;
        }
        // What Ctrl+Up and Ctrl+Down step through: the tasks as the page under this one had them loaded.
        if (!showsTaskPage) taskPageList = Lanes.SelectMany(lane => VisibleTasks(lane)).Select(item => item.Id).ToList();
        showsTaskPage = true;
        SelectedTaskId = task.Id;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsTaskPage));
    }

    public void CloseTaskPage()
    {
        if (!showsTaskPage) return;
        showsTaskPage = false;
        var back = selectedBeforeTaskPage;
        selectedBeforeTaskPage = null;
        var (from, tab) = beforeTaskPage;
        if (from.ProjectId is not { } id || projectsById.ContainsKey(id))
        {
            Destination = from;
            ProjectTab = tab;
        }
        SelectedTaskId = back is not null && Tasks.Any(task => task.Id == back) ? back : null;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsTaskPage));
    }

    /// The task before (-1) or after (1) the open one in the list its page was opened from.
    public void StepTaskPage(int by)
    {
        if (!showsTaskPage || selectedTaskId is null) return;
        var at = taskPageList.IndexOf(selectedTaskId);
        for (var index = at + by; at >= 0 && index >= 0 && index < taskPageList.Count; index += by)
        {
            var id = taskPageList[index];
            if (Tasks.All(task => task.Id != id)) continue;
            SelectedTaskId = id;
            Changed(nameof(ShowsTaskPage));
            return;
        }
    }

    public TaskItem? SelectedTask => selectedTaskId is null ? null : Tasks.FirstOrDefault(task => task.Id == selectedTaskId);

    public Lane? BacklogLane => Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Backlog);

    public List<Lane> BoardLanes => Lanes.Where(lane => lane.Status != TaskStatus.Backlog).ToList();

    public IReadOnlyList<TaskItem> TasksIn(Lane lane) =>
        tasksByLane.TryGetValue(lane.Id, out var tasks) ? tasks : Array.Empty<TaskItem>();

    public List<TaskItem> VisibleTasks(Lane lane, long? doneCutoff = null) =>
        TasksIn(lane).Where(task =>
        {
            if (!MatchesFilters(task)) return false;
            // Asked for by status (a number of the Insights page), done items all show, old ones too.
            if (StatusFilter.Contains(TaskStatus.Done) || LaneFilter.Contains(lane.Id)) return true;
            if (lane.Status != TaskStatus.Done || doneCutoff is not { } cutoff || task.CompletedAt is not { } completed) return true;
            return completed >= cutoff;
        }).ToList();

    public Project? ProjectOf(TaskItem task) => projectsById.TryGetValue(task.ProjectId, out var project) ? project : null;

    public Project? ProjectWithId(string id) => id == DraftId ? ProjectDraft : projectsById.TryGetValue(id, out var project) ? project : null;

    public string Identifier(TaskItem task) => $"{ProjectOf(task)?.Key ?? ""}-{task.Number}";

    private readonly Dictionary<string, AgentProvider> providers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whose agent an actor name from History is. The core's table decides; the answer is kept,
    /// since every card asks.
    /// </summary>
    public AgentProvider ProviderOf(string actor)
    {
        actor = actor.Trim();
        if (!providers.TryGetValue(actor, out var provider))
        {
            providers[actor] = provider = Attempt(() => Store.AgentProvider(actor)) ?? new AgentProvider();
        }
        return provider;
    }

    /// <summary>
    /// An actor as people read it: "You", "Command line", "Claude · claude-code", or the agent's
    /// own name when no provider is known for it.
    /// </summary>
    public string ActorTitle(string actor)
    {
        var provider = ProviderOf(actor);
        if (provider.Id is "you" or "cli") return provider.Name;
        actor = actor.Trim();
        if (provider.Id == "agent") return actor;
        return string.Equals(provider.Name, actor, StringComparison.OrdinalIgnoreCase) ? provider.Name : $"{provider.Name} · {actor}";
    }

    public IReadOnlyList<Lane> LanesFor(string projectId) =>
        projectId == SelectedProject?.Id ? Lanes : Attempt(() => Store.Lanes(projectId)) ?? new List<Lane>();

    public IReadOnlyList<TaskLabel> LabelsFor(string projectId)
    {
        if (projectId == SelectedProject?.Id) return Labels;
        if (cachedLabelsByProject.TryGetValue(projectId, out var cached)) return cached;
        var loaded = (IReadOnlyList<TaskLabel>)(Attempt(() => Store.Labels(projectId)) ?? new List<TaskLabel>());
        cachedLabelsByProject[projectId] = loaded;
        return loaded;
    }

    public IReadOnlyList<TaskItem> TasksFor(string projectId)
    {
        if (projectId == SelectedProject?.Id) return Tasks;
        if (destination.IsHome) return tasksByProject.TryGetValue(projectId, out var homeTasks) ? homeTasks : Array.Empty<TaskItem>();
        return Attempt(() => Store.Tasks(projectId)) ?? new List<TaskItem>();
    }

    public IReadOnlyList<Module> ModulesFor(string projectId)
    {
        if (projectId == SelectedProject?.Id) return Modules;
        if (cachedModulesByProject.TryGetValue(projectId, out var cached)) return cached;
        var loaded = (IReadOnlyList<Module>)(Attempt(() => Store.Modules(projectId)) ?? new List<Module>());
        cachedModulesByProject[projectId] = loaded;
        return loaded;
    }

    public List<TaskLabel> LabelsOf(TaskItem task)
    {
        if (task.LabelIds.Count == 0) return new List<TaskLabel>(0);
        if (task.ProjectId == SelectedProject?.Id)
        {
            var found = new List<TaskLabel>(task.LabelIds.Count);
            foreach (var id in task.LabelIds)
            {
                if (labelsById.TryGetValue(id, out var label)) found.Add(label);
            }
            return found;
        }
        var available = LabelsFor(task.ProjectId);
        return task.LabelIds.Select(id => available.FirstOrDefault(label => label.Id == id)).OfType<TaskLabel>().ToList();
    }

    public Module? ModuleOf(TaskItem task)
    {
        if (task.ModuleId is not { } id) return null;
        if (task.ProjectId == SelectedProject?.Id) return modulesById.TryGetValue(id, out var module) ? module : null;
        return ModulesFor(task.ProjectId).FirstOrDefault(module => module.Id == id);
    }

    public List<TaskItem> TasksWithLabel(TaskLabel label) => Tasks.Where(task => task.LabelIds.Contains(label.Id)).ToList();

    public List<TaskItem> TasksInModule(Module module) => Tasks.Where(task => task.ModuleId == module.Id).ToList();

    public List<TaskChange> History(TaskItem task)
    {
        try { return Store.TaskHistory(task.Id); }
        catch (CoreException) { return new List<TaskChange>(); }
    }

    /// Sets a field back to the value a History entry set, as a new edit.
    /// What Restore on a History entry sets the field back to: the value it had before that entry.
    /// The core sets back what an entry set, so this is the entry before it of the same field. A text
    /// has its older value in the entry itself. Null when there is nothing to set back.
    public Action? RestoreOf(TaskItem task, TaskChange change, IReadOnlyList<TaskChange> history)
    {
        var field = history.Where(other => other.Field == change.Field).OrderByDescending(other => other.Seq).ToList();
        if (change.Seq <= 0 || field.Count == 0) return null;
        void Undo()
        {
            Attempt(() => Store.RestoreChange($"t{field[0].Seq}"));
            ReloadTasks();
        }
        Action? set = null;
        if (change.Field is "title" or "notes" or "how to test")
        {
            var now = change.Field switch { "title" => task.Title, "notes" => task.Notes, _ => task.HowToTest };
            if (now == change.OldValue || (change.Field == "title" && change.OldValue.Length == 0)) return null;
            set = () => Save(change.Field switch
            {
                "title" => task with { Title = change.OldValue },
                "notes" => task with { Notes = change.OldValue },
                _ => task with { HowToTest = change.OldValue },
            });
        }
        else if (change.Field is "status" or "type" or "priority" or "due date" or "start date" or "module" or "labels")
        {
            if (field.FirstOrDefault(other => other.Seq < change.Seq) is not { } before || before.NewValue == field[0].NewValue) return null;
            set = () =>
            {
                Attempt(() => Store.RestoreChange($"t{before.Seq}"));
                ReloadTasks();
            };
        }
        if (set is null) return null;
        var name = change.Field == "notes" ? "description" : change.Field;
        return () =>
        {
            set();
            Happened("change-restored", $"The older {name} {(change.Field == "labels" ? "are" : "is")} back", Undo);
        };
    }

    public bool IsBlocked(string taskId) => blockedTaskIds.Contains(taskId);

    public List<ItemLink> LinksFor(string taskId)
    {
        try { return Store.ItemLinks(taskId); }
        catch (CoreException) { return new List<ItemLink>(); }
    }

    public TaskItem? FindTaskById(string taskId)
    {
        if (Tasks.FirstOrDefault(task => task.Id == taskId) is { } current) return current;
        foreach (var project in Projects)
        {
            var found = (Attempt(() => Store.Tasks(project.Id)) ?? new List<TaskItem>())
                .Concat(Attempt(() => Store.ArchivedTasks(project.Id)) ?? new List<TaskItem>())
                .FirstOrDefault(task => task.Id == taskId);
            if (found is not null) return found;
        }
        return null;
    }

    /// Links a task as a person does it: `says` is the message, whose Undo takes the link away.
    public void Link(string sourceItemId, LinkKind kind, string? targetItemId, string? targetRef, string says)
    {
        if (Attempt(() => Store.CreateItemLink(sourceItemId, kind, targetItemId, targetRef)) is not { } link) return;
        ReloadTasks();
        Happened("link-added", says, () =>
        {
            Attempt(() => Store.DeleteItemLink(link.Id));
            ReloadTasks();
        });
    }

    public void DeleteItemLink(ItemLink link)
    {
        if (!Attempt(() => Store.DeleteItemLink(link.Id))) return;
        ReloadTasks();
        Happened("link-removed", "Link removed", () =>
        {
            Attempt(() => Store.CreateItemLink(link.SourceItem, link.Kind, link.TargetItem, link.TargetRef));
            ReloadTasks();
        });
    }


    public IReadOnlyList<Pin> PinsFor(string projectId) =>
        pinsByProject.TryGetValue(projectId, out var pins) ? pins : Array.Empty<Pin>();

    public void PinItem(PinKind kind, string itemId)
    {
        Attempt(() => Store.PinItem(kind, itemId));
        ReloadPins();
    }

    public void Unpin(PinKind kind, string itemId)
    {
        Attempt(() => Store.UnpinItem(kind, itemId));
        ReloadPins();
    }

    public void MovePin(string pinId, int index)
    {
        Attempt(() => Store.MovePin(pinId, Math.Max(0, index)));
        ReloadPins();
    }

    public bool IsPinned(PinKind kind, string itemId, string projectId) =>
        PinsFor(projectId).Any(pin => pin.Kind == kind && pin.ItemId == itemId);

    public List<PinnedItem> PinnedItems(string projectId)
    {
        var pins = PinsFor(projectId);
        if (pins.Count == 0) return new List<PinnedItem>();
        var tasks = pins.Any(pin => pin.Kind == PinKind.Task) ? TasksFor(projectId) : Array.Empty<TaskItem>();
        var modules = ModulesFor(projectId);
        var items = new List<PinnedItem>();
        foreach (var pin in pins)
        {
            if (pin.Kind == PinKind.Task && tasks.FirstOrDefault(task => task.Id == pin.ItemId) is { } task) items.Add(new PinnedItem(pin, task, null));
            if (pin.Kind == PinKind.Module && modules.FirstOrDefault(module => module.Id == pin.ItemId) is { } module) items.Add(new PinnedItem(pin, null, module));
        }
        return items;
    }

    public static string DesignKey(CanvasInfo page, string projectId) => $"{projectId}/{page.Id[(page.Id.LastIndexOf('-') + 1)..]}";
    public static string DesignKey(Prototype prototype) => $"{prototype.ProjectId}/P{prototype.Number}";

    private List<string> DesignPins() => Settings.String(SettingKey.PinnedDesigns).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    public bool IsDesignPinned(string key) => DesignPins().Contains(key);

    public void PinDesign(string key, bool pinned)
    {
        var pins = DesignPins();
        pins.Remove(key);
        if (pinned) pins.Add(key);
        Settings.Set(SettingKey.PinnedDesigns, string.Join(',', pins));
        Reloaded?.Invoke();
    }

    /// The project's pinned pages and prototypes in the order they were pinned. Archived ones wait, unseen, until they are back.
    public List<PinnedDesign> PinnedDesigns(string projectId)
    {
        var found = new List<PinnedDesign>();
        foreach (var key in DesignPins().Where(pin => pin.StartsWith(projectId + "/", StringComparison.Ordinal)))
        {
            if (key[projectId.Length + 1] == 'P')
            {
                if (PrototypesOf(projectId).FirstOrDefault(item => DesignKey(item) == key) is { } prototype)
                    found.Add(new PinnedDesign(key, Identifier(prototype), prototype.Name, false, () => ShowPrototype(prototype)));
            }
            else if (ProjectWithId(projectId) is { } project && Canvases.List(project).FirstOrDefault(item => DesignKey(item, projectId) == key) is { } page)
                found.Add(new PinnedDesign(key, page.Id, page.Name, true, () => Canvases.Show(new CanvasInfo { Id = page.Id, ProjectId = projectId })));
        }
        return found;
    }

    public void ReloadPins()
    {
        var loaded = new Dictionary<string, List<Pin>>();
        foreach (var project in Projects)
        {
            List<Pin> pins;
            try { pins = Store.Pins(project.Id); }
            catch (CoreException) { pins = new List<Pin>(); }
            if (pins.Count > 0) loaded[project.Id] = pins;
        }
        pinsByProject = loaded;
        Reloaded?.Invoke();
    }


    public void Reload()
    {
        // A store that can't be read leaves on screen what is there, and what is typed into it.
        if (Attempt(() => Store.Projects(false)) is not { } read) return;
        // The theme panel is open: what it shows isn't saved yet, and an agent's edit must not take it back.
        if (previewed is { } theme && read.FindIndex(project => project.Id == theme.Id) is var at and >= 0)
        {
            read[at] = read[at] with
            {
                Color = theme.Color, ThemeColors = theme.ThemeColors, ThemeMode = theme.ThemeMode,
                ThemeIntensity = theme.ThemeIntensity, ThemeGrain = theme.ThemeGrain,
            };
        }
        Projects = read;
        IndexProjects();
        cachedLabelsByProject.Clear();
        cachedModulesByProject.Clear();
        Changed(nameof(Projects));
        ReloadPins();
        if (destination.ProjectId is { } id && !projectsById.ContainsKey(id))
        {
            Destination = Destination.Home;
        }
        BindBoardProject();
        ReloadTasks();
    }

    /// The project whose lanes and tasks are loaded.
    private string? loadedFor;

    public void ReloadTasks()
    {
        IsStarting = false;
        cachedLabelsByProject.Clear();
        cachedModulesByProject.Clear();
        if (destination.ProjectId is { } id)
        {
            var read = Attempt(() => (Lanes: Store.Lanes(id), Labels: Store.Labels(id), Modules: Store.Modules(id), Tasks: Store.Tasks(id)));
            if (read.Tasks is null && loadedFor == id) return;
            (Lanes, Labels, Modules, Tasks) = (read.Lanes ?? [], read.Labels ?? [], read.Modules ?? [], read.Tasks ?? []);
            loadedFor = id;
            tasksByProject = new();
        }
        else
        {
            loadedFor = null;
            Lanes = Array.Empty<Lane>();
            Labels = Array.Empty<TaskLabel>();
            Modules = Array.Empty<Module>();
            var byProject = new Dictionary<string, List<TaskItem>>(Projects.Count, StringComparer.Ordinal);
            var all = new List<TaskItem>();
            foreach (var project in Projects)
            {
                var list = Attempt(() => Store.Tasks(project.Id)) ?? tasksByProject.GetValueOrDefault(project.Id) ?? new List<TaskItem>();
                byProject[project.Id] = list;
                all.AddRange(list);
            }
            tasksByProject = byProject;
            Tasks = all;
        }
        labelsById = Labels.ToDictionary(label => label.Id, StringComparer.Ordinal);
        modulesById = Modules.ToDictionary(module => module.Id, StringComparer.Ordinal);
        LabelFilter = LabelFilter.Where(labelId => labelsById.ContainsKey(labelId)).ToHashSet();
        if (ModuleFilter is { Length: > 0 } module && !modulesById.ContainsKey(module)) ModuleFilter = null;
        if (LaneFilter.Any(id => Lanes.All(lane => lane.Id != id))) LaneFilter = LaneFilter.Where(id => Lanes.Any(lane => lane.Id == id)).ToHashSet();
        tasksByLane = Tasks.GroupBy(task => task.LaneId).ToDictionary(group => group.Key, group => group.ToList());
        blockedTaskIds = (Attempt(() => Store.BlockedTaskIds(destination.ProjectId)) ?? new List<string>()).ToHashSet();
        if (selectedTaskId is { } selected && Tasks.All(task => task.Id != selected)) SelectedTaskId = null;
        ReloadPrototypes();
        Changed(nameof(Tasks));
        Changed(nameof(SelectedTask));
        Changed(nameof(ShowsInspector));
        Reloaded?.Invoke();
    }

    public bool PollOutsideChanges()
    {
        long version;
        try { version = Store.DataVersion(); }
        catch (CoreException) { return false; }
        if (version == seenDataVersion) return false;
        if (IsDragging || RenamingTaskId is not null) return false;
        seenDataVersion = version;
        var before = Tasks;
        Reload();
        SayFinished(before);
        return true;
    }

    private (string ProjectId, string? Path)? repository;

    /// <summary>The project's linked folder, read once until the store's data is loaded again.</summary>
    public string? RepositoryOf(string projectId)
    {
        if (repository is { } kept && kept.ProjectId == projectId) return kept.Path;
        string? path = null;
        try { path = Store.ProjectRepository(projectId); }
        catch (CoreException) { }
        repository = (projectId, path);
        return path;
    }

    /// Links a folder, or unlinks it with null. False when the core refuses it (it isn't a Git repository).
    public bool SetRepository(string projectId, string? path)
    {
        if (LinkRepository(projectId, path) is not { } refused) return true;
        ErrorMessage = refused;
        return false;
    }

    /// The same, answering with why it was refused, to say beside the button.
    public string? LinkRepository(string projectId, string? path)
    {
        var before = RepositoryOf(projectId);
        var refused = Refusal(() => Store.SetProjectRepository(projectId, path));
        repository = null;
        Changed(nameof(Projects));
        if (refused is not null) return refused;
        if (path is not null) UsedFolder(path);
        if (path is not null) Toasts.Show(new Toast { Id = "repository-linked", Title = $"{ProjectOverview.ShortPath(path)} is linked" });
        else if (before is not null) Happened("repository-unlinked", "Folder unlinked. The files stay.", () => SetRepository(projectId, before));
        return null;
    }

    private HomeData? home;
    private string homeDay = "";

    /// <summary>
    /// What Home shows, from the core's one call. Kept until the store's data is loaded again
    /// (<see cref="Reloaded"/>) or the day changes, so drawing Home again reads nothing.
    /// </summary>
    public HomeData Home
    {
        get
        {
            if (home is null || homeDay != Day.Today)
            {
                homeDay = Day.Today;
                home = Attempt(() => Store.Home(homeDay, new DateTimeOffset(Day.Now().Date).ToUnixTimeMilliseconds())) ?? new HomeData();
            }
            return home;
        }
    }

    /// <summary>
    /// The app opened on Home with the answer of last time (OB-64), so its first frame waits for no
    /// task to be read; <see cref="FinishStarting"/> reads them once that frame is on screen.
    /// </summary>
    public bool IsStarting { get; private set; }

    public void FinishStarting()
    {
        if (IsStarting) ReloadTasks();
    }

    private string HomeFile => Path.ChangeExtension(StorePath, ".home.json");

    /// Keeps Home's answer for the next start, when that start opens on Home. A file that can't be
    /// written or read only means the next Home is read from the store before it is drawn.
    public void SaveHome()
    {
        if (Settings.Choice(SettingKey.LaunchPage, LaunchPage.LastProject) != LaunchPage.Home && Settings.String(SettingKey.LastProjectId).Length > 0) return;
        try { File.WriteAllText(HomeFile, Json.Write(Home)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private HomeData? SavedHome()
    {
        try { return File.Exists(HomeFile) ? Json.Read<HomeData>(File.ReadAllText(HomeFile)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or CoreException) { return null; }
    }

    /// Opens what a row of Home's Since yesterday is about.
    public void Open(HomeRecent item)
    {
        if (item.Task is { } task) OpenTaskPage(task);
        else if (item.Kind == HomeKind.Prototype) ShowPrototype(new Prototype { Id = item.Id, ProjectId = item.ProjectId });
        // The page is known by its key everywhere in the app (`OpenCanvasId`).
        else Canvases.Show(new CanvasInfo { Id = item.Key, ProjectId = item.ProjectId });
    }

    public void Open(TaskItem task)
    {
        Destination = Destination.Project(task.ProjectId);
        ProjectTab = ProjectTab.WorkItems;
        ClearFilters();
        SelectedTaskId = task.Id;
    }


    private HashSet<Priority> priorityFilter = new();
    public HashSet<Priority> PriorityFilter { get => priorityFilter; set { priorityFilter = value; FiltersChanged(); } }
    private HashSet<string> labelFilter = new();
    public HashSet<string> LabelFilter { get => labelFilter; set { labelFilter = value; FiltersChanged(); } }
    private HashSet<TaskKind> kindFilter = new();
    public HashSet<TaskKind> KindFilter { get => kindFilter; set { kindFilter = value; FiltersChanged(); } }
    private string? moduleFilter;
    /// The id of the one module to show; empty is the tasks without a module.
    public string? ModuleFilter { get => moduleFilter; set { moduleFilter = value; FiltersChanged(); } }
    private HashSet<TaskStatus> statusFilter = new();
    public HashSet<TaskStatus> StatusFilter { get => statusFilter; set { statusFilter = value; FiltersChanged(); } }
    private bool overdueFilter;
    /// Only open items whose due date has passed.
    public bool OverdueFilter { get => overdueFilter; set { overdueFilter = value; FiltersChanged(); } }
    private HashSet<string> laneFilter = new();
    /// Only the items of one lane: what a click on a lane in the sidebar shows.
    public HashSet<string> LaneFilter { get => laneFilter; set { laneFilter = value; FiltersChanged(); } }

    private string textFilter = "";
    private string[] textWords = [];
    /// Only the tasks that have every one of these words somewhere, as Ctrl K finds them: its Show all tasks.
    public string TextFilter
    {
        get => textFilter;
        set
        {
            SetText(value);
            FiltersChanged();
        }
    }

    private void SetText(string value)
    {
        textFilter = value.Trim();
        textWords = textFilter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// Whether a task has a word outside its title and id: in its notes, a label, or its module's name.
    internal bool Mentions(TaskItem task, string word, bool notes = true) =>
        task.LabelIds.Any(id => labelsById.TryGetValue(id, out var label) && label.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
        || (task.ModuleId is { } moduleId && modulesById.TryGetValue(moduleId, out var module) && module.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
        || (notes && task.Notes.Contains(word, StringComparison.OrdinalIgnoreCase));

    private void FiltersChanged()
    {
        Changed(nameof(HasActiveFilters));
        Changed("Filters");
    }

    public bool HasActiveFilters =>
        PriorityFilter.Count > 0 || LabelFilter.Count > 0 || KindFilter.Count > 0 || ModuleFilter is not null || StatusFilter.Count > 0 || OverdueFilter || LaneFilter.Count > 0 || TextFilter.Length > 0;

    /// The lanes folded in the List and Kanban views, kept per project (`foldedLanes`, lane ids
    /// with commas between). A Done lane starts as the Done lanes setting says and then folds on
    /// its own; one that was opened is kept as its id with a `-` in front.
    public bool IsLaneFolded(Lane lane)
    {
        var ids = FoldedLaneIds();
        return ids.Contains(lane.Id) || (lane.Status == TaskStatus.Done && !ids.Contains("-" + lane.Id) && DoneDisplayNow == DoneDisplay.Collapsed);
    }

    public void SetLaneFolded(Lane lane, bool folded)
    {
        // Hidden lanes come back open.
        if (lane.Status == TaskStatus.Done && DoneDisplayNow == DoneDisplay.Hidden) Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Expanded);
        if (IsLaneFolded(lane) == folded) return;
        var ids = FoldedLaneIds();
        ids.Remove(lane.Id);
        ids.Remove("-" + lane.Id);
        if (folded) ids.Add(lane.Id);
        else if (lane.Status == TaskStatus.Done) ids.Add("-" + lane.Id);
        // Lanes that were deleted drop out here, so the setting doesn't grow.
        if (lane.ProjectId == SelectedProject?.Id) ids.IntersectWith(Lanes.SelectMany(item => new[] { item.Id, "-" + item.Id }));
        SaveFoldedLanes(ids);
    }

    /// Whether one of the project's Done lanes stands open.
    public bool IsDoneOpen => DoneDisplayNow != DoneDisplay.Hidden && Lanes.Any(lane => lane.Status == TaskStatus.Done && !IsLaneFolded(lane));

    /// Folds or opens every Done lane.
    public void SetDoneFolded(bool folded)
    {
        ForgetDoneFolds();
        Settings.Set(SettingKey.DoneDisplay, folded ? DoneDisplay.Collapsed : DoneDisplay.Expanded);
    }

    /// The Done lanes setting was chosen again, so it counts for every Done lane.
    private void ForgetDoneFolds()
    {
        var ids = FoldedLaneIds();
        if (ids.RemoveWhere(id => Lanes.Any(lane => lane.Status == TaskStatus.Done && lane.Id == id.TrimStart('-'))) > 0) SaveFoldedLanes(ids);
    }

    private DoneDisplay DoneDisplayNow => Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed);

    private void SaveFoldedLanes(HashSet<string> ids) =>
        Settings.Set(SettingKey.FoldedLanes, string.Join(",", ids.Order(StringComparer.Ordinal)));

    private HashSet<string> FoldedLaneIds() =>
        Settings.String(SettingKey.FoldedLanes).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    /// What the Work Items count chip shows: the items the view shows, with the filters on. Kanban
    /// and List leave out what Display hides there (the Done lane when hidden, done items older
    /// than the done window, the Kanban's backlog column); a folded or collapsed lane still counts,
    /// its band shows the number. Calendar, Spreadsheet, and Gantt show every item that passes the
    /// filters, done ones too. Archived items are never loaded, so they are never counted.
    public int ShownTaskCount(WorkLayout layout)
    {
        if (layout is not (WorkLayout.Kanban or WorkLayout.List)) return Tasks.Count(MatchesFilters);
        IEnumerable<Lane> lanes = layout == WorkLayout.Kanban && !Settings.Bool(SettingKey.ShowBacklogColumn) ? BoardLanes : Lanes;
        if (Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed) == DoneDisplay.Hidden) lanes = lanes.Where(lane => lane.Status != TaskStatus.Done);
        var cutoff = Settings.Choice(SettingKey.DoneWindow, DoneWindow.Month).CutoffMillis();
        return lanes.Sum(lane => VisibleTasks(lane, cutoff).Count);
    }

    /// The project's open items that pass the filters, for the count chip's tooltip.
    public int OpenTaskCount => Tasks.Count(task => task.Status != TaskStatus.Done && MatchesFilters(task));

    /// One entry per filter in use, in the order the Filters menu lists them, each with what takes it off.
    public List<ActiveFilter> ActiveFilters()
    {
        var filters = new List<ActiveFilter>();
        if (TextFilter.Length > 0) filters.Add(new ActiveFilter("text", "Text", TextFilter, () => TextFilter = ""));
        foreach (var lane in Lanes.Where(lane => LaneFilter.Contains(lane.Id)))
            filters.Add(new ActiveFilter($"lane-{lane.Name}", "Status", lane.Name, () => LaneFilter = LaneFilter.Where(id => id != lane.Id).ToHashSet()));
        foreach (var status in Names.Statuses.Where(StatusFilter.Contains))
            filters.Add(new ActiveFilter($"status-{AppSettings.RawValue(status)}", "Status", status.Title(), () => StatusFilter = StatusFilter.Where(value => value != status).ToHashSet()));
        if (OverdueFilter) filters.Add(new ActiveFilter("overdue", "Due", "Overdue", () => OverdueFilter = false));
        foreach (var kind in Names.Kinds.Where(KindFilter.Contains))
            filters.Add(new ActiveFilter($"kind-{AppSettings.RawValue(kind)}", "Type", kind.Title(), () => KindFilter = KindFilter.Where(value => value != kind).ToHashSet()));
        foreach (var priority in Names.Priorities.Where(PriorityFilter.Contains))
            filters.Add(new ActiveFilter($"priority-{AppSettings.RawValue(priority)}", "Priority", priority.Title(), () => PriorityFilter = PriorityFilter.Where(value => value != priority).ToHashSet()));
        foreach (var label in Labels.Where(label => LabelFilter.Contains(label.Id)))
            filters.Add(new ActiveFilter($"label-{label.Name}", "Label", label.Name, () => LabelFilter = LabelFilter.Where(value => value != label.Id).ToHashSet()));
        if (ModuleFilter is { } moduleId && modulesById.TryGetValue(moduleId, out var module))
            filters.Add(new ActiveFilter("module", "Module", module.Name, () => ModuleFilter = null));
        else if (ModuleFilter is "") filters.Add(new ActiveFilter("module", "Module", "None", () => ModuleFilter = null));
        return filters;
    }

    public void ClearFilters()
    {
        priorityFilter = new();
        labelFilter = new();
        kindFilter = new();
        moduleFilter = null;
        statusFilter = new();
        overdueFilter = false;
        laneFilter = new();
        SetText("");
        FiltersChanged();
    }

    public bool MatchesFilters(TaskItem task)
    {
        if (PriorityFilter.Count > 0 && !PriorityFilter.Contains(task.Priority)) return false;
        if (LabelFilter.Count > 0 && !task.LabelIds.Any(LabelFilter.Contains)) return false;
        if (KindFilter.Count > 0 && !KindFilter.Contains(task.Kind)) return false;
        if (ModuleFilter is { } module && (task.ModuleId ?? "") != module) return false;
        if (StatusFilter.Count > 0 && !StatusFilter.Contains(task.Status)) return false;
        if (OverdueFilter && (task.Status == TaskStatus.Done || task.DueDate is not { } due || !Day.IsOverdue(due))) return false;
        if (LaneFilter.Count > 0 && !LaneFilter.Contains(task.LaneId)) return false;
        if (textWords.Length > 0 && SearchRank.Of(textFilter, textWords, task.Title, Identifier(task),
            word => ProjectOf(task) is { } project && project.Name.Contains(word, StringComparison.OrdinalIgnoreCase), word => Mentions(task, word)) is null) return false;
        return true;
    }

    public void ShowWorkItems(Module? module = null, TaskLabel? label = null, Lane? lane = null)
    {
        ClearFilters();
        laneFilter = lane is null ? new() : new() { lane.Id };
        ModuleFilter = module?.Id;
        if (label is not null) LabelFilter = new HashSet<string> { label.Id };
        ProjectTab = ProjectTab.WorkItems;
    }

    /// Ctrl K's Show all tasks: the open project's List with the text as a filter.
    public void ShowTasksWith(string text)
    {
        ClearFilters();
        TextFilter = text;
        Settings.Set(SettingKey.WorkLayout, WorkLayout.List);
        ProjectTab = ProjectTab.WorkItems;
    }

    private List<RecentItem>? recent;
    /// What was opened, the last first; Ctrl K offers it before anything is typed. In memory until `SaveRecent`.
    public IReadOnlyList<RecentItem> Recent => recent ??= SavedRecent();

    private List<RecentItem> SavedRecent()
    {
        try { return Json.Read<List<RecentItem>>(Settings.String(SettingKey.RecentlyOpened) is { Length: > 0 } text ? text : "[]") ?? new(); }
        catch (Exception error) when (error is System.Text.Json.JsonException or CoreException) { return new(); }
    }

    /// Written once, as the window closes: opening a task writes no file.
    public void SaveRecent()
    {
        if (recent is not null) Settings.Set(SettingKey.RecentlyOpened, Json.Write(recent));
    }

    /// A command run from Ctrl K, which offers it again.
    public void Used(PaletteCommand command) => Opened("command", command.Id, "", "", command.Title);

    private void Opened(string kind, string id, string key, string projectId, string title)
    {
        _ = Recent;
        recent!.RemoveAll(item => item.Id == id);
        recent.Insert(0, new RecentItem(kind, id, key, projectId, title));
        // More than are shown: some may be gone by then, and the open one isn't offered.
        if (recent.Count > 24) recent.RemoveAt(24);
    }


    private void ReplaceLocally(TaskItem task, int index)
    {
        var list = Tasks.ToList();
        list[index] = task;
        Tasks = list;
        tasksByLane = Tasks.GroupBy(item => item.LaneId).ToDictionary(group => group.Key, group => group.ToList());
        Changed(nameof(Tasks));
        Changed(nameof(SelectedTask));
        Reloaded?.Invoke();
    }

    private void InsertLocally(TaskItem task, bool atTop)
    {
        var byLane = tasksByLane.ToDictionary(pair => pair.Key, pair => pair.Value.ToList());
        if (!byLane.TryGetValue(task.LaneId, out var laneList))
        {
            laneList = new List<TaskItem>();
            byLane[task.LaneId] = laneList;
        }
        if (atTop) laneList.Insert(0, task);
        else laneList.Add(task);
        ApplyLocalLanes(byLane);
    }

    private bool MoveLocally(TaskItem moved, int index, bool refreshBlocked)
    {
        var byLane = tasksByLane.ToDictionary(pair => pair.Key, pair => pair.Value.ToList());
        var found = false;
        foreach (var laneList in byLane.Values)
        {
            var removed = laneList.RemoveAll(item => item.Id == moved.Id);
            if (removed > 0) found = true;
        }
        if (!found) return false;
        if (!byLane.TryGetValue(moved.LaneId, out var target))
        {
            target = new List<TaskItem>();
            byLane[moved.LaneId] = target;
        }
        target.Insert(Math.Clamp(index, 0, target.Count), moved);
        if (refreshBlocked)
        {
            blockedTaskIds = (Attempt(() => Store.BlockedTaskIds(destination.ProjectId)) ?? new List<string>()).ToHashSet();
        }
        ApplyLocalLanes(byLane);
        return true;
    }

    private void ApplyLocalLanes(Dictionary<string, List<TaskItem>> byLane)
    {
        var flattened = new List<TaskItem>(Tasks.Count + 1);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var lane in Lanes)
        {
            if (byLane.TryGetValue(lane.Id, out var laneList))
            {
                flattened.AddRange(laneList);
                seen.Add(lane.Id);
            }
        }
        foreach (var (laneId, laneList) in byLane)
        {
            if (!seen.Contains(laneId)) flattened.AddRange(laneList);
        }
        Tasks = flattened;
        tasksByLane = byLane;
        Changed(nameof(Tasks));
        Changed(nameof(SelectedTask));
        Reloaded?.Invoke();
    }


    private bool isSearching;
    public bool IsSearching
    {
        get => isSearching;
        set
        {
            if (!Set(ref isSearching, value)) return;
            if (value) Opened(Presentation.Search); else SearchQuery = "";
        }
    }

    /// Opens Ctrl K, with `text` typed in it already (`>` for the commands).
    public void Search(string text = "")
    {
        SearchQuery = text;
        IsSearching = true;
    }

    private string searchQuery = "";
    public string SearchQuery { get => searchQuery; set => Set(ref searchQuery, value); }

    private string? themeEditorProjectId;
    public string? ThemeEditorProjectId
    {
        get => themeEditorProjectId;
        set { if (Set(ref themeEditorProjectId, value) && value is not null) Opened(Presentation.ThemeEditor); }
    }

    private string? renamingProjectId;
    public string? RenamingProjectId { get => renamingProjectId; set => Set(ref renamingProjectId, value); }

    private string? iconEditorProjectId;
    public string? IconEditorProjectId
    {
        get => iconEditorProjectId;
        set { if (Set(ref iconEditorProjectId, value) && value is not null) Opened(Presentation.IconEditor); }
    }

    private bool isShowingProjectList;
    public bool IsShowingProjectList
    {
        get => isShowingProjectList;
        set { if (Set(ref isShowingProjectList, value) && value) Opened(Presentation.ProjectList); }
    }

    /// The hand-off text of a task (`WEB-7`), a project (`WEB`), or a diagram (`WEB-C1`), as the core writes it.
    public HandOffText? HandOff(string id, IEnumerable<string> except, bool full, string? module = null, string? group = null) =>
        Attempt(() => Store.HandOff(id, except, full, module, group));

    /// The numbers of a project's Insights page, from the core, for today on this PC's clock. It
    /// touches nothing else of the model, so the page reads it away from the UI's thread.
    public Analytics ProjectAnalytics(string projectId, bool withArchived = true) =>
        Store.ProjectAnalytics(projectId, Day.NowMillis, (int)TimeZoneInfo.Local.GetUtcOffset(Day.Now()).TotalMinutes, withArchived);

    /// The project's Insights show in place of its Tasks page (OB-60), until a task, a tab, or a place is chosen.
    private bool showsInsights;
    public bool ShowsInsights => showsInsights && !destination.IsHome && projectTab == ProjectTab.WorkItems;

    public void OpenInsights(string projectId)
    {
        Destination = Destination.Project(projectId);
        ProjectTab = ProjectTab.WorkItems;
        SelectedTaskId = null;
        CloseSettings();
        showsInsights = true;
        Changed(nameof(ShowsInsights));
    }

    /// Settings lie over whatever page is open (OB-67), which is as it was when they close; a task, a tab, or a place chosen closes them.
    private bool showsSettings;
    public bool ShowsSettings => showsSettings;

    public void OpenSettings()
    {
        if (showsSettings) return;
        CloseProjectSettings();
        CloseArchive();
        showsSettings = true;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsSettings));
    }

    /// The settings of one project (OB-68), a page over the project's own as Settings are.
    private string? projectSettingsId;
    public bool ShowsProjectSettings => projectSettingsId is not null;
    /// The project as it is loaded now.
    public Project? ProjectInSettings => projectSettingsId is { } id ? ProjectWithId(id) : null;
    public ProjectSection ProjectSection { get; private set; }

    public void OpenProjectSettings(Project project, ProjectSection section = ProjectSection.Details)
    {
        // Its lanes and tasks are loaded with it, so the project is opened first.
        if (destination.ProjectId != project.Id) Destination = Destination.Project(project.Id);
        CloseSettings();
        CancelNewProject();
        IsShowingProjectList = false;
        ProjectSection = section;
        projectSettingsId = project.Id;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsProjectSettings));
    }

    public void CloseProjectSettings()
    {
        if (projectSettingsId is null) return;
        projectSettingsId = null;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsProjectSettings));
    }

    /// Leaves whichever of the three is open: Settings, a project's settings, or the Archive.
    public void CloseSettings()
    {
        CloseProjectSettings();
        CloseArchive();
        if (!showsSettings) return;
        showsSettings = false;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsSettings));
    }

    public void CloseInsights()
    {
        CloseSettings();
        CancelNewProject();
        if (!showsInsights) return;
        showsInsights = false;
        Changed(nameof(ShowsInsights));
    }

    /// From a number of the Insights page: the Tasks page with those tasks, as filters it shows and
    /// clears. No status and not late shows every task.
    public void ShowInWorkItems(string projectId, bool overdue, params TaskStatus[] statuses)
    {
        if (SelectedProject?.Id != projectId) Destination = Destination.Project(projectId);
        ClearFilters();
        statusFilter = new(statuses);
        overdueFilter = overdue;
        FiltersChanged();
        ProjectTab = ProjectTab.WorkItems;
    }

    /// The lanes work is done in: the In Progress ones, without the last of several, where tasks wait for review.
    public List<Lane> WorkingLanes
    {
        get
        {
            var doing = Lanes.Where(lane => lane.Status == TaskStatus.Doing).ToList();
            return doing.Count > 1 ? doing[..^1] : doing;
        }
    }

    /// The Tasks page with the tasks being worked on.
    public void ShowWorkingInWorkItems(string projectId)
    {
        ShowInWorkItems(projectId, false);
        LaneFilter = WorkingLanes.Select(lane => lane.Id).ToHashSet();
    }

    private Lane? laneBeingRenamed;
    public Lane? LaneBeingRenamed
    {
        get => laneBeingRenamed;
        set { if (Set(ref laneBeingRenamed, value) && value is not null) Opened(Presentation.LaneRename); }
    }

    private Lane? lanePendingDeletion;
    public Lane? LanePendingDeletion
    {
        get => lanePendingDeletion;
        set { if (Set(ref lanePendingDeletion, value) && value is not null) Opened(Presentation.LaneDeletion); }
    }

    private TaskItem? taskPendingDeletion;
    public TaskItem? TaskPendingDeletion
    {
        get => taskPendingDeletion;
        set { if (Set(ref taskPendingDeletion, value) && value is not null) Opened(Presentation.TaskDeletion); }
    }

    private Module? moduleBeingEdited;
    public Module? ModuleBeingEdited
    {
        get => moduleBeingEdited;
        set { if (Set(ref moduleBeingEdited, value) && value is not null) Opened(Presentation.ModuleEditor); }
    }

    private bool isCreatingModule;
    public bool IsCreatingModule
    {
        get => isCreatingModule;
        set { if (Set(ref isCreatingModule, value) && value) Opened(Presentation.NewModule); }
    }

    private string? errorMessage;
    public string? ErrorMessage { get => errorMessage; set => Set(ref errorMessage, value); }

    public Presentation? OpenPresentation =>
        IsSearching ? Presentation.Search
        : TaskDraft is not null ? Presentation.NewTask
        : ThemeEditorProjectId is not null ? Presentation.ThemeEditor
        : IconEditorProjectId is not null ? Presentation.IconEditor
        : LaneBeingRenamed is not null ? Presentation.LaneRename
        : LanePendingDeletion is not null ? Presentation.LaneDeletion
        : TaskPendingDeletion is not null ? Presentation.TaskDeletion
        : ModuleBeingEdited is not null ? Presentation.ModuleEditor
        : IsCreatingModule ? Presentation.NewModule
        : IsShowingProjectList ? Presentation.ProjectList
        : null;

    private bool isClosingPresentations;

    private void Opened(Presentation kept)
    {
        if (isClosingPresentations) return;
        isClosingPresentations = true;
        try
        {
            if (kept != Presentation.Search) IsSearching = false;
            if (kept != Presentation.NewTask) TaskDraft = null;
            if (kept != Presentation.ThemeEditor) ThemeEditorProjectId = null;
            if (kept != Presentation.IconEditor) IconEditorProjectId = null;
            if (kept != Presentation.LaneRename) LaneBeingRenamed = null;
            if (kept != Presentation.LaneDeletion) LanePendingDeletion = null;
            if (kept != Presentation.TaskDeletion) TaskPendingDeletion = null;
            if (kept != Presentation.ModuleEditor) ModuleBeingEdited = null;
            if (kept != Presentation.NewModule) IsCreatingModule = false;
            if (kept != Presentation.ProjectList) IsShowingProjectList = false;
        }
        finally
        {
            isClosingPresentations = false;
        }
        Changed(nameof(OpenPresentation));
    }

    public void CloseAll()
    {
        IsSearching = false;
        TaskDraft = null;
        ThemeEditorProjectId = null;
        IconEditorProjectId = null;
        LaneBeingRenamed = null;
        LanePendingDeletion = null;
        TaskPendingDeletion = null;
        ModuleBeingEdited = null;
        IsCreatingModule = false;
        IsShowingProjectList = false;
        Changed(nameof(OpenPresentation));
    }

    public T? Attempt<T>(Func<T> operation)
    {
        try
        {
            return operation();
        }
        catch (CoreException error)
        {
            Report(error);
            return default;
        }
    }

    public bool Attempt(Action operation)
    {
        try
        {
            operation();
            return true;
        }
        catch (CoreException error)
        {
            Report(error);
            return false;
        }
    }

    public void RenameProject(Project project, string name)
    {
        Attempt(() => Store.RenameProject(project.Id, name));
        RenamingProjectId = null;
        Reload();
    }

    public bool UpdateProject(Project project)
    {
        var saved = Attempt(() => Store.UpdateProject(project)) is not null;
        Reload();
        return saved;
    }

    public void EditTheme(Project project)
    {
        BringForward(project);
        ThemeEditorProjectId = project.Id;
    }

    /// What the theme panel changed and `SaveTheme` has not written yet.
    private Project? previewed;

    public void PreviewTheme(Project project)
    {
        if (project.Id == DraftId && ProjectDraft is { } draft)
        {
            var themed = draft with
            {
                ThemeColors = project.ThemeColors.ToList(), ThemeMode = project.ThemeMode,
                ThemeIntensity = project.ThemeIntensity, ThemeGrain = project.ThemeGrain,
            };
            if (!themed.Same(draft)) ProjectDraft = themed;
            return;
        }
        var updated = Projects.ToList();
        var index = updated.FindIndex(item => item.Id == project.Id);
        if (index < 0) return;
        previewed = updated[index] = project;
        Projects = updated;
        IndexProjects();
        Changed(nameof(PreviewTheme));
    }

    /// Writes what the theme panel changed: as it closes, and as the window does under an open panel.
    public void SaveTheme(string projectId)
    {
        if (previewed?.Id != projectId || ProjectWithId(projectId) is not { } project) return;
        previewed = null;
        UpdateProject(project);
    }

    public void MoveProject(string projectId, int index)
    {
        if (Attempt(() => Store.MoveProject(projectId, Math.Max(0, index))) is not { } moved) return;
        Projects = moved;
        IndexProjects();
        Changed(nameof(Projects));
        Reloaded?.Invoke();
    }

    public List<Project> AllProjects() => Attempt(() => Store.Projects(true)) ?? new List<Project>();

    public void RestoreProject(Project project)
    {
        Attempt(() => Store.SetProjectArchived(project.Id, false));
        Reload();
    }

    public void BringForward(Project project)
    {
        IsSidebarVisible = true;
        if (ProjectDraft is not null || SpaceId != project.Id || destination.ProjectId != project.Id)
        {
            Pager.Show(project.Id, this);
        }
    }

    public void BeginRename(Project project)
    {
        BringForward(project);
        RenamingProjectId = project.Id;
    }

    public void ChangeIcon(Project project)
    {
        BringForward(project);
        IconEditorProjectId = project.Id;
    }

    public void NewModule(Project project)
    {
        BringForward(project);
        Destination = Destination.Project(project.Id);
        IsCreatingModule = true;
    }

    public void ShowProjectList()
    {
        IsSidebarVisible = true;
        IsShowingProjectList = true;
    }

    public string? ExportProjectJson(Project project) => Attempt(() => Store.ExportProjectJson(project.Id));

    public void ArchiveProject(Project project)
    {
        var archived = Attempt(() => Store.SetProjectArchived(project.Id, true)) is not null;
        if (projectSettingsId == project.Id) CloseProjectSettings();
        Reload();
        if (!archived) return;
        Happened("project-archived", $"{project.Name} is archived", () =>
        {
            RestoreProject(project);
            Destination = Destination.Project(project.Id);
        });
    }

    public void DeleteProject(Project project)
    {
        if (projectSettingsId == project.Id) CloseProjectSettings();
        var deleted = Attempt(() => Store.DeleteProject(project.Id));
        Reload();
        if (deleted) Toasts.Show(new Toast { Id = "project-deleted", Title = $"{project.Name} is deleted" });
    }


    /// Does an edit and reads the store again. Why it was refused, to say beside the field, or null when it was saved.
    public string? Refusal(Action edit)
    {
        try
        {
            edit();
            return null;
        }
        catch (CoreException error) { return error.UserMessage; }
        finally { Reload(); }
    }

    /// Deletes a label, with a message whose Undo brings it back on the tasks that had it.
    public void DeleteLabel(TaskLabel label)
    {
        var removed = Attempt(() => Store.RemoveLabel(label.Id));
        ReloadTasks();
        if (removed is null) return;
        var lost = removed.TaskIds.Count;
        Happened("label-deleted", lost == 0 ? $"{label.Name} deleted" : $"{label.Name} deleted. {Day.Counted(lost, "task")} lost the label.", () =>
        {
            Attempt(() => Store.RestoreLabel(removed));
            ReloadTasks();
        });
    }

    public void ToggleLabel(TaskLabel label, TaskItem task)
    {
        var ids = task.LabelIds.ToHashSet();
        if (!ids.Remove(label.Id)) ids.Add(label.Id);
        SetLabels(task, ids);
    }

    public void SetLabels(TaskItem task, IReadOnlyCollection<string> ids)
    {
        if (Attempt(() => Store.SetTaskLabels(task.Id, ids)) is not { } updated) return;
        var index = Tasks.ToList().FindIndex(item => item.Id == updated.Id);
        if (index >= 0) ReplaceLocally(updated, index);
        else ReloadTasks();
    }

    public void MoveTaskToLabel(TaskItem task, string? fromLabelId, string? toLabelId)
    {
        var ids = task.LabelIds.ToHashSet();
        if (toLabelId is null)
        {
            ids.Clear();
        }
        else
        {
            if (fromLabelId is not null) ids.Remove(fromLabelId);
            ids.Add(toLabelId);
        }
        if (ids.SetEquals(task.LabelIds)) return;
        if (Attempt(() => Store.SetTaskLabels(task.Id, ids)) is not { } updated) return;
        var index = Tasks.ToList().FindIndex(item => item.Id == updated.Id);
        if (index >= 0) ReplaceLocally(updated, index);
        else ReloadTasks();
    }


    /// A label made from a task's list. `refused` is the core's reason when there is none.
    public TaskLabel? CreateLabel(string projectId, string name, string color, out string? refused)
    {
        TaskLabel? made = null;
        refused = Refusal(() => made = Store.CreateLabel(projectId, name, color));
        if (made is not null) Toasts.Show(new Toast { Id = "label-added", Title = "Label added" });
        return made;
    }

    public bool SaveModule(Module module, bool isNew)
    {
        var saved = isNew
            ? Attempt(() => Store.CreateModule(module.ProjectId, module.Name, module.Description)) is not null
            : Attempt(() => Store.UpdateModule(module)) is not null;
        ReloadTasks();
        return saved;
    }

    /// Puts a module at `index` among the project's modules.
    public void MoveModule(Module module, int index)
    {
        Attempt(() => Store.MoveModule(module.Id, Math.Max(index, 0)));
        ReloadTasks();
    }

    /// Puts a task in a module, or in none.
    public void SetModule(TaskItem task, string? moduleId)
    {
        if (task.ModuleId != moduleId) Save(task with { ModuleId = moduleId });
    }

    public void DeleteModule(Module module)
    {
        var removed = Attempt(() => Store.RemoveModule(module.Id));
        ReloadTasks();
        ReloadPins();
        if (removed is null) return;
        Happened("module-deleted", "Module deleted", () =>
        {
            Attempt(() => Store.RestoreModule(removed));
            ReloadTasks();
            ReloadPins();
        });
    }


    public void CreateLane(string name, TaskStatus status = TaskStatus.Doing)
    {
        if (SelectedProject is not { } project) return;
        if (Attempt(() => Store.CreateLane(project.Id, name, status)) is null) return;
        ReloadTasks();
    }

    public void RenameLane(Lane lane, string name)
    {
        Attempt(() => Store.RenameLane(lane.Id, name));
        ReloadTasks();
    }

    public void SetLaneStatus(TaskStatus status, Lane lane)
    {
        void Set(TaskStatus to)
        {
            Attempt(() => Store.SetLaneStatus(lane.Id, to));
            ReloadTasks();
        }
        if (status == lane.Status) return;
        var before = lane.Status;
        Set(status);
        if (LanesFor(lane.ProjectId).FirstOrDefault(other => other.Id == lane.Id)?.Status == status)
            Happened("lane-status", $"Tasks here now count as {status.Title()}", () => Set(before));
    }

    public bool CanMoveLane(Lane lane, int offset)
    {
        var board = BoardLanes;
        var index = board.FindIndex(item => item.Id == lane.Id);
        return index >= 0 && index + offset >= 0 && index + offset < board.Count;
    }

    public void MoveLane(Lane lane, int offset)
    {
        if (!CanMoveLane(lane, offset)) return;
        var index = BoardLanes.FindIndex(item => item.Id == lane.Id);
        Attempt(() => Store.MoveLane(lane.Id, index + offset));
        ReloadTasks();
    }

    public Lane? LaneReceivingTasks(Lane lane)
    {
        var board = BoardLanes;
        var index = board.FindIndex(item => item.Id == lane.Id);
        if (index < 0) return null;
        if (index > 0) return board[index - 1];
        if (index + 1 < board.Count) return board[index + 1];
        return BacklogLane;
    }

    /// Deletes a lane; its tasks go to `to`, or to the lane beside it.
    public void DeleteLane(Lane lane, Lane? to = null)
    {
        if ((to ?? LaneReceivingTasks(lane)) is not { } target) return;
        var removed = Attempt(() => Store.RemoveLane(lane.Id, target.Id));
        ReloadTasks();
        if (removed is null) return;
        Happened("lane-deleted", removed.TaskIds.Count == 0 ? "Column deleted" : $"Column deleted. Its tasks are in {target.Name}.", () =>
        {
            Attempt(() => Store.RestoreLane(removed));
            ReloadTasks();
        });
    }


    public bool NewTasksGoOnTop => Settings.Choice(SettingKey.NewTaskPosition, NewTaskPosition.Bottom) == NewTaskPosition.Top;

    /// Adds a work item to a lane; `due` gives it that due date (the Calendar's `+` on a day).
    public bool AddTask(string title, Lane lane, string? due = null)
    {
        var atTop = NewTasksGoOnTop;
        if (Attempt(() => Store.CreateTask(lane.Id, title, atTop)) is not { } task) return false;
        if (ModuleFilter is { Length: > 0 } || due is not null)
        {
            var made = task;
            if (Attempt(() => Store.UpdateTaskFrom(made, made with { ModuleId = ModuleFilter is { Length: > 0 } inModule ? inModule : made.ModuleId, DueDate = due ?? made.DueDate })) is { } updated) task = updated;
        }
        if (lane.ProjectId == SelectedProject?.Id) InsertLocally(task, atTop);
        else ReloadTasks();
        return true;
    }

    public void MoveTask(string taskId, Lane lane, int index)
    {
        var targetIndex = Math.Max(index, 0);
        var previousStatus = Tasks.FirstOrDefault(item => item.Id == taskId)?.Status;
        if (Attempt(() => Store.MoveTask(taskId, lane.Id, targetIndex)) is not { } moved) return;
        var doneChanged = previousStatus == TaskStatus.Done || moved.Status == TaskStatus.Done;
        if (lane.ProjectId != SelectedProject?.Id || !MoveLocally(moved, targetIndex, doneChanged)) ReloadTasks();
    }

    public bool CanMoveTask(TaskItem task, int offset)
    {
        var order = LanesFor(task.ProjectId).ToList();
        var index = order.FindIndex(lane => lane.Id == task.LaneId);
        return index >= 0 && index + offset >= 0 && index + offset < order.Count;
    }

    public void MoveTaskByLanes(TaskItem task, int offset)
    {
        var order = LanesFor(task.ProjectId).ToList();
        var index = order.FindIndex(lane => lane.Id == task.LaneId);
        if (index < 0 || index + offset < 0 || index + offset >= order.Count) return;
        MoveWithUndo(task, order[index + offset], 0);
    }

    /// Something that just happened to the user's work, said with the way back. It never asks first.
    public void Happened(string id, string title, Action undo) =>
        Toasts.Show(new Toast { Id = id, Title = title, Buttons = [new ToastButton("Undo", $"{id}-undo", undo)] });

    /// A move as the user makes it: into another lane it says so and offers Undo.
    public void MoveWithUndo(TaskItem task, Lane lane, int index, string? says = null)
    {
        var from = LanesFor(task.ProjectId).FirstOrDefault(other => other.Id == task.LaneId);
        var place = from is null ? 0 : TasksIn(from).ToList().FindIndex(item => item.Id == task.Id);
        MoveTask(task.Id, lane, index);
        if (from is null || from.Id == lane.Id) return;
        Happened("task-moved", says ?? $"{Identifier(task)} moved to {lane.Name}", () => MoveTask(task.Id, from, Math.Max(place, 0)));
    }

    /// Finishes a task as the user does it: into the project's first Done lane.
    public void MarkDone(TaskItem task)
    {
        if (task.Status == TaskStatus.Done || LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Status == TaskStatus.Done) is not { } done) return;
        MoveWithUndo(task, done, 0);
    }

    public void SetPriority(Priority priority, TaskItem task) => Save(task with { Priority = priority });

    public void RenameTask(TaskItem task, string title)
    {
        RenamingTaskId = null;
        var trimmed = title.Trim();
        if (trimmed.Length == 0 || trimmed == task.Title) return;
        SaveTexts(task, task with { Title = trimmed });
    }

    public void ClickTitle(TaskItem task)
    {
        if (SelectedTaskId == task.Id) RenamingTaskId = task.Id;
        else SelectedTaskId = task.Id;
    }

    /// Saves an edit of a task. Only what differs from the copy this model holds is written, onto the
    /// task as the store has it now, so an agent's edit of another field in the last second is kept.
    public void Save(TaskItem task)
    {
        var list = Tasks.ToList();
        var index = list.FindIndex(item => item.Id == task.Id);
        if (index < 0 || list[index].Same(task) || task.Title.Trim().Length == 0) return;
        var held = list[index];
        if (Attempt(() => Store.UpdateTaskFrom(held, task)) is not { } saved) return;
        ReplaceLocally(saved, index);
    }

    /// Links the task to a commit of the project's repository, with Undo; nothing unlinks it. The core looks the
    /// id up, so a wrong one, or a project without a repository, comes back as the error.
    public void SetCommit(TaskItem task, string? commit)
    {
        var id = string.IsNullOrWhiteSpace(commit) ? null : commit.Trim();
        if (id == task.CommitId) return;
        Save(task with { CommitId = id, CommitDate = null });
        // The core made the id whole, or refused it.
        if (Tasks.FirstOrDefault(item => item.Id == task.Id) is not { } now || now.CommitId == task.CommitId) return;
        Happened("commit-linked", now.CommitId is { } linked ? $"Commit {linked[..Math.Min(7, linked.Length)]} is linked" : "The commit is unlinked", () =>
        {
            if (Tasks.FirstOrDefault(item => item.Id == task.Id) is { } then) Save(then with { CommitId = task.CommitId, CommitDate = null });
        });
    }

    public void RequestDelete(TaskItem task)
    {
        if (Settings.Bool(SettingKey.ConfirmDeletes)) TaskPendingDeletion = task;
        else DeleteTask(task);
    }

    public void ArchiveTask(TaskItem task)
    {
        if (!SetTasksArchived([task.Id], true)) return;
        Happened("task-archived", $"{Identifier(task)} is archived", () => SetTasksArchived([task.Id], false));
    }

    /// One change on several tasks (the List's selection), saved together or not at all. Each edit
    /// is an `update_task` as agents write it; `false` when the core refused, and nothing was saved.
    public bool UpdateTasks(IReadOnlyList<Dictionary<string, object?>> edits)
    {
        if (edits.Count == 0) return false;
        var saved = Attempt(() => Store.UpdateTasks(edits));
        ReloadTasks();
        return saved;
    }

    /// Archives several tasks together, or brings them back (the Undo of that).
    public bool SetTasksArchived(IReadOnlyList<string> ids, bool archived)
    {
        if (ids.Count == 0) return false;
        if (archived && SelectedTaskId is { } open && ids.Contains(open)) SelectedTaskId = null;
        var saved = Attempt(() => Store.SetTasksArchived(ids, archived));
        ReloadTasks();
        ReloadPins();
        return saved;
    }

    /// Puts tasks back in the lanes and places they had (the Undo of a status change on several).
    public void RestorePlaces(IReadOnlyList<(string Id, string LaneId, int Index)> places)
    {
        // From the top of each lane down, so every index is right when its task arrives.
        foreach (var (id, laneId, index) in places.OrderBy(place => place.Index))
        {
            if (!Attempt(() => { Store.MoveTask(id, laneId, index); })) break;
        }
        ReloadTasks();
    }

    /// Hands a work item an agent holds back, so another agent can claim it. The app never claims.
    public void ReleaseTask(TaskItem task)
    {
        if (!task.AgentSession.Holds()) return;
        var released = Attempt(() => Store.ReleaseTask(task.Id, task.Agent)) is not null;
        ReloadTasks();
        if (!released) return;
        Happened("task-taken-back", $"{task.Agent} no longer holds {Identifier(task)}", () =>
        {
            Attempt(() => Store.UndoRelease(task.Id));
            ReloadTasks();
        });
    }

    public List<TaskItem> ArchivedTasks(string projectId) => Attempt(() => Store.ArchivedTasks(projectId)) ?? new List<TaskItem>();

    public void DeleteTask(TaskItem task)
    {
        TaskPendingDeletion = null;
        if (!SetTasksArchived([task.Id], true)) return;
        leaving.Add((task.Id, Day.Now() + DeleteAfter));
        Toasts.Show(new Toast
        {
            Id = "task-deleted",
            Title = $"{Identifier(task)} deleted",
            Buttons = [new ToastButton("Undo", "task-deleted-undo", () =>
            {
                if (leaving.RemoveAll(item => item.Id == task.Id) > 0) SetTasksArchived([task.Id], false);
            })],
            Stays = DeleteAfter,
        });
    }

    /// A deleted task is out of every view at once and gone for good when its Undo has passed. Until
    /// then it is archived, so an app that stops in between loses nothing.
    public static readonly TimeSpan DeleteAfter = TimeSpan.FromSeconds(10);
    private readonly List<(string Id, DateTime At)> leaving = [];

    /// Deletes the tasks whose Undo has passed (ask often), or all that wait when the app closes.
    public void FinishDeletes(bool all = false)
    {
        // The pointer on the message, or another message before it, holds it: its task waits as long as Undo is there.
        var held = !all && Toasts.Has("task-deleted") && leaving.Count > 0 ? leaving[^1].Id : null;
        foreach (var (id, _) in leaving.Where(item => item.Id != held && (all || Day.Now() >= item.At)).ToList())
        {
            leaving.RemoveAll(item => item.Id == id);
            Attempt(() => Store.DeleteTask(id));
        }
    }


    public string? ExportJson() => Attempt(() => Store.ExportJson());

    public ImportSummary? ImportJson(string json, ImportMode mode)
    {
        var summary = Attempt(() => Store.ImportJson(json, mode));
        Reload();
        return summary;
    }
}
