using System.Text.Json;

namespace Tavlane.Core;

// Editing a canvas in the app (OB-44, step 4). Every edit is one `update_canvas` call with
// operations by id, the same call an agent makes, so an edit here and an agent's edit of another
// node are both kept. The inverse of each edit is kept for Undo. Geometry a control would
// otherwise decide (what a press lands on, what a drag selects, where aligned nodes go) is in
// `CanvasEdits`, without a control.

/// Where a press on a selected node lands.
public enum CanvasGrip { None, Body, Corner, Edge }

/// A thin line that shows what a dragged node lines up with: upright at an x, or level at a y, from one end to the other.
public readonly record struct CanvasGuide(bool Upright, double At, double From, double To);

public static class CanvasEdits
{
    public const double MinWidth = 40;
    public const double MinHeight = 24;
    /// The room a diagram's frame keeps around what is in it.
    public const double Inset = 24;

    /// The ids given and every node inside one of them, however deep: what moves with a group.
    public static HashSet<string> WithInside(IReadOnlyList<CanvasNode> nodes, IEnumerable<string> ids)
    {
        var all = new HashSet<string>(ids);
        // A node's group is before it in no particular order, so go around until nothing is added.
        for (var added = true; added;)
        {
            added = false;
            foreach (var node in nodes)
            {
                if (node.Group.Length > 0 && all.Contains(node.Group) && all.Add(node.Id)) added = true;
            }
        }
        return all;
    }

    /// The four handles an arrow is drawn from, at the middle of each side.
    public static readonly string[] Handles = { "top", "right", "bottom", "left" };

    /// The handle a point is on, within `reach` of the middle of its side, or null.
    public static string? Handle(CanvasBox box, double x, double y, double reach) => Handles.FirstOrDefault(side =>
    {
        var at = CanvasPlan.Anchor(box, side);
        return Math.Abs(x - at.X) <= reach && Math.Abs(y - at.Y) <= reach;
    });

    /// What a flow's steps are: they have an arrow at each side that adds the next one.
    public static bool HasNext(CanvasNode node) => node.Kind is "shape" or "task" or "text" or "table";

    /// Where the arrow that adds the next step is, `away` from the middle of a side.
    public static CanvasPoint NextAt(CanvasBox box, string side, double away)
    {
        var at = CanvasPlan.Anchor(box, side);
        return side switch { "top" => new(at.X, at.Y - away), "bottom" => new(at.X, at.Y + away), "left" => new(at.X - away, at.Y), _ => new(at.X + away, at.Y) };
    }

    /// The side whose next-step arrow a point is on, or null.
    public static string? Next(CanvasBox box, double x, double y, double away, double reach) => Handles.FirstOrDefault(side =>
        NextAt(box, side, away) is var at && Math.Abs(x - at.X) <= reach && Math.Abs(y - at.Y) <= reach);

    /// An arrow drawn between two steps of a flow has corners; between tables, and to or from a frame or a picture, it is a curve.
    public static string Line(CanvasNode from, CanvasNode to) =>
        from.Kind is "shape" or "task" && to.Kind is "shape" or "task" ? "elbow" : "";

    /// The row of a table at a height on the page, or -1 on its head and past its last row.
    public static int RowAt(CanvasNode node, double y)
    {
        var row = node.Kind == "table" ? (int)Math.Floor((y - node.Y - CanvasPlan.TableHead) / CanvasPlan.TableRow) : -1;
        return row >= 0 && row < (node.Rows?.Count ?? 0) && y < node.Box.Bottom ? row : -1;
    }

    /// Where a relation leaves a table's row: the middle of the row's end at a side.
    public static CanvasPoint RowAnchor(CanvasNode node, int row, string side) =>
        new(side == "left" ? node.X : node.Box.Right, node.Y + CanvasPlan.TableHead + (row + 0.5) * CanvasPlan.TableRow);

    /// The end of a table's row a point is on, within `reach` of the table's edge: a relation is drawn from it.
    public static (int Row, string Side)? RowHandle(CanvasNode node, double x, double y, double reach)
    {
        if (RowAt(node, y) is var row && row < 0) return null;
        return Math.Abs(x - node.X) <= reach ? (row, "left") : Math.Abs(x - node.Box.Right) <= reach ? (row, "right") : null;
    }

    /// The ends of an arrow drawn from one node to another. Between tables it is a relation: a key row
    /// is the one of it, another column the many; without rows to tell, one to many.
    public static (string From, string To) Ends(CanvasNode from, int fromRow, CanvasNode to, int toRow)
    {
        if (from.Kind != "table" || to.Kind != "table") return ("", "");
        bool? Key(CanvasNode table, int row) => row < 0 ? null : CanvasPlan.Rows(table)[row].Key;
        return (Key(from, fromRow), Key(to, toRow)) switch
        {
            (true, true) => ("one", "one"),
            (false, not false) => ("many", "one"),
            _ => ("one", "many"),
        };
    }

    /// Whether a point is on the resize corner of a box: its bottom right, within `reach`.
    public static bool Corner(CanvasBox box, double x, double y, double reach) =>
        Math.Abs(x - box.Right) <= reach && Math.Abs(y - box.Bottom) <= reach;

    /// What a press at a point of a selected node starts: the corner resizes, a handle draws an arrow.
    public static (CanvasGrip Grip, string Side) Grip(CanvasBox box, double x, double y, double reach)
    {
        if (Corner(box, x, y, reach)) return (CanvasGrip.Corner, "");
        if (Handle(box, x, y, reach) is { } side) return (CanvasGrip.Edge, side);
        return box.Holds(x, y) ? (CanvasGrip.Body, "") : (CanvasGrip.None, "");
    }

    /// A box with its bottom right corner dragged to a point; never smaller than a node can be.
    public static CanvasBox Resized(CanvasBox box, double x, double y) =>
        box with { Width = Math.Max(MinWidth, Math.Round(x - box.X)), Height = Math.Max(MinHeight, Math.Round(y - box.Y)) };

    /// A shape's box as another shape: a diamond and an ellipse have less room for words, so it grows about
    /// its middle to the size the core gives a new one with these words, never smaller than it is.
    public static CanvasBox RoomFor(CanvasNode node, string shape)
    {
        if (shape is not ("diamond" or "ellipse")) return node.Box;
        var lines = node.Text.Split('\n');
        double longest = Math.Min(28, lines.Max(line => line.Length)), count = lines.Sum(line => Math.Max(1, (line.Length + 27) / 28));
        var (width, height) = shape == "diamond" ? (Math.Clamp(longest * 9 + 90, 150, 340), Math.Max(count * 20 + 60, 90)) : (Math.Clamp(longest * 8 + 64, 130, 300), Math.Max(count * 20 + 40, 64));
        (width, height) = (Math.Max(width, node.Width), Math.Max(height, node.Height));
        return new CanvasBox(Math.Round(node.Box.MidX - width / 2), Math.Round(node.Box.MidY - height / 2), width, height);
    }

    /// The nodes a dragged box selects: those it touches, and a group only when it is wholly inside.
    public static List<string> Marquee(IReadOnlyList<CanvasNode> nodes, CanvasBox box) =>
        nodes.Where(node => node.Kind == "group"
                ? node.X >= box.X && node.Y >= box.Y && node.Box.Right <= box.Right && node.Box.Bottom <= box.Bottom
                : node.Box.Touches(box))
            .Select(node => node.Id).ToList();

    /// How far a dragged box moves so that an edge or its middle lines up with one of the others', when
    /// one is within `within`: the nearest across and the nearest up and down, each with its guide.
    public static (double Dx, double Dy, List<CanvasGuide> Guides) Snap(CanvasBox box, IEnumerable<CanvasBox> others, double within)
    {
        (double By, double At, CanvasBox Other)? across = null, along = null;
        foreach (var other in others)
        {
            foreach (var to in new[] { other.X, other.MidX, other.Right })
            foreach (var from in new[] { box.X, box.MidX, box.Right })
            {
                if (Math.Abs(to - from) <= Math.Min(within, across is { } best ? Math.Abs(best.By) - 0.01 : within)) across = (to - from, to, other);
            }
            foreach (var to in new[] { other.Y, other.MidY, other.Bottom })
            foreach (var from in new[] { box.Y, box.MidY, box.Bottom })
            {
                if (Math.Abs(to - from) <= Math.Min(within, along is { } best ? Math.Abs(best.By) - 0.01 : within)) along = (to - from, to, other);
            }
        }
        var (dx, dy) = (across?.By ?? 0, along?.By ?? 0);
        var now = box with { X = box.X + dx, Y = box.Y + dy };
        var guides = new List<CanvasGuide>();
        if (across is { } x) guides.Add(new(true, x.At, Math.Min(now.Y, x.Other.Y), Math.Max(now.Bottom, x.Other.Bottom)));
        if (along is { } y) guides.Add(new(false, y.At, Math.Min(now.X, y.Other.X), Math.Max(now.Right, y.Other.Right)));
        return (dx, dy, guides);
    }

    /// The diagram a dropped shape joins: the innermost group under the middle of its box, "" for none.
    public static string Joining(IReadOnlyList<CanvasNode> nodes, CanvasBox box, IReadOnlySet<string> held)
    {
        for (var order = CanvasPlan.DrawOrder(nodes); order.Count > 0; order.RemoveAt(order.Count - 1))
        {
            if (order[^1] is { Kind: "group" } group && !held.Contains(group.Id) && group.Box.Holds(box.MidX, box.MidY)) return group.Id;
        }
        return "";
    }

    private static readonly string[] UnreadMermaid =
    {
        "sequenceDiagram", "classDiagram", "stateDiagram", "gantt", "pie", "journey", "gitGraph", "mindmap", "timeline", "quadrantChart",
        "requirementDiagram", "C4Context", "C4Container", "C4Component", "C4Dynamic", "C4Deployment", "sankey-beta", "xychart-beta", "block-beta",
        "packet-beta", "kanban", "architecture-beta", "zenuml",
    };

    /// Whether text is Mermaid of a kind that isn't read here (a sequence chart, a pie): by its first
    /// word, on a first line with nothing else but what such a line can have.
    public static bool IsUnreadMermaid(string text)
    {
        var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("%%", StringComparison.Ordinal)).ToList();
        if (lines.Count < 2) return false;
        var word = lines[0].Split(' ', ':')[0];
        return UnreadMermaid.Any(kind => word == kind || word == kind + "-v2");
    }

    /// Whether pasted text is a web page: a prototype.
    public static bool IsHtml(string text)
    {
        var start = text.TrimStart();
        return start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) || start.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
    }

    /// The first of `prefix1`, `prefix2`, … that no node or arrow has, and none of `more` either.
    public static string FreshId(CanvasBoard? board, string prefix, IEnumerable<string>? more = null)
    {
        var taken = (board?.Nodes.Select(node => node.Id) ?? []).Concat(board?.Edges.Select(edge => edge.Id) ?? []).Concat(more ?? []).ToHashSet();
        return Enumerable.Range(1, int.MaxValue).Select(number => $"{prefix}{number}").First(id => !taken.Contains(id));
    }

    public static readonly string[] Alignments = { "left", "center", "right", "top", "middle", "bottom" };

    /// Where each node goes when they are aligned: on the outermost edge of them all, or on the
    /// middle of their bounds. Only the nodes that move are in the answer.
    public static Dictionary<string, CanvasPoint> Align(IReadOnlyList<CanvasNode> nodes, string how)
    {
        var moved = new Dictionary<string, CanvasPoint>();
        if (CanvasPlan.Bounds(nodes) is not { } all) return moved;
        foreach (var node in nodes)
        {
            var to = how switch
            {
                "left" => new CanvasPoint(all.X, node.Y),
                "right" => new CanvasPoint(all.Right - node.Width, node.Y),
                "center" => new CanvasPoint(Math.Round(all.MidX - node.Width / 2), node.Y),
                "top" => new CanvasPoint(node.X, all.Y),
                "bottom" => new CanvasPoint(node.X, all.Bottom - node.Height),
                "middle" => new CanvasPoint(node.X, Math.Round(all.MidY - node.Height / 2)),
                _ => new CanvasPoint(node.X, node.Y),
            };
            if (to.X != node.X || to.Y != node.Y) moved[node.Id] = to;
        }
        return moved;
    }

    /// The arrow a point is on, within `reach` of its line, or null. The last drawn wins.
    public static CanvasEdge? EdgeAt(CanvasBoard board, IReadOnlyDictionary<string, CanvasNode> byId, double x, double y, double reach)
    {
        CanvasEdge? found = null;
        foreach (var edge in board.Edges)
        {
            if (!byId.TryGetValue(edge.From, out var from) || !byId.TryGetValue(edge.To, out var to)) continue;
            var route = CanvasPlan.Route(edge, from.Box, to.Box);
            for (var index = 1; index < route.Count; index++)
            {
                if (Away(route[index - 1], route[index], x, y) <= reach) found = edge;
            }
        }
        return found;
    }

    // How far a point is from a line between two points.
    private static double Away(CanvasPoint a, CanvasPoint b, double x, double y)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = dx * dx + dy * dy;
        var along = length == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / length, 0, 1);
        return Math.Sqrt(Math.Pow(x - (a.X + along * dx), 2) + Math.Pow(y - (a.Y + along * dy), 2));
    }

    /// A node's words as one text to edit: a shape's or a text's text, a group's or an image's
    /// label, and a table as its name on the first line and a column a line after it, `id uuid pk`: its
    /// name, its type, and its keys. A row that doesn't read back that way has its cells parted by
    /// " | ", and "* " in front when it is a key row. A task and a prototype have none: they show the thing itself.
    public static string? Text(CanvasNode node) => node.Kind switch
    {
        "text" or "shape" => node.Text,
        "group" or "image" => node.Label,
        "table" => string.Join("\n", new[] { node.Label }.Concat(
            CanvasPlan.Rows(node).Select(row => RowText(row.Cells, row.Key)))),
        _ => null,
    };

    private static readonly string[] Marks = { "PK", "FK", "UK" };

    private static string RowText(IReadOnlyList<string> cells, bool key)
    {
        var line = string.Join(' ', cells.Take(2).Append(key ? "pk" : "").Concat(cells.Skip(2).Select(cell => cell.ToLowerInvariant())).Where(part => part.Length > 0));
        var (read, isKey) = Row(line);
        if (isKey == key && read.SequenceEqual(cells)) return line;
        return (key ? "* " : "") + string.Join(" | ", cells) + (cells.Count == 1 ? " |" : "");
    }

    /// A line of an edited table as its cells: `id uuid pk`, or cells parted by "|".
    private static (string[] Cells, bool Key) Row(string line)
    {
        line = line.Trim();
        var starred = line.StartsWith("* ", StringComparison.Ordinal);
        if (starred || line.Contains('|'))
        {
            var cells = (starred ? line[2..] : line).Split('|').Select(cell => cell.Trim()).ToList();
            while (cells.Count > 1 && cells[^1].Length == 0) cells.RemoveAt(cells.Count - 1);
            return (cells.ToArray(), starred);
        }
        var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
        var marks = new List<string>();
        while (words.Count > 1 && words[^1].Trim(',').ToUpperInvariant() is var mark && Marks.Contains(mark))
        {
            marks.Insert(0, mark);
            words.RemoveAt(words.Count - 1);
        }
        var key = marks.Remove("PK");
        var parts = new List<string> { words.Count > 0 ? words[0] : "" };
        if (words.Count > 1 || marks.Count > 0) parts.Add(string.Join(' ', words.Skip(1)));
        if (marks.Count > 0) parts.Add(string.Join(", ", marks));
        return (parts.ToArray(), key);
    }

    /// The fields an edited text sets on its node, for `update_nodes`; null when the node has no
    /// text to edit, or when nothing changed (unless `same` asks for the fields anyway).
    public static Dictionary<string, object?>? TextFields(CanvasNode node, string text, bool same = false)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (Text(node) is not { } before || (before == text && !same)) return null;
        var fields = new Dictionary<string, object?> { ["id"] = node.Id };
        if (node.Kind is "text" or "shape") fields["text"] = text;
        else if (node.Kind is "group" or "image") fields["label"] = text;
        else
        {
            var lines = text.Split('\n');
            fields["label"] = lines[0].Trim();
            fields["rows"] = lines.Skip(1).Where(line => line.Trim().Length > 0).Select(line =>
            {
                var (cells, key) = Row(line);
                return key ? new Dictionary<string, object?> { ["cells"] = cells, ["key"] = true } : (object)cells;
            }).ToList();
        }
        return fields;
    }

    /// A node as `add_nodes` takes it, to put a removed node back as it was.
    public static Dictionary<string, object?> Fields(CanvasNode node)
    {
        var fields = new Dictionary<string, object?>
        {
            ["id"] = node.Id, ["type"] = node.Kind,
            ["x"] = Whole(node.X), ["y"] = Whole(node.Y), ["width"] = Whole(node.Width), ["height"] = Whole(node.Height),
        };
        void Add(string key, string value) { if (value.Length > 0) fields[key] = value; }
        Add("text", node.Text);
        Add("label", node.Label);
        Add("color", node.Color);
        Add("shape", node.Shape);
        Add("image", node.Image);
        Add("task", node.Task);
        Add("prototype", node.Prototype);
        Add("option", node.Option);
        Add("mermaid", node.Mermaid);
        Add("group", node.Group);
        if (node.Rows is { Count: > 0 } rows) fields["rows"] = rows;
        return fields;
    }

    /// An arrow as `add_edges` takes it.
    public static Dictionary<string, object?> Fields(CanvasEdge edge)
    {
        var fields = new Dictionary<string, object?> { ["id"] = edge.Id, ["fromNode"] = edge.From, ["toNode"] = edge.To };
        void Add(string key, string value) { if (value.Length > 0) fields[key] = value; }
        Add("fromSide", edge.FromSide);
        Add("toSide", edge.ToSide);
        Add("fromEnd", edge.FromEnd);
        Add("toEnd", edge.ToEnd);
        Add("label", edge.Label);
        Add("color", edge.Color);
        Add("line", edge.Line);
        return fields;
    }

    /// The core keeps places and sizes as whole numbers.
    public static long Whole(double value) => (long)Math.Round(value);
}

/// What `update_canvas` answers with, as far as an edit reads it.
public sealed record CanvasWritten
{
    public List<string> AddedNodes { get; set; } = new();
    public List<string> AddedEdges { get; set; } = new();
}

/// What `move_canvas_nodes` answers with: the nodes on their new page, and the call that puts them back.
public sealed record CanvasMoved
{
    /// The page they are on now.
    public string Canvas { get; set; } = "";
    public List<string> Nodes { get; set; } = new();
    public JsonElement Undo { get; set; }
}

/// The open canvas's selection, its edits, and Undo. `model.Canvases.Editor`.
public sealed class CanvasEditor
{
    private readonly AppModel model;
    private readonly List<Step> done = new();
    private readonly List<Step> undone = new();
    private string? canvasId;

    /// One edit: the call that takes it back and the call that makes it again. `Moves` when the calls
    /// are `move_canvas_nodes`, which name both pages themselves; the others are for the open one.
    private sealed record Step(string Name, object Undo, object Redo, bool Moves = false);

    public CanvasEditor(AppModel model) => this.model = model;

    /// The selected nodes' ids.
    public HashSet<string> Selection { get; } = new();
    /// The selected arrow's id: an arrow is selected alone.
    public string? SelectedEdge { get; set; }

    public string? UndoName => Fresh() && done.Count > 0 ? done[^1].Name : null;
    public string? RedoName => Fresh() && undone.Count > 0 ? undone[^1].Name : null;

    private CanvasBoard? Board => model.Canvases.Open;

    /// Undo belongs to one canvas: opening another starts over, with nothing selected.
    private bool Fresh()
    {
        if (canvasId == model.OpenCanvasId) return true;
        canvasId = model.OpenCanvasId;
        done.Clear();
        undone.Clear();
        Selection.Clear();
        SelectedEdge = null;
        return true;
    }

    public void Select(IEnumerable<string> ids)
    {
        Fresh();
        Selection.Clear();
        SelectedEdge = null;
        foreach (var id in ids) Selection.Add(id);
    }

    /// The selected nodes as the canvas has them now: an agent may have removed one since.
    public List<CanvasNode> Selected()
    {
        Fresh();
        return Board?.Nodes.Where(node => Selection.Contains(node.Id)).ToList() ?? new();
    }

    private static Dictionary<string, object?> Call(params (string Key, object? Value)[] parts) =>
        parts.ToDictionary(part => part.Key, part => part.Value);

    // Sends one call for the open canvas. A refusal is shown by the model and nothing changes.
    private CanvasWritten? Send(object call)
    {
        if (model.OpenCanvasId is not { } id) return null;
        var args = new Dictionary<string, object?>((Dictionary<string, object?>)call) { ["canvas"] = id };
        var written = model.Attempt(() => model.Store.Canvas<CanvasWritten>("update_canvas", args));
        if (written is not null) model.ReloadTasks();
        return written;
    }

    private CanvasMoved? Transfer(object args)
    {
        var moved = model.Attempt(() => model.Store.Canvas<CanvasMoved>("move_canvas_nodes", args));
        if (moved is not null) model.ReloadTasks();
        return moved;
    }

    private CanvasWritten? Do(string name, Dictionary<string, object?> redo, Func<CanvasWritten, Dictionary<string, object?>> undo)
    {
        // The first thing drawn in a project without a page makes its first page.
        if (model.OpenCanvasId is null && (model.SelectedProject is not { } project || model.Canvases.Create(project) is null)) return null;
        Fresh();
        if (Send(redo) is not { } written) return null;
        Did(new Step(name, undo(written), redo));
        return written;
    }

    private void Did(Step step)
    {
        done.Add(step);
        if (done.Count > 100) done.RemoveAt(0);
        undone.Clear();
    }

    public bool Undo()
    {
        if (UndoName is null) return false;
        var step = done[^1];
        done.RemoveAt(done.Count - 1);
        // A step that is refused (an agent removed its node since) is dropped, not tried again.
        if (step.Moves)
        {
            if (Transfer(step.Undo) is not { } back) return false;
            // What takes this back is the move again.
            undone.Add(step with { Redo = back.Undo });
        }
        else
        {
            if (Send(step.Undo) is null) return false;
            undone.Add(step);
        }
        Keep();
        return true;
    }

    public bool Redo()
    {
        if (RedoName is null) return false;
        var step = undone[^1];
        undone.RemoveAt(undone.Count - 1);
        if (step.Moves)
        {
            if (Transfer(step.Redo) is not { } again) return false;
            done.Add(step with { Undo = again.Undo });
        }
        else
        {
            if (Send(step.Redo) is null) return false;
            done.Add(step);
        }
        Keep();
        return true;
    }

    // After a change, the selection is what of it is still there.
    private void Keep()
    {
        var there = Board?.Nodes.Select(node => node.Id).ToHashSet() ?? new();
        Selection.IntersectWith(there);
        if (SelectedEdge is { } edge && Board?.Edges.Any(e => e.Id == edge) != true) SelectedEdge = null;
    }

    /// Adds nodes and selects them. They are given as `add_nodes` takes them, without ids.
    public List<string> Add(string name, params Dictionary<string, object?>[] nodes) => Add(name, nodes, null, null);

    // With `grown` and `back`: the frames that grow to hold the new nodes, and how they were.
    private List<string> Add(string name, Dictionary<string, object?>[] nodes, List<Dictionary<string, object?>>? grown, List<Dictionary<string, object?>>? back)
    {
        Dictionary<string, object?> With(Dictionary<string, object?> call, List<Dictionary<string, object?>>? frames)
        {
            if (frames is { Count: > 0 }) call["update_nodes"] = frames;
            return call;
        }
        var written = Do(name, With(Call(("add_nodes", nodes)), grown), made => With(Call(("remove_nodes", made.AddedNodes)), back));
        if (written is null) return new();
        // To make it again, add the nodes as the core saved them: with their ids, sizes, and picture.
        var added = Board?.Nodes.Where(node => written.AddedNodes.Contains(node.Id)).Select(CanvasEdits.Fields).ToList();
        if (added is { Count: > 0 }) done[^1] = done[^1] with { Redo = With(Call(("add_nodes", added)), grown) };
        Select(written.AddedNodes);
        return written.AddedNodes;
    }

    /// The frames that have to grow so that each box is inside its group with room to spare, and how
    /// they are now. A group that moves itself (`held`) stays as it is.
    private (List<Dictionary<string, object?>> To, List<Dictionary<string, object?>> Back) Grow(IEnumerable<(string Group, CanvasBox Box)> inside, ICollection<string> held)
    {
        var byId = CanvasPlan.ById(Board?.Nodes ?? new());
        var frames = new Dictionary<string, CanvasBox>();
        foreach (var (group, box) in inside)
        {
            var (at, inner) = (group, box);
            for (var depth = 0; depth < 64 && at.Length > 0 && !held.Contains(at) && byId.TryGetValue(at, out var frame); depth++)
            {
                var now = frames.TryGetValue(at, out var so) ? so : frame.Box;
                var grown = now.With(inner.Grown(CanvasEdits.Inset));
                if (grown == now) break;
                frames[at] = inner = grown;
                at = frame.Group;
            }
        }
        static Dictionary<string, object?> Placed(string id, CanvasBox box) => new()
        {
            ["id"] = id, ["x"] = CanvasEdits.Whole(box.X), ["y"] = CanvasEdits.Whole(box.Y), ["width"] = CanvasEdits.Whole(box.Width), ["height"] = CanvasEdits.Whole(box.Height),
        };
        return (frames.Select(frame => Placed(frame.Key, frame.Value)).ToList(), frames.Select(frame => Placed(frame.Key, byId[frame.Key].Box)).ToList());
    }

    /// A new node of a kind with its top left at a point, with words to start from; in a diagram
    /// when `group` names one, whose frame grows if it has to.
    public string? AddAt(string kind, double x, double y, string shape = "", string group = "", double? width = null, double? height = null)
    {
        var node = new Dictionary<string, object?> { ["type"] = kind, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) };
        switch (kind)
        {
            case "shape":
                node["text"] = "";
                node["width"] = 164L;
                node["height"] = shape == "diamond" ? 96L : 64L;
                if (shape.Length > 0) node["shape"] = shape;
                break;
            case "text" when shape == "note":
                node["text"] = "";
                node["color"] = "yellow";
                node["width"] = 160L;
                node["height"] = 104L;
                break;
            case "text":
                node["text"] = "Text";
                break;
            case "table":
                node["label"] = "table";
                node["rows"] = new object[] { new Dictionary<string, object?> { ["cells"] = new[] { "id", "uuid" }, ["key"] = true } };
                break;
            case "group":
                // A diagram: `shape` is its name.
                node["label"] = shape.Length > 0 ? shape : "Diagram";
                node["width"] = 480L;
                node["height"] = 250L;
                break;
        }
        if (width is { } wide) node["width"] = Math.Max(CanvasEdits.Whole(wide), (long)CanvasEdits.MinWidth);
        if (height is { } high) node["height"] = Math.Max(CanvasEdits.Whole(high), (long)CanvasEdits.MinHeight);
        if (group.Length > 0) node["group"] = group;
        var box = new CanvasBox(x, y, node.TryGetValue("width", out var w) ? (long)w! : 0, node.TryGetValue("height", out var h) ? (long)h! : 0);
        var (grown, back) = group.Length > 0 ? Grow([(group, box)], []) : ([], []);
        return Add(kind == "group" ? "Add diagram" : shape == "note" ? "Add note" : $"Add {kind}", new[] { node }, grown, back).FirstOrDefault();
    }

    /// A picture from a file, as an image node.
    public string? AddImage(string file, double x, double y, string group = "")
    {
        var node = new Dictionary<string, object?> { ["type"] = "image", ["file"] = file, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) };
        if (group.Length > 0) node["group"] = group;
        return Add("Add image", node).FirstOrDefault();
    }

    /// A prototype (`WEB-P3`) as a frame. The same one may be on several pages.
    public string? AddPrototype(string prototype, double x, double y) => Add("Add prototype", new Dictionary<string, object?>
    {
        ["type"] = "prototype", ["prototype"] = prototype, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y),
    }).FirstOrDefault();

    /// Whether text is Mermaid the core takes in (a flowchart or an erDiagram): the core's answer.
    public bool IsMermaid(string text) => model.Attempt(() => model.Store.Canvas<bool>("is_mermaid", new { text }));

    /// Mermaid text as nodes and arrows, placed by the core inside one group, which is selected. With
    /// `into`, an empty diagram, the drawing takes its place.
    public bool AddMermaid(string text, string? into = null)
    {
        var empty = into is null ? null : Board?.Nodes.FirstOrDefault(node => node.Id == into);
        var call = Call(("mermaid", text));
        if (empty is not null) call["remove_nodes"] = new[] { empty.Id };
        var written = Do("Paste diagram", call, made =>
        {
            var back = Call(("remove_nodes", made.AddedNodes));
            if (empty is not null) back["add_nodes"] = new[] { CanvasEdits.Fields(empty) };
            return back;
        });
        if (written is null) return false;
        Select(written.AddedNodes.Take(1));
        if (empty is null || Selected() is not [{ } drawn]) return true;
        // The core put it where there was room; it goes to where the empty one was, in the same step.
        var step = done[^1];
        if (!Nudge(empty.X - drawn.X, empty.Y - drawn.Y) || Board is not { } board) return true;
        done.RemoveAt(done.Count - 1);
        var made = written.AddedNodes.ToHashSet();
        done[^1] = step with
        {
            Redo = Call(("remove_nodes", new[] { empty.Id }), ("add_nodes", board.Nodes.Where(node => made.Contains(node.Id)).Select(CanvasEdits.Fields).ToList()),
                ("add_edges", board.Edges.Where(edge => made.Contains(edge.From)).Select(CanvasEdits.Fields).ToList())),
        };
        return true;
    }

    /// Moves nodes to new places, and with `join` into another group ("" is out of the one they are in).
    /// A diagram's frame grows when a shape in it goes past its edge. The core folds moves of the
    /// same nodes within a minute into one History entry.
    public bool Move(IReadOnlyDictionary<string, CanvasPoint> to, string name = "Move", IReadOnlyDictionary<string, string>? join = null)
    {
        if (Board is not { } board) return false;
        var byId = CanvasPlan.ById(board.Nodes);
        string Joins(CanvasNode node) => join is not null && join.TryGetValue(node.Id, out var group) ? group : node.Group;
        var moved = to.Where(move => byId.TryGetValue(move.Key, out var node)
            && (CanvasEdits.Whole(move.Value.X) != CanvasEdits.Whole(node.X) || CanvasEdits.Whole(move.Value.Y) != CanvasEdits.Whole(node.Y) || Joins(node) != node.Group)).ToList();
        if (moved.Count == 0) return false;
        Dictionary<string, object?> Place(CanvasNode node, double x, double y, string group)
        {
            var fields = new Dictionary<string, object?> { ["id"] = node.Id, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) };
            if (Joins(node) != node.Group) fields["group"] = group;
            return fields;
        }
        var (grown, small) = Grow(moved.Select(move => (Joins(byId[move.Key]), byId[move.Key].Box with { X = move.Value.X, Y = move.Value.Y })), to.Keys.ToHashSet());
        var there = moved.Select(move => Place(byId[move.Key], move.Value.X, move.Value.Y, Joins(byId[move.Key]))).Concat(grown).ToList();
        var back = moved.Select(move => Place(byId[move.Key], byId[move.Key].X, byId[move.Key].Y, byId[move.Key].Group)).Concat(small).ToList();
        return Do(name, Call(("update_nodes", there)), _ => Call(("update_nodes", back))) is not null;
    }

    /// Moves nodes (the selection, when none are given), what is inside them, their comments, and the
    /// arrows between them to another page, right of what is on it. An arrow to a node that stays goes.
    public CanvasMoved? MoveTo(string page, IReadOnlyCollection<string>? ids = null)
    {
        Fresh();
        if (model.OpenCanvasId is not { } from || from == page) return null;
        var nodes = (ids ?? Selection).ToList();
        if (nodes.Count == 0 || Transfer(new { canvas = from, to = page, nodes }) is not { } moved) return null;
        Did(new Step(nodes.Count == 1 ? "Move to page" : $"Move {nodes.Count} items to page", moved.Undo, moved.Undo, Moves: true));
        Keep();
        return moved;
    }

    /// Takes one move to another page back, whatever page is open now (the Undo of its message).
    public bool TakeBack(CanvasMoved moved)
    {
        // On another page than the move was made on, the steps are that page's and are gone.
        Fresh();
        var own = done.FindIndex(step => step.Moves && step.Undo is JsonElement undo && undo.GetRawText() == moved.Undo.GetRawText());
        if (own >= 0 && own == done.Count - 1) return Undo();
        if (own >= 0) done.RemoveAt(own);
        return Transfer(moved.Undo) is not null;
    }

    /// What Ctrl+X took: it stays where it is until it is pasted on another page.
    private (string Page, List<string> Ids)? cut;

    public bool Cut()
    {
        Fresh();
        if (model.OpenCanvasId is not { } page || Selection.Count == 0) return false;
        cut = (page, Selection.ToList());
        return true;
    }

    /// Moves what was cut to the open page, at a point; false when nothing is, or it is on this page.
    public bool PasteCut(CanvasPoint at)
    {
        Fresh();
        if (cut is not { } held || model.OpenCanvasId is not { } page || held.Page == page) return false;
        cut = null;
        if (Transfer(new { canvas = held.Page, to = page, nodes = held.Ids, x = CanvasEdits.Whole(at.X), y = CanvasEdits.Whole(at.Y) }) is not { } moved) return false;
        Did(new Step("Paste", moved.Undo, moved.Undo, Moves: true));
        Select(moved.Nodes);
        return true;
    }

    public bool HasCut => cut is { } held && held.Page != model.OpenCanvasId;
    public void ForgetCut() => cut = null;

    /// Moves the selection, and what is inside its groups, by a step.
    public bool Nudge(double dx, double dy)
    {
        if (Board is not { } board) return false;
        var ids = CanvasEdits.WithInside(board.Nodes, Selection);
        return Move(board.Nodes.Where(node => ids.Contains(node.Id)).ToDictionary(node => node.Id, node => new CanvasPoint(node.X + dx, node.Y + dy)), "Move");
    }

    public bool Align(string how) => Move(CanvasEdits.Align(Selected(), how), "Align");

    public bool Resize(string id, CanvasBox box)
    {
        if (Board?.Nodes.FirstOrDefault(node => node.Id == id) is not { } node) return false;
        Dictionary<string, object?> Size(CanvasBox to) => new() { ["id"] = id, ["width"] = CanvasEdits.Whole(to.Width), ["height"] = CanvasEdits.Whole(to.Height) };
        if (CanvasEdits.Whole(box.Width) == CanvasEdits.Whole(node.Width) && CanvasEdits.Whole(box.Height) == CanvasEdits.Whole(node.Height)) return false;
        return Do("Resize", Call(("update_nodes", new[] { Size(box) })), _ => Call(("update_nodes", new[] { Size(node.Box) }))) is not null;
    }

    /// Sets a node's words from its edited text (see `CanvasEdits.Text`).
    public bool SetText(string id, string text)
    {
        if (Board?.Nodes.FirstOrDefault(node => node.Id == id) is not { } node) return false;
        if (CanvasEdits.TextFields(node, text) is not { } fields) return false;
        var back = CanvasEdits.TextFields(node, CanvasEdits.Text(node)!, same: true)!;
        List<Dictionary<string, object?>> to = new() { fields }, was = new() { back };
        if (node.Kind == "table")
        {
            // A table is as tall as its rows, and never narrower than they need: 8 px a character, as the core counts.
            var lines = text.Split('\n', '\r').Where(line => line.Trim().Length > 0).ToList();
            var box = node.Box with
            {
                Width = Math.Max(node.Width, Math.Min(lines.Select(line => line.Trim().Length).DefaultIfEmpty(0).Max() * 8 + 56, 480)),
                Height = CanvasPlan.TableHead + Math.Max(1, ((System.Collections.ICollection)fields["rows"]!).Count) * CanvasPlan.TableRow,
            };
            (fields["width"], fields["height"]) = (CanvasEdits.Whole(box.Width), CanvasEdits.Whole(box.Height));
            (back["width"], back["height"]) = (CanvasEdits.Whole(node.Width), CanvasEdits.Whole(node.Height));
            var (grown, small) = Grow([(node.Group, box)], []);
            to.AddRange(grown);
            was.AddRange(small);
        }
        return Do("Edit text", Call(("update_nodes", to)), _ => Call(("update_nodes", was))) is not null;
    }

    /// Sets the color of the selected nodes, or of the selected arrow; "" is none.
    public bool SetColor(string color)
    {
        if (SelectedEdge is { } edgeId && Board?.Edges.FirstOrDefault(edge => edge.Id == edgeId) is { } arrow)
        {
            if (arrow.Color == color) return false;
            Dictionary<string, object?> Of(string value) => new() { ["id"] = edgeId, ["color"] = value };
            return Do("Color", Call(("update_edges", new[] { Of(color) })), _ => Call(("update_edges", new[] { Of(arrow.Color) }))) is not null;
        }
        return Set("color", color, node => node.Color, _ => true);
    }

    /// Makes a shape or a text the task it stands for: the node then shows the task as it is now. Its
    /// place, size, color, and arrows stay; Undo brings the words back.
    public bool LinkTask(string id, string task)
    {
        if (Board?.Nodes.FirstOrDefault(node => node.Id == id) is not { } node || node.Task == task || node.Kind is not ("shape" or "text" or "task")) return false;
        Dictionary<string, object?> As(string kind, string? text, string? shape, string? key) => new() { ["id"] = id, ["type"] = kind, ["text"] = text, ["shape"] = shape, ["task"] = key };
        var back = node.Kind == "task" ? As("task", null, null, node.Task) : As(node.Kind, node.Text, node.Shape.Length > 0 ? node.Shape : null, null);
        return Do("Link task", Call(("update_nodes", new[] { As("task", null, null, task) })), _ => Call(("update_nodes", new[] { back }))) is not null;
    }

    /// Sets both ends of the selected arrow: "none", "arrow", "one", or "many".
    public bool SetEnds(string fromEnd, string toEnd)
    {
        if (SelectedEdge is not { } id || Board?.Edges.FirstOrDefault(edge => edge.Id == id) is not { } arrow || (arrow.FromEnd == fromEnd && arrow.ToEnd == toEnd)) return false;
        Dictionary<string, object?> Of(string from, string to) => new() { ["id"] = id, ["fromEnd"] = from, ["toEnd"] = to };
        return Do("Arrow ends", Call(("update_edges", new[] { Of(fromEnd, toEnd) })), _ => Call(("update_edges", new[] { Of(arrow.FromEnd, arrow.ToEnd) }))) is not null;
    }

    /// What a shape or a text is: a shape's name, or "text".
    public static string ShapeOf(CanvasNode node) => node.Kind == "text" ? "text" : node.Shape.Length > 0 ? node.Shape : "rectangle";

    /// Makes the selected shapes and texts another shape, or plain text. Words, place, and arrows stay.
    public bool SetShape(string shape)
    {
        var nodes = Selected().Where(node => node.Kind is "shape" or "text" && ShapeOf(node) != shape).ToList();
        if (nodes.Count == 0) return false;
        static Dictionary<string, object?> Of(CanvasNode node, string to, CanvasBox box) => new()
        {
            ["id"] = node.Id, ["type"] = to == "text" ? "text" : "shape", ["shape"] = to == "text" ? null : to,
            ["x"] = CanvasEdits.Whole(box.X), ["y"] = CanvasEdits.Whole(box.Y), ["width"] = CanvasEdits.Whole(box.Width), ["height"] = CanvasEdits.Whole(box.Height),
        };
        var boxes = nodes.Select(node => CanvasEdits.RoomFor(node, shape)).ToList();
        // A diagram grows with a shape that no longer fits in it.
        var (grown, shrunk) = Grow(nodes.Zip(boxes, (node, box) => (node.Group, box)).Where(one => one.Group.Length > 0), []);
        var back = nodes.Select(node => Of(node, ShapeOf(node), node.Box)).Concat(shrunk).ToList();
        return Do("Shape", Call(("update_nodes", nodes.Zip(boxes, (node, box) => Of(node, shape, box)).Concat(grown).ToList())), _ => Call(("update_nodes", back))) is not null;
    }

    private bool Set(string field, string value, Func<CanvasNode, string> now, Func<CanvasNode, bool> takes)
    {
        var nodes = Selected().Where(node => takes(node) && now(node) != value).ToList();
        if (nodes.Count == 0) return false;
        Dictionary<string, object?> Of(CanvasNode node, string to) => new() { ["id"] = node.Id, [field] = to };
        var back = nodes.Select(node => Of(node, now(node))).ToList();
        return Do("Color", Call(("update_nodes", nodes.Select(node => Of(node, value)).ToList())), _ => Call(("update_nodes", back))) is not null;
    }

    /// A new node at a point, already joined by an arrow from another: a note beside frames, a box in
    /// a diagram. One step to take back. It is selected, and answers with its id.
    public string? ConnectNew(string from, string side, CanvasPoint at, string group = "")
    {
        // Beside a frame it is a note about it; from a step it is the next step, in a diagram or not.
        var note = group.Length == 0 && Board?.Nodes.FirstOrDefault(node => node.Id == from) is not { Kind: "shape" or "task" };
        var (width, height) = !note ? (164.0, 64.0) : (160.0, 104.0);
        // The arrow arrives at the side it was drawn to: the point is the middle of that side.
        var (x, y) = side switch
        {
            "left" => (at.X - width, at.Y - height / 2),
            "top" => (at.X - width / 2, at.Y - height),
            "bottom" => (at.X - width / 2, at.Y),
            _ => (at.X, at.Y - height / 2),
        };
        return AddJoined(from, side, new CanvasBox(x, y, width, height), group, note);
    }

    /// Where the next step of a flow goes: at a side of a shape, as large as the step before, past what is there already.
    public CanvasBox? NextBox(string from, string side)
    {
        if (Board?.Nodes.FirstOrDefault(node => node.Id == from) is not { } node) return null;
        const double gap = 24;
        var (wide, high) = CanvasEditor.ShapeOf(node) is "rectangle" or "rounded" && node.Kind == "shape" ? (node.Width, node.Height) : (164.0, 64.0);
        var box = side switch
        {
            "left" => new CanvasBox(node.X - 80 - wide, Math.Round(node.Box.MidY - high / 2), wide, high),
            "top" => new CanvasBox(Math.Round(node.Box.MidX - wide / 2), node.Y - 56 - high, wide, high),
            "bottom" => new CanvasBox(Math.Round(node.Box.MidX - wide / 2), node.Box.Bottom + 56, wide, high),
            _ => new CanvasBox(node.Box.Right + 80, Math.Round(node.Box.MidY - high / 2), wide, high),
        };
        var there = Board.Nodes.Where(other => other.Group == node.Group && other.Kind != "group").ToList();
        while (there.FirstOrDefault(other => other.Box.Grown(gap / 2).Touches(box)) is { } taken)
            box = side is "top" or "bottom" ? box with { X = taken.Box.Right + gap } : box with { Y = taken.Box.Bottom + gap };
        return box;
    }

    /// The next step of a flow, joined by an arrow from a side.
    public string? AddNext(string from, string side) =>
        NextBox(from, side) is { } box && Board?.Nodes.FirstOrDefault(node => node.Id == from) is { } node ? AddJoined(from, side, box, node.Group, note: false) : null;

    /// <summary>
    /// Puts a step into an arrow: the arrow ends at it, and a new one goes on to where it went. `node` is a
    /// shape let go on the arrow, at `at`; without one a new step is made. What follows moves on when there
    /// is no room between. One step to take back; answers with the step's id.
    /// </summary>
    public string? Insert(string edgeId, string? node = null, CanvasPoint? at = null)
    {
        if (Board is not { } board || board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is not { } arrow) return null;
        var byId = CanvasPlan.ById(board.Nodes);
        if (!byId.TryGetValue(arrow.From, out var from) || !byId.TryGetValue(arrow.To, out var to)) return null;
        var given = node is not null ? byId.GetValueOrDefault(node) : null;
        if (node is not null && (given is null || node == arrow.From || node == arrow.To)) return null;
        var (leave, _) = CanvasPlan.Sides(arrow, from.Box, to.Box);
        var middle = CanvasPlan.Middle(CanvasPlan.Route(arrow, from.Box, to.Box));
        var (wide, high) = given is not null ? (given.Width, given.Height) : (164.0, 64.0);
        var box = at is { } let ? new CanvasBox(let.X, let.Y, wide, high) : new CanvasBox(Math.Round(middle.X - wide / 2), Math.Round(middle.Y - high / 2), wide, high);
        var id = node ?? CanvasEdits.FreshId(board, "n");
        // Room for the step with an arrow at each side of it: else what comes after it moves on.
        const double room = 40;
        var (byX, byY) = (0.0, 0.0);
        if (leave == "right" && to.X >= from.Box.Right && to.X - from.Box.Right < wide + 2 * room)
        {
            box = box with { X = from.Box.Right + room };
            byX = Math.Round(box.Right + room - to.X);
        }
        else if (leave == "bottom" && to.Y >= from.Box.Bottom && to.Y - from.Box.Bottom < high + 2 * room)
        {
            box = box with { Y = from.Box.Bottom + room };
            byY = Math.Round(box.Bottom + room - to.Y);
        }
        var after = new HashSet<string>();
        if (byX != 0 || byY != 0)
        {
            var waiting = new Stack<string>([to.Id]);
            while (waiting.TryPop(out var next))
            {
                if (next == from.Id || next == id || !after.Add(next)) continue;
                // Only what lies further on: an arrow back to an earlier step doesn't take that along.
                foreach (var edge in board.Edges.Where(edge => edge.From == next))
                    if (byId.TryGetValue(edge.To, out var there) && (byX != 0 ? there.X >= to.X : there.Y >= to.Y)) waiting.Push(edge.To);
            }
        }
        Dictionary<string, object?> Placed(CanvasNode one, double x, double y) => new() { ["id"] = one.Id, ["x"] = CanvasEdits.Whole(x), ["y"] = CanvasEdits.Whole(y) };
        var moving = after.Select(one => byId[one]).ToList();
        var places = moving.Select(one => Placed(one, one.X + byX, one.Y + byY)).ToList();
        var were = moving.Select(one => Placed(one, one.X, one.Y)).ToList();
        if (given is not null)
        {
            places.Add(Placed(given, box.X, box.Y));
            were.Add(Placed(given, given.X, given.Y));
        }
        var inside = moving.Where(one => one.Group.Length > 0).Select(one => (one.Group, one.Box with { X = one.X + byX, Y = one.Y + byY }));
        if (from.Group.Length > 0) inside = inside.Append((from.Group, box));
        var (grown, back) = Grow(inside, after);
        var onward = new Dictionary<string, object?>
        {
            ["id"] = CanvasEdits.FreshId(board, "e"), ["fromNode"] = id, ["toNode"] = arrow.To, ["line"] = arrow.Line, ["color"] = arrow.Color, ["toSide"] = arrow.ToSide, ["toEnd"] = arrow.ToEnd,
        };
        var call = Call(("add_edges", new[] { onward }), ("update_edges", new[] { new Dictionary<string, object?> { ["id"] = arrow.Id, ["toNode"] = id, ["toSide"] = null, ["toEnd"] = null } }));
        var undo = Call(("update_edges", new[] { new Dictionary<string, object?> { ["id"] = arrow.Id, ["toNode"] = arrow.To, ["toSide"] = arrow.ToSide, ["toEnd"] = arrow.ToEnd } }));
        if (given is null)
        {
            var made = new Dictionary<string, object?>
            {
                ["id"] = id, ["type"] = "shape", ["text"] = "", ["x"] = CanvasEdits.Whole(box.X), ["y"] = CanvasEdits.Whole(box.Y), ["width"] = CanvasEdits.Whole(wide), ["height"] = CanvasEdits.Whole(high),
            };
            if (from.Group.Length > 0) made["group"] = from.Group;
            call["add_nodes"] = new[] { made };
            undo["remove_nodes"] = new[] { id };
        }
        else
        {
            undo["remove_edges"] = new[] { onward["id"] };
            if (given.Group != from.Group)
            {
                places[^1]["group"] = from.Group;
                were[^1]["group"] = given.Group;
            }
        }
        if (places.Count + grown.Count > 0) (call["update_nodes"], undo["update_nodes"]) = (places.Concat(grown).ToList(), were.Concat(back).ToList());
        if (Do("Add a step", call, _ => undo) is null) return null;
        Select(new[] { id });
        return id;
    }

    /// Joins an end of an arrow to another node, or to another side of the same one.
    public bool Reconnect(string edgeId, bool start, string node, string side = "")
    {
        if (Board?.Edges.FirstOrDefault(edge => edge.Id == edgeId) is not { } arrow) return false;
        if (node == (start ? arrow.To : arrow.From)) return false;
        var (end, at) = start ? ("fromNode", "fromSide") : ("toNode", "toSide");
        var (wasNode, wasSide) = start ? (arrow.From, arrow.FromSide) : (arrow.To, arrow.ToSide);
        if (wasNode == node && wasSide == side) return false;
        Dictionary<string, object?> Of(string to, string by) => new() { ["id"] = arrow.Id, [end] = to, [at] = by };
        return Do("Move arrow", Call(("update_edges", new[] { Of(node, side) })), _ => Call(("update_edges", new[] { Of(wasNode, wasSide) }))) is not null;
    }

    /// The selected arrow with corners ("elbow") or as a curve ("").
    public bool SetLine(string line)
    {
        if (SelectedEdge is not { } id || Board?.Edges.FirstOrDefault(edge => edge.Id == id) is not { } arrow || arrow.Line == line) return false;
        Dictionary<string, object?> Of(string value) => new() { ["id"] = id, ["line"] = value };
        return Do("Change line", Call(("update_edges", new[] { Of(line) })), _ => Call(("update_edges", new[] { Of(arrow.Line) }))) is not null;
    }

    private string? AddJoined(string from, string side, CanvasBox box, string group, bool note)
    {
        if (Board is not { } board) return null;
        var id = CanvasEdits.FreshId(board, "n");
        var node = new Dictionary<string, object?>
        {
            ["id"] = id, ["type"] = note ? "text" : "shape", ["text"] = "", ["x"] = CanvasEdits.Whole(box.X), ["y"] = CanvasEdits.Whole(box.Y),
            ["width"] = CanvasEdits.Whole(box.Width), ["height"] = CanvasEdits.Whole(box.Height),
        };
        if (group.Length > 0) node["group"] = group;
        if (note) node["color"] = "yellow";
        var arrow = new Dictionary<string, object?> { ["id"] = CanvasEdits.FreshId(board, "e"), ["fromNode"] = from, ["toNode"] = id, ["fromSide"] = side };
        // A flow's arrows have corners.
        if (!note && board.Nodes.FirstOrDefault(one => one.Id == from)?.Kind is "shape" or "task") arrow["line"] = "elbow";
        var (grown, back) = Grow([(group, box)], []);
        var call = Call(("add_nodes", new[] { node }), ("add_edges", new[] { arrow }));
        var undo = Call(("remove_nodes", new[] { id }));
        if (grown.Count > 0) (call["update_nodes"], undo["update_nodes"]) = (grown, back);
        if (Do("Connect", call, _ => undo) is null) return null;
        Select(new[] { id });
        return id;
    }

    /// Draws an arrow between two nodes and selects it; between tables a relation, whose ends the rows it
    /// was drawn between tell (see `CanvasEdits.Ends`).
    public string? Connect(string from, string to, string fromSide = "", int fromRow = -1, int toRow = -1, string toSide = "")
    {
        if (from == to) return null;
        var arrow = new Dictionary<string, object?> { ["fromNode"] = from, ["toNode"] = to };
        if (Board?.Nodes.FirstOrDefault(node => node.Id == from) is { } start && Board.Nodes.FirstOrDefault(node => node.Id == to) is { } end
            && CanvasEdits.Ends(start, fromRow, end, toRow) is { From.Length: > 0 } ends) (arrow["fromEnd"], arrow["toEnd"]) = (ends.From, ends.To);
        if (Board?.Nodes.FirstOrDefault(node => node.Id == from) is { } one && Board.Nodes.FirstOrDefault(node => node.Id == to) is { } other
            && CanvasEdits.Line(one, other) is { Length: > 0 } line) arrow["line"] = line;
        if (fromSide.Length > 0) arrow["fromSide"] = fromSide;
        if (toSide.Length > 0) arrow["toSide"] = toSide;
        var written = Do("Add arrow", Call(("add_edges", new[] { arrow })), made => Call(("remove_edges", made.AddedEdges)));
        if (written?.AddedEdges.FirstOrDefault() is not { } id) return null;
        // Made again after an Undo, it keeps its id.
        arrow["id"] = id;
        Selection.Clear();
        SelectedEdge = id;
        return id;
    }

    /// Sets the selected arrow's label.
    public bool SetEdgeLabel(string label)
    {
        if (SelectedEdge is not { } id || Board?.Edges.FirstOrDefault(edge => edge.Id == id) is not { } arrow || arrow.Label == label.Trim()) return false;
        Dictionary<string, object?> Of(string value) => new() { ["id"] = id, ["label"] = value };
        return Do("Edit label", Call(("update_edges", new[] { Of(label.Trim()) })), _ => Call(("update_edges", new[] { Of(arrow.Label) }))) is not null;
    }

    /// Removes the selected nodes, what is inside them, and their arrows, or the selected arrow. Undo
    /// puts all of it back. A prototype only leaves the page.
    public bool Delete()
    {
        if (Board is not { } board) return false;
        Fresh();
        if (SelectedEdge is { } edgeId)
        {
            if (board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is not { } arrow) return false;
            SelectedEdge = null;
            return Do("Delete arrow", Call(("remove_edges", new[] { edgeId })), _ => Call(("add_edges", new[] { CanvasEdits.Fields(arrow) }))) is not null;
        }
        var chosen = Selected().Count;
        if (chosen == 0) return false;
        var ids = CanvasEdits.WithInside(board.Nodes, Selection);
        var nodes = board.Nodes.Where(node => ids.Contains(node.Id)).ToList();
        var arrows = board.Edges.Where(edge => ids.Contains(edge.From) || ids.Contains(edge.To)).Select(CanvasEdits.Fields).ToList();
        var back = Call(("add_nodes", nodes.Select(CanvasEdits.Fields).ToList()), ("add_edges", arrows));
        var removed = Do(chosen == 1 ? "Delete" : $"Delete {chosen} items", Call(("remove_nodes", nodes.Select(node => node.Id).ToList())), _ => back) is not null;
        if (removed) Selection.Clear();
        return removed;
    }

    /// Takes the selected groups away and leaves what was in them where it is, selected.
    public bool Ungroup()
    {
        if (Board is not { } board) return false;
        var groups = Selected().Where(node => node.Kind == "group").ToList();
        if (groups.Count == 0) return false;
        var outer = groups.ToDictionary(group => group.Id, group => group.Group);
        string Out(string group)
        {
            while (outer.TryGetValue(group, out var next)) group = next;
            return group;
        }
        var inside = board.Nodes.Where(node => outer.ContainsKey(node.Group) && !outer.ContainsKey(node.Id)).ToList();
        var arrows = board.Edges.Where(edge => outer.ContainsKey(edge.From) || outer.ContainsKey(edge.To)).Select(CanvasEdits.Fields).ToList();
        static Dictionary<string, object?> In(string id, string group) => new() { ["id"] = id, ["group"] = group };
        var back = Call(("add_nodes", groups.Select(CanvasEdits.Fields).ToList()), ("add_edges", arrows), ("update_nodes", inside.Select(node => In(node.Id, node.Group)).ToList()));
        if (Do("Ungroup", Call(("update_nodes", inside.Select(node => In(node.Id, Out(node.Group))).ToList()), ("remove_nodes", outer.Keys.ToList())), _ => back) is null) return false;
        Select(inside.Select(node => node.Id));
        return true;
    }

    /// Copies the selected nodes with what is inside them and the arrows between them, a step down
    /// and right, and selects the copies.
    public bool Duplicate()
    {
        if (Board is not { } board || Selected().Count == 0) return false;
        const double step = 32;
        var ids = CanvasEdits.WithInside(board.Nodes, Selection);
        var copies = new Dictionary<string, string>();
        foreach (var node in board.Nodes.Where(node => ids.Contains(node.Id)))
            copies[node.Id] = CanvasEdits.FreshId(board, node.Kind == "group" ? "g" : "n", copies.Values);
        var nodes = board.Nodes.Where(node => copies.ContainsKey(node.Id)).Select(node => CanvasEdits.Fields(node with
        {
            Id = copies[node.Id], X = node.X + step, Y = node.Y + step, Group = copies.GetValueOrDefault(node.Group, node.Group),
        })).ToList();
        var arrows = new List<Dictionary<string, object?>>();
        foreach (var edge in board.Edges.Where(edge => copies.ContainsKey(edge.From) && copies.ContainsKey(edge.To)))
            arrows.Add(CanvasEdits.Fields(edge with { Id = CanvasEdits.FreshId(board, "e", arrows.Select(arrow => (string)arrow["id"]!)), From = copies[edge.From], To = copies[edge.To] }));
        var chosen = Selection.Select(id => copies[id]).ToList();
        if (Do("Duplicate", Call(("add_nodes", nodes), ("add_edges", arrows)), _ => Call(("remove_nodes", copies.Values.ToList()))) is null) return false;
        Select(chosen);
        return true;
    }

    /// Puts a new group around the selected nodes.
    public bool Group()
    {
        if (Board is not { } board) return false;
        var nodes = Selected();
        if (nodes.Count == 0 || CanvasPlan.Bounds(nodes) is not { } around) return false;
        // A prototype and a diagram are frames of their own; only shapes go into one.
        if (nodes.Any(node => node.IsFrame)) return false;
        var id = CanvasEdits.FreshId(board, "g");
        var group = new Dictionary<string, object?>
        {
            ["id"] = id, ["type"] = "group", ["label"] = "Diagram",
            ["x"] = CanvasEdits.Whole(around.X - 24), ["y"] = CanvasEdits.Whole(around.Y - 48),
            ["width"] = CanvasEdits.Whole(around.Width + 48), ["height"] = CanvasEdits.Whole(around.Height + 72),
        };
        // The new group takes the place of the nodes in the group they shared, if they did.
        if (nodes.Select(node => node.Group).Distinct().ToList() is [{ Length: > 0 } shared]) group["group"] = shared;
        // Only the outermost of the selection join it: what is inside a selected group stays there.
        var ids = nodes.Select(node => node.Id).ToHashSet();
        var outer = nodes.Where(node => !ids.Contains(node.Group)).ToList();
        Dictionary<string, object?> In(CanvasNode node, string to) => new() { ["id"] = node.Id, ["group"] = to };
        var back = Call(("update_nodes", outer.Select(node => In(node, node.Group)).ToList()), ("remove_nodes", new[] { id }));
        if (Do("Group", Call(("add_nodes", new[] { group }), ("update_nodes", outer.Select(node => In(node, id)).ToList())), _ => back) is null) return false;
        Select(new[] { id });
        return true;
    }
}
