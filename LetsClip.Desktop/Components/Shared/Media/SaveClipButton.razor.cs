using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsShared.Desktop;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class SaveClipButton
{
    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(1);

    private bool _retrying;
    private Timer? _ticking;
    private MudMenu? _menu;

    private bool IsStarting { get; set; }

    private string ArrowText =>
        Controller.RecordingSince is null ? "Record Until Stopped" : "Stop and Save";

    private bool MenuOpens =>
        Controller.RecordingSince is not null || (Controller.IsRecording && !IsStarting);

    private async Task TryAgainAsync()
    {
        if (_retrying)
        {
            return;
        }

        _retrying = true;
        try
        {
            await Controller.StartAutomaticallyAsync();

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
        _ = InvokeAsync(() =>
        {
            if (System.Windows.Application.Current.MainWindow is not { IsActive: true })
            {
                return;
            }

            if (!Paths.IsInside(clip.Path, Controller.Library.Folder))
            {
                Snackbar.Add(
                    $"Saved in {Paths.Shown(Path.GetDirectoryName(clip.Path) ?? clip.Path)} because the clips folder is not available",
                    Severity.Warning
                );
                return;
            }

            Snackbar.Add(
                $"Saved a clip of {Formatter.FormatDuration(clip.Duration)}",
                Severity.Success
            );
        });
    }

    protected override void OnAfterRender(bool firstRender)
    {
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
        return _menu?.ToggleMenuAsync(EventArgs.Empty) ?? Task.CompletedTask;
    }

    private async Task RecordAsync()
    {
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);

        IsStarting = true;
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
            IsStarting = false;
        }
    }

    private async Task SaveAsync(Func<Task<SaveOutcome>> save)
    {
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);
        var outcome = await Task.Run(save);
        if (outcome.Message is { } error)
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
