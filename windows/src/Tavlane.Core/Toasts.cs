namespace Tavlane.Core;

/// <summary>A button on a toast. The toast goes as it is pressed; its action may show another.</summary>
public sealed record ToastButton(string Title, string Id, Action Run);

/// <summary>The icon in front of a message: done, an agent, or something that went wrong.</summary>
public enum ToastLook { Done, Agent, Error }

/// <summary>
/// A short message at the bottom of the page that blocks nothing: an icon, one line, an action, and
/// how long it stays. The model asks for one (<see cref="ToastQueue.Show"/>);
/// the window draws it.
/// </summary>
public sealed class Toast
{
    /// <summary>Names the toast: its AutomationId, and showing another with the same id replaces it in place.</summary>
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Text { get; init; } = "";
    public IReadOnlyList<ToastButton> Buttons { get; init; } = [];
    public ToastLook Look { get; init; }
    /// <summary>The technical text behind a Details button, with Copy.</summary>
    public string Details { get; init; } = "";
    /// <summary>How long it stays when left alone. Zero stays until it is closed (an error).</summary>
    public TimeSpan Stays { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// The app's toasts: one shows at a time.
/// </summary>
public sealed class ToastQueue
{
    private readonly List<Toast> waiting = [];

    public Toast? Current { get; private set; }
    public int Waiting => waiting.Count;
    public event Action? Changed;

    /// <summary>
    /// Shows a toast. One about what the user just did shows at once, in place of the last such one,
    /// so its Undo is there while it is wanted; one that stays (an error), one from an agent, and one
    /// that stays longer than usual (a deleted task's Undo) step back and show again after it. News
    /// from an agent waits for its turn. One with the id of a toast that shows or waits takes its place.
    /// </summary>
    public void Show(Toast toast)
    {
        var index = waiting.FindIndex(other => other.Id == toast.Id);
        if (Current is null || Current.Id == toast.Id) Current = toast;
        else if (toast.Stays > TimeSpan.Zero && (toast.Look != ToastLook.Agent || Current.Stays <= TimeSpan.Zero))
        {
            if (index >= 0) waiting.RemoveAt(index);
            if (Current.Stays <= TimeSpan.Zero || Current.Look == ToastLook.Agent || Current.Stays > Usual) waiting.Insert(0, Current);
            Current = toast;
        }
        else if (index >= 0) waiting[index] = toast;
        else waiting.Add(toast);
        Changed?.Invoke();
    }

    /// <summary>Whether a toast with this id shows or waits.</summary>
    public bool Has(string id) => Current?.Id == id || waiting.Exists(toast => toast.Id == id);

    private static readonly TimeSpan Usual = TimeSpan.FromSeconds(5);

    /// <summary>Hides the toast with this id, shown or waiting; the next one waiting shows.</summary>
    public void Dismiss(string id)
    {
        var removed = waiting.RemoveAll(toast => toast.Id == id) > 0;
        if (Current?.Id == id)
        {
            Current = waiting.Find(toast => toast.Stays > TimeSpan.Zero) ?? waiting.FirstOrDefault();
            if (Current is not null) waiting.Remove(Current);
            removed = true;
        }
        if (removed) Changed?.Invoke();
    }
}

/// <summary>
/// When the app looks for an update by itself: a few seconds after it opens, then every hour while
/// it stays open, unless Settings turns that off. "Later" on a found update puts the next look an
/// hour away; "Don't show again" stops looking until the app is opened the next time. A check the
/// user asks for (Help) is never held back by any of this.
/// </summary>
public sealed class UpdateSchedule
{
    public static readonly TimeSpan AfterLaunch = TimeSpan.FromSeconds(5);
    private readonly AppSettings settings;
    private readonly bool isTest;
    private DateTime next;
    private bool hidden;

    public UpdateSchedule(AppSettings settings, bool isTest)
    {
        this.settings = settings;
        this.isTest = isTest;
        next = Day.Now() + AfterLaunch;
    }

    /// <summary>An hour, or the seconds a test run sets (<c>APP_SET=updateCheckSeconds=20</c>).</summary>
    public TimeSpan Every => settings.Double(SettingKey.UpdateCheckSeconds) is > 0 and var seconds
        ? TimeSpan.FromSeconds(seconds)
        : TimeSpan.FromHours(1);

    /// <summary>Whether the app looks by itself at all. A test run only does when it sets the interval.</summary>
    public bool IsAutomatic => settings.Bool(SettingKey.CheckForUpdates) && (!isTest || settings.Double(SettingKey.UpdateCheckSeconds) > 0);

    /// <summary>Whether to look now. Ask often (the window does every second); it is only a comparison.</summary>
    public bool IsDue => IsAutomatic && !hidden && Day.Now() >= next;

    /// <summary>
    /// A check just ran (whatever it found, or failed), or the user said Later: the next look is an
    /// interval from now.
    /// </summary>
    public void Wait() => next = Day.Now() + Every;

    /// <summary>"Don't show again": nothing more until the app is opened the next time. Nothing is stored.</summary>
    public void HideUntilRestart() => hidden = true;

    /// <summary>Whether a found update is shown: always when the user asked, otherwise unless hidden.</summary>
    public bool Shows(bool asked) => asked || !hidden;
}
