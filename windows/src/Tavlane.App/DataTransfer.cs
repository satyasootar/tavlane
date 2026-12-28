using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavlane.Core;
using Windows.Storage.Pickers;

namespace Tavlane.App;

public static class DataTransfer
{
    private static string? TestFile(MainWindow shell) =>
        shell.Launch.IsTest && Environment.GetEnvironmentVariable("APP_PICK_FILE") is { Length: > 0 } file ? file : null;

    public static async Task Export(MainWindow shell)
    {
        if (await Asked(shell, "Export", "One file with every project, task and design. Import it on any computer. Pictures and the files of prototypes are not in it."))
            await Save(shell, $"Tavlane Export {Day.Today}", () => shell.Model.ExportJson());
    }

    public static async Task ExportProject(MainWindow shell, Project project)
    {
        if (await Asked(shell, $"Export {project.Name}", "One file with its tasks and designs. Import it on any computer. Pictures and the files of prototypes are not in it."))
            await Save(shell, $"{project.Name} {Day.Today}", () => shell.Model.ExportProjectJson(project));
    }

    /// What is in the file, before the system asks where to put it.
    private static async Task<bool> Asked(MainWindow shell, string title, string says)
    {
        var dialog = Dialogs.Popover(title, "export", 420);
        var go = false;
        var save = Ui.Button("Choose where to save", () =>
        {
            go = true;
            dialog.Hide();
        }, kind: ButtonKind.Primary).Id("export-save");
        save.Loaded += (_, _) => save.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
        dialog.Content = Ui.Column(18, Ui.Text(says, 13, null, Ui.TextSecondary, wrap: true),
            Ui.Row(8, Ui.Button("Cancel", dialog.Hide, kind: ButtonKind.Quiet), save).Align(Microsoft.UI.Xaml.HorizontalAlignment.Right));
        await shell.ShowDialog(dialog);
        return go;
    }

    private static async Task Save(MainWindow shell, string name, Func<string?> json)
    {
        string? path = TestFile(shell);
        if (path is null)
        {
            var picker = new FileSavePicker { SuggestedFileName = Clean(name), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(shell));
            var file = await picker.PickSaveFileAsync();
            path = file?.Path;
        }
        if (path is null || json() is not { } text) return;
        try
        {
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, text);
            File.Move(temp, path, true);
            shell.Model.Toasts.Show(new Toast { Id = "exported", Title = $"Saved {Path.GetFileName(path)} to {Path.GetFileName(Path.GetDirectoryName(path))}" });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            shell.ShowError(error.Message);
        }
    }

    /// A prototype's files as one zip, where the user says.
    public static async Task SaveZip(MainWindow shell, string name, string folder)
    {
        string? path = TestFile(shell) is { } test ? Path.ChangeExtension(test, ".zip") : null;
        if (path is null)
        {
            var picker = new FileSavePicker { SuggestedFileName = Clean(name), SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeChoices.Add("Zip", new List<string> { ".zip" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(shell));
            var file = await picker.PickSaveFileAsync();
            path = file?.Path;
        }
        if (path is null) return;
        try
        {
            await Task.Run(() => PrototypeSite.Zip(folder, path));
            shell.Model.Toasts.Show(new Toast { Id = "prototype-zip", Title = "Saved as zip", Text = path });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            shell.ShowError(error.Message);
        }
    }

    private static string Clean(string name) =>
        string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '-' : character));

    /// The file to import that the person picks.
    public static async Task<string?> PickImport(MainWindow shell, params string[] types)
    {
        if (TestFile(shell) is { } test) return test;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var type in types) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(shell));
        return (await picker.PickSingleFileAsync())?.Path;
    }

    public static async Task Import(MainWindow shell)
    {
        if (await PickImport(shell, ".json") is not { } path) return;
        string json;
        try
        {
            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            shell.ShowError(error.Message);
            return;
        }
        await Import(shell, path, json);
    }

    /// True when the export's projects are in.
    public static async Task<bool> Import(MainWindow shell, string path, string json)
    {
        // Nothing to merge with or to replace: it is not asked.
        if (shell.Model.AllProjects().Count == 0) return shell.Model.ImportJson(json, ImportMode.Merge) is not null;
        var question = new ContentDialog
        {
            Title = $"Import “{Path.GetFileName(path)}”?",
            Content = new TextBlock
            {
                Text = "Merge adds the file’s projects and tasks and updates the ones you already have. Replace all deletes your current data first.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = "Merge",
            SecondaryButtonText = "Replace all",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        }.Id("import-question");
        var answer = await shell.ShowDialog(question);
        ImportMode? mode = answer switch
        {
            ContentDialogResult.Primary => ImportMode.Merge,
            ContentDialogResult.Secondary => ImportMode.Replace,
            _ => null,
        };
        if (mode is not { } chosen || shell.Model.ImportJson(json, chosen) is not { } summary) return false;
        shell.Model.Toasts.Show(new Toast { Id = "import-complete", Title = $"Imported {Day.Counted(summary.Projects, "project")} and {Day.Counted(summary.Tasks, "task")}" });
        return true;
    }
}
