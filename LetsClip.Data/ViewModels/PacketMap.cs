using LetsClip.Data.Helpers;

namespace LetsClip.Data.ViewModels;

public sealed record PacketMap(
    double[] Times,
    long[] Sizes,
    int[] Keys,
    double AudioBytesPerSecond,
    double AudioPacketsPerSecond,
    // Each Part Track's Sound, In The Order Of Its Parts
    double[]? PartBytesPerSecond = null
)
{
    public double ShownSince(double time)
    {
        // When The Frame On Screen Then Began
        var index = Array.FindLastIndex(Times, began => began <= time + TrimRange.Tolerance);
        return index < 0 ? time : Times[index];
    }
}
