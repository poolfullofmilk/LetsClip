using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Games;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsShared.Desktop;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using LetsShared.Look;
using MudBlazor.Utilities;
using NLog;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LetsClip.Desktop;

public sealed class Tray
{
    private const string RecordingNotSaved = "Recording Not Saved";

    // Why LetsClip Ended, Said In The Log
    private const string WindowsEnding = "Windows Ending";

    // Looked For This Often, And Whenever The Window Opens
    private static readonly TimeSpan s_updateCheckPeriod = TimeSpan.FromHours(6);

    // An Unanswered Check Is Asked Again After This
    private static readonly TimeSpan s_updateRetryPeriod = TimeSpan.FromMinutes(5);

    // Hidden This Long Is Idle, A Found Update Installs
    private static readonly TimeSpan s_idleBeforeUpdate = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_idleCheckPeriod = TimeSpan.FromMinutes(1);

    // Unknown Apps Filling A Monitor This Long Are Offered Once
    private static readonly TimeSpan s_offerAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan s_offerCheck = TimeSpan.FromSeconds(15);

    // Update Now Looks This Often Whether Copies Have Ended
    private static readonly TimeSpan s_busyCheck = TimeSpan.FromSeconds(1);

    // Exit Waits This Long For A Stopped Recording's Pill
    private static readonly TimeSpan s_endingWait = TimeSpan.FromSeconds(5);

    // A Wait That Times Out Goes On, Back On The Window's Thread
    private const ConfigureAwaitOptions Waited =
        ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext;

    // The App Icon's Light Tile And Black Glyph
    private const int TileGrey = 0xDB;
    private const int GlyphGrey = 0x00;
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly MainWindow _window;
    private readonly CaptureController _controller;
    private readonly DesktopShell _shell;
    private readonly Forms.NotifyIcon _icon;

    // Tray Icons Per State, Drawn Once
    private readonly Drawing.Icon _plainIcon;
    private readonly Drawing.Icon _recordingIcon;
    private readonly Drawing.Icon _untilStoppedIcon;
    private readonly Drawing.Icon _problemIcon;

    private Task? _installing;
    private IProgress<(long Received, long Total)>? _installProgress;

    // Update Now Ends A Background Update's Wait For Idle At Once
    private TaskCompletionSource _updatePressed = new();
    private Task<ReleaseInfo?>? _updateCheck;

    // The Game Last Announced, Restarts Never Repeat It
    private string? _announcedGame;

    private readonly VoiceTrigger _voice = new();

    // Games Whose Silent Clips Were Said Already
    private readonly HashSet<string> _saidSilent = [];

    private CaptureOptions? _lastRecorded;

    // Done Once The Pill Of A Recording Stopped For Exit Closes
    private TaskCompletionSource? _endingSaid;

    public Tray(MainWindow window, CaptureController controller, DesktopShell shell)
    {
        _window = window;
        _controller = controller;
        _shell = shell;
        // At The Tray's Own Size, A Larger One Blurs
        _plainIcon = Drawing.Icon.FromHandle(
            WindowIcon.Extract(
                Environment.ProcessPath!,
                Forms.SystemInformation.SmallIconSize.Width
            )
        );
        _recordingIcon = WithDot(_plainIcon, ToDrawingColor(AppTheme.Custom.PaletteDark.Error));
        _untilStoppedIcon = Tinted(_plainIcon, ToDrawingColor(AppTheme.Custom.PaletteDark.Error));
        _problemIcon = WithDot(_plainIcon, ToDrawingColor(AppTheme.Custom.PaletteDark.Warning));
        _icon = new Forms.NotifyIcon
        {
            Icon = _plainIcon,
            Text = AppInfo.DisplayName,
            Visible = true,
        };
        _icon.MouseUp += (_, eventArgs) =>
        {
            if (eventArgs.Button == Forms.MouseButtons.Left)
            {
                _window.ShowFromTray();
            }
            else if (eventArgs.Button == Forms.MouseButtons.Right)
            {
                ShowMenu();
            }
        };

        // A Long Recording's Length Is Read When Pointed At
        _icon.MouseMove += (_, _) => UpdateText();

        controller.Recorder.StatusChanged += () => _window.Dispatcher.InvokeAsync(UpdateIcon);

        // A Chime At The Press, A Falling One On Failure
        controller.Recorder.SaveStarted += () => _window.Dispatcher.InvokeAsync(NotifySaving);
        controller.Recorder.RecordingNotSaved += error =>
            _window.Dispatcher.InvokeAsync(() =>
                NotifyRecordingEndedAsync(
                    RecordingNotSaved,
                    error,
                    isProblem: true,
                    SaveChime.Play(controller, failed: true)
                )
            );
        controller.Recorder.RecordingEnded += clip =>
            _window.Dispatcher.InvokeAsync(() =>
            {
                var length = Formatter.FormatDuration(clip.Duration);
                s_logger.Info($"Said A Recording Ended By Itself: Length={length}");
                return NotifyRecordingEndedAsync("Recording Stopped", $"Saved {length}");
            });
        controller.Recorder.ClipSaved += clip =>
            _window.Dispatcher.InvokeAsync(() => NotifySaved(clip));

        controller.Games.PassedOver += (recorded, waiting) =>
            _window.Dispatcher.InvokeAsync(() => NotifyPassedOver(recorded, waiting));

        // A Game Found Or Lost Changes The Tray's Words
        controller.Changed += () => _window.Dispatcher.InvokeAsync(UpdateIcon);
        shell.HotkeyChanged += () => _window.Dispatcher.InvokeAsync(UpdateIcon);
        UpdateIcon();

        _shell.Messages.HotkeyPressed += () => _ = SaveFromHotkeyAsync();

        // Saying It Is A Press Too
        _voice.Heard += () => _window.Dispatcher.InvokeAsync(SaveFromHotkeyAsync);
        _shell.Messages.DisplayPowerChanged += isOn =>
            _ = isOn
                ? _controller.ReleaseAsync(CaptureHolds.DisplayOff)
                : _controller.HoldAsync(
                    CaptureHolds.DisplayOff,
                    "Stopped and cleared because the display turned off"
                );

        // A Link Discord No Longer Knows Is Dropped, Its Channel Named
        DiscordPost.Gone += webhook => _window.Dispatcher.InvokeAsync(() => ForgetWebhook(webhook));
        controller.Exports.IsConnected = webhook => controller.Settings.DiscordWebhook == webhook;

        // Every Open Looks For An Update And New Games
        _window.IsVisibleChanged += (_, _) =>
        {
            if (_window.IsVisible)
            {
                _ = FindUpdateAsync();
                _ = _controller.ScanGamesAsync();
            }
        };

        // Hidden Or Behind, A Copy Or Upload Says How It Ended
        _shell.Announced += (title, detail, isProblem) =>
        {
            if (!_window.IsActive)
            {
                Notify(title, detail, isProblem);
            }
        };
        _ = KeepUpdatedAsync();
        _ = FindChangesAsync();
        _ = OfferUnknownAppsAsync();

        // A Tray Start Shows No Panel, So Say It Here
        if (
            !_shell.ApplyHotkey(Hotkey.Parse(_controller.Settings.Hotkey))
            && _shell.HotkeyProblem is { } problem
        )
        {
            Notify("Save Hotkey Taken", problem, isProblem: true);
        }
    }

    #region Exit
    public async Task ExitAsync(string reason)
    {
        if (_window.IsExiting)
        {
            return;
        }

        // Capture Stops And A Running Save Finishes
        _window.IsExiting = true;
        _window.Hide();
        await StopForExitAsync("Stopped because LetsClip is closing");

        // Exports And Downloads End Cleanly, Unfinished Files Deleted
        _controller.Exports.Cancel();
        CloudUpload.EndDownloads();
        for (
            var waited = 0;
            (_controller.Exports.IsBusy || CloudUpload.IsDownloading) && waited < 50;
            waited++
        )
        {
            await Task.Delay(100);
        }

        // A Clip Deleted Moments Ago Stays Deleted
        await Clips.FinishDeletesAsync();

        // A Stopped Recording's Pill Is Read, Windows Ending Never Waits
        if (_endingSaid is { } said && reason != WindowsEnding)
        {
            await said.Task.WaitAsync(s_endingWait).ConfigureAwait(Waited);
        }

        ExitNow(reason);
    }

    private async Task StopForExitAsync(string reason)
    {
        // A Recording Stopped Here Says How It Ended, Exit Waits For It
        if (_controller.RecordingSince is not null)
        {
            _endingSaid = new TaskCompletionSource();
        }

        await _controller.HoldAsync(CaptureHolds.Exiting, reason);

        // A Long Recording's Save Ends By Its Own Time Limit
        await _controller.Recorder.WaitForSavesAsync(TimeSpan.MaxValue);
    }

    public bool EndSession()
    {
        // Windows Waits Only For A Recording's Save, Or One Pressed
        if (_controller.RecordingSince is null && !_controller.IsSaving)
        {
            // A Download Deletes Its Unfinished File First
            CloudUpload.EndDownloads();
            SpinWait.SpinUntil(() => !CloudUpload.IsDownloading, TimeSpan.FromSeconds(1));
            Clips.FinishDeletes();
            ExitNow(WindowsEnding);
            return false;
        }

        var named = _shell.Messages.BlockShutdown("Saving the recording");
        s_logger.Info($"Held The Session's End To Save A Recording: ReasonShown={named}");
        _ = ExitAsync(WindowsEnding);
        return true;
    }

    private void ExitNow(string reason)
    {
        // Why And How Long, The Next Start Reads Clean
        using (var self = Process.GetCurrentProcess())
        {
            s_logger.Info(
                $"Exited: Reason={reason}, Ran={Formatter.FormatDuration((DateTime.Now - self.StartTime).TotalSeconds)}"
            );
        }

        App.MarkExited();

        // A Window Open At Shutdown Is Remembered Too
        if (_window.IsVisible)
        {
            _window.RememberPlacement();
        }

        _window.IsExiting = true;
        _shell.Messages.Dispose();
        _voice.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _controller.Dispose();
        System.Windows.Application.Current.Shutdown();
    }
    #endregion

    #region Updates
    public Task InstallUpdateAsync(
        ReleaseInfo release,
        IProgress<(long Received, long Total)>? progress
    )
    {
        // A Second Ask Joins The Running Install, Progress Included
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
            // A Release Found Earlier May Be Gone, The Newest Wins
            if (await Updater.CheckAsync() is { } latest && latest.Version > release.Version)
            {
                _shell.ReportUpdate(latest, offered: true);
                release = latest;
            }

            // Made Off The Pool, Reports Stay In Order
            var progress = new Progress<(long Received, long Total)>(value =>
                _installProgress?.Report(value)
            );
            var path = await Task.Run(() => Updater.DownloadAsync(release, progress));

            // Pressed, Copies, Uploads And Sends End, Unasked It Waits For Idle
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

            // Saves End First, The New Exe Waits Only Minutes
            await StopForExitAsync("Stopped because LetsClip is updating");

            // An Exit Asked Meanwhile Wins, No New Version Starts
            if (_window.IsExiting)
            {
                return;
            }

            // Remembered First, One That Cannot Start Is Not Retried
            _controller.UpdateSettings(settings => settings with { AttemptedUpdate = release.Tag });
            _controller.FlushSettings();
            try
            {
                // The Dialog Stays Until The New Version Runs
                await Updater.LaunchAsync(path, inTray: !_window.IsVisible);
            }
            catch
            {
                // Not Started, Recording Starts Again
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

    private async Task KeepUpdatedAsync()
    {
        // At Start And Every Six Hours, Installed Once Idle
        while (!_window.IsExiting)
        {
            var answered = false;
            try
            {
                var latest = await FindUpdateAsync();
                answered = latest is not null;
                if (latest is { } release && release.Version > AppInfo.Version)
                {
                    await InstallWhenIdleAsync(release);
                }
            }
            catch (Exception exception)
            {
                // One Failed Check Never Ends The Checks
                s_logger.Warn($"Failed To Check For Updates: Error={exception.GetType().Name}");
            }

            // No Network Yet At Sign In, Asked Again Soon
            await Task.Delay(answered ? s_updateCheckPeriod : s_updateRetryPeriod);
        }
    }

    private async Task FindChangesAsync()
    {
        // A New Build Shows What It Brought, Once
        var changes = await Updater.FindChangesAsync(_controller.Settings.SeenCommit);

        // Seen Already Or Unreadable Now, The Next Start Asks Again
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
        // The Start's Check And The First Open Share One Request
        return _updateCheck is { IsCompleted: false } running
            ? running
            : _updateCheck = CheckForUpdateAsync();
    }

    private async Task<ReleaseInfo?> CheckForUpdateAsync()
    {
        // A Newer Release Gets Its Dialog And The Red Dot
        var latest = await Updater.CheckAsync();
        if (latest is { } release && release.Version > AppInfo.Version)
        {
            _shell.ReportUpdate(release);
        }

        return latest;
    }

    private async Task InstallWhenIdleAsync(ReleaseInfo release)
    {
        // Debug, Sandboxed And Renamed Builds Only Offer It
        if (!Updater.CanInstall)
        {
            s_logger.Info(
                $"Skipped Installing An Update: Version={release.Tag}, Reason=Not A Release Exe"
            );
            return;
        }

        // It Did Not Start Before, Only A Click Tries Again
        if (_controller.Settings.AttemptedUpdate == release.Tag)
        {
            s_logger.Info(
                $"Skipped Installing An Update: Version={release.Tag}, Reason=Did Not Start Before"
            );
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
                    when (exception
                            is HttpRequestException
                                or IOException
                                or InvalidDataException
                                or OperationCanceledException
                                or UnauthorizedAccessException
                                or Win32Exception
                    )
                {
                    // The Next Check Tries Again, The Running Version Keeps Recording
                    s_logger.Warn(
                        $"Failed To Update In The Background: Error={exception.GetType().Name}"
                    );
                }

                return;
            }

            await Task.Delay(s_idleCheckPeriod);
        }
    }

    // Hidden A While, No Save, Export, Download, Shrink Or Recording
    private bool IsIdle =>
        _window.HiddenFor >= s_idleBeforeUpdate
        && !_window.IsPageWorking
        && !_controller.IsSaving
        && _controller.RecordingSince is null;
    #endregion

    #region Saves And Notices
    private async Task SaveFromHotkeyAsync()
    {
        // With No Game, The App In Front Is Likely Wanted
        var front =
            _controller.Settings.GamesOnly && _controller.Games.GameName is null
                ? GameWatcher.ForegroundApp()
                : null;

        // The Hotkey Never Steals Focus, Only Failures Speak Here
        var outcome = await Task.Run(_controller.SaveAsync);
        if (outcome.Error is not { } error)
        {
            return;
        }

        // A Game Installed Since The Last Scan Is Found Now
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
                // Filling A Monitor, The Press Was The Yes
                s_logger.Info($"Added An App: App={app.Name}, Reason=Filled A Monitor On A Press");
                _controller.SetRecorded([app], true);
                Say($"{app.Name} is recorded from now on");
            }
            else if (EntryOf(app) is { } listed)
            {
                // Listed Already, Switched Off Or Not The One Picked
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
        // One Scan, The Exe In Front Counts As Played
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
        // One Window Filling A Monitor Since Then, Nothing Recording
        var (watched, since, looked) = (default(nint), 0L, default(nint));
        while (!_window.IsExiting)
        {
            await Task.Delay(s_offerCheck);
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

            if (window == looked || Stopwatch.GetElapsedTime(since) < s_offerAfter)
            {
                continue;
            }

            // Each Window Looked At Once, Each App Offered Once
            looked = window;
            if (
                GameWatcher.ForegroundApp() is { } app
                && !IsListed(app)
                && _controller.Settings.OfferedApps?.Contains(
                    app.Key,
                    StringComparer.OrdinalIgnoreCase
                ) != true
                && GameWatcher.MayBeGame(app)
                && !await FindsAsync(app)
            )
            {
                Offer(app);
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
        // A Kept Replay Would Take The Press Instead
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
        // One Pill For Every Notice, Where It Records
        var monitors = _controller.Monitors;
        var recorded = _controller.Recorder.Options ?? (_controller.CanSave ? _lastRecorded : null);

        // Nothing Recorded Takes The Monitor In Use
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

        // Only A Monitor Recording Could Ever Capture It, Done Once Closed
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

    // A Window In Front Says It Itself
    private bool SaysSaves => _controller.Settings.Notifications && !_window.IsActive;

    private void NotifySaving()
    {
        // With Its Chime, Until The Clip Is Saved
        var wait = SaveChime.Play(_controller);
        if (SaysSaves)
        {
            Notify("Saving Clip", _controller.Games.GameName, isLong: true, wait: wait);
        }
    }

    private void NotifySaved(ClipInfo clip)
    {
        _ = WarnIfBrokenAsync(clip);

        // Saved Elsewhere, The Picked Folder Gone, Is Said Regardless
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
        // Two Listed Apps Are Open, Only One Is Recorded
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
        // Nobody Pressed Stop, So It Is Always Said, Exit Waits Until Read
        await Notify(title, detail, isProblem, wait: wait);
        _endingSaid?.TrySetResult();
    }

    private void ForgetWebhook(string webhook)
    {
        // Its Channel Stays Named Beside Connect, Waiting Sends Go
        _controller.UpdateSettings(settings =>
            settings.DiscordWebhook == webhook ? settings with { DiscordWebhook = null } : settings
        );

        // The Running One Ends With Its Own Answer, Never As Cancelled
        _controller.Exports.CancelSends(webhook, running: false);
    }

    private async Task WarnIfBrokenAsync(ClipInfo clip)
    {
        // A Black Or Silent Clip Is Always Said
        var name = Path.GetFileName(clip.Path);
        try
        {
            if (await Task.Run(() => MediaProbe.IsBlackAsync(clip.Path, CancellationToken.None)))
            {
                // Only A Game Is Asked To Change Its Screen Mode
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
                // Once A Game, Somebody May Play It Muted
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
        // Said Once Truly Recording, Restarts And Refused Windows Stay Quiet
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
    #endregion

    #region Icon And Menu
    private void ShowMenu()
    {
        var picked = TrayMenu.Show(_shell.Messages.Handle, "Open LetsClip", "Exit");
        if (picked == 0)
        {
            _window.ShowFromTray();
        }
        else if (picked == 1)
        {
            _ = ExitAsync("Tray Menu");
        }
    }

    private void UpdateIcon()
    {
        // Where A Recording Just Ended Says So
        _lastRecorded = _controller.Recorder.Options ?? _lastRecorded;

        // A Recording Until Stopped Turns The Whole Tile Red
        _icon.Icon =
            _controller.ShowsError ? _problemIcon
            : _controller.RecordingSince is not null ? _untilStoppedIcon
            : _shell.HotkeyProblem is not null ? _problemIcon
            : _controller.IsRecording ? _recordingIcon
            : _plainIcon;
        UpdateText();
        AnnounceGame();

        // Nothing Listens Unless It Could Save
        _voice.Follow(
            _controller is { IsRecording: true, Settings: { SaveByVoice: true } settings }
                ? settings.MicrophoneDeviceId
                : null
        );
    }

    private void UpdateText()
    {
        // The Chip's Words, A Recording Says How Long
        var text =
            _controller.ShowsError
                ? $"{AppInfo.DisplayName}, Error, {_controller.Recorder.Status.Message}"
            : _controller.RecordingSince is { } since
                ? $"{AppInfo.DisplayName}, Recording Until Stopped, {Formatter.FormatDuration(Math.Floor((DateTimeOffset.Now - since).TotalSeconds))}"
            : _shell.HotkeyProblem is not null
                ? $"{AppInfo.DisplayName}, {_shell.HotkeyText} is Taken"
            : $"{AppInfo.DisplayName}, {_controller.StatusText}";
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    private static Drawing.Icon WithDot(Drawing.Icon baseIcon, Drawing.Color color)
    {
        using var bitmap = baseIcon.ToBitmap();
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            // A Ringed Dot In The Corner, Readable At 16 Pixels
            graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var size = bitmap.Width / 2;
            var bounds = new Drawing.Rectangle(
                bitmap.Width - size - 1,
                bitmap.Height - size - 1,
                size,
                size
            );
            using var brush = new Drawing.SolidBrush(color);
            using var ring = new Drawing.Pen(Drawing.Color.FromArgb(0x14, 0x14, 0x14), size / 6f);
            graphics.FillEllipse(brush, bounds);
            graphics.DrawEllipse(ring, bounds);
        }

        // Ponytail: Each Icon Handle Lives For The App's Life
        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    private static Drawing.Icon Tinted(Drawing.Icon baseIcon, Drawing.Color color)
    {
        using var bitmap = baseIcon.ToBitmap();

        // The Grey Tile Turns The Colour, The Glyph Stays
        for (var x = 0; x < bitmap.Width; x++)
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                var pixel = bitmap.GetPixel(x, y);
                var light = Math.Clamp((pixel.R - TileGrey) / (double)(GlyphGrey - TileGrey), 0, 1);
                bitmap.SetPixel(
                    x,
                    y,
                    Drawing.Color.FromArgb(
                        pixel.A,
                        Blend(color.R, pixel.R, light),
                        Blend(color.G, pixel.G, light),
                        Blend(color.B, pixel.B, light)
                    )
                );
            }
        }

        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    private static int Blend(int from, int to, double share)
    {
        return (int)Math.Round(from + ((to - from) * share));
    }

    private static Drawing.Color ToDrawingColor(MudColor color)
    {
        return Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);
    }
    #endregion
}
