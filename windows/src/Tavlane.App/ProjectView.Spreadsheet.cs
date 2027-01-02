using System.Globalization;
using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;

namespace Tavlane.App;

/// The Table view of Tasks (OB-53; it was called Spreadsheet, and the names in code and settings
/// still are): one row a task, one column a property, changed in the cell and from the keyboard.
/// `Spreadsheet` (Core) holds the columns, the sort, what a typed text means, and how the choices
/// are kept; this draws.
///
/// The table scrolls itself. Rows are all one height, so only the rows in view (and a few beyond)
/// exist: `SheetRealize` hands a row that scrolled away to the task that scrolled in, and a row is
/// built once and filled again. Up and down is a ScrollViewer. Sideways is not: the first column
/// stays put, so each row is two parts, the fixed one and its cells, and all the cells sit in one
/// canvas (`sheetCells`) that moves left under a clip.
///
/// One cell is active (`sheetActive`: a task and a column). It is not an element with the
/// keyboard: `sheetKeys` around the rows has the keyboard and hears every key, and the active
/// cell's edge is one element (`sheetEdge`) that moves. So a row can be handed another task, or
/// the rows sorted, without the keyboard being anywhere else afterwards.
public sealed partial class ProjectView
{
    private const double SheetHeaderHeight = 34, SheetFooterHeight = 34;
    /// The room after the last column: the header's plus (Columns) is there.
    private const double SheetTail = 36;
    /// Rows kept beyond each end of what is in view.
    private const int SheetBuffer = 6;

    private Grid? sheetRoot;
    private ContentControl sheetKeys = null!;
    private readonly ScrollViewer sheetScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsTabStop = false,
    };
    private readonly Grid sheetBody = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly Canvas sheetFixed = new(), sheetClip = new(), sheetCells = new(), sheetHeaderClip = new();
    private readonly Grid sheetHeader = new() { Height = SheetHeaderHeight };
    private readonly Grid sheetFooter = new() { Height = SheetFooterHeight };
    private readonly Grid sheetEmpty = new() { IsHitTestVisible = false };
    private readonly Grid sheetNewRow = new() { VerticalAlignment = VerticalAlignment.Top };
    private readonly ScrollBar sheetBar = new() { Orientation = Orientation.Horizontal, IndicatorMode = ScrollingIndicatorMode.MouseIndicator, SmallChange = 48 };
    private StackPanel sheetHeaderCells = new();
    private readonly Border sheetHeaderLine = new() { Width = 2, Height = SheetHeaderHeight, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    /// The active cell's edge: one element, moved by its Translation, in the canvas of the active cell's part.
    private readonly Border sheetEdge = new() { BorderThickness = new Thickness(2), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private Canvas? sheetEdgeIn;
    /// The one text field titles are edited in, laid over the row whose title it holds.
    private readonly TextBox sheetEditor = new()
    {
        Visibility = Visibility.Collapsed, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13,
        BorderThickness = new Thickness(0), MinHeight = 0, CornerRadius = new CornerRadius(0),
    };
    private string? sheetEditingId;
    private TextBlock? sheetCount, sheetLate;
    private readonly Dictionary<int, SheetRowView> sheetRealized = new();
    private readonly Stack<SheetRowView> sheetFree = new();
    private readonly List<SheetRowView> sheetViews = new();
    private List<TaskItem> sheetTasks = new();
    private Dictionary<string, int> sheetIndex = new();
    /// The columns after the first, as shown: each with its width and where it begins.
    private List<(SheetColumn Column, double Width, double Left)> sheetColumns = new();
    private double sheetTitleWidth, sheetTitleLeast = SheetColumn.Title.DefaultWidth();
    /// How far the cells are scrolled sideways.
    private double sheetX;
    private double sheetCovered;
    private bool sheetCompact;
    private string? sheetProjectId, sheetLook, sheetShape, sheetHeaderStamp;
    private (string TaskId, SheetColumn Column)? sheetActive;
    /// The row a Shift-arrow or Shift-click counts from: the rows from it to the active one are chosen.
    private string? sheetAnchorId;

    private double SheetRowHeight => sheetCompact ? 30 : 36;

    /// The first column and the shown ones after it.
    private List<SheetColumn> SheetAllColumns => sheetColumns.Select(column => column.Column).Prepend(SheetColumn.Title).ToList();

    private void SheetSetup()
    {
        var root = sheetRoot = new Grid { Padding = new Thickness(0, 0, sheetCovered, 0) }.Id("sheet", "Table");
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        sheetHeader.ColumnDefinitions.Add(new ColumnDefinition());
        sheetHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sheetHeader.BorderThickness = new Thickness(0, 0, 0, 1);
        // Tab stops once on the header; Left and Right move along it.
        sheetHeader.TabFocusNavigation = KeyboardNavigationMode.Once;
        Grid.SetColumn(sheetHeaderClip, 1);
        sheetHeader.Children.Add(sheetHeaderClip);

        sheetBody.ColumnDefinitions.Add(new ColumnDefinition());
        sheetBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        sheetBody.Children.Add(sheetFixed);
        Grid.SetColumn(sheetClip, 1);
        sheetBody.Children.Add(sheetClip);
        sheetClip.Children.Add(sheetCells);
        Grid.SetColumnSpan(sheetNewRow, 2);
        sheetBody.Children.Add(sheetNewRow);
        // The title's field stays in the first column's canvas for good; it is shown over a row and hidden again.
        Canvas.SetZIndex(sheetEditor, 3);
        sheetFixed.Children.Add(sheetEditor.Id("sheet-rename", "Title"));
        Canvas.SetZIndex(sheetEdge, 2);
        sheetScroll.Content = sheetBody;

        // The rows take the keyboard as one: the active cell is this page's own state, not an element.
        sheetKeys = new ContentControl
        {
            Content = sheetScroll,
            IsTabStop = true,
            UseSystemFocusVisuals = false,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        }.Id("sheet-cells", "Tasks");
        sheetKeys.KeyDown += SheetKey;
        sheetKeys.CharacterReceived += SheetTyped;
        sheetKeys.PointerPressed += (_, _) => sheetKeys.Focus(FocusState.Pointer);
        sheetKeys.GotFocus += (_, e) =>
        {
            // The keyboard arrives on the table: the first cell is the active one until another is.
            if (ReferenceEquals(e.OriginalSource, sheetKeys) && sheetActive is null && sheetTasks.Count > 0) SheetActivate(sheetTasks[0].Id, SheetColumn.Title);
        };

        root.Children.Add(sheetHeader);
        Grid.SetRow(sheetKeys, 1);
        root.Children.Add(sheetKeys);
        Grid.SetRow(sheetEmpty, 1);
        root.Children.Add(sheetEmpty);
        Grid.SetRow(sheetBar, 2);
        root.Children.Add(sheetBar);
        Grid.SetRow(sheetFooter, 3);
        root.Children.Add(sheetFooter);

        // What is outside the part in view is cut off, not drawn over the first column.
        sheetClip.SizeChanged += (_, e) =>
        {
            sheetClip.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            SheetFitBar();
        };
        sheetHeaderClip.SizeChanged += (_, e) => sheetHeaderClip.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        sheetHeader.SizeChanged += (_, _) => SheetFitTitle();
        sheetScroll.ViewChanged += (_, _) => SheetRealize();
        sheetScroll.SizeChanged += (_, _) => SheetRealize();
        sheetBar.ValueChanged += (_, e) => SheetScrollTo(e.NewValue);

        // Sideways: a tilted wheel, two fingers on a touchpad, or Shift with the wheel. Inside the
        // viewer, so it gets the wheel before the viewer takes it for up and down.
        void Wheel(object sender, PointerRoutedEventArgs e)
        {
            var wheel = e.GetCurrentPoint(root).Properties;
            if (!wheel.IsHorizontalMouseWheel && !e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) return;
            SheetScrollTo(sheetX + (wheel.IsHorizontalMouseWheel ? wheel.MouseWheelDelta : -wheel.MouseWheelDelta));
            e.Handled = true;
        }
        sheetBody.PointerWheelChanged += Wheel;
        sheetHeader.PointerWheelChanged += Wheel;

        sheetHeader.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
            FocusManager.TryMoveFocus(e.Key == VirtualKey.Left ? FocusNavigationDirection.Left : FocusNavigationDirection.Right, new FindNextElementOptions { SearchRoot = sheetHeader });
            e.Handled = true;
        };

        // The active cell's edge is its frame, and the title stays where it is while it is written.
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            sheetEditor.Resources["TextControlBackground" + state] = Ui.PageBackground;
            sheetEditor.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
        // Return saves and goes down, Tab saves and goes right, Escape leaves the title as it was.
        sheetEditor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape or VirtualKey.Tab)) return;
            e.Handled = true;
            var id = sheetEditingId;
            SheetEndEdit(save: e.Key != VirtualKey.Escape);
            sheetKeys.Focus(FocusState.Programmatic);
            if (id is null || !sheetIndex.TryGetValue(id, out var row)) return;
            if (e.Key == VirtualKey.Enter) SheetMoveTo(row + 1, 0);
            else if (e.Key == VirtualKey.Tab) SheetMoveTo(row, MainWindow.ShiftIsDown() ? 0 : 1);
        };
        sheetEditor.LostFocus += (_, _) => SheetEndEdit(save: true);
    }

    /// The parts that are kept take the theme's brushes again, and the rows are made anew in them.
    private void SheetDress()
    {
        sheetCompact = Settings.Choice(SettingKey.Density, CardDensity.Comfortable) == CardDensity.Compact;
        (sheetShape, sheetHeaderStamp) = (null, null);
        sheetHeader.Background = Ui.Sunk;
        sheetHeader.BorderBrush = Ui.Line;
        sheetHeaderLine.Background = Ui.TextPrimary;
        sheetEdge.BorderBrush = Ui.Accent;
        // A row shows the pointer over it; the buttons that are its cells don't.
        foreach (var key in new[] { "ButtonBackgroundPointerOver", "ButtonBackgroundPressed" }) sheetBody.Resources[key] = Ui.Transparent;
        foreach (var key in new[] { "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed" }) sheetBody.Resources[key] = Ui.Line;

        TextBlock Words() => Ui.Small("", Ui.TextSecondary);
        FrameworkElement Hint(string key, string does) => Ui.Row(6,
            new Border
            {
                Child = Ui.Small(key, Ui.TextSecondary),
                Background = Ui.Sunk,
                BorderBrush = Ui.StrongLine,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0, 5, 1),
            },
            Ui.Small(does, Ui.TextSecondary));
        sheetCount = Words().Id("sheet-count");
        sheetLate = Words().Id("sheet-late").Margin(18, 0, 0, 0);
        var footer = Ui.Columns("auto,auto,*,auto,auto", sheetCount, sheetLate, null, Hint("Enter", "Edit cell"), Hint("Space", "Open task").Margin(18, 0, 0, 0));
        footer.VerticalAlignment = VerticalAlignment.Center;
        sheetFooter.Children.Clear();
        sheetFooter.Children.Add(footer);
        sheetFooter.Background = Ui.PageBackground;
        sheetFooter.BorderBrush = Ui.Line;
        sheetFooter.BorderThickness = new Thickness(0, 1, 0, 0);
        sheetFooter.Padding = new Thickness(24, 0, 24, 0);
        sheetNewRow.BorderBrush = Ui.Line;
        sheetNewRow.BorderThickness = new Thickness(0, 0, 0, 1);
    }

    private FrameworkElement SpreadsheetLayout()
    {
        if (sheetRoot is null) SheetSetup();
        var root = sheetRoot!;
        if (sheetProjectId != Model.SelectedProject?.Id)
        {
            sheetProjectId = Model.SelectedProject?.Id;
            (sheetX, sheetActive, sheetAnchorId) = (0, null, null);
            SheetHideEditor();
            sheetScroll.ChangeView(null, 0, null, true);
        }
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}|{Settings.Choice(SettingKey.Density, CardDensity.Comfortable)}";
        if (look != sheetLook)
        {
            sheetLook = look;
            SheetDress();
        }

        var widths = Spreadsheet.ParseWidths(Settings.String(SettingKey.SheetWidths));
        var hidden = Spreadsheet.ParseHidden(Settings.String(SettingKey.SheetHidden));
        var order = Spreadsheet.ParseOrder(Settings.String(SettingKey.SheetOrder));
        var sort = Spreadsheet.ParseSort(Settings.String(SettingKey.SheetSort));
        double WidthOf(SheetColumn column) => widths.TryGetValue(column, out var width) ? width : column.DefaultWidth();
        sheetTitleLeast = WidthOf(SheetColumn.Title);
        sheetColumns = new();
        var left = 0.0;
        foreach (var column in order.Where(column => !hidden.Contains(column)))
        {
            sheetColumns.Add((column, WidthOf(column), left));
            left += WidthOf(column);
        }

        // The sort gives the order of the tasks; the rows in view are then filled from it.
        var lanes = Model.Lanes.Select((lane, index) => (lane.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        sheetTasks = Spreadsheet.Sort(Model.Lanes.SelectMany(lane => Model.VisibleTasks(lane)).ToList(), sort,
            task => lanes.GetValueOrDefault(task.LaneId),
            task => Model.ModuleOf(task)?.Name,
            task => string.Join(", ", Model.LabelsOf(task).Select(label => label.Name)));
        sheetIndex = new Dictionary<string, int>(sheetTasks.Count);
        for (var index = 0; index < sheetTasks.Count; index++) sheetIndex[sheetTasks[index].Id] = index;

        // Other columns, widths, or row height: the rows are built again. Anything else only fills them.
        var shape = $"{string.Join(',', sheetColumns.Select(column => $"{column.Column.Key()}:{column.Width}"))}|{SheetRowHeight}|{IdWidth()}";
        if (shape != sheetShape)
        {
            sheetShape = shape;
            SheetDropRows();
        }
        var header = $"{shape}|{Spreadsheet.FormatSort(sort)}|{sheetTitleLeast}|{string.Join(',', order)}|{string.Join(',', hidden)}";
        if (header != sheetHeaderStamp)
        {
            sheetHeaderStamp = header;
            SheetBuildHeader(sort, hidden, widths, order);
        }
        SheetFitTitle();

        var rowHeight = SheetRowHeight;
        // The last row is New task; with its field open it is as tall as a text field needs.
        var newRow = SheetBuildNewRow() ? Math.Max(rowHeight, 40) : rowHeight;
        sheetBody.Height = sheetTasks.Count * rowHeight + newRow;
        sheetCells.Width = left + SheetTail;
        (sheetEditor.Height, sheetNewRow.Height) = (rowHeight - 5, newRow);
        sheetEditor.Padding = new Thickness(0, (rowHeight - 5 - 18) / 2, 0, 0);
        sheetNewRow.Margin = new Thickness(0, sheetTasks.Count * rowHeight, 0, 0);

        if (sheetActive is { } active)
        {
            // The active cell follows its task through a sort; a task or a column that is gone takes it along.
            if (!sheetIndex.ContainsKey(active.TaskId)) (sheetActive, sheetAnchorId) = (null, null);
            else if (active.Column != SheetColumn.Title && sheetColumns.All(column => column.Column != active.Column)) sheetActive = (active.TaskId, SheetColumn.Title);
        }
        if (sheetAnchorId is { } anchor && !sheetIndex.ContainsKey(anchor)) sheetAnchorId = null;

        // Rename, from the task's menu or Ctrl+Shift+R, is the title's field here.
        var renaming = Model.RenamingTaskId;
        if (sheetEditingId is not null && renaming != sheetEditingId) SheetHideEditor();
        if (sheetEditingId is { } editing && sheetIndex.TryGetValue(editing, out var at)) Canvas.SetTop(sheetEditor, at * rowHeight + 2);
        else if (renaming is not null && sheetIndex.TryGetValue(renaming, out var row)) SheetEditTitle(sheetTasks[row], null);

        SheetRealize(refill: true);
        SheetPlaceEdge(glide: false);

        sheetEmpty.Children.Clear();
        if (sheetTasks.Count == 0)
        {
            sheetEmpty.Children.Add(States.NoTasks(shell).Id("sheet-empty"));
        }

        var late = sheetTasks.Count(task => task.Status != TaskStatus.Done && task.DueDate is { } due && Day.IsOverdue(due));
        if (sheetCount is not null) sheetCount.Text = sheetTasks.Count == 1 ? "1 task" : $"{sheetTasks.Count} tasks";
        if (sheetLate is not null) (sheetLate.Text, sheetLate.Foreground) = (late == 0 ? "" : $"{late} late", Ui.TextSecondary);
        SheetFitBar();
        return root;
    }

    /// The first column fills what the others leave, and on a narrow page gives way so some of them always show.
    private void SheetFitTitle()
    {
        var room = sheetHeader.ActualWidth > 0 ? sheetHeader.ActualWidth : Math.Max(0, content.ActualWidth - sheetCovered);
        var others = sheetColumns.Sum(column => column.Width) + SheetTail;
        var least = room > 0 ? Math.Min(sheetTitleLeast, Math.Max(160, room * 0.55)) : sheetTitleLeast;
        var width = Math.Max(least, room - others);
        if (Math.Abs(width - sheetTitleWidth) < 0.5) return;
        sheetTitleWidth = width;
        sheetBody.ColumnDefinitions[0].Width = new GridLength(width);
        sheetHeader.ColumnDefinitions[0].Width = new GridLength(width);
        foreach (var view in sheetViews) view.Fixed.Width = width;
        SheetFitBar();
        SheetPlaceEdge(glide: false);
    }

    /// How much of the page's right the open task panel lies over: the table ends before it.
    private void SheetCovered(double width)
    {
        sheetCovered = width;
        if (sheetRoot is not null) sheetRoot.Padding = new Thickness(0, 0, width, 0);
    }

    private void SheetScrollTo(double x)
    {
        x = Math.Clamp(x, 0, sheetBar.Maximum);
        sheetX = x;
        Canvas.SetLeft(sheetCells, -x);
        Canvas.SetLeft(sheetHeaderCells, -x);
        if (Math.Abs(sheetBar.Value - x) > 0.5) sheetBar.Value = x;
    }

    /// The bar under the table: as long as the columns that don't fit.
    private void SheetFitBar()
    {
        var view = sheetClip.ActualWidth;
        var total = sheetColumns.Sum(column => column.Width) + SheetTail;
        // The first column takes what is left to a fraction of a pixel, which is nothing to scroll to.
        sheetBar.Maximum = view > 0 && total - view >= 1 ? total - view : 0;
        sheetBar.ViewportSize = Math.Max(view, 1);
        sheetBar.LargeChange = Math.Max(view, 1);
        sheetBar.Visibility = sheetBar.Maximum > 0 ? Visibility.Visible : Visibility.Collapsed;
        SheetScrollTo(sheetX);
    }

    // ── Rows ────────────────────────────────────────────────────────────────────────────────────

    /// Gives the rows in view, and a few beyond, a row each: one that scrolled away where there is
    /// one, a new one where not. With `refill` the rows that stay are filled again (the tasks changed).
    private void SheetRealize(bool refill = false)
    {
        var rowHeight = SheetRowHeight;
        var height = sheetScroll.ViewportHeight > 0 ? sheetScroll.ViewportHeight : 900;
        var first = Math.Max(0, (int)(sheetScroll.VerticalOffset / rowHeight) - SheetBuffer);
        var last = Math.Min(sheetTasks.Count - 1, (int)((sheetScroll.VerticalOffset + height) / rowHeight) + SheetBuffer);
        foreach (var index in sheetRealized.Keys.Where(index => index < first || index > last).ToList())
        {
            sheetRealized[index].Rest();
            sheetFree.Push(sheetRealized[index]);
            sheetRealized.Remove(index);
        }
        for (var index = first; index <= last; index++)
        {
            var had = sheetRealized.TryGetValue(index, out var view);
            if (had && !refill) continue;
            if (!had)
            {
                view = sheetFree.Count > 0 ? sheetFree.Pop() : new SheetRowView(this);
                sheetRealized[index] = view;
                Canvas.SetTop(view.Fixed, index * rowHeight);
                Canvas.SetTop(view.Cells, index * rowHeight);
            }
            view!.Fill(sheetTasks[index], index);
        }
    }

    private void SheetDropRows()
    {
        foreach (var view in sheetViews)
        {
            sheetFixed.Children.Remove(view.Fixed);
            sheetCells.Children.Remove(view.Cells);
        }
        sheetViews.Clear();
        sheetRealized.Clear();
        sheetFree.Clear();
    }

    /// A cell's AutomationId: the ids the cells have had since they were chips.
    private static string SheetCellName(SheetColumn column, string id) => column switch
    {
        SheetColumn.Status => $"chip-status-{id}",
        SheetColumn.Priority => $"chip-priority-{id}",
        SheetColumn.Type => $"chip-type-{id}",
        SheetColumn.Module => $"chip-module-{id}",
        SheetColumn.Labels => $"chip-labels-{id}",
        _ => $"sheet-{column.Key()}-{id}",
    };

    /// The year shows only where the day alone could be read as another one: half a year away or more.
    private static string SheetDate(string? day) => Day.Date(day) is not { } date ? ""
        : date.ToString(Math.Abs((date - Day.Now()).TotalDays) < 183 ? "MMM d" : "MMM d, yyyy", CultureInfo.CurrentCulture);

    /// Writes a task's value into a cell: its text and ink, and its icon when that differs.
    private void SheetShow(SheetCellView cell, TaskItem task, string id)
    {
        var done = task.Status == TaskStatus.Done;
        string text = "", key = "";
        Brush ink = Ui.TextPrimary;
        Func<UIElement?>? icon = null;
        switch (cell.Column)
        {
            case SheetColumn.Status:
                var lane = Model.Lanes.FirstOrDefault(other => other.Id == task.LaneId);
                (text, key) = (lane?.Name ?? task.Status.Title(), $"{lane?.Id}|{task.Status}");
                icon = () => lane is null ? Parts.StatusIcon(task.Status) : Parts.LaneIcon(Model, lane);
                break;
            case SheetColumn.Priority:
                // The one empty value that says so: a priority is always one of five.
                (text, key) = (task.Priority == Priority.None ? "None" : task.Priority.Title(), $"{task.Priority}|{done}");
                if (task.Priority == Priority.None) ink = Ui.TextTertiary;
                icon = () => Parts.PriorityIcon(task.Priority, 14, done);
                break;
            case SheetColumn.Type:
                (text, key) = (task.Kind.Title(), task.Kind.ToString());
                icon = () => Ui.Icon(task.Kind.Icon(), 14, Ui.TextPrimary);
                break;
            case SheetColumn.Labels:
                var labels = Model.LabelsOf(task);
                if (labels.Count == 0) break;
                (text, key) = (labels.Count > 1 ? $"{labels[0].Name} +{labels.Count - 1}" : labels[0].Name, $"dot|{labels[0].Color}");
                icon = () => Ui.Dot(Theme.Label(labels[0].Color), 7);
                break;
            case SheetColumn.Module:
                text = Model.ModuleOf(task)?.Name ?? "";
                break;
            case SheetColumn.Due:
                var today = !done && task.DueDate == Day.Today;
                var late = !done && task.DueDate is { } due && Day.IsOverdue(due);
                (text, ink) = (today ? "Today" : SheetDate(task.DueDate), late ? Ui.Late : today ? Ui.Today : Ui.TextPrimary);
                break;
            case SheetColumn.Start:
                text = SheetDate(task.StartDate);
                break;
            case SheetColumn.Created:
                (text, ink) = (Day.FromMillis(task.CreatedAt).ToString("MMM d, yyyy", CultureInfo.CurrentCulture), Ui.TextSecondary);
                break;
            case SheetColumn.Completed:
                (text, ink) = (task.CompletedAt is { } completed ? Day.FromMillis(completed).ToString("MMM d, yyyy", CultureInfo.CurrentCulture) : "", Ui.TextSecondary);
                break;
            case SheetColumn.Commit:
                var made = DateTimeOffset.TryParse(task.CommitDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                    ? at.LocalDateTime.ToString("MMM d, yyyy", CultureInfo.CurrentCulture) : "";
                var hash = Spreadsheet.ShortCommit(task.CommitId);
                (text, ink) = (made.Length > 0 && hash.Length > 0 ? $"{hash} \u00B7 {made}" : hash, Ui.TextSecondary);
                break;
        }
        cell.Label.Text = text;
        cell.Label.Foreground = ink;
        if (key != cell.IconKey)
        {
            cell.IconKey = key;
            cell.Icon.Child = icon?.Invoke();
            cell.Icon.Width = cell.Column == SheetColumn.Status ? 16 : 14;
            cell.Icon.Visibility = icon is null ? Visibility.Collapsed : Visibility.Visible;
        }
        // A screen reader is told the column, the value, and the task.
        cell.Id(SheetCellName(cell.Column, id), $"{cell.Column.Title()}: {(text.Length == 0 ? "none" : text)}, {id} {task.Title}");
    }

    /// The button that is one cell: an icon and a text, as wide as its column.
    private sealed class SheetCellView : Button
    {
        public readonly SheetColumn Column;
        public readonly Border Icon = new() { Height = 16, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        public readonly TextBlock Label = Ui.Text("", 13);
        public string IconKey = "";

        public SheetCellView(SheetColumn column, double width)
        {
            Column = column;
            Width = width;
            Label.TextTrimming = TextTrimming.CharacterEllipsis;
            Label.VerticalAlignment = VerticalAlignment.Center;
            if (column == SheetColumn.Commit) Label.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            Content = Ui.Columns("auto,*", Icon, Label);
            VerticalAlignment = VerticalAlignment.Stretch;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            Padding = new Thickness(10, 0, 10, 0);
            MinWidth = 0;
            MinHeight = 0;
            Background = Ui.Transparent;
            BorderBrush = Ui.Line;
            // A line below each row and right of each column, and nothing else.
            BorderThickness = new Thickness(0, 0, 1, 1);
            CornerRadius = new CornerRadius(0);
            // The table has the keyboard, not its cells.
            IsTabStop = false;
        }
    }

    /// One row as its two parts: the fixed first column, and the cells that scroll sideways. Built
    /// once for the columns as they are, and filled with a task each time it is handed one.
    private sealed class SheetRowView
    {
        private readonly ProjectView view;
        public readonly Grid Fixed;
        public readonly StackPanel Cells;
        public readonly Button Open;
        public readonly List<SheetCellView> Columns = new();
        private readonly TextBlock id, title;
        private string stamp = "";
        private bool hovered, selected, chosen;

        public TaskItem? Task { get; private set; }

        public SheetRowView(ProjectView view)
        {
            this.view = view;
            var height = view.SheetRowHeight;
            id = Ui.Small("");
            id.Width = view.IdWidth();
            id.Margin = new Thickness(0, 0, 7, 0);
            id.VerticalAlignment = VerticalAlignment.Center;
            title = Ui.Text("", 13, FontWeights.Medium);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.VerticalAlignment = VerticalAlignment.Center;
            Open = new Button
            {
                Content = Ui.Columns("auto,*", id, title),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(24, 0, 10, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                IsTabStop = false,
            };
            Open.Click += (_, _) =>
            {
                if (Task is { } task) view.SheetClick(task, SheetColumn.Title);
            };
            Open.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                if (Task is not { } task) return;
                view.SheetActivate(task.Id, SheetColumn.Title);
                view.SheetEdit(null);
            };
            Fixed = new Grid { Width = view.sheetTitleWidth, Height = height, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 1, 1), Background = Ui.Transparent };
            Fixed.Children.Add(Open);

            Cells = new StackPanel { Orientation = Orientation.Horizontal, Height = height, Background = Ui.Transparent };
            foreach (var (column, width, _) in view.sheetColumns)
            {
                var cell = new SheetCellView(column, width);
                cell.Click += (_, _) =>
                {
                    if (Task is { } task) view.SheetClick(task, column);
                };
                Columns.Add(cell);
                Cells.Children.Add(cell);
            }
            Cells.Children.Add(new Border { Width = SheetTail, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1) });

            Cursors.Menu[Fixed] = Parts.TaskMenu(view.shell, () => Task!);
            Cursors.Menu[Cells] = Parts.TaskMenu(view.shell, () => Task!);
            foreach (var part in new FrameworkElement[] { Fixed, Cells })
            {
                part.PointerEntered += (_, _) => Dress(hovered = true);
                part.PointerExited += (_, _) => Dress(hovered = false);
            }
            view.sheetFixed.Children.Add(Fixed);
            view.sheetCells.Children.Add(Cells);
            view.sheetViews.Add(this);
        }

        private void Dress(bool hover)
        {
            var back = chosen ? Ui.AccentWash : selected ? Ui.Selected : hover ? Ui.Hover : Ui.Transparent;
            (Fixed.Background, Cells.Background) = (back, back);
        }

        public void Fill(TaskItem task, int index)
        {
            var model = view.Model;
            var key = model.Identifier(task);
            var labels = model.LabelsOf(task);
            var showsId = view.Settings.Bool(SettingKey.ShowTaskId);
            var now = string.Join('|', key, task.Id, task.Title, task.LaneId, model.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId)?.Name, task.Status,
                task.Priority, task.Kind, task.StartDate, task.DueDate, model.ModuleOf(task)?.Name, string.Join(',', labels.Select(label => label.Name + label.Color)),
                task.CreatedAt, task.CompletedAt, task.CommitId, task.CommitDate, Day.Today, showsId, model.SelectedTaskId == task.Id, view.SheetIsChosen(index));
            (Fixed.Visibility, Cells.Visibility) = (Visibility.Visible, Visibility.Visible);
            Task = task;
            if (now == stamp) return;
            stamp = now;
            (selected, chosen) = (model.SelectedTaskId == task.Id, view.SheetIsChosen(index));
            id.Text = key;
            id.Visibility = showsId ? Visibility.Visible : Visibility.Collapsed;
            title.Text = task.Title;
            ToolTipService.SetToolTip(Open, task.Title);
            Open.Id($"sheet-open-{key}", $"{key} {task.Title}");
            Cells.Id($"sheet-row-{key}", $"{key} {task.Title}");
            foreach (var cell in Columns) view.SheetShow(cell, task, key);
            Dress(hovered);
        }

        /// Out of the view: out of the tree a test or a screen reader walks, too.
        public void Rest()
        {
            (Task, stamp, hovered) = (null, "", false);
            (Fixed.Visibility, Cells.Visibility) = (Visibility.Collapsed, Visibility.Collapsed);
        }
    }

    // ── The active cell ─────────────────────────────────────────────────────────────────────────

    /// The first and last row of the chosen ones, when more than the active row is chosen.
    private (int First, int Last)? SheetRange() =>
        sheetActive is { } active && sheetAnchorId is { } anchor && anchor != active.TaskId
        && sheetIndex.TryGetValue(active.TaskId, out var to) && sheetIndex.TryGetValue(anchor, out var from)
            ? (Math.Min(from, to), Math.Max(from, to)) : null;

    private bool SheetIsChosen(int index) => SheetRange() is { } range && index >= range.First && index <= range.Last;

    /// Makes a cell the active one. With `extend` the rows from where the choosing began to this one are chosen.
    private void SheetActivate(string taskId, SheetColumn column, bool extend = false, bool glide = false)
    {
        var chose = sheetAnchorId is not null;
        sheetAnchorId = extend ? sheetAnchorId ?? sheetActive?.TaskId ?? taskId : null;
        sheetActive = (taskId, column);
        SheetPlaceEdge(glide);
        SheetKeepInView();
        if (chose || sheetAnchorId is not null) SheetRealize(refill: true);
        if (sheetIndex.TryGetValue(taskId, out var row) && FrameworkElementAutomationPeer.CreatePeerForElement(sheetKeys) is { } peer)
        {
            // The keyboard stays on the table, so a screen reader is told the cell it moved to.
            var task = sheetTasks[row];
            var value = column == SheetColumn.Title ? "" : SheetText(task, column) is { Length: > 0 } text ? $"{column.Title()}: {text}, " : $"{column.Title()}: none, ";
            peer.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.ImportantMostRecent,
                $"{value}{Model.Identifier(task)} {task.Title}", "sheet-cell");
        }
    }

    /// The edge goes to the active cell: in 80 ms to a neighbour, at once anywhere else.
    private void SheetPlaceEdge(bool glide)
    {
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row))
        {
            sheetEdge.Visibility = Visibility.Collapsed;
            return;
        }
        var first = active.Column == SheetColumn.Title;
        var at = sheetColumns.FindIndex(column => column.Column == active.Column);
        if (!first && at < 0) return;
        var into = first ? sheetFixed : sheetCells;
        if (!ReferenceEquals(into, sheetEdgeIn))
        {
            // The first column and the others are two canvases: the edge is in the active cell's own.
            sheetEdgeIn?.Children.Remove(sheetEdge);
            into.Children.Add(sheetEdge);
            (sheetEdgeIn, glide) = (into, false);
        }
        glide &= sheetEdge.Visibility == Visibility.Visible;
        // Inside the cell's two lines, so nothing shifts.
        (sheetEdge.Width, sheetEdge.Height) = (Math.Max(0, (first ? sheetTitleWidth : sheetColumns[at].Width) - 1), SheetRowHeight - 1);
        sheetEdge.Visibility = Visibility.Visible;
        Motion.Slide(sheetEdge, first ? 0 : (float)sheetColumns[at].Left, glide ? 80 : 1, null, (float)(row * SheetRowHeight));
    }

    /// Scrolls just enough to show the active cell.
    private void SheetKeepInView()
    {
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row)) return;
        var (top, height) = (row * SheetRowHeight, SheetRowHeight);
        if (sheetScroll.ViewportHeight > 0)
        {
            if (top < sheetScroll.VerticalOffset) sheetScroll.ChangeView(null, top, null, true);
            else if (top + height > sheetScroll.VerticalOffset + sheetScroll.ViewportHeight) sheetScroll.ChangeView(null, top + height - sheetScroll.ViewportHeight, null, true);
        }
        var at = sheetColumns.FindIndex(column => column.Column == active.Column);
        if (at < 0 || sheetClip.ActualWidth <= 0) return;
        var (left, width) = (sheetColumns[at].Left, sheetColumns[at].Width);
        if (left < sheetX) SheetScrollTo(left);
        else if (left + width > sheetX + sheetClip.ActualWidth) SheetScrollTo(left + width - sheetClip.ActualWidth);
    }

    /// To a row and a column by their numbers (the first column is 0), kept inside the table.
    private void SheetMoveTo(int row, int column, bool extend = false, bool glide = false)
    {
        if (sheetTasks.Count == 0) return;
        var columns = SheetAllColumns;
        SheetActivate(sheetTasks[Math.Clamp(row, 0, sheetTasks.Count - 1)].Id, columns[Math.Clamp(column, 0, columns.Count - 1)], extend, glide);
    }

    /// A click on a cell makes it the active one; a click on the active cell edits it. The first
    /// column's cell opens the task, as its title always did. With Shift the rows up to it are chosen.
    private void SheetClick(TaskItem task, SheetColumn column)
    {
        sheetKeys.Focus(FocusState.Programmatic);
        if (MainWindow.ShiftIsDown())
        {
            SheetActivate(task.Id, column, extend: true);
            return;
        }
        var was = sheetActive;
        SheetActivate(task.Id, column);
        if (column == SheetColumn.Title) Model.SelectedTaskId = task.Id;
        else if (was == (task.Id, column)) SheetEdit(null);
    }

    private void SheetKey(object sender, KeyRoutedEventArgs e)
    {
        // A text field in the table (a title, New task) has its own keys.
        if (e.OriginalSource is TextBox || sheetTasks.Count == 0) return;
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row))
        {
            if (e.Key is not (VirtualKey.Up or VirtualKey.Down or VirtualKey.Left or VirtualKey.Right or VirtualKey.Enter)) return;
            SheetMoveTo(0, 0);
            e.Handled = true;
            return;
        }
        var held = (Ctrl: ListHeld(VirtualKey.Control), Shift: ListHeld(VirtualKey.Shift), Alt: ListHeld(VirtualKey.Menu));
        if (held.Alt) return;
        var columns = SheetAllColumns;
        var column = Math.Max(0, columns.IndexOf(active.Column));
        var page = Math.Max(1, (int)(sheetScroll.ViewportHeight / SheetRowHeight) - 1);
        var handled = true;
        switch (e.Key)
        {
            case VirtualKey.Up when !held.Ctrl:
                SheetMoveTo(row - 1, column, held.Shift, glide: true);
                break;
            case VirtualKey.Down when !held.Ctrl:
                SheetMoveTo(row + 1, column, held.Shift, glide: true);
                break;
            case VirtualKey.Left when !held.Ctrl && !held.Shift:
                SheetMoveTo(row, column - 1, glide: true);
                break;
            case VirtualKey.Right when !held.Ctrl && !held.Shift:
                SheetMoveTo(row, column + 1, glide: true);
                break;
            case VirtualKey.Home:
                SheetMoveTo(held.Ctrl ? 0 : row, 0, held.Shift && held.Ctrl);
                break;
            case VirtualKey.End:
                SheetMoveTo(held.Ctrl ? sheetTasks.Count - 1 : row, held.Ctrl ? column : columns.Count - 1, held.Shift && held.Ctrl);
                break;
            case VirtualKey.PageUp:
                SheetMoveTo(row - page, column, held.Shift);
                break;
            case VirtualKey.PageDown:
                SheetMoveTo(row + page, column, held.Shift);
                break;
            case VirtualKey.Enter when !held.Ctrl:
            case VirtualKey.F2:
                SheetEdit(null);
                break;
            case VirtualKey.Space when !held.Ctrl:
                Model.SelectedTaskId = active.TaskId;
                break;
            case VirtualKey.Delete:
                SheetClear();
                break;
            case VirtualKey.C when held.Ctrl && !held.Shift:
                SheetCopy();
                break;
            case VirtualKey.V when held.Ctrl && !held.Shift:
                _ = SheetPaste();
                break;
            case VirtualKey.Escape when sheetAnchorId is not null:
                SheetActivate(active.TaskId, active.Column);
                break;
            default:
                handled = false;
                break;
        }
        e.Handled = handled;
    }

    /// Typing on a cell starts editing it, with what was typed.
    private void SheetTyped(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox || sheetEditingId is not null || sheetActive is null) return;
        if (char.IsControl(e.Character) || char.IsWhiteSpace(e.Character) || ListHeld(VirtualKey.Control) || ListHeld(VirtualKey.Menu)) return;
        // A number on a cell with a list opens the list, where 1 to 9 take a row; anywhere else it is the first thing typed.
        var lists = sheetActive.Value.Column is SheetColumn.Status or SheetColumn.Priority or SheetColumn.Type or SheetColumn.Module or SheetColumn.Labels;
        SheetEdit(lists && char.IsDigit(e.Character) ? null : e.Character.ToString());
        e.Handled = true;
    }

    // ── Editing ─────────────────────────────────────────────────────────────────────────────────

    private string SheetText(TaskItem task, SheetColumn column) =>
        Spreadsheet.Text(column, task, Model.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId)?.Name ?? "",
            Model.ModuleOf(task)?.Name, Model.LabelsOf(task).Select(label => label.Name));

    /// Where a list opens for the active cell: under it, in the table (which is kept; a row is handed on).
    private Point SheetUnder()
    {
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row)) return new Point(0, SheetHeaderHeight);
        var at = sheetColumns.FindIndex(column => column.Column == active.Column);
        var x = at < 0 ? 0 : sheetTitleWidth + sheetColumns[at].Left - sheetX;
        return new Point(Math.Max(0, x), SheetHeaderHeight + (row + 1) * SheetRowHeight - sheetScroll.VerticalOffset + 2);
    }

    /// Enter, F2, a click on the active cell, or typing (`typed` is what was): the title in its
    /// field, a value from a list of its own, a date from the calendar or as words.
    private void SheetEdit(string? typed)
    {
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row)) return;
        var (id, column) = active;
        var first = sheetTasks[row];
        var project = first.ProjectId;
        TaskItem? Now() => Model.Tasks.FirstOrDefault(task => task.Id == id);
        // A value picked: saved, and the cell below is the active one, as after Return in any table.
        var below = row + 1 < sheetTasks.Count ? sheetTasks[row + 1].Id : null;
        void Then(Action<TaskItem> change)
        {
            if (Now() is { } task) change(task);
            if (below is not null && sheetIndex.ContainsKey(below)) SheetActivate(below, column);
        }
        void Closed() => sheetKeys.Focus(FocusState.Programmatic);
        void List(string name, Func<IReadOnlyList<PickList.Row>> rows, bool stays = false, bool quiet = false) =>
            PickList.Show(sheetRoot!, name, rows, SheetUnder(), stays, Closed, typed: typed, quiet: quiet);
        switch (column)
        {
            case SheetColumn.Title:
                SheetEditTitle(first, typed);
                break;
            case SheetColumn.Status:
                List("Status", () => Picks.Status(Model, Model.LanesFor(project), lane => Now()?.LaneId == lane.Id, lane => Then(task => Model.MoveWithUndo(task, lane, 0))));
                break;
            case SheetColumn.Priority:
                List("Priority", () => Picks.Priority(value => Now()?.Priority == value, value => Then(task => Model.SetPriority(value, task))), quiet: true);
                break;
            case SheetColumn.Type:
                List("Type", () => Picks.Kind(kind => Now()?.Kind == kind, kind => Then(task => Model.Save(task with { Kind = kind }))), quiet: true);
                break;
            case SheetColumn.Module:
                List("Module", () => Picks.Module(shell, project, id => Now()?.ModuleId == id, id => Then(task => Model.Save(task with { ModuleId = id }))));
                break;
            case SheetColumn.Labels:
                // Several labels can be on, so the list stays open and each pick turns one on or off.
                List("Label", () => Picks.Labels(shell, project, label => Now()?.LabelIds.Contains(label.Id) == true, label =>
                {
                    if (Now() is { } task) Model.ToggleLabel(label, task);
                }, Now()?.LabelIds.Count > 0, () => Then(task => Model.SetLabels(task, []))), stays: true);
                break;
            case SheetColumn.Start or SheetColumn.Due:
                var start = column == SheetColumn.Start;
                Picks.Day(sheetRoot!, SheetUnder(), "sheet-date", start ? "Start date" : "Due date", start ? first.StartDate : first.DueDate,
                    value => Then(task => Model.Save(start ? task with { StartDate = value } : task with { DueDate = value })), Closed, typed);
                break;
        }
    }

    /// The title's field over its row, with the title, or with what was typed to start it.
    private void SheetEditTitle(TaskItem task, string? typed)
    {
        if (!sheetIndex.TryGetValue(task.Id, out var row)) return;
        sheetEditingId = task.Id;
        sheetEditor.Text = typed ?? task.Title;
        AutomationProperties.SetName(sheetEditor, $"Title of {Model.Identifier(task)}");
        var left = 24 + IdWidth() + 7;
        Canvas.SetLeft(sheetEditor, left);
        Canvas.SetTop(sheetEditor, row * SheetRowHeight + 2);
        sheetEditor.Width = Math.Max(60, sheetTitleWidth - left - 3);
        sheetEditor.Visibility = Visibility.Visible;
        if (Model.RenamingTaskId != task.Id) Model.RenamingTaskId = task.Id;
        // The row may be far down: it comes into view before its field takes the caret.
        if (sheetScroll.ViewportHeight > 0 && (row * SheetRowHeight < sheetScroll.VerticalOffset || (row + 1) * SheetRowHeight > sheetScroll.VerticalOffset + sheetScroll.ViewportHeight))
            sheetScroll.ChangeView(null, Math.Max(0, row * SheetRowHeight - sheetScroll.ViewportHeight / 2), null, true);
        sheetEditor.UpdateLayout();
        // Shown a moment ago, it may not take the keyboard yet: once more when the page has been laid out.
        if (!sheetEditor.Focus(FocusState.Programmatic)) sheetEditor.DispatcherQueue.TryEnqueue(() => sheetEditor.Focus(FocusState.Programmatic));
        if (typed is null) sheetEditor.SelectAll();
        else sheetEditor.SelectionStart = sheetEditor.Text.Length;
    }

    private void SheetHideEditor()
    {
        sheetEditingId = null;
        sheetEditor.Visibility = Visibility.Collapsed;
    }

    private void SheetEndEdit(bool save)
    {
        if (sheetEditingId is not { } id) return;
        var text = sheetEditor.Text;
        SheetHideEditor();
        // An empty title is refused: the task keeps the one it has.
        if (save && Model.Tasks.FirstOrDefault(task => task.Id == id) is { } task) Model.RenameTask(task, text);
        else Model.RenamingTaskId = null;
    }

    // ── Copy, paste, and Delete ─────────────────────────────────────────────────────────────────

    /// Ctrl+C: the cell, or every chosen row with all its columns, as tab-separated text.
    private void SheetCopy()
    {
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row)) return;
        string Cell(TaskItem task, SheetColumn column) => SheetText(task, column).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        var columns = SheetAllColumns;
        var text = SheetRange() is { } range
            ? string.Join("\r\n", Enumerable.Range(range.First, range.Last - range.First + 1).Select(index => string.Join('\t', columns.Select(column => Cell(sheetTasks[index], column)))))
            : Cell(sheetTasks[row], active.Column);
        Ui.PutOnClipboard(text);
    }

    /// Ctrl+V: the clipboard's rows and columns go in from the active cell, right and down. One
    /// value with several rows chosen goes into that column of each. A value that doesn't fit its
    /// column stops all of it.
    private async Task SheetPaste()
    {
        try
        {
            var clipboard = Clipboard.GetContent();
            if (!clipboard.Contains(StandardDataFormats.Text)) return;
            var block = Spreadsheet.Block(await clipboard.GetTextAsync());
            if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row) || block.Count == 0) return;
            var columns = SheetAllColumns;
            var column = Math.Max(0, columns.IndexOf(active.Column));
            var cells = new List<(TaskItem Task, SheetColumn Column, string Text)>();
            if (block.Count == 1 && block[0].Length == 1 && SheetRange() is { } range)
            {
                for (var index = range.First; index <= range.Last; index++) cells.Add((sheetTasks[index], active.Column, block[0][0]));
            }
            else
            {
                if (row + block.Count > sheetTasks.Count || block.Any(line => column + line.Length > columns.Count))
                {
                    SheetRefuse($"It is {block.Count} rows by {block.Max(line => line.Length)} columns, and from this cell the table has {sheetTasks.Count - row} by {columns.Count - column}.");
                    return;
                }
                for (var line = 0; line < block.Count; line++)
                {
                    for (var cell = 0; cell < block[line].Length; cell++) cells.Add((sheetTasks[row + line], columns[column + cell], block[line][cell]));
                }
            }
            SheetSave(cells, "pasted");
        }
        catch (Exception error)
        {
            // The clipboard is another program's, and this runs after an await: nothing may leave it.
            Model.ErrorMessage = error.Message;
        }
    }

    /// Delete empties the active cell, or that column of every chosen row, where the field may be empty.
    private void SheetClear()
    {
        if (sheetActive is not { } active || !sheetIndex.TryGetValue(active.TaskId, out var row)) return;
        if (active.Column is not (SheetColumn.Priority or SheetColumn.Labels or SheetColumn.Module or SheetColumn.Start or SheetColumn.Due)) return;
        var (first, last) = SheetRange() ?? (row, row);
        SheetSave(Enumerable.Range(first, last - first + 1).Select(index => (sheetTasks[index], active.Column, "")).ToList(), "cleared");
    }

    private void SheetRefuse(string why) => Model.Toasts.Show(new Toast { Id = "sheet-refused", Look = ToastLook.Error, Title = "Nothing was changed", Text = why, Stays = TimeSpan.FromSeconds(8) });

    /// Texts into cells: every one is read first (`Spreadsheet.Edit`), and the first that doesn't fit
    /// is named and nothing is saved. What differs from the task goes to the core as one
    /// `update_tasks`, saved together or not at all, with one message that takes it back.
    private void SheetSave(IReadOnlyList<(TaskItem Task, SheetColumn Column, string Text)> cells, string what)
    {
        if (cells.Count == 0) return;
        var project = cells[0].Task.ProjectId;
        var lanes = Model.LanesFor(project).Select(lane => lane.Name).ToList();
        var labels = Model.LabelsFor(project).Select(label => label.Name).ToList();
        var modules = Model.ModulesFor(project).Select(module => module.Name).ToList();
        var edits = new Dictionary<string, Dictionary<string, object?>>();
        var before = new Dictionary<string, Dictionary<string, object?>>();
        var changed = 0;
        foreach (var (task, column, text) in cells)
        {
            if (Spreadsheet.Edit(column, text, lanes, labels, modules, out var refused) is not { } edit)
            {
                SheetRefuse($"{Model.Identifier(task)}, {column.Title()}: {refused}.");
                return;
            }
            // The value the task has now, as the same kind of edit: what Undo sends.
            object was = column switch
            {
                SheetColumn.Labels => Model.LabelsOf(task).Select(label => label.Name).ToArray(),
                SheetColumn.Priority or SheetColumn.Type => (column == SheetColumn.Priority ? task.Priority.ToString() : task.Kind.ToString()).ToLowerInvariant(),
                _ => SheetText(task, column),
            };
            var same = edit.Value is string[] names ? was is string[] old && names.Length == old.Length && names.All(old.Contains) : Equals(edit.Value, was);
            if (same) continue;
            if (!edits.ContainsKey(task.Id))
            {
                edits[task.Id] = new Dictionary<string, object?> { ["id"] = Model.Identifier(task) };
                before[task.Id] = new Dictionary<string, object?> { ["id"] = Model.Identifier(task) };
            }
            (edits[task.Id][edit.Field], before[task.Id][edit.Field]) = (edit.Value, was);
            changed++;
        }
        if (changed == 0 || !Model.UpdateTasks(edits.Values.ToList())) return;
        if (changed == 1) return;
        var undo = before.Values.ToList();
        Model.Toasts.Show(new Toast
        {
            Id = "sheet-changed",
            Title = $"{changed} cells {what}",
            Buttons = [new ToastButton("Undo", "sheet-undo", () => Model.UpdateTasks(undo))],
            Stays = TimeSpan.FromSeconds(5),
        });
    }

    // ── The header ──────────────────────────────────────────────────────────────────────────────

    /// A column as wide as what it shows: its name and the values of the rows in view.
    private void SheetFit(SheetColumn column, Dictionary<SheetColumn, double> widths)
    {
        var probe = new TextBlock();
        double Wide(string text, double size, Windows.UI.Text.FontWeight weight)
        {
            (probe.Text, probe.FontSize, probe.FontWeight) = (text, size, weight);
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
        }
        var first = column == SheetColumn.Title;
        var width = Wide(column.Title(), 12, FontWeights.SemiBold) + (first ? 24 : 10) + 46;
        // ponytail: the rows in view, not every row of a long table; measure them all if a far value is cut off.
        foreach (var view in sheetRealized.Values)
        {
            if (view.Task is not { } task) continue;
            if (first) width = Math.Max(width, 24 + (Settings.Bool(SettingKey.ShowTaskId) ? 59 : 0) + Wide(task.Title, 13, FontWeights.Medium) + 12);
            else if (view.Columns.FirstOrDefault(cell => cell.Column == column) is { } cell)
                width = Math.Max(width, 10 + (cell.Icon.Visibility == Visibility.Visible ? cell.Icon.Width + 7 : 0) + Wide(cell.Label.Text, 13, FontWeights.Normal) + 12);
        }
        var changed = new Dictionary<SheetColumn, double>(widths) { [column] = Math.Clamp(Math.Ceiling(width), Spreadsheet.MinWidth, Spreadsheet.MaxWidth) };
        Settings.Set(SettingKey.SheetWidths, Spreadsheet.FormatWidths(changed));
    }

    private void SheetBuildHeader(SheetSort? sort, HashSet<SheetColumn> hidden, Dictionary<SheetColumn, double> widths, List<SheetColumn> order)
    {
        // Sorting from the keyboard builds the header again: the same button has the keyboard afterwards.
        string? focused = null;
        var inHeader = false;
        for (var at = sheetRoot?.XamlRoot is { } xamlRoot ? FocusManager.GetFocusedElement(xamlRoot) as DependencyObject : null; at is not null && !inHeader; at = VisualTreeHelper.GetParent(at))
        {
            if (focused is null && at is FrameworkElement element && AutomationProperties.GetAutomationId(element) is { Length: > 0 } name) focused = name;
            inHeader = ReferenceEquals(at, sheetHeader);
        }
        T Kept<T>(T control, string id, string name) where T : Control
        {
            control.Id(id, name);
            if (inHeader && id == focused) control.Loaded += (_, _) => control.Focus(FocusState.Programmatic);
            return control;
        }
        void SortBy(SheetSort? next) => Settings.Set(SettingKey.SheetSort, Spreadsheet.FormatSort(next));

        FrameworkElement HeaderCell(SheetColumn column, double width)
        {
            var first = column == SheetColumn.Title;
            var sorted = sort?.Column == column;
            var label = Ui.Text(column.Title(), 12, FontWeights.SemiBold, Ui.TextSecondary);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            // The small arrow shows only on the column the rows are sorted by.
            var button = Kept(new Button
            {
                Content = Ui.Row(7, label, sorted ? Ui.Icon(sort!.Descending ? LineIcon.ChevronDown : LineIcon.ChevronUp, 12, Ui.TextSecondary) : null),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                // The right side is the menu button's and the width grip's.
                Padding = new Thickness(first ? 24 : 10, 0, 28, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
            }, $"sheet-header-{column.Key()}", $"{column.Title()}, {(sorted ? sort!.Descending ? "sorted descending" : "sorted ascending" : "not sorted")}");
            ToolTipService.SetToolTip(button, first ? "Click to sort. Drag the right edge to change the width."
                : "Click to sort. Drag to move the column, drag the right edge to change its width.");
            button.Click += (_, _) => SortBy(Spreadsheet.NextSort(sort, column));
            // The header's menu, from its button and from a right-click.
            MenuFlyout HeaderMenu() => Ui.LazyMenu(() => Ui.Menu(
                Ui.Item("Sort ascending", () => SortBy(new SheetSort(column, false)), LineIcon.ArrowUp, $"sheet-sort-up-{column.Key()}"),
                Ui.Item("Sort descending", () => SortBy(new SheetSort(column, true)), LineIcon.ArrowDown, $"sheet-sort-down-{column.Key()}"),
                Ui.Item("Board order", () => SortBy(null), null, $"sheet-sort-none-{column.Key()}", enabled: sort is not null),
                Ui.Separator(),
                first ? null : Ui.Item("Hide column", () =>
                {
                    if (sorted) SortBy(null);
                    Settings.Set(SettingKey.SheetHidden, Spreadsheet.FormatHidden(hidden.Append(column)));
                }, LineIcon.Close, $"sheet-hide-{column.Key()}"),
                Ui.Item("Fit to its content", () => SheetFit(column, widths), null, $"sheet-fit-{column.Key()}")));
            Cursors.Menu[button] = HeaderMenu();
            // It shows with the pointer or the keyboard on the header, and is there for a click all the time.
            var menu = Kept(new Button
            {
                Content = Ui.Icon(LineIcon.More, 14, Ui.TextTertiary),
                Width = 20,
                Height = 22,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                Opacity = 0,
                Flyout = HeaderMenu(),
            }, $"sheet-menu-{column.Key()}", first ? $"Sort or fit {column.Title()}" : $"Sort, hide, or fit {column.Title()}");
            ToolTipService.SetToolTip(menu, first ? "Sort or fit" : "Sort, hide, or fit this column");

            var cell = new Grid { Height = SheetHeaderHeight, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 1, 0), Background = Ui.Transparent };
            // The first column's header is as wide as its column, which fills the page.
            if (!first) cell.Width = width;
            cell.Children.Add(button);
            cell.Children.Add(menu);
            var (over, within) = (false, false);
            void ShowMenu(bool _) => menu.Opacity = over || within ? 1 : 0;
            cell.PointerEntered += (_, _) => ShowMenu(over = true);
            cell.PointerExited += (_, _) => ShowMenu(over = false);
            cell.GotFocus += (_, _) => ShowMenu(within = true);
            cell.LostFocus += (_, _) => ShowMenu(within = false);

            // The right edge changes the width: the header follows the pointer, the rows when it lets go.
            // A double click fits the column to what it shows.
            var grip = new SheetGrip().Id($"sheet-grip-{column.Key()}", $"Width of {column.Title()}");
            double from = 0, start = width, now = width;
            var sizing = false;
            void Show(double value)
            {
                now = value;
                if (first) sheetHeader.ColumnDefinitions[0].Width = new GridLength(value);
                else cell.Width = value;
            }
            grip.PointerPressed += (_, e) =>
            {
                sizing = grip.CapturePointer(e.Pointer);
                from = e.GetCurrentPoint(sheetRoot).Position.X;
                start = now = first ? sheetTitleWidth : cell.Width;
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (sizing) Show(Math.Clamp(start + e.GetCurrentPoint(sheetRoot).Position.X - from, Spreadsheet.MinWidth, Spreadsheet.MaxWidth));
            };
            void Finish(bool save)
            {
                if (!sizing) return;
                sizing = false;
                if (!save || Math.Abs(now - start) < 1)
                {
                    Show(start);
                    return;
                }
                Settings.Set(SettingKey.SheetWidths, Spreadsheet.FormatWidths(new Dictionary<SheetColumn, double>(widths) { [column] = now }));
            }
            grip.PointerReleased += (_, e) =>
            {
                // Saved first: letting go says "lost" at once, which puts the width back.
                Finish(save: true);
                grip.ReleasePointerCapture(e.Pointer);
            };
            grip.PointerCaptureLost += (_, _) => Finish(save: false);
            grip.DoubleTapped += (_, e) =>
            {
                e.Handled = true;
                SheetFit(column, widths);
            };
            cell.Children.Add(grip);
            if (first) return cell;

            // A header drags to another place among the columns after the first: it follows the
            // pointer by its Translation, a line shows where it will go, and letting go keeps the order.
            var (pressed, moving) = (false, false);
            var pressedAt = new Point();
            SheetColumn? before = null;
            void Stop()
            {
                (pressed, moving) = (false, false);
                cell.Translation = Vector3.Zero;
                cell.Opacity = 1;
                Canvas.SetZIndex(cell, 0);
                sheetHeaderLine.Visibility = Visibility.Collapsed;
            }
            cell.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
            {
                if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch || !ReferenceEquals(TaskChips.ButtonAt(e.OriginalSource, cell), button)) return;
                (pressed, moving, pressedAt) = (true, false, e.GetCurrentPoint(sheetHeaderClip).Position);
            }), true);
            cell.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, e) =>
            {
                if (!pressed) return;
                var at = e.GetCurrentPoint(sheetHeaderClip).Position;
                if (!moving)
                {
                    if (!e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
                    {
                        pressed = false;
                        return;
                    }
                    if (Math.Abs(at.X - pressedAt.X) < 5) return;
                    if (!Ui.TakePointer(cell, button, e.Pointer))
                    {
                        pressed = false;
                        return;
                    }
                    moving = true;
                    cell.Opacity = 0.7;
                    Canvas.SetZIndex(cell, 1);
                }
                cell.Translation = new Vector3((float)(at.X - pressedAt.X), 0, 0);
                // It goes in front of the first column whose middle is right of the pointer.
                var x = at.X + sheetX;
                var target = sheetColumns.Where(other => other.Column != column && other.Left + other.Width / 2 > x).Select(other => (SheetColumn?)other.Column).FirstOrDefault();
                before = target;
                var line = target is { } next ? sheetColumns.First(other => other.Column == next).Left : sheetColumns.Sum(other => other.Width);
                Canvas.SetLeft(sheetHeaderLine, line - sheetX - 1);
                sheetHeaderLine.Visibility = Visibility.Visible;
            }), true);
            cell.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) =>
            {
                var drop = moving;
                var target = before;
                if (moving) cell.ReleasePointerCaptures();
                Stop();
                if (!drop) return;
                var next = Spreadsheet.Moved(order, column, target);
                if (!next.SequenceEqual(order)) Settings.Set(SettingKey.SheetOrder, Spreadsheet.FormatOrder(next));
            }), true);
            cell.PointerCaptureLost += (_, e) =>
            {
                // The header's button gives the pointer up as its cell takes it: that is not the drag's end.
                if (!ReferenceEquals(e.OriginalSource, cell)) return;
                Stop();
            };
            return cell;
        }

        foreach (var old in sheetHeader.Children.Where(child => !ReferenceEquals(child, sheetHeaderClip)).ToList()) sheetHeader.Children.Remove(old);
        sheetHeader.Children.Add(HeaderCell(SheetColumn.Title, sheetTitleWidth));

        sheetHeaderClip.Children.Clear();
        sheetHeaderCells = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (column, width, _) in sheetColumns) sheetHeaderCells.Children.Add(HeaderCell(column, width));
        // The plus at the end of the header: the columns that show, and the ones that could.
        var columns = Kept(Ui.IconButton(LineIcon.Plus, "Columns", () => { }), "sheet-columns", "Columns");
        columns.Flyout = Ui.LazyMenu(() => Ui.Menu(SheetColumnToggles().Prepend(Ui.Header("Columns")).ToArray()));
        columns.Flyout.Placement = FlyoutPlacementMode.BottomEdgeAlignedRight;
        columns.HorizontalAlignment = HorizontalAlignment.Center;
        columns.VerticalAlignment = VerticalAlignment.Center;
        var tail = new Grid { Width = SheetTail, Height = SheetHeaderHeight };
        tail.Children.Add(columns);
        sheetHeaderCells.Children.Add(tail);
        sheetHeaderClip.Children.Add(sheetHeaderCells);
        sheetHeaderClip.Children.Add(sheetHeaderLine);
        Canvas.SetLeft(sheetHeaderCells, -sheetX);
    }

    /// A check for each column but the first, in their order: the plus in the header and the Display menu.
    private MenuFlyoutItemBase[] SheetColumnToggles()
    {
        var hidden = Spreadsheet.ParseHidden(Settings.String(SettingKey.SheetHidden));
        var sort = Spreadsheet.ParseSort(Settings.String(SettingKey.SheetSort));
        return Spreadsheet.ParseOrder(Settings.String(SettingKey.SheetOrder)).Select(column =>
            (MenuFlyoutItemBase)Ui.Toggle(column.Title(), !hidden.Contains(column), shown =>
            {
                if (!shown && sort?.Column == column) Settings.Set(SettingKey.SheetSort, "");
                Settings.Set(SettingKey.SheetHidden, Spreadsheet.FormatHidden(shown ? hidden.Where(other => other != column) : hidden.Append(column)));
            }).Id($"sheet-column-{column.Key()}")).ToArray();
    }

    /// New task, the last row: the List's quick add, for the first To Do lane. True while its field is open.
    private bool SheetBuildNewRow()
    {
        if (Model.AddingTaskInLaneId is null) (listDraft, listDraftLaneId, listDraftIn) = (null, null, null);
        var lane = Model.Lanes.FirstOrDefault(other => other.Status == TaskStatus.Todo) ?? Model.Lanes.FirstOrDefault();
        var adding = lane is not null && Model.AddingTaskInLaneId == lane.Id;
        // The field that is being typed in stays where it is.
        if (adding && ReferenceEquals(listDraftIn, sheetNewRow) && listDraft is not null && listDraftLaneId == lane!.Id) return true;
        sheetNewRow.Children.Clear();
        if (ReferenceEquals(listDraftIn, sheetNewRow)) listDraftIn = null;
        if (lane is null) return false;
        if (adding)
        {
            sheetNewRow.Children.Add(Ui.Icon(LineIcon.Plus, 14, Ui.TextTertiary).Align(HorizontalAlignment.Left, VerticalAlignment.Center).Margin(24, 0, 0, 0));
            AddListQuickAdd(sheetNewRow, lane);
            listDraft!.Margin = new Thickness(46, 0, 12, 0);
            return true;
        }
        var add = new Button
        {
            Content = Ui.Row(8, Ui.Icon(LineIcon.Plus, 14, Ui.TextTertiary), Ui.Text("New task", 13, null, Ui.TextTertiary)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(24, 0, 12, 0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        }.Id("sheet-new", $"New task in {lane.Name}");
        // This one shows the pointer over it itself: the rows' buttons leave that to their row.
        add.Resources["ButtonBackgroundPointerOver"] = Ui.Hover;
        add.Resources["ButtonBackgroundPressed"] = Ui.Hover;
        ToolTipService.SetToolTip(add, $"Adds to {lane.Name}. Shift and a click opens the full form.");
        add.Click += (_, _) => Model.BeginTaskFromLane(lane, MainWindow.ShiftIsDown());
        sheetNewRow.Children.Add(add);
        return false;
    }

    /// The strip on a header's right edge that changes the column's width; it shows the resize pointer.
    private sealed class SheetGrip : Grid
    {
        public SheetGrip()
        {
            Width = 8;
            HorizontalAlignment = HorizontalAlignment.Right;
            Background = Ui.Transparent;
            ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        }
    }
}
