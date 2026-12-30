using System.IO.Compression;

namespace Tavlane.Core;


public static class AppIconArt
{
    /// <summary>
    /// The mark of Tavlane: two slanted tiles that link, the second the first turned half round.
    /// The points are the outline of `assets/icons/Tavlane-Black.svg` on the 100 grid.
    /// </summary>
    private static readonly (double X, double Y)[] Tile =
    [
        (25.7, 12.4), (73.8, 12.4), (75.6, 12.6), (77.0, 13.4), (78.0, 14.5), (78.6, 15.8), (78.6, 17.4), (78.1, 19.0), (66.9, 41.4), (65.7, 43.3), (64.3, 44.8), (62.6, 45.8), (60.7, 46.5), (58.6, 46.7), (42.9, 46.7), (39.7, 47.0), (36.9, 47.9), (34.5, 49.4), (32.4, 51.5), (30.7, 54.3), (26.4, 62.9), (5.5, 62.9), (3.6, 62.6), (2.1, 61.8), (1.1, 60.6), (0.6, 59.1), (0.6, 57.3), (1.2, 55.5), (20.0, 16.2), (20.8, 14.8), (21.8, 13.8), (23.0, 13.0), (24.3, 12.5),
    ];
    private static readonly (double X, double Y)[][] Mark = [Tile, Tile.Select(point => (100 - point.X, 100 - point.Y)).ToArray()];
    /// The mark's colour and the tile's, as blue, green, red: #ECE8E1 on #07090E.
    private static readonly double[] Bone = [0xE1 / 255.0, 0xE8 / 255.0, 0xEC / 255.0], Ink = [0x0E / 255.0, 0x09 / 255.0, 0x07 / 255.0];

    private static double RoundBox(double px, double py, double x, double y, double w, double h, double r)
    {
        var cx = x + w / 2;
        var cy = y + h / 2;
        var qx = Math.Abs(px - cx) - (w / 2 - r);
        var qy = Math.Abs(py - cy) - (h / 2 - r);
        var outside = Math.Sqrt(Math.Pow(Math.Max(qx, 0), 2) + Math.Pow(Math.Max(qy, 0), 2));
        return outside + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    private static double Segment(double px, double py, (double X, double Y) a, (double X, double Y) b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var t = Math.Clamp(((px - a.X) * dx + (py - a.Y) * dy) / (dx * dx + dy * dy), 0, 1);
        return Math.Sqrt(Math.Pow(px - a.X - t * dx, 2) + Math.Pow(py - a.Y - t * dy, 2));
    }

    /// Below 0 inside the outline, by how far from its edge.
    private static double AreaDistance((double X, double Y)[] points, double x, double y)
    {
        var (edge, inside) = (double.MaxValue, false);
        for (var index = 0; index < points.Length; index++)
        {
            var (a, b) = (points[index], points[(index + 1) % points.Length]);
            edge = Math.Min(edge, Segment(x, y, a, b));
            if (a.Y > y != b.Y > y && x < a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y)) inside = !inside;
        }
        return inside ? -edge : edge;
    }

    /// The app icon: the mark on its dark tile.
    public static byte[] Render(int size, double margin = 0.04)
    {
        var pixels = new byte[size * size * 4];
        var tile = size * (1 - 2 * margin);
        var origin = size * margin;
        var radius = tile * 0.225;
        var glyphSide = tile * 0.69;
        var glyphOrigin = origin + (tile - glyphSide) / 2;
        var gridPerPixel = 100 / glyphSide;
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                var px = column + 0.5;
                var py = row + 0.5;
                var tileCoverage = Math.Clamp(0.5 - RoundBox(px, py, origin, origin, tile, tile, radius), 0, 1);
                if (tileCoverage <= 0) continue;
                var gx = (px - glyphOrigin) * gridPerPixel;
                var gy = (py - glyphOrigin) * gridPerPixel;
                var index = (row * size + column) * 4;
                for (var channel = 0; channel < 3; channel++)
                {
                    var value = Ink[channel];
                    foreach (var part in Mark) value += (Bone[channel] - value) * Math.Clamp(0.5 - AreaDistance(part, gx, gy) / gridPerPixel, 0, 1);
                    pixels[index + channel] = (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
                }
                pixels[index + 3] = (byte)Math.Round(tileCoverage * 255);
            }
        }
        return pixels;
    }

    public static byte[] Png(byte[] bgra, int size)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)size);
        WriteBigEndian(header, 4, (uint)size);
        header[8] = 8;
        header[9] = 6;
        Chunk(output, "IHDR", header);
        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            var line = new byte[size * 4 + 1];
            for (var row = 0; row < size; row++)
            {
                line[0] = 0;
                for (var column = 0; column < size; column++)
                {
                    var from = (row * size + column) * 4;
                    var to = 1 + column * 4;
                    line[to] = bgra[from + 2];
                    line[to + 1] = bgra[from + 1];
                    line[to + 2] = bgra[from];
                    line[to + 3] = bgra[from + 3];
                }
                zlib.Write(line);
            }
        }
        Chunk(output, "IDAT", raw.ToArray());
        Chunk(output, "IEND", Array.Empty<byte>());
        return output.ToArray();
    }

    public static byte[] Ico()
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = sizes.Select(size => Png(Render(size, size <= 32 ? 0.0 : 0.04), size)).ToList();
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var index = 0; index < sizes.Length; index++)
        {
            writer.Write((byte)(sizes[index] >= 256 ? 0 : sizes[index]));
            writer.Write((byte)(sizes[index] >= 256 ? 0 : sizes[index]));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)images[index].Length);
            writer.Write((uint)offset);
            offset += images[index].Length;
        }
        foreach (var image in images) writer.Write(image);
        writer.Flush();
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        output.Write(length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        output.Write(typeBytes);
        output.Write(data);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc(typeBytes, data));
        output.Write(crc);
    }

    private static void WriteBigEndian(byte[] buffer, int at, uint value)
    {
        buffer[at] = (byte)(value >> 24);
        buffer[at + 1] = (byte)(value >> 16);
        buffer[at + 2] = (byte)(value >> 8);
        buffer[at + 3] = (byte)value;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(byte[] type, byte[] data)
    {
        var c = 0xFFFFFFFF;
        foreach (var b in type.Concat(data)) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
