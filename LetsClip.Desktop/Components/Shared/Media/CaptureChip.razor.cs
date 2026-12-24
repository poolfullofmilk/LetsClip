using System.Globalization;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Services.Media;
using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class CaptureChip
{
    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    private bool IsError => Controller.ShowsError;

    private bool IsRecordingFine => Controller.IsRecording && !IsError;

    private static readonly TimeSpan s_stillPeriod = TimeSpan.FromSeconds(2);
    private string? _still;
    private Timer? _stillTimer;
    private bool _making;

    private bool ShowsStill => Fix is null && IsRecordingFine && Controller.SaveSeconds >= 1;

    private string StillStyle =>
        Controller.Recorder.FrameSize is var (width, height) && width > 0 && height > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"--still-aspect:{width / (double)height:0.####}"
            )
            : "--still-aspect:1.7778";

    private string Icon =>
        IsError ? Icons.Material.Rounded.Error
        : Controller.IsRecording ? Icons.Material.Rounded.FiberManualRecord
        : Icons.Material.Rounded.RadioButtonUnchecked;

    private Color IconColor => IsError || Controller.IsRecording ? Color.Error : Color.Default;

    private Color ChipColor => IsError ? Color.Error : Color.Default;

    private (string Text, Action Open)? Fix =>
        IsError
            ? Controller.Recorder.Status.Fix switch
            {
                CaptureFix.Display => ("Open Display Settings", () =>
                    Explorer.Open("ms-settings:display")
                ),
                CaptureFix.Storage => ("Open Storage Settings", () =>
                    Explorer.Open("ms-settings:storagesense")
                ),

                CaptureFix.Monitor => ("Pick Another Monitor", () =>
                    NavigationManager.NavigateTo(Settings.Route)
                ),
                _ => null,
            }
        : Controller.Settings.GamesOnly && !Controller.IsRecording && !Controller.IsOnlySaving
            ? ("Edit Games and Apps", () => _ = GamesDialog.ShowAsync(DialogService))
        : null;

    private EventCallback<MouseEventArgs> OpenFix =>
        Fix is { } fix ? EventCallback.Factory.Create<MouseEventArgs>(this, fix.Open) : default;

    private string? ChipClass =>
        Fix is not null ? "action-chip"
        : IsRecordingFine ? "recording"
        : null;

    private async Task ShowTipAsync(bool open)
    {
        _stillTimer?.Dispose();
        _stillTimer = null;
        if (!open || !ShowsStill)
        {
            return;
        }

        _stillTimer = new Timer(
            _ => _ = InvokeAsync(MakeStillAsync),
            null,
            s_stillPeriod,
            s_stillPeriod
        );
        await MakeStillAsync();
    }

    private async Task MakeStillAsync()
    {
        if (
            _making
            || _stillTimer is null
            || System.Windows.Application.Current.MainWindow is not { IsVisible: true }
        )
        {
            return;
        }

        _making = true;
        var target = Path.Combine(AppInfo.ThumbnailsDirectory, $"still-{Guid.NewGuid():N}.jpg");
        try
        {
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            if (await Task.Run(() => Controller.Recorder.StillAsync(target)))
            {
                var shown = _still;
                _still = target;
                StateHasChanged();
                ClipLibrary.TryDelete(shown);
            }
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or TimeoutException) { }
        finally
        {
            _making = false;
        }
    }

    protected override void OnDispose()
    {
        _stillTimer?.Dispose();
        ClipLibrary.TryDelete(_still);
    }
}
