using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Tavlane.Core;
using Windows.System;

namespace Tavlane.App;

/// <summary>
/// A small list in a flyout, in place of a combo box: type to filter, Up and Down move the mark,
/// Return takes the marked row, and a row's own digit takes it while nothing is typed. With `stays`
/// a pick leaves it open and reads the rows again (labels, where several are on at once).
/// A `quiet` list shows no field until something is typed in it (priority, dates).
/// </summary>
public static class PickList
{
    public sealed record Row(string Text, Action Pick, UIElement? Icon = null, bool Current = false)
    {
        /// At the right in the third text color: a task's id, the day a name stands for.
        public string Note { get; init; } = "";
        /// The digit that takes the row.
        public string Key { get; init; } = "";
        /// A line stands above it: it is another kind of choice than the rows before it.
        public bool Apart { get; init; }
        /// The list closes with it even when it `stays`.
        public bool Closes { get; init; }
        /// Opens another list beside this row in place of `Pick`; the action it gets closes this one.
        public Action<FrameworkElement, Action>? Beside { get; init; }
        public string? Id { get; init; }
    }

    private static bool Held(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// The frame of a list: 6 px around the rows and the corners of a menu.
    internal static Style Frame()
    {
        if (Ui.UsesTintedOverlays) return Ui.OverlayStyle<FlyoutPresenter>();
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        return style;
    }

    /// `at` in `host`, moved left only as far as the window's edge asks: the system would turn a flyout
    /// that doesn't fit over to the other side of its button.
    internal static Windows.Foundation.Point Within(FrameworkElement host, Windows.Foundation.Point at, double width)
    {
        if (host.XamlRoot is not { } root) return at;
        var left = host.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
        return new(Math.Max(8 - left, Math.Min(at.X, root.Size.Width - left - width - 14)), at.Y);
    }

    /// Shows the list under `anchor`, or at `at` in it when the anchor is a kept element that outlives
    /// the button asked from. `head` says over the rows what they are.
    public static Flyout Show(FrameworkElement anchor, string name, Func<IReadOnlyList<Row>> rows,
        Windows.Foundation.Point? at = null, bool stays = false, Action? closed = null, double width = 208, string? typed = null,
        Func<string, Row?>? other = null, bool quiet = false, FlyoutPlacementMode placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, string id = "pick", string? head = null)
    {
        // `typed` is what was typed on a cell to open the list: it is the filter's first text.
        var filter = new TextBox { InputScope = Ui.NoSuggestions(), PlaceholderText = "Type to filter", Text = typed ?? "", BorderThickness = new Thickness(0), Padding = new Thickness(10, 6, 10, 6) }.Id($"{id}-filter", name);
        filter.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            filter.Resources["TextControlBackground" + state] = Ui.Transparent;
            filter.Resources["TextControlBorderBrush" + state] = Ui.Transparent;
        }
        var field = new Border { Child = filter, Height = 32, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(0, 0, 0, 4) };
        var list = new StackPanel().Id($"{id}-list", name);
        // The rows from the last line on stay in view under a long list: New label, Paste a web address.
        var foot = new StackPanel();
        var flyout = Motion.Opens(new Flyout { Placement = placement, FlyoutPresenterStyle = Frame() });
        var shown = new List<Row>();
        var buttons = new List<Button>();
        var marked = 0;

        void Mark()
        {
            for (var index = 0; index < buttons.Count; index++) buttons[index].Background = index == marked ? Ui.Hover : Ui.Transparent;
            if (marked < buttons.Count && marked > 0) buttons[marked].StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
        }

        void Fill()
        {
            var words = filter.Text.Trim();
            // The field keeps the keyboard while it doesn't show: a letter typed brings it up.
            field.Height = quiet && words.Length == 0 ? 0 : 32;
            field.Opacity = quiet && words.Length == 0 ? 0 : 1;
            field.Margin = new Thickness(0, 0, 0, quiet && words.Length == 0 ? 0 : 4);
            shown = rows().Where(row => words.Length == 0 || $"{row.Note} {row.Text}".Contains(words, StringComparison.CurrentCultureIgnoreCase)).ToList();
            // What the typed text itself can be, as the last row: a pasted web address is a link.
            if (words.Length > 0 && other?.Invoke(words) is { } typedRow) shown.Add(typedRow);
            marked = Math.Clamp(marked, 0, Math.Max(shown.Count - 1, 0));
            list.Children.Clear();
            foot.Children.Clear();
            buttons.Clear();
            var last = shown.FindLastIndex(row => row.Apart);
            if (head is not null && shown.Count > 0) list.Children.Add(Ui.Small(head, Ui.TextTertiary).Margin(10, 5, 10, 5));
            var icons = shown.Any(row => row.Icon is not null);
            foreach (var row in shown)
            {
                var into = last > 0 && buttons.Count >= last ? foot : list;
                if (row.Apart && buttons.Count > 0) into.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 5, 0, 5) });
                var label = Ui.Text(row.Text, 13);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                var picture = icons ? new Grid { Width = 16, Margin = new Thickness(0, 0, 9, 0) } : null;
                if (row.Icon is FrameworkElement icon) picture!.Children.Add(icon.Center());
                Button button = null!;
                button = Ui.Subtle(Ui.Columns("auto,*,auto,auto,auto,auto", picture, label,
                    row.Note.Length > 0 ? Ui.Small(row.Note, Ui.TextTertiary).Align(vertical: VerticalAlignment.Center).Margin(12, 0, 0, 0) : null,
                    row.Key.Length > 0 && words.Length == 0 ? Ui.KeyCap(row.Key).Margin(8, 0, 0, 0) : null,
                    row.Current ? Ui.Icon(LineIcon.Check, 14, Ui.Accent).Margin(8, 0, 0, 0) : null,
                    row.Beside is not null ? Ui.Icon(LineIcon.ChevronRight, 14, Ui.TextSecondary).Margin(8, 0, -4, 0) : null), () => Choose(row, button));
                button.Height = 32;
                button.Padding = new Thickness(10, 0, 10, 0);
                AutomationProperties.SetName(button, (row.Note.Length > 0 ? $"{row.Text}, {row.Note}" : row.Text) + (row.Current ? ", chosen" : ""));
                if (row.Id is { } id) AutomationProperties.SetAutomationId(button, id);
                buttons.Add(button);
                into.Children.Add(button);
            }
            if (shown.Count == 0) list.Children.Add(Ui.Small("Nothing matches", Ui.TextTertiary).Margin(10, 6, 10, 6));
            Mark();
        }

        void Choose(Row row, FrameworkElement button)
        {
            if (row.Beside is { } open)
            {
                marked = shown.IndexOf(row);
                Mark();
                open(button, flyout.Hide);
                return;
            }
            var open_ = stays && !row.Closes;
            if (!open_) flyout.Hide();
            row.Pick();
            if (open_) Fill();
        }

        filter.TextChanged += (_, _) =>
        {
            marked = 0;
            Fill();
        };
        filter.PreviewKeyDown += (_, e) =>
        {
            var digit = e.Key is >= VirtualKey.Number0 and <= VirtualKey.Number9 ? e.Key - VirtualKey.Number0
                : e.Key is >= VirtualKey.NumberPad0 and <= VirtualKey.NumberPad9 ? e.Key - VirtualKey.NumberPad0
                : -1;
            if (e.Key is VirtualKey.Down or VirtualKey.Up)
            {
                marked = Math.Clamp(marked + (e.Key == VirtualKey.Down ? 1 : -1), 0, Math.Max(shown.Count - 1, 0));
                Mark();
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Enter || (e.Key == VirtualKey.Right && filter.Text.Length == 0 && marked < shown.Count && shown[marked].Beside is not null))
            {
                if (marked < shown.Count) Choose(shown[marked], buttons[marked]);
                e.Handled = true;
            }
            else if (digit >= 0 && filter.Text.Length == 0 && shown.Any(row => row.Key.Length > 0)
                && !Held(VirtualKey.Control) && !Held(VirtualKey.Menu) && !Held(VirtualKey.Shift))
            {
                var index = shown.FindIndex(row => row.Key == digit.ToString());
                if (index >= 0) Choose(shown[index], buttons[index]);
                e.Handled = true;
            }
        };

        var content = Ui.Column(0, field, new ScrollViewer
        {
            Content = list,
            MaxHeight = 320,
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, foot).Width(width - 12);
        flyout.Content = content;
        flyout.Opened += (_, _) =>
        {
            // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
            Cursors.Watch(content);
            filter.Focus(FocusState.Programmatic);
            filter.SelectionStart = filter.Text.Length;
        };
        if (closed is not null) flyout.Closed += (_, _) => closed();
        Fill();
        if (at is { } point) flyout.ShowAt(anchor, new FlyoutShowOptions { Position = Within(anchor, point, width), Placement = placement });
        else flyout.ShowAt(anchor);
        return flyout;
    }
}

/// <summary>
/// The rows of a task's values, the same in every list that changes them (the panel, the full page,
/// New task, List, Table): status, priority, type, module, labels, and a day.
/// </summary>
internal static class Picks
{
    private static FrameworkElement Icon(LineIcon icon) => Ui.Icon(icon, 14, Ui.TextSecondary);

    public static List<PickList.Row> Status(AppModel model, IEnumerable<Lane> lanes, Func<Lane, bool> current, Action<Lane> pick) =>
        lanes.Select((lane, index) => new PickList.Row(lane.Name, () => pick(lane), Parts.LaneIcon(model, lane, 14), current(lane))
        {
            Key = index < 9 ? (index + 1).ToString() : "",
        }).ToList();

    /// The digits count up with the priority, as its bars do.
    public static List<PickList.Row> Priority(Func<Priority, bool> current, Action<Priority> pick) =>
        Names.Priorities.Select((value, index) => new PickList.Row(value.Title(), () => pick(value), Parts.PriorityIcon(value, 14), current(value))
        {
            Key = (Names.Priorities.Length - 1 - index).ToString(),
        }).ToList();

    public static List<PickList.Row> Kind(Func<TaskKind, bool> current, Action<TaskKind> pick) =>
        Names.Kinds.Select(value => new PickList.Row(value.Title(), () => pick(value), Parts.KindIcon(value, 14), current(value))).ToList();

    public static List<PickList.Row> Module(MainWindow shell, string projectId, Func<string?, bool> current, Action<string?> pick)
    {
        var rows = shell.Model.ModulesFor(projectId).Select(module =>
            new PickList.Row(module.Name, () => pick(module.Id), Icon(LineIcon.Modules), current(module.Id))).ToList();
        rows.Add(new PickList.Row("No module", () => pick(null), Icon(LineIcon.Close), current(null)));
        rows.Add(new PickList.Row("New module", () => _ = shell.ShowDialog(Dialogs.ModuleEditor(shell, new Module { ProjectId = projectId }, isNew: true, made: pick)), Icon(LineIcon.Plus)) { Apart = true });
        return rows;
    }

    /// Several labels can be on: the list stays open, and `toggle` turns one on or off.
    public static List<PickList.Row> Labels(MainWindow shell, string projectId, Func<TaskLabel, bool> has, Action<TaskLabel> toggle, bool any, Action clear, Action? added = null)
    {
        var rows = shell.Model.LabelsFor(projectId).Select(label =>
            new PickList.Row(label.Name, () => toggle(label), Ui.Dot(Theme.Label(label.Color), 8), has(label))).ToList();
        rows.Add(new PickList.Row("No label", clear, Icon(LineIcon.Close), !any) { Closes = true });
        rows.Add(new PickList.Row("New label", () => _ = shell.ShowDialog(Dialogs.NewLabel(shell, projectId, toggle, added)), Icon(LineIcon.Plus)) { Apart = true, Closes = true });
        return rows;
    }

    /// A day by its name, as words ("fri", "jan 3"), or from a month beside the list. `id` starts the AutomationIds.
    public static Flyout Day(FrameworkElement host, Windows.Foundation.Point at, string id, string name, string? set, Action<string?> save, Action? closed = null, string? typed = null)
    {
        var soon = Core.Day.Soon();
        var rows = () =>
        {
            var list = soon.Select(day => new PickList.Row(day.Name, () => save(day.Date), Icon(LineIcon.Calendar), day.Date == set) { Note = day.Says }).ToList();
            list.Add(new PickList.Row("Pick a date", () => { }, Icon(LineIcon.Calendar))
            {
                Apart = true,
                Id = $"{id}-pick",
                Note = set is not null && soon.All(day => day.Date != set) ? Core.Day.Label(set) : "",
                Beside = (row, close) => Month(row, id, name, set, day =>
                {
                    close();
                    save(day);
                }),
            });
            list.Add(new PickList.Row("No date", () => save(null), Icon(LineIcon.Close), set is null) { Id = id.Insert(id.IndexOf('-') + 1, "clear-") });
            return (IReadOnlyList<PickList.Row>)list;
        };
        return PickList.Show(host, name, rows, at, closed: closed, width: 232, typed: typed, quiet: true, other: words =>
            Spreadsheet.TryDay(words, out var day) && day is not null ? new PickList.Row(Core.Day.Label(day), () => save(day), Icon(LineIcon.Calendar)) : null);
    }

    /// The control keeps so much room beside the weekdays' names that "Su" breaks in two at this size.
    private static void NameDays(DependencyObject at)
    {
        for (var index = 0; index < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(at); index++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(at, index);
            if (child is TextBlock { Name: var name } day && name.StartsWith("WeekDay", StringComparison.Ordinal))
                (day.Margin, day.Padding, day.FontSize, day.TextWrapping, day.HorizontalAlignment) = (new Thickness(0, 6, 0, 6), new Thickness(0), 12, TextWrapping.NoWrap, HorizontalAlignment.Center);
            else NameDays(child);
        }
    }

    private static void Month(FrameworkElement row, string id, string name, string? set, Action<string> pick)
    {
        var small = new Style(typeof(CalendarViewDayItem));
        small.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 32.0));
        small.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 30.0));
        var calendar = new CalendarView
        {
            SelectionMode = CalendarViewSelectionMode.Single,
            IsTodayHighlighted = true,
            BorderThickness = new Thickness(0),
            Background = Ui.Transparent,
            DayItemFontSize = 12,
            CalendarViewDayItemStyle = small,
            MinWidth = 0,
            Width = 238,
            Height = 290,
            FirstDayOfWeek = (Windows.Globalization.DayOfWeek)(int)System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek,
        }.Id($"{id}-calendar", name);
        if (Core.Day.Date(set) is { } day)
        {
            calendar.SelectedDates.Add(new DateTimeOffset(day));
            calendar.SetDisplayDate(new DateTimeOffset(day));
        }
        var flyout = Motion.Opens(new Flyout { Content = calendar, Placement = FlyoutPlacementMode.LeftEdgeAlignedTop, FlyoutPresenterStyle = PickList.Frame() });
        calendar.SelectedDatesChanged += (_, e) =>
        {
            if (e.AddedDates.Count == 0) return;
            flyout.Hide();
            pick(Core.Day.String(e.AddedDates[0].LocalDateTime));
        };
        flyout.Opened += (_, _) =>
        {
            Cursors.Watch(calendar);
            NameDays(calendar);
            calendar.Focus(FocusState.Programmatic);
        };
        flyout.ShowAt(row);
    }
}
