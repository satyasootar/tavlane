using System.Text.RegularExpressions;

namespace Tavlane.Core;

/// <summary>What the New project page says about the folder in its field: linked from where, or why
/// not (`Problem`), what is good to know about its place (`Note`), and whether it has a README.md.</summary>
public sealed record FolderLook(ProjectFolder? Folder, string Problem, string Note, bool HasReadme);

/// <summary>What is in a file to start from: a Tavlane export's own projects and tasks, or (`Projects` is 0) tasks for the new one.</summary>
public sealed record ImportFile
{
    public int Projects { get; init; }
    public int Tasks { get; init; }
}

/// <summary>The file chosen on the New project page, read and checked but not brought in yet.</summary>
public sealed record DraftFile(string Path, string Content, ImportFile Has)
{
    /// "field-notes.csv, 24 tasks".
    public string Says => $"{System.IO.Path.GetFileName(Path)}, {(Has.Projects > 0 ? $"{Day.Counted(Has.Projects, "project")} and " : "")}{Day.Counted(Has.Tasks, "task")}";
}

/// <summary>What the New project page (OB-69) reads from a folder, without a control.</summary>
public static class ProjectStart
{
    private const int ReadmeLimit = 600;
    private static readonly Regex Skipped = new(@"^\s*(#{1,6}(\s|$)|<|!\[|\[!\[|\[[^\]]+\]:|---|===|\*\*\*|```)", RegexOptions.CultureInvariant);

    /// "~/code/notes", as the page writes it, with the home folder's own path.
    public static string Full(string folder) => folder.Trim() is var path && (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..] : path;

    /// `D:\code\field-notes` is "Field notes".
    public static string NameOf(string folder)
    {
        var last = folder.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
        var words = Regex.Replace(last, @"[-_.\s]+", " ").Trim();
        return words.Length == 0 ? "" : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// The first paragraph of a README that says something: not its title, badges, or pictures.
    public static string FirstLines(string readme)
    {
        var lines = new List<string>();
        foreach (var line in readme.Replace("\r\n", "\n").Split('\n'))
        {
            var empty = line.Trim().Length == 0;
            if (lines.Count == 0 && (empty || Skipped.IsMatch(line))) continue;
            if (empty || Skipped.IsMatch(line)) break;
            lines.Add(line.Trim());
        }
        var text = string.Join('\n', lines);
        if (text.Length <= ReadmeLimit) return text;
        var cut = text.LastIndexOf(' ', ReadmeLimit);
        return text[..(cut > 0 ? cut : ReadmeLimit)] + "…";
    }

    /// What to know when a folder is not on this PC's own drives.
    public static string Note(string folder)
    {
        var path = folder.Trim().Replace('/', '\\');
        if (path.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase))
            return "This folder is inside WSL. An AI that runs there needs the Windows tavlane.exe: Settings › Agents has the set-up for WSL. A Linux tavlane would keep a board of its own.";
        var remote = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (!remote && path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && OperatingSystem.IsWindows())
        {
            try { remote = new DriveInfo(path[..1]).DriveType == DriveType.Network; }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { }
        }
        return remote ? "This folder is on a network drive. Your tasks stay on this PC, so an AI on another computer can't reach them." : "";
    }

    /// Asks Git and the disk, which can take a moment: not on the window's thread.
    public static FolderLook Look(ProjectStore store, string folder)
    {
        var note = Note(folder);
        try
        {
            var found = store.CheckProjectFolder(folder.Trim());
            return new FolderLook(found, "", note, File.Exists(Path.Combine(folder.Trim(), "README.md")));
        }
        catch (CoreException error) { return new FolderLook(null, error.UserMessage, note, false); }
    }

    /// The start of the folder's README.md, or nothing when it can't be read.
    public static string ReadReadme(string folder)
    {
        try
        {
            using var reader = new StreamReader(Path.Combine(folder.Trim(), "README.md"));
            var start = new char[64 * 1024];
            return FirstLines(new string(start, 0, reader.ReadBlock(start, 0, start.Length)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }
}

/// The New project page's state. The page shows while there is a `ProjectDraft`; leaving it keeps
/// what was written for this run of the app, and only Create saves it.
public sealed partial class AppModel
{
    private Project? projectDraft;
    public Project? ProjectDraft { get => projectDraft; private set => Set(ref projectDraft, value); }

    /// The key was written by hand: it no longer follows the name.
    public bool DraftKeyEdited { get; set; }
    public string DraftFolder { get; set; } = "";
    /// Import a file is chosen, and the file once there is one.
    public bool DraftImports { get; set; }
    public DraftFile? DraftFile { get; private set; }
    private (Project Draft, bool KeyEdited, string Folder, bool Imports, DraftFile? File)? keptProject;

    /// Settings lie over the page too, and it is there again when they close.
    public bool ShowsNewProject => projectDraft is not null && !showsSettings && !showsArchive;

    /// The project Create just made, until the sidebar has shown its tile.
    public string? CreatedProjectId { get; set; }

    public void BeginNewProject()
    {
        CloseSettings();
        IsShowingProjectList = false;
        if (ProjectDraft is not null) return;
        Pager.FinishPending(this);
        (DraftKeyEdited, DraftFolder, DraftImports, DraftFile) = keptProject is { } kept ? (kept.KeyEdited, kept.Folder, kept.Imports, kept.File) : (false, "", false, null);
        ProjectDraft = keptProject?.Draft ?? new Project
        {
            Id = DraftId, Icon = "folder", Color = Palette.Tokens[Projects.Count % Palette.Tokens.Length],
            ThemeMode = ThemeMode.Auto, ThemeIntensity = 50,
        };
        Changed(nameof(ShowsInspector));
    }

    /// Goes back to the page under it. Without a project there is none.
    public void CancelNewProject()
    {
        if (ProjectDraft is not { } draft || Projects.Count == 0) return;
        keptProject = (draft, DraftKeyEdited, DraftFolder, DraftImports, DraftFile);
        CloseDraft();
    }

    private void CloseDraft()
    {
        if (ThemeEditorProjectId == DraftId) ThemeEditorProjectId = null;
        if (IconEditorProjectId == DraftId) IconEditorProjectId = null;
        ProjectDraft = null;
        Changed(nameof(ShowsInspector));
    }

    public void LandPager(string id)
    {
        CancelNewProject();
        if (destination.ProjectId != id) Destination = Destination.Project(id);
    }

    public void EditDraft(Func<Project, Project> change)
    {
        if (ProjectDraft is { } draft) ProjectDraft = change(draft);
    }

    public string DraftKey
    {
        get
        {
            if (ProjectDraft is not { } draft) return "";
            if (DraftKeyEdited) return draft.Key.ToUpperInvariant();
            if (draft.Name.Trim().Length == 0) return "";
            try { return Store.SuggestProjectKey(draft.Name); }
            catch (CoreException) { return ""; }
        }
    }

    /// Why the key written by hand can't be used, in the core's words.
    public string? DraftKeyProblem()
    {
        if (!DraftKeyEdited || ProjectDraft is not { } draft) return null;
        try
        {
            Store.CheckProjectKey(draft.Key);
            return null;
        }
        catch (CoreException error) { return error.UserMessage; }
    }

    /// Reads and checks a file to start from, on another thread. Why it can't be used, or null.
    public async Task<string?> ChooseDraftFile(string path)
    {
        try
        {
            DraftFile = await Task.Run(() =>
            {
                var content = File.ReadAllText(path);
                return new DraftFile(path, content, Store.CheckImportFile(content));
            });
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return error.Message; }
        catch (CoreException error) { return error.UserMessage; }
    }

    /// The folders used last, then the ones other projects are linked to; five at most.
    public List<string> RecentFolders() => Settings.String(SettingKey.RecentFolders).Split('|', StringSplitOptions.RemoveEmptyEntries)
        .Concat(Projects.Select(project => RepositoryOf(project.Id)).OfType<string>())
        .DistinctBy(ProjectOverview.ShortPath, StringComparer.OrdinalIgnoreCase).Take(5).ToList();

    private void UsedFolder(string path) => Settings.Set(SettingKey.RecentFolders, string.Join('|', RecentFolders()
        .Where(other => !ProjectOverview.ShortPath(other).Equals(ProjectOverview.ShortPath(path), StringComparison.OrdinalIgnoreCase)).Prepend(path).Take(5)));

    /// Makes the project with its notes, its folder, and the tasks of a chosen file, all of it or nothing, and opens its Overview.
    public async Task<bool> CreateDraftProject()
    {
        if (ProjectDraft is not { } draft) return false;
        var made = new NewProject
        {
            Name = draft.Name, Key = DraftKeyEdited ? draft.Key : "", Icon = draft.Icon, Color = draft.Color,
            ThemeColors = draft.ThemeColors.ToList(), ThemeMode = draft.ThemeMode,
            ThemeIntensity = draft.ThemeIntensity, ThemeGrain = draft.ThemeGrain,
        };
        var folder = ProjectStart.Full(DraftFolder);
        var file = DraftImports ? DraftFile : null;
        Project project;
        try
        {
            project = await Task.Run(() =>
            {
                var started = Store.StartProject(made, draft.Notes, folder);
                if (file is null) return started;
                try { Store.ImportExternal(started.Id, file.Content); }
                catch (CoreException)
                {
                    Store.DeleteProject(started.Id);
                    throw;
                }
                return started;
            });
        }
        catch (CoreException error)
        {
            ErrorMessage = error.UserMessage;
            return false;
        }
        Settings.Set(SettingKey.AccessCard, project.Id);
        if (folder.Length > 0) UsedFolder(folder);
        CreatedProjectId = project.Id;
        OpenStarted(project.Id, ProjectTab.Overview);
        if (file is not null) Toasts.Show(new Toast { Id = "import-complete", Title = $"Imported {Day.Counted(file.Has.Tasks, "task")}" });
        return true;
    }

    /// A project to look around in, for someone who has none yet. It is deleted like any other.
    public void AddSampleProject()
    {
        if (Attempt(() => SeedData.Sample(Store)) is { } project) OpenStarted(project.Id, ProjectTab.WorkItems);
    }

    /// Leaves the New project page for a project that is there now, and forgets what was written.
    public void OpenStarted(string projectId, ProjectTab tab)
    {
        Pager.FinishPending(this);
        Pager.Hold(null);
        keptProject = null;
        CloseDraft();
        Reload();
        Destination = Destination.Project(projectId);
        ProjectTab = tab;
    }

    /// The agent that worked in a project last, by its provider's name: "Claude".
    public string? ConnectedAgent(string projectId)
    {
        if (Attempt(() => Store.ProjectAgents(projectId))?.FirstOrDefault() is not { } agent) return null;
        var provider = ProviderOf(agent.Actor);
        return provider.Id == "agent" ? agent.Actor : provider.Name;
    }
}
