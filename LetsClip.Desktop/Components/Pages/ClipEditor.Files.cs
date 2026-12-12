using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace LetsClip.Desktop.Components.Pages;

public partial class ClipEditor
{
    private async Task<string?> SettledPathAsync()
    {
        // Streamed From The Cloud, Its File Comes Back First
        return await BringBackAsync() && !_swapping ? _path : null;
    }

    #region Cuts And Restore
    private async Task<bool> SaveCutAsync(string path, TrimRange range, CropBox? crop)
    {
        // Cut And Crop, The Whole Clip To The Bin
        if (path != _path)
        {
            return false;
        }

        _cutting = true;

        // A Crop Encodes Anew, Its Progress Shown Meanwhile
        _saving = crop is null ? null : new(ExportRunner.CropPhase, 0);
        var progress = new Progress<double>(fraction =>
        {
            _saving = _saving is null ? null : new(ExportRunner.CropPhase, fraction);
            StateHasChanged();
        });
        StateHasChanged();
        try
        {
            return await ReplaceFileAsync(() =>
                ClipLibrary.CutAsync(path, range, crop, progress, CancellationToken.None)
            );
        }
        finally
        {
            // Cleared Even When Its Reload Is Cancelled
            (_cutting, _saving) = (false, null);
            StateHasChanged();
        }
    }

    private async Task<bool> SaveSelectionAsync(ExportRequest request)
    {
        // Sound Or Picture Changed, Made Anew Into The Clip
        if (request.SourcePath != _path)
        {
            return false;
        }

        _cutting = true;
        _saving = new(ExportRunner.SelectionPhase, 0);
        var progress = new Progress<ExportProgress>(report =>
        {
            _saving = _saving is null ? null : new(ExportRunner.SelectionPhase, report.Fraction);
            StateHasChanged();
        });
        StateHasChanged();
        try
        {
            return await ReplaceFileAsync(() =>
                ClipLibrary.SaveSelectionAsync(request, progress, CancellationToken.None)
            );
        }
        finally
        {
            // Cleared Even When Its Reload Is Cancelled
            (_cutting, _saving) = (false, null);
            StateHasChanged();
        }
    }

    private void OfferUndo(string saved)
    {
        // The Save's Own Undo, Gone Once The Clip Changes Again
        ForgetUndo();
        if (_path is not { } path || _beforeSave is not var (before, savedAt))
        {
            return;
        }

        _undo = Snackbar.Add(saved, Severity.Success, options =>
        {
            // A Button Alone Would Keep It Open Until Pressed
            options.RequireInteraction = false;
            options.Action = "Undo";
            options.ActionVariant = Variant.Text;
            options.OnClick = _ =>
                InvokeAsync(() =>
                    ReplaceFileAsync(() => ClipLibrary.UndoSaveAsync(path, before, savedAt))
                );
        });
    }

    private void ForgetUndo()
    {
        if (_undo is { } shown)
        {
            _undo = null;
            Snackbar.Remove(shown);
        }
    }

    private async Task RestoreOriginalAsync()
    {
        // Asked First, Every Saved Cut Goes To The Bin
        if (
            _wholeClip is not { } wholeClip
            || !await ConfirmDialog.AskAsync(
                DialogService,
                "Restore Original",
                "The whole clip comes back from the Recycle Bin as it was recorded",
                removes: true
            )
            || await SettledPathAsync() is not { } path
        )
        {
            return;
        }

        _restoring = true;
        try
        {
            if (await ReplaceFileAsync(() => ClipLibrary.RestoreAsync(path, wholeClip)))
            {
                Snackbar.Add("Restored the whole clip", Severity.Success);
            }
        }
        finally
        {
            // Cleared Even When Its Reload Is Cancelled
            _restoring = false;
        }
    }

    private async Task RemoveCloudAsync()
    {
        // Gone From The Cloud, The Clip Stays Here
        if (
            _clip is { CloudLink: not null } clip
            && _path is { } path
            && await CloudAccount.RemoveClipAsync(
                DialogService,
                Snackbar,
                Controller,
                clip with
                {
                    Path = path,
                }
            )
        )
        {
            // Only In The Cloud, It Is Gone Now
            if (_cloudOnly)
            {
                Back();
                return;
            }

            _clip = clip with { CloudLink = null };
        }
    }

    [JSInvokable]
    public void OnPlayerStalled()
    {
        // Streamed Too Slowly, A Copy Fetched Side By Side Plays Instead
        if (
            _cloudOnly
            && !_copying
            && _streamCopy is null
            && _clip is { CloudLink: { } link } clip
            && _path is { } path
        )
        {
            _copying = true;
            _ = CopyStreamAsync(link, path, clip.WrittenUtc);
        }
    }

    private async Task CopyStreamAsync(string link, string path, DateTime written)
    {
        try
        {
            // One Copy Kept, The Last Cloud Clip That Stalled
            var copy = StreamCopyOf(link);
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            foreach (
                var old in Directory.EnumerateFiles(AppInfo.ThumbnailsDirectory, "cloud-*.mp4")
            )
            {
                if (old != copy)
                {
                    ClipLibrary.TryDelete(old);
                }
            }

            if (
                !File.Exists(copy)
                && await Task.Run(() => CloudUpload.DownloadAsync(link, copy, written)) is not null
            )
            {
                return;
            }

            if (_closed || _path != path || !_cloudOnly || _swapping)
            {
                return;
            }

            // The Picks Are Written First, The Clip Opens From The Copy
            SaveNow();
            _streamCopy = (path, DesktopShell.ThumbnailUrl(copy));
            await LoadAsync(opening: false, play: !_paused || !_ready);
        }
        finally
        {
            _copying = false;
        }
    }

    private static string StreamCopyOf(string link)
    {
        return Path.Combine(AppInfo.ThumbnailsDirectory, $"cloud-{FilePaths.KeyOf(link)}.mp4");
    }

    private async Task DownloadAsync()
    {
        // Same Fetch As A Save, With The Card's Message
        _downloading = true;
        try
        {
            await BringBackAsync(quiet: false);
        }
        finally
        {
            _downloading = false;
        }
    }

    private Task<bool> BringBackAsync(bool quiet = true)
    {
        // A Save Or Copy Needs The File Here, Fetched Once
        if (!_cloudOnly || _clip is not { } clip || _path is not { } path)
        {
            return Task.FromResult(!_cloudOnly);
        }

        if (_bringing is not { } bringing || bringing.Path != path)
        {
            // Named Before It Runs, So A Fetch Never Starts Twice
            var done = new TaskCompletionSource<bool>();
            _bringing = bringing = (path, done.Task);
            _ = FetchAsync(clip, path, done, quiet);
            StateHasChanged();
        }

        return bringing.Task;
    }

    private async Task FetchAsync(
        ClipInfo clip,
        string path,
        TaskCompletionSource<bool> done,
        bool quiet
    )
    {
        var here = false;
        try
        {
            if (!await CloudAccount.DownloadAsync(Snackbar, clip, quiet))
            {
                return;
            }

            // A Held Handle Is Let Go Before The Swap
            for (var waited = 0; _dragging && waited < 300; waited++)
            {
                await Task.Delay(100);
            }

            if (_closed || _path != path)
            {
                return;
            }

            // What Was Picked While Streaming Stays Picked
            var (range, crop, cropping) = (_range, _crop, _cropping);
            var whole = range == TrimRange.Whole(_duration);
            ClipLibrary.UpdateMetadata(path, metadata =>
                metadata.WithBox(crop) with
                {
                    TrimStart = whole ? null : range.Start,
                    TrimEnd = whole ? null : range.End,
                }
            );

            if (_cloudOnly && !_swapping)
            {
                await LoadAsync(opening: false);
            }

            for (var waited = 0; (_swapping || _cloudOnly) && waited < 100; waited++)
            {
                await Task.Delay(100);
            }

            here = !_closed && _path == path && !_cloudOnly && !_swapping;
            if (here)
            {
                // A Shown Crop Box Outlives The Swap
                if (cropping && !_cropping)
                {
                    (_cropping, _placeCrop) = (true, true);
                }

                StateHasChanged();
            }
        }
        finally
        {
            // Done Either Way, The Next Cloud View Fetches Anew
            if (_bringing?.Path == path)
            {
                _bringing = null;
                StateHasChanged();
            }

            done.SetResult(here);
        }
    }

    private async Task RenameAsync()
    {
        // Asked Like The Card's, Empty Gives The Default Back
        if (
            _clip is not { } clip
            || !CanRename
            || await RenameDialog.AskAsync(DialogService, clip) is not { } typed
        )
        {
            return;
        }

        // Left Or Busy Since It Asked, The Old Name Stays
        var title = clip.CustomTitleFrom(typed);
        if (_closed || !CanRename || title == clip.CustomTitle)
        {
            return;
        }

        // The Player Lets Go, The Clip Opens Under Its Name
        (_swapping, _paused) = (true, true);
        SaveNow();
        await DetachAsync(holdFrame: true);
        _lifetime?.Cancel();
        var renamed = await Clips.RenameClipAsync(clip, title, Controller, Snackbar);
        if (renamed is not null)
        {
            _loadedName = Path.GetFileName(renamed);
            NavigationManager.NavigateTo(Clips.EditorOf(renamed), replace: true);
        }

        if (!_closed)
        {
            await LoadAsync(opening: false);
        }
    }

    private async Task<bool> ReplaceFileAsync(Func<Task> replace)
    {
        // One At A Time, Nothing May Reattach Meanwhile
        if (_swapping)
        {
            return false;
        }

        // Pending Writes Land First, Then The Player Lets Go
        (_swapping, _paused) = (true, true);
        ForgetUndo();
        StateHasChanged();
        SaveNow();
        var before = _path is { } current ? ClipLibrary.MetadataOf(current) : null;
        await DetachAsync(holdFrame: true);

        // Its Strip, Outline And Listing Stop Reading The File
        _lifetime?.Cancel();
        var replaced = false;
        try
        {
            await Task.Run(replace);
            replaced = true;
            _beforeSave = before is null ? null : (before, DateTimeOffset.Now);
            if (_path is { } changed)
            {
                Clips.Replaced(changed);
            }
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or TimeoutException
                        or Win32Exception
                        or ExportException
            )
        {
            s_logger.Warn(
                $"Failed To Replace A Clip: Clip={_loadedName}, Error={exception.GetType().Name}"
            );
            Snackbar.Add("The clip could not be changed, it may be in use", Severity.Warning);
        }

        // Left Meanwhile, The File Is Replaced And Nothing Reloads
        if (!_closed)
        {
            await LoadAsync(opening: false);
        }

        return replaced;
    }
    #endregion
}
