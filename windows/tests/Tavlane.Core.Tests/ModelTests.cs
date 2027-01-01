using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public class ModelTests
{
    [Fact]
    public void OpensTheLastProjectOnLaunch()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var read = temp.Store.Projects(false)[1];
        settings.Set(SettingKey.LastProjectId, read.Id);
        Assert.Equal(read.Id, temp.Model(settings).Destination.ProjectId);
        settings.Set(SettingKey.LaunchPage, LaunchPage.Home);
        Assert.True(temp.Model(settings).Destination.IsHome);
    }

    [Fact]
    public void HomeLoadsEveryProjectsTasks()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Home;
        Assert.Equal(18, model.Tasks.Count);
        Assert.Empty(model.Lanes);
    }

    [Fact]
    public void HomeShowsWhereEveryProjectStandsFromOneCall()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Home;
        var home = model.Home;

        // The seeded store: one task two days late, one due today that claude holds, one in Review.
        Assert.Equal(new[] { (HomeReason.Late, "Fix the HTTPS redirect loop"), (HomeReason.Due, "Write the About page"), (HomeReason.Review, "Contact page copy") },
            home.Today.Select(item => (item.Reason, item.Task.Title)));
        var working = Assert.Single(home.Working);
        Assert.Equal(("Write the About page", "claude"), (working.Task.Title, working.Task.Agent));
        Assert.NotNull(working.ClaimedAt);
        Assert.Equal("claude is working, started just now", HomeText.Working(working));
        // The user moved the one in Review there, so no agent finished it.
        Assert.Empty(home.Waiting);
        var waiting = new HomeWaiting { Actor = "codex", At = Day.NowMillis - 20 * 60_000 };
        Assert.Equal("codex finished 20 minutes ago. It waits for you.", HomeText.Waiting(waiting));
        Assert.Equal(new[] { "2 steps to test", "1 step to test", "All steps checked", "" },
            new[] { "- [ ] One\n- [ ] Two", "- [x] One\n- [ ] Two", "- [x] One", "Open it" }.Select(HomeText.ToTest));
        // Up next: what is in Today is not in it too, and it goes across projects.
        Assert.Equal(new[] { "Book the movers", "Notes on “Deep Work”", "Draft three case studies for the portfolio" }, home.UpNext.Select(task => task.Title));
        Assert.Equal(8, home.Recent.Count);
        Assert.All(home.Recent, item => Assert.NotEqual("", item.Change));

        Assert.Equal(model.Projects.Select(project => project.Id), home.Projects.Select(project => project.ProjectId));
        Assert.Equal(model.Tasks.Count(task => task.Status != TaskStatus.Done), home.Projects.Sum(project => project.Open));
        Assert.Equal(model.Tasks.Count(task => task.Status == TaskStatus.Done), home.Projects.Sum(project => project.Done));
        var website = home.Projects[0];
        Assert.Equal((1, Day.DaysFromToday(-2)), (website.Late, website.NextDue));
        Assert.Equal("Fix the HTTPS redirect loop", website.UpNext?.Title);

        // Kept between two draws; read again once the store has changed.
        Assert.Same(home, model.Home);
        var late = home.Today[0].Task;
        var done = temp.Store.Lanes(late.ProjectId).First(lane => lane.Status == TaskStatus.Done);
        temp.Store.MoveTask(late.Id, done.Id, 0);
        model.Reload();
        var after = model.Home;
        Assert.NotSame(home, after);
        Assert.Equal(2, after.Today.Count);
        Assert.Equal((0, website.Done + 1), (after.Projects[0].Late, after.Projects[0].Done));
        Assert.Equal((late.Id, $"moved to {done.Name}"), (after.Recent[0].Id, after.Recent[0].Change));
        Assert.NotEqual(late.Id, after.Projects[0].UpNext?.Id);
    }

    [Fact]
    public void HomeOpensWithTheLastAnswerAndThenReads()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        settings.Set(SettingKey.LaunchPage, LaunchPage.Home);
        var model = temp.Model(settings);
        Assert.False(model.IsStarting);
        model.SaveHome();
        var late = model.Home.Today[0].Task;
        temp.Store.MoveTask(late.Id, temp.Store.Lanes(late.ProjectId).First(lane => lane.Status == TaskStatus.Done).Id, 0);

        var next = temp.Model(settings);
        Assert.True(next.IsStarting);
        Assert.Empty(next.Tasks);
        Assert.Equal(late.Id, next.Home.Today[0].Task.Id);
        next.FinishStarting();
        Assert.False(next.IsStarting);
        Assert.NotEmpty(next.Tasks);
        Assert.NotEqual(late.Id, next.Home.Today[0].Task.Id);

        // A file that makes no sense is as good as none.
        File.WriteAllText(Path.ChangeExtension(temp.Path, ".home.json"), "{ not json");
        Assert.False(temp.Model(settings).IsStarting);
        // An app that opens on the last project keeps no answer.
        File.Delete(Path.ChangeExtension(temp.Path, ".home.json"));
        settings.Set(SettingKey.LaunchPage, LaunchPage.LastProject);
        settings.Set(SettingKey.LastProjectId, late.ProjectId);
        temp.Model(settings).SaveHome();
        Assert.False(File.Exists(Path.ChangeExtension(temp.Path, ".home.json")));
    }

    [Fact]
    public void HomeSaysItInWords()
    {
        HomeToday Item(HomeReason reason) => new() { Reason = reason };
        string Says(int due, int late) => HomeText.Sentence(Enumerable.Repeat(Item(HomeReason.Due), due)
            .Concat(Enumerable.Repeat(Item(HomeReason.Late), late)).Append(Item(HomeReason.Review)).ToList()).Split(". ", 2)[1];
        Assert.Equal("Nothing is due today.", Says(0, 0));
        Assert.Equal("1 task is due today and 1 is late.", Says(1, 1));
        Assert.Equal("3 tasks are due today and 2 are late.", Says(3, 2));
        Assert.Equal("2 tasks are due today.", Says(2, 0));
        Assert.Equal("1 task is late.", Says(0, 1));

        Assert.Equal("No date", HomeText.Due(null));
        Assert.Equal("1 day late", HomeText.Due(Day.DaysFromToday(-1)));
        Assert.Equal("4 days late", HomeText.Due(Day.DaysFromToday(-4)));
        Assert.Equal("Today", HomeText.Due(Day.Today));
        Assert.Equal("Tomorrow", HomeText.Due(Day.DaysFromToday(1)));
        Assert.Equal(Day.Now().AddDays(6).ToString("dddd"), HomeText.Due(Day.DaysFromToday(6)));
        Assert.Equal(Day.Label(Day.DaysFromToday(7)), HomeText.Due(Day.DaysFromToday(7)));

        Assert.Equal("now", HomeText.When(Day.NowMillis));
        Assert.Equal("Yesterday", HomeText.When(Day.NowMillis - 86_400_000));

        Assert.Equal("No tasks yet", HomeText.Fact(new HomeProject()));
        Assert.Equal("No dates", HomeText.Fact(new HomeProject { Open = 1 }));
        Assert.Equal("Due tomorrow", HomeText.Fact(new HomeProject { Open = 1, NextDue = Day.DaysFromToday(1) }));
        Assert.Equal("2 late", HomeText.Fact(new HomeProject { Open = 3, Late = 2, NextDue = Day.DaysFromToday(-1) }));

        Assert.Equal((1, 3), HomeText.Steps("Plan\n- [x] One\n- [ ] Two\n  * [ ] Three\n- not one\nText - [ ] nor this"));
        Assert.Equal((0, 0), HomeText.Steps(""));
    }

    [Fact]
    public void OnlyOnePresentationIsOpen()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.IsSearching = true;
        model.BeginNewTask();
        Assert.False(model.IsSearching);
        Assert.NotNull(model.TaskDraft);
        model.IsShowingProjectList = true;
        Assert.Null(model.TaskDraft);
        Assert.Equal(Presentation.ProjectList, model.OpenPresentation);
        model.CloseAll();
        Assert.Null(model.OpenPresentation);
    }

    [Fact]
    public void FiltersNarrowTheBoard()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        Assert.Equal(3, model.VisibleTasks(todo).Count);
        model.PriorityFilter = new() { Priority.Urgent };
        Assert.Single(model.VisibleTasks(todo));
        Assert.True(model.HasActiveFilters);
        model.ClearFilters();
        model.KindFilter = new() { TaskKind.Improvement };
        Assert.Equal("Compress hero images", model.VisibleTasks(todo).Single().Title);
        var bug = model.Labels.First(label => label.Name == "Bug");
        model.ShowWorkItems(label: bug);
        Assert.Single(model.VisibleTasks(todo));
        model.Destination = Destination.Home;
        Assert.False(model.HasActiveFilters);
    }

    [Fact]
    public void ALaneFromTheSidebarShowsOnlyThatLane()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var doing = model.BoardLanes.First(lane => lane.Status == TaskStatus.Doing);
        var inTodo = model.VisibleTasks(todo).Count;
        Assert.True(inTodo > 0 && model.VisibleTasks(doing).Count > 0);

        // It replaces the filters in use, shows as one chip, and counts in the header.
        model.PriorityFilter = new() { Priority.Urgent };
        model.ShowWorkItems(lane: todo);
        Assert.Equal(ProjectTab.WorkItems, model.ProjectTab);
        Assert.Empty(model.PriorityFilter);
        Assert.Equal(inTodo, model.VisibleTasks(todo).Count);
        Assert.Empty(model.VisibleTasks(doing));
        Assert.Equal("Status: To Do", string.Join(", ", model.ActiveFilters().Select(filter => $"{filter.Kind}: {filter.Title}")));
        Assert.Equal(inTodo, model.OpenTaskCount);

        // A Done lane asked for shows all of its items, the old ones too.
        var done = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done);
        model.ShowWorkItems(lane: done);
        Assert.Equal(model.TasksIn(done).Count, model.VisibleTasks(done, doneCutoff: long.MaxValue).Count);

        // The chip's x, another sidebar row, and leaving the project all take it off.
        model.ActiveFilters().Single().Remove();
        Assert.False(model.HasActiveFilters);
        model.ShowWorkItems(lane: todo);
        model.ShowWorkItems(module: model.Modules[0]);
        Assert.Empty(model.LaneFilter);
        model.ShowWorkItems(lane: todo);
        model.Destination = Destination.Home;
        Assert.Empty(model.LaneFilter);
    }

    [Fact]
    public void WorkItemsHeaderFollowsTheFilters()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.Equal("Tasks", ProjectTab.WorkItems.Title());
        var open = model.Tasks.Count(task => task.Status != TaskStatus.Done);
        Assert.True(open < model.Tasks.Count);
        Assert.Equal(open, model.OpenTaskCount);
        Assert.Empty(model.ActiveFilters());

        // The count follows what is added and archived.
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        model.AddTask("One more", todo);
        Assert.Equal(open + 1, model.OpenTaskCount);
        model.ArchiveTask(model.Tasks.First(task => task.Title == "One more"));
        Assert.Equal(open, model.OpenTaskCount);

        model.PriorityFilter = new() { Priority.Urgent, Priority.Low };
        model.LabelFilter = new() { model.Labels.First(label => label.Name == "Bug").Id };
        model.ModuleFilter = model.Modules.First(module => module.Name == "Launch").Id;
        Assert.Equal(new[] { "Label: Bug", "Module: Launch", "Priority: Low", "Priority: Urgent" },
            model.ActiveFilters().Select(filter => $"{filter.Kind}: {filter.Title}").Order());
        Assert.Equal(new[] { "label-Bug", "module", "priority-low", "priority-urgent" }, model.ActiveFilters().Select(filter => filter.Id).Order());
        Assert.Equal(1, model.OpenTaskCount);

        // Each chip's x takes off its own filter and leaves the others.
        model.ActiveFilters().Single(filter => filter.Id == "priority-low").Remove();
        Assert.Equal(new[] { Priority.Urgent }, model.PriorityFilter);
        model.ActiveFilters().Single(filter => filter.Id == "module").Remove();
        Assert.Null(model.ModuleFilter);
        Assert.Equal(2, model.ActiveFilters().Count);
        model.ClearFilters();
        Assert.Empty(model.ActiveFilters());
        Assert.Equal(open, model.OpenTaskCount);
    }

    [Fact]
    public void TheCountIsWhatTheViewShows()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.Settings.Set(SettingKey.DoneWindow, DoneWindow.All);
        var all = model.Tasks.Count;
        var done = model.Tasks.Count(task => task.Status == TaskStatus.Done);
        var backlog = model.Tasks.Count(task => task.Status == TaskStatus.Backlog);
        Assert.True(done > 0 && backlog > 0 && all > done + backlog);

        // Every view shows done items until Display hides them, so the chip is not the open count.
        foreach (var layout in Enum.GetValues<WorkLayout>()) Assert.Equal(all, model.ShownTaskCount(layout));
        Assert.Equal(all - done, model.OpenTaskCount);

        // Hiding the Done lane takes its items out of Kanban and List; the other views have no such switch.
        model.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Hidden);
        Assert.Equal(all - done, model.ShownTaskCount(WorkLayout.Kanban));
        Assert.Equal(all - done, model.ShownTaskCount(WorkLayout.List));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Spreadsheet));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Gantt));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Calendar));
        // Collapsed is still on the page, with its number on the band.
        model.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Collapsed);
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.List));

        // The Kanban without its backlog column; the List always has the backlog group.
        model.Settings.Set(SettingKey.ShowBacklogColumn, false);
        Assert.Equal(all - backlog, model.ShownTaskCount(WorkLayout.Kanban));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.List));

        // Done items older than the done window are not on the Kanban or in the List.
        model.Settings.Set(SettingKey.ShowBacklogColumn, true);
        model.Settings.Set(SettingKey.DoneWindow, DoneWindow.Week);
        var cutoff = DoneWindow.Week.CutoffMillis();
        var recent = model.Tasks.Count(task => task.Status != TaskStatus.Done || task.CompletedAt is not { } at || at >= cutoff);
        Assert.Equal(recent, model.ShownTaskCount(WorkLayout.Kanban));
        Assert.Equal(all, model.ShownTaskCount(WorkLayout.Spreadsheet));

        // Filters count in every view.
        model.PriorityFilter = new() { Priority.Urgent };
        var urgent = model.Tasks.Count(task => task.Priority == Priority.Urgent);
        Assert.True(urgent > 0 && urgent < all);
        Assert.Equal(urgent, model.ShownTaskCount(WorkLayout.Spreadsheet));
    }

    [Fact]
    public void AStartAfterTheDueDateIsRefusedAndShown()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(item => item.Status == TaskStatus.Todo);
        model.Save(task with { StartDate = "2026-12-20", DueDate = "2026-12-26" });
        Assert.Null(model.ErrorMessage);
        // What the date chip does when it closes with a start after the due date.
        var saved = model.Tasks.First(item => item.Id == task.Id);
        model.Save(saved with { StartDate = "2026-12-27" });
        Assert.NotNull(model.ErrorMessage);
        var after = temp.Store.Tasks(task.ProjectId).First(item => item.Id == task.Id);
        Assert.Equal(("2026-12-20", "2026-12-26"), (after.StartDate, after.DueDate));
    }

    [Fact]
    public void FoldedLanesAreKeptPerProject()
    {
        using var temp = new TempStore(seeded: true);
        var settingsPath = Path.Combine(temp.Folder, "settings.json");
        var model = temp.Model(AppSettings.Load(settingsPath));
        var (first, second) = (model.Projects[0], model.Projects[1]);
        model.Destination = Destination.Project(first.Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var doing = model.BoardLanes.First(lane => lane.Status == TaskStatus.Doing);
        Assert.False(model.IsLaneFolded(todo));
        model.SetLaneFolded(todo, true);
        model.SetLaneFolded(doing, true);
        model.SetLaneFolded(doing, false);
        Assert.True(model.IsLaneFolded(todo));
        Assert.False(model.IsLaneFolded(doing));

        model.Destination = Destination.Project(second.Id);
        // Only the Done lane, which the Done lanes setting folds.
        Assert.All(model.Lanes, lane => Assert.Equal(lane.Status == TaskStatus.Done, model.IsLaneFolded(lane)));

        // Still folded after a restart, and only in its own project.
        var again = temp.Model(AppSettings.Load(settingsPath));
        again.Destination = Destination.Project(first.Id);
        Assert.Equal(new[] { todo.Id }, again.Lanes.Where(lane => lane.Status != TaskStatus.Done && again.IsLaneFolded(lane)).Select(lane => lane.Id));
    }

    [Fact]
    public void EachDoneLaneFoldsOnItsOwn()
    {
        using var temp = new TempStore(seeded: true);
        var file = Path.Combine(temp.Folder, "settings.json");
        var model = temp.Model(AppSettings.Load(file));
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.CreateLane("Cancelled", TaskStatus.Done);
        var done = model.BoardLanes.Where(lane => lane.Status == TaskStatus.Done).ToList();
        Assert.Equal(2, done.Count);
        bool[] Folded() => done.Select(model.IsLaneFolded).ToArray();
        Assert.Equal(new[] { true, true }, Folded());

        model.SetLaneFolded(done[0], false);
        Assert.Equal(new[] { false, true }, Folded());
        model.SetLaneFolded(done[1], false);
        model.SetLaneFolded(done[0], true);
        Assert.Equal(new[] { true, false }, Folded());
        // After a restart each is as it was left.
        var again = temp.Model(AppSettings.Load(file));
        again.Destination = Destination.Project(model.Projects[0].Id);
        Assert.Equal(new[] { true, false }, done.Select(again.IsLaneFolded).ToArray());

        // The command folds both while one is open, then opens both.
        Assert.True(model.IsDoneOpen);
        model.SetDoneFolded(true);
        Assert.Equal(new[] { true, true }, Folded());
        Assert.False(model.IsDoneOpen);
        model.SetDoneFolded(false);
        Assert.Equal(new[] { false, false }, Folded());

        // Choosing the setting again counts for both.
        model.SetLaneFolded(done[0], true);
        model.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Collapsed);
        Assert.Equal(new[] { true, true }, Folded());

        // Opened while hidden: they show again, open.
        model.Settings.Set(SettingKey.DoneDisplay, DoneDisplay.Hidden);
        Assert.False(model.IsDoneOpen);
        model.SetLaneFolded(done[0], false);
        Assert.Equal(DoneDisplay.Expanded, model.Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed));
        Assert.Equal(new[] { false, false }, Folded());
    }

    [Fact]
    public void EveryViewIsInTheSwitcherWithAShortcut()
    {
        Assert.Equal(Enum.GetValues<WorkLayout>().Order(), WorkLayouts.All.Order());
        Assert.Equal("Ctrl Shift 1", WorkLayouts.All[0].Shortcut());
        Assert.Equal($"Ctrl Shift {WorkLayouts.All.Length}", WorkLayout.Gantt.Shortcut());
    }

    [Fact]
    public void CreatesWorkItemsFromDraftsAndOpensOneAsAPage()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        model.BeginNewTask();
        var draft = model.TaskDraft!;
        Assert.Equal(TaskStatus.Todo, model.Lanes.First(lane => lane.Id == draft.LaneId).Status);
        draft.Title = "Add a sitemap";
        draft.Priority = Priority.High;
        draft.LabelIds = new() { model.Labels[0].Id };
        Assert.True(model.Create(draft));
        var task = model.Tasks.Single(item => item.Title == "Add a sitemap");
        Assert.Equal(Priority.High, task.Priority);
        Assert.Single(task.LabelIds);

        // The task's full page: it takes the panel's place, steps through the list it came from, and
        // goes back to what was selected before.
        var list = model.Lanes.SelectMany(lane => model.VisibleTasks(lane)).ToList();
        var (first, second) = (list[0], list[1]);
        model.SelectedTaskId = second.Id;
        Assert.True(model.ShowsInspector);
        model.OpenTaskPage(first);
        Assert.True(model.ShowsTaskPage);
        Assert.False(model.ShowsInspector);
        model.StepTaskPage(-1);
        Assert.Equal(first.Id, model.SelectedTaskId);
        model.StepTaskPage(1);
        Assert.Equal(second.Id, model.SelectedTaskId);
        model.CloseTaskPage();
        Assert.False(model.ShowsTaskPage);
        Assert.Equal(second.Id, model.SelectedTaskId);
        Assert.True(model.ShowsInspector);
        // Another page closes it.
        model.OpenTaskPage(first);
        model.ProjectTab = ProjectTab.Overview;
        Assert.False(model.ShowsTaskPage);
        model.ProjectTab = ProjectTab.WorkItems;
        Assert.False(model.ShowsTaskPage);
        // Back is where the page was opened from: Home, or a page of the project with its panel.
        model.Destination = Destination.Home;
        model.OpenTaskPage(first);
        Assert.Equal("Home", model.BeforeTaskPage);
        model.CloseTaskPage();
        Assert.True(model.Destination.IsHome);
        model.Destination = Destination.Project(first.ProjectId);
        model.ProjectTab = ProjectTab.Modules;
        model.SelectedTaskId = second.Id;
        model.OpenTaskPage(second);
        model.CloseTaskPage();
        Assert.Equal((ProjectTab.Modules, second.Id), (model.ProjectTab, model.SelectedTaskId));
    }

    [Fact]
    public void LaneTaskRoutingOpensInlineOrFullSheetWithContext()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var backlog = model.Lanes.First(lane => lane.Status == TaskStatus.Backlog);
        var todo = model.Lanes.First(lane => lane.Status == TaskStatus.Todo);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        var done = model.Lanes.First(lane => lane.Status == TaskStatus.Done);
        var launch = model.Modules.First(module => module.Name == "Launch");

        model.BeginTaskFromLane(todo, openDetails: false);
        Assert.Equal(todo.Id, model.AddingTaskInLaneId);
        Assert.Null(model.TaskDraft);

        model.ModuleFilter = launch.Id;
        model.PriorityFilter = new() { Priority.Urgent };
        model.LabelFilter = new() { model.Labels[0].Id };
        model.BeginTaskFromLane(review, openDetails: true);
        Assert.Null(model.AddingTaskInLaneId);
        var firstDraft = model.TaskDraft!;
        Assert.Equal(web.Id, firstDraft.ProjectId);
        Assert.Equal(review.Id, firstDraft.LaneId);
        Assert.Equal(launch.Id, firstDraft.ModuleId);
        Assert.Equal(Priority.None, firstDraft.Priority);
        Assert.Empty(firstDraft.LabelIds);
        Assert.Equal(TaskKind.Task, firstDraft.Kind);

        model.BeginTaskFromLane(review, openDetails: true);
        Assert.Same(firstDraft, model.TaskDraft);

        var countBeforeCancel = model.Tasks.Count;
        model.TaskDraft = null;
        Assert.Equal(countBeforeCancel, model.Tasks.Count);

        model.ModuleFilter = "missing-module-id";
        model.BeginTaskFromLane(backlog, openDetails: true);
        Assert.Equal(backlog.Id, model.TaskDraft!.LaneId);
        Assert.Null(model.TaskDraft.ModuleId);

        model.ModuleFilter = null;
        model.BeginTaskFromLane(done, openDetails: true);
        var doneDraft = model.TaskDraft!;
        Assert.Equal(done.Id, doneDraft.LaneId);
        Assert.Null(doneDraft.ModuleId);
        doneDraft.Title = "Created at bottom";
        Assert.True(model.Create(doneDraft));
        Assert.Equal(countBeforeCancel + 1, model.Tasks.Count);
        Assert.Equal("Created at bottom", model.TasksIn(done)[^1].Title);

        settings.Set(SettingKey.NewTaskPosition, NewTaskPosition.Top);
        model.TaskDraft = null;
        model.BeginTaskFromLane(done, openDetails: true);
        var topDraft = model.TaskDraft!;
        topDraft.Title = "Created at top";
        Assert.True(model.Create(topDraft));
        Assert.Equal("Created at top", model.TasksIn(done)[0].Title);

        var staleLane = todo with { Id = "deleted-lane-id" };
        model.BeginNewTask(staleLane);
        Assert.Equal(todo.Id, model.TaskDraft!.LaneId);
    }

    [Fact]
    public void NewTasksGoWhereTheSettingSays()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        model.AddTask("Last", todo);
        Assert.Equal("Last", model.TasksIn(todo)[^1].Title);
        settings.Set(SettingKey.NewTaskPosition, NewTaskPosition.Top);
        model.AddTask("First", todo);
        Assert.Equal("First", model.TasksIn(todo)[0].Title);
    }

    [Fact]
    public void MovesTasksBetweenLanes()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var task = model.Tasks.First(item => item.Title == "Compress hero images");
        Assert.True(model.CanMoveTask(task, 1));
        model.MoveTaskByLanes(task, 1);
        Assert.Equal(TaskStatus.Doing, model.Tasks.First(item => item.Id == task.Id).Status);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        model.MoveTask(task.Id, review, 0);
        Assert.Equal(review.Id, model.TasksIn(review)[0].LaneId);
        Assert.Equal(task.Id, model.TasksIn(review)[0].Id);
    }

    [Fact]
    public void LocalTaskPatchesMatchStoreAfterReload()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var todo = model.BoardLanes.First(lane => lane.Status == TaskStatus.Todo);
        var done = model.BoardLanes.First(lane => lane.Status == TaskStatus.Done);
        var bug = model.Labels.First(label => label.Name == "Bug");

        Assert.True(model.AddTask("Blocker", todo));
        Assert.True(model.AddTask("Dependent", todo));
        var blocker = model.TasksIn(todo).Single(t => t.Title == "Blocker");
        var dependent = model.TasksIn(todo).Single(t => t.Title == "Dependent");
        model.Link(blocker.Id, LinkKind.Blocks, dependent.Id, null, "Linked");
        Assert.True(model.IsBlocked(dependent.Id));
        // Undo takes a link away, and brings a removed one back.
        model.Toasts.Current!.Buttons[0].Run();
        Assert.False(model.IsBlocked(dependent.Id));
        model.Link(blocker.Id, LinkKind.Blocks, dependent.Id, null, "Linked");
        model.DeleteItemLink(model.LinksFor(blocker.Id).Single());
        Assert.False(model.IsBlocked(dependent.Id));
        model.Toasts.Current!.Buttons[0].Run();
        Assert.True(model.IsBlocked(dependent.Id));

        model.ToggleLabel(bug, dependent);
        Assert.Contains(bug.Id, model.Tasks.Single(t => t.Id == dependent.Id).LabelIds);

        model.MoveTask(blocker.Id, done, 0);
        Assert.False(model.IsBlocked(dependent.Id));
        var beforeReloadOrder = model.TasksIn(done).Select(t => t.Id).ToList();
        model.ReloadTasks();
        Assert.Equal(beforeReloadOrder, model.TasksIn(done).Select(t => t.Id).ToList());
    }

    [Fact]
    public void RestoreSetsBackWhatWasThereBefore()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        TaskItem Now() => model.Tasks.Single(task => task.Id == model.SelectedTaskId);
        model.SelectedTaskId = model.Tasks.First(task => task.Notes.Length > 0 && task.Priority != Priority.Low).Id;
        var (notes, priority) = (Now().Notes, Now().Priority);
        TaskChange Last(string field) => model.History(Now()).Where(change => change.Field == field).MaxBy(change => change.Seq)!;
        Action? Restore(string field) => model.RestoreOf(Now(), Last(field), model.History(Now()));

        model.Save(Now() with { Notes = "Something else" });
        Restore("notes")!();
        Assert.Equal(notes, Now().Notes);
        Assert.Equal("The older description is back", model.Toasts.Current!.Title);

        // A value comes back through the entry before it; the first change of a field has none.
        model.SetPriority(Priority.Low, Now());
        model.SetPriority(Priority.Urgent, Now());
        Restore("priority")!();
        Assert.Equal(Priority.Low, Now().Priority);
        model.Toasts.Current!.Buttons[0].Run();
        Assert.Equal(Priority.Urgent, Now().Priority);
        Assert.NotEqual(priority, Now().Priority);
    }

    [Fact]
    public void DeletingALaneMovesItsTasksLeft()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var review = model.Lanes.First(lane => lane.Name == "Review");
        var receiving = model.LaneReceivingTasks(review)!;
        Assert.Equal(TaskStatus.Doing, receiving.Status);
        model.DeleteLane(review);
        Assert.DoesNotContain(model.Lanes, lane => lane.Id == review.Id);
        Assert.Contains(model.TasksIn(receiving), task => task.Title == "Contact page copy");
    }

    [Fact]
    public void AThemeThatIsBeingChosenOutlivesAReloadAndIsWrittenOnce()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        long Stored() => model.Store.Projects(false).First(project => project.Id == web.Id).ThemeIntensity;
        model.PreviewTheme(web with { ThemeIntensity = 90 });
        Assert.NotEqual(90, Stored());
        // An agent renames the project meanwhile.
        model.Store.UpdateProject(web with { Name = "Renamed" });
        model.Reload();
        Assert.Equal(("Renamed", 90L), (model.Projects[0].Name, model.Projects[0].ThemeIntensity));
        model.SaveTheme(web.Id);
        Assert.Equal(90, Stored());
        Assert.Equal("Renamed", model.Projects[0].Name);
    }

    [Fact]
    public void WhatHappensOffersUndo()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        TaskItem Now(string id) => model.Tasks.First(task => task.Id == id);
        void Undo() => model.Toasts.Current!.Buttons.Single(button => button.Title == "Undo").Run();
        var todo = model.Lanes.First(lane => lane.Status == TaskStatus.Todo);
        var done = model.Lanes.First(lane => lane.Status == TaskStatus.Done);
        var second = model.TasksIn(todo)[1];

        model.MoveWithUndo(second, done, 0);
        Assert.Equal(done.Id, Now(second.Id).LaneId);
        Undo();
        Assert.Equal(second.Id, model.TasksIn(todo)[1].Id);

        // Taking a task back leaves it with its agent again on Undo, and the agent's key still works.
        var held = model.Tasks.First(task => task.AgentSession.Holds());
        model.ReleaseTask(held);
        Assert.False(Now(held.Id).AgentSession.Holds());
        Undo();
        Assert.Equal((held.Agent, held.AgentSession), (Now(held.Id).Agent, Now(held.Id).AgentSession));

        // What waits in review: approved it is done; sent back it is in progress with the note, and
        // Undo keeps what an agent wrote in the meantime.
        var waits = model.Tasks.First(model.WaitsForReview);
        model.Approve(waits);
        Assert.Equal((TaskStatus.Done, $"{model.Identifier(waits)} is done"), (Now(waits.Id).Status, model.Toasts.Current!.Title));
        Undo();
        Assert.Equal(waits.LaneId, Now(waits.Id).LaneId);
        Assert.False(model.SendBack(waits, "  ", "codex"));
        Assert.True(model.SendBack(waits, "The second line is too long.", "codex"));
        Assert.Equal((model.Lanes.First(lane => lane.Status == TaskStatus.Doing).Id, false), (Now(waits.Id).LaneId, model.WaitsForReview(Now(waits.Id))));
        Assert.EndsWith(":** The second line is too long.", Now(waits.Id).Notes);
        Assert.Equal("Sent back. codex sees your note first.", model.Toasts.Current!.Title);
        temp.Store.UpdateTask(Now(waits.Id) with { Notes = Now(waits.Id).Notes + "\n\nShorter now." });
        model.Reload();
        Undo();
        Assert.Equal(waits.LaneId, Now(waits.Id).LaneId);
        Assert.DoesNotContain("too long", Now(waits.Id).Notes);
        Assert.EndsWith("Shorter now.", Now(waits.Id).Notes);

        // A module and a column come back with their tasks and their place, and a column's kind too.
        var module = model.Modules.First(one => model.Tasks.Any(task => task.ModuleId == one.Id));
        var inModule = model.Tasks.Where(task => task.ModuleId == module.Id).Select(task => task.Id).ToList();
        model.DeleteModule(module);
        Assert.DoesNotContain(model.Tasks, task => task.ModuleId is { } id && id == module.Id);
        Assert.Equal("Module deleted", model.Toasts.Current!.Title);
        Undo();
        Assert.Equal(inModule, model.Tasks.Where(task => task.ModuleId == module.Id).Select(task => task.Id));

        var review = model.Lanes.First(lane => lane.Name == "Review");
        var lanes = model.Lanes.Select(lane => lane.Id).ToList();
        var inReview = model.TasksIn(review).Select(task => task.Id).ToList();
        model.SetLaneStatus(TaskStatus.Todo, review);
        Assert.Equal("Tasks here now count as To Do", model.Toasts.Current!.Title);
        Undo();
        Assert.Equal(TaskStatus.Doing, model.Lanes.First(lane => lane.Id == review.Id).Status);
        model.DeleteLane(review, todo);
        Assert.Equal("Column deleted. Its tasks are in To Do.", model.Toasts.Current!.Title);
        Assert.All(inReview, id => Assert.Equal(todo.Id, Now(id).LaneId));
        Undo();
        Assert.Equal(lanes, model.Lanes.Select(lane => lane.Id));
        Assert.Equal(inReview, model.TasksIn(review).Select(task => task.Id));

        try
        {
            var now = DateTime.Now;
            Day.Now = () => now;
            model.DeleteTask(second);
            Assert.DoesNotContain(model.Tasks, task => task.Id == second.Id);
            Undo();
            Assert.Contains(model.Tasks, task => task.Id == second.Id);

            // Gone for good once ten seconds have passed and its message is gone.
            model.DeleteTask(second);
            now += AppModel.DeleteAfter;
            model.FinishDeletes();
            Assert.Contains(model.ArchivedTasks(web.Id), task => task.Id == second.Id);
            model.Toasts.Dismiss("task-deleted");
            model.FinishDeletes();
            Assert.DoesNotContain(model.ArchivedTasks(web.Id), task => task.Id == second.Id);
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void ArchiveRestoreAndDelete()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var web = model.Projects[0];
        model.Destination = Destination.Project(web.Id);
        var contact = model.Tasks.First(task => task.Title == "Contact page copy");
        model.SelectedTaskId = contact.Id;
        model.ArchiveTask(contact);
        Assert.Null(model.SelectedTaskId);
        Assert.Single(model.ArchivedTasks(web.Id));
        Assert.False(model.IsPinned(PinKind.Task, contact.Id, web.Id));

        // The Archive page: the row's words, back to the top of its lane with a message, and Undo.
        model.OpenArchive(ArchiveFilter.Tasks);
        Assert.True(model.ShowsArchive);
        var row = Assert.Single(model.Archive("contact", 0, 100).Items);
        Assert.Equal((model.Identifier(contact), "Today", "Archived today"), (row.Key, row.Fact, row.Since));
        var lane = model.Lanes.First(one => one.Id == contact.LaneId);
        Assert.Equal($"{row.Key} is back in {lane.Name}", model.RestoreArchived([row]));
        Assert.Equal(contact.Id, model.TasksIn(lane)[0].Id);
        Assert.Equal(["Open", "Undo"], model.Toasts.Current!.Buttons.Select(button => button.Title));
        model.Toasts.Current.Buttons[1].Run();
        Assert.Single(model.ArchivedTasks(web.Id));
        Assert.NotNull(model.RestoreArchived([row]));
        model.Toasts.Current!.Buttons[0].Run();
        Assert.False(model.ShowsArchive);
        Assert.Equal(contact.Id, model.SelectedTaskId);

        // In a project that is put away too: the message offers to bring that back.
        model.ArchiveTask(contact);
        model.ArchiveProject(web);
        model.OpenArchive();
        var items = model.Archive("", 0, 100).Items;
        Assert.Equal((ArchivedKind.Project, web.Key), (items[0].Kind, items[0].Key));
        Assert.NotNull(model.RestoreArchived([items.First(item => item.Id == contact.Id)]));
        Assert.Equal([$"Restore {web.Name}", "Undo"], model.Toasts.Current!.Buttons.Select(button => button.Title));
        model.Toasts.Current.Buttons[0].Run();
        Assert.Equal(web.Id, model.Projects[^1].Id);
        model.Destination = Destination.Project(web.Id);
        Assert.False(model.ShowsArchive);
        Assert.Contains(model.Tasks, task => task.Id == contact.Id);

        model.RequestDelete(contact);
        Assert.Equal(contact.Id, model.TaskPendingDeletion?.Id);
        settings.Set(SettingKey.ConfirmDeletes, false);
        model.RequestDelete(contact);
        Assert.DoesNotContain(model.Tasks, task => task.Id == contact.Id);
    }

    [Fact]
    public async Task NewProjectDraftSavesOnlyOnCreate()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        model.BeginNewProject();
        Assert.True(model.ShowsNewProject);
        model.EditDraft(draft => draft with { Name = "Garden" });
        Assert.Equal("GARDE", model.DraftKey);
        Assert.Equal(3, temp.Store.Projects(false).Count);

        // Settings lie over it; a place chosen leaves it. What was written is there the next time.
        model.OpenSettings();
        Assert.False(model.ShowsNewProject);
        model.CloseSettings();
        Assert.True(model.ShowsNewProject);
        model.Destination = Destination.Home;
        Assert.Null(model.ProjectDraft);
        model.BeginNewProject();
        Assert.Equal("Garden", model.ProjectDraft!.Name);
        model.CancelNewProject();
        Assert.False(model.ShowsNewProject);

        model.BeginNewProject();
        model.DraftKeyEdited = true;
        model.EditDraft(draft => draft with { Key = "web" });
        Assert.Contains("is used by another project", model.DraftKeyProblem());
        model.EditDraft(draft => draft with { Key = "gdn", ThemeColors = new() { "#46A758" }, Notes = "Beds and paths." });
        Assert.Null(model.DraftKeyProblem());

        // A folder that can't be linked makes no project, and the page stays.
        model.DraftFolder = Path.Combine(Path.GetTempPath(), "tavlane-not-there");
        Assert.False(await model.CreateDraftProject());
        Assert.Equal(3, temp.Store.Projects(true).Count);
        Assert.True(model.ShowsNewProject);

        model.DraftFolder = "";
        Assert.True(await model.CreateDraftProject());
        Assert.Null(model.ProjectDraft);
        var garden = model.SelectedProject!;
        Assert.Equal(("GDN", "Beds and paths."), (garden.Key, garden.Notes));
        Assert.Equal(new[] { "#46A758" }, garden.ThemeColors);
        Assert.Equal(ProjectTab.Overview, model.ProjectTab);
        Assert.Equal(garden.Id, settings.String(SettingKey.AccessCard));
        Assert.Null(model.ConnectedAgent(garden.Id));

        // The next one starts empty.
        model.BeginNewProject();
        Assert.Equal(("", "", false), (model.ProjectDraft!.Name, model.DraftFolder, model.DraftKeyEdited));
    }

    [Fact]
    public async Task AProjectStartsWithTheTasksOfAFile()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        // A file of tasks goes into the project that is made with it, and a file that says nothing makes none.
        var file = Path.Combine(temp.Folder, "field-notes.csv");
        File.WriteAllText(file, "Title,Status,Labels\nOne,Done,Bug\nTwo,,\n");
        model.BeginNewProject();
        model.DraftImports = true;
        Assert.Null(await model.ChooseDraftFile(file));
        Assert.Equal("field-notes.csv, 2 tasks", model.DraftFile!.Says);
        model.EditDraft(draft => draft with { Name = "Field Notes" });
        Assert.Equal("FIELD", model.DraftKey);
        Assert.True(await model.CreateDraftProject());
        Assert.Equal(2, model.TasksFor(model.SelectedProject!.Id).Count);
        Assert.Equal(new[] { "Backlog", "To Do", "In Progress", "Review", "Done" }, model.LanesFor(model.SelectedProject!.Id).Select(lane => lane.Name));
        model.BeginNewProject();
        Assert.False(model.DraftImports);
        File.WriteAllText(file, temp.Store.ExportJson());
        Assert.Null(await model.ChooseDraftFile(file));
        Assert.True(model.DraftFile!.Has.Projects > 0);
        File.WriteAllText(file, "nothing");
        Assert.NotNull(await model.ChooseDraftFile(file));
        model.CancelNewProject();
    }

    [Fact]
    public void WithoutAProjectNewProjectStaysUntilThereIsOne()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        model.BeginNewProject();
        model.CancelNewProject();
        Assert.True(model.ShowsNewProject);
        model.AddSampleProject();
        Assert.False(model.ShowsNewProject);
        Assert.Equal("Sample", model.SelectedProject!.Name);
        Assert.NotEmpty(model.Tasks);
        Assert.DoesNotContain(model.Tasks, task => task.Agent.Length > 0);
    }

    [Fact]
    public void PinsResolveToTheirItems()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        var items = model.PinnedItems(web.Id);
        Assert.Equal("Contact page copy", items[0].Task?.Title);
        Assert.Equal("Launch", items[1].Module?.Name);
        model.MovePin(items[1].Pin.Id, 0);
        Assert.Equal("Launch", model.PinnedItems(web.Id)[0].Module?.Name);
    }

    [Fact]
    public void PicksUpOutsideChanges()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        Assert.False(model.PollOutsideChanges());
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.CreateTask(model.Lanes[1].Id, "Written by an agent", false);
        }
        model.IsDragging = true;
        Assert.False(model.PollOutsideChanges());
        model.IsDragging = false;
        Assert.True(model.PollOutsideChanges());
        Assert.Contains(model.Tasks, task => task.Title == "Written by an agent");
    }

    [Fact]
    public void SavingKeepsWhatAnAgentChangedMeanwhile()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var held = model.Tasks.First(task => task.Priority != Priority.Urgent);
        // An agent sets the priority; the model still holds the task as it was.
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.UpdateTask(held with { Priority = Priority.Urgent });
        }
        model.Save(held with { Title = "Renamed in the app" });
        var saved = model.Tasks.First(task => task.Id == held.Id);
        Assert.Equal("Renamed in the app", saved.Title);
        Assert.Equal(Priority.Urgent, saved.Priority);
    }

    [Fact]
    public void ASelectionIsChangedTogetherOrNotAtAll()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        var chosen = model.Tasks.Where(task => task.Status != TaskStatus.Done).Take(3).ToList();
        Dictionary<string, object?> Edit(TaskItem task, string priority) => new() { ["id"] = model.Identifier(task), ["priority"] = priority };
        TaskItem Now(TaskItem task) => model.Tasks.First(item => item.Id == task.Id);

        Assert.True(model.UpdateTasks(chosen.Select(task => Edit(task, "urgent")).ToList()));
        Assert.All(chosen, task => Assert.Equal(Priority.Urgent, Now(task).Priority));
        // One edit the core refuses saves none of them, and says why.
        var bad = chosen.Select(task => Edit(task, "low")).ToList();
        bad[2]["priority"] = "sometime";
        Assert.False(model.UpdateTasks(bad));
        Assert.False(string.IsNullOrEmpty(model.ErrorMessage));
        Assert.All(chosen, task => Assert.Equal(Priority.Urgent, Now(task).Priority));

        // Archived together, and back in the lanes and places they had.
        var places = chosen.Select(task => (task.Id, task.LaneId, model.TasksIn(model.Lanes.First(lane => lane.Id == task.LaneId)).ToList().FindIndex(item => item.Id == task.Id))).ToList();
        var ids = chosen.Select(task => task.Id).ToList();
        Assert.True(model.SetTasksArchived(ids, true));
        Assert.DoesNotContain(model.Tasks, task => ids.Contains(task.Id));
        Assert.True(model.SetTasksArchived(ids, false));
        var done = model.Lanes.First(lane => lane.Status == TaskStatus.Done);
        foreach (var task in chosen) model.MoveTask(task.Id, done, 0);
        model.RestorePlaces(places);
        foreach (var (id, laneId, index) in places)
        {
            var lane = model.Lanes.First(item => item.Id == laneId);
            Assert.Equal(index, model.TasksIn(lane).ToList().FindIndex(item => item.Id == id));
        }
    }

    [Fact]
    public void ErrorsShowAsMessages()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var web = model.Projects[0];
        Assert.False(model.UpdateProject(web with { Key = "READ" }));
        Assert.False(string.IsNullOrEmpty(model.ErrorMessage));
    }

    [Fact]
    public void PaletteCommandsMatchWordPrefixes()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        model.Destination = Destination.Project(model.Projects[0].Id);
        PaletteCommand Of(string id, string title) => PaletteCommand.Of(model, id, title, "Ctrl+N", () => { });
        Assert.True(Of("new-task", "New Task").Matches(PaletteCommand.Words("add wor")));
        Assert.False(Of("new-task", "New Task").Matches(PaletteCommand.Words("ork")));
        Assert.Equal($"Insights for {model.Projects[0].Name}", Of("analytics", "Insights").Title);
        Assert.DoesNotContain(PaletteCommand.Extras(model), command => command.Id == "change-status");

        var task = model.Tasks.First(item => item.Status == TaskStatus.Todo);
        model.SelectedTaskId = task.Id;
        Assert.Equal($"Rename {model.Identifier(task)}", Of("rename-task", "Rename").Title);
        var status = PaletteCommand.Extras(model).Single(command => command.Id == "change-status").Choices!(model);
        Assert.DoesNotContain(status, choice => choice.Shows is Lane lane && lane.Id == task.LaneId);
        status.Single(choice => choice.Title == "Done").Run(model);
        Assert.Equal(TaskStatus.Done, model.Tasks.First(item => item.Id == task.Id).Status);
    }

    [Fact]
    public void SwitchingProjectsKeepsBoardLayoutAndBacklogColumn()
    {
        using var temp = new TempStore(seeded: true);
        var settingsPath = Path.Combine(temp.Folder, "settings.json");
        var settings = AppSettings.Load(settingsPath);
        var model = temp.Model(settings);
        var school = model.Projects[0];
        var main = model.Projects[1];

        model.Destination = Destination.Project(school.Id);
        Assert.Equal(school.Id, model.Settings.BoardProjectId);
        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.List);
        model.Settings.Set(SettingKey.ShowBacklogColumn, false);

        model.Destination = Destination.Project(main.Id);
        Assert.Equal(main.Id, model.Settings.BoardProjectId);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.True(model.Settings.Bool(SettingKey.ShowBacklogColumn));
        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban);
        model.Settings.Set(SettingKey.ShowBacklogColumn, true);

        model.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.List, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.Kanban));
        Assert.False(model.Settings.Bool(SettingKey.ShowBacklogColumn));

        model.Settings.Set(SettingKey.WorkLayout, WorkLayout.Kanban);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        model.Destination = Destination.Project(main.Id);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        model.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.Kanban, model.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));

        var reloaded = AppSettings.Load(settingsPath);
        var again = temp.Model(reloaded);
        again.Destination = Destination.Project(school.Id);
        Assert.Equal(WorkLayout.Kanban, again.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.False(again.Settings.Bool(SettingKey.ShowBacklogColumn));
        again.Destination = Destination.Project(main.Id);
        Assert.Equal(WorkLayout.Kanban, again.Settings.Choice(SettingKey.WorkLayout, WorkLayout.List));
        Assert.True(again.Settings.Bool(SettingKey.ShowBacklogColumn));
    }

    [Fact]
    public void BackupsKeepTheNewestFourteen()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            for (var day = 0; day < 16; day++)
            {
                Day.Now = () => start.AddDays(day);
                Assert.True(Backups.RunIfDue(model));
                Assert.False(Backups.RunIfDue(model));
            }
            var files = Directory.GetFiles(Backups.Folder(temp.Path), "*.json");
            Assert.Equal(Backups.Kept, files.Length);
            Assert.Contains(files, file => file.EndsWith("Tavlane 2026-01-16T09-00-00.json"));
            settings.Set(SettingKey.AutomaticBackups, false);
            Day.Now = () => start.AddDays(40);
            Assert.False(Backups.RunIfDue(model));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public async Task BackgroundBackupWritesFileAndRespectsSchedule()
    {
        using var temp = new TempStore(seeded: true);
        var settings = AppSettings.InMemory();
        var now = new DateTime(2026, 2, 1, 10, 0, 0);
        try
        {
            Day.Now = () => now;
            string? error = null;
            Assert.True(await Backups.RunIfDueAsync(temp.Path, settings, msg => error = msg));
            Assert.Null(error);
            Assert.Single(Directory.GetFiles(Backups.Folder(temp.Path), "*.json"));
            Assert.False(await Backups.RunIfDueAsync(temp.Path, settings, msg => error = msg));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void ActorsGetTheirProviderFromTheCoreAndAnAppItemIsYours()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        // One table, in the core: the app only asks.
        Assert.Equal(("claude", "Claude"), (model.ProviderOf("Claude-Code").Id, model.ProviderOf("claude-code").Name));
        Assert.Equal("Claude · claude-code", model.ActorTitle("claude-code"));
        Assert.Equal("Claude", model.ActorTitle("claude"));
        Assert.Equal("OpenAI · codex", model.ActorTitle("codex"));
        Assert.Equal("my-bot", model.ActorTitle(" my-bot "));
        Assert.Equal("agent", model.ProviderOf("my-bot").Id);
        Assert.Equal("You", model.ActorTitle(""));
        Assert.Equal("Command line", model.ActorTitle("cli"));

        // What the app makes and finishes has no actor: it is yours.
        var project = temp.Store.CreateProject("Agents");
        var lanes = temp.Store.Lanes(project.Id);
        var task = temp.Store.CreateTask(lanes.First(lane => lane.Status == TaskStatus.Todo).Id, "Mine", atTop: false);
        Assert.Equal(("", ""), (task.CreatedBy, task.CompletedBy));
        Assert.Equal("you", model.ProviderOf(task.CreatedBy).Id);
        var done = temp.Store.MoveTask(task.Id, lanes.First(lane => lane.Status == TaskStatus.Done).Id, 0);
        Assert.Equal(TaskStatus.Done, done.Status);
        Assert.Equal("", done.CompletedBy);
        Assert.True(AppSettings.InMemory().Bool(SettingKey.ShowAgents));
        Assert.Contains(SettingKey.ShowAgents, BoardSettings.Keys);
    }
}
