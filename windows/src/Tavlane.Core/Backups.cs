using System.Globalization;

namespace Tavlane.Core;

public static class Backups
{
    public const int Kept = 14;
    private static int backgroundRunning;

    public static string Folder(string storePath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(storePath)) ?? ".", "Backups");

    /// The backups beside a store, newest first.
    public static IReadOnlyList<string> Files(string storePath)
    {
        try { return Newest(Folder(storePath)).ToList(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
    }

    /// By name, which holds the time. Backups from before the name Tavlane begin with OpenBoard, which
    /// sorts before it, so they count as older.
    private static IEnumerable<string> Newest(string folder) =>
        Directory.GetFiles(folder, "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal);

    /// "Dec 24, 14:05" for a backup, by its name.
    public static string Title(string file) =>
        DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file).Split(' ')[^1], "yyyy-MM-ddTHH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture) : Path.GetFileNameWithoutExtension(file);

    /// <summary>
    /// Starts a new store from a backup in place of one that can't be opened. The new one is made
    /// beside it first; the old file is renamed, never deleted.
    /// </summary>
    public static void Restore(string storePath, string backup)
    {
        var fresh = storePath + ".restoring";
        string[] parts = ["", "-wal", "-shm"];
        // What a restore that didn't finish left behind.
        foreach (var part in parts) File.Delete(fresh + part);
        using (var store = ProjectStore.Open(fresh)) store.ImportJson(File.ReadAllText(backup), ImportMode.Replace);
        var aside = $"{storePath}.unreadable-{Day.Now():yyyy-MM-ddTHH-mm-ss}";
        foreach (var part in parts) if (File.Exists(storePath + part)) File.Move(storePath + part, aside + part);
        foreach (var part in parts) if (File.Exists(fresh + part)) File.Move(fresh + part, storePath + part);
    }

    public static DateTime? LastBackup(AppSettings settings)
    {
        var seconds = settings.Double(SettingKey.LastBackupAt);
        return seconds > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)).LocalDateTime : null;
    }

    public static bool IsDue(AppSettings settings)
    {
        if (!settings.Bool(SettingKey.AutomaticBackups)) return false;
        return LastBackup(settings) is not { } last || Day.Now() - last >= TimeSpan.FromDays(1);
    }

    public static bool RunIfDue(AppModel model) => IsDue(model.Settings) && BackUp(model);

    public static Task<bool> RunIfDueAsync(string storePath, AppSettings settings, Action<string>? onError = null)
    {
        if (!IsDue(settings) || Interlocked.CompareExchange(ref backgroundRunning, 1, 0) != 0)
            return Task.FromResult(false);
        return Task.Run(() =>
        {
            try
            {
                if (!IsDue(settings)) return false;
                using var store = ProjectStore.Open(storePath);
                var json = store.ExportJson();
                return WriteBackup(storePath, settings, json, onError);
            }
            catch (CoreException error)
            {
                onError?.Invoke($"Backup failed: {error.UserMessage}");
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref backgroundRunning, 0);
            }
        });
    }

    public static bool BackUp(AppModel model)
    {
        if (model.ExportJson() is not { } json) return false;
        return WriteBackup(model.StorePath, model.Settings, json, message => model.ErrorMessage = message);
    }

    private static bool WriteBackup(string storePath, AppSettings settings, string json, Action<string>? onError)
    {
        var folder = Folder(storePath);
        var now = Day.Now();
        var stamp = now.ToString("yyyy-MM-ddTHH-mm-ss", CultureInfo.InvariantCulture);
        try
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"Tavlane {stamp}.json");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
            settings.Set(SettingKey.LastBackupAt, new DateTimeOffset(now).ToUnixTimeMilliseconds() / 1000.0);
            Prune(folder);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            onError?.Invoke($"Backup failed: {error.Message}");
            return false;
        }
    }

    private static void Prune(string folder)
    {
        foreach (var old in Newest(folder).Skip(Kept).ToList())
        {
            try { File.Delete(old); }
            catch (IOException) { }
        }
    }
}
