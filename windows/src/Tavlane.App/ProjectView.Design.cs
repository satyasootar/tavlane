using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Tavlane.Core;
using System.Numerics;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

// Around the design canvas (OB-61): the bar with the page button, the menu of pages, a frame dragged
// or sent to another page, what can be added, files dropped on the page, and the empty page.
public sealed partial class ProjectView
{
    private Grid? designBar;
    private string designBarKey = "";
    private Button designPage = null!;
    private TextBlock designPageName = null!, designPageCount = null!, designPageId = null!, designCommentCount = null!;
    private Button canvasUndo = null!, canvasRedo = null!, designComments = null!, designMore = null!, designHandOff = null!;
    private readonly StackPanel canvasEmpty = new() { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 24, 24, 90) };

    // MARK: The bar

    /// The 48 px bar, built once for a look and kept, so the page menu keeps what it hangs on while its rows change.
    private void RenderDesignBar(Project project)
    {
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        if (designBar is null || designBarKey != look)
        {
            designBarKey = look;
            designPageCount = Ui.Small("", Ui.TextSecondary);
            designPageName = Ui.BodyStrong("");
            designPageName.TextTrimming = TextTrimming.CharacterEllipsis;
            designPageName.MaxWidth = 280;
            designPageName.VerticalAlignment = VerticalAlignment.Center;
            designPage = Ui.Subtle(Ui.Row(8,
                new Border
                {
                    Child = designPageCount,
                    BorderBrush = Ui.StrongLine,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                },
                designPageName, Ui.Icon(LineIcon.ChevronDown, 14, Ui.TextTertiary)), ShowPageMenu);
            designPage.Height = 32;
            designPage.Padding = new Thickness(8, 0, 8, 0);
            designPage.CornerRadius = new CornerRadius(6);
            designPage.Id("canvas-title");
            designPageId = Ui.Small("").Margin(6, 0, 0, 0).Id("canvas-id");
            designPageId.VerticalAlignment = VerticalAlignment.Center;
            canvasUndo = Ui.IconButton(LineIcon.Undo, "Undo", shell.Undo).Id("canvas-undo", "Undo");
            canvasRedo = Ui.IconButton(LineIcon.Redo, "Redo", shell.Redo).Id("canvas-redo", "Redo");
            designCommentCount = Ui.Small("");
            designCommentCount.VerticalAlignment = VerticalAlignment.Center;
            designComments = Ui.Subtle(Ui.Row(6, Ui.Icon(LineIcon.Comment, 16, Ui.TextSecondary), Ui.Text("Comments", 13, null, Ui.TextSecondary).Center(), designCommentCount), CanvasToggleComments);
            designComments.Height = 28;
            designComments.Padding = new Thickness(9, 0, 9, 0);
            designComments.Background = canvasCommentsShown ? Ui.Selected : Ui.Transparent;
            designComments.CornerRadius = new CornerRadius(6);
            designMore = Ui.IconButton(LineIcon.More, "More", () => { }).Id("canvas-more", "More");
            designMore.Flyout = Ui.LazyMenu(CanvasMoreMenu);
            designHandOff = shell.HandOff.Button(() => Model.OpenCanvasId);
            designBar = Ui.Columns("auto,auto,*,auto", designPage, designPageId, null, Ui.Row(4, canvasUndo, canvasRedo, designComments, designMore, designHandOff.Margin(6, 0, 0, 0)));
            designBar.Height = 48;
            designBar.Padding = new Thickness(10, 0, 16, 0);
        }
        if (header.Children.Count != 1 || !ReferenceEquals(header.Children[0], designBar))
        {
            header.Children.Clear();
            header.ColumnDefinitions.Clear();
            header.RowDefinitions.Clear();
            header.Padding = new Thickness(0);
            header.Children.Add(designBar);
        }
        var pages = Model.Canvases.List(project).Count;
        var page = Model.Canvases.Open;
        designPageCount.Text = pages.ToString();
        designPageName.Text = page?.Name ?? "Design";
        designPageId.Text = page?.Id ?? "";
        AutomationProperties.SetName(designPage, page is null ? "Pages" : $"{page.Name}, page menu, {pages} {(pages == 1 ? "page" : "pages")}");
        var open = page?.OpenComments ?? 0;
        designCommentCount.Text = open.ToString();
        designComments.Visibility = designMore.Visibility = designHandOff.Visibility = page is not null ? Visibility.Visible : Visibility.Collapsed;
        designComments.Tip(open > 0 ? $"{open} open {(open == 1 ? "comment" : "comments")}" : "Comments").Id("canvas-comments-toggle", open > 0 ? $"Comments, {open} open" : "Comments");
        CanvasRefreshBar();
    }

    /// Undo and Redo say what they take back; with nothing to take back a press says that.
    private void CanvasRefreshBar()
    {
        if (designBar is null) return;
        var editor = CanvasEdit;
        canvasUndo.Tip(editor.UndoName is { } undo ? $"Undo {undo} (Ctrl Z)" : "Undo (Ctrl Z)");
        canvasRedo.Tip(editor.RedoName is { } redo ? $"Redo {redo} (Ctrl Y)" : "Redo (Ctrl Y)");
    }

    // MARK: The page menu

    /// The project's pages: a click opens one, a double click or F2 renames it, a drag puts it in
    /// another place, a right-click has the rest. Under a line New page and the archived ones.
    private void ShowPageMenu()
    {
        if (Model.SelectedProject is not { } project) return;
        var list = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        list.Width = 280 - 12;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, AreOpenCloseAnimationsEnabled = false };
        var frame = new ScrollViewer { Content = list, MaxHeight = 460, Padding = new Thickness(6) }.Id("design-page-menu", "Pages");
        string? renaming = null;
        // A click opens the page at once and closes the menu a moment later, so a double click can still rename.
        var closing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        closing.Tick += (_, _) => { closing.Stop(); flyout.Hide(); };

        Button Row(UIElement content, Action click)
        {
            var row = Ui.Subtle(content, click);
            row.Height = 32;
            row.Padding = new Thickness(8, 0, 8, 0);
            row.CornerRadius = new CornerRadius(6);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            return row;
        }
        UIElement Line() => new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 6, 0, 6) };
        TextBlock Title(string text)
        {
            var name = Ui.Text(text, 13);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            return name;
        }

        void Render()
        {
            list.Children.Clear();
            Pages();
        }

        void Pages()
        {
            var pages = Model.Canvases.List(project);
            Button? current = null;
            for (var at = 0; at < pages.Count; at++)
            {
                var (page, index) = (pages[at], at);
                if (renaming == page.Id)
                {
                    list.Children.Add(NameField(page));
                    continue;
                }
                var chosen = page.Id == Model.OpenCanvasId;
                var row = Row(Ui.Columns("*,auto,24", Title(page.Name), Ui.Small($"{page.Count}").Margin(9, 0, 0, 0), chosen ? Ui.Icon(LineIcon.Check, 16, Ui.AccentText).Margin(8, 0, 0, 0) : null), () =>
                {
                    Model.OpenCanvasId = page.Id;
                    closing.Stop();
                    closing.Start();
                }).Id($"canvas-card-{page.Id}", $"{page.Name}, {CanvasPlan.Counts(page)}{(page.OpenComments > 0 ? $", {page.OpenComments} open {(page.OpenComments == 1 ? "comment" : "comments")}" : "")}");
                if (chosen) current = row;
                AutomationProperties.SetItemStatus(row, chosen ? "Current page" : "");
                void Rename()
                {
                    closing.Stop();
                    renaming = page.Id;
                    Render();
                }
                row.DoubleTapped += (_, e) => { Rename(); e.Handled = true; };
                row.KeyDown += (_, e) =>
                {
                    if (e.Key != VirtualKey.F2) return;
                    Rename();
                    e.Handled = true;
                };
                Cursors.Menu[row] = Ui.LazyMenu(() => Ui.Menu(
                    // Once this menu has closed: the field takes the keyboard.
                    Ui.Item("Rename", () => row.DispatcherQueue.TryEnqueue(Rename), LineIcon.Edit, id: $"canvas-rename-{page.Id}"),
                    Ui.Item("Duplicate", () => { Model.Canvases.Duplicate(page.Id); Render(); }, LineIcon.Copy, id: $"canvas-duplicate-{page.Id}"),
                    Ui.Item("Hand off", () => { flyout.Hide(); shell.HandOff.Show(page.Id, designHandOff); }, LineIcon.HandOff, id: $"canvas-handoff-{page.Id}"),
                    Ui.Item("Move up", () => { Model.Canvases.MovePage(page.Id, index - 1); Render(); }, LineIcon.ArrowUp, id: $"canvas-up-{page.Id}", enabled: index > 0),
                    Ui.Item("Move down", () => { Model.Canvases.MovePage(page.Id, index + 1); Render(); }, LineIcon.ArrowDown, id: $"canvas-down-{page.Id}", enabled: index < pages.Count - 1),
                    Ui.Separator(),
                    Ui.Item("Archive", () => CanvasArchive(page, Render), LineIcon.Archive, id: $"canvas-archive-{page.Id}")));
                row.CanDrag = true;
                row.AllowDrop = true;
                row.DragStarting += (_, e) =>
                {
                    e.Data.SetText("page:" + page.Id);
                    e.Data.RequestedOperation = DataPackageOperation.Move;
                };
                row.DragOver += (_, e) => e.AcceptedOperation = DataPackageOperation.Move;
                row.Drop += async (_, e) =>
                {
                    var text = await e.DataView.GetTextAsync();
                    if (!text.StartsWith("page:", StringComparison.Ordinal) || text[5..] == page.Id) return;
                    Model.Canvases.MovePage(text[5..], index);
                    Render();
                };
                list.Children.Add(row);
            }
            if (pages.Count > 0) list.Children.Add(Line());
            var add = Row(Ui.Columns("25,*", Ui.Icon(LineIcon.Plus, 16, Ui.TextSecondary), Title("New page")), () =>
            {
                flyout.Hide();
                Model.Canvases.Create(project);
            }).Id("canvas-new", "New page");
            list.Children.Add(add);
            list.Children.Add(Row(Ui.Columns("25,*", Ui.Icon(LineIcon.Archive, 16, Ui.TextSecondary), Title("Archived pages")), () =>
            {
                flyout.Hide();
                shell.OpenArchive(ArchiveFilter.Designs);
            }).Id("canvas-archived", "Archived pages"));
            FocusSoon(current ?? add);
        }

        FrameworkElement NameField(CanvasInfo page)
        {
            var name = new TextBox { Text = page.Name, Height = 32, Padding = new Thickness(7, 5, 7, 0) }.Id("canvas-rename-name", "Page name");
            var done = false;
            void End(bool save)
            {
                if (done) return;
                done = true;
                renaming = null;
                if (save && name.Text.Trim().Length > 0 && name.Text.Trim() != page.Name) Model.Canvases.Rename(page.Id, name.Text.Trim());
                Render();
            }
            name.KeyDown += (_, e) =>
            {
                if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
                End(e.Key == VirtualKey.Enter);
                e.Handled = true;
            };
            name.LostFocus += (_, _) => End(save: true);
            name.Loaded += (_, _) => { name.Focus(FocusState.Programmatic); name.SelectAll(); };
            return name;
        }

        // Once it is laid out: an element that isn't yet can't take the keyboard.
        void FocusSoon(Control control) => control.Loaded += (_, _) => control.Focus(FocusState.Programmatic);

        flyout.Content = frame;
        flyout.FlyoutPresenterStyle = CanvasPlainPresenter();
        flyout.Closed += (_, _) => closing.Stop();
        Cursors.Watch(frame);
        Render();
        flyout.Opened += (_, _) => Motion.PopIn(frame);
        flyout.ShowAt(designPage);
    }

    /// The three dots: what there is to do with the whole page.
    private MenuFlyout CanvasMoreMenu()
    {
        if (Model.SelectedProject is not { } project || canvasBoard is not { } page || Model.Canvases.List(project).FirstOrDefault(one => one.Id == page.Id) is not { } info) return Ui.Menu();
        var pin = AppModel.DesignKey(info, project.Id);
        var menu = Ui.Menu();
        if (page.Nodes.Count > 0)
        {
            menu.Items.Add(Ui.Item("Copy as Mermaid", () => CanvasCopyMermaid(""), LineIcon.Copy, "canvas-more-mermaid"));
            menu.Items.Add(Ui.Item("Save as a picture", () => _ = CanvasSavePicture(), LineIcon.Image, "canvas-more-picture"));
        }
        menu.Items.Add(Ui.Item(Model.IsDesignPinned(pin) ? "Unpin from sidebar" : "Pin to sidebar", () => Parts.TogglePin(Model, pin), LineIcon.Pin, "canvas-more-pin"));
        menu.Items.Add(Ui.Item("Link to a task", () => designMore.DispatcherQueue.TryEnqueue(() => CanvasLinkPage(project, info)), LineIcon.Link, "canvas-more-link"));
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item("Archive", () => CanvasArchive(info), LineIcon.Archive, "canvas-more-archive"));
        return menu;
    }

    /// Picks the task this page belongs to: the page is then among the task's links.
    private void CanvasLinkPage(Project project, CanvasInfo page) =>
        PickList.Show(designMore, "Link to a task", () => Model.TasksFor(project.Id).OrderBy(task => task.Status == TaskStatus.Done).Select(task => new PickList.Row(task.Title,
            () => Model.Link(task.Id, LinkKind.Evidence, null, page.Id, $"Linked to {Model.Identifier(task)}"), Parts.StatusIcon(task.Status, 14),
            Model.LinksFor(task.Id).Any(link => link.TargetRef == page.Id)) { Note = Model.Identifier(task) }).ToList(), width: 320);

    private void CanvasArchive(CanvasInfo page, Action? then = null)
    {
        Model.Canvases.Archive(page.Id);
        Model.Happened("canvas-page-archived", $"{page.Name} is archived", () =>
        {
            Model.Canvases.Archive(page.Id, archived: false);
            Model.OpenCanvasId = page.Id;
        });
        then?.Invoke();
    }

    /// A flyout's own box without room around its content: the content brings its padding.
    private static Style CanvasPlainPresenter()
    {
        var style = Ui.UsesTintedOverlays ? Ui.OverlayStyle<FlyoutPresenter>() : new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        // A style of its own takes the system's place: without this the corners are square.
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 480.0));
        return style;
    }

    /// The page before or after the open one (Ctrl+Page Up, Ctrl+Page Down).
    public void StepPage(int by)
    {
        if (Model.SelectedProject is { } project && Model.ProjectTab == ProjectTab.Canvas && !Model.ShowsPrototype) Model.Canvases.Step(project, by);
    }

    // MARK: To another page

    /// Sends what is chosen to another page, with a message that takes it back or goes there.
    private void CanvasMoveTo(string page)
    {
        if (Model.SelectedProject is not { } project) return;
        var name = Model.Canvases.List(project).FirstOrDefault(one => one.Id == page)?.Name ?? page;
        if (CanvasEdit.MoveTo(page) is not { } moved) return;
        Model.Toasts.Show(new Toast
        {
            Id = "canvas-moved",
            Title = $"Moved to {name}",
            Buttons =
            [
                new ToastButton("Undo", "canvas-moved-undo", () =>
                {
                    Model.Toasts.Dismiss("canvas-moved");
                    CanvasEdit.TakeBack(moved);
                    shell.Invalidate();
                }),
                new ToastButton("Show", "canvas-moved-show", () =>
                {
                    Model.Toasts.Dismiss("canvas-moved");
                    CanvasGo(page, moved.Nodes);
                }),
            ],
        });
    }

    // While a frame is dragged over the page button the pages show under it, as rows to let go on.
    // They are drawn on the page and not in a flyout, which would take the pointer from the drag.
    private readonly DispatcherTimer canvasDropWait = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Border? canvasDropMenu;
    private Border? canvasDropChip;
    private readonly List<(Border Row, string Page)> canvasDropRows = new();
    private string? canvasDropPage;
    private Point canvasDropAt;

    private void CanvasDragOverPages(CanvasDragging drag, Point at)
    {
        canvasDropAt = at;
        var button = CanvasPlaceOf(designPage);
        if (canvasDropMenu is null)
        {
            if (!button.Contains(at)) canvasDropWait.Stop();
            else if (!canvasDropWait.IsEnabled) canvasDropWait.Start();
            return;
        }
        var menu = CanvasPlaceOf(canvasDropMenu);
        // Back over the page the frame is a frame again.
        if (!button.Contains(at) && at.Y > 0 && !(at.X >= menu.X - 24 && at.X <= menu.Right + 24 && at.Y <= menu.Bottom + 24))
        {
            CanvasCloseDropMenu();
            return;
        }
        canvasDropPage = null;
        foreach (var (row, page) in canvasDropRows)
        {
            var over = page != Model.OpenCanvasId && CanvasPlaceOf(row).Contains(at);
            row.Background = over ? Ui.AccentWash : Ui.Transparent;
            if (((Grid)row.Child).Children[0] is TextBlock name && page != Model.OpenCanvasId) name.Foreground = over ? Ui.AccentText : Ui.TextPrimary;
            if (over) canvasDropPage = page;
        }
        if (canvasDropChip is not null) canvasDropChip.Translation = new Vector3((float)at.X + 12, (float)at.Y + 12, 32);
    }

    private Rect CanvasPlaceOf(FrameworkElement element) =>
        element.TransformToVisual(canvasBars).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private void CanvasOpenDropMenu()
    {
        canvasDropWait.Stop();
        if (canvasDrag is not { Kind: CanvasDragKind.Move, Moved: true } drag || canvasDropMenu is not null || Model.SelectedProject is not { } project) return;
        canvasDropRows.Clear();
        var rows = new StackPanel { Width = 280 - 14 };
        foreach (var page in Model.Canvases.List(project))
        {
            var current = page.Id == Model.OpenCanvasId;
            var name = Ui.Text(page.Name, 13, null, current ? Ui.TextTertiary : Ui.TextPrimary);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var row = new Border
            {
                Height = 32,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 0, 8, 0),
                Child = Ui.Columns("*,auto,24", name, Ui.Small($"{page.Count}").Margin(9, 0, 0, 0), current ? Ui.Icon(LineIcon.Check, 16, Ui.TextTertiary).Margin(8, 0, 0, 0) : null),
            };
            canvasDropRows.Add((row, page.Id));
            rows.Children.Add(row);
        }
        canvasDropMenu = Ui.Popover(rows).Id("design-drop-menu", "Pages");
        Canvas.SetLeft(canvasDropMenu, 10);
        canvasBars.Children.Add(canvasDropMenu);
        Motion.PopIn(canvasDropMenu);
        var chosen = CanvasEdit.Selected();
        canvasDropChip = Ui.Popover(Ui.Text(chosen.Count == 1 ? chosen[0].Says.Length > 0 ? chosen[0].Says.Split('\n')[0] : chosen[0].KindName : $"{chosen.Count} items", 13).Margin(6, 2, 6, 2));
        canvasBars.Children.Add(canvasDropChip);
        CanvasDragSoFar();
        CanvasShowSelection();
        // Its rows have a place once they are laid out.
        canvasDropMenu.UpdateLayout();
        CanvasDragOverPages(drag, canvasDropAt);
    }

    private void CanvasCloseDropMenu()
    {
        canvasDropWait.Stop();
        canvasDropPage = null;
        if (canvasDropMenu is null) return;
        canvasBars.Children.Remove(canvasDropMenu);
        canvasBars.Children.Remove(canvasDropChip);
        canvasDropMenu = canvasDropChip = null;
        canvasDropRows.Clear();
    }

    // MARK: The menu of a frame, and of the page

    private void CanvasShowMenu(Point at, bool fromKeyboard = false)
    {
        if (canvasBoard is null || Model.SelectedProject is not { } project) return;
        var node = fromKeyboard ? canvasSelectedId is { } id ? canvasById.GetValueOrDefault(id) : null : CanvasNodeAt(at);
        var spot = canvasView.ToCanvas(at.X, at.Y);
        if (node is not null && !CanvasEdit.Selection.Contains(node.Id)) canvasSelectedId = node.Id;
        if (node is null && !fromKeyboard) canvasSelectedId = null;
        CanvasShowSelection();
        MenuFlyoutItem Do(string text, string id, Func<bool> edit, LineIcon? icon = null) => Ui.Item(text, () => CanvasDo(edit), icon, id);
        var menu = Ui.Menu();
        if (CanvasEdit.Selection.Count > 0)
        {
            var one = canvasSelectedId is { } only ? canvasById.GetValueOrDefault(only) : null;
            if (one is not null)
            {
                menu.Items.Add(Ui.Item(one.Kind is "prototype" or "task" ? "Open" : one.Kind == "group" ? "Edit" : "Edit text", () => CanvasOpenNode(one), one.Kind is "prototype" or "task" ? LineIcon.Play : LineIcon.Edit, id: "design-menu-open"));
                if (one.Kind == "group") menu.Items.Add(Ui.Item("Rename", () => CanvasBeginText(one.Id), LineIcon.TextTool, id: "design-menu-rename"));
                menu.Items.Add(Ui.Item("Comment", () => CanvasCommentHere(null), LineIcon.Comment, id: "design-menu-comment"));
            }
            menu.Items.Add(Do("Duplicate", "design-menu-duplicate", CanvasEdit.Duplicate, LineIcon.Copy));
            if (one is { IsFrame: true }) menu.Items.Add(Ui.Item("Hand off", () => CanvasHandOff(one, canvasBar), LineIcon.HandOff, id: "design-menu-handoff"));
            if (one is { Kind: "group" }) menu.Items.Add(Ui.Item("Copy as Mermaid", () => CanvasCopyMermaid(one.Id), LineIcon.Code, id: "design-menu-mermaid"));
            // A shape inside a diagram belongs to it: what goes to another page is a frame, or a loose node.
            if (canvasLevel.Length == 0)
            {
                var others = Model.Canvases.List(project).Where(page => page.Id != Model.OpenCanvasId)
                    .Select(page => (MenuFlyoutItemBase)Ui.Item(page.Name, () => { CanvasMoveTo(page.Id); CanvasAfterEdit(); }, id: $"design-move-to-{page.Id}")).ToArray();
                if (others.Length > 0) menu.Items.Add(Ui.Submenu("Move to page", LineIcon.Canvas, others).Id("design-move-to"));
                menu.Items.Add(Do("Cut", "design-menu-cut", CanvasEdit.Cut));
            }
            if (CanvasEdit.Selected().Any(chosen => chosen.Kind == "group")) menu.Items.Add(Do("Ungroup", "design-menu-ungroup", CanvasEdit.Ungroup));
            menu.Items.Add(Ui.Separator());
            menu.Items.Add(Do(one?.Kind == "prototype" ? "Remove from page" : "Delete", "design-menu-delete", CanvasEdit.Delete, LineIcon.Trash));
        }
        else
        {
            menu.Items.Add(Ui.Item("Paste", () => _ = CanvasPaste(fromKeyboard ? null : spot), id: "canvas-paste"));
            menu.Items.Add(Ui.Item("Comment here", () => CanvasCommentHere(new CanvasPoint(Math.Round(spot.X), Math.Round(spot.Y))), id: "design-menu-comment", enabled: Model.OpenCanvasId is not null));
            menu.Items.Add(Ui.Separator());
            menu.Items.Add(Ui.Item("Add prototype", () => _ = AddPrototypeWindow(), id: "design-menu-prototype"));
            menu.Items.Add(Ui.Item("Fit", CanvasFit, id: "design-menu-fit"));
        }
        Cursors.ShowAt(menu, canvasSurface.TransformToVisual(Cursors.Overlay).TransformPoint(at));
    }

    /// One diagram as Mermaid text, which can be pasted back or into any document.
    private void CanvasCopyMermaid(string group)
    {
        if (Model.Attempt(() => Model.Store.Canvas<string>("canvas_mermaid", new { canvas = Model.OpenCanvasId, group })) is { } text)
        {
            // One Mermaid text is a flowchart or an ER diagram: a page with both goes out as its flowchart.
            var without = group.Length == 0 && !text.StartsWith("erDiagram", StringComparison.Ordinal) && canvasBoard?.Nodes.Any(node => node.Kind == "table") == true;
            CopyText(text, without ? "Mermaid text copied, without the tables" : "Mermaid text copied", "");
        }
    }

    /// Opens the comments with the keyboard in the field: about what is chosen, or about a spot.
    private void CanvasCommentHere(CanvasPoint? spot)
    {
        canvasCommentSpot = spot;
        if (!canvasCommentsShown) CanvasToggleComments();
        else CanvasShowCommentTarget();
        canvasCommentBox.DispatcherQueue.TryEnqueue(() => canvasCommentBox.Focus(FocusState.Programmatic));
    }

    private void CanvasHandOff(CanvasNode node, FrameworkElement? anchor)
    {
        var at = anchor is { Visibility: Visibility.Visible } ? anchor : designHandOff;
        if (node.Kind == "prototype") shell.HandOff.Show(node.Prototype, at);
        else if (Model.OpenCanvasId is { } page) shell.HandOff.Show(page, at, group: node.Id);
    }

    // MARK: Adding

    private void CanvasShowAddMenu(FrameworkElement anchor)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.Top, AreOpenCloseAnimationsEnabled = false, FlyoutPresenterStyle = CanvasPlainPresenter() };
        Button Row(LineIcon icon, string title, string about, string id, Action add)
        {
            var row = Ui.Subtle(Ui.Columns("auto,*",
                new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(6), Background = Ui.Hover, Child = Ui.Icon(icon, 18, Ui.TextSecondary).Center() }.Margin(0, 0, 11, 0),
                Ui.Column(0, Ui.Text(title, 13, FontWeights.SemiBold), Ui.Small(about, Ui.TextSecondary)).Center()), () =>
            {
                flyout.Hide();
                add();
            });
            row.Padding = new Thickness(8);
            row.CornerRadius = new CornerRadius(6);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Left;
            return row.Id(id, title).Tip(about);
        }
        var rows = new StackPanel
        {
            Width = 300,
            Padding = new Thickness(6),
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
            Children =
            {
                Row(LineIcon.Prototypes, "Prototype", "A working page made from HTML", "design-add-prototype", () => _ = AddPrototypeWindow()),
                Row(LineIcon.Canvas, "Flow diagram", "Steps, choices and arrows", "design-add-flow", () => CanvasAddDiagram("New flow")),
                Row(LineIcon.Database, "ER diagram", "Tables, keys and how they relate", "design-add-er", () => CanvasAddDiagram("New ER diagram")),
                Row(LineIcon.Comment, "Note", "A thought next to the work", "design-add-note", CanvasAddNote),
            },
        };
        flyout.Content = rows;
        Cursors.Watch(rows);
        flyout.Opened += (_, _) => Motion.PopIn(rows);
        flyout.ShowAt(anchor);
    }

    /// The ones added as an ER diagram, so an empty one goes on saying so under another name.
    // ponytail: kept until the app closes; a field on the group if it should outlast that.
    private readonly HashSet<string> canvasErFrames = new();
    private bool CanvasIsEr(CanvasNode diagram) => canvasErFrames.Contains($"{Model.OpenCanvasId}/{diagram.Id}") || diagram.Label.Split(' ').Contains("ER");
    private bool CanvasIsBlank(string diagram) => canvasBoard?.Nodes.Any(node => node.Group == diagram) != true;

    /// An empty diagram in the middle of the view, chosen, with its name ready to type.
    private void CanvasAddDiagram(string name)
    {
        canvasLevel = "";
        var spot = CanvasSpot(480, 250);
        var id = CanvasEdit.AddAt("group", spot.X, spot.Y, name);
        if (id is not null && name.Contains("ER")) canvasErFrames.Add($"{Model.OpenCanvasId}/{id}");
        CanvasAfterEdit();
        if (id is null || !canvasById.TryGetValue(id, out var node)) return;
        CanvasBringIntoView(node.Box);
        CanvasBeginText(id);
    }

    private void CanvasAddNote()
    {
        canvasLevel = "";
        CanvasPlaceNew("text", "note");
    }

    /// Puts a prototype on the page as a frame, chosen and in view.
    private void CanvasPutPrototype(string prototype, CanvasPoint? at = null)
    {
        canvasLevel = "";
        var spot = at ?? CanvasSpot(480, 300);
        if (CanvasEdit.AddPrototype(prototype, spot.X, spot.Y) is not { } id) return;
        CanvasAfterEdit();
        if (canvasById.TryGetValue(id, out var node)) CanvasBringIntoView(node.Box);
    }

    /// Makes a prototype from files or a folder, and puts it on the page. The core checks what it is given.
    private void CanvasNewPrototype(string name, IEnumerable<ProjectStore.PrototypeSource> files, string? folder, CanvasPoint? at)
    {
        if (Model.SelectedProject is not { } project) return;
        if (Model.Attempt(() => Model.Store.CreatePrototype(project.Id, name, files, folder: folder)) is not { } made) return;
        Model.PrototypesChanged();
        CanvasPutPrototype(Model.Identifier(made), at);
    }

    /// A web page's own title, for the prototype made from it.
    private static string CanvasTitleOf(string html)
    {
        var title = System.Text.RegularExpressions.Regex.Match(html, "<title[^>]*>([^<]{1,200})</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
        title = System.Net.WebUtility.HtmlDecode(title).Trim();
        return title.Length > 0 ? title : "Pasted page";
    }

    /// Files dropped or pasted on the page: a folder or an HTML file is a prototype, a Mermaid file a
    /// diagram, a picture an image. Anything else is named in one message.
    private void CanvasTakeFiles(IEnumerable<string> paths, CanvasPoint? at)
    {
        var refused = new List<string>();
        foreach (var path in paths.Where(path => path.Length > 0))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(path);
            try
            {
                switch (System.IO.Path.GetExtension(path).ToLowerInvariant())
                {
                    case var _ when Directory.Exists(path):
                        CanvasNewPrototype(System.IO.Path.GetFileName(path.TrimEnd('\\', '/')), [], path, at);
                        break;
                    case ".html" or ".htm":
                        CanvasNewPrototype(name, new[] { new ProjectStore.PrototypeSource("index.html", Source: path) }, null, at);
                        break;
                    case ".mmd" or ".mermaid":
                        CanvasTakeText(File.ReadAllText(path), at);
                        break;
                    case ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp":
                        var spot = at ?? CanvasSpot(320, 200);
                        if (CanvasEdit.AddImage(path, spot.X, spot.Y, canvasLevel) is null) break;
                        CanvasAfterEdit();
                        if (CanvasPlan.Bounds(CanvasEdit.Selected()) is { } there) CanvasBringIntoView(there);
                        break;
                    default:
                        refused.Add(System.IO.Path.GetFileName(path));
                        break;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Model.ErrorMessage = error.Message;
            }
            // The next one goes beside it.
            if (at is { } last) at = new CanvasPoint(last.X + 560, last.Y);
        }
        if (refused.Count > 0) Model.ErrorMessage = $"{string.Join(", ", refused)}: a page takes a folder or an HTML file, a Mermaid file (.mmd), and pictures.";
    }

    private void CanvasDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Add to this page";
        e.Handled = true;
    }

    private async void CanvasDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var at = e.GetPosition(canvasSurface);
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var spot = canvasView.ToCanvas(at.X, at.Y);
            CanvasTakeFiles(items.Select(item => item.Path), new CanvasPoint(Math.Round(spot.X), Math.Round(spot.Y)));
        }
        catch (Exception error)
        {
            Model.ErrorMessage = error.Message;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void CopyText(string text, string title, string next = "Paste it into your AI, and say what it should show.")
    {
        shell.PutOnClipboard(text);
        Model.Toasts.Show(new Toast { Id = "design-request-copied", Title = title, Text = next });
    }

    /// <summary>
    /// Add prototype (Ctrl+6): choose one of the project's, the ones on no page first; copy a request
    /// for the AI that makes one; or take a folder or the HTML on the clipboard.
    /// </summary>
    public async Task AddPrototypeWindow()
    {
        if (Model.SelectedProject is not { } project) return;
        var dialog = new ContentDialog { Title = "Add prototype", CloseButtonText = "Cancel" }.Id("design-prototype-window", "Add prototype");
        Action? then = null;
        void Close(Action after)
        {
            then = after;
            dialog.Hide();
        }
        var placed = Model.Canvases.Placed(project);
        var rows = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        foreach (var prototype in Model.Prototypes.OrderBy(one => placed.Contains(one.Id)))
        {
            var name = Ui.Text(prototype.Name, 13);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            var id = Model.Identifier(prototype);
            var where = placed.Contains(prototype.Id) ? "On a page" : "Not on a page";
            var row = Ui.Subtle(Ui.Columns("auto,*,auto,auto", Ui.Icon(LineIcon.Prototypes, 16, Ui.TextSecondary).Margin(0, 0, 9, 0), name,
                Ui.Small(where).Margin(9, 0, 9, 0), Ui.Small(prototype.StateTitle, Ui.TextSecondary)), () => Close(() => CanvasPutPrototype(id)));
            row.Height = 36;
            row.Padding = new Thickness(8, 0, 8, 0);
            row.CornerRadius = new CornerRadius(6);
            row.HorizontalAlignment = HorizontalAlignment.Stretch;
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            rows.Children.Add(row.Id($"prototype-card-{prototype.Number}", $"{id} {prototype.Name}, {prototype.StateTitle}, {where}"));
        }
        FrameworkElement list = rows.Children.Count > 0
            ? new ScrollViewer { Content = rows, MaxHeight = 228 }
            : Ui.Text("No prototypes yet. Ask your AI for one, or bring a page you have.", 13, null, Ui.TextSecondary, wrap: true).Id("prototypes-empty", "No prototypes yet");
        var problem = Ui.Text("", 13, null, Ui.Late, wrap: true).Id("design-prototype-problem");
        problem.Visibility = Visibility.Collapsed;
        void Says(string words)
        {
            problem.Text = words;
            problem.Visibility = Visibility.Visible;
        }
        var request = Ui.Button("Copy a request for your AI", () => Close(() =>
            CopyText(DesignRequest.Prototype(project.Name, project.Key, Model.OpenCanvasId), "Request copied")), kind: ButtonKind.Primary, icon: LineIcon.Copy).Id("design-prototype-request");
        var folder = Ui.Button("Choose a folder\u2026", () => _ = TakeFolder(), icon: LineIcon.Folder).Id("design-prototype-folder", "Choose a folder");
        var paste = Ui.Button("Paste HTML", () => _ = PasteHtml(), icon: LineIcon.Code).Id("design-prototype-paste");

        async Task TakeFolder()
        {
            try
            {
                if (await PickFolder(shell) is { } picked) Close(() => CanvasTakeFiles(new[] { picked }, null));
            }
            catch (Exception error)
            {
                Says(error.Message);
            }
        }

        async Task PasteHtml()
        {
            try
            {
                var clipboard = Clipboard.GetContent();
                var text = clipboard.Contains(StandardDataFormats.Text) ? await clipboard.GetTextAsync() : "";
                if (CanvasEdits.IsHtml(text)) Close(() => CanvasTakeText(text, null));
                else Says("There is no HTML page on the clipboard. Copy all of one, from its first line, and try again.");
            }
            catch (Exception error)
            {
                Says(error.Message);
            }
        }

        var body = Ui.Column(12, Ui.Text("In this project", 12, FontWeights.SemiBold, Ui.TextTertiary), list,
            new Border { Height = 1, Background = Ui.Line }, new FlowPanel { Spacing = 8, Children = { request, folder, paste } }, problem);
        body.Width = 440;
        dialog.Content = body;
        // The keyboard starts at the first one to choose.
        body.Loaded += (_, _) => (rows.Children.Count > 0 ? (Control)rows.Children[0] : request).Focus(FocusState.Programmatic);
        await shell.ShowDialog(dialog);
        then?.Invoke();
    }

    // MARK: The empty page

    private void CanvasBuildEmpty()
    {
        canvasEmpty.Id("canvas-empty", "Empty page");
        canvasEmpty.Children.Clear();
        canvasEmpty.Children.Add(States.Empty(LineIcon.Canvas, "Nothing drawn yet", "A diagram explains it. A prototype shows it."));
        canvasEmpty.Children.Add(new FlowPanel
        {
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                Ui.Button("Prototype", () => _ = AddPrototypeWindow(), icon: LineIcon.Prototypes, kind: ButtonKind.Primary).Id("canvas-empty-prototype"),
                Ui.Button("Flow diagram", () => CanvasAddDiagram("New flow"), icon: LineIcon.Canvas).Id("canvas-empty-flow"),
                Ui.Button("ER diagram", () => CanvasAddDiagram("New ER diagram"), icon: LineIcon.Table).Id("canvas-empty-er"),
                Ui.Button("Copy instructions", () =>
                {
                    if (Model.SelectedProject is { } project) CopyText(DesignRequest.Any(project.Name, project.Key, Model.OpenCanvasId), "Instructions copied");
                }, kind: ButtonKind.Quiet, icon: LineIcon.Copy).Id("canvas-empty-copy"),
            },
        });
        Cursors.Watch(canvasEmpty);
        CanvasFitEmpty(canvasSurface.ActualHeight);
    }

    /// A low window has room for the words and the buttons above the tools, without the picture.
    private void CanvasFitEmpty(double height)
    {
        var low = height is > 0 and < 380;
        canvasEmpty.Margin = low ? new Thickness(24, 8, 24, 70) : new Thickness(24, 24, 24, 90);
        if (canvasEmpty.Children.FirstOrDefault() is Panel words) words.Children[0].Visibility = low ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CanvasShowEmpty(CanvasBoard board) =>
        canvasEmpty.Visibility = board.Nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
}
