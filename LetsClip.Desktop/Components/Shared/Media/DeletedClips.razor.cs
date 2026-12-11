using System.Diagnostics;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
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

    // A Double Click's Second Lands On The Next Row
    private static readonly TimeSpan s_doubleClick = TimeSpan.FromMilliseconds(600);

    private bool _open;
    private bool _listing;
    private long _restoredAt;

    // Read When Opened, A Restored Clip Leaves The List
    private IReadOnlyList<DeletedClip>? _deleted;
    private DeletedClip? _restoring;

    private bool RestoreAllDisabled => _deleted is not { Count: > 0 } || _restoring is not null;

    private async Task OpenAsync()
    {
        // A Clip Waiting On Undo Goes To The Bin Now
        Snackbar.Clear();
        _listing = true;
        await Clips.FinishDeletesAsync();

        // The Bin Is Read Off The Window's Thread, Then Shown
        var folder = Controller.Settings.ClipsDirectory;
        _deleted = await Task.Run(() => ClipLibrary.DeletedFrom(folder));
        (_listing, _open) = (false, true);
    }

    private void Close()
    {
        _open = false;
    }

    private async Task RestoreAllAsync()
    {
        // Many Clips Coming Back At Once Ask First
        var clips = _deleted ?? [];
        if (
            clips.Count < 2
            || await ConfirmDialog.AskAsync(
                DialogService,
                "Restore All",
                $"{clips.Count} clips come back to the clips folder"
            )
        )
        {
            await RestoreAsync(clips);
        }
    }

    private async Task RestoreAsync(IReadOnlyList<DeletedClip> clips)
    {
        if (Stopwatch.GetElapsedTime(_restoredAt) < s_doubleClick)
        {
            return;
        }

        // One At A Time, The Watcher Brings Cards Back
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
                Snackbar.Add("The clip could not be restored, it may be in use", Severity.Warning);
                break;
            }
        }

        _restoring = null;
        _restoredAt = Stopwatch.GetTimestamp();
    }

    private void OpenRecycleBin()
    {
        // Everything Else Waits In Windows' Own Bin
        _open = false;
        Explorer.Open("shell:RecycleBinFolder");
    }
}
