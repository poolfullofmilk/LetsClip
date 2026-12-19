using LetsClip.Data.Helpers;

namespace LetsClip.Data.ViewModels;

public sealed record PacketMap(
    double[] Times,
    long[] Sizes,
    int[] Keys,
    double AudioBytesPerSecond,
    double AudioPacketsPerSecond,
    double[]? PartBytesPerSecond = null
)
{
    public double ShownSince(double time)
    {
        var index = Array.FindLastIndex(Times, began => began <= time + TrimRange.Tolerance);
        return index < 0 ? time : Times[index];
    }
}
