using Tavlane.Core;
using Xunit;

namespace Tavlane.Core.Tests;

public sealed class ScreenshotFilesTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 4];

    private static (TaskItem First, TaskItem Other) TwoTasks(TempStore temp)
    {
        var one = temp.Store.CreateProject("One");
        var two = temp.Store.CreateProject("Two");
        var first = temp.Store.CreateTask(temp.Store.Lanes(one.Id)[1].Id, "First", atTop: false);
        var other = temp.Store.CreateTask(temp.Store.Lanes(two.Id)[1].Id, "Other", atTop: false);
        return (first, other);
    }

    private static Attachment Add(TempStore temp, TaskItem task, byte[] bytes)
    {
        var source = Path.Combine(temp.Folder, "source.img");
        File.WriteAllBytes(source, bytes);
        return temp.Store.AddAttachment(task.Id, source);
    }

    [Fact]
    public void AttachmentsStayWithTheirTaskAndCleanupIsScoped()
    {
        using var temp = new TempStore();
        var (first, other) = TwoTasks(temp);
        var files = new ScreenshotFiles(temp.Store);
        var saved = Add(temp, first, Png);
        Add(temp, other, Jpeg);
        Assert.Equal("image/png", saved.MediaType);
        Assert.EndsWith(".png", saved.Name);

        Assert.Equal(Png.Length, files.ProjectBytes(first.ProjectId));
        Assert.Equal(Jpeg.Length, files.ProjectBytes(other.ProjectId));
        var image = Assert.Single(files.List(first with { Title = "New title" }));
        Assert.Equal(Png, File.ReadAllBytes(image.Path));
        // The folder the app has always used: Screenshots/<project id>/<task id>/ beside the store.
        Assert.Equal(Path.Combine(temp.Folder, "Screenshots", first.ProjectId, first.Id), Path.GetDirectoryName(image.Path));
        Assert.Equal("image/jpeg", Assert.Single(files.List(other)).MediaType);
        // The core records each image in the item's History.
        Assert.Contains(temp.Store.TaskHistory(first.Id), change => change.Field == "attachment" && change.NewValue == image.Name);

        Assert.Throws<CoreException>(() => files.Delete(first, "../outside.png"));
        files.Delete(first, image.Name);
        Assert.Empty(files.List(first));
        Assert.Equal(0, files.ProjectBytes(first.ProjectId));
        Assert.Single(files.List(other));
    }

    [Fact]
    public void ARefusedImageLeavesNothingOnTheTask()
    {
        using var temp = new TempStore();
        var (task, _) = TwoTasks(temp);
        var refused = Assert.Throws<CoreException>(() => Add(temp, task, [1, 2, 3]));
        Assert.Contains("not a PNG, JPEG, WebP, or GIF image", refused.Message);
        Assert.Throws<CoreException>(() => temp.Store.CheckAttachment(Path.Combine(temp.Folder, "source.img")));
        Assert.Empty(temp.Store.Attachments(task.Id));
        var folder = Path.Combine(temp.Folder, "Screenshots");
        Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any());
    }

    /// New task (OB-108): the pictures its text still shows become the task's, under the names they get there.
    [Fact]
    public void ANewTasksPicturesGoWithItAndItsTextNamesThem()
    {
        using var temp = new TempStore(seeded: true);
        var model = temp.Model();
        var project = model.Projects[0];
        string Draft(byte[] bytes)
        {
            var name = Pictures.NewName("png");
            File.WriteAllBytes(Path.Combine(temp.Folder, name), bytes);
            return name;
        }
        var (kept, removed) = (Draft(Png), Draft([.. Png, 9]));
        var draft = new TaskDraft
        {
            ProjectId = project.Id, LaneId = temp.Store.Lanes(project.Id)[0].Id, Title = "With a picture",
            Notes = $"Before\n{Pictures.Markdown(kept)}\nAfter",
            Files = { Path.Combine(temp.Folder, kept), Path.Combine(temp.Folder, removed) },
        };
        Assert.True(model.Create(draft));
        var made = temp.Store.Task(draft.MadeTaskId!)!;
        var image = Assert.Single(temp.Store.Attachments(made.Id));
        Assert.NotEqual(kept, image.Name);
        Assert.Equal($"Before\n{Pictures.Markdown(image.Name)}\nAfter", made.Notes);
        Assert.Equal([image.Name], Pictures.Shown(made.Notes));
    }

    [Fact]
    public void ScreenshotsPastedBeforeTheCoreOwnedThemStillList()
    {
        using var temp = new TempStore();
        var (task, _) = TwoTasks(temp);
        var folder = Path.Combine(temp.Folder, "Screenshots", task.ProjectId, task.Id);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, $"{Guid.NewGuid():N}.png"), Png);
        File.WriteAllBytes(Path.Combine(folder, "notes.txt"), [1]);
        var image = Assert.Single(new ScreenshotFiles(temp.Store).List(task));
        Assert.Equal(Png.Length, image.Size);
    }
}
