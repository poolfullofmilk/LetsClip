using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using LetsShared.Desktop.Interop;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class DeletedClips
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Parameter]
    public bool Empty { get; set; }

    [Parameter]
    public EventCallback OnChange { get; set; }

    private bool _open;
    private bool _listing;

    private IReadOnlyList<DeletedClip>? _deleted;
    private DeletedClip? _restoring;

    private bool AllDisabled => _deleted is not { Count: > 0 } || IsBusy();

    private bool IsBusy()
    {
        return _listing || _restoring is not null;
    }

    private async Task OpenAsync()
    {
        _listing = true;
        await Clips.FinishDeletesAsync(Snackbar);

        var folder = Controller.Library.ShownFolder;
        _deleted = await Task.Run(() => ClipLibrary.DeletedFrom(folder));
        (_listing, _open) = (false, true);
    }

    private async Task RestoreAllAsync()
    {
        var clips = _deleted ?? [];
        if (
            clips.Count < 2
            || await ConfirmDialog.AskAsync(
                DialogService,
                "Restore All",
                $"{clips.Count} clips come back to the clips folder",
                enterIsYes: true
            )
        )
        {
            await RestoreAsync(clips);
        }
    }

    private async Task RestoreAsync(IReadOnlyList<DeletedClip> clips)
    {
        var failed = 0;
        foreach (var clip in clips.ToList())
        {
            _restoring = clip;
            StateHasChanged();
            try
            {
                await Task.Run(() => ClipLibrary.Restore(clip));
                _deleted = [.. (_deleted ?? []).Where(shown => shown != clip)];
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }

        if (failed > 0)
        {
            Snackbar.Add(
                $"{(clips.Count == 1 ? "The clip" : $"{failed} of {clips.Count} clips")} could not be restored and may be in use",
                Severity.Warning
            );
            var folder = Controller.Library.ShownFolder;
            _deleted = await Task.Run(() => ClipLibrary.DeletedFrom(folder));
        }

        _restoring = null;
        await OnChange.InvokeAsync();
    }

    private async Task ClearAsync()
    {
        var clips = _deleted ?? [];
        if (
            !await ConfirmDialog.AskAsync(
                DialogService,
                "Clear Deleted Clips",
                $"{(clips.Count == 1 ? "1 deleted clip is" : $"{clips.Count} deleted clips are")} removed from the Recycle Bin for good, with {(clips.Count == 1 ? "its original" : "their originals")} and every deleted copy",
                removes: true
            )
        )
        {
            return;
        }

        _listing = true;
        var folder = Controller.Library.ShownFolder;
        (var cleared, _deleted) = await Task.Run(() =>
            (ClipLibrary.ClearDeleted(folder, clips), ClipLibrary.DeletedFrom(folder))
        );
        _listing = false;
        if (!cleared)
        {
            Snackbar.Add("Some clips could not be cleared and may be in use", Severity.Warning);
        }

        await OnChange.InvokeAsync();
    }

    private void OpenRecycleBin()
    {
        _open = false;
        Explorer.Open("shell:RecycleBinFolder");
    }
}
