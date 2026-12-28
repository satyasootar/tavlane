using System.Globalization;
using System.Text.RegularExpressions;

namespace Tavlane.Core;

/// The facts of a draft that were chosen by hand: words in the title don't change these.
[Flags]
public enum DraftFacts { None = 0, Priority = 1, Due = 2, Module = 4, Labels = 8 }

/// A task being written in the New task window (OB-58).
public sealed record TaskDraft
{
    public string HowToTest { get; set; } = "";
    public Guid Id { get; init; } = Guid.NewGuid();
    public string ProjectId { get; set; } = "";
    public string LaneId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Notes { get; set; } = "";
    public TaskKind Kind { get; set; } = TaskKind.Task;
    public Priority Priority { get; set; } = Priority.None;
    public HashSet<string> LabelIds { get; set; } = new();
    public string? DueDate { get; set; }
    public string? StartDate { get; set; }
    public string? ModuleId { get; set; }
    /// The pictures its texts show (`Pictures`), by file name; the ones still in a text become the task's once it is made.
    public List<string> Files { get; init; } = new();
    /// The prototype this new item was started from (More › New work item from this).
    public string? PrototypeId { get; set; }
    public DraftFacts ByHand { get; set; }
    /// Keep as text: the title is the title, whatever words are in it.
    public bool KeepsTitle { get; set; }
    /// When it was put aside, for a draft that is back.
    public DateTime? KeptAt { get; set; }
    /// The task it became.
    public string? MadeTaskId { get; set; }
    /// Made or cleared: nothing to keep.
    public bool IsFinished { get; set; }

    public bool IsWritten => !IsFinished &&
        (Title.Trim().Length > 0 || Notes.Trim().Length > 0 || HowToTest.Trim().Length > 0);
}

/// <summary>
/// The facts typed into a new task's title: `!high`, `#Blog`, and a date as its last words or right
/// before another fact. `Title` is the title without them; `Words` is where they are in the text.
/// The first of a kind counts and another one stays as text, so no word is lost without showing.
/// </summary>
public sealed record TitleFacts(string Title, Priority? Priority, string? Due, Module? Module,
    IReadOnlyList<TaskLabel> Labels, IReadOnlyList<(int Start, int Length)> Words)
{
    public bool Any => Words.Count > 0;

    private static TitleFacts Plain(string title) => new(title, null, null, null, [], []);

    public static TitleFacts Read(string title, IReadOnlyList<Module> modules, IReadOnlyList<TaskLabel> labels)
    {
        var words = Regex.Matches(title, @"\S+");
        var taken = new bool[words.Count];
        var spans = new List<(int Start, int Length)>();
        void Take(int first, int last)
        {
            for (var index = first; index <= last; index++) taken[index] = true;
            spans.Add((words[first].Index, words[last].Index + words[last].Length - words[first].Index));
        }

        Priority? priority = null;
        Module? module = null;
        var named = new List<TaskLabel>();
        for (var index = 0; index < words.Count; index++)
        {
            var word = words[index].Value;
            if (priority is null && word[0] == '!' && PriorityNamed(word[1..]) is { } found)
            {
                priority = found;
                Take(index, index);
            }
            if (word[0] != '#') continue;
            // A name may have spaces in it, so the longest one that is there counts.
            var at = words[index].Index + 1;
            var inModule = module is null ? modules.Where(item => IsAt(title, at, item.Name)).MaxBy(item => item.Name.Length) : null;
            var label = labels.Where(item => IsAt(title, at, item.Name)).MaxBy(item => item.Name.Length);
            if ((inModule?.Name ?? label?.Name) is null) continue;
            var takesModule = inModule is not null && inModule.Name.Length >= (label?.Name.Length ?? 0);
            if (takesModule) module = inModule;
            else if (!named.Contains(label!)) named.Add(label!);
            var end = at + (takesModule ? inModule!.Name : label!.Name).Length;
            var last = index;
            while (last + 1 < words.Count && words[last + 1].Index < end) last++;
            Take(index, last);
            index = last;
        }

        string? due = null;
        for (var index = words.Count - 1; index >= 0 && due is null; index--)
        {
            if (taken[index] || (index + 1 < words.Count && !taken[index + 1])) continue;
            if (index > 0 && !taken[index - 1] && IsMonth(words[index - 1].Value) && Regex.IsMatch(words[index].Value, @"^\d{1,2}$")
                && Spreadsheet.TryDay($"{words[index - 1].Value} {words[index].Value}", out due) && due is not null) Take(index - 1, index);
            else if (IsDayWord(words[index].Value) && Spreadsheet.TryDay(words[index].Value, out due) && due is not null) Take(index, index);
            else due = null;
        }

        // Nothing but facts is no title: "Today" alone is a task called Today.
        if (spans.Count == 0 || taken.All(isTaken => isTaken)) return Plain(title);
        spans.Sort();
        return new TitleFacts(string.Join(' ', words.Where((_, index) => !taken[index]).Select(word => word.Value)), priority, due, module, named, spans);
    }

    /// The line under the facts: "Read from the title: High, due tomorrow, in Blog." A fact chosen by hand is left out.
    public string Says(DraftFacts byHand)
    {
        var parts = new List<string>();
        if (Priority is { } priority && !byHand.HasFlag(DraftFacts.Priority)) parts.Add(priority.Title());
        if (Due is { } due && !byHand.HasFlag(DraftFacts.Due))
        {
            var day = Day.Label(due);
            parts.Add("due " + (day is "Today" or "Tomorrow" ? day.ToLowerInvariant() : day));
        }
        if (Module is { } module && !byHand.HasFlag(DraftFacts.Module)) parts.Add($"in {module.Name}");
        if (Labels.Count > 0 && !byHand.HasFlag(DraftFacts.Labels)) parts.Add("labeled " + string.Join(" and ", Labels.Select(label => label.Name)));
        return parts.Count > 0 ? $"Read from the title: {string.Join(", ", parts)}."
            : "These words leave the title. What you chose by hand stays.";
    }

    /// Pasted text as the titles in it, one a line, without the marks of a list.
    public static List<string> Lines(string text) => text.Split('\n', '\r')
        .Select(line => Regex.Replace(line.Trim(), @"^(?:(?:[-*•]|\d+[.)])\s+)?(?:\[[ xX]?\]\s+)?", "").Trim())
        .Where(line => line.Length > 0).ToList();

    private static Priority? PriorityNamed(string word) => word.ToLowerInvariant() switch
    {
        "low" => Core.Priority.Low,
        "medium" => Core.Priority.Medium,
        "high" => Core.Priority.High,
        "urgent" => Core.Priority.Urgent,
        _ => null,
    };

    private static bool IsAt(string title, int at, string name) => name.Length > 0 && at + name.Length <= title.Length
        && string.Compare(title, at, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
        && (at + name.Length == title.Length || char.IsWhiteSpace(title[at + name.Length]));

    private static bool IsMonth(string word) => CultureInfo.InvariantCulture.DateTimeFormat is var names
        && names.MonthNames.Concat(names.AbbreviatedMonthNames).Any(name => name.Length > 0 && name.Equals(word, StringComparison.OrdinalIgnoreCase));

    /// "sat" and "sun" are words of their own, so those two days are read only when written out.
    private static bool IsDayWord(string word) => word.ToLowerInvariant() is "today" or "tomorrow"
        or "monday" or "tuesday" or "wednesday" or "thursday" or "friday" or "saturday" or "sunday"
        or "mon" or "tue" or "wed" or "thu" or "fri";
}

public sealed partial class AppModel
{
    private TaskDraft? taskDraft;
    /// The task in the New task window, which is open while there is one. One that is put aside with
    /// something written in it is kept for the next time (`KeptDraft`).
    public TaskDraft? TaskDraft
    {
        get => taskDraft;
        set
        {
            // ponytail: one draft is kept, in memory; a list of them in the settings file if people lose any.
            if (taskDraft is { IsWritten: true } left && !ReferenceEquals(left, value))
            {
                left.KeptAt = Day.Now();
                KeptDraft = left;
            }
            if (Set(ref taskDraft, value) && value is not null) Opened(Presentation.NewTask);
        }
    }

    public TaskDraft? KeptDraft { get; private set; }

    /// The one way into the New task window. The draft that was put aside comes back, in `lane` when
    /// one is named; `write` starts a new one with something in it instead, before the window shows it.
    public void BeginNewTask(Lane? lane = null, Action<TaskDraft>? write = null)
    {
        if (lane is null && write is null && TaskDraft is not null) return;
        var kept = write is not null ? null : TaskDraft is { IsWritten: true } ? TaskDraft : KeptDraft;
        if (kept is not null && Projects.All(project => project.Id != kept.ProjectId)) kept = null;
        var projectId = lane?.ProjectId ?? kept?.ProjectId ?? SelectedProject?.Id ?? SpaceProject?.Id ?? Projects.FirstOrDefault()?.Id;
        if (projectId is null)
        {
            BeginNewProject();
            return;
        }
        var projectLanes = LanesFor(projectId);
        var wanted = lane?.Id ?? kept?.LaneId;
        var target = projectLanes.FirstOrDefault(item => item.Id == wanted)
            ?? projectLanes.FirstOrDefault(item => item.Status == TaskStatus.Todo)
            ?? projectLanes.FirstOrDefault();
        if (target is null) return;
        AddingTaskInLaneId = null;
        if (kept is not null)
        {
            if (kept.ProjectId != projectId) MoveDraft(kept, projectId);
            kept.LaneId = target.Id;
            // What was deleted meanwhile is gone from the draft too.
            if (ModulesFor(projectId).All(module => module.Id != kept.ModuleId)) kept.ModuleId = null;
            kept.LabelIds.IntersectWith(LabelsFor(projectId).Select(label => label.Id));
            KeptDraft = null;
            TaskDraft = kept;
            return;
        }
        var draft = new TaskDraft { ProjectId = projectId, LaneId = target.Id };
        if (projectId == SelectedProject?.Id && ModuleFilter is { } moduleId && Modules.Any(module => module.Id == moduleId))
        {
            draft.ModuleId = moduleId;
        }
        write?.Invoke(draft);
        TaskDraft = draft;
    }

    public void BeginTaskFromLane(Lane lane, bool openDetails)
    {
        if (openDetails)
        {
            if (TaskDraft is { } existing && existing.LaneId == lane.Id) return;
            BeginNewTask(lane);
            return;
        }
        AddingTaskInLaneId = lane.Id;
    }

    /// The draft goes to another project: the lane of the same status there, without this one's module and labels.
    public void MoveDraft(TaskDraft draft, string projectId)
    {
        var status = LanesFor(draft.ProjectId).FirstOrDefault(lane => lane.Id == draft.LaneId)?.Status ?? TaskStatus.Todo;
        var lanes = LanesFor(projectId);
        draft.ProjectId = projectId;
        draft.LaneId = (lanes.FirstOrDefault(lane => lane.Status == status) ?? lanes.FirstOrDefault())?.Id ?? "";
        draft.ModuleId = null;
        draft.LabelIds.Clear();
        draft.ByHand &= ~(DraftFacts.Module | DraftFacts.Labels);
    }

    /// Clear in the New task window: an empty draft in the same lane.
    public void ClearDraft()
    {
        if (TaskDraft is not { } draft) return;
        draft.IsFinished = true;
        TaskDraft = new TaskDraft { ProjectId = draft.ProjectId, LaneId = draft.LaneId };
    }

    public TitleFacts ReadTitle(TaskDraft draft) => draft.KeepsTitle
        ? TitleFacts.Read("", [], []) with { Title = draft.Title }
        : TitleFacts.Read(draft.Title, ModulesFor(draft.ProjectId), LabelsFor(draft.ProjectId));

    /// The draft as it will be saved: the title's words read as facts, except for a fact chosen by hand.
    public TaskDraft WithTitleRead(TaskDraft draft)
    {
        var read = ReadTitle(draft);
        if (!read.Any) return draft;
        bool Free(DraftFacts fact) => !draft.ByHand.HasFlag(fact);
        return draft with
        {
            Title = read.Title,
            Priority = read.Priority is { } priority && Free(DraftFacts.Priority) ? priority : draft.Priority,
            DueDate = read.Due is { } due && Free(DraftFacts.Due) ? due : draft.DueDate,
            ModuleId = read.Module is { } module && Free(DraftFacts.Module) ? module.Id : draft.ModuleId,
            LabelIds = Free(DraftFacts.Labels) ? draft.LabelIds.Concat(read.Labels.Select(label => label.Id)).ToHashSet() : draft.LabelIds,
        };
    }

    public bool Create(TaskDraft draft)
    {
        if (Make(draft) is not { } task) return false;
        (draft.MadeTaskId, draft.IsFinished) = (task.Id, true);
        ReloadTasks();
        return true;
    }

    /// Makes a task of each title, in their order, each with the draft's description and facts. Returns how many were made.
    public int CreateEach(TaskDraft draft, IReadOnlyList<string> titles)
    {
        var made = 0;
        foreach (var title in NewTasksGoOnTop ? titles.Reverse() : titles)
        {
            if (Make(draft with { Title = title }) is null) break;
            made++;
        }
        if (made == titles.Count) draft.IsFinished = true;
        if (made > 0) ReloadTasks();
        return made;
    }

    private TaskItem? Make(TaskDraft written)
    {
        var draft = WithTitleRead(written);
        if (draft.StartDate is { } start && draft.DueDate is { } due && string.CompareOrdinal(start, due) > 0)
        {
            ErrorMessage = "The start date is after the due date.";
            return null;
        }
        if (Attempt(() => Store.CreateTask(draft.LaneId, draft.Title, NewTasksGoOnTop)) is not { } task) return null;
        var (notes, howToTest) = (draft.Notes, draft.HowToTest);
        foreach (var file in draft.Files)
        {
            // The task's copy has a name of its own, which the text takes over.
            var name = Path.GetFileName(file);
            if (!notes.Contains(name) && !howToTest.Contains(name)) continue;
            if (Attempt(() => Store.AddAttachment(task.Id, file)) is { } added) (notes, howToTest) = (notes.Replace(name, added.Name), howToTest.Replace(name, added.Name));
        }
        var edited = task with
        {
            Notes = notes, HowToTest = howToTest, Kind = draft.Kind, Priority = draft.Priority,
            StartDate = draft.StartDate, DueDate = draft.DueDate, ModuleId = draft.ModuleId,
        };
        Attempt(() => Store.UpdateTaskFrom(task, edited));
        if (draft.LabelIds.Count > 0) Attempt(() => Store.SetTaskLabels(task.Id, draft.LabelIds));
        LinkPrototype(draft, task);
        return task;
    }
}
