using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Tavlane.App;

// Design (OB-44, OB-61): one page of the project drawn with pan and zoom, with its prototypes and
// diagrams as frames that have their name above them. `CanvasPlan` and `CanvasView` in Core decide
// the geometry (what is in view, where an arrow runs, what is under the pointer, where a comment's
// marker sits); this file draws, and writes comments. Editing is in ProjectView.CanvasEdit.cs; the
// bar, the page menu, moving between pages, and Add prototype are in ProjectView.Design.cs.
public sealed partial class ProjectView
{
    /// What a node is drawn as: its element, a frame's name above it, and the picture it shows.
    private sealed class CanvasDrawn
    {
        public required CanvasNode Node;
        public required FrameworkElement Element;
        public FrameworkElement? Name;
        public ScaleTransform? NameScale;
        /// Shows the name as chosen or not.
        public Action<bool>? Choose;
        /// What a diagram's frame says of what is in it: another word builds it again.
        public string Facts = "";
        public Image? Picture;
        /// The file, its time, and the width it was decoded at: the same key loads nothing again.
        public string PictureKey = "";
    }

    // The page is kept between renders, so pan and zoom survive a reload, and a reload builds again
    // only the nodes that changed.
    private Grid? canvasRoot;
    /// What takes the keyboard for the canvas itself: the surface's host, beside the comments panel.
    private ContentControl canvasFocus = null!;
    private Grid canvasSurface = null!;
    private Path canvasDots = null!;
    private string canvasDotsKey = "";
    private Canvas canvasWorld = null!;
    private Canvas canvasEdgeLayer = null!;
    /// The arrows of what is chosen or held: only these are drawn again while a drag lasts.
    private Canvas canvasLiveEdgeLayer = null!;
    private string canvasLiveKey = "";
    private readonly CompositeTransform canvasTransform = new();
    private CanvasView canvasView = new(1, 0, 0);
    private readonly FrameAnimation canvasGlide = new();
    /// Where each page was left, until the app closes.
    private readonly Dictionary<string, CanvasView> canvasViews = new(StringComparer.Ordinal);
    private CanvasBoard? canvasBoard;
    private Dictionary<string, CanvasNode> canvasById = new();
    private Dictionary<string, List<string>> canvasJoined = new();
    private readonly Dictionary<string, CanvasDrawn> canvasShown = new();
    /// Nodes added since the last read: they arrive with a movement.
    private readonly HashSet<string> canvasArriving = new();
    /// The canvas units whose nodes have elements: a pan inside it moves one transform and builds nothing.
    private CanvasBox? canvasRealized;
    private CanvasDetail canvasDetail;
    private string canvasLook = "";
    private bool canvasFitPending;
    /// Nodes to choose and bring into view once their page is on screen.
    private (string Page, List<string> Ids)? canvasGoTo;
    private TextBlock canvasZoomText = null!;
    /// Runs out when zooming has stopped: pictures are read again at the width they have now.
    private readonly DispatcherTimer canvasZoomRests = new() { Interval = TimeSpan.FromMilliseconds(200) };
    // Comments: markers on the canvas, and a panel beside it whose text box is kept, so a reload
    // while typing changes the list under it and not the box.
    private Canvas canvasMarkerLayer = null!;
    private Border canvasCommentsPanel = null!;
    private StackPanel canvasCommentsList = null!;
    private TextBox canvasCommentBox = null!;
    private Border canvasCommentsHead = null!, canvasCommentsFoot = null!;
    private bool canvasCommentsShown;
    private bool canvasShowResolved;
    /// A spot picked with a right-click, for the next comment; null is the selected node, or the whole page.
    private CanvasPoint? canvasCommentSpot;
    private static readonly CanvasBoard CanvasNone = new();

    private void RenderCanvas()
    {
        if (canvasRoot is null) CanvasSetup();
        if (!ReferenceEquals(content.Content, canvasRoot))
        {
            // Back from a prototype by its own button: the keyboard is on the page again, at the frame that was opened.
            var back = ReferenceEquals(content.Content, prototypePage) && root.XamlRoot is { } window
                && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(window) is FrameworkElement focused && IsIn(focused, prototypeBar);
            content.Content = canvasRoot;
            if (back) root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => canvasFocus.Focus(FocusState.Programmatic));
        }
        CanvasShow(Model.Canvases.Open ?? CanvasNone);
    }

    private string CanvasZoomLabel() => $"{Math.Round(canvasView.Scale * 100)}%";

    // MARK: The page

    private void CanvasSetup()
    {
        canvasEdgeLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasEdgeLayer, 100);
        canvasLiveEdgeLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasLiveEdgeLayer, 101);
        canvasMarkerLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasMarkerLayer, 400);
        canvasWorld = new Canvas { RenderTransform = canvasTransform, IsHitTestVisible = false };
        canvasWorld.Children.Add(canvasEdgeLayer);
        canvasWorld.Children.Add(canvasLiveEdgeLayer);
        canvasWorld.Children.Add(canvasMarkerLayer);
        // A background, or the pointer passes through where no node is.
        canvasSurface = new Grid { Background = Ui.Sunk, AllowDrop = true };
        canvasDots = new Path { StrokeThickness = 1 };
        canvasSurface.Children.Add(new Canvas { IsHitTestVisible = false, Children = { canvasDots } });
        canvasSurface.Children.Add(canvasWorld);
        canvasSurface.Id("canvas-view", "Design page");
        canvasZoomRests.Tick += (_, _) =>
        {
            canvasZoomRests.Stop();
            CanvasPictures();
        };
        canvasSurface.SizeChanged += (_, e) =>
        {
            // Beside the comments in a small window there is no room for both: the tools go left, then the zoom goes.
            canvasTools.HorizontalAlignment = e.NewSize.Width < 600 ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            canvasTools.Margin = new Thickness(e.NewSize.Width < 600 ? 12 : 0, 0, 0, 20);
            canvasZoomBox.Visibility = e.NewSize.Width < 520 ? Visibility.Collapsed : Visibility.Visible;
            CanvasFitEmpty(e.NewSize.Height);
            canvasSurface.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            if (canvasBoard is null) return;
            if (canvasFitPending) CanvasFit();
            else CanvasApplyView();
        };
        canvasSurface.PointerPressed += CanvasPressed;
        canvasSurface.PointerMoved += CanvasMoved;
        canvasSurface.PointerReleased += CanvasReleased;
        canvasSurface.PointerCaptureLost += (_, _) => CanvasCancelDrag();
        canvasSurface.PointerExited += (_, _) => CanvasHover(null);
        canvasSurface.DragOver += CanvasDragOver;
        canvasSurface.Drop += CanvasDrop;
        canvasSurface.PointerWheelChanged += CanvasWheel;
        canvasSurface.DoubleTapped += (_, e) =>
        {
            // In the text box over a node a double-click selects a word.
            if (canvasEditing is null) CanvasDoubleTapped(e.GetPosition(canvasSurface));
        };
        CanvasSetupEditing();
        // A right-click opens the menu of the node under it, or of that spot.
        canvasSurface.RightTapped += (_, e) =>
        {
            if (canvasEditing is not null) return;
            CanvasShowMenu(e.GetPosition(canvasSurface));
            e.Handled = true;
        };
        // The page itself takes the keyboard: Tab goes through the frames, arrows move the chosen one or pan.
        canvasFocus = new ContentControl
        {
            Content = canvasSurface,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        }.Id("canvas-focus", "Design page");
        canvasFocus.KeyDown += CanvasKey;
        canvasFocus.CharacterReceived += CanvasTyped;
        canvasFocus.KeyUp += (_, e) =>
        {
            if (e.Key == VirtualKey.Space) canvasSpaceHeld = false;
        };
        canvasFocus.LostFocus += (_, _) => canvasSpaceHeld = false;
        // With the focus on a toolbar button the editing keys still work (a button takes Enter and Space itself).
        void EditKey(object sender, KeyRoutedEventArgs e)
        {
            if (!CanvasEditKey(e.Key)) return;
            CanvasAfterEdit();
            e.Handled = true;
        }
        canvasTools.KeyDown += EditKey;
        canvasBars.KeyDown += EditKey;

        canvasCommentBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64,
            MaxHeight = 140,
            Margin = new Thickness(16, 12, 16, 14),
        }.Id("canvas-comment-input", "New comment");
        // Enter adds it, Shift+Enter is a new line: before the box takes the key for itself.
        canvasCommentBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || MainWindow.ShiftIsDown()) return;
            CanvasAddComment();
            e.Handled = true;
        };
        canvasCommentsPanel = new Border { Width = 300, BorderThickness = new Thickness(1, 0, 0, 0), Visibility = Visibility.Collapsed }.Id("canvas-comments", "Comments");
        canvasCommentsHead = new Border();
        canvasCommentsFoot = new Border();
        canvasCommentsList = new StackPanel { Spacing = 6, Margin = new Thickness(8, 0, 8, 0) };
        canvasCommentsPanel.Child = Ui.Rows("auto,*,auto,auto", canvasCommentsHead, Ui.Scroll(canvasCommentsList), canvasCommentBox, canvasCommentsFoot);
        Cursors.Watch(canvasCommentsPanel);

        canvasRoot = new Grid().Id("canvas-page", "Design");
        canvasRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        canvasRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        canvasRoot.Children.Add(canvasFocus);
        canvasRoot.Children.Add(canvasBars);
        canvasRoot.Children.Add(canvasEmpty);
        canvasRoot.Children.Add(canvasTools);
        canvasRoot.Children.Add(canvasToolTip);
        canvasRoot.Children.Add(canvasZoomBox);
        Grid.SetColumn(canvasCommentsPanel, 1);
        canvasRoot.Children.Add(canvasCommentsPanel);
    }

    private void CanvasShow(CanvasBoard board)
    {
        var other = canvasBoard?.Id != board.Id;
        var reread = !ReferenceEquals(canvasBoard, board);
        var before = canvasById;
        canvasBoard = board;
        if (reread)
        {
            canvasById = CanvasPlan.ById(board.Nodes);
            canvasJoined = CanvasPlan.Joined(board);
        }
        if (other)
        {
            canvasGlide.Stop();
            CanvasCancelDrag();
            CanvasForget();
            canvasLevel = "";
            canvasHoverId = null;
            canvasEditing = null;
            canvasTextBox.Visibility = Visibility.Collapsed;
            canvasCommentSpot = null;
            canvasCommentBox.Text = "";
            // A page opens where it was left; one that was not open yet shows all of it.
            if (canvasViews.TryGetValue(board.Id, out var was)) canvasView = was;
            else canvasFitPending = true;
            Motion.Reveal(canvasWorld, 0, 0, 120);
        }
        else if (reread)
        {
            if (canvasLevel.Length > 0 && !canvasById.ContainsKey(canvasLevel)) canvasLevel = "";
            CanvasNoticeArrivals(board, before);
        }
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        if (canvasLook != look)
        {
            // Every element holds the colors of the look it was built in.
            canvasLook = look;
            canvasSurface.Background = Ui.Sunk;
            canvasDotsKey = "";
            CanvasForget();
            CanvasBuildTools();
            CanvasDressComments();
        }
        if (canvasGoTo is { } go && go.Page == board.Id)
        {
            canvasGoTo = null;
            canvasFitPending = false;
            CanvasEdit.Select(go.Ids);
            if (CanvasPlan.Bounds(CanvasEdit.Selected()) is { } there)
                canvasView = canvasView.CenteredOn(there, canvasSurface.ActualWidth, canvasSurface.ActualHeight);
            CanvasApplyView(again: true);
        }
        else if (canvasFitPending) CanvasFit(glide: false);
        else if (reread || canvasRealized is null) CanvasApplyView(again: true);
        CanvasPictures();
        CanvasShowEmpty(board);
        CanvasRenderComments();
    }

    /// An agent put frames on the page while it is open: they arrive with a movement, and a message
    /// says so. The view stays where it is.
    private void CanvasNoticeArrivals(CanvasBoard board, Dictionary<string, CanvasNode> before)
    {
        var added = board.Nodes.Where(node => !before.ContainsKey(node.Id)).ToList();
        // A few at a time arrive; a pasted drawing of hundreds is just there.
        if (added.Count <= 40) foreach (var node in added) canvasArriving.Add(node.Id);
        if (added.Count == 0 || Model.Canvases.LastActor is not { Length: > 0 } actor) return;
        var frames = added.Where(node => node.Group.Length == 0).ToList();
        if (frames.Count == 0) return;
        var what = frames.Count > 1 ? $"{frames.Count} items" : frames[0].Says.Length > 0 ? frames[0].Says.Split('\n')[0] : frames[0].KindName.ToLowerInvariant();
        var (page, ids) = (board.Id, frames.Select(node => node.Id).ToList());
        Model.Toasts.Show(new Toast
        {
            Id = "canvas-added",
            Title = $"{actor} added {what}",
            Buttons = [new ToastButton("Show", "canvas-added-show", () =>
            {
                Model.Toasts.Dismiss("canvas-added");
                CanvasGo(page, ids);
            })],
        });
    }

    /// Shows a page with these nodes chosen and in view.
    private void CanvasGo(string page, List<string> ids)
    {
        if (Model.OpenCanvasId == page && canvasBoard?.Id == page && !Model.ShowsPrototype)
        {
            canvasLevel = "";
            CanvasEdit.Select(ids);
            if (CanvasPlan.Bounds(CanvasEdit.Selected()) is { } there) CanvasGlideTo(canvasView.CenteredOn(there, canvasSurface.ActualWidth, canvasSurface.ActualHeight));
            CanvasShowSelection();
            return;
        }
        canvasGoTo = (page, ids);
        Model.ProjectTab = ProjectTab.Canvas;
        Model.OpenCanvasId = page;
        shell.Invalidate();
    }

    private void CanvasForget()
    {
        foreach (var shown in canvasShown.Values) CanvasDropNode(shown);
        canvasShown.Clear();
        canvasEdgeLayer.Children.Clear();
        canvasLiveEdgeLayer.Children.Clear();
        canvasLiveKey = "";
        canvasRealized = null;
    }

    private void CanvasDropNode(CanvasDrawn shown)
    {
        canvasWorld.Children.Remove(shown.Element);
        if (shown.Name is not null) canvasWorld.Children.Remove(shown.Name);
        // Gone from the page: its picture's memory goes with it.
        if (shown.Picture is not null) shown.Picture.Source = null;
    }

    private void CanvasFit() => CanvasFit(glide: true);

    /// Everything on the page (or in the diagram that is open) in view, between the names above and the tools below.
    private void CanvasFit(bool glide)
    {
        if (canvasBoard is null || canvasSurface.ActualWidth <= 0 || canvasSurface.ActualHeight <= 0)
        {
            canvasFitPending = true;
            return;
        }
        canvasFitPending = false;
        if (canvasLevel.Length > 0 && canvasById.TryGetValue(canvasLevel, out var open)) CanvasGlideTo(CanvasViewOf(open.Box));
        else if (glide) CanvasGlideTo(CanvasViewOf(CanvasPlan.Bounds(canvasBoard.Nodes), 1));
        else
        {
            canvasView = CanvasViewOf(CanvasPlan.Bounds(canvasBoard.Nodes), 1);
            CanvasApplyView();
        }
    }

    /// The view that shows a box, with room for a frame's name above it and the tool bar below.
    private CanvasView CanvasViewOf(CanvasBox? box, double largest = 1.6)
    {
        const double above = 16, below = 60;
        var view = CanvasView.Fit(box, canvasSurface.ActualWidth, Math.Max(canvasSurface.ActualHeight - above - below, 80), 48, largest);
        return view with { Y = view.Y - above / view.Scale };
    }

    /// Fit and zoom to a frame glide there in 240 ms; a hand on the canvas stops it where it is.
    private void CanvasGlideTo(CanvasView to)
    {
        var from = canvasView;
        canvasGlide.Start(240, progress =>
        {
            canvasView = from.Toward(to, progress, canvasSurface.ActualWidth, canvasSurface.ActualHeight);
            CanvasApplyView();
        });
    }

    /// A pan or a zoom by hand: at once, and any glide ends.
    private void CanvasLook(CanvasView view)
    {
        canvasGlide.Stop();
        canvasView = view;
        CanvasApplyView();
    }

    private void CanvasZoom(double factor)
    {
        if (canvasBoard is not null) CanvasLook(canvasView.ZoomedAt(canvasSurface.ActualWidth / 2, canvasSurface.ActualHeight / 2, factor));
    }

    /// Moves the one transform every element is under, and builds elements only when the view has
    /// left the part that has them, shows another level of detail, or the page was read again.
    private void CanvasApplyView(bool again = false)
    {
        if (canvasBoard is null) return;
        if (canvasBoard.Id.Length > 0) canvasViews[canvasBoard.Id] = canvasView;
        var zoomed = canvasTransform.ScaleX != canvasView.Scale;
        canvasTransform.ScaleX = canvasTransform.ScaleY = canvasView.Scale;
        canvasTransform.TranslateX = -canvasView.X * canvasView.Scale;
        canvasTransform.TranslateY = -canvasView.Y * canvasView.Scale;
        CanvasDrawDots();
        CanvasPlaceText();
        if (zoomed || again)
        {
            canvasZoomText.Text = CanvasZoomLabel();
            // Names, the selection's frames, and its handles keep their size on the page at any zoom.
            foreach (var shown in canvasShown.Values) CanvasPlaceName(shown);
            CanvasShowSelection();
            canvasZoomRests.Stop();
            canvasZoomRests.Start();
        }
        else CanvasPlaceBar();
        var width = canvasSurface.ActualWidth;
        var height = canvasSurface.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var view = canvasView.Shown(width, height);
        var detail = CanvasPlan.Detail(canvasView.Scale);
        if (detail != canvasDetail)
        {
            canvasDetail = detail;
            CanvasForget();
        }
        if (!again && canvasRealized is { } has && has.X <= view.X && has.Y <= view.Y && has.Right >= view.Right && has.Bottom >= view.Bottom) return;
        // Half a page more on every side, so a short pan stays inside it.
        var box = view.Grown(Math.Max(view.Width, view.Height) / 2);
        canvasRealized = box;
        CanvasRealize(canvasBoard, box);
    }

    /// The dots under the page, one every 20 units: rows of dashed lines as one path, one pixel at any
    /// zoom. They fade out below half size, and a pan only moves them.
    private void CanvasDrawDots()
    {
        var gap = 20 * canvasView.Scale;
        canvasDots.Opacity = Math.Clamp((canvasView.Scale - 0.35) / 0.15, 0, 1);
        if (canvasDots.Opacity <= 0) return;
        var (width, height) = (canvasSurface.ActualWidth, canvasSurface.ActualHeight);
        var key = $"{gap:F3}|{width}|{height}";
        if (key != canvasDotsKey)
        {
            canvasDotsKey = key;
            var rows = new GeometryGroup();
            for (var y = 0.0; y <= height + gap; y += gap)
                rows.Children.Add(new LineGeometry { StartPoint = new Point(0, y + 0.5), EndPoint = new Point(width + gap, y + 0.5) });
            canvasDots.Data = rows;
            canvasDots.Stroke = Ui.StrongLine;
            canvasDots.StrokeDashArray = new DoubleCollection { 1, gap - 1 };
        }
        // Whole pixels, or the dots shimmer while they move.
        double Offset(double at) => Math.Round(-(at * canvasView.Scale % gap + gap) % gap);
        canvasDots.Translation = new System.Numerics.Vector3((float)Offset(canvasView.X), (float)Offset(canvasView.Y), 0);
    }

    private void CanvasRealize(CanvasBoard board, CanvasBox box)
    {
        var wanted = CanvasPlan.InView(board.Nodes, box);
        var keep = new HashSet<string>(wanted.Count, StringComparer.Ordinal);
        foreach (var node in wanted) keep.Add(node.Id);
        // What is held stays, wherever the drag has taken it.
        if (canvasDrag is { Kind: CanvasDragKind.Move } held) keep.UnionWith(held.Ids);
        foreach (var (id, shown) in canvasShown.ToList())
        {
            if (keep.Contains(id) && canvasById.TryGetValue(id, out var now) && shown.Facts == CanvasFacts(now))
            {
                if (CanvasPlan.Same(shown.Node, now)) continue;
                // Only somewhere else: the element goes there, with the picture it has.
                if (CanvasPlan.Same(shown.Node with { X = now.X, Y = now.Y }, now))
                {
                    var (dx, dy) = ((float)(shown.Node.X - now.X), (float)(shown.Node.Y - now.Y));
                    shown.Node = now;
                    CanvasPlace(shown);
                    if (!canvasGoesBack) continue;
                    Motion.Settle(shown.Element, dx, dy, 160);
                    if (shown.Name is not null) Motion.Settle(shown.Name, dx, dy, 160);
                    continue;
                }
            }
            CanvasDropNode(shown);
            canvasShown.Remove(id);
        }
        foreach (var node in wanted)
        {
            if (canvasShown.ContainsKey(node.Id)) continue;
            var shown = CanvasDrawNode(node);
            // Groups lie under the arrows, the outer under the inner; every other node over them.
            Canvas.SetZIndex(shown.Element, node.Kind == "group" ? CanvasPlan.Depth(node, canvasById) : 200);
            canvasWorld.Children.Add(shown.Element);
            if (shown.Name is not null)
            {
                Canvas.SetZIndex(shown.Name, 250);
                canvasWorld.Children.Add(shown.Name);
            }
            CanvasPlace(shown);
            canvasShown[node.Id] = shown;
            if (canvasArriving.Remove(node.Id)) Motion.Arrive(shown.Element);
        }
        // What an arrow says about a node changes without the node: every name is told again.
        foreach (var shown in canvasShown.Values) CanvasName(shown);
        CanvasDragSoFar();
        CanvasDrawEdges();
        CanvasPictures();
        CanvasShowSelection();
    }

    private void CanvasName(CanvasDrawn shown) =>
        AutomationProperties.SetName(shown.Element, CanvasPlan.Reads(shown.Node, canvasById, canvasJoined));

    private void CanvasPlace(CanvasDrawn shown)
    {
        Canvas.SetLeft(shown.Element, shown.Node.X);
        Canvas.SetTop(shown.Element, shown.Node.Y);
        CanvasPlaceName(shown);
    }

    private const double CanvasNameHeight = 22;

    /// A frame's name sits on its top edge at the size it has at 100 %, as wide as the frame is on screen.
    private void CanvasPlaceName(CanvasDrawn shown)
    {
        if (shown.Name is not { } name || shown.NameScale is not { } scale) return;
        var pixel = 1 / canvasView.Scale;
        scale.ScaleX = scale.ScaleY = pixel;
        name.Width = Math.Max(shown.Node.Width * canvasView.Scale, 72);
        Canvas.SetLeft(name, shown.Node.X);
        // It is scaled from its bottom left corner.
        Canvas.SetTop(name, shown.Node.Y - CanvasNameHeight);
    }

    /// All arrows in view: the ones of what is chosen or held in a layer of their own, which alone
    /// is drawn again while a drag lasts, and the rest.
    private void CanvasDrawEdges()
    {
        if (canvasBoard is null) return;
        var live = CanvasLive();
        canvasLiveKey = string.Join(' ', live.Order(StringComparer.Ordinal));
        CanvasDrawEdges(canvasEdgeLayer, edge => !live.Contains(edge.From) && !live.Contains(edge.To));
        CanvasDrawLiveEdges();
    }

    private IReadOnlySet<string> CanvasLive() => canvasDrag switch
    {
        { Moved: true, Kind: CanvasDragKind.Move } drag => drag.Ids,
        { Moved: true, Kind: CanvasDragKind.Resize } drag => new HashSet<string> { drag.NodeId },
        _ => CanvasEdit.Selection,
    };

    private void CanvasDrawLiveEdges()
    {
        var live = CanvasLive();
        CanvasDrawEdges(canvasLiveEdgeLayer, edge => live.Contains(edge.From) || live.Contains(edge.To), Ui.Accent);
    }

    /// Arrows as one path a color and a label each: a few elements however many there are.
    private void CanvasDrawEdges(Canvas layer, Func<CanvasEdge, bool> which, Brush? chosen = null)
    {
        layer.Children.Clear();
        if (canvasBoard is not { } board || canvasRealized is not { } box) return;
        var lines = new Dictionary<string, PathGeometry>(StringComparer.Ordinal);
        static Point At(CanvasPoint point) => new(point.X, point.Y);
        foreach (var edge in board.Edges)
        {
            if (!which(edge) || !canvasById.TryGetValue(edge.From, out var from) || !canvasById.TryGetValue(edge.To, out var to)) continue;
            var (start, end) = (CanvasBoxNow(from), CanvasBoxNow(to));
            var route = CanvasPlan.Route(edge, start, end);
            if (!CanvasPlan.Around(route).Touches(box)) continue;
            // An arrow touching what is chosen is in the accent, unless it has a color of its own.
            var ink = edge.Color.Length == 0 && chosen is not null && (CanvasEdit.Selection.Contains(edge.From) || CanvasEdit.Selection.Contains(edge.To)) ? "*" : edge.Color;
            if (!lines.TryGetValue(ink, out var paths)) lines[ink] = paths = new PathGeometry();
            var line = new PathFigure { StartPoint = At(route[0]), IsClosed = false, IsFilled = false };
            var (leaves, arrives) = (route[1], route[^2]);
            if (edge.Line == "elbow")
            {
                for (var index = 1; index < route.Count; index++) line.Segments.Add(new LineSegment { Point = At(route[index]) });
            }
            else
            {
                var curve = CanvasPlan.Curve(edge, start, end);
                line.Segments.Add(new BezierSegment { Point1 = At(curve.C1), Point2 = At(curve.C2), Point3 = At(curve.B) });
                (leaves, arrives) = (curve.C1, curve.C2);
            }
            paths.Figures.Add(line);
            if (canvasDetail != CanvasDetail.Boxes)
            {
                void End(string kind, CanvasPoint before, CanvasPoint tip)
                {
                    if (kind == "arrow") paths.Figures.Add(CanvasHead(before, tip));
                    foreach (var (one, two) in CanvasPlan.Relation(kind, before, tip))
                    {
                        var stroke = new PathFigure { StartPoint = At(one), IsClosed = false, IsFilled = false };
                        stroke.Segments.Add(new LineSegment { Point = At(two) });
                        paths.Figures.Add(stroke);
                    }
                }
                End(edge.ToEnd.Length == 0 ? "arrow" : edge.ToEnd, arrives, route[^1]);
                End(edge.FromEnd, leaves, route[0]);
            }
            if (edge.Label.Length > 0 && canvasDetail == CanvasDetail.Full)
            {
                var middle = CanvasPlan.Middle(route);
                var label = new Border
                {
                    // The ground it lies on, so that the line doesn't cross the words.
                    Background = from.Group.Length > 0 && from.Group == to.Group ? Ui.Raised : Ui.Sunk,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 2),
                    Child = Ui.Text(edge.Label, 12, null, Ui.TextSecondary),
                }.Id($"canvas-edge-label-{edge.Id}", edge.Label);
                // Centered on the arrow's middle, whatever the label's length.
                label.SizeChanged += (_, e) =>
                {
                    Canvas.SetLeft(label, middle.X - e.NewSize.Width / 2);
                    Canvas.SetTop(label, middle.Y - e.NewSize.Height / 2);
                };
                Canvas.SetLeft(label, middle.X);
                Canvas.SetTop(label, middle.Y);
                Canvas.SetZIndex(label, 1);
                layer.Children.Add(label);
            }
        }
        foreach (var (color, paths) in lines)
        {
            var ink = color == "*" ? chosen! : color.Length > 0 ? Ui.Solid(Ui.Token(color)) : Ui.TextTertiary;
            layer.Children.Add(new Path { Data = paths, Stroke = ink, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round });
        }
    }

    private static PathFigure CanvasHead(CanvasPoint before, CanvasPoint tip)
    {
        var corners = CanvasPlan.Head(before, tip);
        var head = new PathFigure { StartPoint = new Point(corners[1].X, corners[1].Y), IsClosed = false, IsFilled = false };
        head.Segments.Add(new LineSegment { Point = new Point(corners[0].X, corners[0].Y) });
        head.Segments.Add(new LineSegment { Point = new Point(corners[2].X, corners[2].Y) });
        return head;
    }

    // MARK: Nodes

    /// The page's own solid color under a node, so an arrow behind a node doesn't show through it.
    private static Color CanvasBase() => Theme.Raised.Color;

    private static Color CanvasMix(Color under, Color over, double amount) => Theme.Mix(under, over, amount);

    /// A node's fill and outline: a raised box with a clear edge. Its own color is the edge's, and with
    /// `fill` a light tint of the box (a note is paper).
    private static (Brush Fill, Brush Stroke) CanvasColors(string color, double fill = 0)
    {
        if (color.Length == 0) return (Ui.Raised, Ui.StrongLine);
        var own = Ui.Token(color);
        return (fill > 0 ? Ui.Solid(CanvasMix(CanvasBase(), own, fill)) : Ui.Raised, Ui.Solid(own));
    }

    private CanvasDrawn CanvasDrawNode(CanvasNode node)
    {
        Image? picture = null;
        var element = node.Kind switch
        {
            "group" => CanvasGroup(node),
            "table" => CanvasTable(node),
            "image" => CanvasImage(node, out picture),
            "prototype" => CanvasPrototype(node, out picture),
            "task" => CanvasTask(node),
            "text" => CanvasText(node),
            _ => CanvasShape(node),
        };
        element.Width = node.Width;
        element.Height = node.Height;
        element.IsHitTestVisible = false;
        var drawn = new CanvasDrawn { Node = node, Element = element.Id($"{(node.IsFrame ? "design-frame" : "canvas-node")}-{node.Id}"), Picture = picture, Facts = CanvasFacts(node) };
        if (!node.IsFrame) return drawn;
        drawn.NameScale = new ScaleTransform();
        drawn.Name = CanvasFrameName(node, drawn);
        drawn.Name.Height = CanvasNameHeight;
        drawn.Name.RenderTransformOrigin = new Point(0, 1);
        drawn.Name.RenderTransform = drawn.NameScale;
        return drawn;
    }

    private static Ellipse CanvasDot(Brush ink) => new() { Width = 6, Height = 6, Fill = ink, VerticalAlignment = VerticalAlignment.Center };

    private string CanvasFacts(CanvasNode node) => node.IsDiagram && canvasBoard is { } board ? CanvasPlan.DiagramFacts(node, board.Nodes) : "";

    /// The line above a frame: its icon and name, then a prototype's version and state, or what kind of diagram it is.
    private FrameworkElement CanvasFrameName(CanvasNode node, CanvasDrawn drawn)
    {
        var name = Ui.Small(node.Says.Length > 0 ? node.Says : node.KindName, Ui.TextSecondary);
        name.FontWeight = FontWeights.SemiBold;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var icon = Ui.Icon(node.Kind == "prototype" ? LineIcon.Prototypes : LineIcon.Canvas, 14, Ui.TextSecondary).Margin(0, 0, 7, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        drawn.Choose = chosen => name.Foreground = icon.Stroke = chosen ? Ui.AccentText : Ui.TextSecondary;
        drawn.Choose(CanvasEdit.Selection.Contains(node.Id));
        FrameworkElement? facts = null;
        if (node.IsDiagram) facts = Ui.Small(drawn.Facts).Margin(7, 0, 0, 0);
        else if (!node.Missing)
        {
            var ink = node.Status switch { "approved" => Ui.Done, "review" => Ui.InProgress, _ => Ui.TextTertiary };
            var state = Ui.Small(node.Archived ? $"{node.StateTitle}, archived" : node.StateTitle, ink);
            if (node.Status != "draft") state.FontWeight = FontWeights.SemiBold;
            facts = Ui.Row(7, Ui.Small($"Version {node.Version}"), Ui.Row(5, CanvasDot(ink), state)).Margin(7, 0, 0, 0);
        }
        var line = Ui.Columns("auto,auto,auto,*", icon, name, facts);
        // The name gives way to the facts, but over a narrow frame it stands alone.
        facts?.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var needs = facts?.DesiredSize.Width ?? 0;
        void Fit(double width)
        {
            var room = width - 21;
            var fits = room - needs >= 90;
            if (facts is not null) facts.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
            line.ColumnDefinitions[1].MaxWidth = Math.Max(24, fits ? room - needs : room);
        }
        Fit(node.Width);
        line.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        line.IsHitTestVisible = false;
        line.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetAccessibilityView(line, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return line;
    }

    /// The words in a shape: its first line as the title, the rest under it, none when zoomed far out.
    private FrameworkElement? CanvasWords(string text)
    {
        if (canvasDetail == CanvasDetail.Boxes || text.Length == 0) return null;
        var parts = text.Split('\n', 2);
        var words = Ui.Column(1);
        void Line(string line, double size, Brush ink, FontWeight? weight)
        {
            var block = Ui.Text(line, size, weight, ink, wrap: true);
            block.TextAlignment = TextAlignment.Center;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            words.Children.Add(block);
        }
        Line(parts[0].Trim(), 13, Ui.TextPrimary, FontWeights.SemiBold);
        if (parts.Length > 1 && parts[1].Trim() is { Length: > 0 } more) Line(more, 12, Ui.TextTertiary, null);
        words.VerticalAlignment = VerticalAlignment.Center;
        return words;
    }

    private FrameworkElement CanvasShape(CanvasNode node)
    {
        var (fill, stroke) = CanvasColors(node.Color);
        var words = CanvasWords(node.Text);
        if (node.Shape is "ellipse" or "diamond")
        {
            var grid = new Grid();
            Shape outline = node.Shape == "ellipse"
                ? new Ellipse()
                : new Polygon
                {
                    Points = new PointCollection { new Point(node.Width / 2, 0), new Point(node.Width, node.Height / 2), new Point(node.Width / 2, node.Height), new Point(0, node.Height / 2) },
                };
            outline.Fill = fill;
            outline.Stroke = stroke;
            outline.StrokeThickness = 1.5;
            outline.StrokeLineJoin = PenLineJoin.Round;
            grid.Children.Add(outline);
            // The words keep to the middle, where both shapes are widest.
            if (words is not null) grid.Children.Add(words.Margin(node.Width * 0.16, node.Height * 0.16, node.Width * 0.16, node.Height * 0.16));
            return grid;
        }
        return new Border
        {
            Background = fill,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(node.Shape == "rounded" ? Math.Min(node.Height / 2, 32) : 8),
            Padding = new Thickness(10, 4, 10, 4),
            Child = words,
        };
    }

    private FrameworkElement CanvasText(CanvasNode node)
    {
        var box = new Border { Padding = new Thickness(4) };
        if (node.Color.Length > 0)
        {
            // A note: paper in its color.
            var (fill, stroke) = CanvasColors(node.Color, 0.16);
            box.Background = fill;
            box.BorderBrush = stroke;
            box.BorderThickness = new Thickness(1);
            box.CornerRadius = new CornerRadius(8);
            box.Padding = new Thickness(14, 12, 14, 12);
        }
        if (canvasDetail == CanvasDetail.Boxes) return box;
        var lines = CanvasPlan.Lines(node.Text);
        var column = new StackPanel { Spacing = 2 };
        foreach (var (text, heading) in lines)
        {
            var line = Ui.Text(text, heading ? 14 : 13, heading ? FontWeights.SemiBold : null, null, wrap: true);
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            column.Children.Add(line);
        }
        box.Child = column;
        return box;
    }

    /// A table: its name on a head, and a row a line. An entity's rows are a key mark, the column's
    /// name, and its type at the right; any other table's are its cells side by side.
    private FrameworkElement CanvasTable(CanvasNode node)
    {
        var (_, stroke) = CanvasColors(node.Color);
        var table = new Grid();
        table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CanvasPlan.TableHead) });
        table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        // The edge lies over what is in it, so that the last row has its whole height.
        var edge = new Border { BorderBrush = stroke, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(8) };
        Grid.SetRowSpan(edge, 2);
        static TextBlock Cell(string text, int size, FontWeight? weight, Brush ink)
        {
            var cell = Ui.Text(text, size, weight, ink);
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.VerticalAlignment = VerticalAlignment.Center;
            return cell;
        }
        table.Children.Add(new Border
        {
            Background = Ui.Hover,
            BorderBrush = Ui.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Padding = new Thickness(10, 0, 10, 0),
            Child = canvasDetail == CanvasDetail.Boxes ? null : Cell(node.Label, 13, FontWeights.SemiBold, Ui.TextPrimary),
        });
        if (canvasDetail == CanvasDetail.Full)
        {
            var all = CanvasPlan.Rows(node);
            // Shares of one height: 26 px rows rounded one by one to the screen's pixels would run over the table's edge.
            var rows = new Grid { Height = all.Count * CanvasPlan.TableRow, VerticalAlignment = VerticalAlignment.Top };
            var entity = CanvasPlan.IsEntity(all);
            foreach (var (cells, key) in all)
            {
                var row = new Grid { Padding = new Thickness(10, 0, 10, 0), ColumnSpacing = 8 };
                void Add(TextBlock cell, GridLength width)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
                    Grid.SetColumn(cell, row.ColumnDefinitions.Count - 1);
                    row.Children.Add(cell);
                }
                if (entity)
                {
                    var marks = (key ? "PK " : "") + (cells.Count > 2 ? cells[2] : "");
                    Add(Cell(marks.Trim(), 12, FontWeights.SemiBold, key ? Ui.Today : Ui.TextTertiary), new GridLength(22, GridUnitType.Pixel));
                    if (marks.Trim().Length > 2) row.ColumnDefinitions[0].Width = GridLength.Auto;
                    Add(Cell(cells[0], 13, key ? FontWeights.SemiBold : null, Ui.TextPrimary), new GridLength(1, GridUnitType.Star));
                    var type = Cell(cells.Count > 1 ? cells[1] : "", 12, null, Ui.TextTertiary);
                    type.FontFamily = Ui.Mono;
                    Add(type, GridLength.Auto);
                }
                else
                {
                    for (var index = 0; index < cells.Count; index++)
                    {
                        // The first cell names the row; the others say what it is.
                        var cell = Cell(cells[index], 12, key ? FontWeights.SemiBold : null, index == 0 ? Ui.TextPrimary : Ui.TextSecondary);
                        if (index > 0 && index == cells.Count - 1) cell.HorizontalAlignment = HorizontalAlignment.Right;
                        Add(cell, new GridLength(1, GridUnitType.Star));
                    }
                }
                rows.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(row, rows.RowDefinitions.Count - 1);
                rows.Children.Add(row);
            }
            Grid.SetRow(rows, 1);
            table.Children.Add(rows);
        }
        table.Children.Add(edge);
        return new Border { Background = Ui.Raised, CornerRadius = new CornerRadius(8), Child = table };
    }

    private static Border CanvasPictureFrame() => new()
    {
        Background = Ui.Raised,
        BorderBrush = Ui.StrongLine,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
    };

    private FrameworkElement CanvasImage(CanvasNode node, out Image? picture)
    {
        var frame = CanvasPictureFrame();
        picture = null;
        if (CanvasPictureFile(node, false) is not null) frame.Child = picture = new Image { Stretch = Stretch.Uniform };
        else if (canvasDetail != CanvasDetail.Boxes)
        {
            var words = Ui.Small(node.Label.Length > 0 ? node.Label : "Picture not found", Ui.TextSecondary);
            words.TextTrimming = TextTrimming.CharacterEllipsis;
            frame.Child = Ui.Column(6, Ui.Icon(LineIcon.Image, 20, Ui.TextTertiary).Center(), words.Center()).Center();
        }
        return frame;
    }

    /// A prototype is a picture of its first screen, never a running page; its name until there is one.
    private FrameworkElement CanvasPrototype(CanvasNode node, out Image? picture)
    {
        var frame = CanvasPictureFrame();
        picture = null;
        if (!node.Missing && CanvasPictureFile(node, false) is not null)
            frame.Child = picture = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        else if (canvasDetail != CanvasDetail.Boxes)
        {
            var words = Ui.Text(node.Missing ? "Prototype not found" : node.Title, 13, null, Ui.TextSecondary);
            words.TextTrimming = TextTrimming.CharacterEllipsis;
            frame.Child = Ui.Column(8, Ui.Icon(LineIcon.Prototypes, 24, Ui.TextTertiary).Center(), words.Center()).Center();
        }
        return frame;
    }

    /// The file a node's picture is in: an image node's own, or what the web view last took of a prototype.
    private string? CanvasPictureFile(CanvasNode node, bool large)
    {
        if (node.Kind == "image")
        {
            var file = canvasBoard is { ImageFolder.Length: > 0 } board && node.Image.Length > 0 ? System.IO.Path.Combine(board.ImageFolder, node.Image) : "";
            return file.Length > 0 && File.Exists(file) ? file : null;
        }
        return PrototypePictures.Kept(shell.Launch, node.PrototypeId, large);
    }

    /// Reads each picture in view at the width it has on screen now, in three steps; one that has it
    /// already, from the same file, is left alone.
    private void CanvasPictures()
    {
        var pixels = canvasView.Scale * (canvasSurface.XamlRoot?.RasterizationScale ?? 1);
        foreach (var shown in canvasShown.Values.ToList())
        {
            var step = PrototypeSite.PictureStep(shown.Node.Width * pixels);
            if (shown.Picture is not { } picture)
            {
                // A prototype that had no picture when it was drawn may have one now.
                if (shown.Node.Kind == "prototype" && !shown.Node.Missing && CanvasPictureFile(shown.Node, false) is not null) CanvasRedraw(shown);
                continue;
            }
            var file = (step > 480 ? CanvasPictureFile(shown.Node, true) : null) ?? CanvasPictureFile(shown.Node, false);
            if (file is null) continue;
            var key = $"{file}|{File.GetLastWriteTimeUtc(file).Ticks}|{step}";
            if (shown.PictureKey == key) continue;
            shown.PictureKey = key;
            _ = PrototypePictures.Load(picture, file, step);
        }
    }

    private void CanvasRedraw(CanvasDrawn shown)
    {
        CanvasDropNode(shown);
        canvasShown.Remove(shown.Node.Id);
        if (canvasRealized is { } box && canvasBoard is { } board) CanvasRealize(board, box);
    }

    private FrameworkElement CanvasTask(CanvasNode node)
    {
        var card = new Border
        {
            Background = Ui.Raised,
            BorderBrush = node.Color.Length > 0 ? Ui.Solid(Ui.Token(node.Color)) : Ui.StrongLine,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
        };
        if (canvasDetail == CanvasDetail.Boxes) return card;
        if (node.Missing)
        {
            card.Child = Ui.Text("Task not found", 13, null, Ui.TextTertiary).Center();
            return card;
        }
        // The live task: its ring, its id, and its title.
        var status = node.Status switch { "todo" => TaskStatus.Todo, "doing" => TaskStatus.Doing, "done" => TaskStatus.Done, _ => TaskStatus.Backlog };
        var title = Ui.Text(node.Title, 13, FontWeights.SemiBold, null, wrap: true);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.MaxLines = node.Height < 80 ? 1 : 2;
        card.Child = Ui.Column(2, Ui.Row(6, Parts.StatusIcon(status, 14), Ui.Small(node.Task, Ui.TextTertiary)), title).Margin(0, 0, 0, 0);
        ((FrameworkElement)card.Child).VerticalAlignment = VerticalAlignment.Center;
        return card;
    }

    private FrameworkElement CanvasGroup(CanvasNode node)
    {
        var own = node.Color.Length > 0 ? Ui.Token(node.Color) : Ui.TextPrimaryColor;
        var full = canvasDetail != CanvasDetail.Boxes;
        // A diagram has its name above it, and says how to start while nothing is in it.
        if (node.IsDiagram)
        {
            FrameworkElement? empty = null;
            if (full && CanvasIsBlank(node.Id))
            {
                var tables = CanvasIsEr(node);
                var first = Ui.Text(tables ? "Press E to add the first table" : "Double click to add the first step", 13, FontWeights.SemiBold, null, wrap: true);
                var other = Ui.Text(tables ? "Or paste a Mermaid erDiagram. Your AI can draw it too." : "Or paste a Mermaid flowchart. Your AI can draw it too.", 12, null, Ui.TextSecondary, wrap: true);
                first.TextAlignment = other.TextAlignment = TextAlignment.Center;
                empty = Ui.Column(4, first, other).Center();
            }
            return new Border
            {
                Background = Ui.Raised,
                BorderBrush = node.Color.Length > 0 ? Ui.Solid(own) : Ui.StrongLine,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(CanvasEdits.Inset),
                Child = empty,
            };
        }
        var label = full && node.Label.Length > 0 ? Ui.Text(node.Label, 12, FontWeights.SemiBold, Ui.TextSecondary) : null;
        if (label is not null)
        {
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Margin = new Thickness(12, 8, 12, 0);
            label.VerticalAlignment = VerticalAlignment.Top;
        }
        return new Border
        {
            Background = Ui.Solid(CanvasMix(CanvasBase(), own, node.Color.Length > 0 ? 0.07 : 0.03)),
            BorderBrush = node.Color.Length > 0 ? Ui.Solid(own) : Ui.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = label,
        };
    }

    // MARK: Pointer and keys

    /// What a press at a point of the page means: a frame while no diagram is open; inside the open
    /// diagram the shape there. The open diagram's own ground is nothing.
    private CanvasNode? CanvasNodeAt(Point screen)
    {
        if (canvasBoard is null) return null;
        var at = canvasView.ToCanvas(screen.X, screen.Y);
        return CanvasPlan.Hit(canvasBoard.Nodes, at.X, at.Y) is { } hit && hit.Id != canvasLevel ? CanvasPlan.At(hit, canvasLevel, canvasById) : null;
    }

    /// The wheel pans (Shift, or a tilted wheel, sideways); with Ctrl it zooms on the pointer, which
    /// is also what a pinch on a touchpad sends.
    /// Ctrl with the wheel over this element is the page's own: Design zooms, the Timeline changes its scale.
    internal bool HasCtrlWheel(object? source)
    {
        for (var at = source as DependencyObject; at is not null; at = VisualTreeHelper.GetParent(at))
            if (at == canvasSurface || at == ganttRoot) return true;
        return false;
    }

    private void CanvasWheel(object sender, PointerRoutedEventArgs e)
    {
        // While a node's text is open the wheel is the text box's.
        if (canvasEditing is not null) return;
        var point = e.GetCurrentPoint(canvasSurface);
        var delta = point.Properties.MouseWheelDelta;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) CanvasLook(canvasView.ZoomedAt(point.Position.X, point.Position.Y, Math.Pow(CanvasView.Step, delta / 120.0)));
        else if (point.Properties.IsHorizontalMouseWheel) CanvasLook(canvasView.Moved(-delta, 0));
        else if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) CanvasLook(canvasView.Moved(delta, 0));
        else CanvasLook(canvasView.Moved(0, delta));
        e.Handled = true;
    }

    private void CanvasKey(object sender, KeyRoutedEventArgs e)
    {
        // Typing in the text box over a node: its keys are its own.
        if (canvasEditing is not null) return;
        if (e.Key == VirtualKey.Space)
        {
            // Held, it makes a drag pan.
            canvasSpaceHeld = true;
            e.Handled = true;
            return;
        }
        if (CanvasEditKey(e.Key))
        {
            CanvasAfterEdit();
            e.Handled = true;
            return;
        }
        // Ctrl with a key is a command of the window (Ctrl+1 is a tab), not the canvas's.
        if (CtrlIsDown()) return;
        const double step = 80;
        switch (e.Key)
        {
            case VirtualKey.Left: CanvasLook(canvasView.Moved(step, 0)); break;
            case VirtualKey.Right: CanvasLook(canvasView.Moved(-step, 0)); break;
            case VirtualKey.Up: CanvasLook(canvasView.Moved(0, step)); break;
            case VirtualKey.Down: CanvasLook(canvasView.Moved(0, -step)); break;
            case VirtualKey.Add or (VirtualKey)187: CanvasZoom(CanvasView.Step); break;
            case VirtualKey.Subtract or (VirtualKey)189: CanvasZoom(1 / CanvasView.Step); break;
            case VirtualKey.Number1 or VirtualKey.NumberPad1 when !MainWindow.ShiftIsDown() && !CanvasTakesLetters(): CanvasZoom(1 / canvasView.Scale); break;
            case VirtualKey.Number1 when MainWindow.ShiftIsDown(): CanvasFit(); break;
            case VirtualKey.Home: CanvasFit(); break;
            case VirtualKey.Application:
                CanvasShowMenu(canvasSelectedId is { } chosen && canvasById.TryGetValue(chosen, out var on)
                    ? CanvasScreen(on.Box.MidX, on.Box.MidY) : new Point(canvasSurface.ActualWidth / 2, canvasSurface.ActualHeight / 2), fromKeyboard: true);
                break;
            case VirtualKey.Tab:
                // Tab goes through the frames in reading order, or through what is in the open diagram;
                // past the last one it leaves the canvas.
                if (canvasBoard is null || CanvasPlan.Next(canvasBoard.Nodes, canvasSelectedId, MainWindow.ShiftIsDown() ? -1 : 1, canvasLevel) is not { } next)
                {
                    canvasSelectedId = null;
                    CanvasShowSelection();
                    return;
                }
                canvasSelectedId = next.Id;
                CanvasBringIntoView(next.Box);
                CanvasShowSelection();
                CanvasShowCommentTarget();
                CanvasSay(CanvasPlan.Reads(next, canvasById, canvasJoined));
                break;
            default: return;
        }
        e.Handled = true;
    }

    private Point CanvasScreen(double x, double y)
    {
        var at = canvasView.ToScreen(x, y);
        return new Point(at.X, at.Y);
    }

    private void CanvasBringIntoView(CanvasBox box)
    {
        var page = canvasView.Shown(canvasSurface.ActualWidth, canvasSurface.ActualHeight);
        if (!(page.X <= box.X && page.Y <= box.Y && page.Right >= box.Right && page.Bottom >= box.Bottom))
            CanvasGlideTo(canvasView.CenteredOn(box, canvasSurface.ActualWidth, canvasSurface.ActualHeight));
    }

    /// Tells a screen reader what the keyboard is on: the canvas itself has the focus throughout.
    private void CanvasSay(string words) => Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(canvasFocus)?.RaiseNotificationEvent(
        Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationKind.ActionCompleted,
        Microsoft.UI.Xaml.Automation.Peers.AutomationNotificationProcessing.ImportantMostRecent, words, "canvas");

    // MARK: Comments

    private void CanvasToggleComments()
    {
        if (canvasRoot is null || Model.OpenCanvasId is null) return;
        canvasCommentsShown = !canvasCommentsShown;
        canvasCommentsPanel.Visibility = canvasCommentsShown ? Visibility.Visible : Visibility.Collapsed;
        designComments.Background = canvasCommentsShown ? Ui.Selected : Ui.Transparent;
        CanvasRenderComments();
        if (canvasCommentsShown) Motion.Reveal(canvasCommentsPanel, 24, 0, 200);
    }

    /// What the next comment is on, in words, and as the core takes it.
    private (string On, CanvasPoint? Spot, string Says) CanvasCommentOn()
    {
        if (canvasCommentSpot is { } spot) return ("", spot, "Comment on the spot you picked");
        if (canvasSelectedId is { } id && canvasById.TryGetValue(id, out var node)) return (id, null, $"Comment on {(node.Says.Trim().Length > 0 ? CanvasPlan.Short(node) : $"this {node.KindName.ToLowerInvariant()}")}");
        return ("", null, "Comment on this page");
    }

    private void CanvasShowCommentTarget() => canvasCommentBox.PlaceholderText = CanvasCommentOn().Says;

    /// The panel's own parts in the colors of the look; its text box and list are kept.
    private void CanvasDressComments()
    {
        canvasCommentsPanel.BorderBrush = Ui.StrongLine;
        canvasCommentsPanel.Background = Ui.Raised;
        canvasCommentsHead.Child = Ui.Columns("*,auto", new Border { Child = Ui.BodyStrong("Comments"), VerticalAlignment = VerticalAlignment.Center }, Ui.IconButton(LineIcon.Close, "Close", CanvasToggleComments).Id("canvas-comments-close", "Close comments")).Margin(16, 8, 8, 8);
        var add = Ui.Button("Add comment", CanvasAddComment).Tip("Add comment (Enter)").Id("canvas-comment-add", "Add comment");
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        canvasCommentsFoot.Child = add.Margin(16, 0, 16, 16);
    }

    private void CanvasAddComment()
    {
        var (on, spot, _) = CanvasCommentOn();
        if (!Model.Canvases.AddComment(canvasCommentBox.Text, on, spot)) return;
        canvasCommentBox.Text = "";
        canvasCommentSpot = null;
    }

    /// The markers on the canvas and the panel's list, from one read of the comments. They are read
    /// only when there is something to show: open comments, or the open panel.
    private void CanvasRenderComments()
    {
        if (canvasBoard is not { } board) return;
        CanvasShowCommentTarget();
        var all = canvasCommentsShown || board.OpenComments > 0 ? Model.Canvases.Comments : Array.Empty<CanvasComment>();

        canvasMarkerLayer.Children.Clear();
        var open = all.Where(comment => !comment.Resolved).ToList();
        foreach (var group in open.Select(comment => (Comment: comment, At: CanvasPlan.Marker(comment, board, canvasById)))
            .Where(pinned => pinned.At is not null).GroupBy(pinned => pinned.At!.Value))
        {
            var count = group.Count();
            var marker = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = Ui.Accent,
                BorderBrush = Ui.Solid(CanvasBase()),
                BorderThickness = new Thickness(1.5),
                Child = Ui.Text(count.ToString(), 11, FontWeights.SemiBold, Ui.OnAccent).Center(),
            }.Id($"canvas-comment-marker-{group.First().Comment.Id}", $"{count} open {(count == 1 ? "comment" : "comments")}: {group.First().Comment.Text}");
            Canvas.SetLeft(marker, group.Key.X - 11);
            Canvas.SetTop(marker, group.Key.Y - 11);
            canvasMarkerLayer.Children.Add(marker);
        }

        if (!canvasCommentsShown) return;
        canvasCommentsList.Children.Clear();
        if (open.Count == 0) canvasCommentsList.Children.Add(Ui.Text("No open comments on this page.", 13, null, Ui.TextTertiary, wrap: true).Margin(8, 0, 8, 0).Id("canvas-comments-empty"));
        foreach (var comment in open) canvasCommentsList.Children.Add(CanvasCommentLine(comment, board));
        var resolved = all.Where(comment => comment.Resolved).ToList();
        if (resolved.Count == 0) return;
        var toggle = Ui.Button(canvasShowResolved ? "Hide resolved" : $"Show {resolved.Count} resolved", () =>
        {
            canvasShowResolved = !canvasShowResolved;
            CanvasRenderComments();
        }, kind: ButtonKind.Quiet).Id("canvas-comments-resolved");
        toggle.HorizontalAlignment = HorizontalAlignment.Left;
        canvasCommentsList.Children.Add(toggle.Margin(-1, 0, 0, 0));
        if (canvasShowResolved) foreach (var comment in resolved) canvasCommentsList.Children.Add(CanvasCommentLine(comment, board));
    }

    /// A comment: what it is on, who wrote it and when, and its words. A click brings what it is on into view.
    private Grid CanvasCommentLine(CanvasComment comment, CanvasBoard board)
    {
        static string Who(string actor) => actor.Length > 0 ? actor : "You";
        var head = Ui.Small($"{CanvasPlan.Place(comment, board, canvasById)}, {Who(comment.Author)}, {Day.Relative(comment.CreatedAt)}", Ui.TextSecondary);
        head.TextTrimming = TextTrimming.CharacterEllipsis;
        var words = Ui.Column(3, head.Margin(0, 0, 64, 0), Ui.Text(comment.Text, 13, null, comment.Resolved ? Ui.TextSecondary : null, wrap: true),
            comment.Reply.Length > 0 ? Ui.Text($"{Who(comment.ResolvedBy)}: {comment.Reply}", 13, null, Ui.TextTertiary, wrap: true) : null);
        var show = Ui.Subtle(words, () => CanvasShowComment(comment)).Id($"canvas-comment-{comment.Id}", $"{(comment.Resolved ? "Resolved comment" : "Comment")} by {Who(comment.Author)}: {comment.Text}");
        var act = comment.Resolved
            ? Ui.Button("Reopen", () => Model.Canvases.Resolve(comment.Id, reopen: true), kind: ButtonKind.Quiet).Id($"canvas-comment-reopen-{comment.Id}", "Reopen comment")
            : Ui.Button("Resolve", () =>
            {
                if (Model.Canvases.Resolve(comment.Id)) Model.Happened("canvas-comment-resolved", "Comment resolved", () => Model.Canvases.Resolve(comment.Id, reopen: true));
            }, kind: ButtonKind.Quiet).Id($"canvas-comment-resolve-{comment.Id}", "Resolve comment");
        act.Height = 24;
        act.Padding = new Thickness(8, 0, 8, 0);
        act.HorizontalAlignment = HorizontalAlignment.Right;
        act.VerticalAlignment = VerticalAlignment.Top;
        return new Grid { Children = { show, act.Margin(0, 2, 0, 0) } };
    }

    /// Brings what a comment is on to the middle of the page, and chooses it; one on the page shows all of it.
    private void CanvasShowComment(CanvasComment comment)
    {
        if (canvasBoard is not { } board) return;
        var on = canvasById.GetValueOrDefault(comment.On);
        canvasLevel = on?.Group ?? "";
        canvasSelectedId = on?.Id;
        canvasCommentSpot = null;
        if (on is not null) CanvasGlideTo(canvasView.CenteredOn(on.Box, canvasSurface.ActualWidth, canvasSurface.ActualHeight));
        else if (CanvasPlan.Marker(comment, board, canvasById) is { } at) CanvasGlideTo(canvasView.CenteredOn(new CanvasBox(at.X, at.Y, 0, 0), canvasSurface.ActualWidth, canvasSurface.ActualHeight));
        else CanvasFit();
        CanvasShowSelection();
        CanvasShowCommentTarget();
    }
}
