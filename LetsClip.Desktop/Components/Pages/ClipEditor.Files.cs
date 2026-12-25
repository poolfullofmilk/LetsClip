using System.ComponentModel;
using System.Diagnostics;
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
        return await BringBackAsync() && (_closed || !_swapping) && opened == _panelKey
            ? _path
            : null;
    }

    private Task<ClipMetadata?> SaveCutAsync(string path, TrimRange range, CropBox? crop)
    {
        return SaveAsync(path, crop, (progress, token) =>
            ClipLibrary.CutAsync(path, range, crop, progress, token)
        );
    }

    private Task<ClipMetadata?> SaveSelectionAsync(ExportRequest request)
    {
        return SaveAsync(request.SourcePath, request.Crop, (progress, token) =>
            ClipLibrary.SaveSelectionAsync(request, progress, token)
        );
    }

    private async Task<ClipMetadata?> SaveAsync(
        string path,
        CropBox? crop,
        Func<IProgress<double>, CancellationToken, Task> save
    )
    {
        if (path != _path)
        {
            return null;
        }

        using var cancel = new CancellationTokenSource();
        (_cutting, _saveCancel) = (true, cancel);
        var phase = crop is null ? ExportRunner.SelectionPhase : ExportRunner.CropPhase;
        var started = Stopwatch.GetTimestamp();
        var progress = new Progress<double>(fraction =>
        {
            if (
                _saveCancel == cancel
                && Clips.IsSaving(path)
                && Stopwatch.GetElapsedTime(started) >= s_quickSave
            )
            {
                _saving = new(phase, fraction);
                StateHasChanged();
            }
        });
        StateHasChanged();
        try
        {
            return await ReplaceFileAsync(path, () => save(progress, cancel.Token));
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

    private async Task OfferUndoAsync(ExportPanel.SavedChange saved)
    {
        if (!await ShowUndoAsync(saved))
        {
            Snackbar.Add(saved.Text, Severity.Success);
        }
    }

    private async Task<bool> ShowUndoAsync(ExportPanel.SavedChange saved)
    {
        ForgetUndo();
        if (!await Task.Run(() => ClipLibrary.CanUndoSave(saved.Path, saved.Before)))
        {
            return false;
        }

        s_undo = Snackbar.AddUndo(
            saved.Text,
            () => InvokeAsync(() => UndoAsync(saved)),
            saved.Path
        );
        return true;
    }

    private async Task UndoAsync(ExportPanel.SavedChange saved)
    {
        if (
            await ReplaceFileAsync(saved.Path, () =>
                ClipLibrary.UndoSaveAsync(saved.Path, saved.Before)
            )
            is null
        )
        {
            await ShowUndoAsync(saved);
        }
    }

    private void ForgetUndo()
    {
        if (s_undo is { } shown)
        {
            s_undo = null;
            Snackbar.Remove(shown);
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
            here = _path == path;
            if (_closed || !here)
            {
                return;
            }

            var (range, crop, cropping) = (_range, _crop, _cropping);
            var picked = range == TrimRange.Whole(Duration) ? (TrimRange?)null : range;
            ClipLibrary.UpdateMetadata(path, metadata => metadata.WithBox(crop).WithRange(picked));

            if (IsStreamed && !_swapping)
            {
                await LoadAsync(opening: false);
            }

            await Waiting.WhileAsync(
                () => !_closed && (_swapping || IsStreamed),
                TimeSpan.FromSeconds(10)
            );
            if (_closed)
            {
                return;
            }

            here = _path == path && !IsStreamed && !_swapping;
            if (here)
            {
                _cropping |= cropping;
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

    private async Task<ClipMetadata?> ReplaceFileAsync(string path, Func<Task> replace)
    {
        if ((_swapping && !_closed) || !Clips.KeepHere(path) || !Clips.StartSaving(path))
        {
            return null;
        }

        Snackbar.RemoveByKey(path);
        s_replacing++;
        try
        {
            return await ReplaceHeldFileAsync(path, replace);
        }
        finally
        {
            s_replacing--;
        }
    }

    private async Task<ClipMetadata?> ReplaceHeldFileAsync(string path, Func<Task> replace)
    {
        ForgetUndo();
        ClipMetadata? before = null;
        try
        {
            SaveNow();
            var stored = ClipLibrary.MetadataOf(path);
            if (path == _path)
            {
                (_swapping, _paused) = (true, true);
                StateHasChanged();
                await DetachAsync(holdFrame: true);
                _lifetime?.Cancel();
            }

            await Task.Run(replace);
            before = stored;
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
            var problem = exception switch
            {
                ExportException => exception.Message,
                IOException or UnauthorizedAccessException =>
                    "The clip could not be changed and may be in use",
                _ => "The clip could not be changed this time",
            };
            Snackbar.Add(problem, Severity.Warning);
            Shell.Announce("Clip Not Changed", problem, true);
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

        return before;
    }
}
