namespace LetsClip.Services.Capture;

public sealed record SavedSpan(
    IAsyncEnumerable<Segment> Video,
    IAsyncEnumerable<Segment>? Audio,
    IReadOnlyList<string> Stems,
    int FrameRate,
    double VideoShift,
    double AudioShift,
    Func<double> Length,
    long Bytes,
    bool StartsHeld
);
