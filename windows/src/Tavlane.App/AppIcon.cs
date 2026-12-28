using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tavlane.Core;

namespace Tavlane.App;

public static class AppIcon
{
    private static (AppIconStyle, AppIconLook) Choice(AppSettings settings) =>
        (settings.Choice(SettingKey.AppIcon, AppIconStyle.Tavlane), settings.Choice(SettingKey.AppIconLook, AppIconLook.Dark));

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

    /// The mark by itself, `size` with the free space around it: two linked tiles in the text colour,
    /// the outline of `assets/icons/Tavlane-Black.svg` on the 16 grid.
    public static FrameworkElement Mark(double size) =>
        Icons.Drawn(LineIcons.Parse("M4.6,2.73 L11.33,2.73 L11.58,2.77 L11.78,2.87 L11.92,3.02 L12.0,3.21 L12.01,3.43 L11.93,3.66 L10.37,6.8 L10.2,7.06 L10.0,7.27 L9.77,7.41 L9.5,7.5 L9.2,7.53 L7.0,7.53 L6.56,7.57 L6.17,7.7 L5.83,7.91 L5.54,8.21 L5.3,8.6 L4.7,9.8 L1.77,9.8 L1.51,9.76 L1.3,9.65 L1.15,9.48 L1.08,9.27 L1.08,9.03 L1.17,8.76 L3.8,3.26 L3.92,3.07 L4.06,2.92 L4.22,2.82 L4.4,2.75 Z M11.4,13.26 L4.67,13.26 L4.42,13.23 L4.22,13.13 L4.08,12.97 L4.0,12.78 L3.99,12.56 L4.07,12.33 L5.63,9.2 L5.8,8.93 L6.0,8.73 L6.23,8.58 L6.5,8.49 L6.8,8.46 L9.0,8.46 L9.44,8.42 L9.83,8.29 L10.17,8.08 L10.46,7.78 L10.7,7.4 L11.3,6.2 L14.23,6.2 L14.49,6.24 L14.7,6.35 L14.85,6.51 L14.92,6.73 L14.92,6.97 L14.83,7.23 L12.2,12.73 L12.08,12.92 L11.94,13.07 L11.78,13.18 L11.6,13.24 Z"), size, fill: Theme.Text.Brush);

    private static class Settings
    {
        public static string RawValueOf<T>(T value) where T : struct, Enum => AppSettings.RawValue(value);
    }
}
