namespace Tavlane.Core;

public enum ArchivedKind { Project, Task, Canvas, Prototype }

/// What the Archive page shows.
public enum ArchiveFilter { Everything, Tasks, Designs, Projects }

/// <summary>One thing that was put away, as the core lists it (`archive`).</summary>
public sealed record ArchivedItem
{
    public ArchivedKind Kind { get; set; }
    public string Id { get; set; } = "";
    /// <summary>`WEB-12`, `WEB-C1`, `WEB-P3`, or a project's `WEB`.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public bool ProjectArchived { get; set; }
    public long ArchivedAt { get; set; }
    public TaskStatus? Status { get; set; }
    public int Tasks { get; set; }
    /// <summary>It belongs to another project than the open one.</summary>
    public bool Elsewhere { get; set; }

    public string Date => Day.Label(Day.String(Day.FromMillis(ArchivedAt)));

    /// <summary>What the row says at its end: "Project, 14 tasks, Nov 30", "Prototype, Dec 9", "Dec 18".</summary>
    public string Fact => string.Join(", ", new[]
    {
        Kind switch
        {
            ArchivedKind.Project => $"Project, {Day.Counted(Tasks, "task")}",
            ArchivedKind.Canvas => "Design page",
            ArchivedKind.Prototype => "Prototype",
            _ => "",
        },
        Elsewhere ? ProjectName : "",
        Date,
    }.Where(part => part.Length > 0));

    /// <summary>What a message calls it: its id, or a project's name.</summary>
    public string Called => Kind == ArchivedKind.Project ? Name : Key;

    /// <summary>"Archived today", "Archived on Dec 18".</summary>
    public string Since => Date is "Today" or "Yesterday" ? $"Archived {Date.ToLowerInvariant()}" : $"Archived on {Date}";
}

/// <summary>One page of the list; `Total` counts all pages.</summary>
public sealed record ArchiveList
{
    public int Total { get; set; }
    public List<ArchivedItem> Items { get; set; } = new();
}

public sealed record RestoredItem
{
    public string Id { get; set; } = "";
    public string Lane { get; set; } = "";
}

/// The Archive page (OB-70): it lies over the page it was opened from, as Settings do, and whatever closes them closes it.
public sealed partial class AppModel
{
    private bool showsArchive;
    public bool ShowsArchive => showsArchive;
    public ArchiveFilter ArchiveFilter { get; set; }

    public void OpenArchive(ArchiveFilter filter = ArchiveFilter.Everything)
    {
        CloseSettings();
        CancelNewProject();
        IsShowingProjectList = false;
        ArchiveFilter = filter;
        showsArchive = true;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsArchive));
    }

    public void CloseArchive()
    {
        if (!showsArchive) return;
        showsArchive = false;
        Changed(nameof(ShowsInspector));
        Changed(nameof(ShowsArchive));
    }

    /// `limit` items from `offset` on, the open project's before the others'.
    public ArchiveList Archive(string text, int offset, int limit) => Attempt(() => Store.Archive(SpaceId, ArchiveFilter switch
    {
        ArchiveFilter.Tasks => [ArchivedKind.Task],
        ArchiveFilter.Designs => [ArchivedKind.Canvas, ArchivedKind.Prototype],
        ArchiveFilter.Projects => [ArchivedKind.Project],
        _ => [],
    }, text, limit, offset)) ?? new ArchiveList();

    /// Brings items back, all or none, and says where they are with Open and Undo. The words are
    /// for a screen reader as well; null when the core refused.
    public string? RestoreArchived(IReadOnlyList<ArchivedItem> items)
    {
        if (items.Count == 0 || Attempt(() => Store.RestoreArchived(items)) is not { } restored) return null;
        // New project had the window while there was no project to show.
        var first = Projects.Count == 0;
        Reload();
        if (first) CancelNewProject();
        var item = items[0];
        var said = items.Count > 1 ? $"{items.Count} items are back" : item.Kind switch
        {
            ArchivedKind.Project => $"{item.Name} is back",
            ArchivedKind.Task => $"{item.Key} is back in {restored[0].Lane}",
            _ => $"{item.Key} is back in Design",
        };
        // Back in a project that is put away itself: nobody sees it until the project is back too.
        var hidden = items.Where(one => one.ProjectArchived && one.Kind != ArchivedKind.Project).Select(one => one.ProjectId).Distinct()
            .Where(id => ProjectWithId(id) is null).ToList();
        var buttons = new List<ToastButton>();
        if (hidden.Count == 1)
        {
            var name = items.First(one => one.ProjectId == hidden[0]).ProjectName;
            buttons.Add(new ToastButton($"Restore {name}", "archive-restore-project", () =>
                RestoreArchived([new ArchivedItem { Kind = ArchivedKind.Project, Id = hidden[0], ProjectId = hidden[0], Name = name }])));
        }
        else if (items.Count == 1 && hidden.Count == 0) buttons.Add(new ToastButton("Open", "archive-open", () => OpenRestored(item)));
        buttons.Add(new ToastButton("Undo", "archive-undo", () => PutAway(items)));
        Toasts.Show(new Toast
        {
            Id = "archive-restored",
            Title = said,
            Text = hidden.Count switch
            {
                0 => "",
                1 => $"{items.First(one => one.ProjectId == hidden[0]).ProjectName} is archived too, so it doesn't show yet.",
                _ => "Some are in projects that are archived too, so they don't show yet.",
            },
            Buttons = buttons,
            Stays = TimeSpan.FromSeconds(hidden.Count == 1 ? 10 : 5),
        });
        return said;
    }

    /// The Undo of a restore.
    private void PutAway(IReadOnlyList<ArchivedItem> items)
    {
        Attempt(() =>
        {
            var tasks = items.Where(item => item.Kind == ArchivedKind.Task).Select(item => item.Id).ToList();
            if (tasks.Count > 0) Store.SetTasksArchived(tasks, true);
            foreach (var item in items)
            {
                if (item.Kind == ArchivedKind.Canvas) Store.Canvas<CanvasInfo>("archive_canvas", new { canvas = item.Id });
                else if (item.Kind == ArchivedKind.Prototype) Store.SetPrototypeArchived(item.Id, true);
                else if (item.Kind == ArchivedKind.Project) Store.SetProjectArchived(item.Id, true);
            }
        });
        Reload();
    }

    private void OpenRestored(ArchivedItem item)
    {
        switch (item.Kind)
        {
            case ArchivedKind.Project: Destination = Destination.Project(item.Id); break;
            case ArchivedKind.Task when Attempt(() => Store.Task(item.Id)) is { } task: Open(task); break;
            case ArchivedKind.Canvas or ArchivedKind.Prototype:
                Open(new HomeRecent { Kind = item.Kind == ArchivedKind.Canvas ? HomeKind.Diagram : HomeKind.Prototype, Id = item.Id, Key = item.Key, ProjectId = item.ProjectId });
                break;
        }
        // The project may have been the open one already.
        CloseArchive();
    }

    /// Deletes items for good. False when the core refused one; those before it are gone.
    public bool DeleteArchived(IReadOnlyList<ArchivedItem> items)
    {
        var deleted = items.Count > 0 && Attempt(() => Store.DeleteArchived(items));
        Reload();
        return deleted;
    }
}
