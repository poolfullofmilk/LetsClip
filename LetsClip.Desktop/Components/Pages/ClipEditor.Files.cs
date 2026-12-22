using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Media;
using LetsShared.Look.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace LetsClip.Desktop.Components.Pages;

public partial class ClipEditor
{
    private async Task<string?> SettledPathAsync()
    {
        var opened = _panelKey;
        await Waiting.WhileAsync(() => _naming || Renaming, TimeSpan.FromSeconds(30));
        return await BringBackAsync() && !_swapping && opened == _panelKey ? _path : null;
    }

    #region Cuts And Restore
    private Task<bool> SaveCutAsync(string path, TrimRange range, CropBox? crop)
    {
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
        if (path != _path)
        {
            return false;
        }

        using var cancel = new CancellationTokenSource();
        (_cutting, _saveCancel) = (true, cancel);
        _saving = phase is null ? null : new(phase, 0);
        var progress = new Progress<double>(fraction =>
        {
            if (_saveCancel == cancel && _saving is { } saving)
            {
                _saving = saving with { Fraction = fraction };
                StateHasChanged();
            }
        });
        StateHasChanged();
        try
        {
            return await ReplaceFileAsync(() => save(progress, cancel.Token));
        }
        finally
        {
            if (_saveCancel == cancel)
            {
                (_cutting, _saving, _saveCancel) = (false, null, null);
                StateHasChanged();
            }
        }
    }

    private async Task OfferUndoAsync(string saved)
    {
        ForgetUndo();
        if (
            _beforeSave is var (path, before, savedAt)
            && path == _path
            && await Task.Run(() => ClipLibrary.CanUndoSave(path, savedAt))
            && path == _path
        )
        {
            s_undo = Snackbar.AddUndo(
                saved,
                () =>
                    InvokeAsync(() =>
                        ReplaceFileAsync(() => ClipLibrary.UndoSaveAsync(path, before, savedAt))
                    ),
                path
            );
            return;
        }

        Snackbar.Add(saved, Severity.Success);
    }

    private void ForgetUndo()
    {
        if (s_undo is { } shown)
        {
            s_undo = null;
            Snackbar.Remove(shown);
        }
    }

    private async Task RestoreOriginalAsync()
    {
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
            _restoring = false;
        }
    }

    private async Task RemoveCloudAsync()
    {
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
            if (IsStreamed)
            {
                Back();
                return;
            }

            RefreshLink();
        }
    }

    [JSInvokable]
    public Task OnPlayerStalled()
    {
        return CopyStreamAsync(stalled: true);
    }

    private async Task CopyStreamAsync(bool stalled)
    {
        if (
            !IsStreamed
            || _copying
            || _clip is not { CloudLink: { } link }
            || _path is not { } path
            || _streamCopy?.Path == path
        )
        {
            return;
        }

        _copying = true;
        try
        {
            if (await StreamCopies.FetchAsync(link, stalled) is not { } url)
            {
                return;
            }

            await Waiting.WhileAsync(() => _dragging, TimeSpan.FromSeconds(30));
            if (_closed || _path != path || !IsStreamed || _swapping)
            {
                return;
            }

            SaveNow();
            _streamCopy = (path, url);
        }
        finally
        {
            _copying = false;
        }

        await LoadAsync(opening: false);
    }

    private async Task DownloadAsync()
    {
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
        if (!IsStreamed || _clip is not { } clip || _path is not { } path)
        {
            return Task.FromResult(!IsStreamed);
        }

        if (_bringing is not { } bringing || bringing.Path != path)
        {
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

            await Waiting.WhileAsync(() => _dragging, TimeSpan.FromSeconds(30));
            if (_closed || _path != path)
            {
                here = _closed && _path == path;
                return;
            }

            var (range, crop, cropping) = (_range, _crop, _cropping);
            var picked = range == TrimRange.Whole(Duration) ? (TrimRange?)null : range;
            ClipLibrary.UpdateMetadata(path, metadata => metadata.WithBox(crop).WithRange(picked));

            if (IsStreamed && !_swapping)
            {
                await LoadAsync(opening: false);
            }

            await Waiting.WhileAsync(() => _swapping || IsStreamed, TimeSpan.FromSeconds(10));
            here = !_closed && _path == path && !IsStreamed && !_swapping;
            if (here)
            {
                if (cropping && !_cropping)
                {
                    (_cropping, _placeCrop) = (true, true);
                }

                StateHasChanged();
            }
        }
        finally
        {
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
        if (_clip is not { } clip || _closed || !CanRename)
        {
            return;
        }

        var opened = _panelKey;
        (_naming, _clip) = (true, clip with { CustomTitle = title });
        await JavaScript.CallAsync("letsClip.released");
        await Waiting.WhileAsync(() => _swapping, TimeSpan.FromSeconds(30));
        if (opened == _panelKey)
        {
            (_naming, _swapping, _paused) = (true, true, true);
            SaveNow();
            _lifetime?.Cancel();
            await DetachAsync(holdFrame: true);
        }

        var renamed = await Clips.RenameClipAsync(clip, title, Controller, Snackbar);
        await Task.WhenAll(_questions.Select(question => question.Result));
        if (opened != _panelKey)
        {
            return;
        }

        if (_closed)
        {
            (_path, _swapping, _naming) = (renamed ?? _path, false, false);
            return;
        }

        if (renamed is not null)
        {
            _loadedName = Path.GetFileName(renamed);
            NavigationManager.NavigateTo(Clips.EditorOf(renamed), replace: true);
        }

        await LoadAsync(opening: false);
    }

    private async Task<bool> ReplaceFileAsync(Func<Task> replace)
    {
        if ((_swapping && !_closed) || _path is not { } path || !Clips.StartSaving(path))
        {
            return false;
        }

        s_replacing++;
        try
        {
            return await ReplaceFileAsync(path, replace);
        }
        finally
        {
            s_replacing--;
        }
    }

    private async Task<bool> ReplaceFileAsync(string path, Func<Task> replace)
    {
        (_swapping, _paused) = (true, true);
        ForgetUndo();
        StateHasChanged();
        var replaced = false;
        try
        {
            SaveNow();
            var before = ClipLibrary.MetadataOf(path);
            await DetachAsync(holdFrame: true);

            _lifetime?.Cancel();
            await Task.Run(replace);
            replaced = true;

            _beforeSave = before is null ? null : (path, before, DateTimeOffset.Now);
            Clips.Replaced(path);
        }
        catch (OperationCanceledException)
        {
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
            s_logger.Warn(
                $"Failed To Replace A Clip: Clip={Path.GetFileName(path)}, Error={exception.GetType().Name}{(exception is ExportException ? $", Reason={exception.Message}" : "")}"
            );
            Snackbar.Add(
                exception switch
                {
                    ExportException => exception.Message,
                    IOException or UnauthorizedAccessException =>
                        "The clip could not be changed and may be in use",
                    _ => "The clip could not be changed this time",
                },
                Severity.Warning
            );
        }
        finally
        {
            Clips.EndSaving(path);
        }

        if (_closed)
        {
            _swapping = false;
        }
        else if (_loadedName == Path.GetFileName(path))
        {
            _saving = null;
            StateHasChanged();
            try
            {
                await LoadAsync(opening: false, waits: true);
            }
            catch (OperationCanceledException) { }
        }

        return replaced;
    }
    #endregion
}
