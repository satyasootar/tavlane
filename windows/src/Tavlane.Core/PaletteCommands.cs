namespace Tavlane.Core;

/// <summary>
/// A command as Ctrl K lists it. Most come from the app's own table (`Commands.cs`), named here for
/// what they would act on; `Extras` are the ones only Ctrl K has. One with `Choices` asks a second
/// thing in the same window, and its `Run` is not called; `Shows` is the lane, priority, or module a choice stands for.
/// </summary>
public sealed record PaletteCommand(string Id, string Title, string? Shortcut, string Keywords, Action<AppModel> Run,
    Func<AppModel, List<PaletteCommand>>? Choices = null, object? Shows = null, LineIcon? Icon = null)
{
    public bool Matches(IEnumerable<string> words)
    {
        var haystack = Split(Title + " " + Keywords);
        return words.All(word => haystack.Any(part => part.StartsWith(word, StringComparison.Ordinal)));
    }

    private static List<string> Split(string text)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) current.Append(c);
            else if (current.Length > 0)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    public static string[] Words(string query) =>
        query.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// What a command of the app's table is called with a project or a task to name, and other words to find it by.
    private static readonly Dictionary<string, (string Title, string Keywords)> Known = new(StringComparer.Ordinal)
    {
        ["new-task"] = ("", "create add work item issue"),
        ["new-project"] = ("", "create add space"),
        ["import"] = ("", "load file jira linear github csv json"),
        ["export"] = ("", "save file json"),
        ["all-projects"] = ("", "list switch go"),
        ["sidebar"] = ("", "toggle"),
        ["frame"] = ("", "toggle border window"),
        ["text-larger"] = ("", "font size zoom in bigger increase"),
        ["text-smaller"] = ("", "font size zoom out decrease"),
        ["text-reset"] = ("", "font normal default 100%"),
        ["filter"] = ("", "show only type priority label module"),
        ["toggle-done"] = ("", "lanes finished"),
        ["hide-done"] = ("", "lanes finished"),
        ["copy-id"] = ("Copy id of {task}", "clipboard"),
        ["analytics"] = ("Insights for {project}", "analytics charts numbers statistics created done finished late breakdown progress"),
        ["change-icon"] = ("Change icon of {project}", "emoji symbol"),
        ["rename-project"] = ("Rename {project}", "project"),
        ["edit-theme"] = ("Edit theme of {project}", "color colour gradient grain"),
        ["project-settings"] = ("Project settings of {project}", "key labels"),
        ["new-module"] = ("New module in {project}", "create add"),
        ["export-project"] = ("Export {project}", "save file json"),
        ["archived-items"] = ("Archive", "restore archived tasks projects designs deleted trash"),
        ["archive-project"] = ("Archive {project}", "hide"),
        ["delete-project"] = ("Delete {project}", "remove"),
        ["open-task"] = ("Open {task} as a page", "full"),
        ["hand-off"] = ("", "ai agent claude copy context"),
        ["add-link"] = ("Add a link to {task}", "blocks relates evidence"),
        ["rename-task"] = ("Rename {task}", "title"),
        ["next-lane"] = ("Move {task} to the next column", "status lane"),
        ["previous-lane"] = ("Move {task} to the previous column", "status lane"),
        ["mark-done"] = ("Mark {task} as done", "complete finish close"),
        ["release-task"] = ("Take {task} back from its agent", "release claim unclaim"),
        ["archive-task"] = ("Archive {task}", "hide remove"),
        ["delete-task"] = ("Delete {task}", "remove"),
        ["agent-guide"] = ("", "help ai mcp claude"),
        ["shortcuts"] = ("", "help keys"),
        // The name before OB-72, which some still look for.
        ["about"] = ("", "tavlane version"),
    };

    /// <summary>A command of the app's table as Ctrl K shows it.</summary>
    public static PaletteCommand Of(AppModel model, string id, string title, string? shortcut, Action run, LineIcon? icon = null)
    {
        var (named, keywords) = Known.GetValueOrDefault(id, ("", ""));
        if (id == "hand-off" && HandsOff(model) is { } thing) named = $"Hand off {thing}";
        else if (named.Length > 0)
        {
            named = named.Replace("{project}", model.SpaceProject?.Name, StringComparison.Ordinal)
                .Replace("{task}", model.SelectedTask is { } task ? model.Identifier(task) : "the task", StringComparison.Ordinal);
        }
        return new PaletteCommand(id, named.Length > 0 ? named : title, shortcut is { Length: > 0 } ? shortcut : null, keywords, _ => run(), Icon: icon);
    }

    /// What Hand off is about on this page: the open task, prototype, or design page, else the project.
    private static string? HandsOff(AppModel model) => model.SelectedTask?.Title
        ?? ((model.SelectedProject ?? model.SpaceProject) is not { } project ? null
            : model.ShowsPrototype && model.OpenPrototype is { } prototype ? prototype.Name
            : model.SelectedProject is not null && model.ProjectTab == ProjectTab.Canvas && model.Canvases.List(project).FirstOrDefault(page => page.Id == model.OpenCanvasId) is { } page ? page.Name
            : project.Name);

    /// <summary>The commands the app's table doesn't have.</summary>
    public static List<PaletteCommand> Extras(AppModel model)
    {
        var commands = new List<PaletteCommand>();
        if (model.SpaceProject is { } project)
        {
            foreach (var view in new[] { ModulesView.Cards, ModulesView.List })
            {
                commands.Add(new($"modules-{AppSettings.RawValue(view)}", $"Modules as {(view == ModulesView.List ? "a list" : "cards")}", null, "view show", m =>
                    {
                        m.Settings.Set(SettingKey.ModulesView, view);
                        m.Destination = Destination.Project(project.Id);
                        m.ProjectTab = ProjectTab.Modules;
                    }));
            }
        }
        var appearance = model.Settings.Choice(SettingKey.Appearance, AppAppearance.System);
        foreach (var (value, title) in new[] { (AppAppearance.Dark, "Use dark theme"), (AppAppearance.Light, "Use light theme"), (AppAppearance.System, "Use the system's theme") })
        {
            if (value != appearance) commands.Add(new($"appearance-{AppSettings.RawValue(value)}", title, null, "appearance mode night day", m => m.Settings.Set(SettingKey.Appearance, value)));
        }
        if (model.SelectedTask is not { } task) return commands;
        var id = model.Identifier(task);
        // The task as it is when the choice is made: an agent may have changed it since the window opened.
        TaskItem Now(AppModel m) => m.Tasks.FirstOrDefault(item => item.Id == task.Id) ?? task;
        commands.Add(new("change-status", $"Change status of {id}", null, "move lane board", _ => { }, m =>
            m.LanesFor(task.ProjectId).Where(lane => lane.Id != Now(m).LaneId)
                .Select(lane => new PaletteCommand($"lane-{lane.Name}", lane.Name, null, lane.Status.Title(), n => n.MoveWithUndo(Now(n), lane, 0), Shows: lane)).ToList()));
        commands.Add(new("set-priority", $"Set priority of {id}", null, "urgent high medium low important", _ => { }, m =>
            Names.Priorities.Where(priority => priority != Now(m).Priority)
                .Select(priority => new PaletteCommand($"priority-{AppSettings.RawValue(priority)}", priority.Title(), null, "", n => n.SetPriority(priority, Now(n)), Shows: priority)).ToList()));
        if (model.ModulesFor(task.ProjectId).Count > 0)
        {
            commands.Add(new("move-to-module", $"Move {id} to a module", null, "module change", _ => { }, m =>
            {
                var choices = m.ModulesFor(task.ProjectId).Where(module => module.Id != Now(m).ModuleId)
                    .Select(module => new PaletteCommand($"module-{module.Name}", module.Name, null, "", n => n.SetModule(Now(n), module.Id), Shows: module)).ToList();
                if (Now(m).ModuleId is not null) choices.Add(new("module-none", "No module", null, "", n => n.SetModule(Now(n), null)));
                return choices;
            }));
        }
        var pinned = model.IsPinned(PinKind.Task, task.Id, task.ProjectId);
        commands.Add(new("task-pin", pinned ? $"Unpin {id} from the sidebar" : $"Pin {id} to the sidebar", null, "task", m =>
        {
            if (m.IsPinned(PinKind.Task, task.Id, task.ProjectId)) m.Unpin(PinKind.Task, task.Id);
            else m.PinItem(PinKind.Task, task.Id);
        }));
        return commands;
    }

    /// <summary>The commands offered before anything is typed: five that fit the page, best first. The ones that can't run now are passed over.</summary>
    public static IReadOnlyList<string> ForPage(AppModel model)
    {
        if (model.SelectedTask is not null) return ["hand-off", "change-status", "copy-id", "mark-done", "open-task", "set-priority"];
        if (model.ShowsPrototype) return ["hand-off", "prototype-side", "prototype-reload", "new-task", "sidebar"];
        if (model.SelectedProject is null) return ["new-task", "new-project", "all-projects", "import", "settings"];
        return model.ProjectTab switch
        {
            ProjectTab.WorkItems => ["new-task", "filter", "hide-done", "analytics", "hand-off"],
            ProjectTab.Canvas => ["design-add-prototype", "hand-off", "design-page-next", "design-page-previous", "new-task", "sidebar"],
            ProjectTab.Modules => ["new-module", "new-task", "modules-list", "modules-cards", "hand-off"],
            _ => ["new-task", "hand-off", "project-settings", "new-module", "edit-theme"],
        };
    }
}
