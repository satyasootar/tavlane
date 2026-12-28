using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tavlane.Core;

namespace Tavlane.App;

public static class AppIcon
{
    private static (AppIconStyle, AppIconLook) Choice(AppSettings settings) =>
        (settings.Choice(SettingKey.AppIcon, AppIconStyle.Tavlane), settings.Choice(SettingKey.AppIconLook, AppIconLook.Light));

    public static string IconFile(AppSettings settings)
    {
        var (style, look) = Choice(settings);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tavlane", "Icons");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"{Settings.RawValueOf(style)}-{Settings.RawValueOf(look)}.ico");
        if (!File.Exists(file))
        {
            var temp = file + ".tmp";
            File.WriteAllBytes(temp, AppIconArt.Ico(style, look));
            File.Move(temp, file, true);
        }
        return file;
    }

    public static void Apply(Window window, AppSettings settings)
    {
        try
        {
            window.AppWindow.SetIcon(IconFile(settings));
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static ImageSource Source(AppSettings settings, int size = 32)
    {
        var (style, look) = Choice(settings);
        return Bitmap(style, look, size);
    }

    public static ImageSource Bitmap(AppIconStyle style, AppIconLook look, int size)
    {
        var png = AppIconArt.Png(AppIconArt.Render(style, look, size), size);
        var bitmap = new BitmapImage();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
        }
        stream.Seek(0);
        bitmap.SetSource(stream);
        return bitmap;
    }

    /// The mark by itself, `size` with the free space around it: one path and one rectangle.
    public static FrameworkElement Mark(double size)
    {
        var unit = size / LineIcons.Grid;
        var card = new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            Width = 4 * unit, Height = 4 * unit, RadiusX = 1.25 * unit, RadiusY = 1.25 * unit, Fill = Theme.Logo.Brush,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(11 * unit, unit, 0, 0),
        };
        return new Microsoft.UI.Xaml.Controls.Grid
        {
            Width = size, Height = size,
            Children =
            {
                Icons.Drawn(LineIcons.Parse("M2.25,1 H8.75 A1.25,1.25 0 0 1 10,2.25 V13.75 A1.25,1.25 0 0 1 8.75,15 H7.25 A1.25,1.25 0 0 1 6,13.75 V5.6 A0.6,0.6 0 0 0 5.4,5 H2.25 A1.25,1.25 0 0 1 1,3.75 V2.25 A1.25,1.25 0 0 1 2.25,1 Z"),
                    size, fill: Theme.Text.Brush),
                card,
            },
        };
    }

    private static class Settings
    {
        public static string RawValueOf<T>(T value) where T : struct, Enum => AppSettings.RawValue(value);
    }
}
