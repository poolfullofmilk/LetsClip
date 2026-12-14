using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

// What Lasts And Only The Person Can Fix, Left Of Save
public partial class ProblemChips
{
    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    // Settings Read The Drive, The Chip Reads It Again
    private static Action? s_remeasure;

    private bool _isAlmostFull;

    public static bool IsAlmostFull(long freeBytes, long replayBytes)
    {
        // Room For Fewer Than Three Replays, At Least A Gigabyte
        return freeBytes < Math.Max(ReplayRecorder.StopFreeBytes, 3 * replayBytes);
    }

    public static void Remeasure()
    {
        s_remeasure?.Invoke();
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Shell.HotkeyChanged += Redraw;
        Controller.Recorder.ClipSaved += OnClipSaved;
        Controller.Changed += Measure;
        Controller.Library.Changed += Redraw;
        s_remeasure += Measure;

        // Space Freed While Hidden Shows Once The Window Does
        if (System.Windows.Application.Current.MainWindow is { } window)
        {
            window.IsVisibleChanged += OnVisibleChanged;
        }

        Measure();
    }

    private void OnClipSaved(ClipInfo clip)
    {
        Measure();
    }

    private void OnVisibleChanged(
        object sender,
        System.Windows.DependencyPropertyChangedEventArgs shown
    )
    {
        if (shown.NewValue is true)
        {
            Measure();
        }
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
                Redraw();
            }
        });
    }

    protected override void OnDispose()
    {
        Shell.HotkeyChanged -= Redraw;
        Controller.Recorder.ClipSaved -= OnClipSaved;
        Controller.Changed -= Measure;
        Controller.Library.Changed -= Redraw;
        s_remeasure -= Measure;
        if (System.Windows.Application.Current.MainWindow is { } window)
        {
            window.IsVisibleChanged -= OnVisibleChanged;
        }
    }
}
