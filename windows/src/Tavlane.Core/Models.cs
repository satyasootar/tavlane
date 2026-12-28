using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tavlane.Core;


public enum TaskStatus { Backlog, Todo, Doing, Done }

public enum Priority { None, Low, Medium, High, Urgent }

public enum TaskKind { Task, Bug, Feature, Improvement }

public enum ThemeMode { Auto, Light, Dark }

public enum PinKind { Task, Cycle, Module }

public enum LinkKind { Blocks, Relates, Evidence }

public enum ImportMode { Replace, Merge }

/// Where an agent is with a work item. Working and blocked hold it; the core writes `None` as "".
[JsonConverter(typeof(AgentSessionConverter))]
public enum AgentSession { None, Working, Blocked, Idle }

public sealed class AgentSessionConverter : JsonConverter<AgentSession>
{
    public override AgentSession Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() switch
        {
            "working" => AgentSession.Working,
            "blocked" => AgentSession.Blocked,
            "idle" => AgentSession.Idle,
            _ => AgentSession.None,
        };

    public override void Write(Utf8JsonWriter writer, AgentSession value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value switch
        {
            AgentSession.Working => "working",
            AgentSession.Blocked => "blocked",
            AgentSession.Idle => "idle",
            _ => "",
        });
}

public sealed record Project
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool Archived { get; set; }
    public long SortOrder { get; set; }
    public long CreatedAt { get; set; }
    public string Key { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public List<string> ThemeColors { get; set; } = new();
    public ThemeMode ThemeMode { get; set; }
    public long ThemeIntensity { get; set; } = 50;
    public long ThemeGrain { get; set; }

    public bool Same(Project? other) => other is not null && Json.Same(this, other);
}

public sealed record Pin
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public PinKind Kind { get; set; }
    public string ItemId { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record ItemLink
{
    public string Id { get; set; } = "";
    public string SourceItem { get; set; } = "";
    public LinkKind Kind { get; set; }
    public string? TargetItem { get; set; }
    public string? TargetRef { get; set; }
    public long CreatedAt { get; set; }
}

public sealed record Cycle
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string StartDate { get; set; } = "";
    public string EndDate { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record Module
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record TaskLabel
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public long SortOrder { get; set; }
}

public sealed record Lane
{
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Name { get; set; } = "";
    public TaskStatus Status { get; set; }
    public long SortOrder { get; set; }
}

public sealed record TaskItem
{
    public string HowToTest { get; set; } = "";
    public string Id { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string LaneId { get; set; } = "";
    public long Number { get; set; }
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public TaskStatus Status { get; set; }
    public Priority Priority { get; set; }
    public string? DueDate { get; set; }
    /// The day work starts (`YYYY-MM-DD`); the core refuses one after the due date.
    public string? StartDate { get; set; }
    public long SortOrder { get; set; }
    public long CreatedAt { get; set; }
    public long? CompletedAt { get; set; }
    public List<string> LabelIds { get; set; } = new();
    public TaskKind Kind { get; set; }
    public string? CycleId { get; set; }
    public string? ModuleId { get; set; }
    public long? ArchivedAt { get; set; }
    /// The linked commit's full hash and Git's committer timestamp (ISO 8601 with a time zone), as
    /// the store answers them. Read-only here: `ProjectStore.UpdateTask` leaves both out of what
    /// it sends, because the core takes a `commit_id` in an update as an edit of the link.
    public string? CommitId { get; set; }
    public string? CommitDate { get; set; }
    /// The agent that holds the work item or held it last, like "claude". Only the claim and
    /// release calls change it and `AgentSession`; saving a task leaves them alone.
    public string Agent { get; set; } = "";
    // On the property too: the options' JsonStringEnumConverter would win over the enum's attribute.
    [JsonConverter(typeof(AgentSessionConverter))]
    public AgentSession AgentSession { get; set; }
    /// Who made the item and who finished it: the actor names from its History ("claude-code",
    /// "cli", or empty for the app). The core reads them from History; saving never changes them.
    public string CreatedBy { get; set; } = "";
    public string CompletedBy { get; set; } = "";

    public bool Same(TaskItem? other) => other is not null && Json.Same(this, other);
}

public sealed record RecentCommit
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
}

public sealed record TaskChange
{
    public string TaskId { get; set; } = "";
    public long At { get; set; }
    public string Field { get; set; } = "";
    public string OldValue { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string Actor { get; set; } = "";
    /// This entry's number in this store: `t<seq>` restores it.
    public long Seq { get; set; }
}

/// <summary>
/// Whose agent an actor name is, by the core's table: a provider ("claude", "openai"), "agent" for
/// a name it doesn't know, "you" for the app, "cli" for the command line.
/// </summary>
public sealed record AgentProvider
{
    public string Id { get; set; } = "agent";
    public string Name { get; set; } = "Agent";
}

/// <summary>Home's numbers and lists across every project, as the core's <c>home</c> call returns them.</summary>
public sealed record HomeData
{
    /// <summary>Tasks an agent finished that wait in review, the newest first, at most three.</summary>
    public List<HomeWaiting> Waiting { get; set; } = new();
    /// <summary>Tasks an agent holds: blocked ones first.</summary>
    public List<HomeWorking> Working { get; set; } = new();
    public List<HomeToday> Today { get; set; } = new();
    public List<TaskItem> UpNext { get; set; } = new();
    public List<HomeRecent> Recent { get; set; } = new();
    public List<HomeProject> Projects { get; set; } = new();
}

public sealed record HomeWaiting
{
    public TaskItem Task { get; set; } = new();
    public string Actor { get; set; } = "";
    public long At { get; set; }
}

public sealed record HomeWorking
{
    public TaskItem Task { get; set; } = new();
    public long? ClaimedAt { get; set; }
}

/// <summary>Why a task is in Home's Today: `Review` waits for the user in the last lane before Done.</summary>
public enum HomeReason { Late, Due, Review }

public sealed record HomeToday
{
    public HomeReason Reason { get; set; }
    public TaskItem Task { get; set; } = new();
}

public enum HomeKind { Task, Diagram, Prototype }

/// <summary>A task or a design that changed since yesterday, with its latest change.</summary>
public sealed record HomeRecent
{
    public HomeKind Kind { get; set; }
    public string Id { get; set; } = "";
    /// <summary>`WEB-12`, `WEB-C1`, `WEB-P3`.</summary>
    public string Key { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>What it did: "moved to Testing"; for a design it follows the title: "is ready for review".</summary>
    public string Change { get; set; } = "";
    public long At { get; set; }
    public string Actor { get; set; } = "";
    public TaskItem? Task { get; set; }
}

public sealed record HomeProject
{
    public string ProjectId { get; set; } = "";
    public int Open { get; set; }
    public int Done { get; set; }
    public int Late { get; set; }
    public string? NextDue { get; set; }
    public TaskItem? UpNext { get; set; }
}

/// <summary>An image on a work item, kept by the core in the folder beside the store.</summary>
public sealed record Attachment
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string MediaType { get; set; } = "";
}

public sealed record NewProject
{
    public string Name { get; set; } = "";
    public string Key { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "";
    public List<string> ThemeColors { get; set; } = new();
    public ThemeMode ThemeMode { get; set; }
    public long ThemeIntensity { get; set; } = 50;
    public long ThemeGrain { get; set; }
}

/// The working tree a folder is in, and the project that is linked to it already.
public sealed record ProjectFolder
{
    public string Path { get; set; } = "";
    public string? LinkedTo { get; set; }
}

/// An agent that worked in a project: how many tasks it changed, and when it last did something.
public sealed record ProjectAgent
{
    public string Actor { get; set; } = "";
    public long Tasks { get; set; }
    public long Finished { get; set; }
    public long Working { get; set; }
    public long Waiting { get; set; }
    public long At { get; set; }

    /// "6 tasks finished, 1 in progress", or how many it changed where it has none of these.
    public string Worked
    {
        get
        {
            var parts = new List<string>();
            void Add(long count, string one, string many)
            {
                if (count > 0) parts.Add($"{(parts.Count == 0 ? Day.Counted((int)count, "task") : $"{count}")} {(count == 1 ? one : many)}");
            }
            Add(Finished, "finished", "finished");
            Add(Working, "in progress", "in progress");
            Add(Waiting, "waits for you", "wait for you");
            return parts.Count > 0 ? string.Join(", ", parts) : $"{Day.Counted((int)Tasks, "task")} changed";
        }
    }
}

/// A deleted label and the tasks that had it, which is what brings it back.
/// A deleted module, with what brings it back: the core's `restore_module`.
public sealed record RemovedModule
{
    public Module Module { get; set; } = new();
    public List<string> TaskIds { get; set; } = [];
    public bool Pinned { get; set; }
}

/// A deleted lane, with what brings it back: the core's `restore_lane`.
public sealed record RemovedLane
{
    public Lane Lane { get; set; } = new();
    public int Index { get; set; }
    public List<string> TaskIds { get; set; } = [];
    public string MovedTo { get; set; } = "";
}

public sealed record RemovedLabel
{
    public TaskLabel Label { get; set; } = new();
    public List<string> TaskIds { get; set; } = new();
}

public sealed record LastAgent
{
    public string Actor { get; set; } = "";
    public long At { get; set; }
}

public sealed record SearchResults
{
    public List<Project> Projects { get; set; } = new();
    public List<TaskItem> Tasks { get; set; } = new();
    public List<Module> Modules { get; set; } = new();
}

public sealed record ImportSummary
{
    public uint Projects { get; set; }
    public uint Tasks { get; set; }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new CoreException(CoreErrorKind.Storage, "The store answered with nothing.");

    public static bool Same<T>(T a, T b) => Write(a) == Write(b);

    public static T Copy<T>(T value) => Read<T>(Write(value));
}
