using System.Globalization;
using System.Text.RegularExpressions;

namespace Tavlane.Core;

/// <summary>What Home says in words (OB-64), so the page only draws it and the tests can read it.</summary>
public static partial class HomeText
{
    /// "Thursday 24 December. 1 task is due today and 1 is late."
    public static string Sentence(IReadOnlyCollection<HomeToday> today)
    {
        var due = today.Count(item => item.Reason == HomeReason.Due);
        var late = today.Count(item => item.Reason == HomeReason.Late);
        string Tasks(int count, string what) => $"{Day.Counted(count, "task")} {(count == 1 ? "is" : "are")} {what}";
        var says = (due, late) switch
        {
            (0, 0) => "Nothing is due today",
            (0, _) => Tasks(late, "late"),
            (_, 0) => Tasks(due, "due today"),
            _ => $"{Tasks(due, "due today")} and {late} {(late == 1 ? "is" : "are")} late",
        };
        return $"{Day.Now().ToString("dddd d MMMM", CultureInfo.CurrentCulture)}. {says}.";
    }

    /// A due date as a row says it: "4 days late", "Today", "Tomorrow", "Sunday" in the days after, "Dec 30".
    public static string Due(string? day)
    {
        if (Day.Date(day) is not { } date) return "No date";
        var days = (int)Math.Round((date - Day.Now().Date).TotalDays);
        return days switch
        {
            < 0 => $"{Day.Counted(-days, "day")} late",
            > 1 and < 7 => date.ToString("dddd", CultureInfo.CurrentCulture),
            _ => Day.Label(day!),
        };
    }

    /// When something changed, short: "now", "12m", "3h", "Yesterday", "Dec 20".
    public static string When(long at)
    {
        var (then, now) = (Day.FromMillis(at), Day.Now());
        if (then.Date != now.Date) return Day.Label(Day.String(then));
        var minutes = (int)(now - then).TotalMinutes;
        return minutes < 1 ? "now" : minutes < 60 ? $"{minutes}m" : $"{minutes / 60}h";
    }

    /// "claude is working, started 12 minutes ago"; "claude needs you" when it is blocked.
    public static string Working(HomeWorking item)
    {
        if (item.Task.AgentSession == AgentSession.Blocked) return $"{item.Task.Agent} needs you";
        if (item.ClaimedAt is not { } at) return $"{item.Task.Agent} is working";
        var when = Day.Relative(at);
        return $"{item.Task.Agent} is working, started {(when == "now" ? "just now" : when)}";
    }

    /// "codex finished 20 minutes ago. It waits for you."
    public static string Waiting(HomeWaiting item) => $"{item.Actor} finished {(Day.Relative(item.At) is var when && when == "now" ? "just now" : when)}. It waits for you.";

    /// "2 steps to test": the lines under How to test that aren't ticked yet.
    public static string ToTest(string howToTest) => Steps(howToTest) switch
    {
        (_, 0) => "",
        var (done, total) when done == total => "All steps checked",
        var (done, total) => $"{Day.Counted(total - done, "step")} to test",
    };

    /// A project card's one fact, the one that matters most.
    public static string Fact(HomeProject project)
    {
        if (project.Late > 0) return $"{project.Late} late";
        if (project.NextDue is not { } due) return project.Open + project.Done == 0 ? "No tasks yet" : "No dates";
        var label = Day.Label(due);
        return label is "Today" or "Tomorrow" ? $"Due {label.ToLowerInvariant()}" : $"Next due {label}";
    }

    [GeneratedRegex(@"^\s*[-*+] \[( |x|X)\]", RegexOptions.Multiline)]
    private static partial Regex Step();

    /// A small number as a word inside a sentence: "two", and 12 as it is.
    public static string Count(int number) =>
        number is >= 0 and < 10 ? new[] { "no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine" }[number] : number.ToString();

    /// The checklist lines of a Markdown text: how many are ticked, and how many there are.
    public static (int Done, int Total) Steps(string markdown)
    {
        var steps = Step().Matches(markdown);
        return (steps.Count(step => step.Groups[1].Value != " "), steps.Count);
    }
}
