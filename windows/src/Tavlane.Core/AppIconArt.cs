using System.IO.Compression;

namespace Tavlane.Core;


public static class AppIconArt
{
    private abstract record Shape(double Alpha);
    private sealed record Box(double X, double Y, double W, double H, double R, double Alpha, double Stroke = 0) : Shape(Alpha);
    private sealed record Disc(double X, double Y, double R, double Alpha, double Stroke = 0) : Shape(Alpha);
    private sealed record Line((double X, double Y)[] Points, double Width, double Alpha) : Shape(Alpha);
    private sealed record Arc(double X, double Y, double R, double From, double To, double Width, double Alpha) : Shape(Alpha);
    private sealed record LeftHalf(double X, double Y, double R, double Alpha) : Shape(Alpha);
    /// A filled outline, its points joined by straight lines and closed.
    private sealed record Area((double X, double Y)[] Points, double Alpha) : Shape(Alpha);
    /// A line cut out of the shapes before it: the tile shows through.
    private sealed record Cut((double X, double Y)[] Points, double Width) : Shape(1);

    private static double Polyline((double X, double Y)[] points, double x, double y) =>
        Enumerable.Range(0, points.Length - 1).Min(index => Segment(x, y, points[index], points[index + 1]));

    /// <summary>
    /// The mark of Tavlane: two slanted tiles that link, the second the first turned half round.
    /// The points are the outline of `assets/icons/Tavlane-Black.svg` on the 100 grid.
    /// </summary>
    private static readonly (double X, double Y)[] Tile =
    [
        (25.7, 12.4), (73.8, 12.4), (75.6, 12.6), (77.0, 13.4), (78.0, 14.5), (78.6, 15.8), (78.6, 17.4), (78.1, 19.0), (66.9, 41.4), (65.7, 43.3), (64.3, 44.8), (62.6, 45.8), (60.7, 46.5), (58.6, 46.7), (42.9, 46.7), (39.7, 47.0), (36.9, 47.9), (34.5, 49.4), (32.4, 51.5), (30.7, 54.3), (26.4, 62.9), (5.5, 62.9), (3.6, 62.6), (2.1, 61.8), (1.1, 60.6), (0.6, 59.1), (0.6, 57.3), (1.2, 55.5), (20.0, 16.2), (20.8, 14.8), (21.8, 13.8), (23.0, 13.0), (24.3, 12.5),
    ];
    private static readonly Shape[] Mark = [new Area(Tile, 1), new Area(Tile.Select(point => (100 - point.X, 100 - point.Y)).ToArray(), 1)];
    /// The tile and the mark's colour for the Tavlane icon, as blue, green, red: #07090E and #ECE8E1.
    private static readonly double[] Ink = [0x0E / 255.0, 0x09 / 255.0, 0x07 / 255.0], Bone = [0xE1 / 255.0, 0xE8 / 255.0, 0xEC / 255.0];

    private static Shape[] Glyph(AppIconStyle style)
    {
        const double full = 1, soft = 0.5;
        return style switch
        {
            AppIconStyle.Tavlane => Mark,
            // The mark from before the name Tavlane (the style keeps its stored name): a card behind, a finished card in front.
            AppIconStyle.Columns => new Shape[]
            {
                new Box(8, 14, 54, 40, 11, soft), new Box(34, 44, 58, 44, 12, full),
                new Cut(new[] { (49.0, 66.0), (59.0, 76.0), (78.0, 56.0) }, 8),
            },
            AppIconStyle.Roadmap => new Shape[] { new Box(10, 16, 46, 16, 8, full), new Box(28, 42, 50, 16, 8, full), new Box(50, 68, 40, 16, 8, soft) },
            AppIconStyle.Checkmark => new Shape[] { new Disc(50, 50, 38, full, 9), new Line(new[] { (32.0, 51.0), (45.0, 64.0), (69.0, 38.0) }, 10, full) },
            AppIconStyle.Stack => new Shape[] { new Box(24, 12, 52, 9, 4.5, 0.4), new Box(16, 26, 68, 10, 5, 0.7), new Box(8, 42, 84, 46, 11, full) },
            AppIconStyle.Cycle => new Shape[]
            {
                new Arc(50, 50, 34, -50, 250, 11, full),
                new Disc(50 + 34 * Math.Cos(Math.PI * -70 / 180), 50 + 34 * Math.Sin(Math.PI * -70 / 180), 9, full),
            },
            AppIconStyle.Forward => new Shape[]
            {
                new Line(new[] { (22.0, 22.0), (48.0, 50.0), (22.0, 78.0) }, 12, soft),
                new Line(new[] { (50.0, 22.0), (76.0, 50.0), (50.0, 78.0) }, 12, full),
            },
            AppIconStyle.Modules => new Shape[]
            {
                new Box(16, 16, 28, 28, 8, full, 7), new Box(56, 16, 28, 28, 8, full, 7), new Box(16, 56, 28, 28, 8, full, 7),
                new Box(52.5, 52.5, 35, 35, 10, full),
            },
            AppIconStyle.Progress => new Shape[] { new Disc(50, 50, 37, full, 9), new LeftHalf(50, 50, 23, full) },
            AppIconStyle.Checklist => new Shape[]
            {
                new Disc(20, 20, 9, full), new Box(38, 14, 52, 12, 6, soft),
                new Disc(20, 50, 9, full), new Box(38, 44, 40, 12, 6, soft),
                new Disc(20, 80, 7.5, full, 4.5), new Box(38, 74, 52, 12, 6, full),
            },
            _ => new Shape[] { new Disc(50, 50, 37, full, 9), new Disc(50, 50, 19, soft, 9), new Disc(50, 50, 7, full) },
        };
    }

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

    private static double Distance(Shape shape, double x, double y) => shape switch
    {
        Box box when box.Stroke > 0 => Math.Abs(RoundBox(x, y, box.X, box.Y, box.W, box.H, box.R)) - box.Stroke / 2,
        Box box => RoundBox(x, y, box.X, box.Y, box.W, box.H, box.R),
        Disc disc when disc.Stroke > 0 => Math.Abs(Math.Sqrt(Math.Pow(x - disc.X, 2) + Math.Pow(y - disc.Y, 2)) - disc.R) - disc.Stroke / 2,
        Disc disc => Math.Sqrt(Math.Pow(x - disc.X, 2) + Math.Pow(y - disc.Y, 2)) - disc.R,
        Line line => Polyline(line.Points, x, y) - line.Width / 2,
        Area area => AreaDistance(area.Points, x, y),
        Cut cut => Polyline(cut.Points, x, y) - cut.Width / 2,
        Arc arc => ArcDistance(arc, x, y) - arc.Width / 2,
        LeftHalf half => Math.Max(Math.Sqrt(Math.Pow(x - half.X, 2) + Math.Pow(y - half.Y, 2)) - half.R, x - half.X),
        _ => double.MaxValue,
    };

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

    private static double ArcDistance(Arc arc, double x, double y)
    {
        var angle = Math.Atan2(y - arc.Y, x - arc.X) * 180 / Math.PI;
        var from = arc.From;
        var relative = ((angle - from) % 360 + 360) % 360;
        if (relative <= arc.To - from) return Math.Abs(Math.Sqrt(Math.Pow(x - arc.X, 2) + Math.Pow(y - arc.Y, 2)) - arc.R);
        (double, double) End(double degrees) => (arc.X + arc.R * Math.Cos(degrees * Math.PI / 180), arc.Y + arc.R * Math.Sin(degrees * Math.PI / 180));
        var (ax, ay) = End(arc.From);
        var (bx, by) = End(arc.To);
        return Math.Min(Math.Sqrt(Math.Pow(x - ax, 2) + Math.Pow(y - ay, 2)), Math.Sqrt(Math.Pow(x - bx, 2) + Math.Pow(y - by, 2)));
    }

    public static byte[] Render(AppIconStyle style, AppIconLook look, int size, double margin = 0.04)
    {
        var dark = look == AppIconLook.Dark;
        var (top, bottom) = dark ? (0.16, 0.04) : (1.0, 0.91);
        var ink = dark ? 1.0 : 0.06;
        var shapes = Glyph(style);
        var pixels = new byte[size * size * 4];
        var tile = size * (1 - 2 * margin);
        var origin = size * margin;
        var radius = tile * 0.225;
        var brand = style == AppIconStyle.Tavlane;
        var (tileColor, markColor) = dark ? (Ink, Bone) : (Bone, Ink);
        var glyphSide = tile * (brand ? 0.69 : 0.58);
        var glyphOrigin = origin + (tile - glyphSide) / 2;
        var gridPerPixel = 100 / glyphSide;
        var channels = new double[3];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                var px = column + 0.5;
                var py = row + 0.5;
                var tileCoverage = Math.Clamp(0.5 - RoundBox(px, py, origin, origin, tile, tile, radius), 0, 1);
                if (tileCoverage <= 0) continue;
                var gray = top + (bottom - top) * Math.Clamp((py - origin) / tile, 0, 1);
                var paper = gray;
                var gx = (px - glyphOrigin) * gridPerPixel;
                var gy = (py - glyphOrigin) * gridPerPixel;
                for (var channel = 0; channel < 3; channel++) channels[channel] = brand ? tileColor[channel] : gray;
                foreach (var shape in shapes)
                {
                    var coverage = Math.Clamp(0.5 - Distance(shape, gx, gy) / gridPerPixel, 0, 1) * shape.Alpha;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        // Blue, green, red.
                        var to = brand ? markColor[channel] : shape is Cut ? paper : ink;
                        channels[channel] += (to - channels[channel]) * coverage;
                    }
                }
                var index = (row * size + column) * 4;
                for (var channel = 0; channel < 3; channel++) pixels[index + channel] = (byte)Math.Round(Math.Clamp(channels[channel], 0, 1) * 255);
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

    public static byte[] Ico(AppIconStyle style, AppIconLook look)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
        var images = sizes.Select(size => Png(Render(style, look, size, size <= 32 ? 0.0 : 0.04), size)).ToList();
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
