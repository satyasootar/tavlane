namespace Tavlane.Core;

/// One part of a progress ring: the work items in one lane (all the Done lanes count as one part).
/// `Step` numbers the In Progress lanes in board order, 0 first; it picks the part's color.
public sealed record ProgressPart(string Name, TaskStatus Status, int Count, int Step = 0);

/// What a module's progress ring shows.
public static class ModuleProgress
{
    /// The parts in ring order, clockwise from the top: Done, then the In Progress lanes with the
    /// one nearest Done first (Testing before In Progress). To Do and Backlog items are the rest
    /// of `Total`: the empty track. Parts without items are left out.
    public static (IReadOnlyList<ProgressPart> Parts, int Total) Of(IEnumerable<TaskItem> tasks, IReadOnlyList<Lane> lanes)
    {
        var list = tasks as IReadOnlyCollection<TaskItem> ?? tasks.ToList();
        var parts = new List<ProgressPart>();
        var done = list.Count(task => task.Status == TaskStatus.Done);
        if (done > 0) parts.Add(new ProgressPart("Done", TaskStatus.Done, done));
        var doing = lanes.Where(lane => lane.Status == TaskStatus.Doing).OrderBy(lane => lane.SortOrder).ToList();
        for (var step = doing.Count - 1; step >= 0; step--)
        {
            var count = list.Count(task => task.Status == TaskStatus.Doing && task.LaneId == doing[step].Id);
            if (count > 0) parts.Add(new ProgressPart(doing[step].Name, TaskStatus.Doing, count, step));
        }
        // A lane list that is behind the tasks (another project, a failed read) still counts them.
        var unplaced = list.Count(task => task.Status == TaskStatus.Doing && doing.All(lane => lane.Id != task.LaneId));
        if (unplaced > 0) parts.Add(new ProgressPart("In Progress", TaskStatus.Doing, unplaced));
        return (parts, list.Count);
    }

    /// "4 Done · 1 Testing · 2 In Progress · 3 not started", for the ring's tooltip.
    public static string Summary(IReadOnlyList<ProgressPart> parts, int total)
    {
        if (total == 0) return "No tasks";
        var words = parts.Select(part => $"{part.Count} {part.Name}").ToList();
        var rest = total - parts.Sum(part => part.Count);
        if (rest > 0) words.Add($"{rest} not started");
        return string.Join(" · ", words);
    }
}

/// <summary>
/// One module as the Modules page shows it (OB-59): its open tasks in the order to do them, how many
/// are done, and the next date. `Module` is null for the tasks without one.
/// </summary>
public sealed record ModulePlan(Module? Module, IReadOnlyList<TaskItem> Open, int Done, int Total)
{
    public string Name => Module?.Name ?? "No module";
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
    public string Says => $"{Done} of {Total}";
    public bool IsFinished => Module is not null && Total > 0 && Open.Count == 0;
    /// A module has no date of its own: the earliest due date of its open tasks.
    public string? NextDue => Open.Where(task => task.DueDate is not null).Min(task => task.DueDate);

    /// Every module of a project in its order, counted in one pass; then the tasks without a module,
    /// when some are open.
    public static List<ModulePlan> Of(IReadOnlyList<Module> modules, IReadOnlyList<TaskItem> tasks, IReadOnlyList<Lane> lanes)
    {
        var place = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var lane in lanes) place.TryAdd(lane.Id, lane.Status == TaskStatus.Backlog ? lanes.Count : place.Count);
        // Late first, the longest late at the top; then what is being worked on; then board order.
        (int, string, int) Order(TaskItem task) => task.DueDate is { } due && Day.IsOverdue(due) ? (0, due, 0)
            : (task.Status == TaskStatus.Doing ? 1 : 2, "", place.GetValueOrDefault(task.LaneId, lanes.Count));
        var byModule = tasks.ToLookup(task => task.ModuleId ?? "");
        ModulePlan Plan(Module? module, IEnumerable<TaskItem> its)
        {
            var all = its.ToList();
            var open = all.Where(task => task.Status != TaskStatus.Done).OrderBy(Order).ToList();
            return new ModulePlan(module, open, all.Count - open.Count, all.Count);
        }
        var plans = modules.Select(module => Plan(module, byModule[module.Id])).ToList();
        var loose = Plan(null, byModule[""]);
        if (loose.Open.Count > 0) plans.Add(loose);
        return plans;
    }
}
