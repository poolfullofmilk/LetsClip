using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public partial class DisconnectDialog : IDisposable
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Parameter]
    public required IReadOnlyList<ClipInfo> Clips { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private Download? _running;
    private bool _closed;

    private string Question
    {
        get
        {
            var size = Formatter.FormatSize(Clips.Sum(clip => clip.SizeBytes));
            return Clips.Count == 1
                ? $"1 clip is only in the cloud ({size}). It stays there and is hidden here until you connect again, or download it first to keep it on this PC"
                : $"{Clips.Count} clips are only in the cloud ({size}). They stay there and are hidden here until you connect again, or download them first to keep them on this PC";
        }
    }

    public static async Task<bool> AskAsync(
        IDialogService dialogService,
        CaptureController controller
    )
    {
        // Nothing Would Hide, So Nothing Is Asked
        var clips = await OnlyThereAsync(controller);
        if (clips.Count == 0)
        {
            return true;
        }

        var dialog = await dialogService.ShowAsync<DisconnectDialog>(
            null,
            new DialogParameters<DisconnectDialog> { { asked => asked.Clips, clips } },
            new DialogOptions
            {
                MaxWidth = MaxWidth.ExtraSmall,
                FullWidth = true,
                BackdropClick = false,
            }
        );
        return await dialog.Result is { Canceled: false };
    }

    private static async Task<List<ClipInfo>> OnlyThereAsync(CaptureController controller)
    {
        // Just Uploaded, Its File Is Still Leaving
        var clips = await Task.Run(() => controller.Library.ListAsync(CancellationToken.None));
        return
        [
            .. clips.Where(clip =>
                clip.IsCloudOnly
                || (clip.CloudLink is not null && Pages.Clips.IsDeleting(clip.Path))
            ),
        ];
    }

    private async Task DownloadAsync()
    {
        // One By One, Asked Again For Uploads Landing Meanwhile
        for (var clips = Clips; clips.Count > 0; clips = await OnlyThereAsync(Controller))
        {
            foreach (var (index, clip) in clips.Index())
            {
                _running = new Download(clip.Title, index + 1, clips.Count);
                StateHasChanged();

                // Failed It Says Why, And The Cloud Stays Connected
                if (!await CloudAccount.DownloadAsync(Snackbar, clip, quiet: true) && !_closed)
                {
                    MudDialog.Cancel();
                }

                if (_closed)
                {
                    return;
                }
            }
        }

        Close();
    }

    private void Close()
    {
        MudDialog.Close(DialogResult.Ok(true));
    }

    public void Dispose()
    {
        _closed = true;
        GC.SuppressFinalize(this);
    }

    private sealed record Download(string Title, int Index, int Count);
}
