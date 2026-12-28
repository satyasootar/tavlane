using System.Globalization;

namespace Tavlane.Core;

/// How much time the timeline shows, by how wide a day is: Days, Weeks, and Months to the user.
/// The names are the older ones, since the setting keeps them.
public enum GanttScale { Week, Month, Quarter }

/// One work item on the timeline, from its first to its last day, both included.
public sealed record GanttBar(TaskItem Task, DateTime Start, DateTime End);

/// A module's dated work items, the first to start on top; `Module` is null for the items without
/// one. `Done` of `Total` counts all of its items, also the ones without a date.
public sealed record GanttGroup(Module? Module, IReadOnlyList<GanttBar> Bars, int Done, int Total);

/// What the Gantt layout draws: the days it spans, the bars by module, and the open items without a date.
public sealed record GanttChart(DateTime From, DateTime To, IReadOnlyList<GanttGroup> Groups, IReadOnlyList<TaskItem> Unscheduled)
{
    public int Days => (To - From).Days + 1;

    /// The day's column, counted from `From`.
    public int Offset(DateTime day) => (day.Date - From).Days;
}

public static class Gantt
{
    /// The ISO week a day is in: weeks start on Monday and week 1 holds the year's first Thursday,
    /// so the last days of December can be in week 1 of the next year and the first days of
    /// January in week 52 or 53 of the last. Every week number the app shows comes from here.
    public static (int Year, int Week) Week(DateTime day) => (ISOWeek.GetYear(day), ISOWeek.GetWeekOfYear(day));

    /// The days from the start date to the due date, counting both: "1 day", "7 days". Empty
    /// unless the item has both dates in order.
    public static string Duration(TaskItem task)
    {
        if (Day.Date(task.StartDate) is not { } start || Day.Date(task.DueDate) is not { } due || due < start) return "";
        var days = (due - start).Days + 1;
        return days == 1 ? "1 day" : $"{days} days";
    }

    /// How near an open item's deadline is, as how red its bar is: 0 with more than a week to go,
    /// rising a step a day over the last 7 days to 0.875 on the due date, and 1 once overdue.
    /// A done item, and one without a due date, is 0.
    public static double Urgency(TaskItem task, DateTime today)
    {
        if (task.Status == TaskStatus.Done || Day.Date(task.DueDate) is not { } due) return 0;
        var left = (due - today.Date).Days;
        return left < 0 ? 1 : left >= 7 ? 0 : (7 - left) / 8.0;
    }

    /// A bar's color: the status color (gray without one) blended towards red by `Urgency`.
    public static string BarColor(TaskItem task, DateTime today) =>
        Hsb.Mix(task.Status.Color() ?? Palette.Hex("gray"), Palette.Hex("red"), Urgency(task, today));

    /// How many days the timeline draws: the chart's own, and at least enough to fill `room` to the
    /// right of `left`, where its left edge is scrolled to. With that, the left edge can stay on
    /// its day however wide the page gets.
    public static int DaysToDraw(int chartDays, double left, double room, double dayWidth) =>
        Math.Max(chartDays, (int)Math.Ceiling((left + room) / dayWidth));

    /// The room the title inside a bar has to move in: the bar's width less the title's and the
    /// 7 px of padding at each end, and a pixel to spare, since the padding takes whole pixels at
    /// 125 % and a title that fit to the pixel lost its last letters to an ellipsis. Under 0, the
    /// title doesn't fit in the bar and goes beside it.
    public static double TitleRoom(double titleWidth, double barWidth) => barWidth - 15 - Math.Ceiling(titleWidth);

    /// How far the title inside a bar moves right, so it stays in view while its bar is scrolled
    /// through the timeline's left edge at `scrolledTo`. Nothing when what is left of the bar in
    /// view is too narrow for the whole title (`room` is `TitleRoom`): a title shows whole or not
    /// at all, never as a piece at the edge (OB-33).
    public static double? TitleShift(double barLeft, double room, double scrolledTo)
    {
        var shift = Math.Max(0, scrolledTo - barLeft);
        return shift <= room ? shift : null;
    }

    /// Whether a header cell's text ("W27", "Dec", a day's letter) shows whole in a cell `room`
    /// wide, beside the cell's note (the day's number) when it has one, with 4 px between them.
    /// The note stays; a text that doesn't fit is left out, not cut to "W..." (OB-33).
    public static bool CellTextFits(double textWidth, double noteWidth, double room) =>
        Math.Ceiling(textWidth) + (noteWidth > 0 ? Math.Ceiling(noteWidth) + 4 : 0) <= room;

    /// Where a bar is against the part of the timeline in view: -1 off to the left, 1 off to the
    /// right, 0 when any of it shows. The arrow on a row points that way and goes at 0.
    public static int OutOfView(double left, double width, double offset, double viewport) =>
        left + width <= offset ? -1 : left >= offset + viewport ? 1 : 0;

    /// Lays out `tasks` (in board order, already filtered) on a timeline. A bar runs from the start
    /// date to the due date; an item with one of the two is a one-day mark on it; an item with
    /// neither is unscheduled, and left out once it is done. The timeline starts on a Monday at least a week before the first
    /// bar and four weeks before today, so today can stand in from its left edge at any scale, and ends three weeks after the last.
    public static GanttChart Plan(IReadOnlyList<TaskItem> tasks, IReadOnlyList<Module> modules, DateTime today)
    {
        var bars = new List<GanttBar>();
        var unscheduled = new List<TaskItem>();
        foreach (var task in tasks)
        {
            var start = Day.Date(task.StartDate);
            var due = Day.Date(task.DueDate);
            if ((start ?? due) is not { } first)
            {
                if (task.Status != TaskStatus.Done) unscheduled.Add(task);
                continue;
            }
            var last = due ?? first;
            // The store refuses a start after the due date, but edits from another device arrive
            // one field at a time; such an item shows on the day it is due.
            bars.Add(new GanttBar(task, last < first ? last : first, last));
        }
        today = today.Date;
        var from = bars.Select(bar => bar.Start).Append(today.AddDays(-21)).Min().AddDays(-7);
        from = from.AddDays(-(((int)from.DayOfWeek + 6) % 7));
        var to = bars.Select(bar => bar.End).Append(today).Max().AddDays(21);
        var known = modules.Select(module => module.Id).ToHashSet(StringComparer.Ordinal);
        GanttGroup Group(Module? module)
        {
            bool Own(TaskItem task) => module is null ? task.ModuleId is not { } id || !known.Contains(id) : task.ModuleId == module.Id;
            return new GanttGroup(module, bars.Where(bar => Own(bar.Task)).OrderBy(bar => bar.Start).ToList(),
                tasks.Count(task => Own(task) && task.Status == TaskStatus.Done), tasks.Count(Own));
        }
        var groups = modules.Select(Group).Append(Group(null))
            .Where(group => group.Bars.Count > 0)
            .ToList();
        return new GanttChart(from, to, groups, unscheduled);
    }
}
