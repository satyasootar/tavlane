using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tavlane.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace Tavlane.App;

/// <summary>One picture as it is read from its file: its size on the page, once that is known.</summary>
internal sealed class LoadedPicture
{
    private const int DecodeWidth = 1280;
    public const double TallestHeight = 480;
    private Action? waiting;

    public BitmapImage? Image { get; private set; }
    /// There was no such file when the picture was asked for: it is looked for again the next time.
    public bool IsGone { get; init; }
    private bool failed;
    public bool IsRead => Image is not null || IsLost;
    /// Nothing to show: no file, or one that can't be read.
    public bool IsLost => IsGone || failed;
    private double width, height;

    /// Its size on a page with `room`: never larger than it is, and not taller than a page can show.
    public Size In(double room)
    {
        if (Image is null) return new Size(Math.Max(0, room), IsLost ? 24 : 120);
        var scale = Math.Min(1, Math.Min(Math.Max(1, room) / width, TallestHeight / height));
        return new Size(width * scale, height * scale);
    }

    /// Its size where it is the only thing to see: never larger than it is.
    public Size Fit(double across, double down)
    {
        var scale = Math.Min(1, Math.Min(Math.Max(1, across) / width, Math.Max(1, down) / height));
        return new Size(width * scale, height * scale);
    }

    /// Runs once the picture is read, or found gone; not when it is already.
    public void WhenRead(Action then)
    {
        if (!IsRead) waiting += then;
    }

    public async Task Read(string path, double pixelsPerUnit, int decodeWidth = DecodeWidth)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("A linked file is not a picture of this task.");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var stream = file.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            (width, height) = (Math.Max(1, decoder.OrientedPixelWidth / pixelsPerUnit), Math.Max(1, decoder.OrientedPixelHeight / pixelsPerUnit));
            var bitmap = new BitmapImage { DecodePixelWidth = (int)Math.Min(decodeWidth, decoder.OrientedPixelWidth) };
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
            Image = bitmap;
        }
        catch (Exception error) when (PictureHost.IsFileError(error))
        {
            failed = true;
        }
        var then = waiting;
        waiting = null;
        then?.Invoke();
    }
}

/// <summary>
/// The pictures the lines of a description show (OB-108): a task's images (<see cref="TaskAttachments"/>),
/// a new task's before it is made, an archived one's. A <see cref="MarkdownEditor"/> asks it for them,
/// and gives it the ones that are pasted, picked, or dropped.
/// </summary>
internal abstract class PictureHost(MainWindow shell)
{
    private readonly Dictionary<string, LoadedPicture> read = new();
    private string? readFor;

    protected MainWindow Shell => shell;
    protected AppModel Model => shell.Model;

    /// Whose pictures they are; null when there is no task. One that arrives after the field went to another is not put in its text.
    public abstract string? Owner { get; }
    protected abstract string? PathOf(string name);
    /// Takes a file in and answers with its name here; throws what is wrong with it.
    protected virtual string Keep(string path) => throw new InvalidOperationException("Pictures can't be added here.");
    public abstract void Open(string name);

    public LoadedPicture Of(string name)
    {
        if (readFor != Owner)
        {
            read.Clear();
            readFor = Owner;
        }
        // Asked each time: an agent can have deleted one that was read before.
        if (PathOf(name) is not { } path) return read[name] = new LoadedPicture { IsGone = true };
        if (read.TryGetValue(name, out var known) && !known.IsGone) return known;
        var picture = read[name] = new LoadedPicture();
        _ = picture.Read(path, shell.Root.XamlRoot?.RasterizationScale ?? 1);
        return picture;
    }

    protected void Forget(string name) => read.Remove(name);

    /// A picture on the page: a click, or Return on it, opens it large.
    public FrameworkElement View(string name, string says)
    {
        var picture = Of(name);
        var place = new Border { HorizontalAlignment = HorizontalAlignment.Left };
        void Show()
        {
            if (picture.IsLost)
            {
                place.Child = Ui.Small("This picture was deleted.", Ui.TextTertiary).Id("picture-gone");
                return;
            }
            if (picture.Image is null)
            {
                place.Child = new Border { Height = 120, Width = 200, Background = Ui.Sunk, CornerRadius = new CornerRadius(8) };
                return;
            }
            var size = picture.In(double.PositiveInfinity);
            var button = new Button
            {
                Content = new Image { Source = picture.Image, Stretch = Stretch.Uniform, MaxWidth = size.Width, MaxHeight = size.Height },
                Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, CornerRadius = new CornerRadius(8), Background = Ui.Transparent,
                BorderBrush = Ui.Line, BorderThickness = new Thickness(1), AllowFocusOnInteraction = false,
            }.Id("screenshot-preview", says.Length > 0 ? $"Picture: {says}" : "Picture");
            button.Click += (_, _) => Open(name);
            place.Child = button.Hand();
        }
        Show();
        picture.WhenRead(Show);
        return place;
    }

    // ---- Adding ----

    public static bool CanTake(DataPackageView content) => content.Contains(StandardDataFormats.Bitmap) || content.Contains(StandardDataFormats.StorageItems);

    /// Files taken in, by the names they get. What is not a picture is said, and the others go on.
    public IReadOnlyList<string> FromFiles(IEnumerable<string> paths)
    {
        var names = new List<string>();
        var refused = new List<string>();
        foreach (var path in paths)
        {
            try { names.Add(Keep(path)); }
            catch (Exception error) when (IsFileError(error)) { refused.Add(error.Message); }
        }
        if (refused.Count > 0) Model.ErrorMessage = string.Join("\n", refused);
        return names;
    }

    /// The picture, or the picture files, on the clipboard or in a drop.
    public async Task<IReadOnlyList<string>> From(DataPackageView content)
    {
        if (content.Contains(StandardDataFormats.StorageItems))
        {
            var items = await content.GetStorageItemsAsync();
            return FromFiles(items.Select(item => item.Path).Where(path => path.Length > 0).ToList());
        }
        if (!content.Contains(StandardDataFormats.Bitmap)) return [];
        var reference = await content.GetBitmapAsync();
        using var source = await reference.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        var pending = Path.Combine(Path.GetTempPath(), $"tavlane-paste-{Guid.NewGuid():N}.png");
        try
        {
            await using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using var stream = file.AsRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync();
            }
            return FromFiles([pending]);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public async Task<IReadOnlyList<string>> FromPicker() => await TaskAttachments.PickFile(shell) is { } path ? FromFiles([path]) : [];

    // ---- Large ----

    /// One picture as large as the window lets it be; true when Delete was chosen there.
    protected async Task<bool> ShowLarge(string path, string title, bool canDelete)
    {
        var large = new LoadedPicture();
        await large.Read(path, shell.Root.XamlRoot.RasterizationScale, 3840);
        if (large.Image is null)
        {
            Model.ErrorMessage = "The picture can't be opened.";
            return false;
        }
        var window = shell.Root.XamlRoot.Size;
        // The rest is the dialog's: 24 px to the window's edge, its padding, its title, and the button.
        var size = large.Fit(window.Width - 48 - 42, window.Height - 48 - 90 - (canDelete ? 44 : 0));
        var dialog = Dialogs.Popover(title, "task-file-dialog", Math.Max(380, size.Width + 42));
        dialog.Resources["ContentDialogMaxHeight"] = window.Height;
        var delete = false;
        var column = Ui.Column(12, new Image { Source = large.Image, Width = size.Width, Height = size.Height, Stretch = Stretch.Uniform }.Margin(0, 6, 0, 0));
        if (canDelete)
        {
            var button = Ui.Button("Delete", () =>
            {
                delete = true;
                dialog.Hide();
            }).Id("task-file-delete", "Delete picture");
            button.HorizontalAlignment = HorizontalAlignment.Right;
            column.Children.Add(button);
        }
        dialog.Content = column;
        // The keyboard starts at the cross, not at Delete.
        column.Loaded += (_, _) => (Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement((DependencyObject)dialog.Title) as Control)?.Focus(FocusState.Programmatic);
        await shell.ShowDialog(dialog);
        return delete;
    }

    /// Runs what waits for a file or a dialog; nothing may leave it, since it would end the app.
    protected async void Run(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (IsFileError(error) || error is InvalidOperationException) { Model.ErrorMessage = error.Message; }
    }

    internal static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or COMException or CoreException;
}

/// <summary>The pictures of an archived task, to look at.</summary>
internal sealed class ReadPictures(MainWindow shell, IReadOnlyList<Attachment> files) : PictureHost(shell)
{
    public override string? Owner => "archive";
    protected override string? PathOf(string name) => files.FirstOrDefault(file => file.Name == name)?.Path;
    public override void Open(string name)
    {
        if (files.FirstOrDefault(file => file.Name == name) is { } file) Run(() => ShowLarge(file.Path, TaskAttachments.Kind(file), canDelete: false));
    }
}

/// <summary>
/// The pictures of a task that isn't made yet: copies in a temporary folder, named as the text names
/// them. `AppModel.Create` gives the task the ones its text still shows.
/// </summary>
internal sealed class DraftPictures(MainWindow shell) : PictureHost(shell)
{
    // ponytail: gone when the window closes, as the draft is; a crash leaves them to Windows' own temp cleaning.
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), $"tavlane-draft-{Environment.ProcessId}");

    public override string? Owner => Model.TaskDraft?.Id.ToString();
    protected override string? PathOf(string name) =>
        Model.TaskDraft?.Files.FirstOrDefault(file => Path.GetFileName(file) == name) is { } path && File.Exists(path) ? path : null;

    protected override string Keep(string path)
    {
        if (Model.TaskDraft is not { } draft) throw new InvalidOperationException("There is no new task to add the picture to.");
        var name = Pictures.NewName(Model.Store.CheckAttachment(path));
        Directory.CreateDirectory(Folder);
        var copy = Path.Combine(Folder, name);
        File.Copy(path, copy);
        draft.Files.Add(copy);
        return name;
    }

    public override void Open(string name)
    {
        if (PathOf(name) is { } path) Run(() => ShowLarge(path, "Picture", canDelete: false));
    }

    public static void Clear()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
