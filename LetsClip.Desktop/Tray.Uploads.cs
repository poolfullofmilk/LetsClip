using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Services.Media;

namespace LetsClip.Desktop;

public sealed partial class Tray
{
    private static readonly TimeSpan s_uploadCheckPeriod = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_uploadRetryPeriod = TimeSpan.FromHours(1);

    private readonly Dictionary<string, DateTime> _unsent =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private async Task KeepUploadedAsync()
    {
        while (!_window.IsExiting)
        {
            await Task.Delay(s_uploadCheckPeriod);
            try
            {
                await UploadDueAsync();
            }
            catch (Exception exception)
            {
                s_logger.Warn(
                    $"Failed To Upload In The Background: Error={exception.GetType().Name}"
                );
            }
        }
    }

    private async Task UploadDueAsync()
    {
        if (_controller.Settings.CloudToken is null || IsPlaying)
        {
            return;
        }

        var folder = _controller.Library.Folder;
        foreach (var path in await Task.Run(() => ClipLibrary.DueIn(folder)))
        {
            if (
                _controller.Settings.CloudToken is not { } token
                || _controller.Exports.IsBusy
                || IsNeeded(path)
                || DateTime.UtcNow - _unsent.GetValueOrDefault(path) < s_uploadRetryPeriod
                || ClipLibrary.MetadataOf(path) is not { } stored
                || !ClipLibrary.IsDue(stored)
            )
            {
                continue;
            }

            s_logger.Info($"Began An Upload By Itself: Clip={Path.GetFileName(path)}");
            var isStopped = false;
            var uploading = _controller.Exports.UploadAsync(
                path,
                stored.Duration,
                new CloudSend(token, null, ByItself: true)
            );
            while (!uploading.IsCompleted)
            {
                await Waiting.AtMostAsync(uploading, s_busyCheck);
                if (
                    !uploading.IsCompleted
                    && !isStopped
                    && (IsNeeded(path) || _controller.Exports.Waiting.Count > 0)
                )
                {
                    isStopped = true;
                    _controller.Exports.Cancel(path);
                }
            }

            if (ClipLibrary.MetadataOf(path) is { CloudLink: not null })
            {
                Clips.DeleteNow(path, null);
            }
            else if (!isStopped)
            {
                _unsent[path] = DateTime.UtcNow;
            }
        }
    }

    private bool IsPlaying => _controller.Games.GameName is { } game && !_controller.IsApp(game);

    private bool IsNeeded(string path)
    {
        return IsPlaying
            || _window.IsExiting
            || _installProgress is not null
            || _controller.Library.IsMoving
            || ClipEditor.OpenPath == path
            || Clips.IsDeleting(path);
    }
}
