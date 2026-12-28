namespace Tavlane.Core;

/// <summary>One text of a task that the person and someone else changed at once (the core's `save_task_edit`).</summary>
public sealed record TextConflict
{
    /// `title`, `notes`, or `how to test`.
    public string Field { get; set; } = "";
    public string Mine { get; set; } = "";
    public string Theirs { get; set; } = "";
    public string Actor { get; set; } = "";
    public long At { get; set; }
}

/// <summary>What a save did: the task as it is now, and the texts it did not write.</summary>
public sealed record TaskEdit
{
    public TaskItem Task { get; set; } = new();
    public List<TextConflict> Conflicts { get; set; } = new();
}

/// <summary>A conflict that waits for the person: `Task` has the other text; `Picked` hears which one was kept.</summary>
public sealed record OpenConflict(TaskItem Task, TextConflict Text, Action<OpenConflict, bool>? Picked)
{
    /// The two fields people know by another name than History's.
    public string FieldTitle => Text.Field switch { "notes" => "Description", "how to test" => "How to test", _ => "Title" };

    internal TaskItem With(string text) => Text.Field switch
    {
        "notes" => Task with { Notes = text },
        "how to test" => Task with { HowToTest = text },
        _ => Task with { Title = text },
    };
}

public sealed partial class AppModel
{
    private readonly List<OpenConflict> conflicts = new();

    /// <summary>Texts both changed, oldest first: nothing is written until one is picked (<see cref="Pick"/>).</summary>
    public IReadOnlyList<OpenConflict> Conflicts => conflicts;

    /// <summary>
    /// Saves texts typed over a while. `from` holds the texts the fields were filled with; one that
    /// someone else changed since is not written and waits in <see cref="Conflicts"/>. Null when
    /// nothing was saved: a message says why, and the caller keeps what was typed. `again` is its Try again.
    /// </summary>
    public TaskEdit? SaveTexts(TaskItem from, TaskItem edited, Action? again = null, Action<OpenConflict, bool>? picked = null)
    {
        TaskEdit edit;
        try
        {
            edit = Store.SaveTaskEdit(from, edited);
        }
        catch (CoreException error) when (error.Kind == CoreErrorKind.NotFound)
        {
            var typed = new[] { (from.Title, edited.Title), (from.Notes, edited.Notes), (from.HowToTest, edited.HowToTest) };
            Toasts.Show(new Toast
            {
                Id = "task-gone",
                Look = ToastLook.Error,
                Title = "This task was deleted. Your text is kept here.",
                Details = string.Join("\n\n", typed.Where(pair => pair.Item1 != pair.Item2).Select(pair => pair.Item2)),
                Stays = TimeSpan.Zero,
            });
            return null;
        }
        catch (CoreException error) when (error.Kind == CoreErrorKind.Storage)
        {
            Toasts.Show(new Toast
            {
                Id = SaveFailed,
                Look = ToastLook.Error,
                Title = "Could not save. Your text is kept.",
                Details = error.Message,
                Buttons = again is null ? [] : [new ToastButton("Try again", "save-again", again)],
                Stays = TimeSpan.Zero,
            });
            return null;
        }
        catch (CoreException error)
        {
            ErrorMessage = error.UserMessage;
            return null;
        }
        Toasts.Dismiss(SaveFailed);
        var index = Tasks.ToList().FindIndex(item => item.Id == edit.Task.Id);
        if (index >= 0 && !Tasks[index].Same(edit.Task)) ReplaceLocally(edit.Task, index);
        foreach (var text in edit.Conflicts) conflicts.Add(new OpenConflict(edit.Task, text, picked));
        if (edit.Conflicts.Count > 0) Changed(nameof(Conflicts));
        return edit;
    }

    /// <summary>The id of the message that a text could not be saved; it is there while one waits.</summary>
    public const string SaveFailed = "save-failed";

    /// <summary>
    /// Keeps one of the two texts and says so. Mine is written over the one that was shown: a third one
    /// asks again. Mine was never saved when theirs is kept, so History doesn't have it: Undo writes it.
    /// </summary>
    public void Pick(OpenConflict conflict, bool mine)
    {
        if (!conflicts.Remove(conflict)) return;
        void Write()
        {
            if (SaveTexts(conflict.Task, conflict.With(conflict.Text.Mine), Write, conflict.Picked) is { Conflicts.Count: 0 })
                Toasts.Show(new Toast { Id = "conflict-kept", Title = "Your version is saved. The other one is in the history." });
        }
        if (mine) Write();
        else Happened("conflict-kept", $"The version of {conflict.Text.Actor switch { "" => "the app", "cli" => "the command line", var agent => agent }} is saved", Write);
        conflict.Picked?.Invoke(conflict, mine);
        Changed(nameof(Conflicts));
    }

    /// The store itself failed (a drive that is gone, a full disk): what is loaded stays on screen.
    private void Report(CoreException error)
    {
        if (error.Kind != CoreErrorKind.Storage)
        {
            ErrorMessage = error.UserMessage;
            return;
        }
        Toasts.Show(new Toast
        {
            Id = StoreFailed,
            Look = ToastLook.Error,
            Title = "Could not reach your data. The page shows it as it was last read.",
            Details = error.Message,
            Buttons = [new ToastButton("Try again", "store-again", () =>
            {
                Toasts.Dismiss(StoreFailed);
                Reload();
            })],
            Stays = TimeSpan.Zero,
        });
    }

    private const string StoreFailed = "store-failed";

    /// An agent finished what it held: its task went to a Done lane, or to the last of several In
    /// Progress lanes, where it waits for a look. `before` is what was loaded.
    private void SayFinished(IReadOnlyList<TaskItem> before)
    {
        var held = before.Where(task => task.AgentSession.Holds()).ToDictionary(task => task.Id);
        if (held.Count == 0) return;
        var finished = Tasks.Where(task => held.TryGetValue(task.Id, out var was) && !task.AgentSession.Holds() && task.LaneId != was.LaneId
            && (task.Status == TaskStatus.Done || IsReviewLane(task))).ToList();
        if (finished.Count == 0) return;
        var first = finished[0];
        Toasts.Show(new Toast
        {
            Id = "agent-finished",
            Look = ToastLook.Agent,
            Title = finished.Count == 1 ? $"{held[first.Id].Agent} finished {Identifier(first)}" : $"{finished.Count} tasks are finished",
            Buttons = [new ToastButton("Review", "agent-review", () =>
            {
                Toasts.Dismiss("agent-finished");
                if (Tasks.FirstOrDefault(task => task.Id == first.Id) is { } task) OpenTaskPage(task);
            })],
        });
    }

    /// <summary>
    /// The task waits for the user: it is in the last of several In Progress lanes and no agent holds
    /// it. The rule of the core's `home.rs`.
    /// </summary>
    public bool WaitsForReview(TaskItem task) => !task.AgentSession.Holds() && IsReviewLane(task);

    /// <summary>The user looked at what waits in review and it is right: the task is done, with Undo.</summary>
    public void Approve(TaskItem task)
    {
        if (LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Status == TaskStatus.Done) is { } done) MoveWithUndo(task, done, 0, $"{Identifier(task)} is done");
    }

    /// <summary>
    /// Something is missing: what the user says goes to the end of the description as a note with the
    /// date, and the task back to In Progress, in one save. Undo takes the note out again and leaves
    /// anything written since. `by` is who finished it, "" for the user.
    /// </summary>
    public bool SendBack(TaskItem task, string missing, string by)
    {
        if (missing.Trim().Length == 0 || LanesFor(task.ProjectId).FirstOrDefault(lane => lane.Status == TaskStatus.Doing) is not { } doing) return false;
        var place = Math.Max(TasksIn(LanesFor(task.ProjectId).First(lane => lane.Id == task.LaneId)).ToList().FindIndex(item => item.Id == task.Id), 0);
        var note = $"**Sent back {Day.Now().ToString("MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture)}:** {missing.Trim()}";
        if (!UpdateTasks([new() { ["id"] = Identifier(task), ["append_notes"] = note, ["status"] = doing.Name }])) return false;
        Happened("task-sent-back", by.Length > 0 ? $"Sent back. {by} sees your note first." : "Sent back with your note", () =>
        {
            if (Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now && now.Notes.Contains(note, StringComparison.Ordinal))
            {
                Save(now with { Notes = now.Notes.Replace(note, "", StringComparison.Ordinal).TrimEnd() });
            }
            RestorePlaces([(task.Id, task.LaneId, place)]);
        });
        return true;
    }

    private bool IsReviewLane(TaskItem task)
    {
        var doing = LanesFor(task.ProjectId).Where(lane => lane.Status == TaskStatus.Doing).ToList();
        return doing.Count > 1 && doing[^1].Id == task.LaneId;
    }
}
