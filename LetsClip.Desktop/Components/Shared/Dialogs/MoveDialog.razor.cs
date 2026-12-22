using LetsClip.Data.Helpers;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public partial class MoveDialog
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Parameter]
    public required string To { get; set; }

    private long _done;
    private long _total;
    private int _percent;

    private string MovedText =>
        _total > 0 ? $"{Formatter.FormatSize(_done)} of {Formatter.FormatSize(_total)}" : "";

    public static async Task<(int Moved, int Failed)?> MoveAsync(
        IDialogService dialogService,
        string to
    )
    {
        var dialog = await dialogService.ShowAsync<MoveDialog>(
            null,
            new DialogParameters<MoveDialog> { { move => move.To, to } },
            new DialogOptions
            {
                MaxWidth = MaxWidth.ExtraSmall,
                FullWidth = true,
                BackdropClick = false,
                CloseOnEscapeKey = false,
                CloseOnNavigation = false,
            }
        );
        return await dialog.Result is { Canceled: false, Data: ValueTuple<int, int> result }
            ? result
            : null;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        var progress = new Progress<(long Moved, long Total)>(Report);
        try
        {
            var result = await Task.Run(() =>
                Controller.MoveClipsAsync(Controller.Settings.ClipsDirectory, To, progress)
            );
            MudDialog.Close(DialogResult.Ok(result));
        }
        catch (Exception exception)
        {
            s_logger.Warn($"Failed To Move The Clips: Error={exception.GetType().Name}");
            MudDialog.Cancel();
        }
    }

    private void Report((long Done, long Total) progress)
    {
        var (done, total) = progress;
        var percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
        if (
            (total, percent) == (_total, _percent)
            && Formatter.FormatSize(done) == Formatter.FormatSize(_done)
        )
        {
            return;
        }

        (_done, _total, _percent) = (done, total, percent);
        StateHasChanged();
    }
}
