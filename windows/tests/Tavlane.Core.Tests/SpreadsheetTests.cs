using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public class SpreadsheetTests
{
    private static TaskItem Task(string id, Priority priority = Priority.None, string? due = null, string lane = "todo", string? module = null,
        string labels = "", TaskKind kind = TaskKind.Task, long created = 0, long? completed = null, string? commit = null, string? commitDate = null) => new()
    {
        Id = id, Title = id, Priority = priority, DueDate = due, LaneId = lane, ModuleId = module, Notes = labels, Kind = kind,
        CreatedAt = created, CompletedAt = completed, CommitId = commit, CommitDate = commitDate,
    };

    private static string[] Sorted(IReadOnlyList<TaskItem> tasks, SheetColumn column, bool descending = false) =>
        Spreadsheet.Sort(tasks, new SheetSort(column, descending), task => task.LaneId == "todo" ? 1 : task.LaneId == "doing" ? 2 : 0,
            task => task.ModuleId, task => task.Notes).Select(task => task.Id).ToArray();

    [Fact]
    public void AHeaderClickGoesUpThenDownThenBackToBoardOrder()
    {
        var up = Spreadsheet.NextSort(null, SheetColumn.Due);
        Assert.Equal(new SheetSort(SheetColumn.Due, false), up);
        var down = Spreadsheet.NextSort(up, SheetColumn.Due);
        Assert.Equal(new SheetSort(SheetColumn.Due, true), down);
        Assert.Null(Spreadsheet.NextSort(down, SheetColumn.Due));
        // Another column starts over, ascending.
        Assert.Equal(new SheetSort(SheetColumn.Priority, false), Spreadsheet.NextSort(down, SheetColumn.Priority));
    }

    [Fact]
    public void WithoutASortTheRowsKeepBoardOrder()
    {
        var tasks = new[] { Task("b"), Task("a"), Task("c") };
        Assert.Equal(new[] { "b", "a", "c" }, Spreadsheet.Sort(tasks, null, _ => 0, _ => null, _ => "").Select(task => task.Id));
    }

    [Fact]
    public void EmptyValuesComeLastBothWaysAndTiesKeepBoardOrder()
    {
        var tasks = new[]
        {
            Task("none"), Task("late", due: "2026-12-31"), Task("early", due: "2026-01-05"), Task("late-too", due: "2026-12-31"), Task("none-too"),
        };
        Assert.Equal(new[] { "early", "late", "late-too", "none", "none-too" }, Sorted(tasks, SheetColumn.Due));
        Assert.Equal(new[] { "late", "late-too", "early", "none", "none-too" }, Sorted(tasks, SheetColumn.Due, descending: true));
    }

    [Fact]
    public void EveryColumnSorts()
    {
        var tasks = new[]
        {
            Task("b", Priority.Urgent, lane: "doing", module: "Launch", labels: "Bug, Design", kind: TaskKind.Feature, created: 30, completed: 90,
                commit: "1111111111", commitDate: "2026-12-01T09:00:00+05:30"),
            Task("C", Priority.Low, lane: "backlog", module: "checkout", labels: "", kind: TaskKind.Bug, created: 10,
                commit: "2222222222", commitDate: "2026-12-01T04:00:00+00:00"),
            Task("a", Priority.None, lane: "todo", labels: "Bug", kind: TaskKind.Task, created: 20, completed: 50),
        };
        Assert.Equal(new[] { "a", "b", "C" }, Sorted(tasks, SheetColumn.Title));
        Assert.Equal(new[] { "C", "a", "b" }, Sorted(tasks, SheetColumn.Status));
        // Low to Urgent; no priority is no value.
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Priority));
        Assert.Equal(new[] { "b", "C", "a" }, Sorted(tasks, SheetColumn.Priority, descending: true));
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Type));
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Module));
        Assert.Equal(new[] { "a", "b", "C" }, Sorted(tasks, SheetColumn.Labels));
        Assert.Equal(new[] { "C", "a", "b" }, Sorted(tasks, SheetColumn.Created));
        Assert.Equal(new[] { "a", "b", "C" }, Sorted(tasks, SheetColumn.Completed));
        // By the moment, not the text: 09:00 at +05:30 is before 04:00 UTC.
        Assert.Equal(new[] { "b", "C", "a" }, Sorted(tasks, SheetColumn.Commit));
        Assert.Equal(new[] { "C", "b", "a" }, Sorted(tasks, SheetColumn.Commit, descending: true));
    }

    [Fact]
    public void TheChoicesAreKeptAsSettingsPerProject()
    {
        Assert.Equal(new SheetSort(SheetColumn.Due, true), Spreadsheet.ParseSort("due:desc"));
        Assert.Equal(new SheetSort(SheetColumn.Title, false), Spreadsheet.ParseSort("title"));
        Assert.Null(Spreadsheet.ParseSort(""));
        Assert.Null(Spreadsheet.ParseSort("nonsense:desc"));
        Assert.Equal("due:desc", Spreadsheet.FormatSort(new SheetSort(SheetColumn.Due, true)));
        Assert.Equal("", Spreadsheet.FormatSort(null));

        var hidden = Spreadsheet.ParseHidden("commit,created,title,nonsense");
        Assert.Equal(new[] { SheetColumn.Created, SheetColumn.Commit }, hidden.Order());
        Assert.Equal("created,commit", Spreadsheet.FormatHidden(hidden));
        Assert.Empty(Spreadsheet.ParseHidden(""));

        var widths = Spreadsheet.ParseWidths("title:420,labels:9999,status:x,nonsense:100,due:10");
        Assert.Equal(420, widths[SheetColumn.Title]);
        Assert.Equal(Spreadsheet.MaxWidth, widths[SheetColumn.Labels]);
        Assert.Equal(Spreadsheet.MinWidth, widths[SheetColumn.Due]);
        Assert.Equal(3, widths.Count);
        Assert.Equal("title:420,due:60,labels:600", Spreadsheet.FormatWidths(widths));

        // The order of the columns: the ones a setting doesn't name follow in their own order.
        Assert.Equal(Spreadsheet.Columns, Spreadsheet.ParseOrder(""));
        var order = Spreadsheet.ParseOrder("due,nonsense,status,title,due");
        Assert.Equal(new[] { SheetColumn.Due, SheetColumn.Status, SheetColumn.Priority }, order.Take(3));
        Assert.Equal(Spreadsheet.Columns.Length, order.Count);
        Assert.Equal("", Spreadsheet.FormatOrder(Spreadsheet.Columns));
        var moved = Spreadsheet.Moved(Spreadsheet.Columns, SheetColumn.Type, SheetColumn.Status);
        Assert.Equal(new[] { SheetColumn.Type, SheetColumn.Status }, moved.Take(2));
        Assert.Equal(moved, Spreadsheet.ParseOrder(Spreadsheet.FormatOrder(moved)));
        Assert.Equal(SheetColumn.Status, Spreadsheet.Moved(Spreadsheet.Columns, SheetColumn.Status, null)[^1]);

        // The settings are per project.
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var (first, second) = (model.Projects[0], model.Projects[1]);
        model.Destination = Destination.Project(first.Id);
        settings.Set(SettingKey.SheetSort, "due:desc");
        settings.Set(SettingKey.SheetHidden, "commit");
        settings.Set(SettingKey.SheetWidths, "title:420");
        settings.Set(SettingKey.SheetOrder, "due,status");
        model.Destination = Destination.Project(second.Id);
        Assert.Equal("", settings.String(SettingKey.SheetSort));
        // A project that never chose shows the six columns of the design; the rest wait behind the plus.
        Assert.Equal(Spreadsheet.DefaultHidden, settings.String(SettingKey.SheetHidden));
        Assert.Equal("", settings.String(SettingKey.SheetWidths));
        Assert.Equal("", settings.String(SettingKey.SheetOrder));
        // Showing every column is kept as that, not taken for never having chosen.
        settings.Set(SettingKey.SheetHidden, "");
        Assert.Equal("", settings.String(SettingKey.SheetHidden));
        model.Destination = Destination.Project(first.Id);
        Assert.Equal("due:desc", settings.String(SettingKey.SheetSort));
        Assert.Equal("commit", settings.String(SettingKey.SheetHidden));
        Assert.Equal("title:420", settings.String(SettingKey.SheetWidths));
        Assert.Equal("due,status", settings.String(SettingKey.SheetOrder));
    }

    [Fact]
    public void ATypedDateIsAWordAWeekdayADayOfAMonthOrADate()
    {
        try
        {
            // A Friday.
            Day.Now = () => new DateTime(2026, 12, 25, 10, 0, 0);
            string? Read(string text) => Spreadsheet.TryDay(text, out var day) ? day ?? "none" : null;
            Assert.Equal("2026-12-25", Read("today"));
            Assert.Equal("2026-12-26", Read(" Tomorrow "));
            // A weekday is the next one after today: Friday typed on a Friday is next week's.
            Assert.Equal("2027-01-01", Read("fri"));
            Assert.Equal("2026-12-28", Read("monday"));
            // A day without a year is the next such day.
            Assert.Equal("2027-01-03", Read("jan 3"));
            Assert.Equal("2026-12-27", Read("27 dec"));
            Assert.Equal("2026-12-25", Read("December 25"));
            Assert.Equal("2026-03-04", Read("2026-03-04"));
            Assert.Equal("none", Read(""));
            Assert.Equal("none", Read("none"));
            Assert.Null(Read("soon"));
            Assert.Null(Read("fr"));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void APastedTextIsReadForItsColumnOrRefusedWithAReason()
    {
        var lanes = new[] { "Backlog", "To Do", "In Progress" };
        var labels = new[] { "Bug", "Design" };
        var modules = new[] { "Launch" };
        (string Field, object Value)? Read(SheetColumn column, string text, out string refused) => Spreadsheet.Edit(column, text, lanes, labels, modules, out refused);

        Assert.Equal(("title", (object)"Fix it"), Read(SheetColumn.Title, " Fix it ", out _));
        Assert.Null(Read(SheetColumn.Title, "  ", out var why));
        Assert.Contains("empty", why);
        Assert.Equal(("status", (object)"In Progress"), Read(SheetColumn.Status, "in progress", out _));
        Assert.Null(Read(SheetColumn.Status, "Shipping", out why));
        Assert.Contains("Shipping", why);
        Assert.Equal(("priority", (object)"urgent"), Read(SheetColumn.Priority, "Urgent", out _));
        Assert.Equal(("priority", (object)"none"), Read(SheetColumn.Priority, "", out _));
        Assert.Null(Read(SheetColumn.Priority, "soon", out _));
        Assert.Equal(("type", (object)"bug"), Read(SheetColumn.Type, "Bug", out _));
        Assert.Null(Read(SheetColumn.Type, "", out _));
        Assert.Equal(new[] { "Design", "Bug" }, (string[])Read(SheetColumn.Labels, "design, BUG, design", out _)!.Value.Value);
        Assert.Empty((string[])Read(SheetColumn.Labels, "", out _)!.Value.Value);
        Assert.Null(Read(SheetColumn.Labels, "Bug, Perf", out why));
        Assert.Contains("Perf", why);
        Assert.Equal(("module", (object)"Launch"), Read(SheetColumn.Module, "launch", out _));
        Assert.Equal(("module", (object)""), Read(SheetColumn.Module, "", out _));
        Assert.Equal(("due", (object)"2026-03-04"), Read(SheetColumn.Due, "2026-03-04", out _));
        Assert.Equal(("start", (object)""), Read(SheetColumn.Start, "", out _));
        Assert.Null(Read(SheetColumn.Due, "soon", out _));
        Assert.Null(Read(SheetColumn.Created, "2026-03-04", out why));
        Assert.Contains("Created", why);

        // What a cell is copied as reads back as the same value.
        var task = new TaskItem { Id = "a", Title = "A", Priority = Priority.High, Kind = TaskKind.Feature, DueDate = "2026-03-04" };
        foreach (var column in new[] { SheetColumn.Title, SheetColumn.Status, SheetColumn.Priority, SheetColumn.Type, SheetColumn.Labels, SheetColumn.Module, SheetColumn.Due, SheetColumn.Start })
        {
            var text = Spreadsheet.Text(column, task, "To Do", "Launch", new[] { "Bug", "Design" });
            Assert.NotNull(Read(column, text, out _));
        }
        Assert.Equal("High", Spreadsheet.Text(SheetColumn.Priority, task, "To Do", null, Array.Empty<string>()));
        Assert.Equal("2026-03-04", Spreadsheet.Text(SheetColumn.Due, task, "To Do", null, Array.Empty<string>()));

        // A copy from a spreadsheet ends in an empty line, which is not a row.
        var block = Spreadsheet.Block("a\tb\r\nc\td\r\n");
        Assert.Equal(2, block.Count);
        Assert.Equal(new[] { "c", "d" }, block[1]);
        Assert.Single(Spreadsheet.Block("one"));
    }

    [Fact]
    public void EveryColumnHasATitleAWidthAndAKey()
    {
        Assert.Equal(Enum.GetValues<SheetColumn>().Length - 1, Spreadsheet.Columns.Length);
        Assert.DoesNotContain(SheetColumn.Title, Spreadsheet.Columns);
        Assert.Equal(Enum.GetValues<SheetColumn>().Length, Enum.GetValues<SheetColumn>().Select(column => column.Key()).Distinct().Count());
        Assert.Equal("Task", SheetColumn.Title.Title());
        Assert.Equal("Due", SheetColumn.Due.Title());
        Assert.All(Enum.GetValues<SheetColumn>(), column => Assert.InRange(column.DefaultWidth(), Spreadsheet.MinWidth, Spreadsheet.MaxWidth));
        // Room for "1c8d998 · Dec 23, 2026" in the fixed-width font: 22 characters of about 7 px and the cell's 20 px.
        Assert.True(SheetColumn.Commit.DefaultWidth() >= 22 * 7.5 + 20);
        Assert.False(SheetColumn.Commit.IsEditable());
        Assert.True(SheetColumn.Labels.IsEditable());
        Assert.Equal("1c8d998", Spreadsheet.ShortCommit("1c8d998abcdef0123456789"));
        Assert.Equal("", Spreadsheet.ShortCommit(null));
    }

    [Fact]
    public void ASaveNeverSendsTheCommitLink()
    {
        // The store answers a task with its commit; an update that carried `commit_id` back would
        // be taken as an edit of the link (and resolve the commit again, which fails offline).
        var task = Json.Read<TaskItem>("""{"id":"t1","title":"Linked","commit_id":"1c8d998abcdef","commit_date":"2026-12-23T10:00:00+05:30"}""");
        Assert.Equal("1c8d998abcdef", task.CommitId);
        Assert.Equal("2026-12-23T10:00:00+05:30", task.CommitDate);
        var sent = ProjectStore.WithoutCommit(task);
        Assert.False(sent.ContainsKey("commit_id"));
        Assert.False(sent.ContainsKey("commit_date"));
        Assert.Equal("Linked", (string?)sent["title"]);

        // Against the real store: saving an item leaves the fields as the store has them.
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var item = model.Tasks[0];
        Assert.Null(item.CommitId);
        model.Save(item with { Title = "Renamed in a cell" });
        var saved = model.Tasks.First(other => other.Id == item.Id);
        Assert.Equal("Renamed in a cell", saved.Title);
        Assert.Null(saved.CommitId);
        // A commit id that was changed is looked up; one Git doesn't know is refused, and nothing is saved.
        model.Save(saved with { CommitId = "not-a-commit", Title = "Renamed again" });
        Assert.NotNull(model.ErrorMessage);
        Assert.Equal(("Renamed in a cell", null), (model.Tasks.First(other => other.Id == item.Id).Title, model.Tasks.First(other => other.Id == item.Id).CommitId));
    }
}
