using System.ComponentModel;
using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Games;
using LetsClip.Services.Media;
using LetsShared.Desktop;

namespace LetsClip.Desktop;

public sealed partial class Tray
{
    private async Task SaveFromHotkeyAsync()
    {
        var front =
            _controller.Settings.GamesOnly && _controller.Games.GameName is null
                ? GameWatcher.ForegroundApp()
                : null;

        var outcome = await Task.Run(_controller.SaveAsync);
        if (outcome.Error is not { } error)
        {
            return;
        }

        var found = front is not null && await FindsAsync(front);
        await _window.Dispatcher.InvokeAsync(() =>
        {
            var wait = SaveChime.Play(_controller, failed: true);
            void Say(string why) => Notify("Clip Not Saved", why, isProblem: true, wait: wait);
            if (found)
            {
                Say($"{front!.Name} was just found and is recorded from now on");
            }
            else if (front is not { } app || _controller.Games.GameName is not null)
            {
                Say(error);
            }
            else if (GameWatcher.MayBeGame(app) && !IsListed(app) && FillingMonitor() is not null)
            {
                s_logger.Info($"Added An App: App={app.Name}, Reason=Filled A Monitor On A Press");
                _controller.SetRecorded([app], true);
                Say($"{app.Name} is recorded from now on");
            }
            else if (EntryOf(app) is { } listed)
            {
                Say(listed.IsRemoved ? $"{app.Name} is switched off in Games and Apps" : error);
            }
            else
            {
                Say($"Add {app.Name} in Games and Apps to record it");
            }
        });
    }

    private async Task<bool> FindsAsync(AddedGame app)
    {
        if (IsListed(app))
        {
            return false;
        }

        await _controller.ScanGamesAsync(app.Path);
        return IsListed(app);
    }

    private bool IsListed(AddedGame app)
    {
        return EntryOf(app) is not null;
    }

    private GameEntry? EntryOf(AddedGame app)
    {
        return _controller
            .GameList()
            .FirstOrDefault(game => game.Key.Equals(app.Key, StringComparison.OrdinalIgnoreCase));
    }

    private async Task OfferUnknownAppsAsync()
    {
        var (watched, since) = (default(nint), 0L);
        var (scanned, offered) = (default(nint), default(nint));
        while (!_window.IsExiting)
        {
            await Task.Delay(s_offerCheck);
            _shell.RetryHotkey();
            var window = GameWatcher.ForegroundWindow();
            var waiting =
                _controller.Settings.GamesOnly
                && !_controller.IsRecording
                && !_controller.ShowsError
                && MonitorCatalog.FilledBy(_controller.Monitors, window) is not null;
            if (!waiting || window != watched)
            {
                (watched, since) = (waiting ? window : 0, Stopwatch.GetTimestamp());
                continue;
            }

            var offers = Stopwatch.GetElapsedTime(since) >= s_offerAfter;
            if (window == (offers ? offered : scanned))
            {
                continue;
            }

            (scanned, offered) = (window, offers ? window : offered);
            try
            {
                if (
                    GameWatcher.ForegroundApp() is { } app
                    && !IsListed(app)
                    && _controller.Settings.OfferedApps?.Contains(
                        app.Key,
                        StringComparer.OrdinalIgnoreCase
                    ) != true
                    && GameWatcher.MayBeGame(app)
                    && !await FindsAsync(app)
                    && offers
                )
                {
                    Offer(app);
                }
            }
            catch (Exception exception)
            {
                s_logger.Warn($"Failed To Offer An App: Error={exception.GetType().Name}");
            }
        }
    }

    private void Offer(AddedGame app)
    {
        _controller.UpdateSettings(settings =>
            settings with
            {
                OfferedApps = [.. settings.OfferedApps ?? [], app.Key],
            }
        );
        s_logger.Info(
            $"Offered To Record An App: App={app.Name}, Reason=Filled A Monitor For 2 Minutes"
        );
        var pressAdds = _shell.HotkeyProblem is null && !_controller.CanSave;
        Notify(
            $"{app.Name} is Not Recorded",
            pressAdds
                ? $"Press {_shell.HotkeyText} to record it from now on"
                : "Add it in Games and Apps"
        );
    }

    private MonitorInfo? FillingMonitor()
    {
        return MonitorCatalog.FilledBy(_controller.Monitors, GameWatcher.ForegroundWindow());
    }

    private Task Notify(
        string title,
        string? detail,
        bool isProblem = false,
        bool isLong = false,
        TimeSpan wait = default
    )
    {
        var monitors = _controller.Monitors;
        var recorded = _controller.Recorder.Options ?? (_controller.CanSave ? _lastRecorded : null);

        if (
            (
                (
                    recorded is null
                        ? null
                        : MonitorCatalog.PartHolding(monitors, recorded.GameWindow)
                            ?? MonitorCatalog.Find(monitors, recorded.Monitor.DevicePath)
                )
                ?? FillingMonitor()
                ?? MonitorCatalog.UnderPointer(monitors)
                ?? monitors.FirstOrDefault(monitor => monitor.IsPrimary)
                ?? (monitors.Count > 0 ? monitors[0] : null)
            )
            is not { } monitor
        )
        {
            return Task.CompletedTask;
        }

        return OverlayNotice.Show(
            monitor,
            title,
            detail,
            isProblem,
            isLong || isProblem,
            hideFromCapture: _controller.Recorder.Options is { GameWindow: 0 },
            wait
        );
    }

    private bool SaysSaves => _controller.Settings.Notifications && !_window.IsActive;

    private void NotifySaving()
    {
        var wait = SaveChime.Play(_controller);
        if (SaysSaves)
        {
            Notify("Saving Clip", _controller.Games.GameName, isLong: true, wait: wait);
        }
    }

    private void NotifySaved(ClipInfo clip)
    {
        _ = WarnIfBrokenAsync(clip);

        var folder = Path.GetDirectoryName(clip.Path);
        if (!Paths.AreSame(folder, _controller.Library.Folder) && !_window.IsActive)
        {
            Notify(
                $"Clip Saved in {FilePaths.ShownPath(folder!)}",
                "The clips folder is not available",
                isProblem: true
            );
        }
        else if (SaysSaves)
        {
            Notify("Clip Saved", $"{clip.Source}, {Formatter.FormatDuration(clip.Duration)}");
        }
    }

    private void NotifyPassedOver(string recorded, string waiting)
    {
        if (_controller.Settings.Notifications && _controller.IsRecording)
        {
            Notify(
                $"Recording {recorded} Instead of {waiting}",
                $"{waiting} is recorded once {recorded} closes"
            );
        }
    }

    private async Task NotifyRecordingEndedAsync(
        string title,
        string detail,
        bool isProblem = false,
        TimeSpan wait = default
    )
    {
        await Notify(title, detail, isProblem, wait: wait);
        _endingSaid?.TrySetResult();
    }

    private void ForgetWebhook(string webhook)
    {
        _controller.UpdateSettings(settings =>
            settings.DiscordWebhook == webhook ? settings with { DiscordWebhook = null } : settings
        );

        _controller.Exports.CancelSends(webhook, running: false);
    }

    private async Task WarnIfBrokenAsync(ClipInfo clip)
    {
        var name = Path.GetFileName(clip.Path);
        try
        {
            if (await Task.Run(() => MediaProbe.IsBlackAsync(clip.Path, CancellationToken.None)))
            {
                s_logger.Warn($"Saved A Black Clip: Clip={name}");
                _ = Notify(
                    "Clip is Black",
                    clip.Game is not { } source ? $"An app on {clip.Source} may hide its picture"
                        : _controller.IsApp(source) ? $"{source} may hide its picture"
                        : $"{source} may hide its picture outside borderless or windowed mode",
                    isProblem: true
                );
            }
            else if (
                clip.Game is { } game
                && !_controller.IsApp(game)
                && _controller.Settings.SystemAudio
                && !_saidSilent.Contains(game)
                && await Task.Run(() =>
                    MediaProbe.HasSilentGameAsync(clip.Path, CancellationToken.None)
                )
                && _saidSilent.Add(game)
            )
            {
                s_logger.Warn($"Saved A Silent Clip: Clip={name}");
                _ = Notify(
                    "Clip Has No Game Sound",
                    $"{game} played nothing or is muted in Windows",
                    isProblem: true
                );
            }
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            s_logger.Warn($"Failed To Check A Clip: Clip={name}, Error={exception.GetType().Name}");
        }
    }

    private void AnnounceGame()
    {
        var game = _controller.IsRecording ? _controller.Games.GameName : null;
        if (
            game == _announcedGame
            || (game is not null && _controller.Recorder.Status.State != CaptureState.Recording)
        )
        {
            return;
        }

        _announcedGame = game;
        if (game is not null && SaysSaves)
        {
            Notify(
                $"Recording {game}",
                _shell.HotkeyProblem ?? $"Press {_shell.HotkeyText} to save a clip",
                isProblem: _shell.HotkeyProblem is not null
            );
        }
    }
}
