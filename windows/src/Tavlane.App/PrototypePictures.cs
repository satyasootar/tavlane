using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Tavlane.Core;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Tavlane.App;

/// The pictures of prototypes' pages on the design canvas: a JPEG of at most 480 px and 30 KB, and one
/// of at most 1280 px and 400 KB for a frame seen close up, in a folder beside the web view's data. It is a cache: a picture is taken again each time
/// its prototype is opened, and the folder can be deleted at any time.
internal static class PrototypePictures
{
    private const uint Width = 480;
    private const uint Height = 300;

    public static string Folder(Launch launch) =>
        PrototypeSite.PicturesFolder(launch.StorePath, launch.IsTest, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// The file a prototype's picture is kept in, whether or not it is there yet.
    public static string? File(Launch launch, string prototypeId, bool large = false) => PrototypeSite.PictureFile(Folder(launch), prototypeId, large);

    /// The file of a picture that is there; null while there is none.
    public static string? Kept(Launch launch, string prototypeId, bool large = false)
    {
        // Only a file of the size this class writes: the folder is a cache anyone can put things in.
        var limit = large ? PrototypeSite.LargePictureLimit : PrototypeSite.PictureLimit;
        return File(launch, prototypeId, large) is { } file && new FileInfo(file) is { Exists: true, Length: > 0 } found && found.Length <= limit
            && !found.Attributes.HasFlag(FileAttributes.ReparsePoint) ? file : null;
    }

    /// The picture for the page while it loads; null while there is none.
    public static Image? Of(Launch launch, string prototypeId)
    {
        if (Kept(launch, prototypeId) is not { } file) return null;
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _ = Load(image, file);
        return image;
    }

    /// Read from the file each time it is shown, and without holding it: it is replaced when the
    /// prototype is next opened.
    public static async Task Load(Image image, string file, int width = (int)Width)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var content = stream.AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = width };
            await bitmap.SetSourceAsync(content);
            image.Source = bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // No picture: the card is as it is for a prototype never opened.
        }
    }

    /// Takes the pictures of what the web view shows now: the small one, and one 1280 px wide for a
    /// frame that is seen close up. One that would not fit in its limit leaves the one before.
    public static async Task Save(CoreWebView2 core, string file, string? large)
    {
        using var shot = new InMemoryRandomAccessStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, shot);
        await Write(shot, file, Width, Height, PrototypeSite.PictureLimit);
        if (large is not null) await Write(shot, large, 1280, 800, PrototypeSite.LargePictureLimit);
    }

    private static async Task<bool> Write(IRandomAccessStream shot, string file, uint widest, uint tallest, int limit)
    {
        shot.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(shot);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return false;
        // Never larger than it is, and only the top of a tall page.
        var scale = Math.Min(1.0, (double)widest / decoder.PixelWidth);
        var width = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
        var height = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
        var shown = Math.Min(height, tallest);
        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant,
            Bounds = new BitmapBounds { X = 0, Y = 0, Width = width, Height = shown },
        };
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        // A busy page needs a lower quality to fit.
        foreach (var quality in new[] { 0.7f, 0.5f, 0.3f, 0.15f })
        {
            using var output = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(quality, PropertyType.Single) } };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, shown, 96, 96, pixels);
            await encoder.FlushAsync();
            if (output.Size > (ulong)limit) continue;
            var bytes = new byte[output.Size];
            output.Seek(0);
            await output.AsStreamForRead().ReadExactlyAsync(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var part = file + ".tmp";
            await System.IO.File.WriteAllBytesAsync(part, bytes);
            System.IO.File.Move(part, file, true);
            return true;
        }
        return false;
    }
}
