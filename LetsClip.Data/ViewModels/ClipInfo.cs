using LetsClip.Data.Helpers;

namespace LetsClip.Data.ViewModels;

public sealed record ClipInfo(
    string Path,
    string Name,
    DateTimeOffset RecordedAt,
    double Duration,
    long SizeBytes,
    string? ThumbnailPath,
    string? CustomTitle,
    string? Game,
    int Width,
    int Height,
    int FrameRate,
    int? Monitor,
    DateTime WrittenUtc,
    bool IsEdited,
    bool IsShrunk = false,
    string? CloudLink = null,
    bool IsCloudOnly = false,
    bool IsCloudBehind = false
)
{
    public string Source => ClipNames.SourceOf(Game, Monitor);

    // Unnamed: A Copied File's Own Name, Else Its Source
    public string DefaultTitle => Game is null && ClipNames.DateOf(Name) is null ? Name : Source;

    public string Title => CustomTitle ?? DefaultTitle;

    // A Cloud Copy Outlives The File Here
    public string DeleteText => CloudLink is null ? "Delete Clip" : "Remove From PC";

    // The Cloud Copy Is Current, So Discord Gets Its Link
    public bool SharesLink => CloudLink is not null && !IsCloudBehind;

    public string? CustomTitleFrom(string text)
    {
        // Empty Or The Shown Default Stores No Name
        var typed = text.Trim();
        return typed.Length == 0 || typed == DefaultTitle ? null : typed;
    }
}
