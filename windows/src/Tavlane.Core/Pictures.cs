using System.Text.RegularExpressions;

namespace Tavlane.Core;

/// <summary>
/// Pictures in a description (OB-108): a line that is only <c>![](name)</c>, where the name is one of
/// the task's own images as the core names them (32 hex digits and the kind). Any other image Markdown,
/// such as a README's, stays text. The files stay with the task; the text only says where each one shows.
/// </summary>
public static partial class Pictures
{
    [GeneratedRegex(@"!\[([^\]\n]*)\]\(([0-9a-f]{32}\.(?:png|jpg|webp|gif))\)", RegexOptions.CultureInvariant)]
    internal static partial Regex Token();

    public static string Markdown(string name) => $"![]({name})";

    /// <summary>A name for a picture that is no task's yet: a new task's text can point at it.</summary>
    public static string NewName(string kind) => $"{Guid.NewGuid():N}.{kind}";

    /// <summary>The picture a line is, and its description; null when the line is anything else.</summary>
    internal static (string Name, string Says)? On(ReadOnlySpan<char> line)
    {
        if (line.IndexOf("![".AsSpan(), StringComparison.Ordinal) < 0) return null;
        var text = line.Trim().ToString();
        return Token().Match(text) is { Success: true, Index: 0 } match && match.Length == text.Length ? (match.Groups[2].Value, match.Groups[1].Value) : null;
    }

    /// <summary>The names of the pictures a text shows, in its order.</summary>
    public static IEnumerable<string> Shown(string text) => !text.Contains("![", StringComparison.Ordinal)
        ? []
        : MarkdownStyler.Style(text.ReplaceLineEndings("\n"), null).Lines.Select(line => line.Picture).OfType<string>();

    /// <summary>The text without the lines of these pictures.</summary>
    public static string Without(string text, IReadOnlyCollection<string> names)
    {
        if (!text.Contains("![", StringComparison.Ordinal)) return text;
        var kept = text.Split('\n').Where(line => On(line) is not { } picture || !names.Contains(picture.Name));
        return string.Join('\n', kept);
    }
}
