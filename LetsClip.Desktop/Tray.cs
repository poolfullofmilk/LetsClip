using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Games;
using LetsClip.Services.Integration;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using LetsShared.Look;
using NLog;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LetsClip.Desktop;

public sealed partial class Tray
{
    private const string RecordingNotSaved = "Recording Not Saved";

    private const string WindowsEnding = "Windows Ending";

    public const string CheckSignal = "Check";

    private static readonly TimeSpan s_updateCheckPeriod = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan s_updateRetryPeriod = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_askedCheckPeriod = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_askedLimit = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan s_idleBeforeUpdate = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_idleCheckPeriod = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan s_offerAfter = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan s_offerCheck = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan s_busyCheck = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan s_endingWait = TimeSpan.FromSeconds(5);

    private const ConfigureAwaitOptions Waited =
        ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext;

    private const int TileGrey = 0xDB;
    private const int GlyphGrey = 0x00;
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly MainWindow _window;
    private readonly CaptureController _controller;
    private readonly DesktopShell _shell;
    private readonly Forms.NotifyIcon _icon;

    private readonly Drawing.Icon _plainIcon;
    private readonly Drawing.Icon _recordingIcon;
    private readonly Drawing.Icon _untilStoppedIcon;
    private readonly Drawing.Icon _problemIcon;

    private Task? _installing;
    private IProgress<(long Received, long Total)>? _installProgress;

    private TaskCompletionSource _updatePressed = new();
    private Task<ReleaseInfo?>? _updateCheck;
    private TaskCompletionSource _checkAsked = new();
    private string? _skippedUpdate;

    private string? _announcedGame;

    private readonly VoiceTrigger _voice = new();

    private readonly HashSet<string> _saidSilent = [];

    private CaptureOptions? _lastRecorded;

    private TaskCompletionSource? _endingSaid;

    public Tray(MainWindow window, CaptureController controller, DesktopShell shell)
    {
        _window = window;
        _controller = controller;
        _shell = shell;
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

        _icon.MouseMove += (_, _) => UpdateText();

        controller.Recorder.StatusChanged += () => _window.Dispatcher.InvokeAsync(UpdateIcon);

        controller.Recorder.SaveStarted += () => _window.Dispatcher.InvokeAsync(NotifySaving);
        controller.Recorder.RecordingNotSaved += outcome =>
            _window.Dispatcher.InvokeAsync(() =>
                NotifyRecordingEndedAsync(
                    RecordingNotSaved,
                    (_window.IsExiting ? outcome.Error : outcome.Message) ?? "",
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
        controller.Library.Returned += () =>
            _window.Dispatcher.InvokeAsync(() =>
                Clips.IsSavingAny || controller.Exports.IsBusy
                    ? Task.CompletedTask
                    : controller.BringHomeAsync()
            );
        controller.Recorder.ClipSaved += _ => GameIcon.Renew();
        controller.Recorder.ClipSaved += clip =>
            _window.Dispatcher.InvokeAsync(() => NotifySaved(clip));

        controller.Games.PassedOver += (recorded, waiting) =>
            _window.Dispatcher.InvokeAsync(() => NotifyPassedOver(recorded, waiting));

        controller.Changed += () => _window.Dispatcher.InvokeAsync(UpdateIcon);
        shell.HotkeyChanged += () => _window.Dispatcher.InvokeAsync(UpdateIcon);
        UpdateIcon();

        _shell.Messages.HotkeyPressed += () => _ = SaveFromHotkeyAsync();

        _voice.Heard += () => _window.Dispatcher.InvokeAsync(SaveFromHotkeyAsync);
        _shell.Messages.DisplayPowerChanged += isOn =>
            _ = isOn
                ? _controller.ReleaseAsync(CaptureHolds.DisplayOff)
                : _controller.HoldAsync(CaptureHolds.DisplayOff);

        DiscordPost.Gone += webhook => _window.Dispatcher.InvokeAsync(() => ForgetWebhook(webhook));
        controller.Exports.IsConnected = webhook => controller.Settings.DiscordWebhook == webhook;

        _window.IsVisibleChanged += (_, _) =>
        {
            if (_window.IsVisible)
            {
                _ = RenewIconsAsync();
                _ = FindUpdateAsync();
                _ = _controller.ScanGamesAsync();
            }
        };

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

        if (
            !_shell.ApplyHotkey(Hotkey.Parse(_controller.Settings.Hotkey))
            && _shell.HotkeyProblem is { } problem
        )
        {
            Notify("Save Hotkey Taken", problem, isProblem: true);
        }
    }

    private static async Task RenewIconsAsync()
    {
        GameIcon.Renew();
        if (await Task.Run(GameIcons.RenewAsync))
        {
            GameIcon.Renew();
        }
    }

    public async Task ExitAsync(string reason)
    {
        if (_window.IsExiting)
        {
            return;
        }

        _window.IsExiting = true;
        _window.Hide();
        if (_controller.Library.IsMoving && reason != WindowsEnding)
        {
            _ = Notify("Closing Once Your Clips Are Moved", null, isLong: true);
        }

        await Waiting.WhileAsync(() => _controller.Library.IsMoving, TimeSpan.MaxValue);

        await StopForExitAsync();
        await Waiting.WhileAsync(() => Clips.IsSavingAny, TimeSpan.MaxValue);

        _controller.Exports.Cancel();
        CloudUpload.EndDownloads();
        await Waiting.WhileAsync(
            () => _controller.Exports.IsBusy || CloudUpload.IsDownloading,
            TimeSpan.FromSeconds(5)
        );
        await Clips.FinishDeletesAsync();

        if (_endingSaid is { } said && reason != WindowsEnding)
        {
            await said.Task.WaitAsync(s_endingWait).ConfigureAwait(Waited);
        }

        ExitNow(reason);
    }

    private async Task StopForExitAsync()
    {
        if (_controller.RecordingSince is not null)
        {
            _endingSaid = new TaskCompletionSource();
        }

        var waits = _endingSaid is not null && !_controller.Recorder.IsRecordingUntilStopped;
        await _controller.HoldAsync(CaptureHolds.Exiting);
        if (waits)
        {
            await _controller.Recorder.EndRecordingAsync();
        }

        await _controller.Recorder.WaitForSavesAsync(TimeSpan.MaxValue);
    }

    public bool EndSession()
    {
        if (
            _controller.RecordingSince is null
            && !_controller.IsSaving
            && !_controller.Library.IsMoving
            && !Clips.IsSavingAny
        )
        {
            CloudUpload.EndDownloads();
            SpinWait.SpinUntil(() => !CloudUpload.IsDownloading, TimeSpan.FromSeconds(1));
            Clips.FinishDeletes();
            ExitNow(WindowsEnding);
            return false;
        }

        var reason =
            _controller.Library.IsMoving ? "Moving your clips"
            : Clips.IsSavingAny ? "Saving your clip"
            : "Saving the recording";
        var named = _shell.Messages.BlockShutdown(reason);
        s_logger.Info($"Held The Session's End: Reason={reason}, Shown={named}");
        _ = ExitAsync(WindowsEnding);
        return true;
    }

    private void ExitNow(string reason)
    {
        using (var self = Process.GetCurrentProcess())
        {
            s_logger.Info(
                $"Exited: Reason={reason}, Ran={Formatter.FormatDuration((DateTime.Now - self.StartTime).TotalSeconds)}"
            );
        }

        App.MarkExited();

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
}
