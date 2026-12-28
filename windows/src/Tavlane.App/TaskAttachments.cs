using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavlane.Core;

namespace Tavlane.App;

/// <summary>
/// The selected task's images, for the fields of the panel or the full page: where the text has a
/// picture's line it shows there, and the images no text mentions (older ones, an agent's) show in
/// <see cref="Element"/>, at the end of the description. One that is taken out of the text keeps its
/// file until the fields are left, so Undo brings it back; then the file is deleted.
/// </summary>
internal sealed class TaskAttachments : PictureHost
{
    private readonly MarkdownEditor[] fields;
    private readonly StackPanel images = new() { Spacing = 12, Visibility = Visibility.Collapsed };
    /// Every picture that was in a text since the fields were last at rest.
    private readonly HashSet<string> seen = new();
    /// The task's images, newest first, and whose they are.
    private List<Attachment> listed = new();
    private string? listedFor, renderedTask;
    private string drawn = "";

    public FrameworkElement Element => images;

    public TaskAttachments(MainWindow shell, params MarkdownEditor[] fields) : base(shell)
    {
        this.fields = fields;
        images.Id("task-pictures", "Pictures");
        foreach (var field in fields) field.Pictures = this;
    }

    public override string? Owner => Model.SelectedTask?.Id;

    protected override string? PathOf(string name)
    {
        if (listedFor != Owner) Read();
        return listed.FirstOrDefault(image => image.Name == name)?.Path;
    }

    protected override string Keep(string path)
    {
        if (Owner is not { } id) throw new InvalidOperationException("No task is open.");
        // The core checks that it is an image, and copies it.
        var added = Model.Store.AddAttachment(id, path);
        if (listedFor == id) listed.Insert(0, added);
        return added.Name;
    }

    private void Read()
    {
        listedFor = Owner;
        listed = new();
        try { if (listedFor is { } id) listed = Model.Store.Attachments(id); }
        catch (Exception error) when (IsFileError(error)) { Model.ErrorMessage = $"This task's pictures can't be read. {error.Message}"; }
    }

    /// After the fields were loaded, or when the store changed: an agent can add or remove an image.
    public void Render(TaskItem? task)
    {
        if (task?.Id != renderedTask || fields.All(field => !field.IsFocused)) seen.Clear();
        renderedTask = task?.Id;
        if (task is null)
        {
            listed = new();
            listedFor = null;
            images.Children.Clear();
            drawn = "";
            return;
        }
        var before = listedFor == task.Id ? string.Join('|', listed.Select(image => image.Name)) : null;
        Read();
        // Also when this place shows the task again: the full page was over it, and a picture can be gone since.
        if (before != string.Join('|', listed.Select(image => image.Name)))
        {
            foreach (var field in fields) field.RefreshPictures();
        }
        ShowRest();
    }

    /// The images no text mentions, oldest first; again after every change of a text.
    public void ShowRest()
    {
        if (listedFor is null || listedFor != Owner) return;
        foreach (var field in fields) seen.UnionWith(Pictures.Shown(field.Text));
        var rest = listed.Where(image => !seen.Contains(image.Name)).Reverse().ToList();
        var names = $"{listedFor}|{Ui.IsDark}|{string.Join('|', rest.Select(image => image.Name))}";
        if (names == drawn) return;
        drawn = names;
        images.Children.Clear();
        foreach (var image in rest) images.Children.Add(View(image.Name, ""));
        images.Visibility = rest.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// The pictures that were taken out of the texts, once nobody is in a field any more (or `always`: they go away).
    public IReadOnlyList<string> TakenOut(bool always) => !always && fields.Any(field => field.IsFocused)
        ? []
        : seen.Where(name => !fields.Any(field => field.Text.Contains(name, StringComparison.Ordinal))).ToList();

    /// Deletes the files of pictures that were taken out, now that the texts are saved. One the saved
    /// text still names stays: the save failed, or waits for a choice.
    public void Delete(string taskId, IReadOnlyList<string> names)
    {
        try
        {
            if (Model.Store.Task(taskId) is not { } saved) return;
            var there = Model.Store.Attachments(taskId).Select(image => image.Name).ToHashSet();
            foreach (var name in names)
            {
                if (saved.Notes.Contains(name, StringComparison.Ordinal) || saved.HowToTest.Contains(name, StringComparison.Ordinal)) continue;
                if (there.Contains(name)) Model.Store.RemoveAttachment(taskId, name);
                seen.Remove(name);
                listed.RemoveAll(image => image.Name == name);
                Forget(name);
                foreach (var field in fields) field.ForgetUndo();
            }
        }
        catch (Exception error) when (IsFileError(error))
        {
            Model.ErrorMessage = $"A picture could not be deleted. {error.Message}";
        }
        ShowRest();
    }

    /// <summary>"PNG image · 240 KB": the core tells the kinds apart by their first bytes.</summary>
    internal static string Kind(Attachment image)
    {
        var kind = image.MediaType.Replace("image/", "").ToUpperInvariant();
        var size = image.Size >= 1024 * 1024 ? $"{image.Size / (1024.0 * 1024.0):0.#} MB" : $"{Math.Max(1, image.Size / 1024)} KB";
        return $"{kind} image · {size}";
    }

    public override void Open(string name) => Run(async () =>
    {
        if (Owner is not { } id || listed.FirstOrDefault(image => image.Name == name) is not { } image) return;
        if (!await ShowLarge(image.Path, Kind(image), canDelete: true)) return;
        if (!await Shell.Confirm("Delete this picture?", "It is taken off the task and its file is deleted.", "Delete picture") || Owner != id) return;
        // Out of the text, the file goes with the save that follows.
        if (fields.FirstOrDefault(field => field.Text.Contains(name, StringComparison.Ordinal)) is { } field) field.RemovePicture(name);
        else
        {
            Model.Store.RemoveAttachment(id, name);
            Forget(name);
            Render(Model.SelectedTask);
        }
    });

    /// An image file picked in the system's dialog; null when none was.
    internal static async Task<string?> PickFile(MainWindow shell)
    {
        string? path = shell.Launch.IsTest ? Environment.GetEnvironmentVariable("APP_PICK_FILE") : null;
        if (path is null && !shell.Launch.IsTest)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary };
            foreach (var type in new[] { ".png", ".jpg", ".jpeg", ".gif", ".webp" }) picker.FileTypeFilter.Add(type);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, shell.Handle);
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        return path;
    }

    /// Clean up pictures… in a task's menu: the images of the project's tasks, to delete for the ones that are chosen.
    public static async void CleanUp(MainWindow shell, TaskItem task)
    {
        try { await CleanUpAsync(shell, task); }
        catch (Exception error) when (IsFileError(error) || error is InvalidOperationException) { shell.Model.ErrorMessage = error.Message; }
    }

    private static async Task CleanUpAsync(MainWindow shell, TaskItem task)
    {
        var model = shell.Model;
        shell.FlushText();
        var items = new StackPanel { Spacing = 4 };
        var choices = new List<(TaskItem Task, List<string> Names, CheckBox Box)>();
        foreach (var candidate in model.TasksFor(task.ProjectId).Concat(model.ArchivedTasks(task.ProjectId)).OrderBy(t => t.CreatedAt))
        {
            var names = model.Store.Attachments(candidate.Id).Select(image => image.Name).ToList();
            if (names.Count == 0) continue;
            var identifier = model.Identifier(candidate);
            var status = candidate.ArchivedAt is not null ? "Archived" : candidate.Status == Tavlane.Core.TaskStatus.Done ? "Done" : "Open";
            var box = new CheckBox
            {
                Content = Ui.Column(3, Ui.Text($"{identifier} · {candidate.Title}", 13),
                    Ui.Caption($"{status} · {Day.Counted(names.Count, "picture")}")),
            }.Id($"cleanup-{identifier}", $"{identifier} {candidate.Title}, {status}, {Day.Counted(names.Count, "picture")}");
            choices.Add((candidate, names, box));
            items.Children.Add(box);
        }
        if (choices.Count == 0)
        {
            model.Toasts.Show(new Toast { Id = "pictures-cleaned", Title = "This project has no pictures" });
            return;
        }

        var dialog = Dialogs.Popover("Clean up pictures", "cleanup-screenshots-dialog", 440);
        var missing = Ui.Small("Choose a task first.", Ui.Late).Id("cleanup-missing");
        missing.Visibility = Visibility.Collapsed;
        var sure = false;
        dialog.Content = Ui.Column(12,
            Ui.Text("Choose the tasks whose pictures to delete. The tasks and their history stay.", 13, null, Ui.TextSecondary, wrap: true),
            new ScrollViewer { Content = items, MaxHeight = 320 },
            Ui.Columns("*,auto,auto", missing,
                Ui.Button("Cancel", dialog.Hide).Id("cleanup-cancel", "Cancel").Margin(0, 0, 8, 0),
                Ui.Button("Delete pictures", () =>
                {
                    if (choices.All(item => item.Box.IsChecked != true))
                    {
                        missing.Visibility = Visibility.Visible;
                        choices[0].Box.Focus(FocusState.Programmatic);
                        return;
                    }
                    sure = true;
                    dialog.Hide();
                }, kind: ButtonKind.Danger).Id("cleanup-confirm", "Delete pictures")));
        await shell.ShowDialog(dialog);
        if (!sure) return;

        var (failures, deleted) = (new List<string>(), 0);
        foreach (var choice in choices.Where(item => item.Box.IsChecked == true))
        {
            var gone = new List<string>();
            foreach (var name in choice.Names)
            {
                try
                {
                    model.Store.RemoveAttachment(choice.Task.Id, name);
                    gone.Add(name);
                    deleted++;
                }
                catch (Exception error) when (IsFileError(error))
                {
                    failures.Add($"{model.Identifier(choice.Task)}: {error.Message}");
                }
            }
            // Their lines go from the texts too.
            var edited = choice.Task with { Notes = Pictures.Without(choice.Task.Notes, gone), HowToTest = Pictures.Without(choice.Task.HowToTest, gone) };
            if (edited != choice.Task) model.Attempt(() => model.Store.UpdateTaskFrom(choice.Task, edited));
        }
        model.Reload();
        if (failures.Count > 0) model.ErrorMessage = $"Some pictures could not be deleted. {string.Join("\n", failures.Distinct())}";
        else model.Toasts.Show(new Toast { Id = "pictures-cleaned", Title = $"{Day.Counted(deleted, "picture")} deleted" });
    }
}
