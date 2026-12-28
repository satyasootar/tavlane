using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>The moments between pages, one pattern each (OB-71): nothing here yet, and still loading.</summary>
public static class States
{
    /// Nothing here: a tile with an icon, one line, a line or two of help, and at most two buttons.
    public static FrameworkElement Empty(LineIcon icon, string line, string help, params UIElement[] actions)
    {
        var heading = Ui.Text(line, 15, Microsoft.UI.Text.FontWeights.SemiBold, null, wrap: true);
        var words = Ui.Text(help, 13, null, Ui.TextSecondary, wrap: true);
        heading.TextAlignment = words.TextAlignment = TextAlignment.Center;
        var column = Ui.Column(6, new Border
        {
            Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Background = Ui.Hover,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6),
            Child = Ui.Icon(icon, 20, Ui.TextSecondary).Center(),
        }, heading, words);
        column.Width = 320;
        if (actions.Length > 0)
        {
            var row = new FlowPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var action in actions) row.Children.Add(action);
            column.Children.Add(row);
        }
        column.Center();
        return column;
    }

    /// The Tasks page without a task to show: none yet, or none that passes the filter.
    public static FrameworkElement NoTasks(MainWindow shell)
    {
        var model = shell.Model;
        if (model.HasActiveFilters)
            return Empty(LineIcon.Filter, "Nothing matches", $"Clear the filter to see {(model.Tasks.Count == 1 ? "the task" : $"all {model.Tasks.Count} tasks")}.",
                Ui.Button("Clear the filter", model.ClearFilters).Id("empty-clear-filter"));
        return Empty(LineIcon.WorkItems, "No tasks yet", "Write the first one yourself, or ask your AI to plan the project and add them.",
            Ui.Button("New task", () => model.BeginNewTask(), kind: ButtonKind.Primary, icon: LineIcon.Plus).Id("empty-new-task"),
            Ui.Button("Copy prompt for AI", () =>
            {
                if (model.SelectedProject is { } project) shell.Copy(ProjectOverview.PlanRequest(project.Name, project.Key, model.RepositoryOf(project.Id)), "Prompt copied. Paste it into any AI.");
            }, icon: LineIcon.Copy).Id("empty-copy-prompt"));
    }

    /// Grey bars in the shape of what is coming: a list of widths for each block. Their opacity moves slowly.
    public static FrameworkElement Skeleton(params double[][] blocks)
    {
        var column = Ui.Column(24);
        foreach (var block in blocks)
        {
            var bars = Ui.Column(9);
            foreach (var width in block)
                bars.Children.Add(new Border { Width = width, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.Selected, HorizontalAlignment = HorizontalAlignment.Left });
            column.Children.Add(bars);
        }
        AutomationProperties.SetName(column, "Loading");
        column.Loaded += (_, _) => Motion.Live(column);
        return column;
    }

    /// Waits for `work` and calls `show(true)` only when it takes longer than 150 ms; then the bars
    /// stay for at least 300 ms, so nothing flickers.
    public static async Task<T> Waiting<T>(Task<T> work, Action<bool> show, int after = 150)
    {
        if (await Task.WhenAny(work, Task.Delay(after)) == work) return await work;
        show(true);
        var least = Task.Delay(300);
        try { return await work; }
        finally
        {
            await least;
            show(false);
        }
    }

    /// A button that waits for what it started: off, as wide as it was, and with a small ring once it takes 300 ms.
    public static async Task<T> Busy<T>(Button button, Task<T> work)
    {
        var (content, width) = (button.Content, button.MinWidth);
        button.MinWidth = button.ActualWidth;
        button.IsEnabled = false;
        try
        {
            return await Waiting(work, shows => button.Content = shows ? new ProgressRing { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0 } : content, 300);
        }
        finally
        {
            button.IsEnabled = true;
            button.MinWidth = width;
        }
    }
}
