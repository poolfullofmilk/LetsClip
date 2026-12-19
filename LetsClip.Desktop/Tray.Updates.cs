using System.ComponentModel;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using LetsShared.Desktop.Updates;

namespace LetsClip.Desktop;

public sealed partial class Tray
{
    public Task InstallUpdateAsync(
        ReleaseInfo release,
        IProgress<(long Received, long Total)>? progress
    )
    {
        if (_window.IsExiting)
        {
            return Task.CompletedTask;
        }

        _installProgress = progress ?? _installProgress;
        if (progress is not null)
        {
            _updatePressed.TrySetResult();
        }

        if (_installing is not { IsCompleted: false })
        {
            _installing = RunInstallAsync(release);
        }

        return _installing;
    }

    private async Task RunInstallAsync(ReleaseInfo release)
    {
        try
        {
            if (await Updater.CheckAsync() is { } latest && latest.Version > release.Version)
            {
                _shell.ReportUpdate(latest, offered: true);
                release = latest;
            }

            var progress = new Progress<(long Received, long Total)>(value =>
                _installProgress?.Report(value)
            );
            var path = await Task.Run(() => Updater.DownloadAsync(release, progress));

            while (
                !_window.IsExiting && (_installProgress is null ? !IsIdle : _window.IsPageWorking)
            )
            {
                if (_installProgress is null)
                {
                    await _updatePressed.Task.WaitAsync(s_idleCheckPeriod).ConfigureAwait(Waited);
                }
                else
                {
                    await Task.Delay(s_busyCheck);
                }
            }

            await StopForExitAsync("Stopped because LetsClip is updating");

            if (_window.IsExiting)
            {
                return;
            }

            _controller.UpdateSettings(settings => settings with { AttemptedUpdate = release.Tag });
            _controller.FlushSettings();
            try
            {
                await Updater.LaunchAsync(path, inTray: !_window.IsVisible);
            }
            catch
            {
                await _controller.ReleaseAsync(CaptureHolds.Exiting);
                throw;
            }

            await ExitAsync("Updating");
        }
        finally
        {
            _installProgress = null;
            _updatePressed = new();
        }
    }

    public void CheckNow()
    {
        _checkAsked.TrySetResult();
    }

    private async Task KeepUpdatedAsync()
    {
        var askedAt = DateTime.MinValue;
        while (!_window.IsExiting)
        {
            var isAsked = _checkAsked.Task.IsCompleted;
            if (isAsked)
            {
                _checkAsked = new();
                askedAt = DateTime.UtcNow;
            }

            var answered = false;
            try
            {
                var latest = await FindUpdateAsync();
                answered = latest is not null;
                if (isAsked)
                {
                    s_logger.Info(
                        $"Checked For Updates: Reason=Signal, Latest={latest?.Tag ?? "Unknown"}"
                    );
                }

                if (latest is { } release && release.Version > AppInfo.Version)
                {
                    await InstallWhenIdleAsync(release);
                }
            }
            catch (Exception exception)
            {
                s_logger.Warn($"Failed To Check For Updates: Error={exception.GetType().Name}");
            }

            await _checkAsked
                .Task.WaitAsync(
                    DateTime.UtcNow - askedAt < s_askedLimit ? s_askedCheckPeriod
                    : answered ? s_updateCheckPeriod
                    : s_updateRetryPeriod
                )
                .ConfigureAwait(Waited);
        }
    }

    private async Task FindChangesAsync()
    {
        var changes = await Updater.FindChangesAsync(_controller.Settings.SeenCommit);

        if (changes is null)
        {
            return;
        }

        _controller.UpdateSettings(settings => settings with { SeenCommit = Updater.App.Commit });
        if (changes is [_, ..])
        {
            _shell.ReportChanges(changes);
        }
    }

    private Task<ReleaseInfo?> FindUpdateAsync()
    {
        return _updateCheck is { IsCompleted: false } running
            ? running
            : _updateCheck = CheckForUpdateAsync();
    }

    private async Task<ReleaseInfo?> CheckForUpdateAsync()
    {
        var latest = await Updater.CheckAsync();
        if (latest is { } release && release.Version > AppInfo.Version)
        {
            _shell.ReportUpdate(release);
        }

        return latest;
    }

    private async Task InstallWhenIdleAsync(ReleaseInfo release)
    {
        var reason =
            !Updater.CanInstall ? "Not A Release Exe"
            : _controller.Settings.AttemptedUpdate == release.Tag ? "Did Not Start Before"
            : null;
        if (reason is not null)
        {
            if (_skippedUpdate != release.Tag)
            {
                s_logger.Info(
                    $"Skipped Installing An Update: Version={release.Tag}, Reason={reason}"
                );
            }

            _skippedUpdate = release.Tag;
            return;
        }

        while (!_window.IsExiting)
        {
            if (IsIdle)
            {
                s_logger.Info(
                    $"Began Installing An Update: Version={release.Tag}, HiddenFor={_window.HiddenFor?.TotalMinutes:0} min"
                );
                try
                {
                    await InstallUpdateAsync(release, null);
                }
                catch (Exception exception)
                    when (NetworkTrouble.IsPassing(exception, CancellationToken.None)
                        || exception is UnauthorizedAccessException or Win32Exception
                    )
                {
                    s_logger.Warn(
                        $"Failed To Update In The Background: Error={exception.GetType().Name}"
                    );
                }

                return;
            }

            await Task.Delay(s_idleCheckPeriod);
        }
    }

    private bool IsIdle =>
        _window.HiddenFor >= s_idleBeforeUpdate
        && !_window.IsPageWorking
        && !_controller.IsSaving
        && _controller.RecordingSince is null;
}
