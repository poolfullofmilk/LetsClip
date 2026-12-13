using System.Diagnostics;

namespace LetsClip.Data.Helpers;

public readonly record struct TrimRange(
    double Start,
    double End,
    double GapStart = 0,
    double GapEnd = 0
)
{
    // One Start Or End Arrow Step, Also The Shortest Selection
    public const double Step = 0.1;

    // Points Sit On Frame Starts, FFmpeg Seeks This Much Earlier
    private const double EdgeMargin = 0.001;
    private const double Tolerance = 0.0005;

    static TrimRange()
    {
        Debug.Assert(SelfTestPasses());
    }

    // One Part Cut Out Between Start And End
    public bool HasGap => GapEnd > GapStart;

    public double Gap => HasGap ? GapEnd - GapStart : 0;

    // What Is Kept, Without The Part Cut Out
    public double Length => End - Start - Gap;

    // Where A Frame Stops Counting, As FFmpeg Seeks It
    public double SeekEnd => SeekStart + (End - Start);

    public double SeekStart => Math.Max(0, Start - EdgeMargin);

    public bool IsValidFor(double duration)
    {
        // Start Before End Inside The Clip, One Step Or All
        return double.IsFinite(Start)
            && double.IsFinite(End)
            && duration > 0
            && Start >= 0
            && End <= duration + Tolerance
            && End - Start >= Math.Min(Step, duration) - Tolerance
            && (!HasGap || GapFits);
    }

    // A Step Cut Out, And One Kept On Either Side
    private bool GapFits =>
        Gap >= Step - Tolerance
        && GapStart >= Start + Step - Tolerance
        && GapEnd <= End - Step + Tolerance;

    public bool Shows(double time)
    {
        // Points Sit On Frame Starts, Half A Millisecond Absorbs Rounding
        return !HasGap || time < GapStart - Tolerance || time >= GapEnd - Tolerance;
    }

    public TrimRange WithoutGap()
    {
        return new TrimRange(Start, End);
    }

    public bool CutsShort(double duration)
    {
        // Shorter Than The Clip By More Than Half A Step
        return Length < duration - (Step / 2);
    }

    public static TrimRange Whole(double duration)
    {
        return new TrimRange(0, Math.Max(0, duration));
    }

    public static TrimRange Fit(
        double start,
        double end,
        double duration,
        double gapStart = 0,
        double gapEnd = 0
    )
    {
        // Ranges From Metadata Land Inside The Real File
        var length = Math.Max(0, duration);
        var range = new TrimRange(
            Math.Clamp(start, 0, length),
            Math.Clamp(end, 0, length),
            gapStart,
            gapEnd
        );
        return range.HasGap && range.IsValidFor(length) ? range
            : range.WithoutGap().IsValidFor(length) ? range.WithoutGap()
            : Whole(length);
    }

    private static bool SelfTestPasses()
    {
        var range = new TrimRange(2, 10);
        return range.IsValidFor(10)
            && !range.IsValidFor(9.9)
            && !new TrimRange(5, 5).IsValidFor(10)
            && !new TrimRange(-0.1, 5).IsValidFor(10)
            && !new TrimRange(double.NaN, 5).IsValidFor(10)
            && range.CutsShort(10)
            && !Whole(10).CutsShort(10)
            && !new TrimRange(0, 9.96).CutsShort(10)
            && Fit(4, 3, 10) == Whole(10)
            && Fit(1, 30, 10) == new TrimRange(1, 10)
            && Whole(0.05).IsValidFor(0.05)
            && !new TrimRange(0, 0.04).IsValidFor(0.05)
            && new TrimRange(3, 5).SeekStart == 2.999
            && Whole(5).SeekStart == 0
            // Four Of Eight Seconds Cut Out, Both Sides Kept
            && Fit(2, 10, 10, 4, 8) is { HasGap: true, Length: 4, Gap: 4 } gapped
            && gapped.CutsShort(10)
            && gapped.Shows(3.9)
            && !gapped.Shows(4)
            && !gapped.Shows(7.9)
            && gapped.Shows(8)
            && Fit(2, 10, 10, 2, 8) == range
            && Fit(2, 10, 10, 8, 10) == range
            && Fit(2, 10, 10, double.NaN, 8) == range;
    }
}
