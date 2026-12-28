namespace Tavlane.Core;

/// <summary>How well a text matches, as the core ranks it (search.rs): change the two together.</summary>
public static class SearchRank
{
    public const int Exact = 0, Starts = 1, WordStarts = 2, InTitle = 3, Elsewhere = 4;

    /// <summary>
    /// Null when a word is found nowhere. `narrows` is where a word only picks the project: such a
    /// word counts for nothing, and one word has to hit the thing itself.
    /// </summary>
    public static int? Of(string text, IReadOnlyList<string> words, string title, string id = "", Func<string, bool>? narrows = null, Func<string, bool>? elsewhere = null)
    {
        if (words.Count == 0) return Elsewhere;
        if (id.Length > 0 && id.Equals(text, StringComparison.OrdinalIgnoreCase)) return Exact;
        var best = title.StartsWith(text, StringComparison.OrdinalIgnoreCase) || (id.Length > 0 && text.Contains('-') && id.StartsWith(text, StringComparison.OrdinalIgnoreCase)) ? Starts : -1;
        if (best == Starts) return best;
        foreach (var word in words)
        {
            var at = title.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                best = Math.Max(best, WordStart(title, word, at) >= 0 ? WordStarts : InTitle);
                continue;
            }
            if (id.Contains(word, StringComparison.OrdinalIgnoreCase) && word.Contains('-') || elsewhere?.Invoke(word) == true) best = Elsewhere;
            else if (narrows?.Invoke(word) != true) return null;
        }
        return best < 0 ? null : best;
    }

    /// The first place from `at` on where the word begins a word of the title; -1 when it is only inside words.
    private static int WordStart(string title, string word, int at)
    {
        for (; at >= 0; at = at + 1 < title.Length ? title.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase) : -1)
        {
            if (at == 0 || !char.IsLetterOrDigit(title[at - 1])) return at;
        }
        return -1;
    }

    /// <summary>The title in pieces, the letters the words matched marked.</summary>
    public static List<(string Text, bool Matched)> Pieces(string title, IReadOnlyList<string> words)
    {
        var marked = new bool[title.Length];
        foreach (var word in words)
        {
            var at = title.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;
            if (WordStart(title, word, at) is var start and >= 0) at = start;
            // A match can be longer or shorter than the word in some scripts; it never runs past the title.
            Array.Fill(marked, true, at, Math.Min(word.Length, title.Length - at));
        }
        var pieces = new List<(string, bool)>();
        for (int from = 0, to; from < title.Length; from = to)
        {
            for (to = from + 1; to < title.Length && marked[to] == marked[from]; to++) { }
            pieces.Add((title[from..to], marked[from]));
        }
        return pieces;
    }
}

/// <summary>Something that was opened, so Ctrl K can offer it again. It keeps its name: another project's things aren't loaded.</summary>
public sealed record RecentItem(string Kind, string Id, string Key, string ProjectId, string Title);

/// <summary>
/// One row of Ctrl K. `Target` is what it opens: a TaskItem, CanvasInfo, Prototype, Project, Module,
/// TaskLabel, PaletteCommand, or SettingEntry; null for the rows that end the list.
/// </summary>
public sealed record Found(string Id, string Group, string Title, string Fact, object? Target, int Rank = SearchRank.Elsewhere, bool Done = false, long At = 0)
{
    public const string ShowAll = "all-tasks", Add = "add-task";
}

/// <summary>What the core found that isn't loaded: read off the UI thread.</summary>
public sealed record FarAnswer(string Text, SearchResults Results, IReadOnlyList<CanvasInfo> Canvases, IReadOnlyList<Prototype> Prototypes);

/// <summary>
/// What Ctrl K shows and which row is chosen (OB-66), without a control. What is loaded (the open
/// project's things, or everything on Home; the commands, projects, and settings) answers in the
/// same frame as the key press; `Take` adds the core's answer under it.
/// </summary>
public sealed class PaletteSearch
{
    public const int PerGroup = 5, InAll = 12;
    /// ponytail: past this many loaded tasks (Home with everything) their notes are left to the core's index.
    private const int NotesLimit = 10_000;
    private static readonly string[] Groups = ["Tasks", "Design", "Commands", "Projects", "Modules", "Settings"];

    private readonly AppModel model;
    private readonly Func<List<PaletteCommand>> table;
    private List<PaletteCommand> commands = new();
    private List<Found> near = new();
    private bool moreTasks, personMoved;

    public string Text { get; private set; } = "";
    public string[] Words { get; private set; } = [];
    /// `>`, `#`, `@`, or none.
    public char Scope { get; private set; }
    public PaletteCommand? Step { get; private set; }
    public IReadOnlyList<Found> Rows { get; private set; } = [];
    public string? Chosen { get; private set; }
    /// The core has not answered for this text yet.
    public bool Waits { get; private set; }

    public Found? Current => Rows.FirstOrDefault(row => row.Id == Chosen);

    /// `table`: the app's commands that can run now.
    public PaletteSearch(AppModel model, Func<List<PaletteCommand>> table)
    {
        this.model = model;
        this.table = table;
    }

    public void Open(string text)
    {
        commands = table();
        Step = null;
        (Chosen, personMoved) = (null, false);
        Type(text);
    }

    public void Type(string text)
    {
        Text = text.Trim();
        Scope = Step is null && Text.Length > 0 && Text[0] is '>' or '#' or '@' ? Text[0] : '\0';
        if (Scope != '\0') Text = Text[1..].Trim();
        Words = Text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        near = Step is not null ? Choices() : Scope == '\0' && Words.Length == 0 ? Before() : Loaded();
        // The core knows nothing more of commands and choices, or before there is something to look for.
        Waits = Step is null && Scope != '>' && (Words.Length > 0 || Scope == '@');
        Show([]);
    }

    /// <summary>The question for the core, as it is asked; null when there is none.</summary>
    public string? Question => Waits ? (Scope == '@' ? "@" + Text : Text) : null;

    /// <summary>Reads what isn't loaded. Runs on any thread; the store is its own guard.</summary>
    public static FarAnswer Ask(ProjectStore store, string question, IReadOnlyList<Project> projects)
    {
        var held = question.StartsWith('@');
        var words = question.TrimStart('@').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // More than is shown: the open project's own are among them, and are shown already.
        var results = store.Search(question, 100);
        if (held) return new FarAnswer(question, results, [], []);
        var canvases = store.Canvas<List<CanvasInfo>>("search_canvases", new { query = question, limit = "8" }) ?? new();
        var prototypes = projects.SelectMany(project => store.Prototypes(project.Id)
            .Where(prototype => SearchRank.Of(question, words, prototype.Name, $"{project.Key}-P{prototype.Number}") is not null)).Take(8).ToList();
        return new FarAnswer(question, results, canvases, prototypes);
    }

    /// <summary>The core's answer: added under what shows, without moving the chosen row. An answer to an older text is dropped.</summary>
    public bool Take(FarAnswer? answer, string question)
    {
        if (question != Question) return false;
        Waits = false;
        var shown = near.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        var far = new List<Found>();
        if (answer is not null)
        {
            if (Scope != '#')
            {
                far.AddRange(answer.Results.Tasks.Where(task => model.ProjectOf(task) is not null).Select(task => Task(task, Rank(task) ?? SearchRank.Elsewhere)));
                far.AddRange(answer.Canvases.Select(page => Design(page, SearchRank.Of(Text, Words, page.Name, page.Id) ?? SearchRank.Elsewhere)));
                far.AddRange(answer.Prototypes.Select(prototype => Design(prototype, SearchRank.Of(Text, Words, prototype.Name, model.Identifier(prototype)) ?? SearchRank.Elsewhere)));
            }
            if (Scope != '@') far.AddRange(answer.Results.Modules.Select(module => Module(module, SearchRank.Of(Text, Words, module.Name) ?? SearchRank.Elsewhere)));
        }
        // With nothing found so far the answer is the list itself, in its own groups.
        var alone = near.Count == 0;
        far = Sorted(far.Where(row => !shown.Contains(row.Id) && !(row.Group == "Tasks" && IsLoaded(row)))).ToList();
        if (alone) (near, far) = (Grouped(far), []);
        Show(far);
        return true;
    }

    /// A task of the open project that isn't among the shown ones was cut there: the row that shows all of them has it.
    private bool IsLoaded(Found row) => moreTasks && row.Target is TaskItem task && task.ProjectId == model.SelectedProject?.Id;

    public void Move(int by)
    {
        if (Rows.Count == 0) return;
        var at = Rows.ToList().FindIndex(row => row.Id == Chosen);
        Choose(Rows[Math.Clamp(at + by, 0, Rows.Count - 1)].Id);
    }

    public void Choose(string id) => (Chosen, personMoved) = (id, true);

    /// <summary>A command that asks a second thing: its choices take the list's place.</summary>
    public void Into(PaletteCommand command)
    {
        Step = command;
        (Chosen, personMoved) = (null, false);
        Type("");
    }

    /// <summary>Backspace in the empty field: back to the list the choice was opened from. False when there is no step.</summary>
    public bool Back()
    {
        if (Step is not { } from) return false;
        Step = null;
        Type("");
        if (Rows.Any(row => row.Id == "a-" + from.Id)) Choose("a-" + from.Id);
        return true;
    }

    /// <summary>What Ctrl+Enter hands off for a row: a task's, design's, or project's id; null for the rest.</summary>
    public string? HandOff(Found? row) => row?.Target switch
    {
        // One that was opened before in another project isn't loaded: its row says its id.
        TaskItem task => task.Number > 0 ? model.Identifier(task) : row.Fact,
        CanvasInfo or Prototype => row.Id[2..],
        Project project => project.Key,
        _ => null,
    };

    private void Show(List<Found> far)
    {
        var rows = near.Take(InAll).ToList();
        if (far.Count > 0)
        {
            // Room for some of the core's answer, whatever is loaded; the chosen row is never cut.
            var keep = Math.Max(Math.Min(rows.Count, InAll - Math.Min(far.Count, 3)), rows.FindIndex(row => row.Id == Chosen) + 1);
            rows = rows.Take(keep).Concat(far.Take(Math.Min(PerGroup, InAll - keep)).Select(row => row with { Group = "Also found" })).ToList();
        }
        if (moreTasks && Step is null) rows.Add(new Found(Found.ShowAll, "", "Show all tasks", "In the List", null));
        if (rows.Count == 0 && !Waits && Step is null && Scope == '\0' && Words.Length > 0 && model.SpaceProject is not null)
            rows.Add(new Found(Found.Add, "", $"Nothing found. Add a task named \"{Text}\"", "", null));
        Rows = rows;
        if (!personMoved || rows.All(row => row.Id != Chosen)) (Chosen, personMoved) = (rows.FirstOrDefault()?.Id, false);
    }

    private List<Found> Choices() => Step!.Choices!(model)
        .Select(choice => (choice, rank: Words.Length == 0 ? SearchRank.Elsewhere : SearchRank.Of(Text, Words, choice.Title, elsewhere: word => choice.Matches([word]))))
        .Where(item => item.rank is not null).OrderBy(item => item.rank)
        .Select(item => new Found("a-" + item.choice.Id, Step!.Title, item.choice.Title, "", item.choice, item.rank!.Value)).ToList();

    /// Three tasks, two designs, five commands, and two projects: the last used of each first, then
    /// what is next to do, what was changed last, the commands that fit the page, and the other projects.
    private List<Found> Before()
    {
        moreTasks = false;
        var open = model.SelectedTaskId ?? model.OpenPrototypeId ?? model.OpenCanvasId;
        var recent = model.Recent.Where(item => item.Id != open && item.Id != model.SelectedProject?.Id).Select(Recent).OfType<Found>().ToList();
        IEnumerable<Found> Of(string group, int count, IEnumerable<Found> others) =>
            recent.Where(row => row.Group == group).Concat(others).DistinctBy(row => row.Id).Take(count);
        var tasks = model.Tasks.Where(task => task.AgentSession.Holds()).Concat(ProjectOverview.Next(model.Tasks, 4)).Where(task => task.Id != open);
        var pages = model.SelectedProject is { } project ? model.Canvases.List(project).Where(page => page.Id != open).Select(page => Design(page, 0)) : [];
        var designs = model.Prototypes.Where(prototype => prototype.Id != open).Select(prototype => Design(prototype, 0)).Concat(pages).OrderByDescending(row => row.At);
        // Two that were used, so the ones that fit the page always have their place.
        var used = recent.Where(row => row.Group == "Commands").Take(2).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        recent.RemoveAll(row => row.Group == "Commands" && !used.Contains(row.Id));
        var fit = PaletteCommand.ForPage(model).Select(id => commands.FirstOrDefault(command => command.Id == id)).OfType<PaletteCommand>().Select(command => Command(command, 0));
        return [.. Of("Tasks", 3, tasks.Select(task => Task(task, 0))), .. Of("Design", 2, designs), .. Of("Commands", PerGroup, fit),
            .. Of("Projects", 2, model.Projects.Where(item => item.Id != model.SelectedProject?.Id).Take(3).Select(item => Project(item, 0)))];
    }

    private Found? Recent(RecentItem item)
    {
        if (item.Kind == "command") return commands.FirstOrDefault(command => command.Id == item.Id) is { } command ? Command(command, 0) : null;
        if (model.ProjectWithId(item.ProjectId) is not { } project) return null;
        var loaded = model.SelectedProject is null || model.SelectedProject.Id == item.ProjectId;
        return item.Kind switch
        {
            "task" => model.Tasks.FirstOrDefault(task => task.Id == item.Id) is { } task ? Task(task, 0)
                : loaded ? null : new Found("t-" + item.Id, "Tasks", item.Title, item.Key, new TaskItem { Id = item.Id, ProjectId = item.ProjectId, Title = item.Title }),
            "prototype" => model.Prototypes.FirstOrDefault(prototype => prototype.Id == item.Id) is { } prototype ? Design(prototype, 0)
                : loaded ? null : new Found("r-" + item.Key, "Design", item.Title, "Prototype", new Prototype { Id = item.Id, ProjectId = item.ProjectId, Name = item.Title }),
            "canvas" => new Found("c-" + item.Id, "Design", item.Title, "Diagram", new CanvasInfo { Id = item.Id, ProjectId = item.ProjectId, Name = item.Title }),
            _ => Project(project, 0),
        };
    }

    private List<Found> Loaded()
    {
        var rows = new List<Found>();
        void Add<T>(IEnumerable<T> items, Func<T, int?> rank, Func<T, int, Found> row)
        {
            foreach (var item in items)
            {
                if (rank(item) is { } found) rows.Add(row(item, found));
            }
        }
        if (Scope is '\0' or '@')
        {
            Add(Scope == '@' ? model.Tasks.Where(task => task.AgentSession.Holds()) : model.Tasks, Rank, Task);
        }
        if (Scope == '\0')
        {
            Add(model.Prototypes, prototype => SearchRank.Of(Text, Words, prototype.Name, model.Identifier(prototype)), Design);
            if (model.SelectedProject is { } project) Add(model.Canvases.List(project), page => SearchRank.Of(Text, Words, page.Name, page.Id), Design);
            Add(model.Projects, item => SearchRank.Of(Text, Words, item.Name, item.Key), Project);
            Add(SettingEntry.Matching(Text), entry => SearchRank.Of(Text, Words, entry.Title, elsewhere: _ => true), Setting);
        }
        if (Scope is '\0' or '>')
            Add(commands.Where(command => command.Matches(Words)), command => SearchRank.Of(Text, Words, command.Title, elsewhere: _ => true), Command);
        if (Scope is '\0' or '#')
            Add(model.Modules, module => SearchRank.Of(Text, Words, module.Name, elsewhere: word => module.Description.Contains(word, StringComparison.OrdinalIgnoreCase)), Module);
        if (Scope == '#')
            Add(model.Labels, label => SearchRank.Of(Text, Words, label.Name), (label, rank) => new Found("l-" + label.Id, "Labels", label.Name, "Label", label, rank));
        return Grouped(rows);
    }

    /// Five a group and twelve in all. The groups keep their order, tasks first; one where a word only
    /// matched inside another, or outside the title, comes after those with a real match.
    private List<Found> Grouped(IEnumerable<Found> rows)
    {
        var limit = Scope == '\0' ? PerGroup : InAll;
        var groups = Sorted(rows).GroupBy(row => row.Group).ToList();
        moreTasks = Scope == '\0' && model.SelectedProject is not null
            && groups.FirstOrDefault(group => group.Key == "Tasks")?.Count(row => row.Target is TaskItem task && task.ProjectId == model.SelectedProject.Id) > limit;
        return groups.OrderBy(group => group.First().Rank > SearchRank.WordStarts).ThenBy(group => Array.IndexOf(Groups, group.Key))
            .SelectMany(group => group.Take(limit)).Take(InAll).ToList();
    }

    /// The best match first; among equals open before done, then the newer change.
    private static IEnumerable<Found> Sorted(IEnumerable<Found> rows) =>
        rows.OrderBy(row => row.Rank).ThenBy(row => row.Done).ThenByDescending(row => row.At);

    private int? Rank(TaskItem task)
    {
        var project = model.ProjectOf(task);
        return SearchRank.Of(Text, Words, task.Title, model.Identifier(task),
            word => project is not null && (project.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || project.Key.Contains(word, StringComparison.OrdinalIgnoreCase)),
            word => Scope == '@' && task.Agent.Contains(word, StringComparison.OrdinalIgnoreCase) || model.Mentions(task, word, model.Tasks.Count <= NotesLimit));
    }

    // ---- Rows ----

    private Found Task(TaskItem task, int rank)
    {
        var fact = task.AgentSession == AgentSession.Blocked ? $"{task.Agent} needs you"
            : Scope == '@' ? task.Agent
            : task.Status != TaskStatus.Done && task.DueDate is { } due && Day.IsOverdue(due) ? "late"
            : task.ProjectId == model.SelectedProject?.Id ? model.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId)?.Name ?? task.Status.Title() : task.Status.Title();
        // The store keeps no time of the last change on a task: when it was finished, else when it was made.
        return new("t-" + task.Id, "Tasks", task.Title, $"{model.Identifier(task)}, {fact}", task, rank, task.Status == TaskStatus.Done, Math.Max(task.CreatedAt, task.CompletedAt ?? 0));
    }

    private Found Design(CanvasInfo page, int rank) => new("c-" + page.Id, "Design", page.Name,
        $"Diagram{(rank == SearchRank.Elsewhere && Words.Length > 0 ? $", mentions {Text}" : "")}{Of(page.ProjectId)}", page, rank, At: page.UpdatedAt);

    private Found Design(Prototype prototype, int rank) => new("r-" + model.Identifier(prototype), "Design", prototype.Name,
        $"Prototype, {prototype.StateTitle.ToLowerInvariant()}{Of(prototype.ProjectId)}", prototype, rank, At: prototype.UpdatedAt);

    private Found Project(Project project, int rank)
    {
        var at = model.Projects.ToList().FindIndex(item => item.Id == project.Id);
        return new("p-" + project.Id, "Projects", project.Name, at is >= 0 and < 9 ? $"Alt {at + 1}" : project.Key, project, rank);
    }

    private Found Module(Module module, int rank) => new("m-" + module.Id, "Modules", module.Name, $"Module{Of(module.ProjectId)}", module, rank);

    private static Found Command(PaletteCommand command, int rank) =>
        new("a-" + command.Id, "Commands", command.Title, command.Shortcut?.Replace('+', ' ') ?? "", command, rank);

    private static Found Setting(SettingEntry entry, int rank) => new("s-" + entry.Id, "Settings", entry.Title, entry.IsPane ? "" : entry.Location, entry, rank);

    /// Which project it is in, when that isn't the open one.
    private string Of(string projectId) =>
        projectId.Length > 0 && projectId != model.SelectedProject?.Id && model.ProjectWithId(projectId) is { } project ? $", {project.Name}" : "";
}
