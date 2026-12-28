using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// What the app takes, in Settings › Data. The memory is read every two seconds, and only while its
/// row is on the page; the folders on disk are measured as the row appears.
/// </summary>
internal static class ResourceUsageView
{
    public static string Size(long bytes) => $"{bytes / 1048576.0:N1} MB";

    public static TextBlock Memory()
    {
        var process = Ui.Text("", 13, null, Ui.TextSecondary).Id("resource-process");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var reading = false;
        async Task Read()
        {
            if (reading) return;
            reading = true;
            try
            {
                var sample = await ResourceUsage.ProcessAsync();
                process.Text = $"{Size(sample.Memory)}, processor {sample.Cpu:N1}%";
            }
            finally { reading = false; }
        }
        timer.Tick += (_, _) => _ = Read();
        process.Loaded += (_, _) =>
        {
            timer.Start();
            _ = Read();
        };
        process.Unloaded += (_, _) => timer.Stop();
        return process;
    }

    /// The total with a button that shows `lines`, what it is made of, under the row.
    public static FrameworkElement Disk(AppModel model, StackPanel lines)
    {
        lines.Visibility = Visibility.Collapsed;
        var total = Ui.Text("", 13, null, Ui.TextSecondary).Id("resource-total");
        Button details = null!;
        details = Ui.Button("Details", () =>
        {
            var shows = lines.Visibility == Visibility.Collapsed;
            lines.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)details.Content).Text = shows ? "Hide" : "Details";
            if (shows) _ = Measure();
        }, kind: ButtonKind.Quiet).Id("resource-details", "What takes the space");
        async Task Measure()
        {
            var found = new List<UIElement>();
            try
            {
                var folder = Path.GetDirectoryName(Path.GetFullPath(model.StorePath))!;
                var data = await Task.Run(() => ResourceUsage.DirectoryBytes(folder));
                var install = await Task.Run(() => ResourceUsage.DirectoryBytes(AppContext.BaseDirectory));
                var installationInsideData = Path.GetFullPath(AppContext.BaseDirectory).StartsWith(
                    folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                total.Text = Size(data + (installationInsideData ? 0 : install));
                if (lines.Visibility == Visibility.Collapsed) return;
                found.Add(Ui.Small($"App {Size(install)}, your data {Size(data)}", Ui.TextSecondary));
                var screenshots = new ScreenshotFiles(model.Store);
                foreach (var project in model.Store.Projects(includeArchived: true))
                {
                    var images = screenshots.ProjectBytes(project.Id);
                    var estimate = await Task.Run(() => ResourceUsage.ProjectDataBytes(model.Store, project.Id));
                    found.Add(Ui.Small($"{project.Name}: images {Size(images)}, tasks about {Size(estimate)}", Ui.TextSecondary).Id($"resource-project-{project.Key}"));
                }
                // Prototypes: their files beside the store (in your data above), and what the web view and the cards keep elsewhere.
                var files = model.Store.Projects(includeArchived: true).Sum(project => model.Store.PrototypesSize(project.Id));
                found.Add(Ui.Small($"Prototypes: files {Size(files)}, page data and pictures {Size(await PrototypePages())}", Ui.TextSecondary).Id("resource-prototypes"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or CoreException)
            {
                found.Add(Ui.Text($"Not everything could be measured. {error.Message}", 12, null, Ui.Late, wrap: true).Id("resource-error"));
                lines.Visibility = Visibility.Visible;
            }
            lines.Children.Clear();
            foreach (var line in found) lines.Children.Add(line);
        }
        total.Loaded += (_, _) => _ = Measure();
        return Ui.Row(8, total.Align(vertical: VerticalAlignment.Center), details);
    }

    /// What prototypes stored while they ran, and the pictures of them on frames.
    public static Task<long> PrototypePages()
    {
        var launch = Program.Launch;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Task.Run(() => ResourceUsage.DirectoryBytes(PrototypeSite.DataFolder(launch.StorePath, launch.IsTest, local))
            + ResourceUsage.DirectoryBytes(PrototypePictures.Folder(launch)));
    }
}
