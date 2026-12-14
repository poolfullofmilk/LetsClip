using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Common;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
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
    private Task<bool> SaveCutAsync(string path, TrimRange range, CropBox? crop)
    {
        // Lossless Is Instant, A Crop Or Cut Out Part Encodes
        var phase =
            crop is not null ? ExportRunner.CropPhase
            : range.HasGap ? ExportRunner.SelectionPhase
            : null;
        return SaveAsync(path, phase, (progress, token) =>
            ClipLibrary.CutAsync(path, range, crop, progress, token)
        );
    }

    private Task<bool> SaveSelectionAsync(ExportRequest request)
    {
        // Sound Or Picture Changed, Made Anew Into The Clip
        return SaveAsync(request.SourcePath, ExportRunner.SelectionPhase, (progress, token) =>
            ClipLibrary.SaveSelectionAsync(request, progress, token)
        );
    }

    private async Task<bool> SaveAsync(
        string path,
        string? phase,
        Func<IProgress<double>, CancellationToken, Task> save
    )
    {
        // Only The Clip Shown, An Encoding Shows Its Progress And Cancel
        if (path != _path)
        {
            return false;
        }

        using var cancel = new CancellationTokenSource();
        (_cutting, _saveCancel) = (true, cancel);
        _saving = phase is null ? null : new(phase, 0);
        var progress = new Progress<double>(fraction =>
        {
            _saving = _saving is null ? null : _saving with { Fraction = fraction };
            StateHasChanged();
        });
        StateHasChanged();
        try
        {
            return await ReplaceFileAsync(() => save(progress, cancel.Token));
        }
        finally
        {
            // Cleared Even When Its Reload Is Cancelled
            (_cutting, _saving, _saveCancel) = (false, null, null);
            StateHasChanged();
        }
    }

    private void CancelSave()
    {
        _saveCancel?.Cancel();
    }

    private async Task OfferUndoAsync(string saved)
    {
        // Undo While Its Clip Shows And The Bin Holds What It Replaced
        ForgetUndo();
        if (
            _beforeSave is var (path, before, savedAt)
            && path == _path
            && await Task.Run(() => ClipLibrary.CanUndoSave(path, savedAt))
            && path == _path
        )
        {
            _undo = Snackbar.AddUndo(saved, () =>
                InvokeAsync(() =>
                    ReplaceFileAsync(() => ClipLibrary.UndoSaveAsync(path, before, savedAt))
                )
            );
            return;
        }

        // Without An Undo It Is Still Said
        Snackbar.Add(saved, Severity.Success);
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
        // At Once, Its Undo Gives The Saved Cut Back
        if (_wholeClip is not { } wholeClip || await SettledPathAsync() is not { } path)
        {
            return;
        }

        _restoring = true;
        try
        {
            if (await ReplaceFileAsync(() => ClipLibrary.RestoreAsync(path, wholeClip)))
            {
                await OfferUndoAsync("Restored the whole clip");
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
    public async Task OnPlayerStalled()
    {
        // Streamed Too Slowly, A Copy Fetched Side By Side Plays Instead
        if (await CopyStreamAsync())
        {
            await LoadAsync(opening: false, play: !_paused || !_ready);
        }
    }

    private async Task<bool> CopyStreamAsync()
    {
        // Once At A Time, Only While A Cloud Clip Streams
        if (
            !_cloudOnly
            || _copying
            || _streamCopy is not null
            || _clip is not { CloudLink: { } link } clip
            || _path is not { } path
        )
        {
            return false;
        }

        _copying = true;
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
                && await Task.Run(() => CloudUpload.DownloadAsync(link, copy, clip.WrittenUtc))
                    is not null
            )
            {
                return false;
            }

            if (_closed || _path != path || !_cloudOnly || _swapping)
            {
                return false;
            }

            // The Picks Are Written First, The Clip Opens From The Copy
            SaveNow();
            _streamCopy = (path, DesktopShell.ThumbnailUrl(copy));
            return true;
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

            // Left Meanwhile, A Pressed Save Or Send Still Runs
            if (_closed || _path != path)
            {
                here = _closed && _path == path;
                return;
            }

            // What Was Picked While Streaming Stays Picked
            var (range, crop, cropping) = (_range, _crop, _cropping);
            var picked = range == TrimRange.Whole(Duration) ? (TrimRange?)null : range;
            ClipLibrary.UpdateMetadata(path, metadata => metadata.WithBox(crop).WithRange(picked));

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

    private async Task RenameAsync(string? title)
    {
        // Left Or Busy Since Typing, The Old Name Stays
        if (_clip is not { } clip || _closed || !CanRename)
        {
            return;
        }

        // The Player Lets Go, The Clip Opens Under Its Name
        (_swapping, _paused) = (true, true);
        SaveNow();
        await DetachAsync(holdFrame: true);
        _lifetime?.Cancel();
        var renamed = await Clips.RenameClipAsync(clip, title, Controller, Snackbar);

        // Left Meanwhile, Nothing Pulls The Editor Back Open
        if (renamed is not null && !_closed)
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
        if (_swapping || _path is not { } path)
        {
            return false;
        }

        // Pending Writes Land First, Then The Player Lets Go
        (_swapping, _paused) = (true, true);
        ForgetUndo();
        StateHasChanged();
        SaveNow();
        var before = ClipLibrary.MetadataOf(path);
        await DetachAsync(holdFrame: true);

        // Its Strip, Outline And Listing Stop Reading The File
        _lifetime?.Cancel();
        var replaced = false;
        try
        {
            await Task.Run(replace);
            replaced = true;

            // Its Own Path, Another Clip May Show By Now
            _beforeSave = before is null ? null : (path, before, DateTimeOffset.Now);
            Clips.Replaced(path);
        }
        catch (OperationCanceledException)
        {
            // Cancelled In Its Progress, The Clip Stays As It Was
            s_logger.Info($"Cancelled Saving A Clip: Clip={Path.GetFileName(path)}");
        }
        catch (Exception exception)
            when (exception
                    is ExportException
                        or IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or TimeoutException
                        or Win32Exception
            )
        {
            // Its Own Sentence, Else Locked Or Worth Another Try
            s_logger.Warn(
                $"Failed To Replace A Clip: Clip={Path.GetFileName(path)}, Error={exception.GetType().Name}{(exception is ExportException ? $", Reason={exception.Message}" : "")}"
            );
            Snackbar.Add(
                exception switch
                {
                    ExportException => exception.Message,
                    IOException or UnauthorizedAccessException =>
                        "The clip could not be changed, it may be in use",
                    _ => "The clip could not be changed, try again",
                },
                Severity.Warning
            );
        }

        // Left Meanwhile, The File Is Replaced And Nothing Reloads
        if (!_closed)
        {
            try
            {
                await LoadAsync(opening: false);
            }
            catch (OperationCanceledException)
            {
                // Left While It Reloaded, What Follows The Save Still Runs
            }
        }

        return replaced;
    }
    #endregion
}
