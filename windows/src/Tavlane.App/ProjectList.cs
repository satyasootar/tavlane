using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// The project switcher: a popover under the project's name in the sidebar (Ctrl+P). A 40 px row
/// per project with its tile, name, open tasks, and Alt+number; below a line New project, Edit
/// theme, and Project settings. With more than eight projects a field filters them; a row drags to
/// another place, as Alt with Up or Down does; a right-click is the project's menu.
public static class ProjectList
{
    public const double Width = 312;
    /// From this many projects on, the list has a field to filter it.
    private const int FilterFrom = 9;

    public static FrameworkElement Build(MainWindow shell)
    {
        var model = shell.Model;
        var openCounts = model.Projects.ToDictionary(project => project.Id,
            project => model.TasksFor(project.Id).Count(task => task.Status != TaskStatus.Done));
        var filter = new TextBox { InputScope = Ui.NoSuggestions(), PlaceholderText = "Find a project", Margin = new Thickness(2, 0, 2, 6) }.Id("project-list-filter");
        var filters = model.Projects.Count >= FilterFrom;
        var rows = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        var scroll = new ScrollViewer { Content = rows, MaxHeight = 420 };

        void Close() => model.IsShowingProjectList = false;
        void Open(string id)
        {
            Close();
            model.Pager.Show(id, model);
        }
        Button? first = null;
        Button? current = null;
        string? firstId = null;
        // The project just moved with the keyboard: its new row takes the focus.
        string? moved = null;

        void Render()
        {
            var words = PaletteCommand.Words(filters ? filter.Text : "");
            var shown = model.Projects.Where(project => words.All($"{project.Name} {project.Key}".ToLowerInvariant().Contains)).ToList();
            rows.Children.Clear();
            first = current = null;
            firstId = shown.FirstOrDefault()?.Id;
            if (shown.Count == 0)
            {
                rows.Children.Add(Ui.Text($"No projects match “{filter.Text}”.", 13, null, Ui.TextSecondary).Center().Margin(0, 16, 0, 16));
                return;
            }
            foreach (var project in shown)
            {
                var index = model.Projects.ToList().FindIndex(item => item.Id == project.Id);
                var isCurrent = project.Id == model.SpaceId && model.ProjectDraft is null;
                var count = openCounts.GetValueOrDefault(project.Id);
                var shortcut = index < 9 ? Key($"Alt {index + 1}") : null;
                var row = new Button
                {
                    Content = Ui.Columns("auto,*,auto,auto",
                        Parts.ProjectTile(project, 22).Margin(0, 0, 9, 0),
                        Ui.Text(project.Name.Length == 0 ? "Untitled" : project.Name, 13, isCurrent ? FontWeights.SemiBold : FontWeights.Normal),
                        Ui.Small($"{count} open").Margin(8, 0, shortcut is null ? 0 : 9, 0),
                        shortcut),
                    Height = 40,
                    Padding = new Thickness(8, 0, 8, 0),
                    CornerRadius = new CornerRadius(6),
                    Background = isCurrent ? Ui.Selected : Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                }.Id($"spacebar-project-{project.Key}", $"{project.Name}, {count} open");
                if (isCurrent) row.Resources["ButtonBackgroundPointerOver"] = Ui.Selected;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(row, isCurrent ? "Selected project" : "");
                row.Click += (_, _) => Open(project.Id);
                row.ContextFlyout = Parts.ProjectMenu(shell, project);
                // A row drags onto another to take its place.
                row.CanDrag = true;
                row.AllowDrop = true;
                row.DragStarting += (_, e) =>
                {
                    e.Data.SetText("project:" + project.Id);
                    e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                };
                row.DragOver += (_, e) => e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                row.Drop += async (_, e) =>
                {
                    var text = await e.DataView.GetTextAsync();
                    if (!text.StartsWith("project:", StringComparison.Ordinal) || text[8..] == project.Id) return;
                    model.MoveProject(text[8..], index);
                };
                row.PreviewKeyDown += (_, e) =>
                {
                    // Alt with an arrow moves the project a place, as dragging it does.
                    if (e.Key is not (VirtualKey.Up or VirtualKey.Down) || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
                        .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                    e.Handled = true;
                    var to = index + (e.Key == VirtualKey.Down ? 1 : -1);
                    if (to < 0 || to >= model.Projects.Count) return;
                    moved = project.Id;
                    model.MoveProject(project.Id, to);
                };
                if (moved == project.Id)
                {
                    moved = null;
                    row.Loaded += (_, _) => row.Focus(FocusState.Keyboard);
                }
                first ??= row;
                if (isCurrent) current = row;
                rows.Children.Add(row);
            }
        }

        filter.TextChanged += (_, _) => Render();
        filter.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case VirtualKey.Down: first?.Focus(FocusState.Keyboard); e.Handled = true; break;
                case VirtualKey.Enter:
                    // Return opens the first project the text leaves.
                    if (firstId is not null) Open(firstId);
                    e.Handled = true;
                    break;
                case VirtualKey.Escape: Close(); e.Handled = true; break;
            }
        };
        Render();

        Button Action(LineIcon icon, string title, string? keys, string id, Action run)
        {
            var button = new Button
            {
                Content = Ui.Columns("auto,*,auto", Ui.Icon(icon, 16, Ui.TextSecondary).Margin(0, 0, 9, 0), Ui.Text(title, 13), keys is null ? null : Ui.Small(keys)),
                Height = 32,
                Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            }.Id(id, title);
            button.Click += (_, _) =>
            {
                Close();
                run();
            };
            return button;
        }
        var actions = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        actions.Children.Add(Action(LineIcon.Plus, "New project", "Ctrl Shift N", "spacebar-new-project", model.BeginNewProject));
        if (model.SpaceProject is { } open)
        {
            actions.Children.Add(Action(LineIcon.Moon, "Edit theme", "Ctrl Shift T", "project-list-theme", () => model.EditTheme(open)));
            actions.Children.Add(Action(LineIcon.Settings, "Project settings", null, "project-list-settings", () => model.OpenProjectSettings(open)));
        }

        var root = Ui.Column(0,
            Ui.Text("Projects", 12, FontWeights.SemiBold, Ui.TextTertiary).Margin(8, 6, 8, 6),
            filters ? filter : null,
            scroll,
            new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 6, 0, 6) },
            actions);
        root.Width = Width;
        root.Padding = new Thickness(6);
        root.Id("project-list", "Projects");
        // The keyboard starts in the field when there is one, else on the open project's row.
        root.Loaded += (_, _) =>
        {
            if (filters) filter.Focus(FocusState.Programmatic);
            else (current ?? first)?.Focus(FocusState.Programmatic);
            model.Reloaded += Render;
        };
        root.Unloaded += (_, _) => model.Reloaded -= Render;
        return root;
    }

    /// A shortcut as it is written beside a row: small, in a thin box.
    private static FrameworkElement Key(string text) => new Border
    {
        BorderBrush = Ui.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Background = Ui.PageBackground,
        Padding = new Thickness(5, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, LineHeight = 16, Foreground = Ui.TextTertiary },
    };
}
