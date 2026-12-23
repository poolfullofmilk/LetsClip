using LetsClip.Data.Helpers;

namespace LetsClip.Data.ViewModels;

public sealed record MediaInfo(
    double Duration,
    string? VideoCodec,
    string? PixelFormat,
    int Width,
    int Height,
    double FrameRate,
    string? AudioCodec,
    PacketMap? Packets,
    int AudioTrackCount = 0,
    string[]? Stems = null
)
{
    public bool HasVideo => VideoCodec is not null;

    public bool HasAudio => AudioCodec is not null;

    public IReadOnlyList<string> Parts => Stems ?? [];

    public bool HasSeparateTracks => Parts.Count > 0;

    private const double QuietBytesPerSecond = 750;

    public IReadOnlyList<string> HeardParts =>
        Packets?.PartBytesPerSecond is { } rates
        && rates.Length == Parts.Count
        && Parts.Where((_, index) => rates[index] >= QuietBytesPerSecond).ToList()
            is { Count: > 0 } heard
            ? heard
            : Parts;

    public bool IsGameSilent =>
        HasSeparateTracks
            ? TrackOf(AudioTracks.Game) is { } track
                && Packets?.PartBytesPerSecond?.ElementAtOrDefault(track - 1) < QuietBytesPerSecond
            : Packets?.AudioBytesPerSecond < QuietBytesPerSecond;

    public int? TrackOf(string stem)
    {
        var index = Array.IndexOf(Stems ?? [], stem);
        return index < 0 ? null : index + 1;
    }
}
