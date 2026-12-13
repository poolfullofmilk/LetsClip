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

    // Game, Microphone Or Voice Chat Apart, Each Beside The Mix
    public IReadOnlyList<string> Parts => Stems ?? [];

    public bool HasSeparateTracks => Parts.Count > 0;

    // Silent AAC Spends About 290 Bytes A Second
    private const double QuietBytesPerSecond = 750;

    // Parts That Hold Sound, A Silent Voice Chat Left Out
    public IReadOnlyList<string> HeardParts =>
        Packets?.PartBytesPerSecond is { } rates
        && rates.Length == Parts.Count
        && Parts.Where((_, index) => rates[index] >= QuietBytesPerSecond).ToList()
            is { Count: > 0 } heard
            ? heard
            : Parts;

    public bool IsSilent(string stem)
    {
        // A Part Alone, Or The One Track There Is
        return HasSeparateTracks
            ? TrackOf(stem) is { } track
                && Packets?.PartBytesPerSecond?.ElementAtOrDefault(track - 1) < QuietBytesPerSecond
            : Packets?.AudioBytesPerSecond < QuietBytesPerSecond;
    }

    public int? TrackOf(string stem)
    {
        // The Mix Plays First, Each Part Follows In Its Order
        var index = Parts.ToList().IndexOf(stem);
        return index < 0 ? null : index + 1;
    }
}
