using System.Globalization;
using System.Text;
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

/// The Calendar view of Tasks (OB-54): a month (or one week) of days with each task on its due
/// date, or as a bar from its start date to its due date, and the tasks without a date in a column
/// at the right. `CalendarPlanner` (Core) decides the weeks, which line a bar is on, and what a
/// drop does to the dates; this draws it and handles the pointer and the keys.
///
/// The page is kept: six rows of seven days are built once and filled again as the month or the
/// tasks change, a week only when what it shows differs (`CalendarWeekView.Stamp`). The rows are
/// one height and fill the page; what a day has no room for is counted in its "2 more"
/// (`CalendarWeekView.Fit`, each time the page's size changes).
public sealed partial class ProjectView
{
    /// A bar's 24 px and the 4 px under it.
    private const double CalendarLine = 28;
    /// From a day's top to its first task: 6 px, the day number's 24 px, and 4 px.
    private const double CalendarDayTop = 34;
    /// The least height of a week: a bar and one task, or one task and "2 more", under the day number. Six of them scroll in a small window.
    private const double CalendarLeastRow = 98;
    private const double CalendarMoreHeight = 20;
    /// ponytail: a day builds this many chips; the rest are counted in "more" and listed in its popover.
    private const int CalendarChipsADay = 24;

    /// A day in the month, or week, on show. It lasts until the app closes and starts at today.
    private DateTime calendarAnchor = Day.Now().Date;
    private string? calendarProjectId, calendarLook, calendarLooseStamp;
    /// The task being dragged, the day of its bar it was taken by (none from the No date list),
    /// and what of it moves: 'm' all of it, 's' its start date, 'd' its due date.
    private (TaskItem Task, DateTime? Grabbed, char End)? calendarDrag;
    /// The day that gets the keyboard once the page is drawn again.
    private DateTime? calendarFocus;
    /// The day that had the keyboard last: Tab comes back to it, and the first time to today.
    private DateTime? calendarLast;
    /// The next render brings the week of today into view, where the window is too low for a whole month.
    private bool calendarToToday;
    /// The day whose New task field is open.
    private DateTime? calendarAdding;
    /// A task that was dropped, and where: its chip glides from there to its new place.
    private (string TaskId, Point From)? calendarSlide;

    private Grid? calendarRoot;
    private TextBlock calendarTitle = null!, calendarSideCount = null!, calendarStripCount = null!, calendarSideHint = null!;
    private Button calendarPrevious = null!, calendarNext = null!;
    private readonly TextBlock[] calendarNames = new TextBlock[7];
    private ScrollViewer calendarScroll = null!;
    private Grid calendarWeeks = null!, calendarSide = null!;
    private FrameworkElement calendarSideOpen = null!;
    private Button calendarSideStrip = null!, calendarSideFold = null!;
    private bool calendarSideFocus;
    /// On a narrow page the days need the room: the No date column is folded there until it is
    /// opened, which lasts until the app closes; the setting is for a page wide enough for both.
    private bool calendarSideNarrow, calendarSideNarrowOpen;
    private bool CalendarSideFolded => calendarSideNarrow ? !calendarSideNarrowOpen : Settings.Bool(SettingKey.CalendarNoDateFolded);
    private ItemsRepeater calendarLoose = null!;
    private readonly List<CalendarWeekView> calendarRows = new();
    private CalendarPlan? calendarPlan;
    private CalendarLayout calendarLayoutNow;
    private double calendarCovered;
    /// The one New task field, moved into the day it adds to; `calendarAddIn` is the panel it is in.
    private TextBox calendarAddBox = null!;
    private Panel? calendarAddIn;
    /// True while the days are filled: the field leaves the tree for a moment, which is not the user leaving it.
    private bool calendarFilling;

    private void CalendarSetup()
    {
        calendarRows.Clear();
        (calendarAddIn, calendarLooseStamp, calendarPlan) = (null, null, null);
        var root = calendarRoot = new Grid { Padding = new Thickness(0, 0, calendarCovered, 0) }.Id("calendar", "Calendar");
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(52) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // The second bar: the month, and at the right previous, Today, next.
        calendarTitle = Ui.Text("", 18, FontWeights.SemiBold).Id("calendar-title");
        calendarTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        calendarTitle.VerticalAlignment = VerticalAlignment.Center;
        calendarPrevious = Ui.IconButton(LineIcon.ChevronLeft, "Previous month", () => CalendarStep(-1), "Page Up").Id("calendar-previous");
        calendarNext = Ui.IconButton(LineIcon.ChevronRight, "Next month", () => CalendarStep(1), "Page Down").Id("calendar-next");
        var today = Ui.Button("Today", () => CalendarShow(Day.Now().Date, by: Math.Sign((Day.Now().Date - calendarAnchor).Days))).Id("calendar-today");
        var bar = Ui.Columns("*,auto,auto,auto", calendarTitle, calendarPrevious, today, calendarNext);
        bar.ColumnSpacing = 4;
        bar.Padding = new Thickness(20, 0, 16, 0);
        root.Children.Add(bar);

        var names = new Grid { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        for (var column = 0; column < 7; column++)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var name = calendarNames[column] = Ui.Small("").Margin(12, 0, 12, 0);
            name.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(name, column);
            names.Children.Add(name);
        }
        Grid.SetRow(names, 1);
        root.Children.Add(names);

        // One Tab stop for the grid; the arrow keys move between its days.
        calendarWeeks = new Grid { VerticalAlignment = VerticalAlignment.Top, TabFocusNavigation = KeyboardNavigationMode.Once }.Id("calendar-grid", "Calendar");
        calendarWeeks.GettingFocus += (_, e) =>
        {
            if (e.Direction is not (FocusNavigationDirection.Next or FocusNavigationDirection.Previous)) return;
            if (e.OldFocusedElement is { } old && IsIn(old, calendarWeeks)) return;
            if (((calendarLast is { } last ? CalendarDay(last) : null) ?? CalendarDay(Day.Now().Date)) is { } day) e.TrySetNewFocusedElement(day.Cell);
        };
        for (var row = 0; row < 6; row++)
        {
            var week = new CalendarWeekView(this);
            Grid.SetRow(week.Row, row);
            calendarWeeks.Children.Add(week.Row);
            calendarRows.Add(week);
        }
        calendarScroll = new ScrollViewer
        {
            Content = calendarWeeks,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        // The rows fill the page, and each day shows what it then has room for.
        calendarScroll.SizeChanged += (_, _) => CalendarSize();
        calendarWeeks.SizeChanged += (_, _) => CalendarFit(all: true);
        Grid.SetRow(calendarScroll, 2);
        root.Children.Add(calendarScroll);

        CalendarSideSetup();
        root.SizeChanged += (_, e) =>
        {
            if (calendarSideNarrow == e.NewSize.Width < 900) return;
            calendarSideNarrow = !calendarSideNarrow;
            if (calendarPlan is { } plan) CalendarFillSide(plan);
        };
        Grid.SetColumn(calendarSide, 1);
        Grid.SetRowSpan(calendarSide, 3);
        root.Children.Add(calendarSide);

        calendarAddBox = new TextBox { PlaceholderText = "Title, then Enter", Height = 28, MinHeight = 28, FontSize = 12, Padding = new Thickness(7, 4, 7, 4) }.Id("calendar-add-field", "New task");
        AutomationProperties.SetHelpText(calendarAddBox, "Enter adds it. Shift Enter opens the full form. Escape closes.");
        calendarAddBox.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape) || calendarAdding is not { } day) return;
            e.Handled = true;
            var title = calendarAddBox.Text.Trim();
            var full = MainWindow.ShiftIsDown();
            (calendarAdding, calendarFocus, calendarAddBox.Text) = (null, day, "");
            if (e.Key == VirtualKey.Enter && Model.Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Todo) is { } lane)
            {
                if (full)
                {
                    Model.BeginNewTask(lane, draft => (draft.Title, draft.DueDate) = (title, Day.String(day)));
                }
                else if (title.Length > 0) Model.AddTask(title, lane, Day.String(day));
            }
            shell.Invalidate();
        };
        calendarAddBox.LostFocus += (_, _) =>
        {
            if (calendarFilling || calendarAdding is null) return;
            calendarAdding = null;
            shell.Invalidate();
        };
        calendarAddBox.Loaded += (_, _) =>
        {
            if (calendarAdding is not null) calendarAddBox.Focus(FocusState.Programmatic);
        };
    }

    /// The column at the right: the tasks without a due date, each to drag onto a day, and the
    /// place to drop a task to take its date away. It folds to a strip, and stays as it was left.
    private void CalendarSideSetup()
    {
        calendarSide = new Grid { BorderBrush = Ui.Line, BorderThickness = new Thickness(1, 0, 0, 0), Background = Ui.Transparent, AllowDrop = true }
            .Id("calendar-no-date", "Tasks without a due date");
        var heading = Ui.Text("No date", 13, FontWeights.SemiBold);
        heading.VerticalAlignment = VerticalAlignment.Center;
        calendarSideCount = Ui.Small("");
        calendarSideCount.VerticalAlignment = VerticalAlignment.Center;
        var fold = Ui.IconButton(LineIcon.ChevronRight, "Fold No date", () => CalendarFold(true)).Id("calendar-no-date-fold");
        fold.HorizontalAlignment = HorizontalAlignment.Right;
        fold.Margin = new Thickness(0, -4, 0, -4);
        var head = Ui.Columns("auto,auto,*", heading, calendarSideCount, fold);
        head.ColumnSpacing = 8;
        head.Margin = new Thickness(4, 0, 0, 2);
        calendarSideHint = Ui.Small("").Margin(4, 0, 4, 6);
        calendarSideHint.TextWrapping = TextWrapping.Wrap;
        // It can be long: only the cards in view exist.
        calendarLoose = new ItemsRepeater
        {
            Layout = new StackLayout { Spacing = 8 },
            ItemTemplate = new CalendarLooseFactory(this),
            Margin = new Thickness(0, 0, 0, 14),
        };
        var list = new ScrollViewer { Content = calendarLoose, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled, IsTabStop = false };
        var open = new Grid { Width = 248, Padding = new Thickness(12, 14, 12, 0), RowSpacing = 8 };
        open.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        open.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        open.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        open.Children.Add(head);
        Grid.SetRow(calendarSideHint, 1);
        open.Children.Add(calendarSideHint);
        Grid.SetRow(list, 2);
        open.Children.Add(list);
        calendarSideOpen = open;

        calendarStripCount = Ui.Small("");
        calendarStripCount.HorizontalAlignment = HorizontalAlignment.Center;
        // The column's name, turned to read down the strip, as a folded lane's is.
        var name = Ui.Text("No date", 13, FontWeights.SemiBold);
        name.RenderTransform = new RotateTransform { Angle = 90 };
        Canvas.SetLeft(name, 19);
        var down = new Canvas { Width = 20, Height = 56 };
        down.Children.Add(name);
        var unfold = new Button
        {
            Content = Ui.Column(8, Ui.Icon(LineIcon.ChevronLeft, 16, Ui.TextSecondary), calendarStripCount, down),
            Width = 40,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(0, 16, 0, 0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
        }.Id("calendar-no-date-unfold", "Show No date").Tip("Show the tasks without a date");
        unfold.Click += (_, _) => CalendarFold(false);
        (calendarSideStrip, calendarSideFold) = (unfold, fold);
        calendarSide.Children.Add(open);
        calendarSide.Children.Add(unfold);

        calendarSide.DragOver += (_, e) =>
        {
            // Back onto the column: the task has no due date any more.
            if (calendarDrag is not { } drag || drag.Task.DueDate is null) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            (e.DragUIOverride.Caption, e.DragUIOverride.IsCaptionVisible, e.DragUIOverride.IsGlyphVisible) = ("No date", true, false);
            calendarSide.Background = Ui.Selected;
        };
        calendarSide.DragLeave += (_, _) => calendarSide.Background = Ui.Transparent;
        calendarSide.Drop += (_, e) =>
        {
            calendarSide.Background = Ui.Transparent;
            if (calendarDrag is not { } drag) return;
            calendarDrag = null;
            if (Model.Tasks.FirstOrDefault(item => item.Id == drag.Task.Id) is { DueDate: not null } task) CalendarSetDates(task, task.StartDate, null);
        };
    }

    /// Folds the No date column or opens it again; the keyboard goes to the button that takes it back.
    private void CalendarFold(bool folded)
    {
        calendarSideFocus = true;
        if (calendarSideNarrow) calendarSideNarrowOpen = !folded;
        else Settings.Set(SettingKey.CalendarNoDateFolded, folded);
        shell.Invalidate();
    }

    private FrameworkElement CalendarPage()
    {
        var today = Day.Now().Date;
        var look = $"{Ui.IsDark}|{Theme.HighContrast}|{Ui.ToHex(Theme.Accent.Color)}";
        if (calendarRoot is null || look != calendarLook)
        {
            // Other brushes: the kept parts are made again in them.
            calendarLook = look;
            CalendarSetup();
        }
        if (calendarProjectId != Model.SelectedProject?.Id)
        {
            (calendarAnchor, calendarFocus, calendarLast, calendarAdding, calendarSlide) = (today, null, null, null, null);
            calendarToToday = true;
        }
        calendarProjectId = Model.SelectedProject?.Id;
        var layout = calendarLayoutNow = Settings.Choice(SettingKey.CalendarLayout, CalendarLayout.Month);
        var firstDay = CalendarPlanner.FirstDay(Settings.String(SettingKey.CalendarFirstDay));
        var culture = CultureInfo.CurrentCulture;
        // Done tasks show unless the View menu hides the Done lanes.
        var hideDone = Settings.Choice(SettingKey.DoneDisplay, DoneDisplay.Collapsed) == DoneDisplay.Hidden;
        var plan = calendarPlan = CalendarPlanner.Plan(
            Model.Lanes.Where(lane => !hideDone || lane.Status != TaskStatus.Done).SelectMany(lane => Model.VisibleTasks(lane)), calendarAnchor, layout, firstDay);

        var title = CalendarPlanner.Title(calendarAnchor, layout, firstDay);
        calendarTitle.Text = title;
        AutomationProperties.SetName(calendarWeeks, title);
        var span = layout == CalendarLayout.Month ? "month" : "week";
        calendarPrevious.Id("calendar-previous", $"Previous {span}");
        calendarNext.Id("calendar-next", $"Next {span}");
        ToolTipService.SetToolTip(calendarPrevious, $"Previous {span} (Page Up)");
        ToolTipService.SetToolTip(calendarNext, $"Next {span} (Page Down)");
        for (var column = 0; column < 7; column++) calendarNames[column].Text = culture.DateTimeFormat.GetAbbreviatedDayName(plan.Weeks[0].Days[column].DayOfWeek);

        if (calendarWeeks.RowDefinitions.Count != plan.Weeks.Count)
        {
            calendarWeeks.RowDefinitions.Clear();
            for (var row = 0; row < plan.Weeks.Count; row++) calendarWeeks.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        }
        CalendarSize();

        // The first week a task is in has its plain id; a bar's later weeks carry their first day too.
        var firstWeek = new Dictionary<string, int>();
        for (var index = 0; index < plan.Weeks.Count; index++)
        {
            foreach (var bar in plan.Weeks[index].Bars) firstWeek.TryAdd(bar.Task.Id, index);
        }
        calendarFilling = true;
        var stamp = new StringBuilder();
        for (var index = 0; index < calendarRows.Count; index++)
        {
            var view = calendarRows[index];
            if (index >= plan.Weeks.Count)
            {
                // Out of use: out of the tree a test or a screen reader walks, too.
                (view.Row.Visibility, view.Stamp, view.Week) = (Visibility.Collapsed, "", null);
                continue;
            }
            var week = plan.Weeks[index];
            var adding = calendarAdding is { } day && week.Days.Contains(day) ? Day.String(day) : "";
            stamp.Clear().Append(Day.String(week.Days[0])).Append('|').Append(calendarAnchor.Month).Append('|').Append(layout).Append('|')
                .Append(Day.String(today)).Append('|').Append(index).Append('|').Append(adding);
            foreach (var bar in week.Bars)
            {
                var task = bar.Task;
                stamp.Append('\n').Append(task.Id).Append('|').Append(task.Title).Append('|').Append(task.LaneId).Append('|').Append(task.Status).Append('|')
                    .Append(task.StartDate).Append('|').Append(task.DueDate).Append('|').Append(bar.Column).Append(bar.Span).Append(bar.Line)
                    .Append(bar.StartsBefore ? 'b' : '-').Append(bar.EndsAfter ? 'a' : '-').Append(Model.SelectedTaskId == task.Id ? 's' : '-')
                    .Append(firstWeek[task.Id] == index ? 'f' : '-').Append(calendarSlide?.TaskId == task.Id ? 'm' : '-');
            }
            view.Row.Visibility = Visibility.Visible;
            var now = stamp.ToString();
            if (now == view.Stamp) continue;
            view.Stamp = now;
            view.Fill(week, index, layout, today, firstWeek);
        }
        calendarFilling = false;
        calendarSlide = null;
        CalendarFit(all: false);
        CalendarFillSide(plan);

        if (calendarFocus is { } wanted && CalendarDay(wanted) is { } focused && !focused.Cell.Focus(FocusState.Keyboard))
            focused.Cell.DispatcherQueue.TryEnqueue(() => focused.Cell.Focus(FocusState.Keyboard));
        calendarFocus = null;
        if (calendarToToday)
        {
            calendarToToday = false;
            var row = plan.Weeks.TakeWhile(week => !week.Days.Contains(today)).Count();
            // After the layout: before it a page that was just made can't scroll.
            calendarScroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                calendarScroll.ChangeView(null, row * calendarWeeks.ActualHeight / plan.Weeks.Count, null, true));
        }
        return calendarRoot!;
    }

    /// How much of the page's right the open task panel lies over: the calendar ends before it.
    private void CalendarCovered(double width)
    {
        calendarCovered = width;
        if (calendarRoot is not null) calendarRoot.Padding = new Thickness(0, 0, width, 0);
    }

    /// The rows share the page's height, and no row is lower than one task needs.
    private void CalendarSize()
    {
        if (calendarPlan is not { } plan) return;
        var height = Math.Max(calendarScroll.ActualHeight, plan.Weeks.Count * CalendarLeastRow);
        if (!(Math.Abs(calendarWeeks.Height - height) <= 0.5)) calendarWeeks.Height = height;
    }

    /// Each day shows what it has room for. After a render only the weeks that were filled again; after a resize all.
    private void CalendarFit(bool all)
    {
        if (calendarPlan is not { } plan || calendarWeeks.ActualWidth <= 0 || double.IsNaN(calendarWeeks.Height)) return;
        var (rowHeight, dayWidth) = (calendarWeeks.Height / plan.Weeks.Count, calendarWeeks.ActualWidth / 7);
        foreach (var view in calendarRows)
        {
            if (view.Week is not null && (all || view.Unfitted)) view.Fit(rowHeight, dayWidth);
        }
    }

    private CalendarDayView? CalendarDay(DateTime day) =>
        calendarRows.Where(view => view.Week is not null).SelectMany(view => view.Days).FirstOrDefault(cell => cell.Date == day.Date);

    private void CalendarStep(int by) => CalendarShow(CalendarPlanner.Step(calendarAnchor, calendarLayoutNow, by), by: by);

    /// Shows the month, or week, `day` is in. Moving on, the grid comes in 12 px from that side.
    private void CalendarShow(DateTime day, bool focus = false, int by = 0)
    {
        calendarAnchor = day.Date;
        calendarToToday = day.Date == Day.Now().Date;
        calendarFocus = focus ? day.Date : null;
        Render();
        if (by != 0 && calendarRoot is not null) Motion.Reveal(calendarWeeks, 12 * Math.Sign(by), 0, 180);
    }

    /// The keyboard goes to a day: the one on show, or the month it is in.
    private void CalendarGo(DateTime day, int by)
    {
        if (CalendarDay(day) is { } cell) cell.Cell.Focus(FocusState.Keyboard);
        else CalendarShow(day, focus: true, by);
    }

    private void CalendarSay(string text) =>
        FrameworkElementAutomationPeer.CreatePeerForElement(content)?.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.ImportantMostRecent, text, "calendar");

    private static string CalendarDate(string day) => Day.Date(day) is { } date ? date.ToString("MMM d", CultureInfo.CurrentCulture) : day;

    private static (string? Start, string Due) CalendarDates(TaskItem task, DateTime? grabbed, char end, DateTime day) => end switch
    {
        's' => CalendarPlanner.Resize(task, start: true, day),
        'd' => CalendarPlanner.Resize(task, start: false, day),
        _ => CalendarPlanner.Drop(task, grabbed, day),
    };

    /// Saves a task's new dates at once, in one save, and says so in a message that takes them back.
    private void CalendarSetDates(TaskItem task, string? start, string? due)
    {
        if (start == task.StartDate && due == task.DueDate)
        {
            calendarSlide = null;
            return;
        }
        var (id, oldStart, oldDue, name) = (task.Id, task.StartDate, task.DueDate, Model.Identifier(task));
        Model.Save(task with { StartDate = start, DueDate = due });
        var text = due is null && start is not null ? $"{name} starts {CalendarDate(start)}"
            : due is null ? $"{name} has no due date now"
            : start is not null && start != due ? $"{name} runs {Day.Range(start, due)}"
            : $"{name} is due {CalendarDate(due)}";
        Model.Toasts.Show(new Toast
        {
            Id = "calendar-moved",
            Title = text,
            Buttons =
            [
                new ToastButton("Undo", "calendar-undo", () =>
                {
                    if (Model.Tasks.FirstOrDefault(item => item.Id == id) is { } now) Model.Save(now with { StartDate = oldStart, DueDate = oldDue });
                }),
            ],
            Stays = TimeSpan.FromSeconds(5),
        });
        CalendarSay(text);
    }

    /// Opens the New task field in a day.
    private void CalendarAdd(DateTime day)
    {
        if (calendarAdding != day.Date) calendarAddBox.Text = "";
        calendarAdding = day.Date;
        Render();
    }

    private void CalendarKey(CalendarDayView day, KeyRoutedEventArgs e)
    {
        // The New task field in a day has its own keys.
        if (e.OriginalSource is TextBox) return;
        var date = day.Date;
        var step = e.Key switch { VirtualKey.Left => -1, VirtualKey.Right => 1, VirtualKey.Up => -7, VirtualKey.Down => 7, _ => 0 };
        if (step != 0 && ListHeld(VirtualKey.Menu))
        {
            // Alt moves a task of this day by a day or a week: the open one when it is here, else the first.
            var task = day.Tasks.FirstOrDefault(item => item.Id == Model.SelectedTaskId) ?? day.Tasks.FirstOrDefault();
            if (task is not null && Model.Tasks.FirstOrDefault(item => item.Id == task.Id) is { } now)
            {
                var (start, due) = CalendarPlanner.Drop(now, date, date.AddDays(step));
                calendarFocus = date.AddDays(step);
                if (CalendarDay(date.AddDays(step)) is null) calendarAnchor = date.AddDays(step);
                CalendarSetDates(now, start, due);
                shell.Invalidate();
            }
        }
        else if (step != 0) CalendarGo(date.AddDays(step), step);
        else if (e.Key is VirtualKey.PageUp or VirtualKey.PageDown)
        {
            var by = e.Key == VirtualKey.PageUp ? -1 : 1;
            CalendarShow(calendarLayoutNow == CalendarLayout.Week ? date.AddDays(7 * by) : date.AddMonths(by), focus: true, by);
        }
        else if (e.Key == VirtualKey.Home) CalendarGo(Day.Now().Date, Math.Sign((Day.Now().Date - date).Days));
        else if (e.Key == VirtualKey.Enter) CalendarOpenDay(day);
        else if ((e.Key == VirtualKey.N && !ListHeld(VirtualKey.Control)) || e.Key is VirtualKey.Add or (VirtualKey)187) CalendarAdd(date);
        else return;
        e.Handled = true;
    }

    /// Return on a day: its one task opens; several are listed to pick from.
    private void CalendarOpenDay(CalendarDayView day)
    {
        if (day.Tasks.Count == 1) Model.SelectedTaskId = day.Tasks[0].Id;
        else if (day.Tasks.Count > 1) CalendarDayList(day);
    }

    /// A day's full list, from "2 more" and from Return: every task of the day, each opens the panel.
    private void CalendarDayList(CalendarDayView day)
    {
        Flyout? flyout = null;
        var rows = Ui.Column(2);
        Button? first = null;
        // ponytail: the first 200 of a day as buttons; a repeater if one day ever holds more.
        foreach (var task in day.Tasks.Take(200))
        {
            var id = Model.Identifier(task);
            var done = task.Status == TaskStatus.Done;
            var title = Ui.Text(task.Title, 13, null, done ? Ui.TextTertiary : Ui.TextPrimary);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var line = Ui.Columns("auto,auto,*", CalendarRing(task), Ui.Small(id), title);
            line.ColumnSpacing = 8;
            var row = new Button
            {
                Content = line,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Height = 32,
                Padding = new Thickness(8, 0, 8, 0),
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
            }.Id($"calendar-day-item-{id}", $"{id} {task.Title}");
            row.Click += (_, _) =>
            {
                flyout?.Hide();
                Model.SelectedTaskId = task.Id;
            };
            first ??= row;
            rows.Children.Add(row);
        }
        if (day.Tasks.Count > 200) rows.Children.Add(Ui.Small($"{day.Tasks.Count - 200} more in the List").Margin(8, 4, 8, 0));
        var content = Ui.Column(8,
            Ui.BodyStrong(day.Date.ToString("dddd, MMMM d", CultureInfo.CurrentCulture)).Margin(8, 0, 8, 0),
            new ScrollViewer { Content = rows, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }).Id("calendar-day-list", "Tasks of the day");
        content.Width = 280;
        flyout = Motion.Opens(new Flyout { Content = content, Placement = FlyoutPlacementMode.Bottom });
        if (Ui.UsesTintedOverlays) flyout.FlyoutPresenterStyle = Ui.OverlayStyle<FlyoutPresenter>();
        flyout.Opened += (_, _) =>
        {
            // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
            Cursors.Watch(content);
            first?.Focus(FocusState.Programmatic);
        };
        flyout.Closed += (_, _) => day.Cell.Focus(FocusState.Programmatic);
        flyout.ShowAt(day.Cell);
    }

    private FrameworkElement CalendarRing(TaskItem task) =>
        Model.Lanes.FirstOrDefault(lane => lane.Id == task.LaneId) is { } lane ? Parts.LaneIcon(Model, lane, 14) : Parts.StatusIcon(task.Status, 14);

    /// A task on the calendar: a chip on its day with a title of two lines at most, or a bar of one
    /// line over its days, square where it goes on into another week.
    private Border CalendarChip(CalendarBar bar, CalendarWeek week, bool first, out TextBlock title)
    {
        var task = bar.Task;
        var id = Model.Identifier(task);
        var done = task.Status == TaskStatus.Done;
        var late = !done && task.DueDate is { } due && Day.IsOverdue(due);
        var text = title = Ui.Text(task.Title, 12, late ? FontWeights.SemiBold : null, late ? Ui.Late : done ? Ui.TextTertiary : Ui.TextPrimary, wrap: !bar.Ranged);
        (text.LineHeight, text.MaxLines, text.TextTrimming) = (16, bar.Ranged ? 1 : 2, TextTrimming.CharacterEllipsis);
        text.VerticalAlignment = bar.Ranged ? VerticalAlignment.Center : VerticalAlignment.Top;
        var ring = CalendarRing(task);
        ring.VerticalAlignment = bar.Ranged ? VerticalAlignment.Center : VerticalAlignment.Top;
        if (!bar.Ranged) ring.Margin = new Thickness(0, 1, 0, 0);
        var body = Ui.Columns("auto,*", ring, text);
        body.ColumnSpacing = 6;
        body.Margin = bar.Ranged ? new Thickness(7, 0, 7, 0) : new Thickness(7, 5, 7, 5);
        var inner = new Grid();
        inner.Children.Add(body);
        if (bar.Ranged)
        {
            // Either end of a bar drags alone, and shows it with the pointer.
            if (!bar.StartsBefore) inner.Children.Add(new SheetGrip { HorizontalAlignment = HorizontalAlignment.Left });
            if (!bar.EndsAfter) inner.Children.Add(new SheetGrip());
        }
        var (left, right) = (bar.StartsBefore ? 0 : 8, bar.EndsAfter ? 0 : 8);
        var element = new Border
        {
            Child = inner,
            CornerRadius = new CornerRadius(left, right, right, left),
            Background = Ui.Raised,
            BorderBrush = Model.SelectedTaskId == task.Id ? Ui.Accent : Ui.Line,
            BorderThickness = new Thickness(1),
            CanDrag = true,
        }.Id(first ? $"calendar-item-{id}" : $"calendar-item-{id}-{Day.String(week.Days[bar.Column])}", $"{id} {task.Title}, {Day.Range(task.StartDate, task.DueDate)}");
        if (bar.Ranged) element.Height = CalendarLine - 4;
        ToolTipService.SetToolTip(element, $"{id} {task.Title}\n{Day.Range(task.StartDate, task.DueDate)}" + (late ? " (late)" : ""));
        element.Hand().Tapped += (_, e) =>
        {
            Model.SelectedTaskId = task.Id;
            e.Handled = true;
        };
        element.DoubleTapped += (_, e) =>
        {
            Model.OpenTaskPage(task);
            e.Handled = true;
        };
        Cursors.Menu[element] = Parts.TaskMenu(shell, task);
        element.DragStarting += (_, args) =>
        {
            var (x, width) = (args.GetPosition(element).X, Math.Max(element.ActualWidth, 1));
            // Taken by an end, a bar changes its start or its due date; anywhere else it moves whole,
            // by the days from the day under the pointer.
            var end = !bar.Ranged ? 'm' : x <= 10 && !bar.StartsBefore ? 's' : x >= width - 10 && !bar.EndsAfter ? 'd' : 'm';
            var part = Math.Clamp((int)(x / width * bar.Span), 0, bar.Span - 1);
            calendarDrag = (task, week.Days[bar.Column + part], end);
            args.Data.SetText(id);
            args.Data.RequestedOperation = DataPackageOperation.Move;
        };
        element.DropCompleted += (_, _) => calendarDrag = null;
        if (first && calendarSlide is { } slide && slide.TaskId == task.Id)
        {
            // Dropped a moment ago: it glides from where it was let go to its place.
            element.Loaded += (_, _) =>
            {
                if (calendarRoot is null) return;
                var at = element.TransformToVisual(calendarRoot).TransformPoint(new Point(0, 0));
                Motion.Settle(element, (float)(slide.From.X - at.X), (float)(slide.From.Y - at.Y));
            };
        }
        return element;
    }

    /// The No date column: its count, its line of help, and its cards, only when they differ.
    private void CalendarFillSide(CalendarPlan plan)
    {
        var folded = CalendarSideFolded;
        if (calendarSideFocus)
        {
            // Before the button that was pressed goes, or the keyboard lands somewhere else.
            calendarSideFocus = false;
            (folded ? (UIElement)calendarSideStrip : calendarSideOpen).Visibility = Visibility.Visible;
            calendarSide.UpdateLayout();
            (folded ? calendarSideStrip : calendarSideFold).Focus(FocusState.Programmatic);
        }
        (calendarSideOpen.Visibility, calendarSideStrip.Visibility) = (folded ? Visibility.Collapsed : Visibility.Visible, folded ? Visibility.Visible : Visibility.Collapsed);
        var count = plan.Unscheduled.Count.ToString(CultureInfo.CurrentCulture);
        (calendarSideCount.Text, calendarStripCount.Text) = (count, count);
        // The count has one id, on the one that shows.
        AutomationProperties.SetAutomationId(calendarSideCount, folded ? "" : "calendar-no-date-count");
        AutomationProperties.SetAutomationId(calendarStripCount, folded ? "calendar-no-date-count" : "");
        var empty = plan.Unscheduled.Count == 0 && plan.Weeks.All(week => week.Bars.Count == 0);
        calendarSideHint.Text = empty && Model.HasActiveFilters ? "No task passes the filters."
            : empty ? "Nothing here yet. Point at a day and press + to add a task due that day."
            : plan.Unscheduled.Count == 0 ? "Drag a task here to take its date away."
            : "Drag onto a day to plan it.";
        AutomationProperties.SetAutomationId(calendarSideHint, empty ? "calendar-empty" : "");

        var stamp = new StringBuilder();
        foreach (var task in plan.Unscheduled)
            stamp.Append(task.Id).Append('|').Append(task.Title).Append('|').Append(task.LaneId).Append('|').Append(task.Status).Append(Model.SelectedTaskId == task.Id ? "|s\n" : "\n");
        var now = stamp.ToString();
        if (now == calendarLooseStamp) return;
        calendarLooseStamp = now;
        calendarLoose.ItemsSource = plan.Unscheduled.ToList();
    }

    /// One week of the calendar, built once: seven days, and the bars over them.
    private sealed class CalendarWeekView
    {
        private readonly ProjectView view;
        public readonly Grid Row = new() { AllowDrop = true, Background = Ui.Transparent };
        public readonly CalendarDayView[] Days = new CalendarDayView[7];
        private readonly List<(Border Element, CalendarBar Bar)> bars = new();
        /// What the week shows, as text: it is filled again only when this differs.
        public string Stamp = "";
        public CalendarWeek? Week;
        /// Filled since it was last fitted to its height.
        public bool Unfitted;
        private int lit = -1;

        public CalendarWeekView(ProjectView view)
        {
            this.view = view;
            for (var column = 0; column < 7; column++)
            {
                Row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Days[column] = new CalendarDayView(view, column);
                Grid.SetColumn(Days[column].Cell, column);
                Row.Children.Add(Days[column].Cell);
            }
            // What a day has no room for is cut off, not drawn into the week below.
            Row.SizeChanged += (_, e) => Row.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            Row.DragOver += (_, e) =>
            {
                if (view.calendarDrag is not { } drag || Week is null) return;
                e.AcceptedOperation = DataPackageOperation.Move;
                var column = ColumnAt(e.GetPosition(Row).X);
                Light(column);
                // What is dragged says the date it would get.
                var (start, due) = CalendarDates(drag.Task, drag.Grabbed, drag.End, Week.Days[column]);
                (e.DragUIOverride.Caption, e.DragUIOverride.IsCaptionVisible, e.DragUIOverride.IsGlyphVisible) =
                    (start is not null && start != due ? Day.Range(start, due) : CalendarDate(due), true, false);
            };
            Row.DragLeave += (_, _) => Light(-1);
            Row.Drop += (_, e) =>
            {
                Light(-1);
                if (view.calendarDrag is not { } drag || Week is null) return;
                view.calendarDrag = null;
                if (view.Model.Tasks.FirstOrDefault(item => item.Id == drag.Task.Id) is not { } task) return;
                var (start, due) = CalendarDates(task, drag.Grabbed, drag.End, Week.Days[ColumnAt(e.GetPosition(Row).X)]);
                if (view.calendarRoot is { } root)
                {
                    var at = e.GetPosition(root);
                    view.calendarSlide = (task.Id, new Point(at.X - 20, at.Y - 12));
                }
                view.CalendarSetDates(task, start, due);
            };
        }

        private int ColumnAt(double x) => Math.Clamp((int)(x / Math.Max(Row.ActualWidth, 1) * 7), 0, 6);

        /// The day under a dragged task has the Selected fill.
        private void Light(int column)
        {
            if (lit == column) return;
            if (lit >= 0) Days[lit].Ground.Background = Days[lit].Resting;
            lit = column;
            if (lit >= 0) Days[lit].Ground.Background = Ui.Selected;
        }

        public void Fill(CalendarWeek week, int index, CalendarLayout layout, DateTime today, Dictionary<string, int> firstWeek)
        {
            (Week, Unfitted, lit) = (week, true, -1);
            foreach (var (element, _) in bars) Row.Children.Remove(element);
            bars.Clear();
            for (var column = 0; column < 7; column++) Days[column].Fill(week, column, index, layout, today, firstWeek);
            // Bars come first, over the days they span; a day's own tasks begin under them.
            foreach (var bar in week.Bars.Where(bar => bar.Ranged))
            {
                var element = view.CalendarChip(bar, week, firstWeek[bar.Task.Id] == index, out _);
                element.VerticalAlignment = VerticalAlignment.Top;
                element.Margin = new Thickness(bar.StartsBefore ? 0 : 6, CalendarDayTop + bar.Line * CalendarLine, bar.EndsAfter ? 1 : 7, 0);
                Grid.SetColumn(element, bar.Column);
                Grid.SetColumnSpan(element, bar.Span);
                Row.Children.Add(element);
                bars.Add((element, bar));
            }
        }

        /// Shows what fits in a row of `rowHeight`: the upper lines of bars, then each day's own
        /// tasks from the top; a day that leaves some out says how many.
        public void Fit(double rowHeight, double dayWidth)
        {
            if (Week is not { } week) return;
            Unfitted = false;
            var room = rowHeight - CalendarDayTop - 6;
            var lines = week.BarLines;
            var shown = lines * CalendarLine - 4 <= room ? lines : Math.Max(0, (int)((room - CalendarMoreHeight) / CalendarLine));
            // The field a task is written in has its place under them, whatever they are.
            if (Days.Any(day => view.calendarAdding == day.Date)) shown = Math.Min(shown, Math.Max(0, (int)((room - 28) / CalendarLine)));
            // A day under the last line shown needs room for its "2 more".
            while (shown > 0 && room - shown * CalendarLine < CalendarMoreHeight && Enumerable.Range(0, 7).Any(column =>
                week.Bars.Any(bar => bar.Ranged && bar.Line == shown - 1 && bar.Column <= column && column < bar.Column + bar.Span)
                && (Days[column].HasChips || week.Bars.Any(bar => bar.Ranged && bar.Line >= shown && bar.Column <= column && column < bar.Column + bar.Span)))) shown--;
            foreach (var (element, bar) in bars) element.Visibility = bar.Line < shown ? Visibility.Visible : Visibility.Collapsed;
            for (var column = 0; column < 7; column++)
            {
                var day = Days[column];
                var over = week.Bars.Where(bar => bar.Ranged && bar.Column <= column && column < bar.Column + bar.Span).ToList();
                var hidden = over.Count(bar => bar.Line >= shown) + day.Uncounted;
                var top = over.Where(bar => bar.Line < shown).Select(bar => bar.Line + 1).DefaultIfEmpty(0).Max() * CalendarLine;
                day.Items.Margin = new Thickness(0, CalendarDayTop - 6 + top, 0, 0);
                // The day's two edges and its padding are not the chip's.
                hidden += day.Place(room - top, dayWidth - 13, reserve: hidden > 0);
                day.ShowMore(hidden);
            }
        }
    }

    /// One day of the calendar, built once and filled with the day it shows: its number, the plus,
    /// its own tasks, and "2 more".
    private sealed class CalendarDayView
    {
        private readonly ProjectView view;
        /// The day itself takes the keyboard: arrows move between days.
        public readonly ContentControl Cell;
        public readonly Border Ground;
        public readonly StackPanel Items = new() { Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        private readonly Border mark;
        private readonly TextBlock number, weekNumber;
        private readonly Button add, more;
        private readonly List<(Border Chip, TextBlock Title)> chips = new();
        public DateTime Date;
        /// The day's fill when nothing is dragged over it: Sunk on a weekend.
        public Brush Resting = Ui.Transparent;
        /// Every task of the day, bars first.
        public IReadOnlyList<TaskItem> Tasks = Array.Empty<TaskItem>();
        /// The day's own tasks past the ones a chip was built for.
        public int Uncounted;
        public bool HasChips => chips.Count > 0;

        public CalendarDayView(ProjectView view, int column)
        {
            this.view = view;
            number = Ui.Text("", 12);
            (number.HorizontalAlignment, number.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
            mark = new Border { Child = number, MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(12) };
            // The week's number, in the first day of each row.
            weekNumber = Ui.Small("").Margin(6, 0, 0, 0);
            weekNumber.VerticalAlignment = VerticalAlignment.Center;
            add = Ui.IconButton(LineIcon.Plus, "New task on this day", () => view.CalendarAdd(Date), "N");
            (add.Width, add.Height, add.MinWidth, add.MinHeight, add.Opacity) = (22, 22, 0, 0, 0);
            add.Padding = new Thickness(0);
            // The grid is one Tab stop; the plus is for the pointer, and N on the day is its key.
            add.IsTabStop = false;
            var top = Ui.Columns("auto,auto,*,auto", mark, weekNumber, null, add);
            (top.Height, top.VerticalAlignment) = (24, VerticalAlignment.Top);
            more = new Button
            {
                Height = CalendarMoreHeight,
                MinHeight = 0,
                Padding = new Thickness(6, 0, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = Ui.Transparent,
                BorderThickness = new Thickness(0),
                IsTabStop = false,
                Visibility = Visibility.Collapsed,
            };
            more.Click += (_, _) => view.CalendarDayList(this);
            var inner = new Grid { Padding = new Thickness(6) };
            inner.Children.Add(Items);
            inner.Children.Add(top);
            // A line right of and below each day; the last day's right line is the No date column's.
            Ground = new Border { Child = inner, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, column == 6 ? 0 : 1, 1) };
            Cell = new ContentControl
            {
                Content = Ground,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                IsTabStop = true,
                UseSystemFocusVisuals = true,
            };
            // The plus shows with the pointer or the keyboard on the day.
            var (over, within) = (false, false);
            void Show(bool _) => add.Opacity = over || within ? 1 : 0;
            Ground.PointerEntered += (_, _) => Show(over = true);
            Ground.PointerExited += (_, _) => Show(over = false);
            Cell.GotFocus += (_, _) =>
            {
                view.calendarLast = Date;
                Show(within = true);
            };
            Cell.LostFocus += (_, _) => Show(within = false);
            Cell.SizeChanged += (_, e) => weekNumber.Visibility = e.NewSize.Width < 80 ? Visibility.Collapsed : Visibility.Visible;
            Cell.KeyDown += (_, e) => view.CalendarKey(this, e);
            Cell.Tapped += (_, _) => Cell.Focus(FocusState.Pointer);
            // A double click on a day's empty space adds; a task's own double click doesn't come here.
            Cell.DoubleTapped += (_, e) =>
            {
                if (e.OriginalSource is TextBox || TaskChips.ButtonAt(e.OriginalSource, Cell) is not null) return;
                e.Handled = true;
                view.CalendarAdd(Date);
            };
        }

        public void Fill(CalendarWeek week, int at, int index, CalendarLayout layout, DateTime today, Dictionary<string, int> firstWeek)
        {
            Date = week.Days[at];
            var key = Day.String(Date);
            var outside = layout == CalendarLayout.Month && Date.Month != view.calendarAnchor.Month;
            var isToday = Date == today;
            number.Text = CalendarPlanner.DayLabel(Date);
            // Today is a filled circle in the accent with the page's color as its text.
            (number.Foreground, number.FontWeight) = (isToday ? Ui.PageBackground : outside ? Ui.TextTertiary : Ui.TextSecondary, isToday ? FontWeights.SemiBold : FontWeights.Normal);
            mark.Background = isToday ? Ui.Accent : Ui.Transparent;
            mark.Padding = new Thickness(number.Text.Length > 2 ? 7 : 0, 0, number.Text.Length > 2 ? 7 : 0, 0);
            AutomationProperties.SetAutomationId(number, isToday ? "calendar-today-mark" : "");
            AutomationProperties.SetName(number, isToday ? "Today" : number.Text);
            weekNumber.Text = at == 0 ? CalendarPlanner.WeekLabel(week.Number, false) : "";
            if (at == 0) weekNumber.Id($"calendar-week-{key}", $"Week {week.Number}");
            Resting = Date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? Ui.Sunk : Ui.Transparent;
            Ground.Background = Resting;
            Tasks = week.On(at).ToList();
            Cell.Id($"calendar-day-{key}", $"{Date.ToString("D", CultureInfo.CurrentCulture)}, {(Tasks.Count == 1 ? "1 task" : $"{Tasks.Count} tasks")}");
            add.Id($"calendar-add-{key}", $"New task due {key}");

            Items.Children.Clear();
            chips.Clear();
            if (ReferenceEquals(view.calendarAddIn, Items)) view.calendarAddIn = null;
            if (view.calendarAdding == Date)
            {
                // The field is in one day at a time: out of the day it was in, into this one.
                view.calendarAddIn?.Children.Remove(view.calendarAddBox);
                Items.Children.Add(view.calendarAddBox);
                view.calendarAddIn = Items;
            }
            var own = week.Bars.Where(bar => !bar.Ranged && bar.Column == at).OrderBy(bar => bar.Line).ToList();
            foreach (var bar in own.Take(CalendarChipsADay))
            {
                var chip = view.CalendarChip(bar, week, firstWeek[bar.Task.Id] == index, out var title);
                Items.Children.Add(chip);
                chips.Add((chip, title));
            }
            Uncounted = Math.Max(0, own.Count - CalendarChipsADay);
            Items.Children.Add(more);
        }

        /// Shows as many of the day's chips as fit in `room`, with a title of two lines where
        /// there is room for it, and returns how many are left out.
        public int Place(double room, double width, bool reserve)
        {
            var field = ReferenceEquals(view.calendarAddIn, Items) ? 34.0 : 0;
            int Try(double limit)
            {
                var (y, placed) = (field, 0);
                foreach (var (chip, title) in chips)
                {
                    chip.Visibility = Visibility.Visible;
                    title.MaxLines = 2;
                    chip.Measure(new Size(Math.Max(width, 1), double.PositiveInfinity));
                    if (y + chip.DesiredSize.Height > limit)
                    {
                        title.MaxLines = 1;
                        chip.Measure(new Size(Math.Max(width, 1), double.PositiveInfinity));
                        if (y + chip.DesiredSize.Height > limit) break;
                    }
                    y += chip.DesiredSize.Height + 4;
                    placed++;
                }
                return placed;
            }
            var fit = reserve ? -1 : Try(room);
            // Not all of them: the ones that fit above the line that says how many more.
            if (fit != chips.Count) fit = Try(room - CalendarMoreHeight - 4);
            for (var index = fit; index < chips.Count; index++) chips[index].Chip.Visibility = Visibility.Collapsed;
            return chips.Count - fit;
        }

        public void ShowMore(int count)
        {
            more.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (count == 0) return;
            var key = Day.String(Date);
            more.Content = Ui.Small($"{count} more", Ui.TextSecondary);
            more.Id($"calendar-more-{key}", $"{count} more on {key}");
        }
    }

    /// Hands the No date list a card for a task: one that scrolled away where there is one.
    private sealed class CalendarLooseFactory(ProjectView view) : IElementFactory
    {
        private readonly Stack<CalendarLooseCard> free = new();

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var card = free.Count > 0 ? free.Pop() : new CalendarLooseCard(view);
            card.Fill((TaskItem)args.Data);
            return card;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is CalendarLooseCard card) free.Push(card);
        }
    }

    /// A task without a due date: its ring and its title. It drags onto a day.
    private sealed class CalendarLooseCard : Grid
    {
        private readonly ProjectView view;
        private readonly Border ring = new() { Width = 14, Height = 14 };
        private readonly TextBlock title = Ui.Text("", 13, null, null, wrap: true);
        private string ringKey = "";
        private TaskItem? task;

        public CalendarLooseCard(ProjectView view)
        {
            this.view = view;
            (title.MaxLines, title.TextTrimming) = (2, TextTrimming.CharacterEllipsis);
            (ring.VerticalAlignment, ring.Margin) = (VerticalAlignment.Top, new Thickness(0, 2, 7, 0));
            Children.Add(Ui.Columns("auto,*", ring, title));
            Padding = new Thickness(11, 9, 11, 9);
            MinHeight = 40;
            CornerRadius = new CornerRadius(8);
            Background = Ui.Raised;
            BorderBrush = Ui.Line;
            BorderThickness = new Thickness(1);
            CanDrag = true;
            this.Hand().Tapped += (_, _) =>
            {
                if (task is not null) view.Model.SelectedTaskId = task.Id;
            };
            DoubleTapped += (_, _) =>
            {
                if (task is not null) view.Model.OpenTaskPage(task);
            };
            Cursors.Menu[this] = Parts.TaskMenu(view.shell, () => task!);
            DragStarting += (_, args) =>
            {
                if (task is null) return;
                view.calendarDrag = (task, null, 'm');
                args.Data.SetText(view.Model.Identifier(task));
                args.Data.RequestedOperation = DataPackageOperation.Move;
            };
            DropCompleted += (_, _) => view.calendarDrag = null;
        }

        public void Fill(TaskItem item)
        {
            task = item;
            var name = view.Model.Identifier(item);
            var key = $"{item.LaneId}|{item.Status}";
            if (key != ringKey)
            {
                ringKey = key;
                ring.Child = view.CalendarRing(item);
            }
            title.Text = item.Title;
            ToolTipService.SetToolTip(this, $"{name} {item.Title}");
            BorderBrush = view.Model.SelectedTaskId == item.Id ? Ui.Accent : Ui.Line;
            this.Id($"calendar-no-date-{name}", $"{name} {item.Title}, no due date");
        }
    }
}
