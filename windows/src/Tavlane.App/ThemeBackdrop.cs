using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tavlane.Core;
using Windows.Foundation;

namespace Tavlane.App;

public sealed class ThemeBackdrop
{
    private readonly MainWindow shell;
    private readonly Grid root = new() { IsHitTestVisible = false };
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle baseLayer = new();
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle gradient = new();
    private readonly Canvas grain = new() { IsHitTestVisible = false };
    private readonly SolidColorBrush wash = new();
    private readonly LinearGradientBrush colors = new() { StartPoint = new(0, 0), EndPoint = new(1, 1) };
    private static WriteableBitmap? noise;
    private Size grainSize;
    private string? lastRenderKey;
    private bool? lastDark;

    /// The one 256 px grain bitmap, made once: every tile here shows it, and the theme panel's Grain track.
    internal static WriteableBitmap Noise => noise ??= MakeNoise();

    /// The dark sidebar's live card is white at this opacity: text on it has a lighter ground.
    private static double Card(bool dark) => dark ? 0.08 : 0;

    public FrameworkElement Element => root;

    public (Project? Other, double Progress) Blend { get; set; }

    /// The ground of a sidebar that lies over the page: the same theme, drawn once more under its rows.
    private readonly bool overPage;

    public ThemeBackdrop(MainWindow shell, bool overPage = false)
    {
        this.shell = shell;
        this.overPage = overPage;
        baseLayer.Fill = wash;
        gradient.Fill = colors;
        root.Children.Add(baseLayer);
        root.Children.Add(gradient);
        root.Children.Add(grain);
        root.SizeChanged += (_, e) => LayoutGrain(e.NewSize);
    }

    /// A project theme is drawn: the setting is not Off, there is a project to take one from, and
    /// Windows is not in a high contrast theme, which turns project themes off.
    public bool IsOn => !Theme.HighContrast && shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window) != ThemeTint.Off
        && (shell.Model.Projects.Count > 0 || shell.Model.ProjectDraft is not null);

    public SpaceTheme CurrentTheme()
    {
        var model = shell.Model;
        var id = model.Pager.CurrentId(model);
        // A project that isn't there yet shows its theme once it has one, or while it is chosen.
        var draft = model.ShowsNewProject && (model.ProjectDraft!.ThemeColors.Count > 0 || model.ThemeEditorProjectId == AppModel.DraftId) ? model.ProjectDraft : null;
        var theme = SpaceTheme.Of(draft ?? (id is null ? null : model.ProjectWithId(id)));
        if (Blend.Other is { } other) theme = theme.MixedWith(SpaceTheme.Of(other), Blend.Progress);
        return theme;
    }

    public void Render()
    {
        if (!overPage) shell.RenderPeekGround();
        var tint = shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window);
        if (!IsOn)
        {
            if (lastRenderKey == "off") return;
            lastRenderKey = "off";
            lastDark = null;
            root.Visibility = Visibility.Collapsed;
            return;
        }
        var theme = overPage ? shell.Backdrop.CurrentTheme() : CurrentTheme();
        var dark = theme.Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
        // Over the page it is as wide as the one behind the window, so the sidebar shows the same part of the gradient.
        var width = tint == ThemeTint.Sidebar ? overPage ? shell.SidebarWidth : shell.SidebarVisibleWidth : overPage ? shell.Root.ActualWidth : -1;
        var renderKey = $"{tint}|{dark}|{width:F1}|{theme.Base}|{theme.BaseOpacity:F3}|{theme.Intensity:F3}|{theme.Grain:F3}|{string.Join(',', theme.Stops)}";
        if (renderKey == lastRenderKey) return;
        lastRenderKey = renderKey;
        root.Visibility = Visibility.Visible;
        // Turned on, or changed between light and dark: it fades in. A drag of a colour changes neither.
        if (lastDark != dark && !overPage) Motion.Reveal(root, 0, 0, 160);
        lastDark = dark;
        root.Width = width >= 0 ? width : double.NaN;
        root.HorizontalAlignment = width >= 0 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        wash.Color = Ui.Hex(theme.Base, theme.BaseOpacity * (tint == ThemeTint.Sidebar ? 1 : 0.85));
        while (colors.GradientStops.Count > theme.Stops.Length)
            colors.GradientStops.RemoveAt(colors.GradientStops.Count - 1);
        for (var index = 0; index < theme.Stops.Length; index++)
        {
            if (index == colors.GradientStops.Count) colors.GradientStops.Add(new GradientStop());
            var stop = colors.GradientStops[index];
            stop.Color = Ui.Hex(theme.Stops[index]);
            stop.Offset = index / (double)Math.Max(1, theme.Stops.Length - 1);
        }
        // The gradient, and less of it where a colour is too strong for the sidebar's ink to read on.
        gradient.Opacity = theme.Strength(isWash: false, isDark: dark) * SpaceTheme.GradientShare
            * theme.Fit(dark, Ui.ToHex(Theme.Window.Of(dark).Color), Card(dark));
        grain.Opacity = theme.Grain * (dark ? 0.22 : 0.3);
        grain.Visibility = theme.Grain > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool SidebarIsDark()
    {
        if (!IsOn) return Ui.IsDark;
        return CurrentTheme().Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
    }

    /// The opacity for the sidebar's small titles in its black or white ink: `least`, and more where
    /// the project's tint is strong enough to leave that under 4.5 to 1 (`SpaceTheme.InkOpacity`).
    /// The gray under a theme without a base of its own is the Window colour; the grain is left out.
    public double SidebarInkOpacity(bool dark, double least) =>
        IsOn ? CurrentTheme().InkOpacity(dark, least, Ui.ToHex(Theme.Window.Of(dark).Color), Card(dark)) : least;

    /// The Late red as it reads on the sidebar.
    public Windows.UI.Color SidebarLate(bool dark)
    {
        var late = Theme.Late.Of(dark).Color;
        return IsOn ? Ui.Hex(CurrentTheme().Reading(Ui.ToHex(late), dark, Ui.ToHex(Theme.Window.Of(dark).Color), Card(dark))) : late;
    }

    public bool TitleBarIsDark()
    {
        if (!IsOn || shell.Settings.Choice(SettingKey.ThemeTint, ThemeTint.Window) != ThemeTint.Window) return Ui.IsDark;
        return CurrentTheme().Mode switch { ThemeMode.Dark => true, ThemeMode.Light => false, _ => Ui.IsDark };
    }

    private void LayoutGrain(Size size)
    {
        var columns = (int)Math.Ceiling(size.Width / 256);
        var rows = (int)Math.Ceiling(size.Height / 256);
        if (grainSize.Width == columns && grainSize.Height == rows) return;
        grainSize = new Size(columns, rows);
        grain.Children.Clear();
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var image = new Image { Source = Noise, Width = 256, Height = 256, Stretch = Stretch.None };
                Canvas.SetLeft(image, column * 256);
                Canvas.SetTop(image, row * 256);
                grain.Children.Add(image);
            }
        }
    }

    private static WriteableBitmap MakeNoise()
    {
        const int side = 256;
        var bitmap = new WriteableBitmap(side, side);
        var pixels = new byte[side * side * 4];
        var random = new Random(7);
        for (var index = 0; index < side * side; index++)
        {
            var value = (byte)random.Next(0, 256);
            var alpha = (byte)random.Next(0, 90);
            var premultiplied = (byte)(value * alpha / 255);
            pixels[index * 4] = premultiplied;
            pixels[index * 4 + 1] = premultiplied;
            pixels[index * 4 + 2] = premultiplied;
            pixels[index * 4 + 3] = alpha;
        }
        using (var stream = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsStream(bitmap.PixelBuffer))
        {
            stream.Write(pixels, 0, pixels.Length);
        }
        bitmap.Invalidate();
        return bitmap;
    }
}
