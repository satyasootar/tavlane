namespace Tavlane.Core;

/// <summary>
/// A work item's images, for the app. The core owns them (<c>core/src/attachments.rs</c>: the folder
/// beside the store, the checks, the History entries), so the command and agents see the same files;
/// this only adapts its calls to what the views use.
/// </summary>
public sealed class ScreenshotFiles(ProjectStore store)
{
    public long ProjectBytes(string projectId) => store.AttachmentsSize(projectId);

    /// <summary>The item's images, newest first.</summary>
    public IReadOnlyList<Attachment> List(TaskItem task) => store.Attachments(task.Id);

    public void Delete(TaskItem task, string name) => store.RemoveAttachment(task.Id, name);
}
