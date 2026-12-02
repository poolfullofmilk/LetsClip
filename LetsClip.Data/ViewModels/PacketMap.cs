namespace LetsClip.Data.ViewModels;

public sealed record PacketMap(
    double[] Times,
    long[] Sizes,
    int[] Keys,
    double AudioBytesPerSecond,
    double AudioPacketsPerSecond,
    // Each Part Track's Sound, In The Order Of Its Parts
    double[]? PartBytesPerSecond = null
);
