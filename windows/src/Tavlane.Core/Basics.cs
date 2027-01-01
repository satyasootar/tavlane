using System.Globalization;

namespace Tavlane.Core;

public static class Day
{
    public static Func<DateTime> Now { get; set; } = () => DateTime.Now;

    public static string Today => String(Now());

    public static string String(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static DateTime? Date(string? day) =>
        DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static string DaysFromToday(int offset) => String(Now().AddDays(offset));

    /// The days a date list offers by name, each once: today, tomorrow, Sunday, and the Monday after
    /// (Next week), with the day each one is.
    public static IReadOnlyList<(string Name, string Date, string Says)> Soon()
    {
        var today = Now().Date;
        var culture = CultureInfo.CurrentCulture;
        DateTime Next(DayOfWeek day) => today.AddDays((day - today.DayOfWeek + 7) % 7);
        var monday = Next(DayOfWeek.Monday) is var next && next == today ? today.AddDays(7) : next;
        return new[]
        {
            ("Today", today, today.ToString("ddd d", culture)),
            ("Tomorrow", today.AddDays(1), today.AddDays(1).ToString("ddd d", culture)),
            ("Sunday", Next(DayOfWeek.Sunday), Next(DayOfWeek.Sunday).ToString("MMM d", culture)),
            ("Next week", monday, monday.ToString("ddd d", culture)),
        }.DistinctBy(day => day.Item2).Select(day => (day.Item1, String(day.Item2), day.Item3)).ToList();
    }

    public static string Label(string day)
    {
        if (day == Today) return "Today";
        if (day == DaysFromToday(1)) return "Tomorrow";
        if (day == DaysFromToday(-1)) return "Yesterday";
        if (Date(day) is not { } date) return day;
        var culture = CultureInfo.CurrentCulture;
        // Jan 3 in December needs no year: only a day more than half a year away could be another one.
        return Math.Abs((date - Now().Date).TotalDays) < 180
            ? date.ToString("MMM d", culture)
            : date.ToString("MMM d, yyyy", culture);
    }

    /// A work item's start and due date as one label: "Dec 20 - 26, 2026", "Nov 28 - Dec 2, 2026",
    /// "Dec 28, 2026 - Jan 2, 2027"; one date when both are the same day or only the due date is
    /// set; "From Dec 20, 2026" with only a start; empty with neither.
    public static string Range(string? start, string? due, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        string Full(DateTime day) => day.ToString("MMM d, yyyy", culture);
        string Short(DateTime day) => day.ToString("MMM d", culture);
        if (Date(start) is not { } from) return Date(due) is { } only ? Full(only) : "";
        if (Date(due) is not { } to) return $"From {Full(from)}";
        if (from == to) return Full(from);
        if (from.Year != to.Year) return $"{Full(from)} - {Full(to)}";
        return from.Month == to.Month ? $"{Short(from)} - {to.Day.ToString(culture)}, {to.ToString("yyyy", culture)}" : $"{Short(from)} - {Full(to)}";
    }

    public static bool IsOverdue(string day) => string.CompareOrdinal(day, Today) < 0;

    public static DateTime FromMillis(long millis) => DateTimeOffset.FromUnixTimeMilliseconds(millis).LocalDateTime;

    public static long NowMillis => new DateTimeOffset(Now()).ToUnixTimeMilliseconds();

    public static string Timestamp(long millis)
    {
        var date = FromMillis(millis);
        return $"{date.ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}, {date.ToString("t", CultureInfo.CurrentCulture)}";
    }

    public static string Relative(long millis)
    {
        var seconds = (Now() - FromMillis(millis)).TotalSeconds;
        if (seconds < 60) return "now";
        if (seconds < 3600) return Counted((int)(seconds / 60), "minute") + " ago";
        if (seconds < 86400) return Counted((int)(seconds / 3600), "hour") + " ago";
        var days = (int)(seconds / 86400);
        if (days == 1) return "yesterday";
        if (days < 7) return Counted(days, "day") + " ago";
        if (days < 30) return days / 7 == 1 ? "last week" : Counted(days / 7, "week") + " ago";
        if (days < 365) return days / 30 == 1 ? "last month" : Counted(days / 30, "month") + " ago";
        return days / 365 == 1 ? "last year" : Counted(days / 365, "year") + " ago";
    }

    public static string Counted(long count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    public static string Greeting(DateTime now) => now.Hour switch
    {
        >= 5 and < 12 => "Good morning",
        >= 12 and < 18 => "Good afternoon",
        _ => "Good evening",
    };
}

public static class Names
{
    public static readonly TaskStatus[] BoardKinds = { TaskStatus.Todo, TaskStatus.Doing, TaskStatus.Done };
    public static readonly TaskKind[] Kinds = { TaskKind.Task, TaskKind.Feature, TaskKind.Improvement, TaskKind.Bug };
    public static readonly TaskStatus[] Statuses = { TaskStatus.Backlog, TaskStatus.Todo, TaskStatus.Doing, TaskStatus.Done };
    public static readonly Priority[] Priorities = { Priority.Urgent, Priority.High, Priority.Medium, Priority.Low, Priority.None };

    public static string Title(this TaskStatus status) => status switch
    {
        TaskStatus.Backlog => "Backlog",
        TaskStatus.Todo => "To Do",
        TaskStatus.Doing => "In Progress",
        _ => "Done",
    };

    public static string Title(this TaskKind kind) => kind switch
    {
        TaskKind.Feature => "Feature",
        TaskKind.Improvement => "Improvement",
        TaskKind.Bug => "Bug",
        _ => "Task",
    };

    public static bool Holds(this AgentSession session) => session is AgentSession.Working or AgentSession.Blocked;

    public static string Title(this AgentSession session) => session switch
    {
        AgentSession.Working => "Working",
        AgentSession.Blocked => "Blocked",
        AgentSession.Idle => "Idle",
        _ => "None",
    };

    public static string Title(this Priority priority) => priority switch
    {
        Priority.Urgent => "Urgent",
        Priority.High => "High",
        Priority.Medium => "Medium",
        Priority.Low => "Low",
        _ => "No priority",
    };

    public static string? Color(this TaskStatus status) => status switch
    {
        TaskStatus.Doing => Palette.Hex("orange"),
        TaskStatus.Done => Palette.Hex("green"),
        _ => null,
    };

    public static int Bars(this Priority priority) => priority switch
    {
        Priority.Urgent or Priority.High => 3,
        Priority.Medium => 2,
        Priority.Low => 1,
        _ => 0,
    };

}

public static class Palette
{
    public static readonly string[] Tokens = { "indigo", "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple", "gray" };

    public static string Hex(string token) => token switch
    {
        "indigo" => "#5856D6",
        "blue" => "#0078D4",
        "teal" => "#00B7C3",
        "green" => "#10893E",
        "yellow" => "#FFB900",
        "orange" => "#F7630C",
        "red" => "#E81123",
        "pink" => "#E3008C",
        "purple" => "#8764B8",
        _ => "#7A7574",
    };

    public static string Title(string token) => token.Length == 0 ? token : char.ToUpperInvariant(token[0]) + token[1..];

    /// The eight colours a label can be given (OB-68), by the names the store has always kept.
    public static readonly string[] LabelTokens = { "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple" };

    public static string LabelTitle(string token) => token switch { "yellow" => "Amber", "purple" => "Violet", _ => Title(token) };

    /// The one of the eight that stands for a label's colour: an older name has its nearest.
    public static string NearestLabelToken(string token) =>
        LabelTokens.Contains(token) ? token : token switch { "indigo" => "purple", _ => "blue" };
}

public readonly record struct Hsb(double Hue, double Saturation, double Brightness)
{
    public static Hsb? FromHex(string hex)
    {
        var digits = hex.StartsWith('#') ? hex[1..] : hex;
        if (digits.Length != 6 || !int.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
        return FromRgb(((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);
    }

    public static Hsb FromRgb(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;
        double hue = 0;
        if (delta > 0)
        {
            if (max == r) hue = (g - b) / delta % 6;
            else if (max == g) hue = (b - r) / delta + 2;
            else hue = (r - g) / delta + 4;
            hue /= 6;
            if (hue < 0) hue += 1;
        }
        return new Hsb(hue, max == 0 ? 0 : delta / max, max);
    }

    public (double R, double G, double B) Rgb()
    {
        var h = (Hue % 1 + 1) % 1 * 6;
        var s = Math.Clamp(Saturation, 0, 1);
        var v = Math.Clamp(Brightness, 0, 1);
        var c = v * s;
        var x = c * (1 - Math.Abs(h % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return (r + m, g + m, b + m);
    }

    public string Hex
    {
        get
        {
            var (r, g, b) = Rgb();
            static int Byte(double component) => (int)Math.Round(Math.Clamp(component, 0, 1) * 255);
            return $"#{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
        }
    }

    public static string Mix(string a, string b, double t)
    {
        var (ar, ag, ab) = (FromHex(a) ?? default).Rgb();
        var (br, bg, bb) = (FromHex(b) ?? default).Rgb();
        t = Math.Clamp(t, 0, 1);
        return FromRgb(ar + (br - ar) * t, ag + (bg - ag) * t, ab + (bb - ab) * t).Hex;
    }

    /// How well two colors read on each other, from 1 (the same) to 21 (black on white): the
    /// contrast ratio of WCAG 2, which asks for 4.5 for small text.
    public static double Contrast(string a, string b)
    {
        static double Luminance(string hex)
        {
            static double Linear(double part) => part <= 0.03928 ? part / 12.92 : Math.Pow((part + 0.055) / 1.055, 2.4);
            var (r, g, blue) = (FromHex(hex) ?? default).Rgb();
            return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(blue);
        }
        var (first, second) = (Luminance(a), Luminance(b));
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }
}

public sealed record SpaceTheme(string[] Stops, ThemeMode Mode, string Base, double BaseOpacity, double Intensity, double Grain)
{
    public static readonly SpaceTheme None = Make(new[] { Palette.Hex("gray") }, ThemeMode.Auto, 0, 0);

    public static SpaceTheme Make(IReadOnlyList<string> colors, ThemeMode mode, double intensity, double grain)
    {
        if (colors.Count == 0) colors = new[] { Palette.Hex("gray") };
        var stops = colors.Count switch
        {
            1 => new[] { colors[0], colors[0], colors[0] },
            2 => new[] { colors[0], Hsb.Mix(colors[0], colors[1], 0.5), colors[1] },
            _ => colors.Take(3).ToArray(),
        };
        var (baseColor, opacity) = mode switch
        {
            ThemeMode.Light => ("#F6F6F6", 1.0),
            ThemeMode.Dark => ("#212121", 1.0),
            _ => ("#808080", 0.0),
        };
        return new SpaceTheme(stops, mode, baseColor, opacity, intensity, grain);
    }

    public static SpaceTheme Of(Project? project) => project is null
        ? None
        : Make(Colors(project), project.ThemeMode, Math.Clamp(project.ThemeIntensity, 0, 100) / 100.0,
            Math.Clamp(project.ThemeGrain, 0, 100) / 100.0);

    public static List<string> Colors(Project project)
    {
        var colors = project.ThemeColors.Where(color => Hsb.FromHex(color) is not null).ToList();
        return colors.Count > 0 ? colors : new List<string> { Palette.Hex(project.Color) };
    }

    public SpaceTheme MixedWith(SpaceTheme other, double fraction)
    {
        var t = Math.Clamp(fraction, 0, 1);
        if (t == 0) return this;
        if (t == 1) return other;
        return new SpaceTheme(
            Stops.Zip(other.Stops, (a, b) => Hsb.Mix(a, b, t)).ToArray(),
            t < 0.5 ? Mode : other.Mode,
            Hsb.Mix(Base, other.Base, t),
            BaseOpacity + (other.BaseOpacity - BaseOpacity) * t,
            Intensity + (other.Intensity - Intensity) * t,
            Grain + (other.Grain - Grain) * t);
    }

    /// How strong the theme's colors are drawn. Off means off (OB-51): under 10 the gradient fades to
    /// nothing, and from 10 up it is what it always was.
    public double Strength(bool isWash, bool isDark) => isWash
        ? Intensity * (isDark ? 0.55 : 0.7) * 0.22
        : (0.25 + 0.55 * Intensity) * (isDark ? 0.8 : 1) * Math.Min(1, Intensity / 0.1);

    /// How much of the gradient's strength the backdrop draws over the base.
    public const double GradientShare = 0.75;

    /// The colors small text in the sidebar can lie on: each stop over the base at the gradient's
    /// strength, and the same under a white card of opacity `card` (the Up next card) when there
    /// is one. `under` is what shows through a base that isn't opaque: the window's own gray.
    public IEnumerable<string> SidebarGrounds(bool isDark, string under, double card = 0)
    {
        var ground = Hsb.Mix(under, Base, BaseOpacity);
        var share = Strength(isWash: false, isDark) * GradientShare * Fit(isDark, under, card);
        foreach (var stop in Stops)
        {
            var tinted = Hsb.Mix(ground, stop, share);
            yield return tinted;
            if (card > 0) yield return Hsb.Mix(tinted, "#FFFFFF", card);
        }
    }

    /// The part of the gradient that is drawn: all of it, or less where a color is so strong that
    /// even full black ink (white on a dark sidebar) would not read on it at 4.5 to 1. The backdrop
    /// draws the gradient at `Strength` times `GradientShare` times this.
    public double Fit(bool isDark, string under, double card = 0)
    {
        var ink = isDark ? "#FFFFFF" : "#000000";
        var ground = Hsb.Mix(under, Base, BaseOpacity);
        var strength = Strength(isWash: false, isDark) * GradientShare;
        bool Reads(double fit) => Stops.All(stop =>
        {
            var tinted = Hsb.Mix(ground, stop, strength * fit);
            return Hsb.Contrast(ink, tinted) >= 4.5 && (card <= 0 || Hsb.Contrast(ink, Hsb.Mix(tinted, "#FFFFFF", card)) >= 4.5);
        });
        var part = 1.0;
        while (part > 0 && !Reads(part)) part = Math.Max(0, part - 0.02);
        return part;
    }

    /// The opacity, `least` or more, at which black ink (white on a dark sidebar) reads at 4.5 to 1
    /// on every one of `SidebarGrounds`: the sidebar's small titles take it, so a strong tint
    /// doesn't leave them faint (OB-36). `Fit` has lowered a tint that is too strong for that ink at any opacity.
    public double InkOpacity(bool isDark, double least, string under, double card = 0)
    {
        var ink = isDark ? "#FFFFFF" : "#000000";
        var opacity = least;
        foreach (var ground in SidebarGrounds(isDark, under, card))
        {
            while (opacity < 1 && Hsb.Contrast(Hsb.Mix(ground, ink, opacity), ground) < 4.5) opacity = Math.Min(1, opacity + 0.01);
        }
        return opacity;
    }

    /// `color` (the red of a late count), moved towards the ink only as far as it takes to read at
    /// 4.5 to 1 on every one of `SidebarGrounds`.
    public string Reading(string color, bool isDark, string under, double card = 0)
    {
        var grounds = SidebarGrounds(isDark, under, card).ToList();
        var part = 0.0;
        string At(double t) => Hsb.Mix(color, isDark ? "#FFFFFF" : "#000000", t);
        while (part < 1 && grounds.Any(ground => Hsb.Contrast(At(part), ground) < 4.5)) part = Math.Min(1, part + 0.05);
        return At(part);
    }
}

/// Which of a row's chips show when not all of them fit beside the title.
public static class ChipFit
{
    /// How long a List row keeps each chip as it narrows; the higher outlasts the lower. A chip
    /// for a value the item doesn't have goes first, then the status in a list that is grouped by
    /// status already; a due date that has passed, and who is working on or made the item, go last.
    public const int Empty = 0, GroupedStatus = 10, Labels = 20, Module = 30, Dates = 40, Priority = 50, Status = 60,
        AgentMarks = 70, AgentClaim = 80, Overdue = 90;

    /// `chips` in the order they are drawn, each with its width and its `Keep`. Says, per chip,
    /// whether it shows: whole chips only, taken from the highest `Keep` down (the one drawn first
    /// of two equals) until one doesn't fit in `room`, with `spacing` between two that show. Chips
    /// below the first that doesn't fit stay out, so a lesser chip never shows in place of a greater one.
    public static bool[] Shown(IReadOnlyList<(double Width, int Keep)> chips, double room, double spacing)
    {
        var shown = new bool[chips.Count];
        double used = 0;
        foreach (var index in Enumerable.Range(0, chips.Count).OrderByDescending(index => chips[index].Keep))
        {
            var width = chips[index].Width + (used > 0 ? spacing : 0);
            if (used + width > room) break;
            used += width;
            shown[index] = true;
        }
        return shown;
    }
}

/// Whether a tool has the tavlane server among its MCP servers. It only looks for the name in the
/// tool's own settings file on this computer; nothing else of the file is kept.
public static class AgentSetUp
{
    /// `env` reads an environment variable: Claude Code and Codex can be told to keep their files elsewhere.
    public static bool IsSetUp(string tool, string home, Func<string, string?>? env = null)
    {
        string In(string variable, string usual) => env?.Invoke(variable) is { Length: > 0 } set ? set : Path.Combine(home, usual);
        var file = tool switch
        {
            "claude" => Path.Combine(In("CLAUDE_CONFIG_DIR", ""), ".claude.json"),
            "codex" => Path.Combine(In("CODEX_HOME", ".codex"), "config.toml"),
            "gemini" => Path.Combine(home, ".gemini", "settings.json"),
            "qwen" => Path.Combine(home, ".qwen", "settings.json"),
            "copilot" => Path.Combine(home, ".copilot", "mcp-config.json"),
            "windsurf" => Path.Combine(home, ".codeium", "windsurf", "mcp_config.json"),
            // Either name; opencode.jsonc wins where both are.
            "opencode" => Path.Combine(In("XDG_CONFIG_HOME", ".config"), "opencode", "opencode.jsonc") is var commented && File.Exists(commented) ? commented : Path.ChangeExtension(commented, ".json"),
            "antigravity" => Path.Combine(home, ".gemini", "config", "mcp_config.json"),
            "kiro" => Path.Combine(home, ".kiro", "settings", "mcp.json"),
            "vscode" => Path.Combine(In("APPDATA", Path.Combine("AppData", "Roaming")), "Code", "User", "mcp.json"),
            "claude-desktop" => Path.Combine(In("APPDATA", Path.Combine("AppData", "Roaming")), "Claude", "claude_desktop_config.json"),
            _ => Path.Combine(home, ".cursor", "mcp.json"),
        };
        try
        {
            if (!File.Exists(file)) return false;
            // The tool may be writing it right now.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (tool == "codex")
            {
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                    if (line.TrimStart().StartsWith("[mcp_servers.", StringComparison.Ordinal) && Names(line)) return true;
                return false;
            }
            using var json = System.Text.Json.JsonDocument.Parse(stream, new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return Has(json.RootElement);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return false; }
    }

    private static bool Names(string text) => text.Contains("tavlane", StringComparison.OrdinalIgnoreCase);

    /// Claude Code keeps servers for everything at the top and for one folder under that folder.
    private static bool Has(System.Text.Json.JsonElement at) => at.ValueKind == System.Text.Json.JsonValueKind.Object && at.EnumerateObject().Any(entry =>
        (entry.NameEquals("mcpServers") || entry.NameEquals("servers") || entry.NameEquals("mcp")) && entry.Value.ValueKind == System.Text.Json.JsonValueKind.Object
            ? entry.Value.EnumerateObject().Any(server => Names(server.Name) || Names(server.Value.GetRawText()))
            : Has(entry.Value));
}

public static class McpCommand
{
    public static string Windows(string executablePath) =>
        $"claude mcp add tavlane -- \"{executablePath}\" mcp";

    public static string Codex(string executablePath) => $"codex mcp add tavlane -- \"{executablePath}\" mcp";

    public static string Gemini(string executablePath) => $"gemini mcp add tavlane \"{executablePath}\" mcp";

    public static string Qwen(string executablePath) => $"qwen mcp add --scope user tavlane \"{executablePath}\" mcp";

    public static string Copilot(string executablePath) => $"copilot mcp add tavlane -- \"{executablePath}\" mcp";

    /// VS Code's own shape of mcp.json.
    public static string VsCode(string executablePath) =>
        "{\n  \"servers\": {\n    \"tavlane\": {\n      \"type\": \"stdio\",\n      \"command\": " + System.Text.Json.JsonSerializer.Serialize(executablePath) + ",\n      \"args\": [\"mcp\"]\n    }\n  }\n}";

    public static string OpenCode(string executablePath) =>
        "{\n  \"$schema\": \"https://opencode.ai/config.json\",\n  \"mcp\": {\n    \"tavlane\": {\n      \"type\": \"local\",\n      \"command\": [" + System.Text.Json.JsonSerializer.Serialize(executablePath) + ", \"mcp\"]\n    }\n  }\n}";

    /// The agents' guide, with the command as this copy of the app has it: `tavlane` alone works only once it is on the PATH.
    public static string Guide(string guide, string executablePath) =>
        executablePath == "tavlane" ? guide
        : $"On this computer the `tavlane` command is `{executablePath}`. Use that path where `tavlane` alone isn't found.\n\n" + guide.Replace("claude mcp add tavlane -- tavlane mcp", Windows(executablePath));

    /// What Cursor, Windsurf, and others read from their mcp.json.
    public static string Json(string executablePath) =>
        "{\n  \"mcpServers\": {\n    \"tavlane\": {\n      \"command\": " + System.Text.Json.JsonSerializer.Serialize(executablePath) + ",\n      \"args\": [\"mcp\"]\n    }\n  }\n}";

    public static string WslPath(string windowsPath)
    {
        var normalized = windowsPath.Replace('\\', '/');
        if (normalized.Length >= 2 && char.IsAsciiLetter(normalized[0]) && normalized[1] == ':')
        {
            var drive = char.ToLowerInvariant(normalized[0]);
            var rest = normalized.Length > 2 ? normalized[2..].TrimStart('/') : "";
            return rest.Length == 0 ? $"/mnt/{drive}" : $"/mnt/{drive}/{rest}";
        }
        return normalized;
    }

    public static string Wsl(string executablePath)
    {
        var path = WslPath(executablePath);
        var formatted = path.Contains(' ') ? $"\"{path}\"" : path;
        return $"claude mcp add tavlane -- {formatted} mcp";
    }
}
