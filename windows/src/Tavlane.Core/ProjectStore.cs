using System.Text.Json;

namespace Tavlane.Core;

public enum CoreErrorKind { Storage, NotFound, InvalidInput, Import, BadCall }

public sealed class CoreException : Exception
{
    public CoreException(CoreErrorKind kind, string message) : base(message) => Kind = kind;

    public CoreErrorKind Kind { get; }

    public string UserMessage => Kind == CoreErrorKind.NotFound ? "That item no longer exists." : Message;
}

public sealed class ProjectStore : IDisposable
{
    public const string InMemory = ":memory:";

    private readonly Native.StoreHandle handle;

    private ProjectStore(Native.StoreHandle handle) => this.handle = handle;

    public static ProjectStore Open(string path) => new(Native.Open(path));

    public static string DefaultPath() => Native.DefaultStorePath();

    /// Before the default store is opened: on its first start the Microsoft Store version copies the data
    /// of the version from GitHub (`Copied`). `Problem` says why that didn't work; nothing is open then.
    public static (bool Copied, string? Problem) ReadyDefault()
    {
        using var answer = System.Text.Json.JsonDocument.Parse(Native.ReadyDefaultStore());
        return (answer.RootElement.TryGetProperty("copied", out var copied) && copied.GetBoolean(),
            answer.RootElement.TryGetProperty("error", out var error) ? error.GetString() : null);
    }

    /// Whether this is the Microsoft Store version, which runs from a package: the Store updates it, and
    /// Windows registers its command. The one place that answers it; `SettingEntry.All` asks here too.
    public static bool IsStoreVersion => isStoreVersion.Value;
    private static readonly Lazy<bool> isStoreVersion = new(Native.IsPackaged);

    /// Copies the data from before the app was called Tavlane, when it has none yet. Only for the
    /// default store: a test run never asks for it.

    public static string AgentGuide() => Native.Guide();

    public void Dispose() => handle.Dispose();


    public List<Project> Projects(bool includeArchived) => Call<List<Project>>("projects", new { include_archived = includeArchived });
    public Project CreateProject(string name) => Call<Project>("create_project", new { name });
    public Project CreateProjectFrom(NewProject draft) => Call<Project>("create_project_from", new { draft });
    /// The project with its notes and, when `folder` isn't empty, its linked folder: all of it or nothing.
    public Project StartProject(NewProject draft, string notes, string folder) => Call<Project>("start_project", new { draft, notes, folder });
    public ImportFile CheckImportFile(string content) => Call<ImportFile>("check_import_file", new { content });
    public int ImportExternal(string projectId, string content) => Call<int>("import_external", new { project_id = projectId, content });
    public string CheckProjectKey(string key) => Call<string>("check_project_key", new { key });
    public ProjectFolder CheckProjectFolder(string path) => Call<ProjectFolder>("check_project_folder", new { path });
    public string SuggestProjectKey(string name) => Call<string>("suggest_project_key", new { name });
    public Project RenameProject(string id, string name) => Call<Project>("rename_project", new { id, name });
    public Project UpdateProject(Project project) => Call<Project>("update_project", new { project });
    public List<Project> MoveProject(string id, int index) => Call<List<Project>>("move_project", new { id, index = Index(index) });
    public Project SetProjectArchived(string id, bool archived) => Call<Project>("set_project_archived", new { id, archived });
    public void DeleteProject(string id) => Run("delete_project", new { id });


    public List<TaskLabel> Labels(string projectId) => Call<List<TaskLabel>>("labels", new { project_id = projectId });
    public TaskLabel CreateLabel(string projectId, string name, string color) => Call<TaskLabel>("create_label", new { project_id = projectId, name, color });
    public TaskLabel UpdateLabel(TaskLabel label) => Call<TaskLabel>("update_label", new { label });
    public void DeleteLabel(string id) => Run("delete_label", new { id });
    public TaskItem SetTaskLabels(string taskId, IEnumerable<string> labelIds) => Call<TaskItem>("set_task_labels", new { task_id = taskId, label_ids = labelIds.ToList() });


    public List<Lane> Lanes(string projectId) => Call<List<Lane>>("lanes", new { project_id = projectId });
    public Lane CreateLane(string projectId, string name, TaskStatus status) => Call<Lane>("create_lane", new { project_id = projectId, name, status });
    public List<ProjectAgent> ProjectAgents(string projectId) => Call<List<ProjectAgent>>("project_agents", new { project_id = projectId });
    public RemovedLabel RemoveLabel(string id) => Call<RemovedLabel>("remove_label", new { id });
    public void RestoreLabel(RemovedLabel removed) => Run("restore_label", new { removed });
    public Lane RenameLane(string id, string name) => Call<Lane>("rename_lane", new { id, name });
    public Lane SetLaneStatus(string id, TaskStatus status) => Call<Lane>("set_lane_status", new { id, status });
    public List<Lane> MoveLane(string id, int index) => Call<List<Lane>>("move_lane", new { id, index = Index(index) });
    public RemovedLane RemoveLane(string id, string moveTasksTo) => Call<RemovedLane>("remove_lane", new { id, move_tasks_to = moveTasksTo });
    public void RestoreLane(RemovedLane removed) => Run("restore_lane", new { removed });


    public List<TaskItem> Tasks(string projectId) => Call<List<TaskItem>>("tasks", new { project_id = projectId });
    public TaskItem CreateTask(string laneId, string title, bool atTop) => Call<TaskItem>("create_task", new { lane_id = laneId, title, at_top = atTop });
    public TaskItem UpdateTask(TaskItem task) => Call<TaskItem>("update_task", new { task = WithoutCommit(task) });

    /// Saves what `edited` changed from `from`, the task as it was when the edit began, onto the
    /// task as the store has it now: a field an agent changed meanwhile stays, unless this edit
    /// changed it too. Both go whole, the commit with them: it is saved only when the two differ.
    public TaskItem UpdateTaskFrom(TaskItem from, TaskItem edited) => Call<TaskItem>("update_task_from", new { @base = from, task = edited });
    /// <summary>The same for texts typed over a while: one that someone else changed too comes back unwritten, with both.</summary>
    public TaskEdit SaveTaskEdit(TaskItem from, TaskItem edited) => Call<TaskEdit>("save_task_edit", new { @base = from, task = edited });

    /// A task as `update_task` gets it: without the commit link, which only the command and agents
    /// set. With `commit_id` in it the core would resolve the commit again on every save.
    public static System.Text.Json.Nodes.JsonObject WithoutCommit(TaskItem task)
    {
        var node = JsonSerializer.SerializeToNode(task, Json.Options)!.AsObject();
        node.Remove("commit_id");
        node.Remove("commit_date");
        return node;
    }
    public TaskItem MoveTask(string id, string laneId, int index) => Call<TaskItem>("move_task", new { id, lane_id = laneId, index = Index(index) });
    public TaskItem SetTaskStatus(string id, TaskStatus status) => Call<TaskItem>("set_task_status", new { id, status });
    public void DeleteTask(string id) => Run("delete_task", new { id });
    /// A task by its id, archived or not.
    public TaskItem? Task(string id) => Maybe<TaskItem>("task", new { id });
    public TaskItem ArchiveTask(string id) => Call<TaskItem>("archive_task", new { id });
    public TaskItem RestoreTask(string id) => Call<TaskItem>("restore_task", new { id });

    /// Many edits as one save, or none when one is refused: the core's `update_tasks`, with the
    /// arguments agents give it (`id` as `WEB-12`, `status`, `priority`, `due`, `module`, `labels`,
    /// `add_labels`, `remove_labels`).
    public void UpdateTasks(IReadOnlyList<Dictionary<string, object?>> edits) => Run("update_tasks", new { tasks = edits });

    /// What is archived in all projects, the open one's before the others'; an empty `kinds` is all of them.
    public ArchiveList Archive(string? projectId, IReadOnlyList<ArchivedKind> kinds, string text, int limit, int offset) =>
        Call<ArchiveList>("archive", new { project_id = projectId, kinds, text, limit, offset });
    /// All of them or none, each to its place.
    public List<RestoredItem> RestoreArchived(IEnumerable<ArchivedItem> items) => Call<List<RestoredItem>>("restore_archived", new { items = References(items) });
    public void DeleteArchived(IEnumerable<ArchivedItem> items) => Run("delete_archived", new { items = References(items) });
    private static object References(IEnumerable<ArchivedItem> items) => items.Select(item => new { kind = item.Kind, id = item.Id }).ToList();

    /// Archives or restores several items together, or none of them.
    public void SetTasksArchived(IReadOnlyList<string> ids, bool archived) => Run("set_tasks_archived", new { ids, archived });
    public TaskItem ClaimTask(string id, string agent, bool force = false, string? claim = null) =>
        Call<TaskItem>("claim_task", new { id, agent, claim, force });
    public TaskItem ReleaseTask(string id, string? agent = null, string? claim = null) =>
        Call<TaskItem>("release_task", new { id, agent, claim });
    /// Gives a task back to the agent this store released it from, with the same claim.
    public TaskItem UndoRelease(string id) => Call<TaskItem>("undo_release", new { id });
    public TaskItem SetAgentSession(string id, AgentSession session, string? agent = null, string? claim = null) =>
        Call<TaskItem>("set_agent_session", new { id, session = session == AgentSession.None ? "" : session.ToString().ToLowerInvariant(), agent, claim });
    public List<TaskItem> ArchivedTasks(string projectId) => Call<List<TaskItem>>("archived_tasks", new { project_id = projectId });
    /// The numbers of the project's Insights page, counted by the core. `now` in milliseconds
    /// since 1970 and the local clock's offset from UTC say which day, week, and month it is.
    public Analytics ProjectAnalytics(string projectId, long now, int utcOffsetMinutes, bool withArchived) =>
        Call<Analytics>("project_analytics", new { project_id = projectId, now, utc_offset_minutes = utcOffsetMinutes, with_archived = withArchived });

    /// The project's linked folder on this computer; null when none is.
    public string? ProjectRepository(string projectId) => Maybe<string>("project_repository", new { project_id = projectId });
    /// Links a Git repository (the core checks that it is one), or unlinks it with null.
    public void SetProjectRepository(string projectId, string? path) => Run("set_project_repository", new { project_id = projectId, path });

    /// The last commits of the project's repository, newest first. It asks Git: call it on another thread.
    public List<RecentCommit> RecentCommits(string projectId) => Call<List<RecentCommit>>("recent_commits", new { project_id = projectId });

    public List<TaskChange> TaskHistory(string taskId) => Call<List<TaskChange>>("task_history", new { task_id = taskId });
    /// <summary>Home's lists in one read. The core has no time zone: it is told the day and when it began.</summary>
    public HomeData Home(string today, long todayStarted) => Call<HomeData>("home", new { today, today_started = todayStarted });
    /// The last agent that changed something, or null while none has.
    public LastAgent? LastAgent() => Maybe<LastAgent>("last_agent", new { });
    public AgentProvider AgentProvider(string actor) => Call<AgentProvider>("agent_provider", new { actor });
    public List<Attachment> Attachments(string taskId) => Call<List<Attachment>>("attachments", new { task_id = taskId });
    /// The kind of image a file is ("png"), for one that waits to become a task's; refused as AddAttachment would.
    public string CheckAttachment(string path) => Call<string>("check_attachment", new { path });
    public Attachment AddAttachment(string taskId, string path) => Call<Attachment>("add_attachment", new { task_id = taskId, path });
    public void RemoveAttachment(string taskId, string name) => Run("remove_attachment", new { task_id = taskId, name });
    public long AttachmentsSize(string projectId) => Call<long>("attachments_size", new { project_id = projectId });

    // Prototypes (core/src/prototype.rs). A file is given as its text, or as `source`, a file on disk.
    public sealed record PrototypeSource(string Path, string? Text = null, string? Source = null);
    public List<Prototype> Prototypes(string projectId, bool archived = false) => Call<List<Prototype>>("prototypes", new { project_id = projectId, archived });
    public Prototype Prototype(string id) => Call<Prototype>("prototype", new { id });
    public List<PrototypeVersion> PrototypeVersions(string id) => Call<List<PrototypeVersion>>("prototype_versions", new { id });
    public List<PrototypeComment> PrototypeComments(string id) => Call<List<PrototypeComment>>("prototype_comments", new { id });
    public Prototype CreatePrototype(string projectId, string name, IEnumerable<PrototypeSource> files, string description = "", string note = "", string? folder = null) =>
        Call<Prototype>("create_prototype", new { project_id = projectId, name, description, files = Files(files), folder, note });
    /// A new version: the files given over the ones before, or with `variant` (B, C) another take on the newest.
    public PrototypeVersion SavePrototypeVersion(string id, IEnumerable<PrototypeSource> files, string? variant = null, string note = "", string? folder = null) =>
        Call<PrototypeVersion>("save_prototype_version", new { id, change = new { files = Files(files), variant, note, folder } });
    /// Takes the newest version back, when the app has just made it from an older one.
    public Prototype UndoPrototypeVersion(string id, long number) => Call<Prototype>("undo_prototype_version", new { id, number });
    public Prototype UpdatePrototype(string id, string? name = null, string? description = null) => Call<Prototype>("update_prototype", new { id, name, description });
    public Prototype SetPrototypeState(string id, string state) => Call<Prototype>("set_prototype_state", new { id, state });
    public Prototype SetPrototypeTask(string id, string? taskId) => Call<Prototype>("set_prototype_task", new { id, task_id = taskId });
    public Prototype SetPrototypeArchived(string id, bool archived) => Call<Prototype>("set_prototype_archived", new { id, archived });
    public Prototype SetPrototypeTweaks(string id, IReadOnlyDictionary<string, object> values) => Call<Prototype>("set_prototype_tweaks", new { id, values });
    public Prototype PickPrototypeVariant(string id, string variant) => Call<Prototype>("pick_prototype_variant", new { id, variant });
    public void SetPrototypeErrors(string id, long version, string variant, IEnumerable<string> messages) =>
        Run("set_prototype_errors", new { id, version, variant, messages = messages.ToList() });
    public PrototypeComment AddPrototypeComment(string id, string text, long version, string variant, string selector = "", string elementText = "", string place = "") =>
        Call<PrototypeComment>("add_prototype_comment", new { id, text, selector, element_text = elementText, place, version, variant });
    public PrototypeComment ResolvePrototypeComment(string id, long number, bool resolved, string reply = "") =>
        Call<PrototypeComment>("resolve_prototype_comment", new { id, number, resolved, reply });
    /// The folder a version runs from, made if it isn't there: ask before every load, since the core keeps one per prototype.
    public string PrototypeFolder(string id, long? version = null, string? variant = null) => Call<string>("prototype_folder", new { id, version, variant });
    public long PrototypesSize(string projectId) => Call<long>("prototypes_size", new { project_id = projectId });
    // A file's unset half is left out: the core refuses what it doesn't know, and takes `text` or `source`.
    private static List<Dictionary<string, string>> Files(IEnumerable<PrototypeSource> files) => files.Select(file =>
    {
        var entry = new Dictionary<string, string> { ["path"] = file.Path };
        if (file.Text is not null) entry["text"] = file.Text;
        if (file.Source is not null) entry["source"] = file.Source;
        return entry;
    }).ToList();

    public List<ItemLink> ItemLinks(string? taskId = null) => Call<List<ItemLink>>("item_links", new { task_id = taskId });
    public ItemLink CreateItemLink(string sourceItem, LinkKind kind, string? targetItem, string? targetRef) =>
        Call<ItemLink>("create_item_link", new { source_item = sourceItem, kind, target_item = targetItem, target_ref = targetRef });
    public void DeleteItemLink(string id) => Run("delete_item_link", new { id });
    public void RestoreChange(string change) => Run("restore_change", new { change });
    public List<string> BlockedTaskIds(string? projectId = null) => Call<List<string>>("blocked_task_ids", new { project_id = projectId });


    public SearchResults Search(string query, int limit) => Call<SearchResults>("search", new { query, limit = Index(limit) });
    public List<TaskItem> SearchTasks(string query, int limit) => Call<List<TaskItem>>("search_tasks", new { query, limit = Index(limit) });


    public List<Cycle> Cycles(string projectId) => Call<List<Cycle>>("cycles", new { project_id = projectId });
    public Cycle CreateCycle(string projectId, string name, string startDate, string endDate) =>
        Call<Cycle>("create_cycle", new { project_id = projectId, name, start_date = startDate, end_date = endDate });
    public Cycle UpdateCycle(Cycle cycle) => Call<Cycle>("update_cycle", new { cycle });
    public void DeleteCycle(string id) => Run("delete_cycle", new { id });


    public List<Module> Modules(string projectId) => Call<List<Module>>("modules", new { project_id = projectId });
    public Module CreateModule(string projectId, string name, string description) => Call<Module>("create_module", new { project_id = projectId, name, description });
    public Module UpdateModule(Module module) => Call<Module>("update_module", new { module });
    public List<Module> MoveModule(string id, int index) => Call<List<Module>>("move_module", new { id, index });
    public RemovedModule RemoveModule(string id) => Call<RemovedModule>("remove_module", new { id });
    public void RestoreModule(RemovedModule removed) => Run("restore_module", new { removed });


    public List<Pin> Pins(string projectId) => Call<List<Pin>>("pins", new { project_id = projectId });
    public Pin PinItem(PinKind kind, string itemId) => Call<Pin>("pin_item", new { kind, item_id = itemId });
    public void UnpinItem(PinKind kind, string itemId) => Run("unpin_item", new { kind, item_id = itemId });
    public List<Pin> MovePin(string id, int index) => Call<List<Pin>>("move_pin", new { id, index = Index(index) });


    /// One of the canvas calls agents have too (`core/src/canvas/tools.rs`): the same rules for the app.
    public T Canvas<T>(string tool, object? args = null) => Call<T>("canvas", new { tool, args = args ?? new { } });

    /// A task, a project, a design page (or one diagram of it, `group`), or a prototype as the text for an AI (`get_handoff`), without the parts in `except`.
    public HandOffText HandOff(string id, IEnumerable<string> except, bool full, string? module = null, string? group = null) =>
        Call<HandOffText>("handoff", new { args = new { id, except, full, module, group } }) with { Module = module, Group = group };

    public long DataVersion() => Call<long>("data_version", null);
    public string ExportJson() => Call<string>("export_json", null);
    public string ExportProjectJson(string projectId) => Call<string>("export_project_json", new { project_id = projectId });
    public ImportSummary ImportJson(string json, ImportMode mode) => Call<ImportSummary>("import_json", new { json, mode });


    private static uint Index(int value) => (uint)Math.Max(0, value);

    private void Run(string method, object? arguments)
    {
        var json = arguments is null ? null : JsonSerializer.Serialize(arguments, Json.Options);
        Native.Call(handle, method, json, utf8 => ParseAnswer<object>(method, utf8, expectValue: false));
    }

    private T Call<T>(string method, object? arguments)
    {
        var json = arguments is null ? null : JsonSerializer.Serialize(arguments, Json.Options);
        return Native.Call(handle, method, json, utf8 => ParseAnswer<T>(method, utf8, expectValue: true))!;
    }

    /// A call that may find nothing: the store's null is an answer here, not a failure.
    private T? Maybe<T>(string method, object arguments) where T : class =>
        Native.Call(handle, method, JsonSerializer.Serialize(arguments, Json.Options), utf8 => ParseAnswer<T>(method, utf8, expectValue: true, orNothing: true));

    private static T? ParseAnswer<T>(string method, ReadOnlySpan<byte> utf8, bool expectValue, bool orNothing = false)
    {
        var reader = new Utf8JsonReader(utf8);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new CoreException(CoreErrorKind.Storage, $"The store answered {method} with something other than an object.");
        }
        var hasOk = false;
        T? value = default;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            if (reader.ValueTextEquals("error"u8))
            {
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                {
                    throw new CoreException(CoreErrorKind.Storage, "The store reported an error.");
                }
                string? kindText = null;
                string? message = null;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) continue;
                    if (reader.ValueTextEquals("kind"u8))
                    {
                        reader.Read();
                        kindText = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    }
                    else if (reader.ValueTextEquals("message"u8))
                    {
                        reader.Read();
                        message = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                    }
                    else
                    {
                        reader.Skip();
                    }
                }
                var kind = kindText switch
                {
                    "not_found" => CoreErrorKind.NotFound,
                    "invalid_input" => CoreErrorKind.InvalidInput,
                    "import" => CoreErrorKind.Import,
                    "bad_call" => CoreErrorKind.BadCall,
                    _ => CoreErrorKind.Storage,
                };
                throw new CoreException(kind, message ?? "The store reported an error.");
            }
            if (reader.ValueTextEquals("ok"u8))
            {
                if (!reader.Read()) break;
                hasOk = true;
                if (expectValue && reader.TokenType != JsonTokenType.Null)
                {
                    value = JsonSerializer.Deserialize<T>(ref reader, Json.Options);
                }
                else
                {
                    reader.Skip();
                }
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }
        if (expectValue && (!hasOk || (value is null && !orNothing)))
        {
            throw new CoreException(CoreErrorKind.Storage, $"The store answered {method} with nothing.");
        }
        return value;
    }
}
