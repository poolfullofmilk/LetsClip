using System.Text.Json.Serialization;
using LetsClip.Data.Helpers;

namespace LetsClip.Data.ViewModels;

public sealed record ClipMetadata(
    DateTimeOffset RecordedAt,
    double Duration,
    double? TrimStart,
    double? TrimEnd,
    long FileSize,
    DateTime FileWriteTimeUtc,
    int? FrameRate = null,
    string? Title = null,
    string? Game = null,
    int Width = 0,
    int Height = 0,
    int? Monitor = null,
    bool Cut = false,
    string? Export = null,
    CropBox? CropArea = null,
    bool Shrunk = false,
    string? Uploaded = null,
    string? CloudLink = null,
    string? WholeClip = null,
    DateTimeOffset? WholeClipRecycled = null,
    bool CloudBehind = false,
    SoundMix? Sound = null,
    bool NoVideo = false,
    double? GapStart = null,
    double? GapEnd = null,
    bool CloudRenamed = false
)
{
    // What A Copy Keeps, Synced Levels Kept In Range
    [JsonIgnore]
    public SoundMix Mix =>
        Sound is { } sound
            ? sound with
            {
                GameVolume = LevelOf(sound.GameVolume),
                MicrophoneVolume = LevelOf(sound.MicrophoneVolume),
                VoiceVolume = LevelOf(sound.VoiceVolume),
            }
            : new();

    private static double LevelOf(double level)
    {
        return double.IsFinite(level) ? Math.Clamp(Math.Round(level, 1), 0.1, 1) : 1;
    }

    public ClipMetadata WithPicks(SoundMix sound, bool video)
    {
        // As Recorded Keeps Nothing
        return this with { Sound = sound == new SoundMix() ? null : sound, NoVideo = !video };
    }

    [JsonIgnore]
    public CropBox? Box => CropArea?.Clamped();

    public ClipMetadata WithBox(CropBox? box)
    {
        return this with { CropArea = box };
    }

    public TrimRange RangeOf(double duration)
    {
        return this is { TrimStart: { } start, TrimEnd: { } end }
            ? TrimRange.Fit(start, end, duration, GapStart ?? 0, GapEnd ?? 0)
            : TrimRange.Whole(duration);
    }

    public ClipMetadata WithRange(TrimRange? range)
    {
        return this with
        {
            TrimStart = range?.Start,
            TrimEnd = range?.End,
            GapStart = range is { HasGap: true } from ? from.GapStart : null,
            GapEnd = range is { HasGap: true } to ? to.GapEnd : null,
        };
    }

    // As Recorded, The Editor's Trim, Crop And Sound Gone
    public ClipMetadata WithoutPicks()
    {
        return WithBox(null).WithRange(null) with { Sound = null, NoVideo = false };
    }

    // Named Or Cut, Unsaved Picks Never Count
    [JsonIgnore]
    public bool IsEdited => Title is not null || Cut;
}
