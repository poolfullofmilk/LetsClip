using System.Globalization;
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
    bool IsCut,
    string? CloudLink = null,
    bool IsCloudOnly = false,
    bool IsCloudBehind = false,
    bool SavedByVoice = false
)
{
    private const double PreviewSeconds = 10;

    public bool IsEdited => CustomTitle is not null || IsCut;

    public string? PreviewStart =>
        IsCut || Duration <= PreviewSeconds
            ? null
            : (Duration - PreviewSeconds).ToString(CultureInfo.InvariantCulture);

    public string Source => ClipNames.SourceOf(Game, Monitor);

    public string DefaultTitle =>
        CustomTitle is null && Game is null && ClipNames.DateOf(Name) is null ? Name : Source;

    public string Title => CustomTitle ?? DefaultTitle;

    public string DeleteText => CloudLink is null ? "Delete Clip" : "Remove From PC";

    public bool SharesLink => CloudLink is not null && !IsCloudBehind;

    public string? CustomTitleFrom(string text)
    {
        var typed = text.Trim();
        return typed.Length == 0 || typed == DefaultTitle ? null : typed;
    }
}
