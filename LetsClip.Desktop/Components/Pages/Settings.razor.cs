using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Pages;

public partial class Settings : IDisposable
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // A Slid Volume Plays Once Settled, Restarts Cut The Chime
    private static readonly TimeSpan s_chimeDelay = TimeSpan.FromMilliseconds(300);

    // Renewed Each Second, So A Restarted Session Is Muted Too
    private static readonly TimeSpan s_loopbackMute = TimeSpan.FromSeconds(2);

    // One Plug Fires Several Events, One Refresh Follows
    private static readonly TimeSpan s_deviceSettle = TimeSpan.FromMilliseconds(400);

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    // Null Until Windows Answers, So None Never Flashes While Loading
    private IReadOnlyList<AudioDeviceInfo>? _playback;
    private IReadOnlyList<AudioDeviceInfo>? _microphones;
    private DotNetObjectReference<Settings>? _reference;
    private MicrophoneMeter? _meter;
    private bool _testStarting;
    private int _testStart;
    private IDisposable? _deviceWatch;
    private Timer? _deviceTimer;
    private bool _closed;
    private Timer? _chimeTimer;
    private bool _capturingKey;
    private Hotkey? _pendingKey;
    private string? _keysHint;
    private (long Used, long Free)? _space;
    private long? _originalsBytes;
    private bool _listingOriginals;
    private bool? _canShrink;

    private string? SpaceText =>
        _space is var (used, free)
            ? $"{Formatter.FormatSize(used)} Used · {Formatter.FormatSize(free)} Free"
            : null;

    // Room For Fewer Than Three Replays, At Least A Gigabyte
    private bool IsAlmostFull =>
        _space is var (_, free)
        && free
            < Math.Max(
                1_000_000_000,
                3 * Controller.ReplayBytes(Controller.Settings.ReplaySeconds)
            );

    // A Folder Under The Profile Reads From There, Like Videos\LetsClip
    private string ClipsFolderText
    {
        get
        {
            var folder = Controller.Settings.ClipsDirectory;
            var profile =
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                + Path.DirectorySeparatorChar;
            return folder.StartsWith(profile, StringComparison.OrdinalIgnoreCase)
                ? folder[profile.Length..]
                : folder;
        }
    }

    // The Saved Keys, Or While Picking The Last Keys Pressed
    private string HotkeyButtonText =>
        !_capturingKey ? Shell.HotkeyText : _pendingKey?.ToString() ?? "Waiting for Keys";

    // A Key Needing A Modifier While Picking, Else Taken Keys
    private string? HotkeyChipText =>
        _capturingKey ? (_keysHint is null ? null : "Add Ctrl, Alt or Win")
        : Shell.HotkeyProblem is null ? null
        : "Taken by Another App";

    private string HotkeyChipTooltip => _capturingKey ? _keysHint ?? "" : "Change Hotkey";

    private bool IsDefault => Controller.Settings.WithDefaults() == Controller.Settings;

    protected override async Task OnInitializedAsync()
    {
        Controller.Changed += OnChanged;
        Shell.HotkeyChanged += OnChanged;

        await RefreshDevicesAsync();
        await MeasureSpaceAsync();
        _deviceTimer = new Timer(_ => OnDevicesSettled());
        _deviceWatch = await Task.Run(() => AudioDevices.WatchChanges(OnDevicesChanged));
        if (_closed)
        {
            _deviceWatch.Dispose();
        }
    }

    private async Task RefreshDevicesAsync()
    {
        // Device Lists Come From WASAPI Off The UI Thread
        (_playback, _microphones) = await Task.Run(() =>
            (AudioDevices.Playback(), AudioDevices.Microphones())
        );
    }

    private void OnDevicesChanged()
    {
        if (!_closed)
        {
            _deviceTimer?.Change(s_deviceSettle, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDevicesSettled()
    {
        _ = InvokeAsync(async () =>
        {
            await RefreshDevicesAsync();
            StateHasChanged();
        });
    }

    private async Task ShrinkClipsAsync()
    {
        // The Picked Clips Shrink, Then The Space Is Read Again
        var dialog = await ShrinkDialog.ShowAsync(DialogService);
        await dialog.Result;
        await MeasureSpaceAsync();
    }

    private async Task MeasureSpaceAsync()
    {
        // Walks The Folder, Off The UI Thread
        var folder = Controller.Settings.ClipsDirectory;
        (_space, _originalsBytes) = await Task.Run(() =>
            (ClipLibrary.SpaceOf(folder), ClipLibrary.OriginalsSizeOf(folder))
        );

        // Shrink Clips Is Greyed While No Clip Would Be Listed
        if (Controller.HasHardwareEncoder)
        {
            var clips = await Task.Run(() => Controller.Library.ListAsync(CancellationToken.None));
            _canShrink = clips.Any(clip => ClipLibrary.ShrunkBytesOf(clip) is not null);
        }
    }

    private void SetDeleteOriginals(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { DeleteOriginals = enabled });
    }

    private void SetNotifications(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { Notifications = enabled });
    }

    private async Task DeleteOriginalsAsync()
    {
        // Names The Clips That Lose Their Way Back
        var folder = Controller.Settings.ClipsDirectory;
        _listingOriginals = true;
        IReadOnlyList<ClipInfo> listed;
        try
        {
            listed = await Task.Run(() => Controller.Library.ListAsync(CancellationToken.None));
        }
        finally
        {
            _listingOriginals = false;
        }

        List<ClipInfo> clips = [.. listed.Where(clip => clip.HasOriginal)];
        if (
            !await YesNoDialog.ConfirmAsync(
                DialogService,
                "Delete Kept Originals",
                clips.Count > 0
                    ? "These cut clips can no longer be restored"
                    : "Cut clips can no longer be restored",
                clips: clips
            )
        )
        {
            return;
        }

        var freed = await Task.Run(() => ClipLibrary.DeleteOriginals(folder));
        Snackbar.Add(
            $"Deleted the kept originals, {Formatter.FormatSize(freed)} freed",
            Severity.Success
        );
        await MeasureSpaceAsync();
    }

    #region Audio Devices
    private void SetSystemAudio(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { SystemAudio = enabled });
    }

    private void SetPlaybackDevice(string id)
    {
        // Game And Voice Chat, Or Everything Through A Device
        Controller.UpdateSettings(settings =>
            id == DeviceSelect.FirstChoiceId
                ? settings with
                {
                    OnlyGameAndDiscord = true,
                }
                : settings with
                {
                    OnlyGameAndDiscord = false,
                    SystemAudioDeviceId = id,
                }
        );
    }

    private void SetMicrophone(bool enabled)
    {
        if (!enabled)
        {
            StopMicrophoneTest();
        }

        Controller.UpdateSettings(settings => settings with { Microphone = enabled });
    }

    private async Task SetNoiseCancellationAsync(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { NoiseCancellation = enabled });
        await RestartMicrophoneTestAsync();
    }

    // Only A Game Window Knows Its Game And Voice Apps
    private bool RecordsVoiceChat =>
        Controller.Settings is { GamesOnly: true, SystemAudio: true, OnlyGameAndDiscord: true };

    // Noise Cancellation Cleans The Microphone And Voice Chat
    private bool CleansNothing => !Controller.Settings.Microphone && !RecordsVoiceChat;

    private void SetVoiceVolume(double level)
    {
        Controller.UpdateSettings(settings => settings with { VoiceVolume = level });
    }

    private async Task SetMicrophoneVolumeAsync(double level)
    {
        Controller.UpdateSettings(settings => settings with { MicrophoneVolume = level });
        if (!_closed)
        {
            await RestartMicrophoneTestAsync();
        }
    }

    private async Task SetMicrophoneDevice(string id)
    {
        Controller.UpdateSettings(settings => settings with { MicrophoneDeviceId = id });
        await RestartMicrophoneTestAsync();
    }

    private async Task RestartMicrophoneTestAsync()
    {
        // A Running Test Follows What Was Just Picked
        if (_meter is not null || _testStarting)
        {
            StopMicrophoneTest();
            await ToggleMicrophoneTestAsync();
        }
    }

    private async Task ToggleMicrophoneTestAsync()
    {
        if (_meter is not null || _testStarting)
        {
            StopMicrophoneTest();
            return;
        }

        // Opening The Devices Takes A Moment, Off The UI Thread
        var id = Controller.Settings.MicrophoneDeviceId;
        var noiseCancellation = Controller.Settings.NoiseCancellation;
        var volume = Controller.Settings.MicrophoneVolume;
        var start = ++_testStart;
        _testStarting = true;
        try
        {
            var meter = await Task.Run(() => new MicrophoneMeter(id, noiseCancellation, volume));

            // Stopped Or Left Meanwhile, It Never Starts
            if (start != _testStart)
            {
                meter.Dispose();
                return;
            }

            (_meter, _testStarting) = (meter, false);
            Snackbar.Add(
                "You hear yourself as clips will, headphones avoid an echo",
                Severity.Info
            );
            _ = WarnIfSilentAsync(meter);
            _ = KeepOutOfClipsAsync(meter);
            _ = StopWhenLostAsync(meter);
        }
        catch (Exception exception)
            when (exception
                    is System.Runtime.InteropServices.COMException
                        or InvalidOperationException
                        or ArgumentException
                        or System.ComponentModel.Win32Exception
            )
        {
            s_logger.Warn($"Failed To Test Microphone {exception.GetType().Name}");
            if (start == _testStart)
            {
                _testStarting = false;
                Snackbar.Add(
                    "The microphone could not be opened, check it in Windows",
                    Severity.Warning
                );
            }
        }
    }

    private async Task WarnIfSilentAsync(MicrophoneMeter meter)
    {
        // Three Seconds Of Pure Silence Means Something Blocks It
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (_meter == meter && !meter.HeardSound)
        {
            s_logger.Warn("Microphone Test Heard Only Silence");
            Snackbar.Add(
                "No sound reaches LetsClip from this microphone, check its mute key and Windows privacy settings",
                Severity.Warning
            );
        }
    }

    private async Task KeepOutOfClipsAsync(MicrophoneMeter meter)
    {
        // The Loopback Hears Silence, So No Clip Holds The Test
        while (_meter == meter)
        {
            Controller.Recorder.MuteSystemAudio(s_loopbackMute);
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
    }

    private async Task StopWhenLostAsync(MicrophoneMeter meter)
    {
        // An Unplugged Device Ends The Test, Saying Why
        await meter.Ended;
        if (_meter == meter)
        {
            s_logger.Warn("Microphone Test Lost Its Device");
            Snackbar.Add(
                "The test stopped, check your microphone and output in Windows",
                Severity.Warning
            );
            StopMicrophoneTest();
            StateHasChanged();
        }
    }

    private void StopMicrophoneTest()
    {
        // A Start Still Under Way Is Told It Lost
        _testStart++;
        _testStarting = false;
        _meter?.Dispose();
        _meter = null;
    }
    #endregion

    #region Saving
    private void ToggleSaveSound()
    {
        // Turning It On Plays It, So The Press Answers
        var enabled = !Controller.Settings.SaveSound;
        Controller.UpdateSettings(settings => settings with { SaveSound = enabled });
        _chimeTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (enabled)
        {
            PlaySaveSound();
        }
    }

    private void SetSaveSoundVolume(double level)
    {
        // Zero Turns It Off, The Last Level Stays
        Controller.UpdateSettings(settings =>
            settings with
            {
                SaveSound = level > 0,
                SaveSoundVolume = level > 0 ? level : settings.SaveSoundVolume,
            }
        );
        _chimeTimer ??= new Timer(_ => PlaySaveSound());
        _chimeTimer.Change(
            level > 0 ? s_chimeDelay : Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
    }

    private void PlaySaveSound()
    {
        SaveChime.Play(Controller.Recorder, Controller.Settings.SaveSoundVolume);
    }

    private async Task StartKeysAsync()
    {
        if (_capturingKey)
        {
            return;
        }

        // The Old Hotkey Lets Go So Keys Reach The Page
        (_keysHint, _pendingKey, _capturingKey) = (null, null, true);
        Shell.PauseHotkey();
        _reference ??= DotNetObjectReference.Create(this);
        await JavaScript.CallAsync("letsClip.watchKeys", _reference);
    }

    [JSInvokable]
    public void OnKeys(string code, string key, bool control, bool alt, bool shift, bool meta)
    {
        // Each Press Replaces The Last, A Slip Is Pressed Again
        _pendingKey = Hotkey.FromBrowser(code, key, control, alt, shift, meta);
        _keysHint = _pendingKey is { IsUsable: true } ? null : "Or Pick a Function Key Alone";
        StateHasChanged();
    }

    [JSInvokable]
    public async Task OnKeysDone(bool keep)
    {
        // Enter Keeps The Keys, Escape Or Hiding The Window Cancels
        await (keep ? ConfirmKeysAsync() : CancelKeysAsync());
        StateHasChanged();
    }

    private async Task ConfirmKeysAsync()
    {
        if (_pendingKey is not { IsUsable: true } chosen)
        {
            return;
        }

        await StopKeysAsync();
        if (Shell.ApplyHotkey(chosen))
        {
            Controller.UpdateSettings(settings => settings with { Hotkey = chosen.ToString() });
        }
        else
        {
            // The New Keys Are Taken, The Old Ones Come Back
            RestoreHotkey();
            Snackbar.Add(
                $"{chosen} is taken by another app, kept {Controller.Settings.Hotkey}",
                Severity.Warning
            );
        }
    }

    private async Task CancelKeysAsync()
    {
        await StopKeysAsync();
        _keysHint = null;
        RestoreHotkey();
    }

    private void RestoreHotkey()
    {
        _ = Shell.ApplyHotkey(Hotkey.Parse(Controller.Settings.Hotkey));
    }

    private async Task StopKeysAsync()
    {
        (_capturingKey, _pendingKey) = (false, null);
        await JavaScript.CallAsync("letsClip.stopKeys");
    }
    #endregion

    #region Recording And Storage
    private async Task ResetAsync()
    {
        // Picking Keys Ends First, The Question Takes Keys Too
        if (_capturingKey)
        {
            await CancelKeysAsync();
        }

        if (
            !await YesNoDialog.ConfirmAsync(
                DialogService,
                "Reset to Default",
                "Every setting goes back to its default, the clips folder and games stay"
            )
        )
        {
            return;
        }

        // A Running Test Would Undo It
        StopMicrophoneTest();
        var saved = Controller.Settings.Hotkey;
        var taken = Hotkey.Default.ToString() != saved && !Shell.ApplyHotkey(Hotkey.Default);
        if (taken)
        {
            // Taken Keys Leave The Saved Ones In Place
            RestoreHotkey();
            Snackbar.Add(
                $"{Hotkey.Default} is taken by another app, kept {saved}",
                Severity.Warning
            );
        }

        Controller.UpdateSettings(settings =>
            settings.WithDefaults() with
            {
                Hotkey = taken ? saved : Hotkey.Default.ToString(),
            }
        );
    }

    private void SetGamesOnly(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { GamesOnly = enabled });
    }

    private void SetStartWithWindows(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { StartWithWindows = enabled });
    }

    private async Task PickFolderAsync()
    {
        if (DesktopShell.PickFolder(Controller.Settings.ClipsDirectory) is not { } folder)
        {
            return;
        }

        // The Cache Is Wiped Freely, So Clips Never Live There
        var full = Path.GetFullPath(folder);
        if (FilePaths.IsInside(full, AppInfo.LocalDirectory))
        {
            Snackbar.Add("Pick a folder outside LetsClip's own cache", Severity.Warning);
            return;
        }

        if (!ClipLibrary.CanWriteTo(full))
        {
            Snackbar.Add("LetsClip cannot write there, pick another folder", Severity.Warning);
            return;
        }

        await ChangeFolderAsync(full);
    }

    private async Task UseDefaultFolderAsync()
    {
        await ChangeFolderAsync(null);
    }

    private static string Plural(int count, string noun)
    {
        return $"{count} {noun}{(count == 1 ? "" : "s")}";
    }

    private async Task ChangeFolderAsync(string? folder)
    {
        // Every Clip Moves Along, The Folder Changes Once There
        var from = Controller.Settings.ClipsDirectory;
        var to = folder ?? AppInfo.DefaultClipsDirectory;
        var bytes = await Task.Run(() => ClipLibrary.BytesToMove(from));
        if (!FilePaths.AreSame(from, to) && bytes > 0)
        {
            if (Controller.Exports.IsBusy)
            {
                Snackbar.Add(
                    "Wait for the export to finish, then change the folder",
                    Severity.Warning
                );
                return;
            }

            if (!ClipLibrary.HasRoomFor(to, from, bytes))
            {
                Snackbar.Add(
                    $"There is no room there for {Formatter.FormatSize(bytes)} of clips",
                    Severity.Warning
                );
                return;
            }

            // A Move That Broke Off Keeps The Old Folder
            if (await MoveDialog.MoveAsync(DialogService, from, to) is not var (moved, failed))
            {
                Snackbar.Add(
                    $"The clips could not be moved, they stay in {from}",
                    Severity.Warning
                );
                return;
            }

            Snackbar.Add(
                failed > 0
                    ? $"Moved {Plural(moved, "clip")}, {Plural(failed, "file")} in use stayed in {from}"
                    : $"Moved {Plural(moved, "clip")} to {to}",
                failed > 0 ? Severity.Warning : Severity.Success
            );
        }

        Controller.UpdateSettings(settings => settings with { ClipsFolder = folder });
        await MeasureSpaceAsync();
    }

    private void OpenFolder()
    {
        Explorer.OpenFolder(Controller.Settings.ClipsDirectory);
    }

    private static void OpenStorageSettings()
    {
        Explorer.Open("ms-settings:storagesense");
    }
    #endregion

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        _closed = true;
        _deviceWatch?.Dispose();
        _deviceTimer?.Dispose();
        Controller.Changed -= OnChanged;
        Shell.HotkeyChanged -= OnChanged;
        StopMicrophoneTest();

        // Leaving Mid Pick Restores The Hotkey And Stops Listening
        if (_capturingKey)
        {
            RestoreHotkey();
            _ = StopKeysAsync();
        }

        _reference?.Dispose();
        _chimeTimer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
