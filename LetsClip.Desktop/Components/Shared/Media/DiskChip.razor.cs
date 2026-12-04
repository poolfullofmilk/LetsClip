using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class DiskChip : IDisposable
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    private bool _isAlmostFull;

    protected override void OnInitialized()
    {
        Controller.Recorder.ClipSaved += OnClipSaved;
        Controller.Changed += Measure;
        Measure();
    }

    private void OnClipSaved(ClipInfo clip)
    {
        Measure();
    }

    public static bool IsAlmostFull(long freeBytes, long replayBytes)
    {
        // Room For Fewer Than Three Replays, At Least A Gigabyte
        return freeBytes < Math.Max(ReplayRecorder.StopFreeBytes, 3 * replayBytes);
    }

    private void Measure()
    {
        // One Drive Read Off The Page's Thread
        var folder = Controller.Settings.ClipsDirectory;
        var replayBytes = Controller.ReplayBytes(Controller.Settings.ReplaySeconds);
        _ = Task.Run(() =>
        {
            var isAlmostFull =
                ClipSaver.FreeBytes(folder) is { } free && IsAlmostFull(free, replayBytes);
            if (isAlmostFull != _isAlmostFull)
            {
                _isAlmostFull = isAlmostFull;
                _ = InvokeAsync(StateHasChanged);
            }
        });
    }

    private void OpenSettings()
    {
        // Disk Space And Shrink Clips Sit There
        Navigation.NavigateTo(Settings.SavingRoute);
    }

    public void Dispose()
    {
        Controller.Recorder.ClipSaved -= OnClipSaved;
        Controller.Changed -= Measure;
        GC.SuppressFinalize(this);
    }
}
