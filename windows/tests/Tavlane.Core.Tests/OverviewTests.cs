using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public class OverviewTests
{
    [Theory]
    [InlineData("", "", 0)]
    [InlineData("A quiet site.", "A quiet site.", 13)]
    [InlineData("A **quiet** site,\nwith [notes](https://a.b).\n\n## How\n- Astro", "A quiet site, with notes.", 46)]
    // A list or a heading right under the paragraph ends it.
    [InlineData("Rules:\n- one", "Rules:", 7)]
    // Notes that begin with a heading, a list, or code are all brief.
    [InlineData("# Site\n\nText", "", 0)]
    [InlineData("- one\n- two", "", 0)]
    [InlineData("```\ncode\n```", "", 0)]
    public void TheFirstParagraphIsTheSummary(string notes, string summary, int briefStart) =>
        Assert.Equal((summary, briefStart), ProjectOverview.Split(notes));

    [Fact]
    public void ALongFirstParagraphIsPartOfTheBrief()
    {
        var notes = string.Join(' ', Enumerable.Repeat("word", 10_000));
        Assert.Equal(("", 0), ProjectOverview.Split(notes));
        Assert.True(ProjectOverview.HasBrief(notes));
        Assert.False(ProjectOverview.HasBrief("Only a summary.\n\n"));
    }

    [Theory]
    [InlineData("A quiet site.", "Astro.", "A quiet site.\n\nAstro.")]
    [InlineData("Rules:\n", "- one", "Rules:\n\n- one")]
    [InlineData("", "# Site", "# Site")]
    [InlineData("A quiet site.\n\n", " ", "A quiet site.")]
    public void AnotherBriefKeepsTheSummary(string summary, string brief, string notes) =>
        Assert.Equal(notes, ProjectOverview.Join(summary, brief));

    [Fact]
    public void NextIsLateThenTodayThenTheTopOfToDo()
    {
        TaskItem Task(string id, TaskStatus status, string? due = null, Priority priority = Priority.None, long order = 0) =>
            new() { Id = id, Status = status, DueDate = due, Priority = priority, SortOrder = order };
        var tasks = new[]
        {
            Task("done", TaskStatus.Done, Day.DaysFromToday(-9)),
            Task("backlog", TaskStatus.Backlog, null, Priority.Urgent),
            Task("doing", TaskStatus.Doing),
            Task("second", TaskStatus.Todo, null, Priority.Low, 1),
            Task("first", TaskStatus.Todo, null, Priority.High, 2),
            Task("dated", TaskStatus.Todo, Day.DaysFromToday(5), Priority.High, 3),
            Task("today", TaskStatus.Doing, Day.Today),
            Task("late", TaskStatus.Backlog, Day.DaysFromToday(-2)),
            Task("later", TaskStatus.Todo, Day.DaysFromToday(-1), Priority.Urgent),
        };
        Assert.Equal(new[] { "late", "later", "today" }, ProjectOverview.Next(tasks).Select(task => task.Id));
        Assert.Equal(new[] { "late", "later", "today", "dated", "first", "second" }, ProjectOverview.Next(tasks, 9).Select(task => task.Id));
    }

    [Fact]
    public void ProgressGoesFromDoneBackToTheBacklog()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var parts = ProjectOverview.Parts(model.Lanes, model.Tasks);
        Assert.Equal(model.Tasks.Count, parts.Sum(part => part.Count));
        Assert.Equal(TaskStatus.Done, parts[0].Lane.Status);
        Assert.All(parts, part => Assert.True(part.Count > 0));
        var rank = parts.Select(part => part.Lane.Status switch { TaskStatus.Done => 3, TaskStatus.Doing => 2, TaskStatus.Todo => 1, _ => 0 }).ToList();
        Assert.Equal(rank.OrderByDescending(value => value), rank);
    }

    [Fact]
    public void ATaskOpensInThePanelOnTheOverview()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.ProjectTab = ProjectTab.Overview;
        Assert.False(model.ShowsInspector);
        model.SelectedTaskId = model.Tasks[0].Id;
        Assert.True(model.ShowsInspector);
        Assert.Equal(ProjectTab.Overview, model.ProjectTab);
    }

    [Fact]
    public void AFolderThatIsNoRepositoryIsRefused()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var project = model.Projects[0].Id;
        Assert.Null(model.RepositoryOf(project));
        Assert.False(model.SetRepository(project, Path.Combine(Path.GetTempPath(), "no-such-folder")));
        Assert.NotNull(model.ErrorMessage);
        Assert.Null(model.RepositoryOf(project));
        Assert.True(model.SetRepository(project, null));
        // Nothing was linked, so there is nothing to say or to take back.
        Assert.Null(model.Toasts.Current);
    }

    [Fact]
    public void APathUnderTheHomeFolderIsShort()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal("~/code/website", ProjectOverview.ShortPath(Path.Combine(home, "code", "website")));
        Assert.Equal("D:/work", ProjectOverview.ShortPath("D:/work"));
        Assert.Contains("tavlane project-edit WEB --notes", ProjectOverview.BriefRequest("Site", "WEB", "D:/work"));
    }
}
