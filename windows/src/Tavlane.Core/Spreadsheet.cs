using System.Globalization;

namespace Tavlane.Core;

/// The columns of the Spreadsheet view. `Title` is the fixed first column (id and title); the
/// others can be hidden, resized, and sorted by.
public enum SheetColumn { Title, Status, Priority, Type, Start, Due, Module, Labels, Created, Completed, Commit }

/// The column the Spreadsheet is sorted by. Without one the rows are in board order.
public sealed record SheetSort(SheetColumn Column, bool Descending);

/// The Table's rules (the view was called Spreadsheet, and its names in code and settings still
/// are): its columns, what a click on a header does to the sort, the order of the rows, what a
/// typed or pasted text means in a cell, and how the per-project choices (hidden columns, their
/// order, widths, sort) are kept as settings.
public static class Spreadsheet
{
    /// The columns after the fixed one, in their own order.
    public static readonly SheetColumn[] Columns =
    {
        SheetColumn.Status, SheetColumn.Priority, SheetColumn.Labels, SheetColumn.Module, SheetColumn.Due, SheetColumn.Type,
        SheetColumn.Start, SheetColumn.Created, SheetColumn.Completed, SheetColumn.Commit,
    };

    /// The columns a project that never chose shows only when asked: the `sheetHidden` setting's default.
    public const string DefaultHidden = "start,created,completed,commit";

    public const double MinWidth = 60, MaxWidth = 600;

    public static string Key(this SheetColumn column) => AppSettings.RawValue(column);

    public static string Title(this SheetColumn column) => column switch
    {
        SheetColumn.Title => "Task",
        SheetColumn.Labels => "Label",
        _ => column.ToString(),
    };

    public static double DefaultWidth(this SheetColumn column) => column switch
    {
        // The first column fills what the others leave; this is the least it is given.
        SheetColumn.Title => 280,
        SheetColumn.Status or SheetColumn.Type => 130,
        SheetColumn.Due or SheetColumn.Start => 96,
        // Seven characters of the hash and a date ("1c8d998 · Dec 23, 2026") in the fixed-width font.
        SheetColumn.Commit => 210,
        SheetColumn.Created or SheetColumn.Completed => 120,
        _ => 110,
    };

    /// Whether the value is changed in the cell. Created, Completed, and Commit are read-only.
    public static bool IsEditable(this SheetColumn column) => column is not (SheetColumn.Created or SheetColumn.Completed or SheetColumn.Commit);

    private static SheetColumn? Column(string key) =>
        Enum.GetValues<SheetColumn>().Cast<SheetColumn?>().FirstOrDefault(column => column!.Value.Key() == key);

    /// A click on a header: ascending, then descending, then board order again.
    public static SheetSort? NextSort(SheetSort? current, SheetColumn column) =>
        current?.Column != column ? new SheetSort(column, false) : current.Descending ? null : new SheetSort(column, true);

    /// "due:desc", "priority", or "" for board order. Anything unreadable is board order.
    public static SheetSort? ParseSort(string setting)
    {
        var parts = setting.Split(':');
        return Column(parts[0]) is { } column ? new SheetSort(column, parts.Length > 1 && parts[1] == "desc") : null;
    }

    public static string FormatSort(SheetSort? sort) => sort is null ? "" : sort.Descending ? $"{sort.Column.Key()}:desc" : sort.Column.Key();

    /// The hidden columns, kept as "created,commit". The fixed column can't be hidden.
    public static HashSet<SheetColumn> ParseHidden(string setting) =>
        setting.Split(',').Select(Column).OfType<SheetColumn>().Where(column => column != SheetColumn.Title).ToHashSet();

    public static string FormatHidden(IEnumerable<SheetColumn> hidden) => string.Join(",", Columns.Where(hidden.Contains).Select(Key));

    /// The columns after the fixed one in the order the user gave them ("due,status"). The ones the
    /// setting doesn't name follow in their own order, so a column added later still has a place.
    public static List<SheetColumn> ParseOrder(string setting)
    {
        var named = setting.Split(',').Select(Column).OfType<SheetColumn>().Where(column => column != SheetColumn.Title).Distinct().ToList();
        return named.Concat(Columns.Where(column => !named.Contains(column))).ToList();
    }

    /// "" while the order is the columns' own.
    public static string FormatOrder(IReadOnlyList<SheetColumn> order) => order.SequenceEqual(Columns) ? "" : string.Join(",", order.Select(Key));

    /// The order with `column` taken out and put in front of `before`, or at the end without one.
    public static List<SheetColumn> Moved(IReadOnlyList<SheetColumn> order, SheetColumn column, SheetColumn? before)
    {
        var next = order.Where(other => other != column).ToList();
        var at = before is { } target ? next.IndexOf(target) : -1;
        next.Insert(at < 0 ? next.Count : at, column);
        return next;
    }

    /// A date as it is typed in a cell: "today", "tomorrow", a weekday ("fri": the next one after
    /// today), a day of a month ("jan 3", "3 jan": the next one from today on), or 2026-12-27.
    /// Empty text is no date. False when the text is none of these.
    public static bool TryDay(string text, out string? day)
    {
        day = null;
        var words = text.Trim().ToLowerInvariant();
        if (words is "" or "none" or "-") return true;
        var today = Day.Now().Date;
        DateTime? date = words switch
        {
            "today" => today,
            "tomorrow" => today.AddDays(1),
            "yesterday" => today.AddDays(-1),
            _ => null,
        };
        for (var ahead = 1; ahead <= 7 && date is null && words.Length >= 3; ahead++)
        {
            if (today.AddDays(ahead).DayOfWeek.ToString().StartsWith(words, StringComparison.OrdinalIgnoreCase)) date = today.AddDays(ahead);
        }
        if (date is null && DateTime.TryParseExact(words, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) date = exact;
        if (date is null)
        {
            // A day without a year is the next such day: "jan 3" typed in December is next January's.
            var formats = new[] { "MMM d yyyy", "MMMM d yyyy", "d MMM yyyy", "d MMMM yyyy" };
            foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.CurrentCulture })
            {
                if (!DateTime.TryParseExact($"{words} {today.Year}", formats, culture, DateTimeStyles.AllowWhiteSpaces, out var named)) continue;
                date = named < today ? named.AddYears(1) : named;
                break;
            }
        }
        // Numbers only ("3/1", "3.1.27"): with a month's name, "feb 30" would be read as February 2030.
        if (date is null && words.Any(char.IsDigit) && !words.Any(char.IsLetter) && DateTime.TryParse(words, CultureInfo.CurrentCulture, DateTimeStyles.None, out var any)) date = any.Date;
        if (date is null) return false;
        day = Day.String(date.Value);
        return true;
    }

    /// A cell as text, for the clipboard: what `Edit` reads back as the same value.
    public static string Text(SheetColumn column, TaskItem task, string lane, string? module, IEnumerable<string> labels) => column switch
    {
        SheetColumn.Title => task.Title,
        SheetColumn.Status => lane,
        SheetColumn.Priority => task.Priority == Priority.None ? "" : task.Priority.Title(),
        SheetColumn.Type => task.Kind.Title(),
        SheetColumn.Start => task.StartDate ?? "",
        SheetColumn.Due => task.DueDate ?? "",
        SheetColumn.Module => module ?? "",
        SheetColumn.Labels => string.Join(", ", labels),
        SheetColumn.Created => Day.String(Day.FromMillis(task.CreatedAt)),
        SheetColumn.Completed => task.CompletedAt is { } at ? Day.String(Day.FromMillis(at)) : "",
        SheetColumn.Commit => task.CommitId ?? "",
        _ => "",
    };

    /// What `text`, typed or pasted into a cell of `column`, sets: a field of an `update_task` edit
    /// and its value (a text, or the label names). Null with `refused` saying why when it doesn't fit
    /// the column. Lanes, labels, and modules are the project's names, matched without regard to case.
    public static (string Field, object Value)? Edit(SheetColumn column, string text, IReadOnlyList<string> lanes,
        IReadOnlyList<string> labels, IReadOnlyList<string> modules, out string refused)
    {
        refused = "";
        var words = text.Trim();
        static string? Named(IReadOnlyList<string> names, string name) =>
            names.FirstOrDefault(other => string.Equals(other, name, StringComparison.CurrentCultureIgnoreCase));
        bool Is(string name) => string.Equals(name, words, StringComparison.OrdinalIgnoreCase);
        switch (column)
        {
            case SheetColumn.Title:
                if (words.Length > 0) return ("title", words);
                refused = "a title can't be empty";
                return null;
            case SheetColumn.Status:
                if (Named(lanes, words) is { } lane) return ("status", lane);
                refused = $"there is no lane named \"{words}\"";
                return null;
            case SheetColumn.Priority:
                if (words.Length == 0 || Is("no priority")) return ("priority", "none");
                foreach (var value in Enum.GetValues<Priority>())
                {
                    if (Is(value.ToString()) || Is(value.Title())) return ("priority", value.ToString().ToLowerInvariant());
                }
                refused = $"\"{words}\" is not a priority";
                return null;
            case SheetColumn.Type:
                foreach (var value in Enum.GetValues<TaskKind>())
                {
                    if (Is(value.ToString()) || Is(value.Title())) return ("type", value.ToString().ToLowerInvariant());
                }
                refused = $"\"{words}\" is not a type";
                return null;
            case SheetColumn.Labels:
                var found = new List<string>();
                foreach (var name in words.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (Named(labels, name) is not { } label)
                    {
                        refused = $"there is no label named \"{name}\"";
                        return null;
                    }
                    if (!found.Contains(label)) found.Add(label);
                }
                return ("labels", found.ToArray());
            case SheetColumn.Module:
                if (words.Length == 0) return ("module", "");
                if (Named(modules, words) is { } module) return ("module", module);
                refused = $"there is no module named \"{words}\"";
                return null;
            case SheetColumn.Start or SheetColumn.Due:
                if (TryDay(words, out var day)) return (column == SheetColumn.Start ? "start" : "due", day ?? "");
                refused = $"\"{words}\" is not a date";
                return null;
            default:
                refused = $"{column.Title()} can't be changed here";
                return null;
        }
    }

    /// Tab-separated text from the clipboard as rows of cells. The empty line a spreadsheet ends its copy with is left out.
    public static List<string[]> Block(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return lines.Select(line => line.Split('\t')).ToList();
    }

    /// The widths that differ from the default, kept as "title:420,labels:260".
    public static Dictionary<SheetColumn, double> ParseWidths(string setting)
    {
        var widths = new Dictionary<SheetColumn, double>();
        foreach (var part in setting.Split(','))
        {
            var pair = part.Split(':');
            if (pair.Length == 2 && Column(pair[0]) is { } column && double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var width))
                widths[column] = Math.Clamp(width, MinWidth, MaxWidth);
        }
        return widths;
    }

    public static string FormatWidths(IReadOnlyDictionary<SheetColumn, double> widths) =>
        string.Join(",", Enum.GetValues<SheetColumn>().Where(widths.ContainsKey)
            .Select(column => $"{column.Key()}:{Math.Round(Math.Clamp(widths[column], MinWidth, MaxWidth)).ToString(CultureInfo.InvariantCulture)}"));

    /// The rows in the order to show them. `tasks` come in board order, which a sort keeps among
    /// equal values. Items without a value for the column come last, whichever way it is sorted.
    /// Status sorts by the lane's place on the board (`laneIndex`), priority from Low to Urgent,
    /// labels by their names in the project's order.
    public static List<TaskItem> Sort(IReadOnlyList<TaskItem> tasks, SheetSort? sort, Func<TaskItem, int> laneIndex,
        Func<TaskItem, string?> moduleName, Func<TaskItem, string> labelNames)
    {
        if (sort is null) return tasks.ToList();
        var text = StringComparer.CurrentCultureIgnoreCase;
        Func<TaskItem, IComparable?> key = sort.Column switch
        {
            SheetColumn.Status => task => laneIndex(task),
            SheetColumn.Priority => task => task.Priority == Priority.None ? null : (int)task.Priority,
            SheetColumn.Start => task => task.StartDate,
            SheetColumn.Due => task => task.DueDate,
            SheetColumn.Created => task => task.CreatedAt,
            SheetColumn.Completed => task => task.CompletedAt,
            SheetColumn.Commit => task => CommitTime(task),
            _ => _ => null,
        };
        Func<TaskItem, string?>? words = sort.Column switch
        {
            SheetColumn.Title => task => task.Title,
            SheetColumn.Type => task => task.Kind.Title(),
            SheetColumn.Module => moduleName,
            SheetColumn.Labels => task => labelNames(task) is { Length: > 0 } names ? names : null,
            _ => null,
        };
        bool Has(TaskItem task) => words is not null ? words(task) is not null : key(task) is not null;
        var with = tasks.Where(Has);
        var ordered = words is not null
            ? sort.Descending ? with.OrderByDescending(words, text) : with.OrderBy(words, text)
            : sort.Descending ? with.OrderByDescending(key) : with.OrderBy(key);
        return ordered.Concat(tasks.Where(task => !Has(task))).ToList();
    }

    /// When the linked commit was made, for sorting: its timestamp carries a time zone, so the text doesn't sort.
    private static DateTimeOffset? CommitTime(TaskItem task) =>
        DateTimeOffset.TryParse(task.CommitDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : task.CommitId is null ? null : DateTimeOffset.MinValue;

    /// The commit as the cell shows it: seven characters of the hash.
    public static string ShortCommit(string? commitId) => commitId is null ? "" : commitId.Length > 7 ? commitId[..7] : commitId;
}
