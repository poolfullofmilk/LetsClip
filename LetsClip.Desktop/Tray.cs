using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Games;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using LetsShared.Desktop.Updates;
using LetsShared.Look;
using NLog;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LetsClip.Desktop;

public sealed partial class Tray
{
    private const string WindowsEnding = "Windows Ending";

    public const string CheckSignal = "Check";

    private static readonly TimeSpan s_updateCheckPeriod = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan s_updateRetryPeriod = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_askedCheckPeriod = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_askedLimit = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan s_idleBeforeUpdate = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan s_unknownAppCheck = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan s_busyCheck = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan s_endingWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_uploadWait = TimeSpan.FromSeconds(30);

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
        _plainIcon = Drawing.Icon.ExtractIcon(
            Environment.ProcessPath!,
            0,
            Forms.SystemInformation.SmallIconSize.Width
        )!;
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

        controller.SaveStarted += () => _window.Dispatcher.InvokeAsync(NotifySaving);
        controller.Recorder.SaveStarted += () => _window.Dispatcher.InvokeAsync(NotifySaving);
        controller.Recorder.RecordingNotSaved += outcome =>
            _window.Dispatcher.InvokeAsync(() =>
                NotifyRecordingEndedAsync(
                    "Recording Not Saved",
                    (_window.IsExiting ? outcome.Error : outcome.Message) ?? "",
                    isProblem: true,
                    SaveChime.Play(controller, failed: true)
                )
            );
        controller.Recorder.RecordingEnded += (clip, reason) =>
            _window.Dispatcher.InvokeAsync(() =>
            {
                var length = Formatter.FormatDuration(clip.Duration);
                s_logger.Info($"Said A Recording Ended By Itself: Length={length}");
                return NotifyRecordingEndedAsync(
                    "Recording Stopped",
                    reason is null ? $"Saved {length}" : $"{reason}, saved {length}",
                    isProblem: reason is not null
                );
            });
        controller.Recorder.RecordingWentOn += () =>
            _window.Dispatcher.InvokeAsync(() =>
                Notify("Recording Goes On", "The part before is saved")
            );
        controller.Library.Returned += () =>
            _window.Dispatcher.InvokeAsync(() =>
                Clips.IsSavingAny || controller.Exports.Pressed is not null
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

        _shell.Messages.HotkeyPressed += () => _ = SaveAsync(byVoice: false);

        _voice.Heard += () => _window.Dispatcher.InvokeAsync(() => SaveAsync(byVoice: true));
        _shell.Messages.DisplayPowerChanged += isOn =>
            _ = isOn
                ? _controller.ReleaseAsync(CaptureHolds.DisplayOff)
                : _controller.HoldAsync(CaptureHolds.DisplayOff);

        DiscordPost.Lost += change =>
            _window.Dispatcher.InvokeAsync(() =>
            {
                controller.UpdateSettings(change);
                controller.Exports.CancelAll(request =>
                    request?.Send is not null && request != controller.Exports.Running
                );
            });
        controller.Exports.IsConnected = target => controller.Settings.DiscordBot == target.Bot;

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
        _ = KeepUploadedAsync();
        _ = FindChangesAsync();
        _ = FindUnknownAppsAsync();

        if (
            !_shell.ApplyHotkey(Hotkey.Parse(_controller.Settings.Hotkey))
            && _shell.HotkeyProblem is { } problem
        )
        {
            Notify("Save Hotkey Taken", problem, isProblem: true);
        }

        if (!UserSettings.IsRead)
        {
            Notify(
                "Settings Not Read",
                $"{AppInfo.DisplayName} uses its defaults for now",
                isProblem: true
            );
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
        var isWindowsEnding = reason == WindowsEnding;
        var wait =
            _controller.Library.IsMoving ? "Closing Once Your Clips Are Moved"
            : Clips.IsSavingAny ? "Closing Once Your Clip is Saved"
            : IsUploading ? "Closing Once Your Clip is Uploaded"
            : null;
        if (wait is not null && !isWindowsEnding)
        {
            _ = Notify(wait, null, isLong: true);
        }

        await Waiting.WhileAsync(() => _controller.Library.IsMoving, TimeSpan.MaxValue);

        await StopForExitAsync();
        await Waiting.WhileAsync(() => Clips.IsSavingAny, TimeSpan.MaxValue);
        if (!isWindowsEnding)
        {
            await Waiting.WhileAsync(() => IsUploading, s_uploadWait);
        }

        if (_controller.Exports.Running is { } cut)
        {
            s_logger.Info(
                $"Stopped On Exit: Work={(cut is { Cloud: null, Send: null } ? "Copy" : "Upload")}, Clip={Path.GetFileName(cut.SourcePath)}"
            );
        }

        _controller.Exports.Cancel();
        CloudUpload.EndDownloads();
        await Waiting.WhileAsync(
            () => _controller.Exports.IsBusy || CloudUpload.IsDownloading,
            TimeSpan.FromSeconds(5)
        );
        await Clips.FinishDeletesAsync();

        if (_endingSaid is { } said && !isWindowsEnding)
        {
            await Waiting.AtMostAsync(said.Task, s_endingWait);
        }

        ExitNow(reason);
    }

    private bool IsUploading =>
        _controller.Exports.Running is { Cloud.ByItself: false } or { Send: not null };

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
            && !_controller.Exports.IsBusy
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
            : _controller.RecordingSince is null && !_controller.IsSaving ? "Ending your copy"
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

        if (_window.IsVisible)
        {
            _window.RememberPlacement();
        }

        _window.IsExiting = true;
        _shell.Messages.Dispose();
        _voice.Dispose();
        _icon.Dispose();
        _controller.Dispose();
        System.Windows.Application.Current.Shutdown();
    }
}
