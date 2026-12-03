using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class SaveClipButton : IDisposable
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1);

    private bool _retrying;
    private Timer? _filling;

    private CaptureStatus Status => Controller.Recorder.Status;

    private async Task TryAgainAsync()
    {
        // A Start Waits On Its Encoder Test
        if (_retrying)
        {
            return;
        }

        _retrying = true;
        try
        {
            await Controller.StartAutomaticallyAsync();
        }
        finally
        {
            _retrying = false;
        }
    }

    protected override void OnInitialized()
    {
        Controller.Recorder.StatusChanged += OnChanged;
        Controller.Changed += OnChanged;
        Shell.HotkeyChanged += OnChanged;
        Controller.Recorder.ClipSaved += OnSaved;
    }

    private void OnSaved(ClipInfo clip)
    {
        // Said Here While The Window Is In Front
        _ = InvokeAsync(() =>
        {
            if (System.Windows.Application.Current.MainWindow is { IsActive: true })
            {
                Snackbar.Add(
                    $"Saved a {Formatter.FormatDuration(clip.Duration)} clip",
                    Severity.Success
                );
            }
        });
    }

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    protected override void OnAfterRender(bool firstRender)
    {
        // The Label Counts Up Only While The Replay Fills
        var filling = Controller.IsFilling;
        if (filling == _filling is not null)
        {
            return;
        }

        _filling?.Dispose();
        _filling = filling ? new Timer(_ => OnChanged(), null, s_tick, s_tick) : null;
    }

    private async Task SaveAsync()
    {
        // The Same Save As The Hotkey, Off The Page's Thread
        var outcome = await Task.Run(Controller.SaveAsync);
        if (outcome.Error is { } error)
        {
            Snackbar.Add(error, Severity.Warning);
        }
    }

    public void Dispose()
    {
        Controller.Recorder.StatusChanged -= OnChanged;
        Controller.Changed -= OnChanged;
        Shell.HotkeyChanged -= OnChanged;
        Controller.Recorder.ClipSaved -= OnSaved;
        _filling?.Dispose();
        GC.SuppressFinalize(this);
    }
}
