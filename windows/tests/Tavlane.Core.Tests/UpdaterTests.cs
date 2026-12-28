using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public class UpdaterTests
{
    private const string Files = "https://github.com/" + Updater.Repository + "/releases/download/";

    private static string Release(string tag, string extra = "", string? url = null, string? digest = "sha256:AB12") => $$"""
        {
          "tag_name": "{{tag}}", "html_url": "https://github.com/{{Updater.Repository}}/releases/tag/{{tag}}", "draft": false {{extra}},
          "assets": [
            { "name": "Tavlane-windows-arm64.zip", "browser_download_url": "{{Files}}{{tag}}/Tavlane-windows-arm64.zip" },
            { "name": "Tavlane-windows-x64.zip", "browser_download_url": "{{url ?? $"{Files}{tag}/Tavlane-windows-x64.zip"}}"
              {{(digest is null ? "" : $", \"digest\": \"{digest}\"")}} }
          ]
        }
        """;

    [Fact]
    public void ANewerReleaseGivesItsZipForThisMachine()
    {
        var update = Updater.Parse(Release("v0.3.0"), new Version(0, 2, 0), "x64");
        Assert.NotNull(update);
        Assert.Equal(new Version(0, 3, 0), update.Version);
        Assert.Equal($"{Files}v0.3.0/Tavlane-windows-x64.zip", update.DownloadUrl);
        Assert.Equal("AB12", update.Sha256);
        Assert.EndsWith("/releases/tag/v0.3.0", update.PageUrl);

        Assert.EndsWith("arm64.zip", Updater.Parse(Release("v0.3.0"), new Version(0, 2, 0), "arm64")!.DownloadUrl);
        Assert.Null(Updater.Parse(Release("v0.3.0", digest: null), new Version(0, 2, 0), "x64")!.Sha256);
        // An assembly version has four parts and a tag three: 0.3.0.0 is 0.3.0, not older than it.
        Assert.NotNull(Updater.Parse(Release("v0.3.1"), new Version(0, 3, 0, 0), "x64"));
    }

    [Fact]
    public void NoUpdateWhenTheReleaseIsNotNewerOrNotOurs()
    {
        var current = new Version(0, 3, 0, 0);
        Assert.Null(Updater.Parse(Release("v0.3.0"), current, "x64"));
        Assert.Null(Updater.Parse(Release("v0.2.9"), current, "x64"));
        Assert.Null(Updater.Parse(Release("nightly"), current, "x64"));
        Assert.Null(Updater.Parse(Release("v0.4.0", ", \"prerelease\": true"), current, "x64"));
        Assert.Null(Updater.Parse(Release("v0.4.0"), current, "x86"));
        Assert.Null(Updater.Parse(Release("v0.4.0", url: "https://example.com/Tavlane-windows-x64.zip"), current, "x64"));
        Assert.Null(Updater.Parse("""{ "tag_name": "v0.4.0" }""", current, "x64"));
    }

    [Fact]
    public void UpdateChecksRunAtLaunchAndEveryHourUnlessTurnedOff()
    {
        var settings = AppSettings.InMemory();
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            Day.Now = () => start;
            var schedule = new UpdateSchedule(settings, isTest: false);
            // A few seconds after the window is up, at every launch: no once-a-day limit.
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddSeconds(5);
            Assert.True(schedule.IsDue);
            // A check a moment ago doesn't hold back the next launch.
            Updater.MarkChecked(settings);
            var openedAgain = new UpdateSchedule(settings, isTest: false);
            Day.Now = () => start.AddSeconds(10);
            Assert.True(openedAgain.IsAutomatic && openedAgain.IsDue);
            // After a check (whatever came of it), the next look is an hour away.
            schedule.Wait();
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddMinutes(59);
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddMinutes(61);
            Assert.True(schedule.IsDue);
            // Later, 30 minutes after that check was due: an hour from then, not from the last check.
            schedule.Wait();
            Day.Now = () => start.AddMinutes(91);
            schedule.Wait();
            Day.Now = () => start.AddMinutes(130);
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddMinutes(151);
            Assert.True(schedule.IsDue);
            Assert.True(schedule.Shows(asked: false));

            // The setting turns the launch and hourly checks off, and back on.
            settings.Set(SettingKey.CheckForUpdates, false);
            Assert.False(schedule.IsDue);
            Assert.False(new UpdateSchedule(settings, isTest: false).IsAutomatic);
            settings.Set(SettingKey.CheckForUpdates, true);
            Assert.True(schedule.IsDue);

            // Don't show again: nothing by itself for the rest of the session, the hourly look
            // included; a check the user asks for still shows. The next launch starts fresh.
            schedule.HideUntilRestart();
            Day.Now = () => start.AddDays(2);
            Assert.False(schedule.IsDue);
            Assert.False(schedule.Shows(asked: false));
            Assert.True(schedule.Shows(asked: true));
            var relaunched = new UpdateSchedule(settings, isTest: false);
            Day.Now = () => start.AddDays(2).AddSeconds(5);
            Assert.True(relaunched.IsDue && relaunched.Shows(asked: false));

            // Never in a test run, unless it sets its own interval.
            Assert.False(new UpdateSchedule(settings, isTest: true).IsAutomatic);
            settings.Set(SettingKey.UpdateCheckSeconds, 20.0);
            var tested = new UpdateSchedule(settings, isTest: true);
            Assert.True(tested.IsAutomatic);
            Assert.Equal(TimeSpan.FromSeconds(20), tested.Every);
            tested.Wait();
            Assert.False(tested.IsDue);
            Day.Now = () => start.AddDays(2).AddSeconds(26);
            Assert.True(tested.IsDue);
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void TheNewestMessageShowsAndAnErrorStepsBack()
    {
        var toasts = new ToastQueue();
        toasts.Show(new Toast { Id = "moved", Title = "WEB-1 moved to Done" });
        // The Undo of what was done last is there at once; the one before is gone.
        toasts.Show(new Toast { Id = "archived", Title = "WEB-2 is archived" });
        Assert.Equal(("archived", 0), (toasts.Current?.Id, toasts.Waiting));
        var again = new Toast { Id = "archived", Title = "WEB-3 is archived" };
        toasts.Show(again);
        Assert.Same(again, toasts.Current);

        // An agent's news waits its turn, and steps back for what the user does.
        toasts.Show(new Toast { Id = "finished", Look = ToastLook.Agent, Title = "claude finished WEB-4" });
        Assert.Equal(("archived", 1), (toasts.Current?.Id, toasts.Waiting));
        toasts.Dismiss("archived");
        Assert.Equal("finished", toasts.Current?.Id);
        toasts.Show(new Toast { Id = "copied", Title = "Id copied" });
        Assert.Equal(("copied", 1), (toasts.Current?.Id, toasts.Waiting));
        toasts.Dismiss("finished");
        toasts.Dismiss("copied");
        Assert.Null(toasts.Current);
        var changes = 0;
        toasts.Changed += () => changes++;
        toasts.Dismiss("nothing");
        Assert.Equal(0, changes);

        // A deleted task's Undo is there again after a shorter message.
        toasts.Show(new Toast { Id = "task-deleted", Title = "Task deleted", Stays = TimeSpan.FromSeconds(10) });
        toasts.Show(new Toast { Id = "copied", Title = "Id copied" });
        Assert.True(toasts.Has("task-deleted"));
        toasts.Dismiss("copied");
        Assert.Equal("task-deleted", toasts.Current?.Id);
        toasts.Dismiss("task-deleted");

        // An error stays until it is closed, but holds nothing up: it is back after what came later.
        toasts.Show(new Toast { Id = "error", Title = "Could not save.", Stays = TimeSpan.Zero });
        toasts.Show(new Toast { Id = "copied", Title = "Copied" });
        toasts.Show(new Toast { Id = "saved", Title = "Export saved" });
        Assert.Equal("saved", toasts.Current?.Id);
        toasts.Dismiss("saved");
        Assert.Equal(("error", 0), (toasts.Current?.Id, toasts.Waiting));
    }

    private sealed class Serves(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    [Fact]
    public async Task ADownloadMustMatchTheReleaseChecksum()
    {
        var folder = Directory.CreateTempSubdirectory("tavlane-update-test").FullName;
        try
        {
            var body = new byte[] { 1, 2, 3, 4 };
            using var http = new HttpClient(new Serves(body));
            var good = new AppUpdate(new Version(0, 3, 0), $"{Files}v0.3.0/Tavlane-windows-x64.zip", Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant(), "");
            double reported = 0;
            var path = await Updater.Download(good, folder, http, new SynchronousProgress(value => reported = value));
            Assert.Equal(body, File.ReadAllBytes(path));
            Assert.Equal(1, reported);

            var bad = good with { Sha256 = new string('0', 64) };
            await Assert.ThrowsAsync<InvalidDataException>(() => Updater.Download(bad, folder, http));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public void UnpackWantsTheAppInTheZip()
    {
        var folder = Directory.CreateTempSubdirectory("tavlane-update-test").FullName;
        try
        {
            string Zip(string name, string entry)
            {
                var path = Path.Combine(folder, name);
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                writer.Write("x");
                return path;
            }
            Assert.True(File.Exists(Path.Combine(Updater.Unpack(Zip("Tavlane-0.3.0.zip", "Tavlane.exe")), "Tavlane.exe")));
            Assert.Throws<InvalidDataException>(() => Updater.Unpack(Zip("Tavlane-0.4.0.zip", "readme.txt")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// The real installer script, against a stand-in app: it waits for the "app" to exit, copies the new
    /// files over the old folder without deleting what else is there, and starts Tavlane.exe.
    [Fact]
    public void TheInstallScriptReplacesTheAppAfterItCloses()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("tavlane update's test").FullName;
        try
        {
            var from = Directory.CreateDirectory(Path.Combine(root, "new")).FullName;
            var to = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            Directory.CreateDirectory(Path.Combine(from, "bin"));
            // The stand-in Tavlane.exe: rundll32.exe, which without arguments exits at once and shows no window.
            File.Copy(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), Path.Combine(from, "Tavlane.exe"));
            File.WriteAllText(Path.Combine(from, "bin", "tavlane.exe"), "new command");
            File.WriteAllText(Path.Combine(to, "Tavlane.exe"), "old app");
            File.WriteAllText(Path.Combine(to, "mine.txt"), "not the app's");

            using var app = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep -Seconds 2")
            { UseShellExecute = false, CreateNoWindow = true })!;
            var script = Updater.InstallScript(from, to + Path.DirectorySeparatorChar, app);
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-Command", script }) start.ArgumentList.Add(argument);
            using var installer = Process.Start(start)!;
            Assert.Equal("old app", File.ReadAllText(Path.Combine(to, "Tavlane.exe")));
            Assert.True(installer.WaitForExit(60_000));

            Assert.True(app.HasExited);
            Assert.Equal(new FileInfo(Path.Combine(from, "Tavlane.exe")).Length, new FileInfo(Path.Combine(to, "Tavlane.exe")).Length);
            Assert.Equal("new command", File.ReadAllText(Path.Combine(to, "bin", "tavlane.exe")));
            Assert.Equal("not the app's", File.ReadAllText(Path.Combine(to, "mine.txt")));
            Assert.Contains("Tavlane.exe", File.ReadAllText(Path.Combine(root, "update.log")));

            // An app that is already gone, its id maybe handed to another process by now (here: this
            // test's own id with a start time that isn't its own): the script doesn't wait for it.
            using var stranger = Process.GetCurrentProcess();
            var wait = Updater.InstallScript(from, to, stranger).Split("; ")[0]
                .Replace(stranger.StartTime.ToFileTimeUtc().ToString(), app.StartTime.ToFileTimeUtc().ToString());
            Assert.Contains($"-Id {stranger.Id} ", wait);
            var waiting = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-Command", wait }) waiting.ArgumentList.Add(argument);
            using var waiter = Process.Start(waiting)!;
            Assert.True(waiter.WaitForExit(60_000));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
