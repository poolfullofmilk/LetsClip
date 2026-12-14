using LetsClip.Data.Helpers;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public partial class MoveDialog
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Parameter]
    public required string From { get; set; }

    [Parameter]
    public required string To { get; set; }

    // Bytes So Far, Zero Total While No Length Is Known
    private long _done;
    private long _total;
    private int _percent;

    // Nothing Reads Until The First Bytes Move
    private string MovedText =>
        _done == 0 ? ""
        : _total > 0 ? $"{Formatter.FormatSize(_done)} of {Formatter.FormatSize(_total)}"
        : Formatter.FormatSize(_done);

    public static async Task<(int Moved, int Failed)?> MoveAsync(
        IDialogService dialogService,
        string from,
        string to
    )
    {
        // Open Until Every File Moved, Nothing Closes It Halfway
        var dialog = await dialogService.ShowAsync<MoveDialog>(
            null,
            new DialogParameters<MoveDialog>
            {
                { move => move.From, from },
                { move => move.To, to },
            },
            new DialogOptions
            {
                MaxWidth = MaxWidth.ExtraSmall,
                FullWidth = true,
                BackdropClick = false,
                CloseOnEscapeKey = false,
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

        // Off The Page Thread, The Bar Follows Each Piece
        var progress = new Progress<(long Moved, long Total)>(Report);
        try
        {
            var result = await Task.Run(() => ClipLibrary.MoveAllAsync(From, To, progress));
            MudDialog.Close(DialogResult.Ok(result));
        }
        catch (Exception exception)
        {
            // An Unforeseen Failure Never Leaves The Dialog Open
            s_logger.Warn($"Failed To Move The Clips: Error={exception.GetType().Name}");
            MudDialog.Cancel();
        }
    }

    private void Report((long Done, long Total) progress)
    {
        // Redraws Once Per Percent, Not Per Chunk
        var (done, total) = progress;
        var percent = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
        var moved = total != _total || (total > 0 ? percent != _percent : done - _done >= 1048576);
        if (!moved)
        {
            return;
        }

        (_done, _total, _percent) = (done, total, percent);
        StateHasChanged();
    }
}
