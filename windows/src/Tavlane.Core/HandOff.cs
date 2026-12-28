namespace Tavlane.Core;

/// <summary>
/// The core's `get_handoff` answer: a task, a project, a design page, or a prototype as one Markdown text for an AI,
/// with the parts it has. The core writes the text and counts it; the app lists the parts, keeps
/// which ones are off, and copies. The command prints the same text.
/// </summary>
public sealed record HandOffText
{
    public string Id { get; set; } = "";
    /// `task`, `project`, or `diagram`: what the choice of parts is remembered by.
    public string Kind { get; set; } = "";
    public string Markdown { get; set; } = "";
    public int Words { get; set; }
    /// The parts that have something in them, in the order to list them.
    public List<HandOffPart> Parts { get; set; } = [];
    /// Parts the core left out by itself to keep the text short (`designs`).
    public List<string> LeftOut { get; set; } = [];

    /// The one module of the project it is about, when it was asked for one.
    public string? Module { get; init; }

    /// The one diagram of the design page it is about, when it was asked for one (its group node's id).
    public string? Group { get; init; }

    /// The first lines of the text that say something, for the popover's foot.
    public string Preview(int lines = 3) => string.Join('\n', Markdown.Split('\n').Where(line => line.Length > 0).Take(lines));

    /// The command that prints this very text: the parts turned off, and `--full` when the designs
    /// were asked for past the limit.
    public string Command(IEnumerable<string> except, bool full)
    {
        var off = except.Order(StringComparer.Ordinal).ToList();
        return $"tavlane handoff {Id}" + (Module is null ? "" : $" --module \"{Module}\"") + (Group is null ? "" : $" --group {Group}") + (off.Count > 0 ? $" --except {string.Join(',', off)}" : "") + (full ? " --full" : "");
    }
}

public sealed record HandOffPart
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int Words { get; set; }
    /// Whether it is in the text.
    public bool On { get; set; }
}
