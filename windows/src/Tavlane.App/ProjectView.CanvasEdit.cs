using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Tavlane.Core;
using System.Numerics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.System;
using Windows.UI.Core;

namespace Tavlane.App;

// Editing a design page (OB-44, OB-61): the pointer and the keys of the canvas, its tools, the bar of
// what is chosen, and the text box over a node. What an edit is, and Undo, is `CanvasEditor` in
// Core; what a press lands on is `CanvasEdits`. This file turns a gesture into one of their calls
// and shows the drag while it lasts.
public sealed partial class ProjectView
{
    private enum CanvasDragKind { Pan, Move, Resize, Connect, Reconnect, Marquee, Draw }

    /// What the next press on the canvas makes. Any but Select goes back to it after one use, unless it is held (a double click).
    private enum CanvasTool { Select, Shape, Choice, Text, Arrow, Table }

    /// One press on the canvas, from the button going down to it coming up.
    private sealed class CanvasDragging
    {
        public CanvasDragKind Kind;
        public Point Start;
        public CanvasView View;
        public bool Moved;
        /// A press that didn't move is a click on nothing: it clears the selection.
        public bool Click = true;
        /// Move: the nodes that move, and by how much so far.
        public HashSet<string> Ids = new();
        public double Dx, Dy;
        /// Move: the box around them at the start, the lines they line up with, and the diagram they would join.
        public CanvasBox Around;
        public List<CanvasGuide> Guides = new();
        public string Join = "";
        /// A press on one of several selected nodes selects it alone, unless it becomes a drag.
        public string? PressedId;
        /// Resize and Connect: the node, the side an arrow leaves by, and where the pointer is.
        public string NodeId = "";
        public string Side = "";
        /// Connect: the row of a table a relation is drawn from, or -1.
        public int Row = -1;
        public CanvasPoint At;
        /// Connect: it began on a side's dot or arrow, so a click there adds the next step.
        public bool Next;
        /// Reconnect: the arrow, and whether its start is held. Move: the arrow a shape would go into.
        public string EdgeId = "";
        public bool AtStart;
        /// Resize: the node's box so far. Marquee and Draw: the dragged box.
        public CanvasBox Box;
    }

    private CanvasEditor CanvasEdit => Model.Canvases.Editor;

    /// How far outside a shape the arrows are that add the next step, and how large what takes the pointer is: pixels, whatever the zoom.
    private const double CanvasNextAway = 24, CanvasNextReach = 11;
    /// The side whose arrow the pointer is on: where the next step would go is drawn.
    private string? canvasNextSide;
    /// When a click opened a diagram: a double click that began before it isn't one on what is inside.
    private long canvasEnteredAt;

    /// The one selected node, for what works on one: Tab, a comment, the resize corner.
    private string? canvasSelectedId
    {
        get => CanvasEdit.Selection.Count == 1 ? CanvasEdit.Selection.First() : null;
        set => CanvasEdit.Select(value is null ? Array.Empty<string>() : new[] { value });
    }

    private CanvasDragging? canvasDrag;
    /// The diagram that is open for editing in place, by its group's id; "" while the page's frames are what a press means.
    private string canvasLevel = "";
    private string? canvasHoverId;
    /// The row under the pointer when a table is: its two ends draw a relation.
    private int canvasHoverRow = -1;
    /// Undo and Redo: what goes somewhere else glides there.
    private bool canvasGoesBack;
    private bool canvasSpaceHeld;
    private CanvasTool canvasTool;
    private bool canvasToolHeld;
    /// Where an arrow drawn with the keyboard starts: Enter on one node, then on another.
    private string? canvasArrowFrom;
    private Canvas canvasSelectionLayer = null!;
    // In the page's own space, over the canvas: the text box doesn't scale with the zoom.
    private Canvas canvasOverlay = null!;
    private TextBox canvasTextBox = null!;
    private (string Id, bool Arrow)? canvasEditing;
    private readonly Border canvasTools = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 20) };
    /// Over the tools while one is picked: what to do with it.
    private readonly Border canvasToolTip = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 72), IsHitTestVisible = false };
    private readonly Border canvasZoomBox = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 20, 20) };
    /// Holds what floats over the canvas at a place: the bar of what is chosen, and the pages while a frame is dragged to one.
    private readonly Canvas canvasBars = new();
    private readonly Dictionary<CanvasTool, Button> canvasToolButtons = new();
    private Border? canvasBar;
    private string canvasBarKey = "", canvasBarShown = "";

    private static bool CtrlIsDown() => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
    private static bool AltIsDown() => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);

    private void CanvasSetupEditing()
    {
        canvasSelectionLayer = new Canvas { IsHitTestVisible = false };
        Canvas.SetZIndex(canvasSelectionLayer, 300);
        canvasWorld.Children.Add(canvasSelectionLayer);

        canvasTextBox = new TextBox { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed }.Id("canvas-text-input", "Text");
        // A click elsewhere saves; Esc leaves it as it was; Ctrl+Enter saves (Enter alone on an arrow's one line).
        // Losing the caret is told late: the box may be open again for the next shape by then, and not have it yet.
        var entered = false;
        canvasTextBox.GotFocus += (_, _) => entered = true;
        canvasTextBox.LostFocus += (_, _) =>
        {
            if (entered) CanvasEndText(save: true);
        };
        canvasTextBox.PreviewKeyDown += (_, e) =>
        {
            // In a box Enter saves and Shift+Enter is a new line; Ctrl+Enter goes on with the next box
            // to the right, and Tab with one below. A longer text saves with Ctrl+Enter.
            var box = canvasEditing is { Arrow: false } editing && canvasById.TryGetValue(editing.Id, out var node) && node.Kind == "shape" ? node.Id : null;
            var next = box is not null && ((e.Key == VirtualKey.Enter && CtrlIsDown()) || (e.Key == VirtualKey.Tab && !MainWindow.ShiftIsDown()));
            var saves = next || (e.Key == VirtualKey.Enter && !MainWindow.ShiftIsDown() && (CtrlIsDown() || box is not null || !canvasTextBox.AcceptsReturn));
            if (!saves && e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            CanvasEndText(saves);
            entered = false;
            canvasFocus.Focus(FocusState.Programmatic);
            if (!next ) return;
            CanvasAddNext(box!, e.Key == VirtualKey.Tab ? "bottom" : "right");
        };
        canvasOverlay = new Canvas();
        canvasOverlay.Children.Add(canvasTextBox);
        canvasSurface.Children.Add(canvasOverlay);

        canvasTools.Id("canvas-tools", "Tools");
        canvasZoomBox.Id("canvas-zoom", "Zoom");
        canvasDropWait.Tick += (_, _) => CanvasOpenDropMenu();
        Cursors.Watch(canvasTools);
        Cursors.Watch(canvasZoomBox);
        Cursors.Watch(canvasBars);
        CanvasBuildTools();
    }

    // MARK: The tools

    /// The tool bar, the zoom, and the empty page's words, built again when the theme changes: they hold its colors.
    private void CanvasBuildTools()
    {
        canvasToolButtons.Clear();
        Button Tool(CanvasTool tool, LineIcon icon, string name, string key)
        {
            var button = CanvasToolButton(icon, $"{name} ({key})", () => CanvasPickTool(tool)).Id($"canvas-tool-{name.ToLowerInvariant()}", name);
            button.DoubleTapped += (_, _) => CanvasPickTool(tool, held: true);
            return canvasToolButtons[tool] = button;
        }
        var add = Ui.Button("Add", () => { }, kind: ButtonKind.Quiet, icon: LineIcon.Plus).Id("design-add", "Add");
        add.Height = 34;
        add.Foreground = Ui.TextPrimary;
        add.Click += (_, _) => CanvasShowAddMenu(add);
        canvasTools.Child = Ui.Popover(Ui.Row(2,
            Tool(CanvasTool.Select, LineIcon.Pointer, "Select", "V"),
            Tool(CanvasTool.Shape, LineIcon.Rectangle, "Step", "R").Id("canvas-tool-shape", "Step"),
            Tool(CanvasTool.Choice, LineIcon.Diamond, "Choice", "D"),
            Tool(CanvasTool.Text, LineIcon.TextTool, "Text", "T"),
            Tool(CanvasTool.Arrow, LineIcon.Arrow, "Arrow", "A"),
            Tool(CanvasTool.Table, LineIcon.Table, "Table", "E"),
            CanvasToolButton(LineIcon.Image, "Image (I)", () => _ = CanvasPickImage()).Id("canvas-tool-image", "Image"),
            new Border { Width = 1, Height = 20, Background = Ui.Line, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center },
            add), 4);

        canvasZoomText = Ui.Text(CanvasZoomLabel(), 12, null, Ui.TextSecondary).Center().Id("canvas-zoom-text");
        var level = Ui.Subtle(canvasZoomText, () => { });
        level.Width = 52;
        level.Height = 28;
        level.Padding = new Thickness(0);
        level.Flyout = Ui.LazyMenu(() =>
        {
            var menu = Ui.Menu(Ui.Item("Fit", CanvasFit, id: "canvas-fit"), Ui.Separator());
            foreach (var percent in new[] { 50, 100, 200 })
                menu.Items.Add(Ui.Item($"{percent}%", () => CanvasGlideTo(canvasView.ZoomedAt(canvasSurface.ActualWidth / 2, canvasSurface.ActualHeight / 2, percent / 100.0 / canvasView.Scale)), id: $"canvas-zoom-{percent}"));
            return menu;
        });
        canvasZoomBox.Child = Ui.Popover(Ui.Row(0,
            Ui.IconButton(LineIcon.Minimize, "Zoom out", () => CanvasZoom(1 / CanvasView.Step), "-").Id("canvas-zoom-out", "Zoom out"),
            level.Tip("Zoom level").Id("canvas-zoom-level", "Zoom level"),
            Ui.IconButton(LineIcon.Plus, "Zoom in", () => CanvasZoom(CanvasView.Step), "+").Id("canvas-zoom-in", "Zoom in")), 3);
        canvasBarKey = "";
        CanvasBuildEmpty();
        CanvasShowTool();
    }

    private static Button CanvasToolButton(LineIcon icon, string tip, Action click)
    {
        var button = Ui.IconButton(icon, tip, click);
        button.Width = button.Height = 34;
        return button;
    }

    private void CanvasPickTool(CanvasTool tool, bool held = false)
    {
        canvasTool = tool;
        canvasToolHeld = held && tool != CanvasTool.Select;
        canvasArrowFrom = null;
        CanvasShowTool();
        // The keys go on with the canvas: Enter puts what was picked in the middle.
        canvasFocus.Focus(FocusState.Programmatic);
        if (tool != CanvasTool.Select)
            CanvasSay(tool == CanvasTool.Arrow ? "Arrow. Choose what it starts from and press Enter." : $"{tool}. Press Enter to add it, or click where it goes.");
    }

    private void CanvasToolUsed()
    {
        canvasArrowFrom = null;
        if (canvasToolHeld) return;
        canvasTool = CanvasTool.Select;
        CanvasShowTool();
    }

    private void CanvasShowTool()
    {
        foreach (var (tool, button) in canvasToolButtons)
        {
            var current = tool == canvasTool;
            button.Background = current ? Ui.Selected : Ui.Transparent;
            AutomationProperties.SetItemStatus(button, current ? canvasToolHeld ? "Current, stays on" : "Current" : "");
        }
        var says = canvasTool switch
        {
            CanvasTool.Shape => "Click where the step goes",
            CanvasTool.Choice => "Click where the choice goes",
            CanvasTool.Text => "Click where the text goes",
            CanvasTool.Table => "Click where the table goes",
            CanvasTool.Arrow => canvasArrowFrom is null ? "Click where the arrow starts" : "Now click where the arrow ends",
            _ => "",
        };
        canvasToolTip.Child = says.Length > 0 ? Ui.Popover(Ui.Small(says, Ui.TextPrimary).Margin(8, 3, 8, 3).Id("canvas-tool-tip")) : null;
    }

    /// The command's Undo and Redo, on an open design page; false when there is no page or no step.
    internal bool CanvasUndo() => CanvasStep(CanvasEdit.UndoName is not null, CanvasEdit.Undo);
    internal bool CanvasRedo() => CanvasStep(CanvasEdit.RedoName is not null, CanvasEdit.Redo);

    private bool CanvasStep(bool can, Func<bool> step)
    {
        if (!can || Model.SelectedProject is null || Model.ProjectTab != ProjectTab.Canvas || Model.ShowsPrototype) return false;
        CanvasGoBack(step);
        return true;
    }

    /// Undo or Redo: what it moves glides back (`CanvasRealize`).
    private void CanvasGoBack(Func<bool> step)
    {
        canvasGoesBack = true;
        step();
        CanvasAfterEdit();
        canvasGoesBack = false;
    }

    /// Runs an edit and shows what the page is after it.
    private void CanvasDo(Func<bool> edit)
    {
        edit();
        CanvasAfterEdit();
    }

    /// After the app's own edit the page is read and drawn at once, not a frame later, so a dropped
    /// node doesn't show at its old place in between.
    private void CanvasAfterEdit()
    {
        CanvasShow(Model.Canvases.Open ?? CanvasNone);
        CanvasShowSelection();
        CanvasShowCommentTarget();
    }

    /// Where a new node of this size goes without a place of its own: the middle of the view, right of
    /// whatever is there already.
    private CanvasPoint CanvasSpot(double width, double height)
    {
        var middle = canvasView.ToCanvas(canvasSurface.ActualWidth / 2, canvasSurface.ActualHeight / 2);
        var box = new CanvasBox(Math.Round(middle.X - width / 2), Math.Round(middle.Y - height / 2), width, height);
        if (canvasLevel.Length > 0 && canvasById.TryGetValue(canvasLevel, out var open))
        {
            var inside = open.Box;
            box = box with
            {
                X = Math.Clamp(box.X, inside.X + CanvasEdits.Inset, Math.Max(inside.X + CanvasEdits.Inset, inside.Right - CanvasEdits.Inset - width)),
                Y = Math.Clamp(box.Y, inside.Y + CanvasEdits.Inset, Math.Max(inside.Y + CanvasEdits.Inset, inside.Bottom - CanvasEdits.Inset - height)),
            };
        }
        var gap = canvasLevel.Length > 0 ? 24 : 80;
        var there = canvasBoard?.Nodes.Where(node => node.Group == canvasLevel).ToList() ?? new();
        while (there.FirstOrDefault(node => node.Box.Grown(8).Touches(box)) is { } taken) box = box with { X = taken.Box.Right + gap };
        return new CanvasPoint(box.X, box.Y);
    }

    /// A new shape, text, table, or note: at a point (its middle), as large as a dragged box, or
    /// where there is room. Over a diagram it goes into it, and the diagram is open from then on.
    private void CanvasPlaceNew(string kind, string shape = "", CanvasPoint? middle = null, CanvasBox? drawn = null)
    {
        var (width, height) = kind switch { "table" => (220.0, 120.0), "text" when shape == "note" => (160.0, 104.0), "text" => (120.0, 32.0), _ => (164.0, shape == "diamond" ? 96.0 : 64.0) };
        var spot = drawn is { } box ? new CanvasPoint(box.X, box.Y) : middle is { } at ? new CanvasPoint(Math.Round(at.X - width / 2), Math.Round(at.Y - height / 2)) : CanvasSpot(width, height);
        var group = canvasLevel.Length > 0 ? canvasLevel
            : shape == "note" || canvasBoard is null ? "" : CanvasEdits.Joining(canvasBoard.Nodes, drawn ?? new CanvasBox(spot.X, spot.Y, width, height), new HashSet<string>());
        var id = CanvasEdit.AddAt(kind, spot.X, spot.Y, shape, group, drawn?.Width, drawn?.Height);
        if (id is not null) canvasLevel = group;
        CanvasAfterEdit();
        if (id is null || !canvasById.TryGetValue(id, out var node)) return;
        CanvasBringIntoView(node.Box);
        CanvasBeginText(id);
    }

    /// The next step of a flow, open for typing.
    private void CanvasAddNext(string from, string side)
    {
        canvasNextSide = null;
        if (CanvasEdit.AddNext(from, side) is not { } made) return;
        CanvasAfterEdit();
        if (canvasById.TryGetValue(made, out var added)) CanvasBringIntoView(added.Box);
        CanvasBeginText(made);
    }

    /// A step in the middle of an arrow, open for typing.
    private void CanvasInsert(string edge)
    {
        if (CanvasEdit.Insert(edge) is not { } made) return;
        CanvasAfterEdit();
        if (canvasById.TryGetValue(made, out var added)) CanvasBringIntoView(added.Box);
        CanvasBeginText(made);
    }

    /// Uses the tool that is picked at a point, or on a dragged box.
    private void CanvasUseTool(CanvasPoint? at, CanvasBox? drawn = null)
    {
        var tool = canvasTool;
        // With the keyboard, into the diagram that is chosen.
        if (at is null && drawn is null && canvasLevel.Length == 0 && canvasSelectedId is { } chosen && canvasById.TryGetValue(chosen, out var frame) && frame.IsDiagram) canvasLevel = chosen;
        CanvasToolUsed();
        CanvasPlaceNew(tool switch { CanvasTool.Table => "table", CanvasTool.Text => "text", _ => "shape" }, tool == CanvasTool.Choice ? "diamond" : "", at, drawn);
    }

    /// Image (I): a picked picture as a frame. A test run names the file in APP_PICK_FILE.
    private async Task CanvasPickImage()
    {
        try
        {
            // The core checks that it is an image, and keeps one copy however often it is used.
            if (await TaskAttachments.PickFile(shell) is { } path) CanvasTakeFiles(new[] { path }, null);
        }
        catch (Exception error)
        {
            Model.ErrorMessage = error.Message;
        }
    }

    /// Ctrl+V: what was cut on another page comes here; files, a picture, a web page's HTML, and
    /// Mermaid text become what they are; other text is a note.
    private async Task CanvasPaste(CanvasPoint? at = null)
    {
        try
        {
            if (CanvasEdit.HasCut)
            {
                CanvasDo(() => CanvasEdit.PasteCut(at ?? CanvasSpot(480, 300)));
                return;
            }
            var clipboard = Clipboard.GetContent();
            if (clipboard.Contains(StandardDataFormats.StorageItems))
            {
                CanvasTakeFiles((await clipboard.GetStorageItemsAsync()).Select(item => item.Path), at);
            }
            else if (clipboard.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await clipboard.GetBitmapAsync();
                using var source = await reference.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(source);
                using var bitmap = await decoder.GetSoftwareBitmapAsync();
                // The core takes a picture as a file: this one lives until it has its copy.
                var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"tavlane-paste-{Guid.NewGuid():N}.png");
                try
                {
                    using (var stream = System.IO.File.Create(file))
                    using (var output = stream.AsRandomAccessStream())
                    {
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                        encoder.SetSoftwareBitmap(bitmap);
                        await encoder.FlushAsync();
                    }
                    CanvasTakeFiles(new[] { file }, at);
                }
                finally
                {
                    System.IO.File.Delete(file);
                }
            }
            else if (clipboard.Contains(StandardDataFormats.Text)) CanvasTakeText(await clipboard.GetTextAsync(), at);
        }
        catch (Exception error)
        {
            Model.ErrorMessage = error.Message;
        }
    }

    private void CanvasTakeText(string given, CanvasPoint? at)
    {
        var text = given.Trim();
        if (text.Length == 0) return;
        if (CanvasEdits.IsHtml(text))
        {
            CanvasNewPrototype(CanvasTitleOf(text), new[] { new ProjectStore.PrototypeSource("index.html", Text: text) }, null, at);
            return;
        }
        if (CanvasEdit.IsMermaid(text))
        {
            // Into the diagram that is open or chosen, while it is empty; else as a diagram of its own.
            var into = canvasLevel.Length > 0 ? canvasLevel : canvasSelectedId;
            var empty = into is not null && canvasById.TryGetValue(into, out var group) && group.Kind == "group" && canvasBoard?.Nodes.Any(node => node.Group == into) == false;
            canvasLevel = "";
            CanvasEdit.AddMermaid(text, empty ? into : null);
        }
        else
        {
            var spot = at ?? CanvasSpot(320, 160);
            var node = new Dictionary<string, object?> { ["type"] = "text", ["text"] = text, ["x"] = CanvasEdits.Whole(spot.X), ["y"] = CanvasEdits.Whole(spot.Y) };
            if (canvasLevel.Length > 0) node["group"] = canvasLevel;
            else node["color"] = "yellow";
            CanvasEdit.Add("Paste", node);
            if (CanvasEdits.IsUnreadMermaid(text))
            {
                Model.Toasts.Show(new Toast { Id = "canvas-mermaid-unread", Look = ToastLook.Error, Title = "This kind of Mermaid text is not supported yet", Text = "The text is kept in a note. Flowcharts and ER diagrams can be drawn." });
            }
        }
        CanvasAfterEdit();
        if (CanvasPlan.Bounds(CanvasEdit.Selected()) is { } there) CanvasBringIntoView(there);
    }

    // MARK: The text box

    /// Typing with a shape chosen writes over its text, from the first letter on.
    private void CanvasTyped(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox || char.IsControl(e.Character) || char.IsWhiteSpace(e.Character) || CtrlIsDown() || AltIsDown()) return;
        if (canvasEditing is not null)
        {
            // Typed before the box had the caret.
            canvasTextBox.Text += e.Character;
            canvasTextBox.SelectionStart = canvasTextBox.Text.Length;
        }
        // These zoom, and Shift+1 fits.
        else if (e.Character is '+' or '-' or '=' or '_' or '!' || !CanvasTakesLetters()) return;
        else CanvasBeginText(canvasSelectedId!, e.Character.ToString());
        e.Handled = true;
    }

    /// Whether a letter is text: one shape or note is chosen. Else a letter picks a tool.
    private bool CanvasTakesLetters() =>
        canvasTool == CanvasTool.Select && canvasSelectedId is { } id && canvasById.TryGetValue(id, out var node) && node.Kind is "shape" or "text";

    private void CanvasBeginText(string id, string? typed = null)
    {
        if (!canvasById.TryGetValue(id, out var node) || CanvasEdits.Text(node) is not { } text) return;
        CanvasOpenText((id, false), text, node.IsDiagram ? null : typed);
        if (node.Kind == "text") canvasTextBox.PlaceholderText = "Write here";
        if (node.Kind == "table")
        {
            canvasTextBox.PlaceholderText = "orders\nid uuid pk";
            CanvasSay("The table's name, then a line for each column: name, type, and pk or fk.");
        }
    }

    /// Where the open text box belongs: over its node, over a diagram's name, or on an arrow's middle.
    /// It goes along while the view glides to a new shape.
    private void CanvasPlaceText()
    {
        if (canvasEditing is not { } editing) return;
        var (x, y, width, height) = (0.0, 0.0, 180.0, 36.0);
        if (editing.Arrow)
        {
            if (canvasBoard?.Edges.FirstOrDefault(edge => edge.Id == editing.Id) is not { } edge
                || !canvasById.TryGetValue(edge.From, out var from) || !canvasById.TryGetValue(edge.To, out var to)) return;
            var middle = CanvasPlan.Middle(CanvasPlan.Route(edge, from.Box, to.Box));
            var at = canvasView.ToScreen(middle.X, middle.Y);
            (x, y) = (at.X - 90, at.Y - 18);
        }
        else
        {
            if (!canvasById.TryGetValue(editing.Id, out var node)) return;
            var at = canvasView.ToScreen(node.X, node.Y);
            (x, y, width, height) = node.IsDiagram ? (at.X, at.Y - 34, 220, 32) : (at.X, at.Y,
                Math.Max(node.Width * canvasView.Scale, node.Kind == "table" ? 260 : 220), Math.Max(node.Height * canvasView.Scale, node.Kind == "table" ? 140 : 64));
        }
        width = Math.Min(width, Math.Max(canvasSurface.ActualWidth - 16, 120));
        canvasTextBox.Width = width;
        canvasTextBox.MinHeight = height;
        canvasTextBox.MaxHeight = Math.Max(height, 320);
        Canvas.SetLeft(canvasTextBox, Math.Clamp(x, 8, Math.Max(8, canvasSurface.ActualWidth - width - 8)));
        Canvas.SetTop(canvasTextBox, Math.Clamp(y, 8, Math.Max(8, canvasSurface.ActualHeight - height - 8)));
    }

    private void CanvasBeginLabel(CanvasEdge edge)
    {
        if (canvasById.ContainsKey(edge.From) && canvasById.ContainsKey(edge.To)) CanvasOpenText((edge.Id, true), edge.Label);
    }

    private void CanvasOpenText((string Id, bool Arrow) what, string text, string? typed = null)
    {
        CanvasEndText(save: true);
        canvasEditing = what;
        // An arrow's label and a diagram's name are one line.
        canvasTextBox.AcceptsReturn = !what.Arrow && canvasById.GetValueOrDefault(what.Id)?.Kind != "group";
        canvasTextBox.PlaceholderText = what.Arrow ? "Label" : "";
        canvasTextBox.Text = typed ?? text;
        canvasTextBox.SelectionStart = canvasTextBox.Text.Length;
        CanvasPlaceText();
        canvasTextBox.Visibility = Visibility.Visible;
        if (canvasBar is not null) canvasBar.Visibility = Visibility.Collapsed;
        // It takes the caret once it is laid out.
        canvasTextBox.DispatcherQueue.TryEnqueue(() =>
        {
            if (canvasEditing is null) return;
            canvasTextBox.Focus(FocusState.Programmatic);
            if (typed is null) canvasTextBox.SelectAll();
        });
    }

    private void CanvasEndText(bool save)
    {
        if (canvasEditing is not { } editing) return;
        canvasEditing = null;
        var text = canvasTextBox.Text;
        canvasTextBox.Visibility = Visibility.Collapsed;
        if (save)
        {
            if (editing.Arrow)
            {
                CanvasEdit.Select(Array.Empty<string>());
                CanvasEdit.SelectedEdge = editing.Id;
                CanvasEdit.SetEdgeLabel(text);
            }
            else CanvasEdit.SetText(editing.Id, text);
        }
        CanvasAfterEdit();
    }

    // MARK: The pointer

    /// A node's box as it is drawn now: where a drag has it so far.
    private CanvasBox CanvasBoxNow(CanvasNode node)
    {
        if (canvasDrag is not { Moved: true } drag) return node.Box;
        if (drag.Kind == CanvasDragKind.Move && drag.Ids.Contains(node.Id)) return node.Box with { X = node.X + drag.Dx, Y = node.Y + drag.Dy };
        return drag.Kind == CanvasDragKind.Resize && drag.NodeId == node.Id ? drag.Box : node.Box;
    }

    private void CanvasHover(string? id, int row = -1, string? next = null)
    {
        if (canvasHoverId == id && canvasHoverRow == row && canvasNextSide == next) return;
        (canvasHoverId, canvasHoverRow, canvasNextSide) = (id, row, next);
        CanvasShowSelection();
    }

    /// The side a point is on, seen from the middle of a box: where an arrow to it leaves.
    private static string CanvasFacing(CanvasBox box, CanvasPoint at)
    {
        var (dx, dy) = (at.X - box.MidX, at.Y - box.MidY);
        return Math.Abs(dx) * box.Height >= Math.Abs(dy) * box.Width ? dx >= 0 ? "right" : "left" : dy >= 0 ? "bottom" : "top";
    }

    private void CanvasPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(canvasSurface);
        var middle = point.Properties.IsMiddleButtonPressed;
        if ((!point.Properties.IsLeftButtonPressed && !middle) || canvasBoard is not { } board) return;
        // A press in the text box over a node places its caret.
        for (var source = e.OriginalSource as DependencyObject; canvasEditing is not null && source is not null; source = VisualTreeHelper.GetParent(source))
        {
            if (ReferenceEquals(source, canvasTextBox)) return;
        }
        // Takes the focus from the text box, which saves it.
        canvasFocus.Focus(FocusState.Pointer);
        canvasGlide.Stop();
        if (!canvasSurface.CapturePointer(e.Pointer)) return;
        var drag = new CanvasDragging { Start = point.Position, View = canvasView };
        canvasDrag = drag;
        e.Handled = true;
        // The middle button, and any drag while Space is held, pans wherever it is pressed.
        if (middle || canvasSpaceHeld)
        {
            drag.Click = false;
            return;
        }
        var at = canvasView.ToCanvas(point.Position.X, point.Position.Y);
        drag.At = at;
        if (canvasTool is CanvasTool.Shape or CanvasTool.Choice or CanvasTool.Text or CanvasTool.Table)
        {
            drag.Kind = CanvasDragKind.Draw;
            drag.Click = false;
            return;
        }
        var reach = 8 / canvasView.Scale;
        var shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        var editor = CanvasEdit;
        var selected = editor.Selected();
        if (!shift && canvasTool == CanvasTool.Select)
        {
            // The one selected node shows its corner and its handles, the one under the pointer its
            // handles: they win over what lies under them.
            if (selected.Count == 1 && CanvasEdits.Corner(selected[0].Box, at.X, at.Y, reach))
            {
                (drag.Kind, drag.NodeId, drag.Box) = (CanvasDragKind.Resize, selected[0].Id, selected[0].Box);
                return;
            }
            // The ends of the selected arrow go to another shape.
            if (editor.SelectedEdge is { } held && CanvasEnds(held) is { } both)
            {
                foreach (var (start, end) in new[] { (true, both.From), (false, both.To) })
                {
                    if (Math.Abs(end.X - at.X) > reach || Math.Abs(end.Y - at.Y) > reach) continue;
                    (drag.Kind, drag.EdgeId, drag.AtStart, drag.Click) = (CanvasDragKind.Reconnect, held, start, false);
                    return;
                }
            }
            foreach (var one in new[] { selected.Count == 1 ? selected[0] : null, canvasHoverId is { } over ? canvasById.GetValueOrDefault(over) : null })
            {
                if (one is null) continue;
                if (CanvasEdits.HasNext(one) && CanvasEdits.Next(one.Box, at.X, at.Y, CanvasNextAway / canvasView.Scale, CanvasNextReach / canvasView.Scale) is { } on)
                {
                    (drag.Kind, drag.NodeId, drag.Side, drag.Next) = (CanvasDragKind.Connect, one.Id, on, true);
                    return;
                }
                if (CanvasEdits.RowHandle(one, at.X, at.Y, reach) is { } end)
                {
                    (drag.Kind, drag.NodeId, drag.Side, drag.Row) = (CanvasDragKind.Connect, one.Id, end.Side, end.Row);
                    return;
                }
                if (CanvasEdits.Handle(one.Box, at.X, at.Y, reach) is not { } side) continue;
                (drag.Kind, drag.NodeId, drag.Side, drag.Next) = (CanvasDragKind.Connect, one.Id, side, CanvasEdits.HasNext(one));
                return;
            }
        }
        // A press outside the open diagram leaves it.
        if (canvasLevel.Length > 0 && !(canvasById.TryGetValue(canvasLevel, out var open) && open.Box.Holds(at.X, at.Y))) canvasLevel = "";
        var pressed = CanvasNodeAt(point.Position);
        if (canvasTool == CanvasTool.Arrow)
        {
            drag.Click = false;
            if (pressed is not null) (drag.Kind, drag.NodeId) = (CanvasDragKind.Connect, pressed.Id);
        }
        else if (pressed is not null)
        {
            editor.SelectedEdge = null;
            if (shift)
            {
                // Shift+click adds a node to the selection, or takes it out.
                if (!editor.Selection.Remove(pressed.Id)) editor.Selection.Add(pressed.Id);
                drag.Click = false;
            }
            else
            {
                if (editor.Selection.Contains(pressed.Id)) drag.PressedId = pressed.Id;
                else editor.Select(new[] { pressed.Id });
                drag.Kind = CanvasDragKind.Move;
                drag.Ids = CanvasEdits.WithInside(board.Nodes, editor.Selection);
                drag.Around = CanvasPlan.Bounds(editor.Selected()) ?? pressed.Box;
            }
        }
        else if (CanvasEdits.EdgeAt(board, canvasById, at.X, at.Y, 6 / canvasView.Scale) is { } edge)
        {
            editor.Select(Array.Empty<string>());
            editor.SelectedEdge = edge.Id;
            drag.Click = false;
        }
        else drag.Kind = CanvasDragKind.Marquee;
        canvasCommentSpot = null;
        CanvasShowSelection();
        CanvasShowCommentTarget();
    }

    private void CanvasMoved(object sender, PointerRoutedEventArgs e)
    {
        var screen = e.GetCurrentPoint(canvasSurface).Position;
        if (canvasBoard is not { } board) return;
        if (canvasDrag is not { } drag)
        {
            // The handles of the frame under the pointer; they reach a little outside it.
            if (canvasEditing is not null || e.Pointer.PointerDeviceType == PointerDeviceType.Touch) return;
            var over = canvasView.ToCanvas(screen.X, screen.Y);
            // What the selected shape and the one under the pointer show beside them: on the way out to an arrow the shape stays the one.
            var pointed = CanvasNodeAt(screen);
            foreach (var id in new[] { canvasSelectedId, canvasHoverId })
            {
                if (id is null || canvasTool != CanvasTool.Select || !canvasById.TryGetValue(id, out var near) || !CanvasEdits.HasNext(near)) continue;
                if (CanvasEdits.Next(near.Box, over.X, over.Y, CanvasNextAway / canvasView.Scale, CanvasNextReach / canvasView.Scale) is { } side)
                {
                    CanvasHover(id, -1, side);
                    return;
                }
                if (id == canvasHoverId && pointed is null && near.Box.Grown((CanvasNextAway + CanvasNextReach) / canvasView.Scale).Holds(over.X, over.Y))
                {
                    CanvasHover(id);
                    return;
                }
            }
            if (canvasHoverId is { } last && canvasById.TryGetValue(last, out var was)
                && (CanvasEdits.Handle(was.Box, over.X, over.Y, 10 / canvasView.Scale) is not null || CanvasEdits.RowHandle(was, over.X, over.Y, 10 / canvasView.Scale)?.Row == canvasHoverRow)) return;
            CanvasHover(pointed?.Id, pointed is null ? -1 : CanvasEdits.RowAt(pointed, over.Y));
            return;
        }
        var dx = screen.X - drag.Start.X;
        var dy = screen.Y - drag.Start.Y;
        // A press that barely moves is a click, not a drag.
        if (!drag.Moved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
        var begins = !drag.Moved;
        drag.Moved = true;
        var at = canvasView.ToCanvas(screen.X, screen.Y);
        switch (drag.Kind)
        {
            case CanvasDragKind.Pan:
                canvasView = drag.View.Moved(dx, dy);
                CanvasApplyView();
                return;
            case CanvasDragKind.Move:
                CanvasDragTo(board, drag, dx / canvasView.Scale, dy / canvasView.Scale);
                CanvasDragOverPages(drag, e.GetCurrentPoint(canvasBars).Position);
                CanvasDragSoFar();
                break;
            case CanvasDragKind.Resize:
                if (!canvasById.TryGetValue(drag.NodeId, out var node)) return;
                drag.Box = CanvasEdits.Resized(node.Box, at.X, at.Y);
                if (canvasShown.TryGetValue(node.Id, out var sized))
                {
                    sized.Element.Width = drag.Box.Width;
                    sized.Element.Height = drag.Box.Height;
                }
                break;
            case CanvasDragKind.Connect or CanvasDragKind.Reconnect:
                drag.At = at;
                break;
            case CanvasDragKind.Marquee or CanvasDragKind.Draw:
                var start = drag.View.ToCanvas(drag.Start.X, drag.Start.Y);
                drag.Box = new CanvasBox(Math.Min(start.X, at.X), Math.Min(start.Y, at.Y), Math.Abs(at.X - start.X), Math.Abs(at.Y - start.Y));
                break;
        }
        // The arrows follow their nodes: the held ones' alone are drawn again as they go.
        if (drag.Kind is CanvasDragKind.Move or CanvasDragKind.Resize)
        {
            if (begins) CanvasDrawEdges();
            else CanvasDrawLiveEdges();
        }
        CanvasShowSelection();
    }

    /// Where a drag has its nodes: lined up with others when Alt isn't held, and the diagram loose shapes would join.
    private void CanvasDragTo(CanvasBoard board, CanvasDragging drag, double dx, double dy)
    {
        drag.Guides = new();
        var box = drag.Around with { X = drag.Around.X + dx, Y = drag.Around.Y + dy };
        if (!AltIsDown())
        {
            var view = canvasView.Shown(canvasSurface.ActualWidth, canvasSurface.ActualHeight);
            var others = board.Nodes.Where(node => node.Group == canvasLevel && !drag.Ids.Contains(node.Id) && node.Box.Touches(view)).Select(node => node.Box);
            var (byX, byY, guides) = CanvasEdits.Snap(box, others, (canvasLevel.Length > 0 ? 5 : 6) / canvasView.Scale);
            drag.Guides = guides;
            // Inside a diagram what lines up with nothing keeps to steps of 4.
            if (canvasLevel.Length > 0 && !guides.Any(guide => guide.Upright)) byX = Math.Round(box.X / 4) * 4 - box.X;
            if (canvasLevel.Length > 0 && !guides.Any(guide => !guide.Upright)) byY = Math.Round(box.Y / 4) * 4 - box.Y;
            (dx, dy) = (dx + byX, dy + byY);
        }
        (drag.Dx, drag.Dy) = (Math.Round(dx), Math.Round(dy));
        drag.Join = canvasLevel.Length == 0 && CanvasEdit.Selected().All(node => node.Joins)
            ? CanvasEdits.Joining(board.Nodes, drag.Around with { X = drag.Around.X + drag.Dx, Y = drag.Around.Y + drag.Dy }, drag.Ids) : "";
        // One step that no arrow touches yet, held with its middle on an arrow, goes into it.
        drag.EdgeId = "";
        if (drag.Ids.Count == 1 && CanvasEdit.Selected() is [{ Kind: "shape" or "task" } one] && board.Edges.All(edge => edge.From != one.Id && edge.To != one.Id)
            && CanvasEdits.EdgeAt(board, canvasById, one.Box.MidX + drag.Dx, one.Box.MidY + drag.Dy, 14 / canvasView.Scale) is { } into) drag.EdgeId = into.Id;
    }

    /// Where the drawn arrow starts and ends.
    private (CanvasPoint From, CanvasPoint To)? CanvasEnds(string id)
    {
        if (canvasBoard?.Edges.FirstOrDefault(edge => edge.Id == id) is not { } edge
            || !canvasById.TryGetValue(edge.From, out var from) || !canvasById.TryGetValue(edge.To, out var to)) return null;
        var route = CanvasPlan.Route(edge, CanvasBoxNow(from), CanvasBoxNow(to));
        return (route[0], route[^1]);
    }

    /// Moves what is held by its Translation alone: nothing is laid out until it is let go.
    private void CanvasDragSoFar()
    {
        if (canvasDrag is not { Kind: CanvasDragKind.Move, Moved: true } drag) return;
        var by = new Vector3((float)drag.Dx, (float)drag.Dy, 0);
        var faded = canvasDropMenu is null ? 1 : 0.35;
        foreach (var id in drag.Ids)
        {
            if (!canvasShown.TryGetValue(id, out var moving)) continue;
            moving.Element.Translation = by;
            moving.Element.Opacity = faded;
            if (moving.Name is null) continue;
            moving.Name.Translation = by;
            moving.Name.Opacity = faded;
        }
    }

    private void CanvasReleased(object sender, PointerRoutedEventArgs e)
    {
        if (canvasDrag is not { } drag) return;
        var (page, choosing) = (canvasDropPage, canvasDropMenu is not null);
        CanvasEndDrag();
        canvasSurface.ReleasePointerCapture(e.Pointer);
        var editor = CanvasEdit;
        if (!drag.Moved)
        {
            if (drag.Kind == CanvasDragKind.Draw)
            {
                CanvasUseTool(drag.At);
                return;
            }
            if (drag.Next)
            {
                CanvasAddNext(drag.NodeId, drag.Side);
                return;
            }
            // A click on a diagram that is chosen already opens it, at the shape under the pointer.
            if (drag.PressedId is { } frame && canvasTool == CanvasTool.Select && editor.Selection.Count == 1 && canvasById.GetValueOrDefault(frame) is { IsDiagram: true })
            {
                canvasLevel = frame;
                canvasEnteredAt = Environment.TickCount64;
                editor.Select(CanvasNodeAt(drag.Start) is { } inside && inside.Id != frame ? new[] { inside.Id } : Array.Empty<string>());
                CanvasSay("Editing the diagram. The arrows beside a step add the next one. Escape leaves it.");
            }
            else if (drag.PressedId is { } pressed) editor.Select(new[] { pressed });
            else if (drag.Click && drag.Kind == CanvasDragKind.Marquee) editor.Select(Array.Empty<string>());
        }
        else if (canvasBoard is { } board)
        {
            switch (drag.Kind)
            {
                case CanvasDragKind.Pan:
                    return;
                case CanvasDragKind.Draw:
                    CanvasUseTool(null, drag.Box);
                    return;
                case CanvasDragKind.Move when choosing:
                    // Let go over the pages: on one it goes there, beside them it stays.
                    if (page is not null) CanvasMoveTo(page);
                    break;
                case CanvasDragKind.Move when drag.EdgeId.Length > 0 && canvasById.TryGetValue(drag.Ids.First(), out var step):
                    editor.Insert(drag.EdgeId, step.Id, new CanvasPoint(step.X + drag.Dx, step.Y + drag.Dy));
                    break;
                case CanvasDragKind.Reconnect:
                    if (CanvasTargetAt(board, drag.At) is { } goes) editor.Reconnect(drag.EdgeId, drag.AtStart, goes.Id, CanvasSideAt(goes, drag.At));
                    break;
                case CanvasDragKind.Move:
                    var to = drag.Ids.Where(canvasById.ContainsKey).ToDictionary(id => id, id => new CanvasPoint(canvasById[id].X + drag.Dx, canvasById[id].Y + drag.Dy));
                    editor.Move(to, join: drag.Join.Length > 0 ? editor.Selection.Where(to.ContainsKey).ToDictionary(id => id, _ => drag.Join) : null);
                    break;
                case CanvasDragKind.Resize:
                    editor.Resize(drag.NodeId, drag.Box);
                    break;
                case CanvasDragKind.Connect:
                    CanvasDropArrow(board, drag);
                    return;
                case CanvasDragKind.Marquee:
                    var inside = CanvasEdits.Marquee(board.Nodes, drag.Box).ToHashSet();
                    var level = board.Nodes.Where(node => node.Group == canvasLevel && inside.Contains(node.Id)).Select(node => node.Id);
                    editor.Select(e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ? level.Concat(editor.Selection).ToList() : level.ToList());
                    break;
            }
        }
        CanvasAfterEdit();
        // An edit that changed nothing leaves the arrows as the drag drew them.
        if (drag.Moved) CanvasDrawEdges();
    }

    /// What an arrow let go at a point would join.
    private CanvasNode? CanvasTargetAt(CanvasBoard board, CanvasPoint at) =>
        CanvasPlan.Hit(board.Nodes, at.X, at.Y) is { } hit && hit.Id != canvasLevel ? CanvasPlan.At(hit, canvasLevel, canvasById) : null;

    /// The side an arrow is let go on: the dot under the pointer, or none, and then the arrow finds its own.
    private string CanvasSideAt(CanvasNode node, CanvasPoint at) => node.IsFrame ? "" : CanvasEdits.Handle(node.Box, at.X, at.Y, 14 / canvasView.Scale) ?? "";

    /// An arrow let go on a node joins it; on empty space it makes the next one there, open for typing.
    private void CanvasDropArrow(CanvasBoard board, CanvasDragging drag)
    {
        if (!canvasById.TryGetValue(drag.NodeId, out var from)) return;
        if (CanvasTargetAt(board, drag.At) is { } to)
        {
            if (to.Id != from.Id) CanvasEdit.Connect(from.Id, to.Id, drag.Side, drag.Row, CanvasEdits.RowAt(to, drag.At.Y), CanvasSideAt(to, drag.At));
            CanvasToolUsed();
            CanvasAfterEdit();
            return;
        }
        var made = CanvasEdit.ConnectNew(from.Id, drag.Side.Length > 0 ? drag.Side : CanvasFacing(from.Box, drag.At), drag.At, from.Group);
        CanvasToolUsed();
        CanvasAfterEdit();
        if (made is not null) CanvasBeginText(made);
    }

    /// Ends a drag and puts what it moved back where the page has it: the edit, if there is one,
    /// then draws it at its new place.
    private void CanvasEndDrag()
    {
        if (canvasDrag is not { } drag) return;
        canvasDrag = null;
        CanvasCloseDropMenu();
        foreach (var id in drag.Ids.Append(drag.NodeId))
        {
            if (!canvasShown.TryGetValue(id, out var shown)) continue;
            shown.Element.Translation = Vector3.Zero;
            shown.Element.Opacity = 1;
            if (shown.Name is not null)
            {
                shown.Name.Translation = Vector3.Zero;
                shown.Name.Opacity = 1;
            }
            shown.Element.Width = shown.Node.Width;
            shown.Element.Height = shown.Node.Height;
        }
    }

    /// Escape, or the pointer went elsewhere mid-drag (another window took it): nothing is changed.
    private void CanvasCancelDrag()
    {
        if (canvasDrag is not { } drag) return;
        CanvasEndDrag();
        canvasSurface.ReleasePointerCaptures();
        if (drag.Moved) CanvasDrawEdges();
        CanvasShowSelection();
    }

    /// A double-click opens what it is on: a prototype's viewer, a diagram in place, a task in its
    /// panel, a shape's text, an arrow's label. On empty space it adds a text there.
    private void CanvasDoubleTapped(Point screen)
    {
        if (canvasBoard is not { } board || canvasTool != CanvasTool.Select || canvasEditing is not null) return;
        var at = canvasView.ToCanvas(screen.X, screen.Y);
        // The first step, or table, of a diagram with nothing in it.
        var blank = CanvasNodeAt(screen) is { IsDiagram: true } pressed ? pressed : canvasById.GetValueOrDefault(canvasLevel);
        if (blank is not null && blank.Box.Holds(at.X, at.Y) && CanvasIsBlank(blank.Id))
        {
            canvasLevel = blank.Id;
            CanvasPlaceNew(CanvasIsEr(blank) ? "table" : "shape", "", at);
        }
        else if (CanvasNodeAt(screen) is { } node) CanvasOpenNode(node);
        else if (CanvasEdits.EdgeAt(board, canvasById, at.X, at.Y, 6 / canvasView.Scale) is { } edge) CanvasBeginLabel(edge);
        // The first click of the two opened the diagram: nothing is added in its empty part.
        else if (Environment.TickCount64 - canvasEnteredAt < 700) return;
        else CanvasPlaceNew("text", "", at);
    }

    private void CanvasOpenNode(CanvasNode node)
    {
        switch (node.Kind)
        {
            case "prototype":
                // Back returns to this place: the canvas is kept as it is.
                if (Model.Prototypes.FirstOrDefault(one => one.Id == node.PrototypeId) is { } prototype) Model.ShowPrototype(prototype);
                break;
            case "group":
                CanvasEnter(node);
                break;
            case "task":
                if (!node.Missing && Model.Tasks.FirstOrDefault(task => task.Id == node.TaskId) is { } task) Model.Open(task);
                break;
            default:
                CanvasBeginText(node.Id);
                break;
        }
    }

    /// Opens a diagram in place: the view glides to it, and a press means the shapes in it.
    private void CanvasEnter(CanvasNode group)
    {
        canvasLevel = group.Id;
        CanvasEdit.Select(Array.Empty<string>());
        CanvasGlideTo(CanvasViewOf(group.Box));
        CanvasShowSelection();
        CanvasSay($"Editing {(group.Label.Length > 0 ? group.Label : "the diagram")}. Escape leaves it.");
    }

    // MARK: Keys

    /// The keys that edit. True when the key was one of them.
    private bool CanvasEditKey(VirtualKey key)
    {
        if (canvasBoard is not { } board) return false;
        var editor = CanvasEdit;
        var ctrl = CtrlIsDown();
        var shift = MainWindow.ShiftIsDown();
        var has = editor.Selection.Count > 0;
        var step = shift ? 20 : 4;
        // With a shape chosen a letter is its text (`CanvasTyped`), not a tool.
        var tools = !ctrl && !CanvasTakesLetters();
        switch (key)
        {
            case VirtualKey.Z when ctrl && !shift: CanvasGoBack(editor.Undo); return true;
            case VirtualKey.Y when ctrl:
            case VirtualKey.Z when ctrl && shift: CanvasGoBack(editor.Redo); return true;
            case VirtualKey.D when ctrl && !shift: editor.Duplicate(); return true;
            case VirtualKey.G when ctrl && !shift: editor.Group(); return true;
            case VirtualKey.G when ctrl && shift: editor.Ungroup(); return true;
            case VirtualKey.X when ctrl && !shift && has:
                editor.Cut();
                CanvasSay("Cut. Paste it on another page.");
                return true;
            case VirtualKey.A when ctrl && !shift: editor.Select(board.Nodes.Where(node => node.Group == canvasLevel).Select(node => node.Id)); return true;
            case VirtualKey.V when ctrl && !shift: _ = CanvasPaste(); return true;
            case VirtualKey.V when tools: CanvasPickTool(CanvasTool.Select); return true;
            case VirtualKey.R when tools: CanvasPickTool(CanvasTool.Shape); return true;
            case VirtualKey.D when tools: CanvasPickTool(CanvasTool.Choice); return true;
            case VirtualKey.T when tools: CanvasPickTool(CanvasTool.Text); return true;
            case VirtualKey.A when tools: CanvasPickTool(CanvasTool.Arrow); return true;
            case VirtualKey.E when tools: CanvasPickTool(CanvasTool.Table); return true;
            case VirtualKey.I when tools: _ = CanvasPickImage(); return true;
            case VirtualKey.Delete or VirtualKey.Back when !ctrl && (has || editor.SelectedEdge is not null): editor.Delete(); return true;
            // Ctrl with an arrow key adds the next step that way.
            case VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down when ctrl && canvasSelectedId is { } step1 && canvasById.TryGetValue(step1, out var last) && CanvasEdits.HasNext(last):
                CanvasAddNext(step1, key switch { VirtualKey.Left => "left", VirtualKey.Up => "top", VirtualKey.Down => "bottom", _ => "right" });
                return true;
            case VirtualKey.Left when !ctrl && has: editor.Nudge(-step, 0); return true;
            case VirtualKey.Right when !ctrl && has: editor.Nudge(step, 0); return true;
            case VirtualKey.Up when !ctrl && has: editor.Nudge(0, -step); return true;
            case VirtualKey.Down when !ctrl && has: editor.Nudge(0, step); return true;
            // One step out at a time: the drag, the tool, what is chosen, the open diagram.
            case VirtualKey.Escape when canvasDrag is not null: CanvasCancelDrag(); return true;
            case VirtualKey.Escape when canvasTool != CanvasTool.Select: CanvasPickTool(CanvasTool.Select); return true;
            case VirtualKey.Escape when has || editor.SelectedEdge is not null: editor.Select(Array.Empty<string>()); return true;
            case VirtualKey.Escape when canvasLevel.Length > 0:
                var left = canvasLevel;
                canvasLevel = canvasById.TryGetValue(left, out var inner) ? inner.Group : "";
                editor.Select(new[] { left });
                return true;
            case VirtualKey.Enter when !ctrl && canvasTool == CanvasTool.Arrow && canvasSelectedId is { } end:
                if (canvasArrowFrom is not { } from || from == end || !canvasById.ContainsKey(from))
                {
                    canvasArrowFrom = end;
                    CanvasSay("Now choose what it points to and press Enter.");
                    return true;
                }
                editor.Connect(from, end);
                CanvasToolUsed();
                return true;
            case VirtualKey.Enter when !ctrl && canvasTool is not (CanvasTool.Select or CanvasTool.Arrow): CanvasUseTool(null); return true;
            case VirtualKey.F2 when canvasSelectedId is { } named: CanvasBeginText(named); return true;
            case VirtualKey.Enter when !ctrl && canvasSelectedId is { } id && canvasById.TryGetValue(id, out var node): CanvasOpenNode(node); return true;
            case VirtualKey.Enter or VirtualKey.F2 when !ctrl && editor.SelectedEdge is { } edgeId && board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is { } arrow:
                CanvasBeginLabel(arrow);
                return true;
            default: return false;
        }
    }

    // MARK: Selection

    /// The rings around what is chosen and under the pointer, their handles, the selected arrow,
    /// and what a drag is drawing. Sizes are in page pixels whatever the zoom.
    private void CanvasShowSelection()
    {
        canvasSelectionLayer.Children.Clear();
        if (canvasBoard is not { } board) return;
        var pixel = 1 / canvasView.Scale;
        var nodes = CanvasEdit.Selected();
        // What an arrow touches shows on the arrow: they are drawn again when the choice changes.
        if (canvasDrag is not { Moved: true } && canvasLiveKey != string.Join(' ', CanvasLive().Order(StringComparer.Ordinal))) CanvasDrawEdges();
        foreach (var shown in canvasShown.Values)
        {
            shown.Choose?.Invoke(CanvasEdit.Selection.Contains(shown.Node.Id));
        }
        void Place(FrameworkElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvasSelectionLayer.Children.Add(element);
        }
        void Ring(CanvasBox box, Brush ink, double width)
        {
            var around = box.Grown(width * pixel);
            Place(new Border
            {
                Width = around.Width,
                Height = around.Height,
                BorderBrush = ink,
                BorderThickness = new Thickness(width * pixel),
                CornerRadius = new CornerRadius(8 + width * pixel),
            }, around.X, around.Y);
        }
        void Handles(CanvasNode node, CanvasBox box)
        {
            var row = node.Kind == "table" && node.Id == canvasHoverId && canvasDrag is not { Moved: true } ? canvasHoverRow : -1;
            foreach (var side in CanvasEdits.Handles)
            {
                // A table's row under the pointer has its own two.
                var anchor = row >= 0 && side is ("left" or "right") ? CanvasEdits.RowAnchor(node, row, side) : CanvasPlan.Anchor(box, side);
                Place(new Ellipse { Width = 11 * pixel, Height = 11 * pixel, Fill = Ui.Raised, Stroke = Ui.Accent, StrokeThickness = 2 * pixel }, anchor.X - 5.5 * pixel, anchor.Y - 5.5 * pixel);
            }
        }
        // An arrow at each side, a little outside: a click adds the next step there.
        void Next(CanvasNode node, CanvasBox box)
        {
            if (canvasTool != CanvasTool.Select || canvasDrag is { Moved: true } || canvasDetail == CanvasDetail.Boxes || !CanvasEdits.HasNext(node)) return;
            foreach (var side in CanvasEdits.Handles)
            {
                var on = node.Id == canvasHoverId && side == canvasNextSide;
                var at = CanvasEdits.NextAt(box, side, CanvasNextAway * pixel);
                var size = 20 * pixel;
                Place(new Border
                {
                    Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = on ? Ui.Accent : Ui.Raised, BorderBrush = on ? Ui.Accent : Ui.StrongLine, BorderThickness = new Thickness(pixel),
                    Child = new Viewbox
                    {
                        Width = 12 * pixel, Height = 12 * pixel,
                        Child = Ui.Icon(side switch { "left" => LineIcon.ChevronLeft, "top" => LineIcon.ChevronUp, "bottom" => LineIcon.ChevronDown, _ => LineIcon.ChevronRight }, 16, on ? Ui.PageBackground : Ui.TextSecondary),
                    },
                }, at.X - size / 2, at.Y - size / 2);
                if (!on || CanvasEdit.NextBox(node.Id, side) is not { } ghost) continue;
                Place(new Rectangle { Width = ghost.Width, Height = ghost.Height, RadiusX = 8, RadiusY = 8, Stroke = Ui.Accent, StrokeThickness = 1.5 * pixel, StrokeDashArray = new DoubleCollection { 4, 3 }, Opacity = 0.7 }, ghost.X, ghost.Y);
            }
        }
        var dragging = canvasDrag is { Moved: true };
        // The diagram that is open, and the one a held shape would join.
        if (canvasLevel.Length > 0 && canvasById.TryGetValue(canvasLevel, out var open)) Ring(CanvasBoxNow(open), Ui.TextTertiary, 1);
        if (canvasDrag is { Join.Length: > 0 } joining && canvasById.TryGetValue(joining.Join, out var group)) Ring(group.Box, Ui.Accent, 2);
        var hover = dragging || canvasHoverId is null || CanvasEdit.Selection.Contains(canvasHoverId) ? null : canvasById.GetValueOrDefault(canvasHoverId);
        if (hover is not null)
        {
            Ring(hover.Box, Ui.TextTertiary, 1);
            if (canvasTool == CanvasTool.Select) Handles(hover, hover.Box);
            Next(hover, hover.Box);
        }
        foreach (var node in nodes) Ring(CanvasBoxNow(node), Ui.Accent, 2);
        if (nodes.Count == 1 && canvasDrag is not { Moved: true, Kind: CanvasDragKind.Move })
        {
            var box = CanvasBoxNow(nodes[0]);
            Handles(nodes[0], box);
            Next(nodes[0], box);
            // The corner that resizes.
            Place(new Border { Width = 10 * pixel, Height = 10 * pixel, Background = Ui.Accent, BorderBrush = Ui.Raised, BorderThickness = new Thickness(1.5 * pixel), CornerRadius = new CornerRadius(2 * pixel) },
                box.Right - 5 * pixel, box.Bottom - 5 * pixel);
        }
        if (CanvasEdit.SelectedEdge is { } edgeId && board.Edges.FirstOrDefault(edge => edge.Id == edgeId) is { } arrow
            && canvasById.TryGetValue(arrow.From, out var from) && canvasById.TryGetValue(arrow.To, out var to))
        {
            var corners = new PointCollection();
            foreach (var corner in CanvasPlan.Route(arrow, CanvasBoxNow(from), CanvasBoxNow(to))) corners.Add(new Point(corner.X, corner.Y));
            canvasSelectionLayer.Children.Add(new Polyline { Points = corners, Stroke = Ui.Accent, StrokeThickness = 4 * pixel, Opacity = 0.55, StrokeLineJoin = PenLineJoin.Round });
            // Its two ends can be dragged to another shape.
            foreach (var end in new[] { corners[0], corners[^1] })
                Place(new Ellipse { Width = 11 * pixel, Height = 11 * pixel, Fill = Ui.Accent, Stroke = Ui.Raised, StrokeThickness = 2 * pixel }, end.X - 5.5 * pixel, end.Y - 5.5 * pixel);
        }
        if (canvasDrag is { Kind: CanvasDragKind.Connect, Moved: true } connecting && canvasById.TryGetValue(connecting.NodeId, out var start))
        {
            var side = connecting.Side.Length > 0 ? connecting.Side : CanvasFacing(start.Box, connecting.At);
            var arrives = side switch { "left" => "right", "right" => "left", "top" => "bottom", _ => "top" };
            var curve = CanvasPlan.Curve(connecting.Row >= 0 ? CanvasEdits.RowAnchor(start, connecting.Row, side) : CanvasPlan.Anchor(start.Box, side), side, connecting.At, arrives);
            static Point P(CanvasPoint point) => new(point.X, point.Y);
            var figure = new PathFigure { StartPoint = P(curve.A), IsFilled = false };
            figure.Segments.Add(new BezierSegment { Point1 = P(curve.C1), Point2 = P(curve.C2), Point3 = P(curve.B) });
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            canvasSelectionLayer.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = Ui.Accent, StrokeThickness = 2 * pixel });
            if (CanvasTargetAt(board, connecting.At) is { } target && target.Id != start.Id)
            {
                Ring(target.Box, Ui.Accent, 2);
                if (!target.IsFrame) Handles(target, target.Box);
            }
        }
        if (canvasDrag is { Kind: CanvasDragKind.Reconnect, Moved: true } pulling && CanvasEnds(pulling.EdgeId) is { } both)
        {
            var still = pulling.AtStart ? both.To : both.From;
            canvasSelectionLayer.Children.Add(new Line { X1 = still.X, Y1 = still.Y, X2 = pulling.At.X, Y2 = pulling.At.Y, Stroke = Ui.Accent, StrokeThickness = 2 * pixel, StrokeDashArray = new DoubleCollection { 4, 3 } });
            if (CanvasTargetAt(board, pulling.At) is { } goes)
            {
                Ring(goes.Box, Ui.Accent, 2);
                if (!goes.IsFrame) Handles(goes, goes.Box);
            }
        }
        if (canvasDrag is { Kind: CanvasDragKind.Move, Moved: true, EdgeId.Length: > 0 } dropping && board.Edges.FirstOrDefault(edge => edge.Id == dropping.EdgeId) is { } takes
            && canvasById.TryGetValue(takes.From, out var before) && canvasById.TryGetValue(takes.To, out var behind))
        {
            var way = new PointCollection();
            foreach (var corner in CanvasPlan.Route(takes, before.Box, behind.Box)) way.Add(new Point(corner.X, corner.Y));
            canvasSelectionLayer.Children.Add(new Polyline { Points = way, Stroke = Ui.Accent, StrokeThickness = 3 * pixel, StrokeLineJoin = PenLineJoin.Round });
        }
        if (canvasDrag is { Kind: CanvasDragKind.Marquee or CanvasDragKind.Draw, Moved: true } marquee)
        {
            Place(new Border
            {
                Width = marquee.Box.Width,
                Height = marquee.Box.Height,
                BorderBrush = Ui.Accent,
                BorderThickness = new Thickness(pixel),
                Background = Ui.AccentWash,
                Opacity = 0.6,
            }, marquee.Box.X, marquee.Box.Y);
        }
        if (canvasDrag is { Kind: CanvasDragKind.Move, Moved: true } held && canvasDropMenu is null)
        {
            foreach (var guide in held.Guides)
            {
                Place(new Border { Width = guide.Upright ? pixel : guide.To - guide.From, Height = guide.Upright ? guide.To - guide.From : pixel, Background = Ui.Accent },
                    guide.Upright ? guide.At : guide.From, guide.Upright ? guide.From : guide.At);
            }
        }
        CanvasRefreshBar();
        CanvasShowBar(nodes);
    }

    // MARK: The bar of what is chosen

    /// The bar beside what is chosen: a frame's under it (Open, Comment, Duplicate, Hand off, Remove),
    /// shapes' over them (color, kind, order, copy, delete). It hides while anything is dragged or typed.
    private void CanvasShowBar(IReadOnlyList<CanvasNode> nodes)
    {
        var arrow = CanvasEdit.SelectedEdge is not null;
        if (canvasDrag is { Moved: true } || canvasEditing is not null || (nodes.Count == 0 && !arrow))
        {
            if (canvasBar is not null) canvasBar.Visibility = Visibility.Collapsed;
            return;
        }
        var key = arrow ? $"arrow {CanvasEdit.SelectedEdge} {canvasBoard?.Edges.FirstOrDefault(edge => edge.Id == CanvasEdit.SelectedEdge)}"
            : string.Join('|', nodes.Select(node => $"{node.Id} {node.Kind} {node.Shape} {node.Color} {node.IsFrame}"));
        if (canvasBar is null || key != canvasBarKey)
        {
            canvasBarKey = key;
            if (canvasBar is not null) canvasBars.Children.Remove(canvasBar);
            canvasBar = Ui.Popover(CanvasBarFor(nodes, arrow), 4).Id("canvas-bar", "Actions");
            canvasBars.Children.Add(canvasBar);
        }
        // It comes in for another choice, not again after each edit of the same one.
        var chosen = CanvasEdit.SelectedEdge ?? string.Join(' ', nodes.Select(node => node.Id));
        var appears = canvasBar.Visibility == Visibility.Collapsed || chosen != canvasBarShown;
        canvasBarShown = chosen;
        canvasBar.Visibility = Visibility.Visible;
        // A bar that was hidden has no size until it is measured again.
        canvasBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        CanvasPlaceBar();
        // Its own place is a Translation: what is in it moves.
        if (appears && canvasBar.Child is FrameworkElement inside) Motion.PopIn(inside);
    }

    private StackPanel CanvasBarFor(IReadOnlyList<CanvasNode> nodes, bool arrow)
    {
        Button Menu(LineIcon icon, string tip, string id, Func<MenuFlyout> build)
        {
            var button = Ui.IconButton(icon, tip, () => { });
            button.Flyout = Ui.LazyMenu(build);
            return button.Id(id, tip);
        }
        // The bar is built again for what is chosen after an edit: the keyboard goes back to the canvas.
        void Edit(Func<bool> edit)
        {
            CanvasDo(edit);
            canvasFocus.Focus(FocusState.Programmatic);
        }
        MenuFlyoutItem Pick(string text, string id, Func<bool> edit) => Ui.Item(text, () => Edit(edit), id: id);
        static string Title(string word) => char.ToUpperInvariant(word[0]) + word[1..];
        Button Do(LineIcon icon, string tip, string id, Func<bool> edit, string? shortcut = null) => Ui.IconButton(icon, tip, () => Edit(edit), shortcut).Id(id, tip);

        var duplicate = Do(LineIcon.Copy, "Duplicate", "canvas-duplicate", CanvasEdit.Duplicate, "Ctrl D");
        if (nodes.Count == 1 && nodes[0].IsFrame)
        {
            var frame = nodes[0];
            var prototype = frame.Kind == "prototype";
            return Ui.Row(2,
                Ui.Button(prototype ? "Open" : "Edit", () => CanvasOpenNode(frame), kind: ButtonKind.Quiet, icon: prototype ? LineIcon.Play : LineIcon.Edit).Tip($"{(prototype ? "Open" : "Edit")} (Enter)").Id("design-frame-open"),
                Ui.IconButton(LineIcon.Comment, "Comment", () => CanvasCommentHere(null)).Id("design-frame-comment", "Comment"),
                duplicate,
                Ui.IconButton(LineIcon.HandOff, "Hand off", () => CanvasHandOff(frame, canvasBar)).Id("design-frame-handoff", "Hand off"),
                Do(LineIcon.Trash, prototype ? "Remove from page" : "Delete", "canvas-delete", CanvasEdit.Delete, "Del"));
        }
        // Five colors, the chosen one ringed: what it changes is a shape's edge, an arrow's line, a note's paper.
        var now = arrow ? canvasBoard?.Edges.FirstOrDefault(edge => edge.Id == CanvasEdit.SelectedEdge)?.Color ?? ""
            : nodes.Select(node => node.Color).Distinct().ToList() is [{ } shared] ? shared : null;
        var colors = Ui.Row(0, new[] { ("", "Grey"), ("blue", "Blue"), ("teal", "Teal"), ("orange", "Orange"), ("purple", "Violet") }.Select(one =>
        {
            var (name, title) = one;
            var ink = name.Length > 0 ? Ui.Solid(Ui.Token(name)) : Ui.StrongLine;
            var swatch = new Grid { Width = 20, Height = 20 };
            if (name == now) swatch.Children.Add(new Ellipse { Stroke = Ui.TextPrimary, StrokeThickness = 1.5 });
            swatch.Children.Add(new Ellipse { Width = 14, Height = 14, Fill = ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            var button = Ui.Subtle(swatch, () => Edit(() => CanvasEdit.SetColor(name)));
            button.Width = button.Height = 28;
            button.Padding = new Thickness(0);
            AutomationProperties.SetItemStatus(button, name == now ? "Current" : "");
            return (UIElement)button.Tip(title).Id($"canvas-color-{(name.Length > 0 ? name : "none")}", title);
        }).ToArray());
        var line = new Border { Width = 1, Height = 18, Background = Ui.StrongLine, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        var delete = Do(LineIcon.Trash, "Delete", "canvas-delete", CanvasEdit.Delete, "Del");
        if (arrow)
        {
            var edge = canvasBoard?.Edges.FirstOrDefault(one => one.Id == CanvasEdit.SelectedEdge);
            var (starts, ends) = (edge?.FromEnd is { Length: > 0 } from ? from : "none", edge?.ToEnd is { Length: > 0 } to ? to : "arrow");
            return Ui.Row(0, colors, line,
                edge is null || canvasById.GetValueOrDefault(edge.From) is not { IsFrame: false } || canvasById.GetValueOrDefault(edge.To) is not { IsFrame: false } ? null
                    : Ui.IconButton(LineIcon.Plus, "Add a step here", () => CanvasInsert(edge.Id)).Id("canvas-arrow-insert", "Add a step here"),
                Menu(LineIcon.Return, "Line", "canvas-line", () => Ui.Menu(new[] { ("Corners", "elbow"), ("Curve", "") }.Select(kind =>
                    (MenuFlyoutItemBase)Ui.Radio(kind.Item1, "canvas-line", (edge?.Line ?? "") == kind.Item2, () => Edit(() => CanvasEdit.SetLine(kind.Item2))).Id($"canvas-line-{(kind.Item2.Length > 0 ? kind.Item2 : "curve")}")).ToArray())),
                Ui.IconButton(LineIcon.TextTool, "Label", () => { if (edge is not null) CanvasBeginLabel(edge); }, "Enter").Id("canvas-arrow-label", "Label"),
                Menu(LineIcon.Arrow, "Ends", "canvas-ends", () => Ui.Menu(new[]
                {
                    ("Arrow", "none", "arrow"), ("Arrow at both ends", "arrow", "arrow"), ("Line", "none", "none"),
                    ("One to one", "one", "one"), ("One to many", "one", "many"), ("Many to one", "many", "one"), ("Many to many", "many", "many"),
                }.Select(kind => (MenuFlyoutItemBase)Ui.Radio(kind.Item1, "canvas-ends", kind.Item2 == starts && kind.Item3 == ends,
                    () => Edit(() => CanvasEdit.SetEnds(kind.Item2, kind.Item3))).Id($"canvas-ends-{kind.Item2}-{kind.Item3}")).ToArray())),
                delete);
        }
        var several = nodes.Count > 1;
        var linked = !several && nodes[0].Kind is "shape" or "text" or "task" ? nodes[0] : null;
        var link = linked is null ? null : Ui.IconButton(LineIcon.Link, linked.Kind == "task" ? "Show another task" : "Link to a task", () => { });
        if (link is not null) link.Click += (_, _) => CanvasLinkTask(linked!, link);
        return Ui.Row(0,
            nodes.All(node => node.Kind is not ("prototype" or "image")) ? colors : null,
            nodes.All(node => node.Kind is not ("prototype" or "image")) ? line : null,
            several || CanvasEdits.Text(nodes[0]) is null ? null : Ui.IconButton(LineIcon.Edit, "Change the text", () => CanvasBeginText(nodes[0].Id), "Enter").Id("canvas-edit-text", "Change the text"),
            nodes.Any(node => node.Kind is "shape" or "text") ? Menu(LineIcon.Diamond, "Kind of shape", "canvas-shape", () => Ui.Menu(new[]
            {
                ("Step", "rectangle", LineIcon.Rectangle), ("Choice", "diamond", LineIcon.Diamond), ("Start or end", "rounded", LineIcon.Pill), ("Circle", "ellipse", LineIcon.Circle), ("Text", "text", LineIcon.TextTool),
            }.Select(kind => (MenuFlyoutItemBase)Ui.Radio(kind.Item1, "canvas-shape", nodes.All(node => CanvasEditor.ShapeOf(node) == kind.Item2),
                () => Edit(() => CanvasEdit.SetShape(kind.Item2)), Icons.ForMenu(kind.Item3)).Id($"canvas-shape-{kind.Item2}")).ToArray())) : null,
            link?.Id("canvas-link-task", linked!.Kind == "task" ? "Show another task" : "Link to a task"),
            several ? Menu(LineIcon.Columns, "Align", "canvas-align", () => Ui.Menu(CanvasEdits.Alignments
                .Select(how => (MenuFlyoutItemBase)Pick(Title(how), $"canvas-align-{how}", () => CanvasEdit.Align(how))).ToArray())) : null,
            several && nodes.All(node => !node.IsFrame) ? Do(LineIcon.Frame, "Group", "canvas-group", CanvasEdit.Group, "Ctrl G") : null,
            duplicate, delete);
    }

    /// Picks the task a shape stands for: the shape then shows it as it is now.
    private void CanvasLinkTask(CanvasNode node, FrameworkElement anchor)
    {
        if (Model.SelectedProject is not { } project) return;
        PickList.Show(anchor, "Link to a task", () => Model.TasksFor(project.Id).Select(task => new PickList.Row($"{Model.Identifier(task)} {task.Title}", () =>
        {
            CanvasDo(() => CanvasEdit.LinkTask(node.Id, Model.Identifier(task)));
            canvasFocus.Focus(FocusState.Programmatic);
        }, Parts.StatusIcon(task.Status), Model.Identifier(task) == node.Task)).ToList(), width: 320);
    }

    /// Puts the bar at what is chosen: a pan only moves it.
    private void CanvasPlaceBar()
    {
        if (canvasBar is not { Visibility: Visibility.Visible } bar || canvasBoard is not { } board) return;
        var nodes = CanvasEdit.Selected();
        CanvasBox? around = CanvasPlan.Bounds(nodes);
        if (around is null && CanvasEdit.SelectedEdge is { } id && board.Edges.FirstOrDefault(edge => edge.Id == id) is { } arrow
            && canvasById.TryGetValue(arrow.From, out var from) && canvasById.TryGetValue(arrow.To, out var to))
        {
            var middle = CanvasPlan.Middle(CanvasPlan.Route(arrow, from.Box, to.Box));
            around = new CanvasBox(middle.X, middle.Y, 0, 0);
        }
        if (around is not { } box) return;
        const double tools = 66;
        var size = bar.DesiredSize;
        var top = canvasView.ToScreen(box.X, box.Y);
        var bottom = canvasView.ToScreen(box.Right, box.Bottom);
        var (width, height) = (canvasSurface.ActualWidth, canvasSurface.ActualHeight);
        // Past the arrows that add the next step.
        var under = bottom.Y + (nodes.Count == 1 && CanvasEdits.HasNext(nodes[0]) ? CanvasNextAway + 18 : 8);
        // Over a frame its name comes first.
        var over = top.Y - size.Height - (nodes.Any(node => node.IsFrame) ? 30 : nodes.Count == 1 && CanvasEdits.HasNext(nodes[0]) ? CanvasNextAway + 20 : 10);
        var frame = nodes.Count == 1 && nodes[0].IsFrame;
        var y = frame ? under + size.Height <= height - tools ? under : over : over >= 8 ? over : under;
        bar.Translation = new Vector3((float)Math.Round(Math.Clamp((top.X + bottom.X - size.Width) / 2, 8, Math.Max(8, width - size.Width - 8))),
            (float)Math.Round(Math.Clamp(y, 8, Math.Max(8, height - tools - size.Height))), 16);
    }
}
