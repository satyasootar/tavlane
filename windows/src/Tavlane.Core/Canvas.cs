using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tavlane.Core;

// Design (OB-44, OB-61): what the Design tab knows without a control. A page of it is a canvas. The records are the core's answers
// (`core/src/canvas/tools.rs`); `CanvasPlan` is the geometry the page draws by; `CanvasModel` is
// what the page and the sidebar read.

/// A canvas as lists show it: no document.
public sealed record CanvasInfo
{
    /// Its name for people and agents: `WEB-C1`.
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Nodes { get; set; }
    /// The nodes outside any group, when that is not all of them.
    public int? Items { get; set; }
    /// What a page says it has: a diagram is one item, however many shapes are in it.
    [JsonIgnore] public int Count => Items ?? Nodes;
    public int Edges { get; set; }
    public long UpdatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public int OpenComments { get; set; }
    public bool Archived { get; set; }
    /// Only in a search's answer: the project's key and id.
    public string Project { get; set; } = "";
    public string ProjectId { get; set; } = "";
}

public sealed record CanvasCounts
{
    public int Canvases { get; set; }
    public int OpenComments { get; set; }
}

public sealed record CanvasNode
{
    public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Kind { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string Text { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "";
    public string Shape { get; set; } = "";
    /// A table's rows: each a list of cells, or `{cells, key}` for a key row.
    public List<JsonElement>? Rows { get; set; }
    public string Image { get; set; } = "";
    /// A task node's work item as people name it (`WEB-12`), with what the core read for it.
    public string Task { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Status { get; set; } = "";
    public bool Missing { get; set; }
    /// A prototype node's prototype as people name it (`WEB-P3`), its id in the store, its version, and
    /// the option it shows ("" is the picked one); `Title` and `Status` are its name and state.
    public string Prototype { get; set; } = "";
    public string PrototypeId { get; set; } = "";
    public string Option { get; set; } = "";
    public long Version { get; set; }
    public bool Archived { get; set; }
    /// The Mermaid text a group was made from.
    public string Mermaid { get; set; } = "";
    /// The id of the group node it is in.
    public string Group { get; set; } = "";

    /// A frame has its name above it: a prototype, and a diagram (a group that is in no other).
    [JsonIgnore] public bool IsFrame => Kind == "prototype" || IsDiagram;
    [JsonIgnore] public bool IsDiagram => Kind == "group" && Group.Length == 0;
    /// What can be put into a diagram by dropping it there. Frames never join one.
    [JsonIgnore] public bool Joins => Kind is not ("group" or "prototype");

    /// "Version 2" and its state, for a prototype.
    [JsonIgnore]
    public string StateTitle => Status switch { "approved" => "Approved", "review" => "In review", _ => "Draft" };

    /// The node's kind in a word, as a person would name it.
    [JsonIgnore]
    public string KindName => Kind switch
    {
        "shape" => Shape switch { "diamond" => "Diamond", "ellipse" => "Ellipse", "rounded" => "Rounded box", _ => "Box" },
        "text" => "Note",
        "table" => "Table",
        "image" => "Picture",
        "group" => IsDiagram ? "Diagram" : "Group",
        "task" => "Task",
        "prototype" => "Prototype",
        _ => Kind,
    };

    /// What a screen reader says for the node: its kind, then its words on one line.
    [JsonIgnore]
    public string Spoken
    {
        get
        {
            var words = string.Join(' ', Says.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (words.Length > 120) words = words[..119] + "\u2026";
            return words.Length > 0 ? $"{KindName}: {words}" : KindName;
        }
    }

    [JsonIgnore] public CanvasBox Box => new(X, Y, Width, Height);

    /// What the node shows as its one line: a screen reader's name for it, and the text at low zoom.
    [JsonIgnore]
    public string Says => Kind switch
    {
        "text" or "shape" => Text,
        "task" => Missing ? "Task not found" : $"{Task} {Title}",
        "prototype" => Missing ? "Prototype not found" : Title,
        _ => Label,
    };
}

public sealed record CanvasEdge
{
    public string Id { get; set; } = "";
    [JsonPropertyName("fromNode")] public string From { get; set; } = "";
    [JsonPropertyName("toNode")] public string To { get; set; } = "";
    [JsonPropertyName("fromSide")] public string FromSide { get; set; } = "";
    [JsonPropertyName("toSide")] public string ToSide { get; set; } = "";
    /// "" is no head at the start; "arrow" is one; "one" and "many" are the ends of a relation.
    [JsonPropertyName("fromEnd")] public string FromEnd { get; set; } = "";
    /// "" is an arrow head at the end; "none" is a plain line; "one" and "many" as at the start.
    [JsonPropertyName("toEnd")] public string ToEnd { get; set; } = "";
    public string Label { get; set; } = "";
    public string Color { get; set; } = "";
    /// "" is a curve; "elbow" runs along the axes.
    public string Line { get; set; } = "";
}

/// One canvas with its document (the core's `get_canvas`).
public sealed record CanvasBoard
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long UpdatedAt { get; set; }
    public string CreatedBy { get; set; } = "";
    public int OpenComments { get; set; }
    public bool Archived { get; set; }
    public List<CanvasNode> Nodes { get; set; } = new();
    public List<CanvasEdge> Edges { get; set; } = new();
    /// Where the pictures of its image nodes are, when it has any.
    public string ImageFolder { get; set; } = "";
}

/// A comment on a canvas: what a person asks an agent to change, open until resolved.
public sealed record CanvasComment
{
    public long Id { get; set; }
    public string Text { get; set; } = "";
    /// Who wrote it: an agent's name, or "" for the app.
    public string Author { get; set; } = "";
    public long CreatedAt { get; set; }
    /// The id of the node or arrow it is pinned to; "" for a spot or the whole canvas.
    public string On { get; set; } = "";
    public double? X { get; set; }
    public double? Y { get; set; }
    /// What it was pinned to has been removed since.
    public bool Gone { get; set; }
    public bool Resolved { get; set; }
    public string ResolvedBy { get; set; } = "";
    public string Reply { get; set; } = "";
}

/// The core's `list_canvas_comments`.
public sealed record CanvasCommentList
{
    public List<CanvasComment> Comments { get; set; } = new();
}

/// One entry of a canvas's History.
public sealed record CanvasChange
{
    public string Actor { get; set; } = "";
    public string Summary { get; set; } = "";
}

public sealed record CanvasHistory
{
    public List<CanvasChange> History { get; set; } = new();
}

public readonly record struct CanvasPoint(double X, double Y);

public readonly record struct CanvasBox(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double MidX => X + Width / 2;
    public double MidY => Y + Height / 2;

    public bool Touches(CanvasBox other) => X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;
    public bool Holds(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
    public CanvasBox Grown(double by) => new(X - by, Y - by, Width + 2 * by, Height + 2 * by);

    public CanvasBox With(CanvasBox other)
    {
        var x = Math.Min(X, other.X);
        var y = Math.Min(Y, other.Y);
        return new(x, y, Math.Max(Right, other.Right) - x, Math.Max(Bottom, other.Bottom) - y);
    }
}

/// The part of a canvas the page shows: `Scale` screen pixels for one canvas unit, and the canvas
/// point at the page's top left corner.
public readonly record struct CanvasView(double Scale, double X, double Y)
{
    public const double Smallest = 0.1;
    public const double Largest = 4;
    /// One press of zoom in or out, and one notch of the wheel.
    public const double Step = 1.2;

    public CanvasPoint ToScreen(double x, double y) => new((x - X) * Scale, (y - Y) * Scale);
    public CanvasPoint ToCanvas(double screenX, double screenY) => new(X + screenX / Scale, Y + screenY / Scale);

    /// The canvas units a page of this size shows.
    public CanvasBox Shown(double width, double height) => new(X, Y, width / Scale, height / Scale);

    /// Dragged by this many screen pixels: the content follows the pointer.
    public CanvasView Moved(double dx, double dy) => this with { X = X - dx / Scale, Y = Y - dy / Scale };

    /// Zoomed by `factor` with the canvas point under a screen point staying under it.
    public CanvasView ZoomedAt(double screenX, double screenY, double factor)
    {
        // Fit may show a very large page smaller than a hand zooms out: from there it only goes in.
        var scale = Math.Clamp(Scale * factor, Math.Min(Scale, Smallest), Largest);
        var held = ToCanvas(screenX, screenY);
        return new(scale, held.X - screenX / scale, held.Y - screenY / scale);
    }

    /// The same scale with a box in the middle of a page of this size.
    public CanvasView CenteredOn(CanvasBox box, double width, double height) =>
        this with { X = box.MidX - width / Scale / 2, Y = box.MidY - height / Scale / 2 };

    /// Part of the way to another view: what a glide shows at `progress` (0 to 1). The scale goes by
    /// equal factors, so the zoom looks even, and the middle of the page goes straight there.
    public CanvasView Toward(CanvasView other, double progress, double width, double height)
    {
        if (progress >= 1) return other;
        var scale = Scale * Math.Pow(other.Scale / Scale, progress);
        var (from, to) = (ToCanvas(width / 2, height / 2), other.ToCanvas(width / 2, height / 2));
        return new(scale, from.X + (to.X - from.X) * progress - width / scale / 2, from.Y + (to.Y - from.Y) * progress - height / scale / 2);
    }

    /// The whole content in a page of this size, centered, never larger than `largest`.
    public static CanvasView Fit(CanvasBox? content, double width, double height, double margin = 48, double largest = 1)
    {
        if (content is not { } box || width <= 0 || height <= 0) return new(1, 0, 0);
        var roomX = Math.Max(width - 2 * margin, 1);
        var roomY = Math.Max(height - 2 * margin, 1);
        var scale = Math.Clamp(Math.Min(roomX / Math.Max(box.Width, 1), roomY / Math.Max(box.Height, 1)), 0.02, largest);
        return new(scale, box.MidX - width / scale / 2, box.MidY - height / scale / 2);
    }
}

/// How much of a node is worth drawing at a scale: all of it, or its box without its words.
public enum CanvasDetail { Full, Boxes }

public static class CanvasPlan
{
    public static CanvasDetail Detail(double scale) => scale >= 0.4 ? CanvasDetail.Full : CanvasDetail.Boxes;

    public static CanvasBox? Bounds(IEnumerable<CanvasNode> nodes)
    {
        CanvasBox? all = null;
        foreach (var node in nodes) all = all is { } so ? so.With(node.Box) : node.Box;
        return all;
    }

    /// The nodes that touch a box, in the order they are drawn.
    // ponytail: a scan of every node, 2,000 box tests a call; a grid of cells if canvases get far larger.
    public static List<CanvasNode> InView(IReadOnlyList<CanvasNode> nodes, CanvasBox box) =>
        nodes.Where(node => node.Box.Touches(box)).ToList();

    /// How deep a node sits in groups: 0 at the top.
    public static int Depth(CanvasNode node, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        var depth = 0;
        var at = node;
        while (at.Group.Length > 0 && byId.TryGetValue(at.Group, out var group) && depth < 64)
        {
            depth++;
            at = group;
        }
        return depth;
    }

    /// Back to front: groups first, the outer ones under the ones in them, then every other node
    /// in the document's order.
    public static List<CanvasNode> DrawOrder(IReadOnlyList<CanvasNode> nodes)
    {
        var byId = ById(nodes);
        var groups = nodes.Where(node => node.Kind == "group").OrderBy(node => Depth(node, byId));
        return groups.Concat(nodes.Where(node => node.Kind != "group")).ToList();
    }

    public static Dictionary<string, CanvasNode> ById(IReadOnlyList<CanvasNode> nodes)
    {
        var byId = new Dictionary<string, CanvasNode>(nodes.Count, StringComparer.Ordinal);
        foreach (var node in nodes) byId[node.Id] = node;
        return byId;
    }

    /// The node under a canvas point: the one drawn last there, a group only when nothing in it is.
    public static CanvasNode? Hit(IReadOnlyList<CanvasNode> nodes, double x, double y)
    {
        var order = DrawOrder(nodes);
        for (var index = order.Count - 1; index >= 0; index--)
        {
            if (Holds(order[index], x, y)) return order[index];
        }
        return null;
    }

    /// The node a press on `node` means at a level: the frame it is in while no diagram is open
    /// (`level` is ""), and inside the open diagram the node itself, or the group in it that has it.
    /// A node outside the open diagram answers with its own frame.
    public static CanvasNode At(CanvasNode node, string level, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        var at = node;
        for (var depth = 0; at.Group != level && at.Group.Length > 0 && depth < 64 && byId.TryGetValue(at.Group, out var group); depth++) at = group;
        return at;
    }

    /// The nodes in reading order: rows from the top, each from the left. A node that starts above
    /// the middle of the first one of a row is in that row.
    public static List<CanvasNode> ReadingOrder(IEnumerable<CanvasNode> nodes)
    {
        var order = new List<CanvasNode>();
        var row = new List<CanvasNode>();
        foreach (var node in nodes.OrderBy(node => node.Y).ThenBy(node => node.X))
        {
            if (row.Count > 0 && node.Y >= row[0].Box.MidY)
            {
                order.AddRange(row.OrderBy(one => one.X));
                row.Clear();
            }
            row.Add(node);
        }
        order.AddRange(row.OrderBy(one => one.X));
        return order;
    }

    /// The node Tab goes to from the selected one (Shift+Tab is step -1): in reading order through
    /// the frames, or through what is in the diagram that is open (`level`). Null past either end,
    /// where Tab leaves the canvas.
    public static CanvasNode? Next(IReadOnlyList<CanvasNode> nodes, string? selectedId, int step, string level = "")
    {
        var order = ReadingOrder(nodes.Where(node => node.Group == level));
        var at = order.FindIndex(node => node.Id == selectedId);
        var next = at < 0 ? (step > 0 ? 0 : order.Count - 1) : at + step;
        return next >= 0 && next < order.Count ? order[next] : null;
    }

    /// What each node is joined to by an arrow, by id.
    public static Dictionary<string, List<string>> Joined(CanvasBoard board)
    {
        var joined = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string from, string to)
        {
            if (!joined.TryGetValue(from, out var list)) joined[from] = list = new();
            if (!list.Contains(to)) list.Add(to);
        }
        foreach (var edge in board.Edges)
        {
            Add(edge.From, edge.To);
            Add(edge.To, edge.From);
        }
        return joined;
    }

    /// What a screen reader says for a node on the canvas: `About, box, connected to Home and Contact`.
    public static string Reads(CanvasNode node, IReadOnlyDictionary<string, CanvasNode> byId, IReadOnlyDictionary<string, List<string>> joined)
    {
        static string Line(CanvasNode of)
        {
            var words = string.Join(' ', of.Says.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return words.Length > 120 ? words[..119] + "\u2026" : words;
        }
        var says = Line(node);
        says = says.Length > 0 ? $"{says}, {node.KindName.ToLowerInvariant()}" : node.KindName;
        if (node.Kind == "prototype" && !node.Missing) says += $", version {node.Version}, {node.StateTitle.ToLowerInvariant()}";
        if (!joined.TryGetValue(node.Id, out var ids)) return says;
        var names = ids.Select(id => byId.TryGetValue(id, out var other) ? Line(other) is { Length: > 0 } words ? words : other.KindName.ToLowerInvariant() : "").Where(name => name.Length > 0).ToList();
        if (names.Count == 0) return says;
        if (names.Count > 4) names = names.Take(3).Append($"{names.Count - 3} more").ToList();
        return $"{says}, connected to {(names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1])}";
    }

    /// Whether a point is on the node's shape, not just in its box: an ellipse and a diamond leave their corners free.
    public static bool Holds(CanvasNode node, double x, double y)
    {
        var box = node.Box;
        if (!box.Holds(x, y) || box.Width <= 0 || box.Height <= 0) return false;
        var dx = (x - box.MidX) / (box.Width / 2);
        var dy = (y - box.MidY) / (box.Height / 2);
        return node.Shape switch
        {
            "ellipse" => dx * dx + dy * dy <= 1,
            "diamond" => Math.Abs(dx) + Math.Abs(dy) <= 1,
            _ => true,
        };
    }

    /// The middle of a side of a box. Every shape touches its box there.
    public static CanvasPoint Anchor(CanvasBox box, string side) => side switch
    {
        "top" => new(box.MidX, box.Y),
        "bottom" => new(box.MidX, box.Bottom),
        "left" => new(box.X, box.MidY),
        _ => new(box.Right, box.MidY),
    };

    /// The sides an arrow leaves and arrives at: the ones it names, else the pair that face each
    /// other along the longer way between the two boxes.
    public static (string From, string To) Sides(CanvasEdge edge, CanvasBox from, CanvasBox to)
    {
        var dx = to.MidX - from.MidX;
        var dy = to.MidY - from.MidY;
        // Boxes that overlap along one axis are joined along the other, whatever their centers say.
        var apartX = Math.Max(to.X - from.Right, from.X - to.Right);
        var apartY = Math.Max(to.Y - from.Bottom, from.Y - to.Bottom);
        var across = apartX >= 0 || apartY >= 0 ? apartX >= apartY : Math.Abs(dx) >= Math.Abs(dy);
        var (leave, arrive) = across
            ? (dx >= 0 ? ("right", "left") : ("left", "right"))
            : (dy >= 0 ? ("bottom", "top") : ("top", "bottom"));
        return (edge.FromSide.Length > 0 ? edge.FromSide : leave, edge.ToSide.Length > 0 ? edge.ToSide : arrive);
    }

    private static bool Sideways(string side) => side is "left" or "right";

    /// How many straight parts stand for a curve where a line is measured or pressed.
    private const int CurveParts = 16;

    /// The curve an arrow is drawn as: where it leaves, its two control points, and where it arrives.
    /// It leaves and arrives square to its sides, half the way between the two ends long.
    public static (CanvasPoint A, CanvasPoint C1, CanvasPoint C2, CanvasPoint B) Curve(CanvasEdge edge, CanvasBox from, CanvasBox to)
    {
        var (leave, arrive) = Sides(edge, from, to);
        return Curve(Anchor(from, leave), leave, Anchor(to, arrive), arrive);
    }

    public static (CanvasPoint A, CanvasPoint C1, CanvasPoint C2, CanvasPoint B) Curve(CanvasPoint a, string leave, CanvasPoint b, string arrive)
    {
        CanvasPoint Out(CanvasPoint at, string side)
        {
            var reach = Math.Max(24, Math.Abs(Sideways(side) ? b.X - a.X : b.Y - a.Y) / 2);
            return side switch
            {
                "left" => new(at.X - reach, at.Y),
                "top" => new(at.X, at.Y - reach),
                "bottom" => new(at.X, at.Y + reach),
                _ => new(at.X + reach, at.Y),
            };
        }
        return (a, Out(a, leave), Out(b, arrive), b);
    }

    private static CanvasPoint On((CanvasPoint A, CanvasPoint C1, CanvasPoint C2, CanvasPoint B) curve, double t)
    {
        var u = 1 - t;
        double At(double a, double b, double c, double d) => u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d;
        return new(At(curve.A.X, curve.C1.X, curve.C2.X, curve.B.X), At(curve.A.Y, curve.C1.Y, curve.C2.Y, curve.B.Y));
    }

    /// The points an arrow runs through, from its start to its end: an elbow's corners, or a curve in short straight parts.
    public static List<CanvasPoint> Route(CanvasEdge edge, CanvasBox from, CanvasBox to)
    {
        var (leave, arrive) = Sides(edge, from, to);
        var a = Anchor(from, leave);
        var b = Anchor(to, arrive);
        if (edge.Line != "elbow")
        {
            var curve = Curve(a, leave, b, arrive);
            var points = new List<CanvasPoint>(CurveParts + 1) { a };
            for (var part = 1; part < CurveParts; part++) points.Add(On(curve, (double)part / CurveParts));
            points.Add(b);
            return points;
        }
        // Straight ahead, or with one step across half way.
        var (outX, outY) = Out(leave);
        var (inX, inY) = Out(arrive);
        if (outX == -inX && outY == -inY && (b.X - a.X) * outX + (b.Y - a.Y) * outY > 0)
        {
            if (Sideways(leave))
            {
                if (a.Y == b.Y) return new() { a, b };
                var middle = (a.X + b.X) / 2;
                return new() { a, new(middle, a.Y), new(middle, b.Y), b };
            }
            if (a.X == b.X) return new() { a, b };
            var half = (a.Y + b.Y) / 2;
            return new() { a, new(a.X, half), new(b.X, half), b };
        }
        // One turn, when that goes on the way it leaves and comes in from outside.
        if (Sideways(leave) != Sideways(arrive))
        {
            var turn = Sideways(leave) ? new CanvasPoint(b.X, a.Y) : new CanvasPoint(a.X, b.Y);
            if ((turn.X - a.X) * outX + (turn.Y - a.Y) * outY >= Stub && (turn.X - b.X) * inX + (turn.Y - b.Y) * inY >= Stub) return new() { a, turn, b };
        }
        return Around(a, leave, b, arrive, from, to);
    }

    /// How far an arrow with corners goes straight out of a shape before it turns.
    private const double Stub = 20;

    private static (int X, int Y) Out(string side) => side switch { "left" => (-1, 0), "top" => (0, -1), "bottom" => (0, 1), _ => (1, 0) };

    /// The way round for an arrow that can't go straight there, such as one back to an earlier step: the
    /// shortest with the fewest corners, along lines beside and between the two boxes and never through them.
    private static List<CanvasPoint> Around(CanvasPoint a, string leave, CanvasPoint b, string arrive, CanvasBox from, CanvasBox to)
    {
        var (first, last) = (Out(leave), Out(arrive));
        var start = new CanvasPoint(a.X + first.X * Stub, a.Y + first.Y * Stub);
        var end = new CanvasPoint(b.X + last.X * Stub, b.Y + last.Y * Stub);
        // Lines between two boxes that are close lie half way, so the arrow isn't drawn along an edge.
        double[] xs = new[] { start.X, end.X, from.X - Stub, from.Right + Stub, to.X - Stub, to.Right + Stub, (from.Right + to.X) / 2, (to.Right + from.X) / 2 }.Distinct().Order().ToArray();
        double[] ys = new[] { start.Y, end.Y, from.Y - Stub, from.Bottom + Stub, to.Y - Stub, to.Bottom + Stub, (from.Bottom + to.Y) / 2, (to.Bottom + from.Y) / 2 }.Distinct().Order().ToArray();
        static bool Crosses(CanvasBox box, double x1, double y1, double x2, double y2) =>
            Math.Max(x1, x2) > box.X && Math.Min(x1, x2) < box.Right && Math.Max(y1, y2) > box.Y && Math.Min(y1, y2) < box.Bottom;
        (int Dx, int Dy)[] ways = { (1, 0), (-1, 0), (0, 1), (0, -1) };
        // Dijkstra over the crossings of these lines, with the way it came in, since a corner has a price.
        var best = new Dictionary<(int X, int Y, int Way), double>();
        var before = new Dictionary<(int X, int Y, int Way), (int X, int Y, int Way)>();
        var queue = new PriorityQueue<(int X, int Y, int Way), double>();
        var begins = (Array.IndexOf(xs, start.X), Array.IndexOf(ys, start.Y), Array.IndexOf(ways, first));
        best[begins] = 0;
        queue.Enqueue(begins, 0);
        while (queue.TryDequeue(out var at, out var cost))
        {
            if (cost > best[at]) continue;
            if (xs[at.X] == end.X && ys[at.Y] == end.Y)
            {
                var points = new List<CanvasPoint> { b, end };
                for (var step = at; ; step = before[step])
                {
                    points.Add(new(xs[step.X], ys[step.Y]));
                    if (!before.ContainsKey(step)) break;
                }
                points.Add(a);
                points.Reverse();
                return Straightened(points);
            }
            for (var way = 0; way < ways.Length; way++)
            {
                var (dx, dy) = ways[way];
                // Never back the way it came.
                if (dx == -ways[at.Way].Dx && dy == -ways[at.Way].Dy) continue;
                var (x, y) = (at.X + dx, at.Y + dy);
                if (x < 0 || y < 0 || x >= xs.Length || y >= ys.Length) continue;
                if (Crosses(from, xs[at.X], ys[at.Y], xs[x], ys[y]) || Crosses(to, xs[at.X], ys[at.Y], xs[x], ys[y])) continue;
                var arrives = xs[x] == end.X && ys[y] == end.Y && (dx, dy) != (-last.X, -last.Y);
                var next = cost + Math.Abs(xs[x] - xs[at.X]) + Math.Abs(ys[y] - ys[at.Y]) + (way == at.Way ? 0 : 40) + (arrives ? 40 : 0);
                if (best.TryGetValue((x, y, way), out var known) && known <= next) continue;
                best[(x, y, way)] = next;
                before[(x, y, way)] = at;
                queue.Enqueue((x, y, way), next);
            }
        }
        // The boxes overlap so that nothing is free: straight there.
        return Straightened(Sideways(leave) ? new() { a, new(b.X, a.Y), b } : new() { a, new(a.X, b.Y), b });
    }

    /// Without the points that lie on a straight part.
    private static List<CanvasPoint> Straightened(List<CanvasPoint> points)
    {
        var kept = new List<CanvasPoint>();
        foreach (var point in points)
        {
            if (kept.Count > 0 && kept[^1] == point) continue;
            if (kept.Count > 1 && ((kept[^1].X == point.X && kept[^2].X == point.X) || (kept[^1].Y == point.Y && kept[^2].Y == point.Y))) kept[^1] = point;
            else kept.Add(point);
        }
        return kept;
    }

    /// The three corners of the head of an arrow that ends at `tip` coming from `before`.
    public static CanvasPoint[] Head(CanvasPoint before, CanvasPoint tip, double size = 10)
    {
        var dx = tip.X - before.X;
        var dy = tip.Y - before.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001) return new[] { tip, tip, tip };
        dx /= length;
        dy /= length;
        var backX = tip.X - dx * size;
        var backY = tip.Y - dy * size;
        var half = size * 0.45;
        return new[] { tip, new CanvasPoint(backX - dy * half, backY + dx * half), new CanvasPoint(backX + dy * half, backY - dx * half) };
    }

    /// The strokes at the end of a relation's line that arrives at `tip` from `before`: a crow's foot
    /// for many, a bar across for one. Each is a line between two points.
    public static List<(CanvasPoint From, CanvasPoint To)> Relation(string end, CanvasPoint before, CanvasPoint tip, double size = 12)
    {
        var strokes = new List<(CanvasPoint, CanvasPoint)>();
        var (dx, dy) = (tip.X - before.X, tip.Y - before.Y);
        var length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 0.001 || end is not ("one" or "many")) return strokes;
        dx /= length;
        dy /= length;
        var half = size / 2;
        var back = new CanvasPoint(tip.X - dx * size, tip.Y - dy * size);
        if (end == "many")
        {
            strokes.Add((back, new(tip.X - dy * half, tip.Y + dx * half)));
            strokes.Add((back, new(tip.X + dy * half, tip.Y - dx * half)));
        }
        else strokes.Add((new(back.X - dy * half, back.Y + dx * half), new(back.X + dy * half, back.Y - dx * half)));
        return strokes;
    }

    /// The point half way along a route: where the arrow's label sits.
    public static CanvasPoint Middle(IReadOnlyList<CanvasPoint> route)
    {
        double total = 0;
        for (var index = 1; index < route.Count; index++) total += Length(route[index - 1], route[index]);
        var left = total / 2;
        for (var index = 1; index < route.Count; index++)
        {
            var part = Length(route[index - 1], route[index]);
            if (part >= left && part > 0)
            {
                var t = left / part;
                return new(route[index - 1].X + (route[index].X - route[index - 1].X) * t, route[index - 1].Y + (route[index].Y - route[index - 1].Y) * t);
            }
            left -= part;
        }
        return route.Count > 0 ? route[0] : default;
    }

    private static double Length(CanvasPoint a, CanvasPoint b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));

    /// The box an arrow's route lies in, for telling whether it is in view.
    public static CanvasBox Around(IReadOnlyList<CanvasPoint> route)
    {
        var box = new CanvasBox(route[0].X, route[0].Y, 0, 0);
        foreach (var point in route) box = box.With(new CanvasBox(point.X, point.Y, 0, 0));
        return box.Grown(12);
    }

    /// Where a comment's marker sits: the top right corner of its node, the middle of its arrow, or
    /// its spot. Null for a comment on the whole canvas and for one whose node or arrow is gone:
    /// those are in the list only.
    public static CanvasPoint? Marker(CanvasComment comment, CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        if (comment.On.Length == 0) return comment is { X: { } x, Y: { } y } ? new CanvasPoint(x, y) : null;
        if (byId.TryGetValue(comment.On, out var node)) return new CanvasPoint(node.Box.Right, node.Y);
        if (board.Edges.FirstOrDefault(edge => edge.Id == comment.On) is { } arrow
            && byId.TryGetValue(arrow.From, out var from) && byId.TryGetValue(arrow.To, out var to))
            return Middle(Route(arrow, from.Box, to.Box));
        return null;
    }

    /// What a comment is on, in words.
    public static string About(CanvasComment comment, CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        if (comment.On.Length == 0) return comment.X is not null && comment.Y is not null ? "On a spot" : "On the whole page";
        if (byId.TryGetValue(comment.On, out var node)) return $"On {node.Spoken}";
        if (board.Edges.FirstOrDefault(edge => edge.Id == comment.On) is { } arrow)
        {
            string End(string id) => byId.TryGetValue(id, out var end) && end.Says.Trim().Length > 0 ? end.Says.Trim() : id;
            return $"On the arrow from {End(arrow.From)} to {End(arrow.To)}";
        }
        return "On something removed since";
    }

    /// A table node's rows: the cells of each and whether it is a key row.
    public static List<(IReadOnlyList<string> Cells, bool Key)> Rows(CanvasNode node)
    {
        var rows = new List<(IReadOnlyList<string>, bool)>();
        foreach (var row in node.Rows ?? new())
        {
            var isKey = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.True;
            var cells = row.ValueKind == JsonValueKind.Object && row.TryGetProperty("cells", out var inner) ? inner : row;
            if (cells.ValueKind != JsonValueKind.Array) continue;
            rows.Add((cells.EnumerateArray().Select(cell => cell.ValueKind == JsonValueKind.String ? cell.GetString() ?? "" : cell.ToString()).ToList(), isKey));
        }
        return rows;
    }

    /// How tall a table's head and each of its rows are; the core sizes a table by the same.
    public const double TableHead = 36, TableRow = 26;

    /// Whether a table is an entity's: every row a column's name, its type, and its keys (FK, UK).
    public static bool IsEntity(IReadOnlyList<(IReadOnlyList<string> Cells, bool Key)> rows) => rows.Count > 0 && rows.All(row =>
        row.Cells.Count is > 0 and <= 3 && (row.Cells.Count < 3 || row.Cells[2].Split(',', ' ').All(mark => mark is "" or "FK" or "UK")))
        && rows.Any(row => row.Key || row.Cells.Count == 3);

    /// Whether two reads of a node draw the same: the page builds again only the nodes that don't.
    public static bool Same(CanvasNode a, CanvasNode b) =>
        a with { Rows = null } == b with { Rows = null } && RowsText(a) == RowsText(b);

    private static string RowsText(CanvasNode node) => node.Rows is { Count: > 0 } rows ? JsonSerializer.Serialize(rows) : "";

    /// A text node's lines as the page shows them: a line that starts with `#` is a heading, shown without its marks.
    // ponytail: headings only; the Markdown styler when text nodes get the editor (step 4).
    public static List<(string Text, bool Heading)> Lines(string text) =>
        text.Replace("\r", "").Split('\n').Select(line =>
        {
            var marks = line.TakeWhile(letter => letter == '#').Count();
            var heading = marks is > 0 and <= 6 && line.Length > marks && line[marks] == ' ';
            return (heading ? line[(marks + 1)..].Trim() : line, heading);
        }).ToList();

    /// The word beside a diagram's name: "ER, 3 tables", "Flow", or "New" while nothing is in it.
    public static string DiagramFacts(CanvasNode diagram, IReadOnlyList<CanvasNode> nodes)
    {
        var inside = CanvasEdits.WithInside(nodes, [diagram.Id]);
        if (inside.Count <= 1) return "New";
        var tables = nodes.Count(node => node.Kind == "table" && inside.Contains(node.Id));
        return tables == 0 ? "Flow" : $"ER, {tables} {(tables == 1 ? "table" : "tables")}";
    }

    /// A node's first words, short enough to stand in a line with others; its kind when it has none.
    public static string Short(CanvasNode node, int most = 24)
    {
        var says = node.Says.Trim().Split('\n')[0].Trim();
        return says.Length == 0 ? node.KindName : says.Length <= most ? says : says[..(most - 1)].TrimEnd(' ', '.', ',') + "\u2026";
    }

    /// What a comment is on, in a few words for its line in the list: "About page", "Page", "Spot", "Arrow".
    public static string Place(CanvasComment comment, CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId)
    {
        if (comment.On.Length == 0) return comment.X is not null && comment.Y is not null ? "Spot" : "Page";
        if (byId.TryGetValue(comment.On, out var node)) return Short(node);
        return board.Edges.Any(edge => edge.Id == comment.On) ? "Arrow" : "Removed";
    }

    /// Where a page's picture goes: `site-map.png`, `site-map-2.png` when that is taken.
    public static string FreeFile(string folder, string name, string ending, Func<string, bool> taken)
    {
        var words = string.Join('-', name.ToLowerInvariant().Split([.. Path.GetInvalidFileNameChars(), ' ', '.'], StringSplitOptions.RemoveEmptyEntries));
        if (words.Length == 0) words = "design";
        if (words.Length > 80) words = words[..80];
        var file = Path.Combine(folder, words + ending);
        for (var next = 2; taken(file); next++) file = Path.Combine(folder, $"{words}-{next}{ending}");
        return file;
    }

    /// "3 items" for a page.
    public static string Counts(CanvasInfo canvas) => $"{canvas.Count} {(canvas.Count == 1 ? "item" : "items")}";
}

/// The text a person gives an agent so that it draws in Design: it names the project, the page, and the commands.
public static class DesignRequest
{
    public static string Prototype(string projectName, string projectKey, string? page) => $"""
        Make a prototype for the project "{projectName}" ({projectKey}) in Tavlane, and put it on {Page(page)}.
        Read the project first: tavlane handoff {projectKey}
        A prototype is one folder of plain HTML, CSS and JavaScript with index.html first: no build step, nothing from the network, sample data inline, and every button does something.
        Save it with: tavlane prototype-add {projectKey} "<name>" --folder <folder>{(page is null ? "" : $" --canvas {page}")}
        What it should show:{" "}
        """;

    public static string Any(string projectName, string projectKey, string? page) => $"""
        Add a design for the project "{projectName}" ({projectKey}) in Tavlane to {Page(page)}.
        Read the project first: tavlane handoff {projectKey}
        A flow or an ER diagram is Mermaid text (flowchart or erDiagram): tavlane {(page is null ? $"canvas-add {projectKey} \"Page 1\"" : $"canvas-edit {page}")} --mermaid @diagram.mmd
        A page to click through is a folder with index.html: tavlane prototype-add {projectKey} "<name>" --folder <folder>{(page is null ? "" : $" --canvas {page}")}
        What it should show:{" "}
        """;

    private static string Page(string? page) => page is null ? "its first design page" : $"its design page {page}";
}

/// What the Design tab and the sidebar read. Lists and counts read no document; the open canvas's
/// document is read once, and again only after the store changed.
public sealed class CanvasModel
{
    private readonly AppModel model;
    private Dictionary<string, CanvasCounts>? counts;
    private (string ProjectId, List<CanvasInfo> List)? listed;
    private CanvasBoard? board;
    private bool stale;
    private (string CanvasId, List<CanvasComment> List)? comments;
    /// The page each project was last on, until the app closes.
    private readonly Dictionary<string, string> last = new(StringComparer.Ordinal);

    /// How many documents were read: a list or a count reads none.
    public int DocumentReads { get; private set; }

    /// The open canvas's selection, edits, and Undo.
    public CanvasEditor Editor { get; }

    public CanvasModel(AppModel model)
    {
        this.model = model;
        Editor = new CanvasEditor(model);
        model.Reloaded += () =>
        {
            counts = null;
            listed = null;
            comments = null;
            stale = true;
        };
        // Another project has other pages: `Enter` opens the one it was on.
        model.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(AppModel.Destination)) model.OpenCanvasId = null;
            if (change.PropertyName == nameof(AppModel.OpenCanvasId) && model.OpenCanvasId is { } page && model.Destination.ProjectId is { } project) last[project] = page;
        };
    }

    public CanvasCounts Counts(string projectId)
    {
        counts ??= Read(() => model.Store.Canvas<Dictionary<string, CanvasCounts>>("canvas_counts")) ?? new();
        return counts.TryGetValue(projectId, out var found) ? found : new CanvasCounts();
    }

    /// The project's pages in their own order.
    public IReadOnlyList<CanvasInfo> List(Project project)
    {
        if (listed is { } kept && kept.ProjectId == project.Id) return kept.List;
        var list = Read(() => model.Store.Canvas<List<CanvasInfo>>("list_canvases", new { project = project.Id })) ?? new();
        listed = (project.Id, list);
        return list;
    }

    /// Design opens on a page: the one the project was on, else its first. False when it has none.
    public bool Enter(Project project)
    {
        if (model.OpenCanvasId is not null && Open is not null) return true;
        var pages = List(project);
        if (pages.Count == 0) return false;
        model.OpenCanvasId = (last.TryGetValue(project.Id, out var was) ? pages.FirstOrDefault(page => page.Id == was) : null)?.Id ?? pages[0].Id;
        return true;
    }

    /// The page before (-1) or after (1) the open one; false at either end.
    public bool Step(Project project, int by)
    {
        var pages = List(project).ToList();
        var to = pages.FindIndex(page => page.Id == model.OpenCanvasId) + by;
        if (to < 0 || to >= pages.Count) return false;
        model.OpenCanvasId = pages[to].Id;
        return true;
    }

    /// Puts a page at another place in the order.
    public bool MovePage(string canvas, int index) => Write(() => model.Store.Canvas<List<CanvasInfo>>("move_canvas", new { canvas, index }));

    /// The open page, or null when none is. One that is gone (deleted or archived by an agent) is
    /// left; `Enter` opens another.
    public CanvasBoard? Open
    {
        get
        {
            if (model.OpenCanvasId is not { } id) return board = null;
            if (board is not null && board.Id == id && !stale) return board;
            stale = false;
            DocumentReads++;
            board = Read(() => model.Store.Canvas<CanvasBoard>("get_canvas", new { canvas = id }));
            if (board is null || board.Archived) model.OpenCanvasId = null;
            return board is { Archived: false } ? board : board = null;
        }
    }

    /// Who made the newest change of the open page: an agent's name, or "" for the app.
    public string LastActor => model.OpenCanvasId is { } id
        ? Read(() => model.Store.Canvas<CanvasHistory>("get_canvas", new { canvas = id, view = "history" }))?.History.FirstOrDefault()?.Actor ?? "" : "";

    /// The ids of the prototypes that are on a page of the project.
    public HashSet<string> Placed(Project project) => List(project)
        .SelectMany(page => page.Id == model.OpenCanvasId && Open is { } open ? open.Nodes
            : Read(() => model.Store.Canvas<CanvasBoard>("get_canvas", new { canvas = page.Id }))?.Nodes ?? new())
        .Where(node => node.Kind == "prototype").Select(node => node.PrototypeId).ToHashSet();

    /// The open canvas's comments, open and resolved, oldest first: one read, kept until the store changes.
    public IReadOnlyList<CanvasComment> Comments
    {
        get
        {
            if (model.OpenCanvasId is not { } id) return Array.Empty<CanvasComment>();
            if (comments is { } kept && kept.CanvasId == id) return kept.List;
            var list = Read(() => model.Store.Canvas<CanvasCommentList>("list_canvas_comments", new { canvas = id, resolved = true }))?.Comments ?? new();
            comments = (id, list);
            return list;
        }
    }

    /// Adds a comment to the open canvas: on a node or an arrow, on a spot, or on the canvas as a whole.
    public bool AddComment(string text, string on = "", CanvasPoint? spot = null)
    {
        if (model.OpenCanvasId is not { } id || text.Trim().Length == 0) return false;
        object args = spot is { } at ? new { canvas = id, text, x = at.X, y = at.Y }
            : on.Length > 0 ? new { canvas = id, text, on }
            : new { canvas = id, text };
        return Write(() => model.Store.Canvas<CanvasComment>("add_canvas_comment", args));
    }

    public bool Resolve(long comment, bool reopen = false) =>
        model.OpenCanvasId is { } id && Write(() => model.Store.Canvas<CanvasComment>("resolve_canvas_comment", new { canvas = id, comment, reopen }));

    /// A new, empty page in a project, opened at once: `Page 2`, by the first number that is free.
    public CanvasInfo? Create(Project project)
    {
        var taken = List(project).Select(canvas => canvas.Name).ToHashSet();
        var name = Enumerable.Range(1, int.MaxValue).Select(number => $"Page {number}").First(candidate => !taken.Contains(candidate));
        CanvasInfo? made = null;
        if (!Write(() => made = model.Store.Canvas<CanvasInfo>("create_canvas", new { project = project.Id, name }))) return null;
        Show(made! with { ProjectId = project.Id });
        return made;
    }

    public bool Rename(string canvas, string name) =>
        name.Trim().Length > 0 && Write(() => model.Store.Canvas<CanvasInfo>("update_canvas", new { canvas, name = name.Trim() }));

    public bool Duplicate(string canvas) => Write(() => model.Store.Canvas<CanvasInfo>("duplicate_canvas", new { canvas }));

    /// Archived, a canvas leaves the list and keeps everything; the Archive page lists it.
    public bool Archive(string canvas, bool archived = true) =>
        Write(() => model.Store.Canvas<CanvasInfo>(archived ? "archive_canvas" : "restore_canvas", new { canvas }));

    /// Deletes a canvas for good, with its comments and History.
    public bool Delete(string canvas) => Write(() => model.Store.Canvas<Dictionary<string, string>>("delete_canvas", new { canvas }));

    // The app's own write: a refusal is shown, and the lists and counts are read again.
    private bool Write<T>(Func<T> write) where T : class
    {
        if (model.Attempt(write) is null) return false;
        model.ReloadTasks();
        return true;
    }

    /// Opens a canvas found by a search, in its own project.
    public void Show(CanvasInfo canvas)
    {
        if (canvas.ProjectId.Length > 0) model.Destination = Destination.Project(canvas.ProjectId);
        model.ProjectTab = ProjectTab.Canvas;
        model.OpenCanvasId = canvas.Id;
    }

    // A read that fails (a canvas that is gone) is an empty answer, not an error dialog.
    private static T? Read<T>(Func<T> read) where T : class
    {
        try { return read(); }
        catch (CoreException) { return null; }
    }
}
