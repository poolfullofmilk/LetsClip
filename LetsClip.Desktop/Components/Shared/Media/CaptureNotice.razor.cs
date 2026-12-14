using LetsClip.Data.Enums;
using LetsClip.Data.ViewModels;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class CaptureNotice
{
    private CaptureStatus Status => Controller.Recorder.Status;

    // One Alert At Most, The Most Pressing First
    private (Severity Severity, string Text)? Alert =>
        Controller.ShowsError && Status.Message is { } error ? (Severity.Error, error)
        : Status is { State: CaptureState.Recording, Warning: { } warning }
            ? (Severity.Warning, warning)
        : null;
}
