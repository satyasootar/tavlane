using System.Text.Json;
using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public sealed class CanvasTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static CanvasNode Node(string id, double x, double y, double width = 100, double height = 50, string kind = "shape", string shape = "", string group = "") =>
        new() { Id = id, Kind = kind, X = x, Y = y, Width = width, Height = height, Shape = shape, Group = group, Text = id };

    [Fact]
    public void ADiagramSaysWhatItIsAndACommentWhatItIsOn()
    {
        CanvasNode Named(string id, string kind, string group = "", string label = "") => new() { Id = id, Kind = kind, Group = group, Label = label };
        var (flow, er, blank) = (Named("f", "group"), Named("e", "group", label: "Content model"), Named("b", "group"));
        var drawn = new[] { flow, er, blank, Named("s", "shape", "f"), Named("t", "table", "e") };
        Assert.Equal(new[] { "Flow", "ER, 1 table", "New" }, new[] { flow, er, blank }.Select(one => CanvasPlan.DiagramFacts(one, drawn)));
        var noted = new CanvasBoard { Nodes = [.. drawn], Edges = [new CanvasEdge { Id = "a" }] };
        Assert.Equal(new[] { "Content model", "Diagram", "Arrow", "Removed", "Page", "Spot" }, new[]
        {
            new CanvasComment { On = "e" }, new CanvasComment { On = "f" }, new CanvasComment { On = "a" }, new CanvasComment { On = "gone" }, new CanvasComment(), new CanvasComment { X = 1, Y = 2 },
        }.Select(comment => CanvasPlan.Place(comment, noted, CanvasPlan.ById(noted.Nodes))));
    }

    [Fact]
    public void FitShowsEverythingCenteredAndNeverLargerThanLife()
    {
        var content = new CanvasBox(100, 200, 2000, 1000);
        var view = CanvasView.Fit(content, 1000, 800);
        // 904 px of room for 2000 units.
        Assert.Equal(0.452, view.Scale, 3);
        var shown = view.Shown(1000, 800);
        Assert.True(shown.X <= content.X && shown.Right >= content.Right && shown.Y <= content.Y && shown.Bottom >= content.Bottom);
        Assert.Equal(content.MidX, shown.MidX, 6);
        Assert.Equal(content.MidY, shown.MidY, 6);

        // A small canvas is shown at 100 %, in the middle.
        var small = CanvasView.Fit(new CanvasBox(0, 0, 200, 100), 1000, 800);
        Assert.Equal(1, small.Scale);
        Assert.Equal(new CanvasPoint(500, 400), small.ToScreen(100, 50));

        // An empty canvas, and a page without a size yet.
        Assert.Equal(new CanvasView(1, 0, 0), CanvasView.Fit(null, 1000, 800));
        Assert.Equal(new CanvasView(1, 0, 0), CanvasView.Fit(content, 0, 0));
    }

    [Fact]
    public void ZoomKeepsThePointUnderThePointerAndStopsAtItsLimits()
    {
        var view = new CanvasView(1, 50, 80);
        var held = view.ToCanvas(300, 200);
        var closer = view.ZoomedAt(300, 200, CanvasView.Step);
        Assert.Equal(1.2, closer.Scale, 6);
        var still = closer.ToScreen(held.X, held.Y);
        Assert.Equal(300, still.X, 6);
        Assert.Equal(200, still.Y, 6);

        Assert.Equal(CanvasView.Largest, view.ZoomedAt(0, 0, 100).Scale);
        Assert.Equal(CanvasView.Smallest, view.ZoomedAt(0, 0, 0.0001).Scale);

        // A drag of 30 px at 200 % moves the view 15 units: the content follows the pointer.
        var dragged = new CanvasView(2, 0, 0).Moved(30, -10);
        Assert.Equal(new CanvasView(2, -15, 5), dragged);
        Assert.Equal(new CanvasPoint(30, -10), dragged.ToScreen(0, 0));
    }

    [Fact]
    public void OnlyTheNodesThatTouchTheViewAreDrawn()
    {
        var nodes = new List<CanvasNode>();
        for (var index = 0; index < 2000; index++) nodes.Add(Node($"n{index}", index % 50 * 200, index / 50 * 120));
        var view = new CanvasView(1, 0, 0);
        var seen = CanvasPlan.InView(nodes, view.Shown(1000, 600));
        // Five columns and five rows of the grid, and the sixth row's top edge is not in.
        Assert.Equal(25, seen.Count);
        Assert.Contains(seen, node => node.Id == "n0");
        Assert.DoesNotContain(seen, node => node.Id == "n5");
        Assert.Empty(CanvasPlan.InView(nodes, new CanvasBox(-500, -500, 400, 400)));
        Assert.Equal(new CanvasBox(0, 0, 9900, 4730), CanvasPlan.Bounds(nodes));
        Assert.Null(CanvasPlan.Bounds(new List<CanvasNode>()));

        Assert.Equal(CanvasDetail.Full, CanvasPlan.Detail(1));
        Assert.Equal(CanvasDetail.Full, CanvasPlan.Detail(0.4));
        Assert.Equal(CanvasDetail.Boxes, CanvasPlan.Detail(0.39));
    }

    [Fact]
    public void TheNodeUnderThePointerIsTheOneDrawnLast()
    {
        var nodes = new List<CanvasNode>
        {
            Node("inner", 60, 60, 300, 200, kind: "group", group: "outer"),
            Node("outer", 0, 0, 600, 400, kind: "group"),
            Node("a", 100, 100, group: "inner"),
            Node("b", 150, 120),
            Node("round", 400, 100, 100, 100, shape: "ellipse"),
            Node("turn", 400, 250, 100, 100, shape: "diamond"),
        };
        // Groups are drawn first, the outer under the inner, whatever the document's order.
        Assert.Equal(new[] { "outer", "inner", "a", "b", "round", "turn" }, CanvasPlan.DrawOrder(nodes).Select(node => node.Id));
        Assert.Equal(1, CanvasPlan.Depth(nodes[0], CanvasPlan.ById(nodes)));

        Assert.Equal("a", CanvasPlan.Hit(nodes, 110, 110)?.Id);
        Assert.Equal("b", CanvasPlan.Hit(nodes, 160, 130)?.Id);
        Assert.Equal("inner", CanvasPlan.Hit(nodes, 70, 70)?.Id);
        Assert.Equal("outer", CanvasPlan.Hit(nodes, 10, 10)?.Id);
        Assert.Null(CanvasPlan.Hit(nodes, 700, 700));

        // Tab walks what is on the page in reading order (rows from the top, each from the left) and
        // leaves past either end; in an open diagram it walks what is in that one.
        Assert.Equal(new[] { "outer", "b", "round", "turn" }, CanvasPlan.ReadingOrder(nodes.Where(node => node.Group == "")).Select(node => node.Id));
        Assert.Equal("outer", CanvasPlan.Next(nodes, null, 1)?.Id);
        Assert.Equal("b", CanvasPlan.Next(nodes, "outer", 1)?.Id);
        Assert.Equal("turn", CanvasPlan.Next(nodes, null, -1)?.Id);
        Assert.Null(CanvasPlan.Next(nodes, "turn", 1));
        Assert.Null(CanvasPlan.Next(nodes, "outer", -1));
        Assert.Equal("inner", CanvasPlan.Next(nodes, null, 1, "outer")?.Id);

        // A press means the frame while no diagram is open, and the node, or the group in it, inside one.
        var known = CanvasPlan.ById(nodes);
        Assert.Equal("outer", CanvasPlan.At(nodes[2], "", known).Id);
        Assert.Equal("inner", CanvasPlan.At(nodes[2], "outer", known).Id);
        Assert.Equal("a", CanvasPlan.At(nodes[2], "inner", known).Id);
        Assert.Equal("b", CanvasPlan.At(nodes[3], "outer", known).Id);
        // A node out of view is brought to the middle at the same scale.
        var centered = new CanvasView(2, 0, 0).CenteredOn(nodes[5].Box, 800, 600);
        Assert.Equal(new CanvasPoint(400, 300), centered.ToScreen(450, 300));
        Assert.Equal(2, centered.Scale);
        // An ellipse and a diamond leave the corners of their box to what is under them.
        Assert.Equal("round", CanvasPlan.Hit(nodes, 450, 150)?.Id);
        Assert.Equal("outer", CanvasPlan.Hit(nodes, 403, 103)?.Id);
        Assert.Equal("turn", CanvasPlan.Hit(nodes, 450, 300)?.Id);
        Assert.Equal("outer", CanvasPlan.Hit(nodes, 405, 255)?.Id);
    }

    [Fact]
    public void ArrowsLeaveAndArriveAtTheSidesThatFaceEachOther()
    {
        var left = new CanvasBox(0, 0, 100, 50);
        var right = new CanvasBox(300, 10, 100, 50);
        var below = new CanvasBox(20, 300, 100, 50);
        var straight = new CanvasEdge { From = "a", To = "b" };
        static (CanvasPoint, CanvasPoint) Ends(List<CanvasPoint> route) => (route[0], route[^1]);
        Assert.Equal((new CanvasPoint(100, 25), new CanvasPoint(300, 35)), Ends(CanvasPlan.Route(straight, left, right)));
        Assert.Equal((new CanvasPoint(300, 35), new CanvasPoint(100, 25)), Ends(CanvasPlan.Route(straight, right, left)));
        Assert.Equal((new CanvasPoint(50, 50), new CanvasPoint(70, 300)), Ends(CanvasPlan.Route(straight, left, below)));
        // A curve leaves and arrives square to its sides, its control points half the way out.
        Assert.Equal((new CanvasPoint(100, 25), new CanvasPoint(200, 25), new CanvasPoint(200, 35), new CanvasPoint(300, 35)), CanvasPlan.Curve(straight, left, right));
        var half = CanvasPlan.Middle(CanvasPlan.Route(straight, left, right));
        Assert.Equal(200, half.X, 6);
        Assert.Equal(30, half.Y, 6);
        // Sides the arrow names win.
        Assert.Equal(("top", "left"), CanvasPlan.Sides(new CanvasEdge { FromSide = "top", ToSide = "left" }, left, right));
        // Beside each other with their centers far apart up and down: still joined across.
        Assert.Equal(("right", "left"), CanvasPlan.Sides(straight, new CanvasBox(0, 0, 100, 600), new CanvasBox(150, 500, 100, 50)));

        var elbow = new CanvasEdge { Line = "elbow" };
        Assert.Equal(new List<CanvasPoint> { new(100, 25), new(200, 25), new(200, 35), new(300, 35) }, CanvasPlan.Route(elbow, left, right));
        Assert.Equal(new List<CanvasPoint> { new(50, 50), new(50, 175), new(70, 175), new(70, 300) }, CanvasPlan.Route(elbow, left, below));
        // One turn when it leaves sideways and arrives from above.
        var turn = new CanvasEdge { Line = "elbow", FromSide = "right", ToSide = "top" };
        Assert.Equal(new List<CanvasPoint> { new(50, 50), new(50, 175), new(70, 175), new(70, 300) }, CanvasPlan.Route(new CanvasEdge { Line = "elbow", FromSide = "bottom" }, left, below));
        var one = new CanvasEdge { Line = "elbow", FromSide = "right", ToSide = "top" };
        Assert.Equal(new List<CanvasPoint> { new(100, 25), new(400, 25), new(400, 300) }, CanvasPlan.Route(one, left, new CanvasBox(350, 300, 100, 50)));
        // Back to an earlier step, whichever sides it has: round the boxes, never through them.
        foreach (var leave in CanvasEdits.Handles)
        foreach (var arrive in CanvasEdits.Handles)
        foreach (var (start, end) in new[] { (right, left), (left, right), (below, left), (left, below), (right, below) })
        {
            var round = CanvasPlan.Route(new CanvasEdge { Line = "elbow", FromSide = leave, ToSide = arrive }, start, end);
            Assert.Equal((CanvasPlan.Anchor(start, leave), CanvasPlan.Anchor(end, arrive)), (round[0], round[^1]));
            for (var index = 1; index < round.Count; index++)
            {
                var (a, b) = (round[index - 1], round[index]);
                Assert.True(a.X == b.X || a.Y == b.Y, $"{leave} to {arrive}");
                foreach (var box in new[] { start, end })
                    Assert.False(Math.Max(a.X, b.X) > box.X && Math.Min(a.X, b.X) < box.Right && Math.Max(a.Y, b.Y) > box.Y && Math.Min(a.Y, b.Y) < box.Bottom, $"{leave} to {arrive} crosses a box");
            }
        }
        // Every part of an elbow runs along an axis.
        foreach (var route in new[] { CanvasPlan.Route(elbow, left, right), CanvasPlan.Route(elbow, right, below), CanvasPlan.Route(turn, left, below) })
        {
            for (var index = 1; index < route.Count; index++)
                Assert.True(route[index].X == route[index - 1].X || route[index].Y == route[index - 1].Y);
        }

        // The head points along the last part, its tip on the node's edge.
        var head = CanvasPlan.Head(new CanvasPoint(0, 0), new CanvasPoint(100, 0), 10);
        Assert.Equal(new CanvasPoint(100, 0), head[0]);
        Assert.Equal(new CanvasPoint(90, 4.5), head[1]);
        Assert.Equal(new CanvasPoint(90, -4.5), head[2]);
        // A relation's ends: a crow's foot for many, a bar across for one, nothing for the others.
        Assert.Equal(new List<(CanvasPoint, CanvasPoint)> { (new(88, 0), new(100, 6)), (new(88, 0), new(100, -6)) }, CanvasPlan.Relation("many", new(0, 0), new(100, 0)));
        Assert.Equal(new List<(CanvasPoint, CanvasPoint)> { (new(88, 6), new(88, -6)) }, CanvasPlan.Relation("one", new(0, 0), new(100, 0)));
        Assert.Empty(CanvasPlan.Relation("arrow", new(0, 0), new(100, 0)));
        // The label sits half way along the whole route, not at its middle point.
        Assert.Equal(new CanvasPoint(150, 0), CanvasPlan.Middle(new List<CanvasPoint> { new(0, 0), new(200, 0), new(200, 100) }));
        Assert.True(CanvasPlan.Around(new List<CanvasPoint> { new(0, 0), new(200, 100) }).Touches(new CanvasBox(205, 105, 10, 10)));
    }

    [Fact]
    public void TableRowsAndTextLinesAreReadAsTheCoreKeepsThem()
    {
        var node = Json.Read<CanvasNode>("""{"id":"t","type":"table","label":"users","rows":[{"cells":["id","uuid"],"key":true},["name","text"]],"x":0,"y":0,"width":160,"height":92}""");
        Assert.Equal("table", node.Kind);
        var rows = CanvasPlan.Rows(node);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "id", "uuid" }, rows[0].Cells);
        Assert.True(rows[0].Key);
        Assert.Equal(new[] { "name", "text" }, rows[1].Cells);
        Assert.False(rows[1].Key);
        Assert.Equal("users", node.Says);
        Assert.Equal("Table: users", node.Spoken);
        Assert.Equal("Diamond: Pay by card", new CanvasNode { Kind = "shape", Shape = "diamond", Text = "Pay\nby  card" }.Spoken);
        Assert.Equal("Task: WEB-12 Fix the header", new CanvasNode { Kind = "task", Task = "WEB-12", Title = "Fix the header" }.Spoken);
        Assert.Equal("Picture", new CanvasNode { Kind = "image" }.Spoken);

        var edge = Json.Read<CanvasEdge>("""{"id":"e1","fromNode":"a","toNode":"b","toEnd":"none","label":"has many","line":"elbow"}""");
        Assert.Equal(("a", "b", "none", "elbow"), (edge.From, edge.To, edge.ToEnd, edge.Line));

        // The same node read twice draws the same; a changed cell does not.
        var again = Json.Read<CanvasNode>(Json.Write(node));
        Assert.True(CanvasPlan.Same(node, again));
        var changed = Json.Read<CanvasNode>(Json.Write(node).Replace("uuid", "int"));
        Assert.False(CanvasPlan.Same(node, changed));
        Assert.False(CanvasPlan.Same(node, node with { X = 5 }));

        var lines = CanvasPlan.Lines("# Pricing\r\nThree plans\n#hashtag");
        Assert.Equal(new[] { ("Pricing", true), ("Three plans", false), ("#hashtag", false) }, lines);
    }

    [Fact]
    public void DesignIsOneTabAfterTasksAndTheTabsKeepTheirShortcuts()
    {
        Assert.Equal(new[] { ProjectTab.Overview, ProjectTab.WorkItems, ProjectTab.Canvas, ProjectTab.Modules }, ProjectTabs.All);
        Assert.Equal("Design", ProjectTab.Canvas.Title());
        // Prototypes are on its pages; Ctrl+6 adds one.
        Assert.Equal(new[] { 1, 2, 5, 3 }, ProjectTabs.All.Select(tab => tab.ShortcutNumber()));
        // Labels has no page: its shortcut opens them in the project's settings.
        Assert.Equal(4, ProjectTab.Labels.ShortcutNumber());
    }

    private static CanvasInfo Make(ProjectStore store, Project project, string name, int nodes = 2) =>
        store.Canvas<CanvasInfo>("create_canvas", new
        {
            project = project.Id,
            name,
            nodes = Enumerable.Range(0, nodes).Select(index => new { id = $"n{index}", type = "shape", text = $"Step {index} of {name}" }).ToArray(),
            edges = Enumerable.Range(1, nodes - 1).Select(index => new { @from = $"n{index - 1}", to = $"n{index}" }).ToArray(),
        });

    [Fact]
    public void ListsAndCountsReadNoDocumentAndTheOpenCanvasIsReadOnce()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var other = temp.Store.CreateProject("Reading");
        var flow = Make(temp.Store, web, "Checkout flow", 3);
        Make(temp.Store, web, "ER diagram");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);

        Assert.Equal(2, model.Canvases.Counts(web.Id).Canvases);
        Assert.Equal(0, model.Canvases.Counts(other.Id).Canvases);
        var list = model.Canvases.List(web);
        Assert.Equal(new[] { "Checkout flow", "ER diagram" }, list.Select(canvas => canvas.Name));
        Assert.Equal($"{web.Key}-C1", list[0].Id);
        Assert.Equal((3, 2), (list[0].Nodes, list[0].Edges));
        Assert.Equal("3 items", CanvasPlan.Counts(list[0]));
        Assert.Empty(model.Canvases.List(other));
        Assert.Null(model.Canvases.Open);
        Assert.Equal(0, model.Canvases.DocumentReads);

        model.ProjectTab = ProjectTab.Canvas;
        model.OpenCanvasId = flow.Id;
        var board = model.Canvases.Open!;
        Assert.Equal("Checkout flow", board.Name);
        Assert.Equal(3, board.Nodes.Count);
        Assert.Equal(2, board.Edges.Count);
        Assert.Equal(("n0", "n1"), (board.Edges[0].From, board.Edges[0].To));
        // The core placed them: sizes are set and no two share a place.
        Assert.All(board.Nodes, node => Assert.True(node.Width > 0 && node.Height > 0));
        Assert.False(board.Nodes[0].Box.Touches(board.Nodes[1].Box));
        Assert.Same(board, model.Canvases.Open);
        Assert.Equal(1, model.Canvases.DocumentReads);

        // An agent changes it from its own connection: the next look reads it again, once.
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.Canvas<CanvasInfo>("update_canvas", new { canvas = flow.Id, update_nodes = new[] { new { id = "n1", text = "Pay by card" } } });
        }
        Assert.True(model.PollOutsideChanges());
        var reread = model.Canvases.Open!;
        Assert.Equal("Pay by card", reread.Nodes.Single(node => node.Id == "n1").Text);
        Assert.True(CanvasPlan.Same(board.Nodes[0], reread.Nodes[0]));
        Assert.False(CanvasPlan.Same(board.Nodes[1], reread.Nodes[1]));
        Assert.Equal(2, model.Canvases.DocumentReads);

        // Another project has other pages.
        model.Destination = Destination.Project(other.Id);
        Assert.Null(model.OpenCanvasId);
        Assert.Null(model.Canvases.Open);
    }

    [Fact]
    public void APageThatIsGoneIsLeft()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var flow = Make(temp.Store, web, "Checkout flow");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.OpenCanvasId = flow.Id;
        Assert.NotNull(model.Canvases.Open);

        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.Canvas<CanvasInfo>("archive_canvas", new { canvas = flow.Id });
        }
        model.PollOutsideChanges();
        Assert.Null(model.Canvases.Open);
        Assert.Null(model.OpenCanvasId);
        Assert.Null(model.ErrorMessage);
        Assert.Empty(model.Canvases.List(web));
        Assert.Equal(0, model.Canvases.Counts(web.Id).Canvases);
    }

    [Fact]
    public void SearchFindsACanvasByItsNameAndByTheTextInItAndOpensItInItsProject()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var other = temp.Store.CreateProject("Reading");
        Make(temp.Store, web, "Checkout flow");
        var diagram = Make(temp.Store, other, "ER diagram");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);

        IReadOnlyList<CanvasInfo> Search(string text) => PaletteSearch.Ask(temp.Store, text, model.Projects).Canvases;
        Assert.Equal(new[] { "Checkout flow" }, Search("checkout").Select(canvas => canvas.Name));
        // "Step 1 of ER diagram" is the text of a node.
        var found = Search("step diagram");
        Assert.Equal(diagram.Id, Assert.Single(found).Id);
        Assert.Equal(other.Id, found[0].ProjectId);
        Assert.Empty(Search("nothing like this"));

        model.Canvases.Show(found[0]);
        Assert.Equal(Destination.Project(other.Id), model.Destination);
        Assert.Equal(ProjectTab.Canvas, model.ProjectTab);
        Assert.Equal("ER diagram", model.Canvases.Open?.Name);
    }

    [Fact]
    public void CommentsAreCountedListedWithWhatTheyAreOnAndResolved()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var flow = Make(temp.Store, web, "Checkout flow", 3);
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.ProjectTab = ProjectTab.Canvas;
        Assert.Empty(model.Canvases.Comments);
        Assert.False(model.Canvases.AddComment("No canvas is open"));
        model.OpenCanvasId = flow.Id;
        var board = model.Canvases.Open!;
        var arrow = board.Edges[1];

        Assert.False(model.Canvases.AddComment("   "));
        Assert.True(model.Canvases.AddComment("Ask for the address first", on: "n1"));
        Assert.True(model.Canvases.AddComment("Say when this happens", on: arrow.Id));
        Assert.True(model.Canvases.AddComment("Something is missing here", spot: new CanvasPoint(400.4, -20)));
        Assert.True(model.Canvases.AddComment("Too wide"));
        // A node that isn't there is refused by the core, and the app says why.
        Assert.False(model.Canvases.AddComment("Lost", on: "nowhere"));
        Assert.Contains("no node or arrow 'nowhere'", model.ErrorMessage);
        model.ErrorMessage = null;

        var comments = model.Canvases.Comments;
        Assert.Equal(new[] { "Ask for the address first", "Say when this happens", "Something is missing here", "Too wide" }, comments.Select(comment => comment.Text));
        Assert.All(comments, comment => Assert.Equal("", comment.Author));
        Assert.Equal(4, model.Canvases.Counts(web.Id).OpenComments);
        Assert.Equal(4, model.Canvases.List(web)[0].OpenComments);
        Assert.Equal(4, model.Canvases.Open!.OpenComments);

        board = model.Canvases.Open!;
        var byId = CanvasPlan.ById(board.Nodes);
        var n1 = byId["n1"];
        Assert.Equal(new CanvasPoint(n1.Box.Right, n1.Y), CanvasPlan.Marker(comments[0], board, byId));
        Assert.Equal(CanvasPlan.Middle(CanvasPlan.Route(arrow, byId[arrow.From].Box, byId[arrow.To].Box)), CanvasPlan.Marker(comments[1], board, byId));
        Assert.Equal(new CanvasPoint(400, -20), CanvasPlan.Marker(comments[2], board, byId));
        Assert.Null(CanvasPlan.Marker(comments[3], board, byId));
        Assert.Equal("On Box: Step 1 of Checkout flow", CanvasPlan.About(comments[0], board, byId));
        Assert.Equal("On the arrow from Step 1 of Checkout flow to Step 2 of Checkout flow", CanvasPlan.About(comments[1], board, byId));
        Assert.Equal("On a spot", CanvasPlan.About(comments[2], board, byId));
        Assert.Equal("On the whole page", CanvasPlan.About(comments[3], board, byId));

        // An agent takes the node out and resolves the comment with a reply: the app shows both.
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.Canvas<CanvasInfo>("update_canvas", new { canvas = flow.Id, remove_nodes = new[] { "n1" } });
            agent.Canvas<CanvasComment>("resolve_canvas_comment", new { canvas = flow.Id, comment = comments[0].Id, reply = "Took the step out" });
        }
        Assert.True(model.PollOutsideChanges());
        comments = model.Canvases.Comments;
        Assert.True(comments[0].Resolved && comments[0].Gone);
        Assert.Equal("Took the step out", comments[0].Reply);
        // The arrow went with the node.
        Assert.True(comments[1].Gone && !comments[1].Resolved);
        board = model.Canvases.Open!;
        Assert.Equal("On something removed since", CanvasPlan.About(comments[1], board, CanvasPlan.ById(board.Nodes)));
        Assert.Null(CanvasPlan.Marker(comments[1], board, CanvasPlan.ById(board.Nodes)));
        Assert.Equal(3, model.Canvases.Counts(web.Id).OpenComments);

        // Resolve and reopen from the app.
        Assert.True(model.Canvases.Resolve(comments[3].Id));
        Assert.Equal(2, model.Canvases.Counts(web.Id).OpenComments);
        Assert.True(model.Canvases.Comments[3].Resolved);
        Assert.True(model.Canvases.Resolve(comments[0].Id, reopen: true));
        Assert.False(model.Canvases.Comments[0].Resolved);
        Assert.Equal("Took the step out", model.Canvases.Comments[0].Reply);
        Assert.Equal(3, model.Canvases.Open!.OpenComments);
    }

    [Fact]
    public void AnEditKnowsWhatAPressLandsOnWhatADragSelectsAndWhereAlignedNodesGo()
    {
        var nodes = new List<CanvasNode>
        {
            Node("g", 0, 0, 400, 300, "group"), Node("inner", 20, 40, 200, 100, "group", group: "g"),
            Node("a", 40, 60, group: "inner"), Node("b", 250, 200, group: "g"), Node("far", 600, 0, 80, 40),
        };
        // A group takes what is in it along, however deep.
        Assert.Equal(new[] { "a", "b", "g", "inner" }, CanvasEdits.WithInside(nodes, new[] { "g" }).Order());
        Assert.Equal(new[] { "a", "inner" }, CanvasEdits.WithInside(nodes, new[] { "inner" }).Order());

        // A press on a handle, the middle of a side, draws an arrow from there; the corner resizes; anywhere else in it moves.
        var box = new CanvasBox(100, 100, 200, 80);
        Assert.Equal((CanvasGrip.Body, ""), CanvasEdits.Grip(box, 200, 140, 8));
        Assert.Equal((CanvasGrip.Edge, "left"), CanvasEdits.Grip(box, 103, 140, 8));
        Assert.Equal((CanvasGrip.Edge, "top"), CanvasEdits.Grip(box, 200, 95, 8));
        Assert.Equal((CanvasGrip.Edge, "right"), CanvasEdits.Grip(box, 305, 140, 8));
        Assert.Equal((CanvasGrip.Body, ""), CanvasEdits.Grip(box, 298, 120, 8));
        Assert.Equal((CanvasGrip.Corner, ""), CanvasEdits.Grip(box, 302, 178, 8));
        Assert.Equal((CanvasGrip.None, ""), CanvasEdits.Grip(box, 330, 140, 8));
        Assert.Equal(new CanvasBox(100, 100, 260, 120), CanvasEdits.Resized(box, 360.2, 219.8));
        Assert.Equal(new CanvasBox(100, 100, CanvasEdits.MinWidth, CanvasEdits.MinHeight), CanvasEdits.Resized(box, 90, 90));

        // A dragged box selects what it touches; a group only when it is wholly inside.
        Assert.Equal(new[] { "a" }, CanvasEdits.Marquee(nodes, new CanvasBox(30, 50, 60, 40)));
        Assert.Equal(new[] { "inner", "a" }, CanvasEdits.Marquee(nodes, new CanvasBox(10, 30, 230, 130)));
        Assert.Empty(CanvasEdits.Marquee(nodes, new CanvasBox(500, 500, 10, 10)));

        var row = new List<CanvasNode> { Node("x", 0, 0, 100, 40), Node("y", 150, 30, 60, 60), Node("z", 300, 10, 80, 20) };
        Assert.Equal(new Dictionary<string, CanvasPoint> { ["y"] = new(150, 0), ["z"] = new(300, 0) }, CanvasEdits.Align(row, "top"));
        Assert.Equal(new Dictionary<string, CanvasPoint> { ["x"] = new(0, 50), ["z"] = new(300, 70) }, CanvasEdits.Align(row, "bottom"));
        Assert.Equal(new Dictionary<string, CanvasPoint> { ["x"] = new(0, 25), ["y"] = new(150, 15), ["z"] = new(300, 35) }, CanvasEdits.Align(row, "middle"));
        Assert.Equal(new Dictionary<string, CanvasPoint> { ["x"] = new(280, 0), ["y"] = new(320, 30) }, CanvasEdits.Align(row, "right"));
        Assert.Empty(CanvasEdits.Align(row.Take(1).ToList(), "left"));

        // An arrow is picked on its line, not in the space beside it.
        var board = new CanvasBoard { Nodes = row, Edges = { new CanvasEdge { Id = "e1", From = "x", To = "y" } } };
        var byId = CanvasPlan.ById(row);
        var route = CanvasPlan.Route(board.Edges[0], row[0].Box, row[1].Box);
        var middle = CanvasPlan.Middle(route);
        Assert.Equal("e1", CanvasEdits.EdgeAt(board, byId, middle.X, middle.Y + 3, 6)?.Id);
        Assert.Null(CanvasEdits.EdgeAt(board, byId, middle.X, middle.Y + 40, 6));

        // A table is edited as lines: its name, then a column a line, its keys last.
        var table = new CanvasNode
        {
            Id = "t", Kind = "table", Label = "users",
            Rows = System.Text.Json.JsonSerializer.Deserialize<List<System.Text.Json.JsonElement>>("""[{"cells":["id","uuid"],"key":true},["email","text"]]"""),
        };
        Assert.Equal("users\nid uuid pk\nemail text", CanvasEdits.Text(table));
        Assert.Null(CanvasEdits.TextFields(table, "users\r\nid uuid pk\r\nemail text\r\n"));
        var fields = CanvasEdits.TextFields(table, "people\n* id | uuid\n\n name|text ")!;
        Assert.Equal("people", fields["label"]);
        Assert.Equal("""[{"cells":["id","uuid"],"key":true},["name","text"]]""", System.Text.Json.JsonSerializer.Serialize(fields["rows"]));
        string Rows(string text) => System.Text.Json.JsonSerializer.Serialize(CanvasEdits.TextFields(table, "t\n" + text)!["rows"]);
        Assert.Equal("""[{"cells":["id","uuid"],"key":true},["user_id","uuid","FK"],["at","timestamp with time zone"],["note"]]""",
            Rows("id uuid PK\nuser_id uuid fk\nat timestamp with time zone\nnote"));
        Assert.Equal("""[{"cells":["id","uuid","FK"],"key":true},["ref","","UK"]]""", Rows("id uuid pk, fk\nref uk"));
        // Every row reads back as it was: one that isn't a name, a type, and keys keeps its bars.
        var odd = table with { Rows = System.Text.Json.JsonSerializer.Deserialize<List<System.Text.Json.JsonElement>>("""[["first name","Ada"],["one line"],{"cells":["a b","c"],"key":true},["id","uuid","FK"]]""") };
        Assert.Equal("users\nfirst name | Ada\none line |\n* a b | c\nid uuid fk", CanvasEdits.Text(odd));
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(odd.Rows), System.Text.Json.JsonSerializer.Serialize(CanvasEdits.TextFields(odd, CanvasEdits.Text(odd)!, same: true)!["rows"]));

        // A row's two ends draw a relation: from a column to a key it is many to one.
        table = table with { X = 100, Y = 100, Width = 200, Height = 88 };
        Assert.Equal((-1, 0, 1, -1), (CanvasEdits.RowAt(table, 120), CanvasEdits.RowAt(table, 140), CanvasEdits.RowAt(table, 170), CanvasEdits.RowAt(table, 189)));
        Assert.Equal((1, "right"), CanvasEdits.RowHandle(table, 303, 170, 8));
        Assert.Null(CanvasEdits.RowHandle(table, 200, 170, 8));
        Assert.Equal(("many", "one"), CanvasEdits.Ends(table, 1, table, 0));
        Assert.Equal(("one", "one"), CanvasEdits.Ends(table, 0, table, 0));
        Assert.Equal(("one", "many"), CanvasEdits.Ends(table, -1, table, -1));
        Assert.Equal(("", ""), CanvasEdits.Ends(table, 0, row[0], -1));
        Assert.Null(CanvasEdits.Text(new CanvasNode { Kind = "task" }));
        Assert.Null(CanvasEdits.Text(new CanvasNode { Kind = "prototype" }));
        Assert.Equal("Hello", CanvasEdits.TextFields(new CanvasNode { Id = "s", Kind = "shape", Text = "Hi" }, " Hello ")!["text"]);
    }

    [Fact]
    public void EditsAreOperationsByIdWithUndoAndAnAgentsEditOfAnotherNodeIsKept()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.ProjectTab = ProjectTab.Canvas;
        var canvases = model.Canvases;
        var editor = canvases.Editor;

        // A new page opens at once; a second one gets a name the project doesn't have.
        var made = canvases.Create(web)!;
        Assert.Equal(("Page 1", made.Id), (made.Name, model.OpenCanvasId));
        Assert.Equal("Page 2", canvases.Create(web)!.Name);
        model.OpenCanvasId = made.Id;
        Assert.Null(editor.UndoName);
        CanvasNode Read(string id) => canvases.Open!.Nodes.Single(node => node.Id == id);

        // Add, connect, move, and take each back.
        var cart = editor.AddAt("shape", 100.4, 100)!;
        var pay = editor.AddAt("shape", 400, 100, "diamond")!;
        Assert.Equal((100, 100, 164, 64, "diamond"), (Read(cart).X, Read(cart).Y, Read(cart).Width, Read(cart).Height, Read(pay).Shape));
        Assert.Equal(new[] { pay }, editor.Selection);
        var arrow = editor.Connect(cart, pay, "right")!;
        Assert.Equal((arrow, "right"), (editor.SelectedEdge, canvases.Open!.Edges.Single().FromSide));
        Assert.Null(editor.Connect(cart, cart));
        Assert.True(editor.Move(new Dictionary<string, CanvasPoint> { [cart] = new(120, 180.6) }));
        Assert.False(editor.Move(new Dictionary<string, CanvasPoint> { [cart] = new(120, 181) }));
        Assert.Equal((120, 181, "Move"), (Read(cart).X, Read(cart).Y, editor.UndoName));
        Assert.True(editor.Undo());
        Assert.Equal((100, 100, "Move", "Add arrow"), (Read(cart).X, Read(cart).Y, editor.RedoName, editor.UndoName));
        Assert.True(editor.Undo());
        Assert.Empty(canvases.Open!.Edges);
        Assert.Null(editor.SelectedEdge);
        Assert.True(editor.Redo());
        Assert.Equal(arrow, canvases.Open!.Edges.Single().Id);
        Assert.True(editor.Redo());
        Assert.Equal(181, Read(cart).Y);
        Assert.Null(editor.RedoName);

        // Words, color, shape, size.
        Assert.True(editor.SetText(cart, "Cart"));
        Assert.False(editor.SetText(cart, "Cart "));
        editor.Select(new[] { cart, pay });
        Assert.True(editor.SetColor("teal"));
        Assert.True(editor.SetShape("ellipse"));
        Assert.Equal(("Cart", "teal", "ellipse", "ellipse"), (Read(cart).Text, Read(pay).Color, Read(cart).Shape, Read(pay).Shape));
        Assert.True(editor.Undo());
        Assert.Equal(("", "diamond"), (Read(cart).Shape == "rectangle" ? "" : Read(cart).Shape, Read(pay).Shape));
        Assert.True(editor.Resize(cart, new CanvasBox(120, 181, 220.3, 90)));
        Assert.Equal((220, 90), (Read(cart).Width, Read(cart).Height));
        editor.SelectedEdge = arrow;
        Assert.True(editor.SetEdgeLabel(" paid "));
        Assert.True(editor.SetColor("red"));
        Assert.Equal(("paid", "red"), (canvases.Open!.Edges.Single().Label, canvases.Open!.Edges.Single().Color));

        // A table is edited as text; a refusal by the core is shown and changes nothing.
        var table = editor.AddAt("table", 100, 400)!;
        Assert.Equal("table\nid uuid pk", CanvasEdits.Text(Read(table)));
        Assert.True(editor.SetText(table, "users\nid uuid pk\nemail text"));
        Assert.Equal(CanvasPlan.TableHead + 2 * CanvasPlan.TableRow, Read(table).Height);
        Assert.Equal(("users", 2), (Read(table).Label, CanvasPlan.Rows(Read(table)).Count));
        editor.Select(new[] { cart });
        Assert.False(editor.SetColor("no such color"));
        Assert.NotNull(model.ErrorMessage);
        model.ErrorMessage = null;
        Assert.Equal("teal", Read(cart).Color);

        // The next box of a flow is joined to the last, right of it or under it, and never on another.
        var next = editor.AddNext(table, "right")!;
        var after = editor.AddNext(table, "right")!;
        Assert.True(Read(next).X >= Read(table).Box.Right + 80 && !Read(next).Box.Touches(Read(after).Box));
        Assert.Equal((table, next), (canvases.Open!.Edges.Single(edge => edge.To == next).From, canvases.Open!.Edges.Single(edge => edge.To == next).To));
        Assert.Equal(next, editor.AddNext(next, "bottom") is { } low ? canvases.Open!.Edges.Single(edge => edge.To == low).From : null);
        Assert.Equal(Read(next).Box.Bottom + 56, Read(editor.Selection.Single()).Y);
        // A step put into the arrow: it goes between, what follows makes room, and one Undo takes it out.
        var into = canvases.Open!.Edges.Single(edge => edge.To == next).Id;
        var (placed, arrows) = (Read(next).X, canvases.Open!.Edges.Count);
        editor.Select(Array.Empty<string>());
        var between = editor.Insert(into)!;
        Assert.Equal((table, between), (canvases.Open!.Edges.Single(edge => edge.Id == into).From, canvases.Open!.Edges.Single(edge => edge.Id == into).To));
        Assert.Equal(between, canvases.Open!.Edges.Single(edge => edge.To == next).From);
        Assert.True(Read(next).X >= Read(between).Box.Right + 40 && Read(between).X >= Read(table).Box.Right + 40);
        Assert.True(editor.Undo());
        Assert.Equal((placed, arrows, next), (Read(next).X, canvases.Open!.Edges.Count, canvases.Open!.Edges.Single(edge => edge.Id == into).To));
        // A shape that is there already goes in where it is let go; and an end of an arrow goes to another shape.
        var loose = editor.AddAt("shape", 900, 900)!;
        Assert.Equal(loose, editor.Insert(into, loose, new CanvasPoint(400, 420)));
        Assert.Equal((loose, 420.0), (canvases.Open!.Edges.Single(edge => edge.Id == into).To, Read(loose).Y));
        Assert.True(editor.Undo());
        Assert.Equal((900.0, next), (Read(loose).X, canvases.Open!.Edges.Single(edge => edge.Id == into).To));
        Assert.True(editor.Reconnect(into, start: false, loose, "left"));
        Assert.Equal((loose, "left"), (canvases.Open!.Edges.Single(edge => edge.Id == into).To, canvases.Open!.Edges.Single(edge => edge.Id == into).ToSide));
        Assert.False(editor.Reconnect(into, start: false, table));
        Assert.True(editor.Undo());
        Assert.Equal((next, ""), (canvases.Open!.Edges.Single(edge => edge.Id == into).To, canvases.Open!.Edges.Single(edge => edge.Id == into).ToSide));
        editor.SelectedEdge = into;
        Assert.True(editor.SetLine("elbow"));
        Assert.True(editor.Undo());
        editor.Select(new[] { loose });
        Assert.True(editor.Delete());
        // Its ends, and the task a box stands for; each is one step back.
        editor.Select(Array.Empty<string>());
        editor.SelectedEdge = canvases.Open!.Edges.Single(edge => edge.To == next).Id;
        Assert.True(editor.SetEnds("one", "many"));
        Assert.False(editor.SetEnds("one", "many"));
        Assert.Equal(("one", "many"), (canvases.Open!.Edges.Single(edge => edge.To == next).FromEnd, canvases.Open!.Edges.Single(edge => edge.To == next).ToEnd));
        Assert.True(model.AddTask("Write the page", model.LanesFor(web.Id)[1]));
        var task = model.TasksFor(web.Id).Single(one => one.Title == "Write the page");
        editor.SetText(next, "About");
        Assert.True(editor.LinkTask(next, model.Identifier(task)));
        Assert.Equal(("task", "Write the page", ""), (Read(next).Kind, Read(next).Title, Read(next).Text));
        Assert.True(editor.Undo());
        Assert.Equal(("shape", "About", ""), (Read(next).Kind, Read(next).Text, Read(next).Task));
        // The flow's boxes go again: what follows is the cart, the payment, and the table.
        editor.Select(canvases.Open!.Nodes.Where(node => node.Id != cart && node.Id != pay && node.Id != table).Select(node => node.Id).ToArray());
        Assert.True(editor.Delete());

        // While the app moves one node, an agent changes another: both are kept.
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.Canvas<CanvasInfo>("update_canvas", new { canvas = made.Id, update_nodes = new[] { new { id = pay, text = "Pay by card" } } });
        }
        editor.Select(new[] { cart });
        Assert.True(editor.Nudge(8, 0));
        Assert.Equal((128, "Pay by card"), (Read(cart).X, Read(pay).Text));

        // A diagram takes what is in it along, and away with it when it is deleted; Undo puts all of it back.
        editor.Select(new[] { cart, pay });
        Assert.True(editor.Group());
        var group = editor.Selection.Single();
        Assert.Equal(("group", group, group), (Read(group).Kind, Read(cart).Group, Read(pay).Group));
        Assert.True(Read(group).Box.Holds(Read(cart).X, Read(cart).Y) && Read(group).Box.Holds(Read(pay).Box.Right, Read(pay).Box.Bottom));
        var before = (Read(cart).X, Read(pay).X, Read(group).X);
        Assert.True(editor.Nudge(10, 0));
        Assert.Equal((before.Item1 + 10, before.Item2 + 10, before.Item3 + 10), (Read(cart).X, Read(pay).X, Read(group).X));
        var whole = (canvases.Open!.Nodes.Count, canvases.Open!.Edges.Count);
        Assert.True(editor.Delete());
        Assert.DoesNotContain(canvases.Open!.Nodes, node => node.Id == cart || node.Id == pay || node.Id == group);
        Assert.DoesNotContain(canvases.Open!.Edges, edge => edge.From == cart || edge.To == pay);
        Assert.True(editor.Undo());
        Assert.Equal((group, whole.Item1, whole.Item2), (Read(cart).Group, canvases.Open!.Nodes.Count, canvases.Open!.Edges.Count));
        // Ungrouped, what was in it stays where it is.
        editor.Select(new[] { group });
        Assert.True(editor.Ungroup());
        Assert.Equal(("", 3), (Read(cart).Group, canvases.Open!.Nodes.Count));
        Assert.Equal(new[] { cart, pay }.Order(), editor.Selection.Order());
        Assert.True(editor.Undo());
        Assert.Equal((group, 4), (Read(cart).Group, canvases.Open!.Nodes.Count));
        Assert.True(editor.Undo());
        Assert.True(editor.Undo());
        Assert.Equal(("", 3, before.Item1), (Read(cart).Group, canvases.Open!.Nodes.Count, Read(cart).X));

        // A deleted node takes its arrows; Undo brings back both as they were.
        editor.Select(new[] { pay });
        Assert.True(editor.Delete());
        Assert.Empty(canvases.Open!.Edges);
        Assert.Empty(editor.Selection);
        Assert.True(editor.Undo());
        var back = canvases.Open!.Edges.Single();
        Assert.Equal((arrow, "paid", "right", "Pay by card", "diamond"), (back.Id, back.Label, back.FromSide, Read(pay).Text, Read(pay).Shape));
        editor.SelectedEdge = arrow;
        Assert.True(editor.Delete());
        Assert.Empty(canvases.Open!.Edges);
        Assert.True(editor.Undo());

        // Copies, alignment, and a picture.
        editor.Select(new[] { cart, table });
        Assert.True(editor.Duplicate());
        Assert.Equal(2, editor.Selection.Count);
        Assert.DoesNotContain(cart, editor.Selection);
        Assert.Equal(5, canvases.Open!.Nodes.Count);
        Assert.Contains(canvases.Open!.Nodes, node => node.Id != cart && node.Text == "Cart" && node.X == Read(cart).X + 32);
        Assert.True(editor.Undo());
        editor.Select(new[] { cart, pay });
        Assert.True(editor.Align("top"));
        Assert.Equal(Read(cart).Y, Read(pay).Y);
        var png = Path.Combine(Path.GetDirectoryName(temp.Path)!, "one.png");
        File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        var picture = editor.AddImage(png, 500, 500)!;
        var name = Read(picture).Image;
        Assert.Matches("^[0-9a-f]{32}\\.png$", name);
        Assert.True(editor.Undo());
        Assert.DoesNotContain(canvases.Open!.Nodes, node => node.Id == picture);
        Assert.True(editor.Redo());
        Assert.Equal(name, Read(picture).Image);

        // Pasted Mermaid text is a diagram in one group; Undo takes all of it out, Redo makes it again.
        Assert.False(editor.IsMermaid("Just a note"));
        Assert.True(editor.IsMermaid("flowchart TD\n  a[Ask] --> b{Sure?}"));
        var count = canvases.Open!.Nodes.Count;
        Assert.True(editor.AddMermaid("flowchart TD\n  a[Ask] --> b{Sure?}"));
        var diagram = editor.Selection.Single();
        Assert.Equal(("group", "Flowchart", count + 3), (Read(diagram).Kind, Read(diagram).Label, canvases.Open!.Nodes.Count));
        Assert.Equal(("diamond", diagram), (Read("b").Shape, Read("b").Group));
        Assert.True(editor.Undo());
        Assert.Equal(count, canvases.Open!.Nodes.Count);
        Assert.True(editor.Redo());
        Assert.Equal("Sure?", Read("b").Text);
        Assert.True(editor.Undo());
        Assert.False(editor.AddMermaid("pie\n  \"a\": 1"));
        Assert.Contains("Kinds read", model.ErrorMessage);
        model.ErrorMessage = null;

        // Every edit is in the canvas's History as an operation, and moves fold.
        var history = temp.Store.Canvas<System.Text.Json.JsonElement>("get_canvas", new { canvas = made.Id, view = "history" }).GetProperty("history");
        Assert.InRange(history.GetArrayLength(), 10, 60);

        // An Undo the core refuses (an agent removed the node since) is dropped.
        editor.Select(new[] { cart });
        Assert.True(editor.Nudge(0, 8));
        using (var agent = ProjectStore.Open(temp.Path))
        {
            agent.Canvas<CanvasInfo>("update_canvas", new { canvas = made.Id, remove_nodes = new[] { cart } });
        }
        Assert.True(model.PollOutsideChanges());
        Assert.False(editor.Undo());
        Assert.NotNull(model.ErrorMessage);
        model.ErrorMessage = null;
        Assert.NotEqual("Move", editor.UndoName);

        // The list: rename, copy, archive and back, delete. Another canvas has its own Undo.
        Assert.True(canvases.Rename(made.Id, " Checkout "));
        Assert.False(canvases.Rename(made.Id, "  "));
        Assert.True(canvases.Duplicate(made.Id));
        Assert.Equal(new[] { "Checkout", "Page 2", "Checkout copy" }, canvases.List(web).Select(canvas => canvas.Name));
        Assert.True(canvases.Archive(made.Id));
        Assert.Null(canvases.Open);
        Assert.Null(model.OpenCanvasId);
        Assert.Equal(new[] { "Checkout" }, model.Archive("", 0, 9).Items.Select(item => item.Name));
        Assert.True(canvases.Archive(made.Id, archived: false));
        Assert.Equal(3, canvases.List(web).Count);
        Assert.True(canvases.Delete(made.Id));
        Assert.Equal(2, canvases.Counts(web.Id).Canvases);
        model.OpenCanvasId = canvases.List(web)[0].Id;
        Assert.Null(editor.UndoName);
        Assert.Empty(editor.Selection);
    }

    [Fact]
    public void ADraggedFrameLinesUpWithOthersAndAShapeJoinsTheDiagramUnderIt()
    {
        var other = new CanvasBox(100, 100, 200, 100);
        // Its left edge is 4 from the other's: it goes there, with a guide over both.
        var (dx, dy, guides) = CanvasEdits.Snap(new CanvasBox(104, 300, 120, 60), new[] { other }, 6);
        Assert.Equal((-4, 0), (dx, dy));
        Assert.Equal(new CanvasGuide(true, 100, 100, 360), Assert.Single(guides));
        // The nearest wins: the middles are 1 apart, the tops 5.
        (dx, dy, guides) = CanvasEdits.Snap(new CanvasBox(500, 105, 80, 88), new[] { other }, 6);
        Assert.Equal((0, 1), (dx, dy));
        Assert.Equal(new CanvasGuide(false, 150, 100, 580), Assert.Single(guides));
        Assert.Empty(CanvasEdits.Snap(new CanvasBox(500, 400, 80, 80), new[] { other }, 6).Guides);

        var nodes = new List<CanvasNode> { Node("g", 0, 0, 400, 300, "group"), Node("inner", 20, 40, 200, 100, "group", group: "g"), Node("a", 40, 60, group: "inner") };
        var none = new HashSet<string>();
        Assert.Equal("inner", CanvasEdits.Joining(nodes, new CanvasBox(60, 60, 80, 40), none));
        Assert.Equal("g", CanvasEdits.Joining(nodes, new CanvasBox(300, 200, 80, 40), none));
        Assert.Equal("g", CanvasEdits.Joining(nodes, new CanvasBox(60, 60, 80, 40), new HashSet<string> { "inner" }));
        Assert.Equal("", CanvasEdits.Joining(nodes, new CanvasBox(380, 280, 80, 40), none));

        // What pasted text is, by its start.
        Assert.True(CanvasEdits.IsUnreadMermaid("%% a note\nsequenceDiagram\n  A->>B: Hi"));
        Assert.True(CanvasEdits.IsUnreadMermaid("stateDiagram-v2\n  [*] --> Still"));
        Assert.False(CanvasEdits.IsUnreadMermaid("flowchart TD\n  a --> b"));
        Assert.False(CanvasEdits.IsUnreadMermaid("pie"));
        Assert.True(CanvasEdits.IsHtml("\n<!DOCTYPE html><html></html>"));
        Assert.False(CanvasEdits.IsHtml("Use <html> here"));
    }

    [Fact]
    public void DesignOpensOnThePageItWasOnAndPagesHaveAnOrder()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var other = temp.Store.CreateProject("Reading");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.ProjectTab = ProjectTab.Canvas;
        var pages = model.Canvases;
        Assert.False(pages.Enter(web));
        var first = pages.Create(web)!;
        var second = pages.Create(web)!;
        Assert.True(pages.Step(web, -1));
        Assert.Equal(first.Id, model.OpenCanvasId);
        Assert.False(pages.Step(web, -1));
        Assert.True(pages.Step(web, 1));

        // Away and back: the page it was on, not the first.
        model.Destination = Destination.Project(other.Id);
        Assert.Null(model.OpenCanvasId);
        model.Destination = Destination.Project(web.Id);
        Assert.True(pages.Enter(web));
        Assert.Equal(second.Id, model.OpenCanvasId);
        // Archived meanwhile, the first page left opens.
        Assert.True(pages.Archive(second.Id));
        Assert.Null(pages.Open);
        Assert.True(pages.Enter(web));
        Assert.Equal(first.Id, model.OpenCanvasId);
        Assert.True(pages.Archive(second.Id, archived: false));

        Assert.True(pages.MovePage(second.Id, 0));
        Assert.Equal(new[] { "Page 2", "Page 1" }, pages.List(web).Select(page => page.Name));
    }

    [Fact]
    public void APageIsPinnedOnThisDeviceAndItsShapesChangeKind()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        Assert.NotNull(model.Canvases.Create(web));
        var page = model.Canvases.List(web).Single();
        model.OpenCanvasId = page.Id;
        var key = AppModel.DesignKey(page, web.Id);
        model.PinDesign(key, true);
        model.PinDesign(key, true);
        Assert.Equal((page.Id, "Page 1", true), model.PinnedDesigns(web.Id).Select(pin => (pin.Id, pin.Name, pin.IsPage)).Single());
        Assert.Empty(model.PinnedDesigns("other"));
        model.Canvases.Archive(page.Id);
        Assert.Empty(model.PinnedDesigns(web.Id));
        model.Canvases.Archive(page.Id, archived: false);
        Assert.Single(model.PinnedDesigns(web.Id));
        model.PinDesign(key, false);
        Assert.Empty(model.PinnedDesigns(web.Id));

        // A shape becomes plain text and is the shape it was again.
        model.OpenCanvasId = page.Id;
        var editor = model.Canvases.Editor;
        var id = editor.AddAt("shape", 0, 0)!;
        Assert.True(editor.SetText(id, "Paid?\nWEB-7, in progress"));
        var before = Now().Box;
        CanvasNode Now() => model.Canvases.Open!.Nodes.Single(node => node.Id == id);
        editor.Select(new[] { id });
        Assert.True(editor.SetShape("diamond"));
        // Room for its words, about the same middle.
        Assert.True(Now().Width > before.Width && Now().Height > before.Height);
        Assert.InRange(Now().Box.MidX - before.MidX, -1, 1);
        Assert.True(editor.SetShape("text"));
        Assert.Equal(("text", "Paid?\nWEB-7, in progress"), (Now().Kind, Now().Text));
        Assert.False(editor.SetShape("text"));
        editor.Undo();
        Assert.Equal(("shape", "diamond", "Paid?\nWEB-7, in progress"), (Now().Kind, Now().Shape, Now().Text));
        editor.Undo();
        Assert.Equal(before, Now().Box);

        var taken = new HashSet<string> { Path.Combine("p", "site-map.png") };
        Assert.Equal(Path.Combine("p", "site-map-2.png"), CanvasPlan.FreeFile("p", "Site map", ".png", taken.Contains));
        Assert.Equal(Path.Combine("p", "design.png"), CanvasPlan.FreeFile("p", " /?", ".png", _ => false));
    }

    [Fact]
    public void AFrameGoesToAnotherPageWholeAndBack()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.ProjectTab = ProjectTab.Canvas;
        var pages = model.Canvases;
        var editor = pages.Editor;

        // The first thing drawn makes the first page.
        var flow = editor.AddAt("group", 0, 0, "Flow")!;
        var home = Assert.Single(pages.List(web));
        Assert.Equal(("Page 1", home.Id), (home.Name, model.OpenCanvasId));
        // A shape past the diagram's edge: the frame grows to hold it, and Undo makes it small again.
        var box = editor.AddAt("shape", 440, 40, "", flow)!;
        CanvasNode Read(string id) => pages.Open!.Nodes.Single(node => node.Id == id);
        Assert.Equal(440 + 164 + CanvasEdits.Inset, Read(flow).Box.Right);
        Assert.True(editor.Undo());
        Assert.Equal(480, Read(flow).Width);
        Assert.True(editor.Redo());
        // An arrow let go on empty space makes the next box, in one step.
        var next = editor.ConnectNew(box, "bottom", new CanvasPoint(500, 180), flow)!;
        Assert.Equal((box, next), (pages.Open!.Edges.Single().From, pages.Open!.Edges.Single().To));
        Assert.Equal(flow, Read(next).Group);
        // Without an open diagram a page counts it as one thing.
        Assert.Equal("1 item", CanvasPlan.Counts(pages.List(web).Single()));

        // To another page: with what is in it and the arrow between them.
        var second = pages.Create(web)!;
        model.OpenCanvasId = home.Id;
        editor.Select(new[] { flow });
        var moved = editor.MoveTo(second.Id)!;
        Assert.Empty(pages.Open!.Nodes);
        Assert.Empty(editor.Selection);
        model.OpenCanvasId = second.Id;
        Assert.Equal((3, 1), (pages.Open!.Nodes.Count, pages.Open!.Edges.Count));
        Assert.Contains(moved.Nodes.Single(), pages.Open!.Nodes.Select(node => node.Id));
        // The message's Undo works from any page.
        Assert.True(editor.TakeBack(moved));
        Assert.Empty(pages.Open!.Nodes);
        model.OpenCanvasId = home.Id;
        Assert.Equal((3, 1), (pages.Open!.Nodes.Count, pages.Open!.Edges.Count));

        // Ctrl+Z takes a move back too, and Ctrl+Y makes it again.
        editor.Select(new[] { flow });
        Assert.NotNull(editor.MoveTo(second.Id));
        Assert.Equal("Move to page", editor.UndoName);
        Assert.True(editor.Undo());
        Assert.Equal(3, pages.Open!.Nodes.Count);
        Assert.True(editor.Redo());
        Assert.Empty(pages.Open!.Nodes);
        Assert.True(editor.Undo());

        // Cut stays where it is until it is pasted on another page.
        editor.Select(new[] { flow });
        Assert.True(editor.Cut());
        Assert.False(editor.HasCut);
        Assert.Equal(3, pages.Open!.Nodes.Count);
        model.OpenCanvasId = second.Id;
        Assert.True(editor.HasCut);
        Assert.True(editor.PasteCut(new CanvasPoint(40, 60)));
        Assert.Equal((40, 60), (editor.Selected().Single().X, editor.Selected().Single().Y));
        Assert.False(editor.HasCut);
    }

    [Fact]
    public void APrototypeIsAFrameOfAPageAndLeavesItWithoutBeingDeleted()
    {
        using var temp = new TempStore();
        var web = temp.Store.UpdateProject(temp.Store.CreateProject("Website") with { Key = "WEB" });
        var made = temp.Store.CreatePrototype(web.Id, "Checkout", [new("index.html", "<p>Cart</p>")]);
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.ProjectTab = ProjectTab.Canvas;
        var editor = model.Canvases.Editor;
        Assert.Empty(model.Canvases.Placed(web));
        var id = editor.AddPrototype("WEB-P1", 100, 60)!;
        var node = editor.Selected().Single();
        Assert.Equal((id, made.Id, "Checkout", 1L, "Draft", true), (node.Id, node.PrototypeId, node.Title, node.Version, node.StateTitle, node.IsFrame));
        Assert.Equal("Checkout, prototype, version 1, draft", CanvasPlan.Reads(node, CanvasPlan.ById(model.Canvases.Open!.Nodes), CanvasPlan.Joined(model.Canvases.Open!)));
        Assert.Equal(new[] { made.Id }, model.Canvases.Placed(web));
        // A frame doesn't go into a new diagram, and Delete only takes it off the page.
        Assert.False(editor.Group());
        Assert.True(editor.Delete());
        Assert.Equal(made.Id, Assert.Single(model.Prototypes).Id);
        Assert.True(editor.Undo());
        Assert.Equal(made.Id, model.Canvases.Open!.Nodes.Single().PrototypeId);

        // What the user gives an agent names the project, the page, and the command.
        var request = DesignRequest.Prototype(web.Name, web.Key, model.OpenCanvasId);
        Assert.Contains("tavlane prototype-add WEB \"<name>\" --folder <folder> --canvas WEB-C1", request);
        Assert.EndsWith("What it should show: ", request);
    }

    /// The data side of the ticket's speed numbers (the drawing needs the app on screen): what the
    /// Canvas tab reads for 100 canvases, and what opening a 200-node canvas reads and plans.
    [Fact]
    public void TheListOfAHundredCanvasesAndATwoHundredNodeCanvasAreReadWellInsideTheirBudgets()
    {
        using var temp = new TempStore();
        var web = temp.Store.CreateProject("Website");
        for (var index = 0; index < 99; index++) Make(temp.Store, web, $"Canvas {index}", 20);
        var big = Make(temp.Store, web, "Big", 200);
        var model = temp.Model();
        model.Destination = Destination.Project(web.Id);
        model.Canvases.List(web);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        const int rounds = 20;
        for (var round = 0; round < rounds; round++)
        {
            model.Reload();
            Assert.Equal(100, model.Canvases.Counts(web.Id).Canvases);
            Assert.Equal(100, model.Canvases.List(web).Count);
        }
        var list = clock.Elapsed.TotalMilliseconds / rounds;
        Assert.Equal(0, model.Canvases.DocumentReads);

        model.OpenCanvasId = big.Id;
        clock.Restart();
        for (var round = 0; round < rounds; round++)
        {
            model.Reload();
            var board = model.Canvases.Open!;
            Assert.Equal(200, board.Nodes.Count);
            var view = CanvasView.Fit(CanvasPlan.Bounds(board.Nodes), 1200, 800);
            var seen = CanvasPlan.InView(board.Nodes, view.Shown(1200, 800));
            Assert.NotEmpty(seen);
            var byId = CanvasPlan.ById(board.Nodes);
            foreach (var edge in board.Edges) CanvasPlan.Route(edge, byId[edge.From].Box, byId[edge.To].Box);
        }
        var open = clock.Elapsed.TotalMilliseconds / rounds;
        output.WriteLine($"CANVAS list of 100 with the store reloaded: {list:0.00} ms; 200-node canvas read, fitted, and routed with the store reloaded: {open:0.00} ms");
        // The budgets are for the whole page (50 ms, 150 ms); the reads must leave most of them to the drawing.
        Assert.True(list < 25, $"{list} ms for the list");
        Assert.True(open < 50, $"{open} ms to read a 200-node canvas");
    }
}
