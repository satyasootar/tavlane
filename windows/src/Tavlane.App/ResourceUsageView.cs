using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// What the app takes, in Settings › Data. The memory is read every two seconds, and only while its
/// row is on the page; the folders on disk are measured as the row appears.
/// </summary>
internal static class ResourceUsageView
{
    public static string Size(long bytes) => $"{bytes / 1048576.0:N1} MB";

    /// The last 40 readings, kept while Settings are closed, so the charts don't start empty again.
    private static readonly Queue<(long Memory, double Cpu)> readings = new();
    private const double ChartWidth = 112, ChartHeight = 30;

    /// Two small charts, each with its value now: memory, and the processor.
    public static FrameworkElement Memory()
    {
        var process = Ui.Text("", 13, FontWeights.Medium).Id("resource-process");
        var processor = Ui.Text("", 13, FontWeights.Medium);
        var (memoryChart, drawMemory) = Chart(Ui.Accent);
        var (cpuChart, drawCpu) = Chart(Ui.TextSecondary);
        void Draw()
        {
            if (readings.Count == 0) return;
            var last = readings.Last();
            process.Text = Size(last.Memory);
            processor.Text = $"{last.Cpu:N1}%";
            // Memory counts from 0 with room over its peak; the processor's chart is never under 10 percent high.
            drawMemory(readings.Select(reading => (double)reading.Memory).ToList(), readings.Max(reading => reading.Memory) * 1.25);
            drawCpu(readings.Select(reading => reading.Cpu).ToList(), Math.Max(10, readings.Max(reading => reading.Cpu)));
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var reading = false;
        async Task Read()
        {
            if (reading) return;
            reading = true;
            try
            {
                var sample = await ResourceUsage.ProcessAsync();
                readings.Enqueue(sample);
                if (readings.Count > 40) readings.Dequeue();
                Draw();
            }
            finally { reading = false; }
        }
        timer.Tick += (_, _) => _ = Read();
        process.Loaded += (_, _) =>
        {
            timer.Start();
            Draw();
            _ = Read();
        };
        process.Unloaded += (_, _) => timer.Stop();
        FrameworkElement Part(string name, TextBlock value, FrameworkElement chart) =>
            Ui.Column(4, Ui.Columns("*,auto", Ui.Small(name, Ui.TextTertiary).Align(vertical: VerticalAlignment.Bottom), value), chart).Width(ChartWidth);
        return Ui.Row(20, Part("Memory", process, memoryChart), Part("Processor", processor, cpuChart));
    }

    /// A line over its own thin fill on a base line, newest at the right.
    private static (FrameworkElement Element, Action<IReadOnlyList<double>, double> Draw) Chart(Brush ink)
    {
        var fill = new Microsoft.UI.Xaml.Shapes.Polygon { Fill = ink, Opacity = 0.16 };
        var line = new Microsoft.UI.Xaml.Shapes.Polyline { Stroke = ink, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
        var canvas = new Canvas { Width = ChartWidth, Height = ChartHeight, Children = { fill, line } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(canvas, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return (new Border { Child = canvas, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1) }, (values, top) =>
        {
            const double step = ChartWidth / 39;
            var points = new PointCollection();
            // One reading is a short level line, so the chart is never empty.
            if (values.Count == 1) points.Add(new(ChartWidth - step, Y(values[0])));
            for (var at = 0; at < values.Count; at++) points.Add(new(ChartWidth - (values.Count - 1 - at) * step, Y(values[at])));
            var area = new PointCollection { new(points[0].X, ChartHeight) };
            foreach (var point in points) area.Add(point);
            area.Add(new(ChartWidth, ChartHeight));
            (line.Points, fill.Points) = (points, area);
            double Y(double value) => 1 + (ChartHeight - 2) * (1 - Math.Clamp(value / Math.Max(top, 0.001), 0, 1));
        });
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
