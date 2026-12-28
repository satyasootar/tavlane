using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// The Modules page (OB-59): each module as a small plan, its line of description, how far it is,
/// and its next open tasks. Core's `ModulePlan` counts and orders; this draws. The page and its
/// panel of cards are kept, and the cards are built again only when what they show differs.
/// </summary>
public sealed partial class ProjectView
{
    private const int ModuleTasksShown = 5;
    /// Cards past these are made as they come near the view.
    private const int ModulesBuiltAtOnce = 30;

    private readonly ColumnsPanel modulesPanel = new();
    private StackPanel? modulesRoot;
    private string? modulesKey;
    /// The rows on the page by their task: the row, and its status ring.
    private readonly Dictionary<string, (ContentControl Row, Grid Ring)> moduleRows = new();
    /// How far each module's line was when last drawn; a line goes on from there.
    private readonly Dictionary<string, double> moduleFractions = new();
    private (TaskItem? Task, Module? Module)? moduleDrag;
    /// A task let go a moment ago, and where: its row glides from there to its place.
    private (string TaskId, Point From)? moduleSlide;
    /// The card that writes a module, for a new one (`Id` is empty) or in the place of the one it edits.
    private Border? moduleForm;
    private Module? moduleFormFor;
    private bool moduleTicking;
    /// Where the keyboard goes once the page shows what was written.
    private string? moduleFocus;

    private void RenderModules(Project project, bool keep)
    {
        modulesRoot ??= new StackPanel { Margin = new Thickness(24), Children = { modulesPanel } }.Id("modules-page", "Project modules");
        if (!keep)
        {
            moduleFractions.Clear();
            modulesKey = null;
            moduleTicking = false;
            CloseModuleForm();
        }
        if (moduleTicking) return;
        var plans = ModulePlan.Of(Model.Modules, Model.Tasks, Model.Lanes);
        var asList = Settings.Choice(SettingKey.ModulesView, ModulesView.Cards) == ModulesView.List;
        var key = ModulesStamp(plans, asList);
        var shows = ReferenceEquals(content.Content, scroll) && ReferenceEquals(scroll.Content, modulesRoot);
        if (shows && key == modulesKey)
        {
            SelectInModules();
            return;
        }
        // A task that was just finished plays its tick in its row before the row goes.
        if (shows && Motion.Enabled)
        {
            var done = moduleRows.Where(row => Model.Tasks.Any(task => task.Id == row.Key && task.Status == TaskStatus.Done)).ToList();
            foreach (var (id, row) in done)
            {
                Motion.Tick(row.Ring, Theme.Done.Color, Theme.Raised.Color);
                moduleRows.Remove(id);
            }
            if (done.Count > 0)
            {
                moduleTicking = true;
                var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                wait.Tick += (_, _) =>
                {
                    wait.Stop();
                    moduleTicking = false;
                    shell.Invalidate();
                };
                wait.Start();
                return;
            }
        }
        modulesKey = key;
        var focused = FocusInModules();
        moduleRows.Clear();
        while (modulesRoot.Children.Count > 1) modulesRoot.Children.RemoveAt(1);
        // The card being written in stays in the panel, or its field would lose the caret.
        for (var index = modulesPanel.Children.Count - 1; index >= 0; index--)
        {
            if (!ReferenceEquals(modulesPanel.Children[index], moduleForm)) modulesPanel.Children.RemoveAt(index);
        }
        var working = plans.Where(plan => !plan.IsFinished).ToList();
        var finished = plans.Where(plan => plan.IsFinished).ToList();
        var cards = new List<FrameworkElement>();
        if (moduleForm is not null && moduleFormFor!.Id.Length == 0) cards.Add(moduleForm);
        if (Model.Modules.Count == 0 && moduleForm is null) modulesRoot.Children.Add(NoModules());
        if (asList)
        {
            if (moduleForm is not null && moduleFormFor!.Id.Length > 0) cards.Add(moduleForm);
            // The one being written is in the card over the list, not in it too.
            if (Model.Modules.Count > 0) modulesRoot.Children.Add(ModuleList([.. working.Concat(finished).Where(plan => moduleForm is null || plan.Module?.Id != moduleFormFor!.Id)], cards.Count > 0));
        }
        else
        {
            foreach (var plan in working)
            {
                if (moduleForm is not null && plan.Module is { } module && module.Id == moduleFormFor!.Id) cards.Add(moduleForm);
                else if (plan.Module is not null || Model.Modules.Count > 0) cards.Add(ModuleCardHost(plan, cards.Count));
            }
            if (finished.Count > 0)
            {
                var panel = new ColumnsPanel();
                foreach (var plan in finished)
                {
                    if (moduleForm is not null && plan.Module!.Id == moduleFormFor!.Id) cards.Add(moduleForm);
                    else panel.Children.Add(ModuleCardHost(plan, 0));
                }
                modulesRoot.Children.Add(Ui.BodyStrong("Finished").Margin(0, 28, 0, 12));
                modulesRoot.Children.Add(panel);
            }
        }
        for (var index = 0; index < cards.Count; index++)
        {
            if (index < modulesPanel.Children.Count && ReferenceEquals(modulesPanel.Children[index], cards[index])) continue;
            modulesPanel.Children.Insert(index, cards[index]);
        }
        modulesPanel.Visibility = cards.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!shows) Show(modulesRoot, keep);
        SelectInModules();
        moduleSlide = null;
        if ((moduleFocus ?? focused) is { } target)
        {
            moduleFocus = null;
            modulesRoot.UpdateLayout();
            ((FindById(modulesRoot, target) ?? FindById(header, target)) as Control)?.Focus(FocusState.Programmatic);
        }
    }

    /// Everything the page shows, so a change elsewhere builds nothing.
    private string ModulesStamp(List<ModulePlan> plans, bool asList)
    {
        var stamp = new System.Text.StringBuilder($"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{asList}|{moduleFormFor?.Id}|{moduleForm is null}|{Day.Today}");
        foreach (var lane in Model.Lanes) stamp.Append('|').Append(lane.Id).Append(lane.Name).Append(lane.Status).Append(lane.SortOrder);
        foreach (var plan in plans)
        {
            stamp.Append("\n").Append(plan.Module?.Id).Append('|').Append(plan.Name).Append('|').Append(plan.Module?.Description).Append('|').Append(plan.Says);
            stamp.Append('|').Append(plan.NextDue).Append('|').Append(plan.Open.Count);
            foreach (var task in plan.Open.Take(ModuleTasksShown)) stamp.Append('|').Append(task.Id).Append(task.Title).Append(task.LaneId).Append(task.DueDate);
        }
        return stamp.ToString();
    }

    private string? FocusInModules()
    {
        if (modulesRoot?.XamlRoot is not { } xamlRoot || FocusManager.GetFocusedElement(xamlRoot) is not FrameworkElement focused || focused is TextBox) return null;
        for (DependencyObject? at = focused; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, modulesRoot)) return AutomationProperties.GetAutomationId(focused) is { Length: > 0 } id ? id : null;
        }
        return null;
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element && AutomationProperties.GetAutomationId(element) == id) return element;
            if (FindById(child, id) is { } found) return found;
        }
        return null;
    }

    /// The row of the task in the panel is filled; nothing is built.
    private bool SelectInModules()
    {
        if (modulesRoot is null || !ReferenceEquals(scroll.Content, modulesRoot)) return false;
        foreach (var (id, (row, _)) in moduleRows) row.Background = id == Model.SelectedTaskId ? Ui.Selected : Ui.Transparent;
        return true;
    }

    private FrameworkElement NoModules() =>
        States.Empty(LineIcon.Modules, "No modules yet", "A module is a part of the project you want to finish, such as Launch.",
            Ui.Button("New module", () => OpenModuleForm(null), kind: ButtonKind.Primary, icon: LineIcon.Plus).Id("modules-empty-new")).Margin(0, 96, 0, 0).Id("modules-empty");

    private Button ModulesViewMenu()
    {
        var view = Settings.Choice(SettingKey.ModulesView, ModulesView.Cards);
        return new Button
        {
            Content = Ui.Row(4, Ui.Text($"{view}", 13, null, Ui.TextSecondary), Ui.Icon(LineIcon.ChevronDown, 12, Ui.TextSecondary)),
            Height = 28,
            MinWidth = 0,
            Padding = new Thickness(9, 0, 7, 0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            Flyout = Ui.Menu(
                Ui.Radio("Cards", "modules-view", view == ModulesView.Cards, () => Settings.Set(SettingKey.ModulesView, ModulesView.Cards), Icons.ForMenu(LineIcon.Modules)),
                Ui.Radio("List", "modules-view", view == ModulesView.List, () => Settings.Set(SettingKey.ModulesView, ModulesView.List), Icons.ForMenu(LineIcon.List))),
        }.Id("modules-view-menu", $"View: {view}");
    }

    // MARK: A card

    private FrameworkElement ModuleCardHost(ModulePlan plan, int index)
    {
        if (index < ModulesBuiltAtOnce) return ModuleCard(plan);
        var host = new Border { MinHeight = 220 };
        host.EffectiveViewportChanged += (_, e) =>
        {
            if (host.Child is not null || e.BringIntoViewDistanceY > 600) return;
            host.Child = ModuleCard(plan);
            host.MinHeight = 0;
            SelectInModules();
        };
        return host;
    }

    private Border ModuleCard(ModulePlan plan)
    {
        var head = ModuleHead(plan);
        var body = Ui.Column(12, head);
        if (!plan.IsFinished)
        {
            if (plan.Module?.Description is { Length: > 0 } text)
            {
                var description = Ui.Text(text.ReplaceLineEndings(" "), 13, null, Ui.TextSecondary);
                description.TextTrimming = TextTrimming.CharacterEllipsis;
                body.Children.Add(description.Tip(text));
            }
            if (plan.Module is not null) body.Children.Add(Ui.Columns("*,auto", ModuleLine(plan), Ui.Small(plan.Says).Margin(12, 0, 0, 0)));
            var rows = new StackPanel();
            foreach (var task in plan.Open.Take(ModuleTasksShown)) rows.Children.Add(ModuleTaskRow(task));
            if (plan.Open.Count > ModuleTasksShown)
            {
                rows.Children.Add(ModuleRowButton($"{plan.Open.Count - ModuleTasksShown} more", null, () => ShowTasksOf(plan))
                    .Id($"module-more-{plan.Name}", $"{plan.Open.Count - ModuleTasksShown} more in {plan.Name}"));
            }
            if (plan.Module is { } module)
            {
                rows.Children.Add(ModuleRowButton("New task here", LineIcon.Plus, () => Model.BeginNewTask(null, draft => draft.ModuleId = module.Id))
                    .Id($"module-new-task-{plan.Name}", $"New task in {plan.Name}"));
            }
            body.Children.Add(rows);
        }
        var card = Ui.Card(body, 0, 8);
        card.Padding = new Thickness(20, 18, 20, plan.IsFinished ? 18 : 12);
        card.Id(plan.Module is null ? "module-card-none" : $"module-card-{plan.Name}", $"{plan.Name}, {plan.Says} done");
        TakeDrops(card, plan, Ui.Raised);
        if (plan.Module is { } its) card.ContextFlyout = ModuleCardMenu(its);
        return card;
    }

    /// The first line: the icon, the name (a click shows its tasks), the next date, and the menu. A card drags by it.
    private Grid ModuleHead(ModulePlan plan)
    {
        var words = Ui.Text(plan.Name, 15, FontWeights.SemiBold);
        words.TextTrimming = TextTrimming.CharacterEllipsis;
        var name = Ui.Subtle(words, () => ShowTasksOf(plan)).Id($"module-view-{plan.Name}", $"Show the tasks of {plan.Name}");
        name.Height = 28;
        name.Padding = new Thickness(6, 0, 6, 0);
        name.Margin = new Thickness(-6, -4, 8, -4);
        name.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTipService.SetToolTip(name, plan.Name);
        TextBlock? next = null;
        if (plan.NextDue is { } due)
        {
            next = Ui.Small($"Next due {Day.Label(due)}", Ui.TextSecondary);
            next.VerticalAlignment = VerticalAlignment.Center;
        }
        UIElement icon = plan.IsFinished ? Parts.StatusIcon(TaskStatus.Done, 16) : Ui.Icon(LineIcon.Modules, 16, Ui.TextSecondary);
        Button? more = null;
        if (plan.Module is { } module)
        {
            more = Ui.IconButton(LineIcon.More, "More", () => { }).Id($"module-menu-{plan.Name}", $"More for {plan.Name}");
            more.Margin = new Thickness(4, -4, -8, -4);
            more.Flyout = ModuleCardMenu(module);
        }
        var head = Ui.Columns("auto,*,auto,auto", new Border { Child = icon, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center }, name, next, more);
        head.Background = Ui.Transparent;
        if (plan.Module is { } moved) DragsModule(head, moved);
        return head;
    }

    /// The module's own menu, with what only this page does: writing in the card, and its place among the others.
    private MenuFlyout ModuleCardMenu(Module module) => Ui.LazyMenu(() =>
    {
        var menu = Parts.BuildModuleMenu(shell, module, () => OpenModuleForm(module));
        var index = Model.Modules.ToList().FindIndex(item => item.Id == module.Id);
        menu.Items.Insert(1, Ui.Item("Move up", () => Model.MoveModule(module, index - 1), LineIcon.ChevronUp, enabled: index > 0));
        menu.Items.Insert(2, Ui.Item("Move down", () => Model.MoveModule(module, index + 1), LineIcon.ChevronDown, enabled: index >= 0 && index + 1 < Model.Modules.Count));
        return menu;
    });

    private void ShowTasksOf(ModulePlan plan)
    {
        if (plan.Module is { } module)
        {
            Model.ShowWorkItems(module: module);
            return;
        }
        Model.ShowWorkItems();
        Model.ModuleFilter = "";
    }

    /// The 4 px line. It grows from the left when the page opens, and goes on from where it was when the count changes.
    private FrameworkElement ModuleLine(ModulePlan plan)
    {
        var fill = new Border { Background = Ui.TextSecondary };
        var track = new Grid { Height = 4, CornerRadius = new CornerRadius(2), Background = Ui.Line, VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(fill);
        var from = moduleFractions.GetValueOrDefault(plan.Module!.Id);
        moduleFractions[plan.Module.Id] = plan.Fraction;
        Motion.Grow(fill, from, plan.Fraction);
        return track;
    }

    private static Button ModuleRowButton(string words, LineIcon? icon, Action click)
    {
        var button = Ui.Subtle(Ui.Row(10, icon is { } line ? Ui.Icon(line, 16, Ui.TextTertiary) : null, Ui.Text(words, 13, null, Ui.TextTertiary)), click);
        button.Height = 32;
        button.Padding = new Thickness(8, 0, 8, 0);
        button.Margin = new Thickness(-8, 0, -8, 0);
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        return button;
    }

    private ContentControl ModuleTaskRow(TaskItem task)
    {
        var id = Model.Identifier(task);
        var lane = Model.Lanes.FirstOrDefault(item => item.Id == task.LaneId);
        var ring = new Grid { Width = 16, Height = 16, Children = { lane is null ? Parts.StatusIcon(task.Status, 16) : Parts.LaneIcon(Model, lane, 16) } };
        var hit = new Border { Child = ring, Background = Ui.Transparent, Padding = new Thickness(8, 8, 10, 8) }.Tip("Change status");
        var number = Ui.Small(id, Ui.TextTertiary);
        number.MinWidth = 52;
        var title = Ui.Text(task.Title);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        foreach (var text in new[] { number, title }) text.VerticalAlignment = VerticalAlignment.Center;
        TextBlock? date = null;
        if (task.DueDate is { } due)
        {
            var (late, today) = (Day.IsOverdue(due), due == Day.Today);
            date = Ui.Small(Day.Label(due), late ? Ui.Late : today ? Ui.Today : Ui.TextTertiary).Margin(10, 0, 0, 0);
            if (late || today) date.FontWeight = FontWeights.SemiBold;
            date.VerticalAlignment = VerticalAlignment.Center;
        }
        var row = new ContentControl
        {
            Content = Ui.Columns("auto,auto,*,auto", hit, number, title, date),
            Height = 32,
            Margin = new Thickness(-8, 0, -8, 0),
            Padding = new Thickness(0, 0, 8, 0),
            CornerRadius = new CornerRadius(6),
            Background = Ui.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            CanDrag = true,
            ContextFlyout = Parts.TaskMenu(shell, task),
        }.Id($"module-task-{id}", $"{id} {task.Title}, {lane?.Name}" + (task.DueDate is { } on ? $", due {Day.Label(on)}" : ""));
        ToolTipService.SetToolTip(row, task.Title);
        row.Hand();
        hit.Tapped += (_, e) =>
        {
            e.Handled = true;
            PickModuleTaskStatus(task, row);
        };
        row.Tapped += (_, e) =>
        {
            if (!e.Handled) Model.SelectedTaskId = task.Id;
        };
        row.DoubleTapped += (_, _) => Model.OpenTaskPage(task);
        row.PointerEntered += (_, _) => { if (Model.SelectedTaskId != task.Id) row.Background = Ui.Hover; };
        row.PointerExited += (_, _) => row.Background = Model.SelectedTaskId == task.Id ? Ui.Selected : Ui.Transparent;
        row.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && Keys(VirtualKey.Control)) Model.MarkDone(task);
            else if (e.Key is VirtualKey.Enter or VirtualKey.Space) Model.SelectedTaskId = task.Id;
            else if (e.Key == VirtualKey.S && !Keys(VirtualKey.Control)) PickModuleTaskStatus(task, row);
            else return;
            e.Handled = true;
        };
        row.DragStarting += (_, args) =>
        {
            moduleDrag = (task, null);
            args.Data.SetText(id);
            args.Data.RequestedOperation = DataPackageOperation.Move;
        };
        row.DropCompleted += (_, _) => moduleDrag = null;
        if (moduleSlide is { } slide && slide.TaskId == task.Id)
        {
            row.Loaded += (_, _) =>
            {
                var at = row.TransformToVisual(modulesRoot).TransformPoint(new Point(0, 0));
                Motion.Settle(row, (float)(slide.From.X - at.X), (float)(slide.From.Y - at.Y));
            };
        }
        moduleRows[task.Id] = (row, ring);
        return row;
    }

    private static bool Keys(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// The lanes under a row's ring. The list hangs on the kept page, since the row may be built again under it.
    private void PickModuleTaskStatus(TaskItem task, FrameworkElement row) => PickList.Show(modulesRoot!, "Status", () =>
        Picks.Status(Model, Model.Lanes, lane => lane.Id == task.LaneId, lane =>
        {
            if (Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now && now.LaneId != lane.Id) Model.MoveWithUndo(now, lane, 0);
        }),
        row.TransformToVisual(modulesRoot).TransformPoint(new Point(0, row.ActualHeight + 2)));

    // MARK: Dragging

    private void DragsModule(FrameworkElement head, Module module)
    {
        head.CanDrag = true;
        head.DragStarting += (_, args) =>
        {
            moduleDrag = (null, module);
            args.Data.SetText(module.Name);
            args.Data.RequestedOperation = DataPackageOperation.Move;
        };
        head.DropCompleted += (_, _) => moduleDrag = null;
    }

    /// A card takes a task (it changes module) and another card's head (it changes the order).
    private void TakeDrops(Border target, ModulePlan plan, Brush resting)
    {
        target.AllowDrop = true;
        int Place(Module? module) => module is null ? -1 : Model.Modules.ToList().FindIndex(item => item.Id == module.Id);
        target.DragOver += (_, e) =>
        {
            if (moduleDrag is not { } drag) return;
            var takes = drag.Task is { } task ? (task.ModuleId ?? "") != (plan.Module?.Id ?? "") : plan.Module is not null && plan.Module.Id != drag.Module!.Id;
            if (!takes) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            target.Background = Ui.Selected;
            e.DragUIOverride.Caption = drag.Task is not null ? plan.Module is null ? "Take out of its module" : $"Move to {plan.Name}"
                : $"Put {(Place(drag.Module) < Place(plan.Module) ? "after" : "before")} {plan.Name}";
            (e.DragUIOverride.IsCaptionVisible, e.DragUIOverride.IsGlyphVisible) = (true, false);
        };
        target.DragLeave += (_, _) => target.Background = resting;
        target.Drop += (_, e) =>
        {
            target.Background = resting;
            if (moduleDrag is not { } drag) return;
            moduleDrag = null;
            if (drag.Module is { } module)
            {
                if (plan.Module is not null) Model.MoveModule(module, Place(plan.Module));
                return;
            }
            if (Model.Tasks.FirstOrDefault(item => item.Id == drag.Task!.Id) is not { } task) return;
            var (from, at) = (task.ModuleId, e.GetPosition(modulesRoot));
            moduleSlide = (task.Id, new Point(at.X - 20, at.Y - 16));
            Model.SetModule(task, plan.Module?.Id);
            Model.Toasts.Show(new Toast
            {
                Id = "module-moved",
                Title = plan.Module is null ? $"{Model.Identifier(task)} has no module now" : $"{Model.Identifier(task)} moved to {plan.Name}",
                Text = task.Title,
                Buttons = [new ToastButton("Undo", "module-undo", () =>
                {
                    if (Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now) Model.SetModule(now, from);
                })],
            });
        };
    }

    // MARK: The list

    /// The modules one to a line of 44 px, for a project with many.
    private FrameworkElement ModuleList(List<ModulePlan> plans, bool underForm)
    {
        var rows = new StackPanel { Spacing = 2, Margin = new Thickness(-8, underForm ? 8 : -8, -8, -8) }.Id("modules-list", "Modules");
        foreach (var plan in plans)
        {
            var name = Ui.Text(plan.Name, 13, FontWeights.SemiBold);
            var description = Ui.Text(plan.Module?.Description.ReplaceLineEndings(" ") ?? "", 13, null, Ui.TextSecondary);
            var next = Ui.Small(plan.NextDue is { } due ? $"Next due {Day.Label(due)}" : "", Ui.TextSecondary);
            var count = Ui.Small(plan.Module is null ? Day.Counted(plan.Open.Count, "task") : plan.Says);
            (name.Width, next.Width, count.Width) = (130, 120, 56);
            count.TextAlignment = TextAlignment.Right;
            foreach (var text in new[] { name, description, next, count })
            {
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                text.VerticalAlignment = VerticalAlignment.Center;
            }
            ToolTipService.SetToolTip(name, plan.Name);
            Button? more = null;
            if (plan.Module is { } module)
            {
                more = Ui.IconButton(LineIcon.More, "More", () => { }).Id($"module-menu-{plan.Name}", $"More for {plan.Name}");
                more.Flyout = ModuleCardMenu(module);
            }
            var line = plan.Module is null ? new Grid() : ModuleLine(plan);
            line.Width = 120;
            UIElement icon = plan.IsFinished ? Parts.StatusIcon(TaskStatus.Done, 16) : Ui.Icon(LineIcon.Modules, 16, Ui.TextSecondary);
            var open = Ui.Subtle(Ui.Columns("auto,auto,*,auto,auto,auto", new Border { Child = icon, Margin = new Thickness(0, 0, 12, 0) },
                name.Margin(0, 0, 12, 0), description.Margin(0, 0, 12, 0), next, line, count), () => ShowTasksOf(plan))
                .Id($"module-view-{plan.Name}", $"{plan.Name}, {plan.Says} done");
            open.Height = 44;
            open.Padding = new Thickness(12, 0, 8, 0);
            open.HorizontalAlignment = open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            // In a narrow window the line goes.
            open.SizeChanged += (_, e) =>
            {
                line.Visibility = e.NewSize.Width < 620 ? Visibility.Collapsed : Visibility.Visible;
            };
            var row = new Border { Child = Ui.Columns("*,auto", open, more), CornerRadius = new CornerRadius(6), Background = Ui.Transparent, Padding = new Thickness(0, 0, 6, 0) }
                .Id(plan.Module is null ? "module-row-none" : $"module-row-{plan.Name}", plan.Name);
            TakeDrops(row, plan, Ui.Transparent);
            if (plan.Module is { } its)
            {
                row.ContextFlyout = ModuleCardMenu(its);
                DragsModule(row, its);
            }
            rows.Children.Add(row);
        }
        return rows;
    }

    // MARK: Writing a module

    /// An empty card first, or the module's card as fields: Return goes to the description, Ctrl+Return saves, Escape puts it back.
    private void OpenModuleForm(Module? module)
    {
        if (module is null && Model.SelectedProject is null) return;
        CloseModuleForm();
        moduleFormFor = module ?? new Module { ProjectId = Model.SelectedProject!.Id };
        var isNew = module is null;
        var name = new TextBox { PlaceholderText = "Name, such as Launch", Text = moduleFormFor.Name, FontWeight = FontWeights.SemiBold }.Id("module-name", "Module name");
        var description = new TextBox
        {
            PlaceholderText = "What must be true when it is done?",
            Text = moduleFormFor.Description,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 160,
        }.Id("module-description", "Description");
        // The keyboard goes on from the module that was written, or from where the card was opened.
        void Close(string? written)
        {
            CloseModuleForm();
            moduleFocus = written is null ? "modules-new" : $"module-view-{written}";
            shell.Invalidate();
        }
        void Save()
        {
            if (name.Text.Trim().Length == 0)
            {
                Dialogs.Missing(name, "Write a name first.");
                return;
            }
            // The module as it is now, with what was written: another edit meanwhile keeps its order.
            var now = Model.Modules.FirstOrDefault(item => item.Id == moduleFormFor!.Id) ?? moduleFormFor!;
            if (Model.SaveModule(now with { Name = name.Text.Trim(), Description = description.Text.Trim() }, isNew)) Close(name.Text.Trim());
        }
        void Cancel() => Close(isNew ? null : module!.Name);
        var foot = Ui.Columns("*,auto,auto", Ui.Small("Ctrl Enter saves, Esc cancels", Ui.TextSecondary), Ui.Button("Cancel", Cancel, kind: ButtonKind.Quiet).Id("module-cancel").Margin(0, 0, 8, 0),
            Ui.Button("Save", Save, kind: ButtonKind.Primary).Id("module-save"));
        ((FrameworkElement)foot.Children[0]).VerticalAlignment = VerticalAlignment.Center;
        name.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || Keys(VirtualKey.Control)) return;
            e.Handled = true;
            description.Focus(FocusState.Programmatic);
        };
        var card = Ui.Card(Ui.Column(10, name, description, foot), 0, 8);
        card.Padding = new Thickness(20, 16, 20, 16);
        card.BorderBrush = Ui.StrongLine;
        // Before the description hears it: Return with Ctrl would be a new line.
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter && Keys(VirtualKey.Control)) Save();
            else if (e.Key == VirtualKey.Escape) Cancel();
            else return;
            e.Handled = true;
        };
        card.Loaded += (_, _) =>
        {
            name.Focus(FocusState.Programmatic);
            name.SelectAll();
        };
        moduleForm = card.Id("module-form", isNew ? "New module" : $"Edit {moduleFormFor.Name}");
        if (isNew) modulesPanel.First = moduleForm;
        shell.Invalidate();
        if (isNew) scroll.ChangeView(null, 0, null);
    }

    private void CloseModuleForm()
    {
        if (moduleForm is not null) modulesPanel.Children.Remove(moduleForm);
        (moduleForm, modulesPanel.First) = (null, null);
        moduleFormFor = null;
    }

    /// <summary>
    /// Cards of their own heights in one to three columns: each goes under the shortest column so
    /// far. The children keep their order, so Tab and a screen reader go by it. `First` is on top of
    /// the first column and moves only what is under it.
    /// </summary>
    private sealed partial class ColumnsPanel : Panel
    {
        private const double Gap = 16;
        private readonly List<Rect> places = new();

        public UIElement? First { get; set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? 900 : availableSize.Width;
            // The page is 48 px wider than its cards.
            var columns = width + 48 < 860 ? 1 : width + 48 > 1500 ? 3 : 2;
            var column = Math.Max(0, Math.Floor((width - Gap * (columns - 1)) / columns));
            var heights = new double[columns];
            places.Clear();
            var pushed = 0.0;
            foreach (var child in Children)
            {
                child.Measure(new Size(column, double.PositiveInfinity));
                if (ReferenceEquals(child, First))
                {
                    places.Add(new Rect(0, 0, column, child.DesiredSize.Height));
                    pushed = child.DesiredSize.Height + Gap;
                    continue;
                }
                var shortest = Array.IndexOf(heights, heights.Min());
                places.Add(new Rect(shortest * (column + Gap), heights[shortest] + (shortest == 0 ? pushed : 0), column, child.DesiredSize.Height));
                heights[shortest] += child.DesiredSize.Height + Gap;
            }
            heights[0] += pushed;
            return new Size(width, Math.Max(0, heights.Max() - Gap));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            for (var index = 0; index < Children.Count && index < places.Count; index++) Children[index].Arrange(places[index]);
            return finalSize;
        }
    }
}
