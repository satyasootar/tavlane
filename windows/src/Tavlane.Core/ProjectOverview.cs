using System.Text;
using System.Text.RegularExpressions;

namespace Tavlane.Core;

/// <summary>
/// What the Overview shows of a project (OB-65), from what is loaded: the tasks to do next, the
/// parts of its progress, and its notes as a summary (the first paragraph) and a brief (the rest).
/// </summary>
public static class ProjectOverview
{
    /// A first paragraph longer than this is part of the brief: it would push the page down.
    public const int SummaryLimit = 400;
    private static readonly Regex Block = new(@"^\s*(#{1,6}\s|[-*+]\s|>|```|\d+[.)]\s|---|\*\*\*|___)", RegexOptions.CultureInvariant);

    /// <summary>What to do next: late first (the longest late at the top), then due today, then the
    /// To Do tasks in the core's order (home.rs, `next_key`).</summary>
    public static List<TaskItem> Next(IEnumerable<TaskItem> tasks, int count = 3)
    {
        var today = Day.Today;
        return tasks.Where(task => task.Status != TaskStatus.Done)
            .Select(task => (Task: task, Rank: task.DueDate is { } due && string.CompareOrdinal(due, today) <= 0 ? 0 : task.Status == TaskStatus.Todo ? 1 : 2))
            .Where(item => item.Rank < 2)
            .OrderBy(item => item.Rank)
            .ThenBy(item => item.Rank == 0 ? item.Task.DueDate : "", StringComparer.Ordinal)
            .ThenByDescending(item => item.Task.Priority)
            .ThenBy(item => item.Task.DueDate is null)
            .ThenBy(item => item.Task.DueDate ?? "", StringComparer.Ordinal)
            .ThenBy(item => item.Task.SortOrder).ThenBy(item => item.Task.CreatedAt)
            .Take(count).Select(item => item.Task).ToList();
    }

    /// <summary>The lanes with tasks in them and how many, from Done back to the Backlog.</summary>
    public static List<(Lane Lane, int Count)> Parts(IReadOnlyList<Lane> lanes, IReadOnlyList<TaskItem> tasks)
    {
        var counts = tasks.GroupBy(task => task.LaneId).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return lanes.OrderByDescending(lane => lane.Status switch { TaskStatus.Done => 3, TaskStatus.Doing => 2, TaskStatus.Todo => 1, _ => 0 })
            .ThenByDescending(lane => lane.SortOrder)
            .Select(lane => (lane, counts.GetValueOrDefault(lane.Id))).Where(part => part.Item2 > 0).ToList();
    }

    /// <summary>
    /// The first paragraph as plain text, and where in the notes the brief begins. Notes that begin
    /// with a heading, a list, or code have no summary: all of them are the brief.
    /// </summary>
    public static (string Summary, int BriefStart) Split(string notes)
    {
        int LineEnd(int from) => notes.IndexOf('\n', from) is var end and >= 0 ? end + 1 : notes.Length;
        int SkipBlank(int from)
        {
            while (from < notes.Length && string.IsNullOrWhiteSpace(notes[from..LineEnd(from)])) from = LineEnd(from);
            return from;
        }
        var start = SkipBlank(0);
        var end = start;
        while (end < notes.Length && end - start <= SummaryLimit)
        {
            var line = notes[end..LineEnd(end)];
            if (string.IsNullOrWhiteSpace(line) || Block.IsMatch(line)) break;
            end = LineEnd(end);
        }
        return end == start || end - start > SummaryLimit ? ("", 0) : (Plain(notes[start..end]), SkipBlank(end));
    }

    /// <summary>The notes with another brief: the summary stays as it was written, with a blank line under it.</summary>
    public static string Join(string summary, string brief)
    {
        var first = summary.TrimEnd();
        return first.Length == 0 ? brief : string.IsNullOrWhiteSpace(brief) ? first : $"{first}\n\n{brief}";
    }

    public static bool HasBrief(string notes) => !string.IsNullOrWhiteSpace(notes[Split(notes).BriefStart..]);

    /// <summary>The first paragraph as it is written, which project settings edit.</summary>
    public static string Lead(string notes) => notes[..Split(notes).BriefStart].Trim();

    /// <summary>The notes with another first paragraph, or null for a text that would not be one (it begins a list, a heading, or code).</summary>
    public static string? WithLead(string notes, string lead)
    {
        lead = BlankLines.Replace(lead.Replace("\r\n", "\n").Replace('\r', '\n').Trim(), "\n");
        var now = Join(lead, notes[Split(notes).BriefStart..]);
        return lead.Length == 0 || Lead(now) == lead ? now : null;
    }

    private static readonly Regex BlankLines = new(@"\n[ \t]*(\n[ \t]*)+");

    /// <summary>What a linked folder is now. Reads files only, so call it off the UI thread.</summary>
    public static string RepositorySays(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return "The folder is not there any more.";
            var git = Path.Combine(path, ".git");
            // In a worktree it is a file that names the folder.
            if (File.Exists(git) && File.ReadAllText(git).Trim() is var named && named.StartsWith("gitdir:", StringComparison.Ordinal))
                git = Path.Combine(path, named["gitdir:".Length..].Trim());
            var head = Path.Combine(git, "HEAD");
            if (!File.Exists(head)) return "Not a git repository any more.";
            const string onBranch = "ref: refs/heads/";
            var at = File.ReadAllText(head).Trim();
            return at.StartsWith(onBranch, StringComparison.Ordinal) ? $"A git repository, on branch {at[onBranch.Length..]}." : "A git repository.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return "The folder can't be read right now."; }
    }

    /// A paragraph without its Markdown marks, on one line.
    private static string Plain(string text)
    {
        var hidden = new bool[text.Length];
        foreach (var span in MarkdownStyler.Style(text, null).Spans.Where(span => span.Style.HasFlag(MdStyle.Hidden)))
            Array.Fill(hidden, true, span.Start, Math.Min(span.Length, text.Length - span.Start));
        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (!hidden[i]) plain.Append(text[i]);
        }
        return string.Join(' ', plain.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>What a person pastes into their AI to have the brief written.</summary>
    public static string BriefRequest(string name, string key, string? repository) => $"""
        Write the brief of the project "{name}" ({key}) in Tavlane. Every AI that gets work from this project reads it first, so keep it short and true.
        {(repository is null ? "Ask me about the project where you can't tell." : $"Read the repository first: {repository}")}
        Read what is there now: tavlane handoff {key}
        Begin with one paragraph of one or two sentences that says what the project is. Then the headings "What it is", "How it is built", and "Rules to follow", with a few lines under each: the stack, how to run and test it, and the rules that are not plain from the code.
        Save it as Markdown with: tavlane project-edit {key} --notes "<the text>"
        This replaces the project's notes, so keep what is still true of them.
        """;

    /// <summary>What a person pastes into their AI to have the project planned into tasks.</summary>
    public static string PlanRequest(string name, string key, string? repository) => $"""
        Plan the project "{name}" ({key}) in Tavlane and add its tasks.
        Read the project first: tavlane handoff {key}
        {(repository is null ? "Ask me about the project where you can't tell." : $"Then look at the repository: {repository}")}
        Show me the plan as a short list and wait for my yes. Then add each task: tavlane add {key} "<title>" --notes "<what to do, and when it is done>" --status todo
        Keep a task small enough to finish in one sitting, and put the first ones to do at the top.
        """;

    /// <summary>A path as people write it: `~` for the home folder.</summary>
    public static string ShortPath(string path)
    {
        static string Slashes(string value) => value.Replace('\\', '/').TrimEnd('/');
        var (full, home) = (Slashes(path), Slashes(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        return home.Length > 0 && (full + "/").StartsWith(home + "/", StringComparison.OrdinalIgnoreCase) ? "~" + full[home.Length..] : full;
    }
}
