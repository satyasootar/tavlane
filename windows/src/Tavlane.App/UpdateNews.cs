namespace Tavlane.App;

/// <summary>
/// What the update card says, and its one button. `Progress` is there while it downloads; `IsReady`
/// once a restart is all that is left.
/// </summary>
internal sealed record UpdateNews(string Title, string Text, string Action, string ActionId, Action Run, double? Progress = null, bool IsReady = false)
{
    public bool IsUnderWay => Progress is not null || IsReady;
}
