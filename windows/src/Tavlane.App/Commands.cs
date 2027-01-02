using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

public sealed record AppCommand(
    string Id,
    string Title,
    LineIcon? Icon,
    VirtualKey Key,
    VirtualKeyModifiers Modifiers,
    Func<bool> IsEnabled,
    Action Run,
    IReadOnlyList<(VirtualKey Key, VirtualKeyModifiers Modifiers)>? ExtraShortcuts = null)
{
    public bool HasShortcut => Key != VirtualKey.None;

    public IEnumerable<(VirtualKey Key, VirtualKeyModifiers Modifiers)> AllShortcuts
    {
        get
        {
            if (HasShortcut) yield return (Key, Modifiers);
            if (ExtraShortcuts is null) yield break;
            foreach (var extra in ExtraShortcuts) yield return extra;
        }
    }

    /// For a setting: whether it is on, shown as a check mark in the menu.
    public bool? IsOn { get; init; }

    /// Written in the menu where the key only works on what has the keyboard (Del on a card or a row).
    public string KeyHint { get; init; } = "";

    public string ShortcutText => HasShortcut ? FormatShortcut(Key, Modifiers) : KeyHint;

    public string AllShortcutsText => string.Join(" / ", AllShortcuts.Select(pair => FormatShortcut(pair.Key, pair.Modifiers)));

    private static string FormatShortcut(VirtualKey key, VirtualKeyModifiers modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(VirtualKeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(VirtualKeyModifiers.Menu)) parts.Add("Alt");
        if (modifiers.HasFlag(VirtualKeyModifiers.Shift)) parts.Add("Shift");
        parts.Add(KeyName(key));
        return string.Join(" ", parts);
    }

    private static string KeyName(VirtualKey key) => key switch
    {
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((int)key - (int)VirtualKey.Number0).ToString(),
        VirtualKey.Enter => "Enter",
        VirtualKey.Tab => "Tab",
        VirtualKey.Left => "Left",
        VirtualKey.Right => "Right",
        VirtualKey.Delete => "Del",
        Commands.Plus => "+",
        Commands.Minus => "-",
        VirtualKey.Add => "Num +",
        VirtualKey.Subtract => "Num -",
        Commands.Comma => ",",
        Commands.Slash => "/",
        Commands.OpenBracket => "[",
        Commands.CloseBracket => "]",
        _ => key.ToString(),
    };
}

public static class Commands
{
    public const VirtualKey Plus = (VirtualKey)187;
    public const VirtualKey Minus = (VirtualKey)189;
    public const VirtualKey Comma = (VirtualKey)188;
    public const VirtualKey Slash = (VirtualKey)191;
    public const VirtualKey OpenBracket = (VirtualKey)219;
    public const VirtualKey CloseBracket = (VirtualKey)221;
    private const VirtualKeyModifiers Ctrl = VirtualKeyModifiers.Control;
    private const VirtualKeyModifiers CtrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
    private const VirtualKeyModifiers CtrlAlt = VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu;
    private const VirtualKeyModifiers Alt = VirtualKeyModifiers.Menu;
    private const VirtualKeyModifiers None = VirtualKeyModifiers.None;

    public static List<(string Title, List<AppCommand?> Items)> Menus(MainWindow shell)
    {
        var model = shell.Model;
        bool HasSpace() => model.SpaceProject is not null;
        bool HasProject() => model.SelectedProject is not null;
        bool HasTask() => model.SelectedTask is not null;
        void WithSpace(Action<Project> action)
        {
            if (model.SpaceProject is { } project) action(project);
        }
        void WithTask(Action<TaskItem> action)
        {
            if (model.SelectedTask is { } task) action(task);
        }
        AppCommand C(string id, string title, LineIcon? icon, VirtualKey key, VirtualKeyModifiers modifiers, Func<bool> enabled, Action run,
            params (VirtualKey Key, VirtualKeyModifiers Modifiers)[] extraShortcuts) =>
            new(id, title, icon, key, modifiers, enabled, run, extraShortcuts.Length == 0 ? null : extraShortcuts);
        bool Always() => true;

        var file = new List<AppCommand?>
        {
            C("new-task", "New task", LineIcon.Plus, VirtualKey.N, Ctrl, Always, () => model.BeginNewTask()),
            C("new-project", "New project", LineIcon.Globe, VirtualKey.N, CtrlShift, Always, model.BeginNewProject),
            null,
            // Only the first start has room for it: with a project of one's own it would be in the way.
            C("sample", "Look around with sample tasks", LineIcon.Search, VirtualKey.None, None, () => model.Projects.Count == 0, model.AddSampleProject),
            C("import", "Import", LineIcon.Folder, VirtualKey.I, CtrlShift, Always, () => _ = DataTransfer.Import(shell)),
            C("export", "Export", LineIcon.HandOff, VirtualKey.E, CtrlShift, Always, () => _ = DataTransfer.Export(shell)),
            null,
            C("settings", "Settings", LineIcon.Settings, Comma, Ctrl, Always, () => shell.OpenSettings()),
            null,
            C("exit", "Exit", LineIcon.Close, VirtualKey.F4, Alt, Always, shell.Close),
        };

        var edit = new List<AppCommand?>
        {
            C("undo", "Undo", LineIcon.Undo, VirtualKey.Z, Ctrl, Always, shell.Undo),
            C("redo", "Redo", LineIcon.Redo, VirtualKey.Y, Ctrl, Always, shell.Redo),
        };

        var view = new List<AppCommand?>
        {
            C("search", "Search and commands", LineIcon.Search, VirtualKey.K, Ctrl, Always, () => model.IsSearching = true),
            C("commands", "Commands", LineIcon.Terminal, VirtualKey.P, CtrlShift, Always, () => model.Search(">")),
            null,
            C("home", "Home", LineIcon.Home, VirtualKey.Number0, Ctrl, Always, () => model.Destination = Destination.Home),
        };
        // Labels has no page: its command and shortcut open the project's settings there.
        ProjectTab[] tabs = [.. ProjectTabs.All, ProjectTab.Labels];
        // On Home too: the pages of the project the sidebar shows.
        void Go(ProjectTab tab) => WithSpace(project =>
        {
            if (model.SelectedProject is null) model.Destination = Destination.Project(project.Id);
            model.ProjectTab = tab;
        });
        for (var index = 0; index < tabs.Length; index++)
        {
            var tab = tabs[index];
            view.Add(C($"tab-{AppSettings.RawValue(tab)}", tab == ProjectTab.Labels ? "Labels" : tab.Title(), tab.Icon(), VirtualKey.Number0 + tab.ShortcutNumber(), Ctrl, HasSpace,
                () => Go(tab)));
        }
        view.Add(C("design-add-prototype", "Add a prototype", LineIcon.Prototypes, VirtualKey.Number6, Ctrl, HasProject, shell.AddPrototype));
        bool Drawing() => model.SelectedProject is not null && model.ProjectTab == ProjectTab.Canvas && !model.ShowsPrototype;
        view.Add(C("design-page-previous", "Previous design page", LineIcon.ChevronLeft, VirtualKey.PageUp, Ctrl, Drawing, () => shell.StepDesignPage(-1)));
        view.Add(C("design-page-next", "Next design page", LineIcon.ChevronRight, VirtualKey.PageDown, Ctrl, Drawing, () => shell.StepDesignPage(1)));
        // The open prototype's page again, from its first screen.
        view.Add(C("prototype-reload", "Reload prototype", LineIcon.Refresh, VirtualKey.F5, None, () => model.ShowsPrototype, shell.ReloadPrototype));
        view.Add(C("prototype-side", "Prototype comments", LineIcon.Comment, VirtualKey.C, CtrlShift, () => model.ShowsPrototype, shell.TogglePrototypeSide));
        view.Add(null);
        for (var index = 0; index < WorkLayouts.All.Length; index++)
        {
            var layout = WorkLayouts.All[index];
            view.Add(C($"view-{AppSettings.RawValue(layout)}", layout.Title(), layout.Icon(), VirtualKey.Number1 + index, CtrlShift, HasSpace, () =>
            {
                shell.Settings.Set(SettingKey.WorkLayout, layout);
                Go(ProjectTab.WorkItems);
            }));
        }
        view.Add(C("filter", "Filter tasks", LineIcon.Filter, VirtualKey.None, None, () => HasProject() && model.ProjectTab == ProjectTab.WorkItems, shell.ShowFilters));
        view.AddRange(new[]
        {
            null,
            C("next-project", "Next project", LineIcon.ChevronRight, VirtualKey.Right, CtrlAlt, HasSpace, () => shell.Sidebar.ShowAdjacent(1), (VirtualKey.Tab, Ctrl)),
            C("previous-project", "Previous project", LineIcon.ChevronLeft, VirtualKey.Left, CtrlAlt, HasSpace, () => shell.Sidebar.ShowAdjacent(-1), (VirtualKey.Tab, CtrlShift)),
            C("all-projects", "All projects", LineIcon.List, VirtualKey.P, Ctrl, () => model.Projects.Count > 0, model.ShowProjectList),
        });
        foreach (var (target, index) in model.Projects.Take(9).Select((item, position) => (item, position)))
        {
            view.Add(C($"go-{target.Key}", $"Go to {target.Name}", null, VirtualKey.Number1 + index, Alt, Always,
                () => model.Pager.Show(target.Id, model)));
        }
        var doneDisplay = shell.Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed);
        view.AddRange(new[]
        {
            null,
            C("toggle-done", model.IsDoneOpen ? "Fold the Done column" : "Open the Done column",
                model.IsDoneOpen ? LineIcon.Collapse : LineIcon.Expand, VirtualKey.D, CtrlShift, HasProject,
                () => model.SetDoneFolded(model.IsDoneOpen)),
            C("hide-done", doneDisplay == DoneDisplay.Hidden ? "Show the Done column" : "Hide the Done column",
                LineIcon.Columns, VirtualKey.None, None, HasProject,
                () => shell.Settings.Set(SettingKey.DoneDisplay, doneDisplay == DoneDisplay.Hidden ? DoneDisplay.Expanded : DoneDisplay.Hidden)),
            null,
            C("frame", "Frame around the page", LineIcon.Frame, VirtualKey.F, CtrlAlt, Always,
                () => model.ShowsPageFrame = !model.ShowsPageFrame) with { IsOn = model.ShowsPageFrame },
            // Shift too: on many keyboards the plus is over the equals sign.
            C("text-larger", "Larger text", LineIcon.TextTool, Plus, Ctrl, () => shell.TextSize < TextSize.Steps[^1], () => shell.StepTextSize(1), (VirtualKey.Add, Ctrl), (Plus, CtrlShift)),
            C("text-smaller", "Smaller text", LineIcon.TextTool, Minus, Ctrl, () => shell.TextSize > TextSize.Steps[0], () => shell.StepTextSize(-1), (VirtualKey.Subtract, Ctrl)),
            C("text-reset", "Normal text size", LineIcon.Undo, VirtualKey.None, None, () => shell.TextSize != 1, () => shell.SetTextSize(1)),
            C("sidebar", "Sidebar as icons", LineIcon.Sidebar, VirtualKey.S, Ctrl, Always, shell.ToggleSidebar) with { IsOn = !model.IsSidebarVisible },
        });

        var project = new List<AppCommand?>
        {
            C("change-icon", "Change icon", LineIcon.Sparkle, VirtualKey.I, CtrlAlt, HasSpace, () => WithSpace(model.ChangeIcon)),
            C("rename-project", "Rename project", LineIcon.Edit, VirtualKey.R, CtrlAlt, HasSpace, () => WithSpace(model.BeginRename)),
            C("edit-theme", "Edit theme", LineIcon.Moon, VirtualKey.T, CtrlShift, HasSpace, () => WithSpace(model.EditTheme)),
            C("project-settings", "Project settings", LineIcon.Settings, Comma, CtrlAlt, HasSpace, () => WithSpace(p => model.OpenProjectSettings(p))),
            null,
            C("new-module", "New module", LineIcon.Modules, VirtualKey.M, CtrlAlt, HasSpace, () => WithSpace(model.NewModule)),
            null,
            C("export-project", "Export project", LineIcon.HandOff, VirtualKey.E, CtrlAlt, HasSpace, () => WithSpace(p => _ = DataTransfer.ExportProject(shell, p))),
            C("analytics", "Insights", LineIcon.Insights, VirtualKey.None, None, HasSpace, () => WithSpace(p => model.OpenInsights(p.Id))),
            C("archived-items", "Archive", LineIcon.Archive, VirtualKey.None, None, Always, () => shell.OpenArchive()),
            null,
            C("archive-project", "Archive project", LineIcon.Archive, VirtualKey.A, CtrlAlt, HasSpace, () => WithSpace(model.ArchiveProject)),
            C("delete-project", "Delete project", LineIcon.Trash, VirtualKey.None, None, HasSpace, () => WithSpace(p => model.OpenProjectSettings(p, ProjectSection.Danger))),
        };

        var task = new List<AppCommand?>
        {
            C("open-task", "Open", LineIcon.Expand, VirtualKey.O, Ctrl, HasTask, () => WithTask(model.OpenTaskPage)),
            C("hand-off", "Hand off", LineIcon.HandOff, VirtualKey.H, CtrlShift, () => shell.HandOff.Selection is not null,
                () => { if (shell.HandOff.Selection is { } id) shell.HandOff.Show(id); }),
            C("add-link", "Add link", LineIcon.Link, VirtualKey.L, Ctrl, HasTask, () => WithTask(shell.AddLink)),
            C("copy-id", "Copy id", LineIcon.Copy, VirtualKey.C, CtrlShift, () => HasTask() && !model.ShowsPrototype, () => WithTask(shell.CopyId)),
            C("rename-task", "Rename", LineIcon.Edit, VirtualKey.R, CtrlShift, HasTask, () => WithTask(t => model.RenamingTaskId = t.Id)),
            null,
            C("next-lane", "Move to next column", LineIcon.ChevronRight, CloseBracket, Ctrl,
                () => model.SelectedTask is { } t && model.CanMoveTask(t, 1), () => WithTask(t => model.MoveTaskByLanes(t, 1))),
            C("previous-lane", "Move to previous column", LineIcon.ChevronLeft, OpenBracket, Ctrl,
                () => model.SelectedTask is { } t && model.CanMoveTask(t, -1), () => WithTask(t => model.MoveTaskByLanes(t, -1))),
            C("mark-done", "Mark as done", LineIcon.Check, VirtualKey.Enter, Ctrl,
                () => model.SelectedTask is { Status: not TaskStatus.Done }, () => WithTask(t => model.MarkDone(t))),
            null,
            C("release-task", "Take back from agent", LineIcon.Sparkle, VirtualKey.L, CtrlAlt,
                () => model.SelectedTask is { } t && t.AgentSession.Holds(), () => WithTask(model.ReleaseTask)),
            C("archive-task", "Archive", LineIcon.Archive, VirtualKey.None, None, HasTask, () => WithTask(model.ArchiveTask)),
            C("delete-task", "Delete", LineIcon.Trash, VirtualKey.None, None, HasTask, () => WithTask(model.RequestDelete)) with { KeyHint = "Del" },
        };

        var help = new List<AppCommand?>
        {
            C("shortcuts", "Keyboard shortcuts", LineIcon.Code, Slash, Ctrl, Always, () => shell.ShowShortcuts()),
            C("agent-guide", "Agents and the tavlane command", LineIcon.Sparkle, VirtualKey.None, None, Always, () => shell.ShowAgentGuide()),
            C("check-updates", "Check for updates", LineIcon.Refresh, VirtualKey.None, None, Always, () => _ = shell.CheckForUpdates(quiet: false)),
            C("about", "About Tavlane", LineIcon.Book, VirtualKey.None, None, Always, () => shell.ShowAbout()),
        };

        // The app menu's groups, by id (`-` is a line, `tab-*` every command whose id starts so): first
        // the lines of the design in its order, then under a line what else belongs there.
        // A command no group names is not lost: it joins the app's own at the end.
        var written = file.Concat(edit).Concat(view).Concat(project).Concat(task).Concat(help).OfType<AppCommand>().ToList();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        List<AppCommand?> Pick(params string[] ids)
        {
            var list = new List<AppCommand?>();
            foreach (var id in ids)
            {
                if (id == "-")
                {
                    if (list.Count > 0 && list[^1] is not null) list.Add(null);
                    continue;
                }
                foreach (var command in written.Where(command => id.EndsWith('*') ? command.Id.StartsWith(id[..^1], StringComparison.Ordinal) : command.Id == id))
                {
                    if (taken.Add(command.Id)) list.Add(command);
                }
            }
            if (list.Count > 0 && list[^1] is null) list.RemoveAt(list.Count - 1);
            return list;
        }
        var menus = new List<(string Title, List<AppCommand?> Items)>
        {
            ("File", Pick("new-task", "new-project", "sample", "-", "import", "export")),
            ("Edit", [.. Pick("undo", "redo", "-", "copy-id"), view[0]! with { Title = "Find" }, .. Pick("commands")]),
            ("View", Pick("view-*", "-", "sidebar", "frame", "-", "text-larger", "text-smaller", "text-reset", "-", "filter", "toggle-done", "hide-done")),
            ("Go", Pick("home", "tab-overview", "tab-workItems", "tab-modules", "tab-canvas", "tab-labels", "archived-items", "-",
                "next-project", "previous-project", "all-projects", "go-*", "-", "agent-guide")),
            ("Project", Pick("edit-theme", "project-settings", "new-module", "analytics", "export-project", "-",
                "rename-project", "change-icon", "design-*", "prototype-*", "-", "archive-project", "delete-project")),
            ("Task", Pick("open-task", "hand-off", "add-link", "rename-task", "-", "next-lane", "previous-lane", "mark-done", "release-task", "-",
                "archive-task", "delete-task")),
        };
        var own = Pick("search", "settings", "shortcuts", "check-updates", "about");
        own.AddRange(written.Where(command => command.Id != "exit" && taken.Add(command.Id)));
        own.AddRange(Pick("exit"));
        menus.Add((AppGroup, own));
        return menus;
    }

    /// The name of the group of commands that stand in the app menu itself, not in a submenu.
    public const string AppGroup = "Tavlane";

    public static IEnumerable<AppCommand> All(MainWindow shell) =>
        Menus(shell).SelectMany(menu => menu.Items).OfType<AppCommand>().DistinctBy(command => command.Id);

    /// The commands that can run now, as Ctrl K lists them.
    public static List<PaletteCommand> ForSearch(MainWindow shell) =>
        All(shell).Where(command => command.Id is not ("search" or "commands") && command.IsEnabled())
            .Select(command => PaletteCommand.Of(shell.Model, command.Id, command.Title.TrimEnd('…'), command.ShortcutText, command.Run, command.Icon))
            .Concat(PaletteCommand.Extras(shell.Model)).ToList();

    /// The app menu (the three lines in the title strip, or Alt alone): File, Edit, View, Go, Project,
    /// and Task as submenus, then the app's own commands. It is made from `Menus`, as the shortcuts
    /// are, so a command can't be in one and not the other; `MissingFromAppMenu` checks it.
    public static MenuFlyout AppMenu(MainWindow shell)
    {
        var flyout = Motion.Opens(new MenuFlyout());
        if (Ui.UsesTintedOverlays) flyout.MenuFlyoutPresenterStyle = Ui.OverlayStyle<MenuFlyoutPresenter>();
        foreach (var (title, items) in Menus(shell))
        {
            IList<MenuFlyoutItemBase> into = flyout.Items;
            if (title == AppGroup)
            {
                flyout.Items.Add(new MenuFlyoutSeparator());
            }
            else
            {
                var sub = new MenuFlyoutSubItem
                {
                    Text = title,
                    Icon = Icons.ForMenu(title switch
                    {
                        "File" => LineIcon.TaskDone, "Edit" => LineIcon.Edit, "View" => LineIcon.Kanban,
                        "Go" => LineIcon.ChevronRight, "Project" => LineIcon.Globe, _ => LineIcon.WorkItems,
                    }),
                };
                AutomationProperties.SetAutomationId(sub, $"menu-{title.ToLowerInvariant()}");
                flyout.Items.Add(sub);
                into = sub.Items;
            }
            MenuFlyoutSubItem? goTo = null;
            foreach (var command in items)
            {
                if (command is null)
                {
                    into.Add(new MenuFlyoutSeparator());
                    continue;
                }
                if (command.Id.StartsWith("go-", StringComparison.Ordinal))
                {
                    if (goTo is null)
                    {
                        goTo = new MenuFlyoutSubItem { Text = "Go to project", Icon = Icons.ForMenu(LineIcon.List) };
                        AutomationProperties.SetAutomationId(goTo, "menu-go-to-project");
                        into.Add(goTo);
                    }
                    goTo.Items.Add(Item(command with { Title = command.Title["Go to ".Length..] }));
                    continue;
                }
                into.Add(Item(command));
            }
        }
        Ui.Tidy(flyout.Items);
        return flyout;
    }

    /// The ids of the commands a menu holds, submenus included.
    public static IEnumerable<string> IdsIn(IEnumerable<MenuFlyoutItemBase> items)
    {
        foreach (var item in items)
        {
            if (item is MenuFlyoutSubItem sub)
            {
                foreach (var id in IdsIn(sub.Items)) yield return id;
            }
            else if (item is MenuFlyoutItem && AutomationProperties.GetAutomationId(item) is { Length: > 0 } id && id.StartsWith("command-", StringComparison.Ordinal))
            {
                yield return id["command-".Length..];
            }
        }
    }

    /// The commands of the table that the app menu does not show: none, unless the menu lost one.
    public static List<string> MissingFromAppMenu(MainWindow shell)
    {
        var inMenu = IdsIn(AppMenu(shell).Items).ToHashSet(StringComparer.Ordinal);
        return All(shell).Select(command => command.Id).Where(id => !inMenu.Contains(id)).ToList();
    }

    private static MenuFlyoutItem Item(AppCommand command)
    {
        var item = command.IsOn is { } on ? new CheckItem(on, command.ShortcutText) : new MenuFlyoutItem { KeyboardAcceleratorTextOverride = command.ShortcutText };
        item.Text = command.Title;
        item.IsEnabled = command.IsEnabled();
        if (!item.IsEnabled) item.Visibility = Visibility.Collapsed;
        if (command.Icon is { } icon) item.Icon = Icons.ForMenu(icon);
        if (command.Icon == LineIcon.Trash) Ui.Red(item);
        AutomationProperties.SetAutomationId(item, $"command-{command.Id}");
        item.Click += (_, _) =>
        {
            if (command.IsEnabled()) command.Run();
        };
        return item;
    }

    public static void RegisterShortcuts(Microsoft.UI.Xaml.UIElement root, MainWindow shell)
    {
        root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        root.KeyboardAccelerators.Clear();
        // One accelerator a key: WinUI asks only the first of two with the same keys, and commands may share
        // them where one of them can't run (Ctrl+Shift+C copies an id, or folds a prototype's comments).
        foreach (var shared in All(shell).Where(command => command.HasShortcut)
            .SelectMany(command => command.AllShortcuts.Select(keys => (Keys: keys, command.Id))).GroupBy(one => one.Keys, one => one.Id))
        {
            var ids = shared.ToHashSet();
            var accelerator = new KeyboardAccelerator { Key = shared.Key.Key, Modifiers = shared.Key.Modifiers };
            accelerator.Invoked += (_, e) =>
            {
                if (All(shell).FirstOrDefault(item => ids.Contains(item.Id) && item.IsEnabled()) is not { } current) return;
                e.Handled = true;
                current.Run();
            };
            root.KeyboardAccelerators.Add(accelerator);
        }
    }
}
