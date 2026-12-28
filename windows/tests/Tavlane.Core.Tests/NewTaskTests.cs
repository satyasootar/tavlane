using Tavlane.Core;
using Xunit;
using TaskStatus = Tavlane.Core.TaskStatus;

namespace Tavlane.Core.Tests;

public sealed class NewTaskTests
{
    private static readonly Module[] Modules = { new() { Id = "m1", Name = "Blog" }, new() { Id = "m2", Name = "Design System" }, new() { Id = "m3", Name = "Design" } };
    private static readonly TaskLabel[] Labels = { new() { Id = "l1", Name = "Bug" }, new() { Id = "l2", Name = "Needs review" }, new() { Id = "l3", Name = "Blog posts" } };

    // Friday, 25 December 2026.
    private static T On<T>(Func<T> read)
    {
        var now = Day.Now;
        Day.Now = () => new DateTime(2026, 12, 25, 10, 42, 0);
        try { return read(); }
        finally { Day.Now = now; }
    }

    [Theory]
    [InlineData("", "", null, null, null, "")]
    [InlineData("   ", "   ", null, null, null, "")]
    [InlineData("Write the post", "Write the post", null, null, null, "")]
    [InlineData("Write the post !high", "Write the post", "High", null, null, "")]
    [InlineData("!urgent Fix the login", "Fix the login", "Urgent", null, null, "")]
    [InlineData("Fix !LOW the login", "Fix the login", "Low", null, null, "")]
    [InlineData("Tidy up !medium", "Tidy up", "Medium", null, null, "")]
    [InlineData("Buy !important book", "Buy !important book", null, null, null, "")]
    [InlineData("Wow!high five", "Wow!high five", null, null, null, "")]
    [InlineData("Mind the ! sign", "Mind the ! sign", null, null, null, "")]
    [InlineData("Ship it !high !low", "Ship it !low", "High", null, null, "")]
    [InlineData("Fix bug #42", "Fix bug #42", null, null, null, "")]
    [InlineData("Write a post #blog", "Write a post", null, null, "m1", "")]
    [InlineData("New buttons #Design System", "New buttons", null, null, "m2", "")]
    [InlineData("New buttons #Design tokens", "New buttons tokens", null, null, "m3", "")]
    [InlineData("Move it #Blogs", "Move it #Blogs", null, null, null, "")]
    [InlineData("Move it #Blog posts", "Move it", null, null, null, "l3")]
    [InlineData("Crash on start #Bug #Needs review", "Crash on start", null, null, null, "l1,l2")]
    [InlineData("Move it #Blog #Design", "Move it #Design", null, null, "m1", "")]
    [InlineData("Send the invoice tomorrow", "Send the invoice", null, "2026-12-26", null, "")]
    [InlineData("Send the invoice today", "Send the invoice", null, "2026-12-25", null, "")]
    [InlineData("Send the invoice Monday", "Send the invoice", null, "2026-12-28", null, "")]
    [InlineData("Send the invoice fri", "Send the invoice", null, "2027-01-01", null, "")]
    [InlineData("Send the invoice jan 3", "Send the invoice", null, "2027-01-03", null, "")]
    [InlineData("Send the invoice feb 30", "Send the invoice feb 30", null, null, null, "")]
    [InlineData("Go to step 3", "Go to step 3", null, null, null, "")]
    [InlineData("Lie in the sun", "Lie in the sun", null, null, null, "")]
    [InlineData("Plan tomorrow meeting notes", "Plan tomorrow meeting notes", null, null, null, "")]
    [InlineData("Plan tomorrow !high meeting notes", "Plan meeting notes", "High", "2026-12-26", null, "")]
    [InlineData("Write the post !high tomorrow #Blog", "Write the post", "High", "2026-12-26", "m1", "")]
    [InlineData("Tomorrow", "Tomorrow", null, null, null, "")]
    [InlineData("!high #Blog", "!high #Blog", null, null, null, "")]
    public void ReadsTheFactsInATitle(string typed, string title, string? priority, string? due, string? module, string labels)
    {
        var read = On(() => TitleFacts.Read(typed, Modules, Labels));
        Assert.Equal(title, read.Title);
        Assert.Equal(priority, read.Priority?.ToString());
        Assert.Equal(due, read.Due);
        Assert.Equal(module, read.Module?.Id);
        Assert.Equal(labels, string.Join(',', read.Labels.Select(label => label.Id)));
        Assert.Equal(title != typed, read.Any);
    }

    [Fact]
    public void SaysWhatItRead()
    {
        On(() =>
        {
            var read = TitleFacts.Read("Write it !high tomorrow #Blog", Modules, Labels);
            Assert.Equal("Read from the title: High, due tomorrow, in Blog.", read.Says(DraftFacts.None));
            Assert.Equal("Read from the title: due tomorrow.", read.Says(DraftFacts.Priority | DraftFacts.Module));
            Assert.Equal(new[] { "!high", "tomorrow", "#Blog" }, read.Words.Select(word => "Write it !high tomorrow #Blog".Substring(word.Start, word.Length)));
            return 0;
        });
        Assert.Equal(new[] { "One", "Two", "Three", "Four 4." }, TitleFacts.Lines("- One\r\n* [ ] Two\r\n\r\n3. Three\n  Four 4.\n"));
    }

    [Fact]
    public void KeepsADraftAndMakesTheTaskItsTitleSays()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var module = model.Modules[0];

        // Nothing written: nothing kept. Something written: it is there the next time, in the lane asked for.
        model.BeginNewTask();
        model.TaskDraft = null;
        Assert.Null(model.KeptDraft);
        model.BeginNewTask();
        var draft = model.TaskDraft!;
        draft.Title = $"Half a thought !high tomorrow #{module.Name}";
        model.IsSearching = true;
        Assert.Null(model.TaskDraft);
        model.BeginNewTask();
        Assert.False(model.IsSearching);
        Assert.Same(draft, model.TaskDraft);
        Assert.NotNull(draft.KeptAt);

        // A fact chosen by hand wins, and the words leave the title.
        draft.Priority = Priority.Low;
        draft.ByHand = DraftFacts.Priority;
        Assert.True(model.Create(draft));
        var made = model.Tasks.Single(task => task.Id == draft.MadeTaskId);
        Assert.Equal(("Half a thought", Priority.Low, Day.DaysFromToday(1), module.Id), (made.Title, made.Priority, made.DueDate, made.ModuleId));
        model.TaskDraft = null;
        Assert.Null(model.KeptDraft);

        // Kept as text, the title stays as it was typed.
        model.BeginNewTask(null, item => (item.Title, item.KeepsTitle) = ("Say !high", true));
        Assert.True(model.Create(model.TaskDraft!));
        Assert.Contains(model.Tasks, task => task is { Title: "Say !high", Priority: Priority.None });

        // A task a line, in their order, and Clear leaves nothing behind.
        model.BeginNewTask(null, item => item.Title = "One Two");
        Assert.Equal(2, model.CreateEach(model.TaskDraft!, new[] { "One", "Two" }));
        var todo = model.Lanes.First(lane => lane.Status == TaskStatus.Todo);
        Assert.Equal(new[] { "One", "Two" }, model.TasksIn(todo).TakeLast(2).Select(task => task.Title));
        model.BeginNewTask(todo);
        model.TaskDraft!.Notes = "Not this";
        model.ClearDraft();
        Assert.Equal("", model.TaskDraft!.Notes);
        Assert.Null(model.KeptDraft);

        // A start after the due date is refused and writes nothing.
        var count = model.Tasks.Count;
        (model.TaskDraft.Title, model.TaskDraft.StartDate, model.TaskDraft.DueDate) = ("Backwards", "2026-12-27", "2026-12-25");
        Assert.False(model.Create(model.TaskDraft));
        Assert.Equal(count, model.Tasks.Count);
    }
}
