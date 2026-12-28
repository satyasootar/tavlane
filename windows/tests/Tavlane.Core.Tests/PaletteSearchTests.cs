using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public class PaletteSearchTests
{
    private static int? Rank(string text, string title, string id = "WEB-7", string notes = "") =>
        SearchRank.Of(text, text.Split(' ', StringSplitOptions.RemoveEmptyEntries), title, id,
            word => "Website".Contains(word, StringComparison.OrdinalIgnoreCase), word => notes.Contains(word, StringComparison.OrdinalIgnoreCase));

    [Theory]
    [InlineData("web-7", SearchRank.Exact)]
    [InlineData("write", SearchRank.Starts)]
    [InlineData("page about", SearchRank.WordStarts)]
    [InlineData("bout", SearchRank.InTitle)]
    [InlineData("about team", SearchRank.Elsewhere)]
    // The project only narrows: another word has to hit the task.
    [InlineData("website about", SearchRank.WordStarts)]
    [InlineData("website", null)]
    [InlineData("about nothing", null)]
    public void RanksAsTheCoreDoes(string text, int? rank) => Assert.Equal(rank, Rank(text, "Write the About page", notes: "Who is on the team"));

    [Fact]
    public void FindsAnyScriptAndMarksWhatMatched()
    {
        Assert.Equal(SearchRank.WordStarts, Rank("töne", "Schöne Töne"));
        Assert.Equal(SearchRank.InTitle, Rank("東京", "新しい東京の章"));
        Assert.Equal(SearchRank.WordStarts, Rank("लिखो", "अध्याय लिखो"));
        Assert.Equal([("Write the ", false), ("Abo", true), ("ut page", false)], SearchRank.Pieces("Write the About page", ["abo"]));
        Assert.Equal([("Write", false)], SearchRank.Pieces("Write", []));
    }

    private static (PaletteSearch Search, AppModel Model) Open(TempStore temp)
    {
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects.First(project => project.Key == "WEB").Id);
        var search = new PaletteSearch(model, () =>
            [PaletteCommand.Of(model, "new-task", "New Task", "Ctrl+N", () => { }), .. PaletteCommand.Extras(model)]);
        search.Open("");
        return (search, model);
    }

    [Fact]
    public void BeforeTypingItOffersWhatWasOpenedAndCommandsThatFit()
    {
        using var temp = new TempStore(seeded: true);
        var (search, model) = Open(temp);
        var (first, second) = (model.Tasks[0], model.Tasks[1]);
        model.SelectedTaskId = first.Id;
        model.SelectedTaskId = second.Id;
        search.Open("");
        // The open one is not offered again; the one before it comes first.
        Assert.Equal("t-" + first.Id, search.Rows[0].Id);
        Assert.DoesNotContain(search.Rows, row => row.Id == "t-" + second.Id);
        Assert.Contains(search.Rows, row => row.Id == "a-change-status");
        Assert.False(search.Waits);
        // Tasks, designs, commands, and projects, filled up with what is next where little was used.
        Assert.Equal(["Tasks", "Commands", "Projects"], search.Rows.Select(row => row.Group).Distinct());
        Assert.Equal(3, search.Rows.Count(row => row.Group == "Tasks"));
        Assert.DoesNotContain(search.Rows, row => row.Id == "p-" + model.SelectedProject!.Id);
        // A command that was used is offered first of its group.
        model.Used(PaletteCommand.Extras(model).First(command => command.Id.StartsWith("appearance-", StringComparison.Ordinal)));
        search.Open("");
        Assert.StartsWith("a-appearance-", search.Rows.First(row => row.Group == "Commands").Id);
        // Kept for the next start.
        model.SaveRecent();
        Assert.Contains(first.Title, model.Settings.String(SettingKey.RecentlyOpened));
    }

    [Fact]
    public void PrefixesNarrowAndACommandAsksASecondThing()
    {
        using var temp = new TempStore(seeded: true);
        var (search, model) = Open(temp);
        search.Type("> new");
        Assert.All(search.Rows, row => Assert.IsType<PaletteCommand>(row.Target));
        Assert.Null(search.Question);
        search.Type("#");
        Assert.All(search.Rows, row => Assert.True(row.Target is Module or TaskLabel));
        search.Type("@");
        Assert.All(search.Rows, row => Assert.True(((TaskItem)row.Target!).AgentSession.Holds()));

        model.SelectedTaskId = model.Tasks[0].Id;
        search.Open("change st");
        var command = Assert.IsType<PaletteCommand>(search.Rows.First(row => row.Id == "a-change-status").Target);
        search.Into(command);
        Assert.All(search.Rows, row => Assert.IsType<Lane>(((PaletteCommand)row.Target!).Shows));
        search.Type("don");
        Assert.Equal("Done", search.Current!.Title);
        search.Type("");
        Assert.True(search.Back());
        Assert.False(search.Back());
    }

    [Fact]
    public void TheCoreAddsUnderWhatShowsAndAnOldAnswerIsDropped()
    {
        using var temp = new TempStore(seeded: true);
        var (search, model) = Open(temp);
        var other = model.Projects.First(project => project.Key != "WEB");
        temp.Store.CreateTask(temp.Store.Lanes(other.Id)[0].Id, "Read about zebras", false);
        search.Type("about");
        var before = search.Rows.Select(row => row.Id).ToList();
        search.Move(1);
        var chosen = search.Chosen;
        var question = search.Question!;
        var answer = PaletteSearch.Ask(temp.Store, question, model.Projects);
        Assert.True(search.Take(answer, question));
        Assert.Equal(chosen, search.Chosen);
        Assert.Equal(before[0], search.Rows[0].Id);
        Assert.Contains(search.Rows, row => row.Title == "Read about zebras");
        Assert.True(search.Rows.Count <= PaletteSearch.InAll + 1);

        search.Type("zebras");
        Assert.False(search.Take(answer, question));
        Assert.Empty(search.Rows);
        Assert.True(search.Waits);
        Assert.True(search.Take(PaletteSearch.Ask(temp.Store, "zebras", model.Projects), "zebras"));
        Assert.Equal("Read about zebras", search.Current!.Title);

        search.Type("no such thing");
        Assert.Empty(search.Rows);
        search.Take(PaletteSearch.Ask(temp.Store, "no such thing", model.Projects), "no such thing");
        Assert.Equal(Found.Add, Assert.Single(search.Rows).Id);
    }

    [Fact]
    public void ShowAllTasksIsAFilterOnTheList()
    {
        using var temp = new TempStore(seeded: true);
        var (_, model) = Open(temp);
        model.ShowTasksWith("about page");
        Assert.Equal(WorkLayout.List, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        Assert.Contains(model.Tasks.Where(model.MatchesFilters), task => task.Title == "Write the About page");
        Assert.DoesNotContain(model.Tasks.Where(model.MatchesFilters), task => task.Title == "Compress hero images");
        Assert.Equal("text", Assert.Single(model.ActiveFilters()).Id);
        model.ClearFilters();
        Assert.False(model.HasActiveFilters);
    }
}
