using LetsClip.Data.Enums;
using LetsClip.Data.ViewModels;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class CaptureNotice
{
    private CaptureStatus Status => Controller.Recorder.Status;

    private string? Text =>
        Controller.ShowsError ? Status.Message
        : Status.State is CaptureState.Recording ? Status.Warning
        : null;
}
