using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Pages;

public partial class ClipEditor
{
    #region Title
    private void TypeTitle(string text)
    {
        // Shown At Once, The File Takes It When Used
        _titleText = text;
        if (_clip is { } clip)
        {
            _clip = clip with { CustomTitle = clip.CustomTitleFrom(text) };
        }
    }

    private void LeaveTitle()
    {
        // Trimmed Like It Will Be Kept, Nothing Locks Meanwhile
        _titleText = _clip?.CustomTitle ?? "";
    }

    private bool IsRenaming => _clip is { } clip && clip.CustomTitle != _savedTitle;

    private async Task<string?> SettledPathAsync()
    {
        // A Typed Name Reaches The File Before Anything Uses It
        if (IsRenaming && _clip is { } clip && _path is { } path)
        {
            await ReplaceFileAsync(() => ClipLibrary.RenameAsync(path, clip.CustomTitle));

            // The Renamed Clip Shows In Its View Transition, Then Acts
            for (var waited = 0; _swapping && waited < 50; waited++)
            {
                await Task.Delay(100);
            }
        }

        return _swapping ? null : _path;
    }

    private void RenameLeftClip()
    {
        // A Name Typed Here Lands Once The Clip Is Left
        if (IsRenaming && _clip is { } clip && _path is { } path)
        {
            _ = Task.Run(() => RenameAfterLeavingAsync(path, clip.CustomTitle));
        }
    }

    private async Task TitleKeyAsync(KeyboardEventArgs key)
    {
        // Enter Or Escape Ends Typing Like Leaving The Field
        if (key.Key is "Enter" or "Escape" && _titleField is { } field)
        {
            await field.BlurAsync();
        }
    }
    #endregion

    #region Cuts And Restore
    private Task<bool> CutHereAsync(TrimRange range, CropBox? crop)
    {
        // An Export That Ended Here Cuts Through The Player
        return _path is { } path ? SaveCutAsync(path, range, crop) : Task.FromResult(false);
    }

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
        var cut = await ReplaceFileAsync(async () =>
        {
            await ClipLibrary.CutAsync(path, range, crop, progress, CancellationToken.None);
            return path;
        });
        (_cutting, _saving) = (false, null);
        StateHasChanged();
        if (cut)
        {
            var saved =
                crop is null ? "the cut"
                : range.CutsShort(_media?.Duration ?? 0) ? "the cut and crop"
                : "the crop";
            Snackbar.Add($"Saved {saved}", Severity.Success);
        }

        return cut;
    }

    private async Task RestoreOriginalAsync()
    {
        // Asked First, Every Saved Cut Goes To The Bin
        if (
            _wholeClip is not { } wholeClip
            || !await YesNoDialog.ConfirmAsync(
                DialogService,
                "Restore Original",
                "The whole clip comes back from the Recycle Bin as it was recorded"
            )
            || await SettledPathAsync() is not { } path
        )
        {
            return;
        }

        _restoring = true;
        var restored = await ReplaceFileAsync(async () =>
        {
            await ClipLibrary.RestoreAsync(path, wholeClip);
            return path;
        });
        _restoring = false;
        if (restored)
        {
            Snackbar.Add("Restored the whole clip", Severity.Success);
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

    private void CopyCloudLink()
    {
        if (_clip?.CloudLink is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
        }
    }

    private async Task DownloadAsync()
    {
        // Back On The PC, It Opens As A File Again
        if (_clip is { } clip && await CloudAccount.DownloadAsync(Snackbar, clip))
        {
            await LoadAsync(opening: false);
        }
    }

    private async Task<bool> ReplaceFileAsync(Func<Task<string>> replace)
    {
        // One At A Time, Nothing May Reattach Meanwhile
        if (_swapping)
        {
            return false;
        }

        // Pending Writes Land First, Then The Player Lets Go
        (_swapping, _paused) = (true, true);
        SaveNow();
        await DetachAsync(holdFrame: true);

        // Its Strip, Outline And Listing Stop Reading The File
        _lifetime?.Cancel();
        var replaced = false;
        MediaInfo? known = null;
        try
        {
            var replacedPath = await Task.Run(replace);
            replaced = true;
            if (_path is { } changed)
            {
                Clips.Replaced(changed);
            }

            // A Rename Opens Under Its New Name, Read Before
            if (Path.GetFileName(replacedPath) is var name && name != _loadedName)
            {
                _loadedName = name;
                known = _media is { Packets: not null } ? _media : null;
                NavigationManager.NavigateTo(Clips.EditorOf(replacedPath), replace: true);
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
            s_logger.Warn($"Failed To Replace {_loadedName} {exception.GetType().Name}");
            Snackbar.Add("The clip could not be changed, it may be in use", Severity.Warning);
        }

        // Left Meanwhile, The File Is Replaced And Nothing Reloads
        if (!_closed)
        {
            await LoadAsync(opening: false, known);
        }

        return replaced;
    }
    #endregion
}
