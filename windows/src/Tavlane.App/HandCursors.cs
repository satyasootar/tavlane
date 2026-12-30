using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;

namespace Tavlane.App;

/// <summary>
/// The open hand over a card and the closed one while it is held. Windows has neither among its own
/// pointers, so both are drawn here, at the display's scale, and made into cursors once.
/// </summary>
internal static partial class HandCursors
{
    private static readonly Dictionary<(bool Closed, int Size), InputCursor?> made = new();

    /// Null where one can't be made: the caller keeps the pointing hand.
    public static InputCursor? Get(bool closed, double scale)
    {
        var size = (int)Math.Round(32 * Math.Clamp(scale, 1, 4));
        if (made.TryGetValue((closed, size), out var known)) return known;
        InputCursor? cursor = null;
        try { cursor = Make(Draw(closed, size), size); }
        catch (Exception error) when (error is COMException or InvalidCastException or NotSupportedException) { Program.Log($"hand cursor not made: {error.Message}"); }
        return made[(closed, size)] = cursor;
    }

    /// Fingers, thumb, and palm as thick lines on a 32 grid: x, y to x, y, and half the width.
    private static readonly (double X1, double Y1, double X2, double Y2, double R)[] Open =
        [(11.4, 8, 12.4, 17, 2), (15.4, 6, 15.6, 16, 2), (19.4, 7, 19, 17, 2), (23, 10, 22.2, 18, 1.8), (7, 16, 11.5, 21, 2), (15.2, 20, 18.4, 20, 5.6), (15.6, 23, 18.6, 23, 4)];
    private static readonly (double X1, double Y1, double X2, double Y2, double R)[] Closed =
        [(11.8, 13, 12.4, 17, 2), (15.5, 12, 15.6, 17, 2), (19.2, 12.4, 19, 17, 2), (22.5, 14, 22.2, 18, 1.8), (9, 17.5, 11.5, 21, 2), (15.2, 20, 18.4, 20, 5.6), (15.6, 23, 18.6, 23, 4)];

    /// Premultiplied blue, green, red, alpha: white with a dark edge, and a line between two fingers.
    private static byte[] Draw(bool closed, int size)
    {
        var parts = closed ? Closed : Open;
        var top = closed ? 14.0 : 10.0;
        (double X, double Y1, double Y2)[] between = [(13.7, top, 17), (17.4, top, 17), (20.9, top + 1.5, 17.5)];
        var pixels = new byte[size * size * 4];
        var unit = 32.0 / size;
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                var (x, y) = ((column + 0.5) * unit, (row + 0.5) * unit);
                var hand = parts.Min(part => Along(x, y, part.X1, part.Y1, part.X2, part.Y2) - part.R);
                var alpha = Math.Clamp(0.5 - (hand - 1.1) / unit, 0, 1);
                if (alpha <= 0) continue;
                var line = between.Min(at => Along(x, y, at.X, at.Y1, at.X, at.Y2)) - 0.45;
                var white = Math.Min(Math.Clamp(0.5 - hand / unit, 0, 1), Math.Clamp(0.5 + line / unit, 0, 1));
                var index = (row * size + column) * 4;
                for (var channel = 0; channel < 3; channel++) pixels[index + channel] = (byte)Math.Round((0.08 + 0.92 * white) * alpha * 255);
                pixels[index + 3] = (byte)Math.Round(alpha * 255);
            }
        }
        return pixels;
    }

    private static double Along(double x, double y, double x1, double y1, double x2, double y2)
    {
        var (dx, dy) = (x2 - x1, y2 - y1);
        var t = Math.Clamp(((x - x1) * dx + (y - y1) * dy) / (dx * dx + dy * dy), 0, 1);
        return Math.Sqrt(Math.Pow(x - x1 - t * dx, 2) + Math.Pow(y - y1 - t * dy, 2));
    }

    private static unsafe InputCursor? Make(byte[] pixels, int size)
    {
        var header = new BitmapHeader { Size = (uint)sizeof(BitmapHeader), Width = size, Height = -size, Planes = 1, BitCount = 32 };
        var color = CreateDIBSection(0, header, 0, out var bits, 0, 0);
        if (color == 0) return null;
        Marshal.Copy(pixels, 0, bits, pixels.Length);
        var mask = CreateBitmap(size, size, 1, 1, 0);
        var info = new IconInfo { IsIcon = 0, HotX = (uint)(size / 2), HotY = (uint)(size / 2), Mask = mask, Color = color };
        // The cursor lives as long as the app: there are two of them for a display scale.
        var cursor = CreateIconIndirect(info);
        DeleteObject(color);
        DeleteObject(mask);
        if (cursor == 0) return null;
        // IInputCursorStaticsInterop.CreateFromHCursor, the first method after IInspectable's six.
        using var factory = WinRT.ActivationFactory.Get("Microsoft.UI.Input.InputCursor", new Guid("ac6f5065-90c4-46ce-beb7-05e138e54117"));
        var self = factory.ThisPtr;
        nint made;
        var result = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)(*(nint**)self)[6])(self, cursor, &made);
        Marshal.ThrowExceptionForHR(result);
        try { return InputCursor.FromAbi(made); }
        finally { Marshal.Release(made); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int PerMeterX, PerMeterY;
        public uint Used, Important;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        public int IsIcon;
        public uint HotX, HotY;
        public nint Mask, Color;
    }

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateDIBSection(nint device, in BitmapHeader header, uint usage, out nint bits, nint section, uint offset);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateBitmap(int width, int height, uint planes, uint bits, nint data);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint handle);

    [LibraryImport("user32.dll")]
    private static partial nint CreateIconIndirect(in IconInfo info);
}
