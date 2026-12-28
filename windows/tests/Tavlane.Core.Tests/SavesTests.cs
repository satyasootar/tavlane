using Xunit;

namespace Tavlane.Core.Tests;

public sealed class SavesTests
{
    [Fact]
    public void ATextBothChangedWaitsUntilOneIsPicked()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(one => one.AgentSession == AgentSession.None);
        using var agent = ProjectStore.Open(temp.Path);
        agent.UpdateTask(task with { Notes = "Theirs" });
        Assert.True(model.PollOutsideChanges());

        // Typed from the notes as they were: the title is saved, the notes wait.
        OpenConflict? heard = null;
        var edit = model.SaveTexts(task, task with { Title = "Renamed", Notes = "Mine" }, picked: (conflict, mine) => heard = mine ? conflict : null);
        Assert.Equal(("Renamed", "Theirs"), (edit!.Task.Title, edit.Task.Notes));
        var open = Assert.Single(model.Conflicts);
        Assert.Equal(("Description", "Mine", "Theirs"), (open.FieldTitle, open.Text.Mine, open.Text.Theirs));
        Assert.True(open.Text.At > 0);

        model.Pick(open, mine: true);
        Assert.Same(open, heard);
        Assert.Empty(model.Conflicts);
        Assert.Equal("Mine", model.Tasks.First(one => one.Id == task.Id).Notes);

        // Theirs: nothing is written.
        agent.UpdateTask(agent.Task(task.Id)! with { Notes = "Theirs again" });
        var stale = model.Tasks.First(one => one.Id == task.Id);
        model.SaveTexts(stale, stale with { Notes = "Mine again" });
        model.Pick(Assert.Single(model.Conflicts), mine: false);
        Assert.Equal("Theirs again", model.Store.Task(task.Id)!.Notes);
        // Until its message goes, what I typed can still be the one that is kept.
        model.Toasts.Current!.Buttons[0].Run();
        Assert.Equal("Mine again", model.Store.Task(task.Id)!.Notes);

        model.Toasts.Dismiss("conflict-kept");

        // A task that is gone: what was typed is in the message.
        agent.DeleteTask(task.Id);
        Assert.Null(model.SaveTexts(stale, stale with { Notes = "Written late" }));
        Assert.Equal(("task-gone", "Written late"), (model.Toasts.Current?.Id, model.Toasts.Current?.Details));
    }

    [Fact]
    public void AnAgentThatFinishesIsSaidOnce()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(one => one.Status == TaskStatus.Todo && one.AgentSession == AgentSession.None);
        using var agent = ProjectStore.Open(temp.Path);
        agent.ClaimTask(task.Id, "claude");
        Assert.True(model.PollOutsideChanges());
        Assert.Null(model.Toasts.Current);
        agent.SetTaskStatus(task.Id, TaskStatus.Done);
        Assert.True(model.PollOutsideChanges());
        Assert.Equal($"claude finished {model.Identifier(task)}", model.Toasts.Current?.Title);
        model.Toasts.Current!.Buttons[0].Run();
        Assert.Equal((task.Id, (Toast?)null), (model.SelectedTaskId, model.Toasts.Current));
    }

    [Fact]
    public void ABackupTakesThePlaceOfAStoreThatCannotBeOpened()
    {
        using var temp = new TempStore(seeded: true);
        var folder = Directory.CreateTempSubdirectory("tavlane-restore").FullName;
        try
        {
            var path = Path.Combine(folder, "Tavlane.sqlite");
            File.WriteAllText(path, "not a database, and long enough to be read as a broken one");
            Directory.CreateDirectory(Backups.Folder(path));
            File.WriteAllText(Path.Combine(Backups.Folder(path), "OpenBoard 2026-12-24T14-05-00.json"), temp.Store.ExportJson().Replace("\"tavlane\"", "\"openboard\""));
            // One from after the new name counts as newer, whatever its time.
            var renamed = Path.Combine(Backups.Folder(path), "Tavlane 2026-12-23T14-05-00.json");
            File.WriteAllText(renamed, "{}");
            Assert.Equal([renamed, Path.Combine(Backups.Folder(path), "OpenBoard 2026-12-24T14-05-00.json")], Backups.Files(path));
            Assert.Equal("Dec 23, 14:05", Backups.Title(renamed));
            var backup = Backups.Files(path)[1];
            Assert.Equal("Dec 24, 14:05", Backups.Title(backup));
            Backups.Restore(path, backup);
            using var store = ProjectStore.Open(path);
            Assert.Equal(temp.Store.Projects(true).Count, store.Projects(true).Count);
            Assert.Single(Directory.GetFiles(folder, "*.unreadable-*"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
