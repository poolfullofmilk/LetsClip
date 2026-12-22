namespace LetsClip.Data.ViewModels;

public readonly record struct ExportShape(
    double Seconds,
    double FrameRate,
    bool HasAudio,
    bool HasVideo = true
);
