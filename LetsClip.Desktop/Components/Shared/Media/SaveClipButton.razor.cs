using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsShared.Desktop;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class SaveClipButton
{
    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1);

    private bool _retrying;
    private Timer? _ticking;
    private MudMenu? _menu;

    // A Record Press Waiting For Capture To Start
    private bool _starting;

    // While Recording, A Record Can Start Or Stop
    private bool MenuOpens() =>
        Controller.RecordingSince is not null || (Controller.IsRecording && !_starting);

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

            // Failed Again, The Press Says So
            if (Controller.ShowsError)
            {
                Snackbar.Add(
                    Controller.Recorder.Status.Message ?? "Recording still could not start",
                    Severity.Warning
                );
            }
        }
        finally
        {
            _retrying = false;
        }
    }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Shell.HotkeyChanged += Redraw;
        Controller.Recorder.ClipSaved += OnSaved;
    }

    private void OnSaved(ClipInfo clip)
    {
        // Said Here While The Window Is In Front
        _ = InvokeAsync(() =>
        {
            if (System.Windows.Application.Current.MainWindow is not { IsActive: true })
            {
                return;
            }

            // The Clips Folder Gone, Saved Where The Clips Show
            if (!Paths.IsInside(clip.Path, Controller.Library.Folder))
            {
                Snackbar.Add(
                    $"Saved in {FilePaths.ShownPath(Path.GetDirectoryName(clip.Path) ?? clip.Path)} because the clips folder is not available",
                    Severity.Warning
                );
                return;
            }

            Snackbar.Add(
                $"Saved a {Formatter.FormatDuration(clip.Duration)} clip",
                Severity.Success
            );
        });
    }

    protected override void OnAfterRender(bool firstRender)
    {
        // Labels Count Up Only While The Replay Fills Or Record Runs
        var ticks = Controller.IsFilling || Controller.RecordingSince is not null;
        if (ticks == _ticking is not null)
        {
            return;
        }

        _ticking?.Dispose();
        _ticking = ticks ? new Timer(_ => Redraw(), null, s_tick, s_tick) : null;
    }

    private Task ToggleMenuAsync()
    {
        // A MudBlazor Button Keeps Its Press From The Activator
        return _menu?.ToggleMenuAsync(EventArgs.Empty) ?? Task.CompletedTask;
    }

    private async Task RecordAsync()
    {
        // The Menu Closes First, A Start Under Way Is Waited Out
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);

        // Drawn Now, Blazor Redraws Only At A Handler's First Wait
        _starting = true;
        StateHasChanged();
        try
        {
            if (!await Controller.StartRecordingAsync())
            {
                Snackbar.Add("Nothing is being recorded right now", Severity.Warning);
            }
        }
        finally
        {
            _starting = false;
        }
    }

    private async Task SaveAsync(Func<Task<SaveOutcome>> save)
    {
        // The Hotkey's Own Save Or Stop, Off The Page's Thread
        var outcome = await Task.Run(save);
        if (outcome.Error is { } error)
        {
            SaveChime.Play(Controller, failed: true);
            Snackbar.Add(error, Severity.Warning);
        }
    }

    protected override void OnDispose()
    {
        Shell.HotkeyChanged -= Redraw;
        Controller.Recorder.ClipSaved -= OnSaved;
        _ticking?.Dispose();
    }
}
