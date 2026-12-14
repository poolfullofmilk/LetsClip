using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Desktop;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Pages;

public partial class Settings : IDisposable
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private const string VoiceText =
        "Say \"clip that\" to save, your microphone is only heard on this PC";

    // A Slid Volume Plays Once Settled, Restarts Cut The Chime
    private static readonly TimeSpan s_chimeDelay = TimeSpan.FromMilliseconds(300);

    // Renewed Each Second, So A Restarted Session Is Muted Too
    private static readonly TimeSpan s_loopbackMute = TimeSpan.FromSeconds(2);

    // One Plug Fires Several Events, One Refresh Follows
    private static readonly TimeSpan s_deviceSettle = TimeSpan.FromMilliseconds(400);

    // A Slid Microphone Volume Restarts A Running Test Once
    private static readonly TimeSpan s_testSettle = TimeSpan.FromMilliseconds(400);

    // The Tab A Fix Opens: Recording, Saving, Sharing, Audio
    [Parameter]
    public int Tab { get; set; }

    public const string SavingRoute = "settings/1";

    public const string SharingRoute = "settings/2";

    private int _tab;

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
    private Timer? _testTimer;
    private bool _capturingKey;
    private bool _changingFolder;
    private Hotkey? _pendingKey;
    private string? _keysHint;
    private (long Used, long Free)? _space;
    private bool? _canShrink;

    // The Level A Press Gives Back, The Default Until One Was Muted
    private static double s_voiceLevel = new UserSettings().VoiceVolume;
    private static double s_microphoneLevel = new UserSettings().MicrophoneVolume;

    // The Keys Reset Kept Because The Default Was Taken
    private static string? s_keptHotkey;

    // A Blank Line While Measuring, So The Row Keeps Its Height
    private string SpaceText =>
        _space is var (used, free)
            ? $"{Formatter.FormatSize(used)} used, {Formatter.FormatSize(free)} free"
            : " ";

    private bool IsAlmostFull =>
        _space is var (_, free)
        && ProblemChips.IsAlmostFull(
            free,
            Controller.ReplayBytes(Controller.Settings.ReplaySeconds)
        );

    private string ClipsFolderText => FilePaths.ShownPath(Controller.Settings.ClipsDirectory);

    // The Saved Keys, Or While Picking The Last Keys Pressed
    private string HotkeyButtonText =>
        !_capturingKey ? Shell.HotkeyText : _pendingKey?.ToString() ?? "Waiting for Keys";

    // A Key Needing A Modifier While Picking, Else Taken Keys
    private string? HotkeyChipText =>
        _capturingKey ? (_keysHint is null ? null : "Add Ctrl, Alt or Win")
        : Shell.HotkeyProblem is null ? null
        : "Taken by Another App";

    private string HotkeyChipTooltip => _capturingKey ? _keysHint ?? "" : "Change Hotkey";

    // Keys Reset Kept While The Default Was Taken Count As The Default
    private bool IsDefault
    {
        get
        {
            var settings = Controller.Settings;
            return settings.WithDefaults() with { Hotkey = settings.Hotkey } == settings
                && (
                    settings.Hotkey == Hotkey.Default.ToString() || settings.Hotkey == s_keptHotkey
                );
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        // A Fix Chip Opens Its Tab Like A Press
        await ShowTabAsync(Tab);
    }

    private async Task ShowTabAsync(int tab)
    {
        // Leaving A Tab Ends Its Microphone Test And Key Picking
        if (tab == _tab)
        {
            return;
        }

        _tab = tab;
        StopMicrophoneTest();
        if (_capturingKey)
        {
            await CancelKeysAsync();
        }
    }

    protected override async Task OnInitializedAsync()
    {
        // The Tab Opens At Once, Not Once The Devices Are Read
        _tab = Tab;
        Controller.Changed += OnChanged;
        Shell.HotkeyChanged += OnChanged;
        Shell.WindowClosed += OnWindowClosed;

        // A Save, A Change In Explorer Or Showing The Window Moves The Space
        Controller.Recorder.ClipSaved += OnClipSaved;
        Controller.Library.Changed += OnSpaceChanged;
        if (System.Windows.Application.Current.MainWindow is { } window)
        {
            window.IsVisibleChanged += OnVisibleChanged;
        }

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
        await FinishDeletesAsync();
        var dialog = await ShrinkDialog.ShowAsync(DialogService);
        await dialog.Result;
        await MeasureSpaceAsync();
    }

    private async Task FinishDeletesAsync()
    {
        Snackbar.Clear();
        await Clips.FinishDeletesAsync();
    }

    private void OnWindowClosed()
    {
        // A Test Would Go On Unseen, Muting System Audio In Every Clip
        _ = InvokeAsync(() =>
        {
            StopMicrophoneTest();
            StateHasChanged();
        });
    }

    private void OnClipSaved(ClipInfo clip)
    {
        OnSpaceChanged();
    }

    private void OnVisibleChanged(
        object sender,
        System.Windows.DependencyPropertyChangedEventArgs shown
    )
    {
        if (shown.NewValue is true)
        {
            OnSpaceChanged();
        }
    }

    private void OnSpaceChanged()
    {
        _ = InvokeAsync(async () =>
        {
            await MeasureSpaceAsync();
            StateHasChanged();
        });
    }

    private async Task MeasureSpaceAsync()
    {
        // Walks The Folder, Off The UI Thread
        var folder = Controller.Settings.ClipsDirectory;
        _space = await Task.Run(() => ClipLibrary.SpaceOf(folder));

        // The App Bar's Disk Chip Follows What Was Read Here
        ProblemChips.Remeasure();

        // Shrink Clips Is Greyed While No Clip Would Be Listed
        if (Controller.HasHardwareEncoder)
        {
            var clips = await Task.Run(() => Controller.Library.ListAsync(CancellationToken.None));
            _canShrink = clips.Any(clip => ClipLibrary.ShrunkBytesOf(clip) is not null);
        }
    }

    private void SetSaveByVoice(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { SaveByVoice = enabled });
        StopTestIfUnheard();
    }

    private void SetCloudSeconds(int seconds)
    {
        Controller.UpdateSettings(settings => settings with { CloudSeconds = seconds });
    }

    private void SetNotifications(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { Notifications = enabled });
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
        Controller.UpdateSettings(settings => settings with { Microphone = enabled });
        StopTestIfUnheard();
    }

    // Recorded, Or Listened To For Clip That Even While Not Recorded
    private bool HearsMicrophone =>
        Controller.Settings.Microphone || Controller.Settings.SaveByVoice;

    private void StopTestIfUnheard()
    {
        // Nothing Hears The Microphone Any More, So Its Test Ends
        if (!HearsMicrophone)
        {
            StopMicrophoneTest();
        }
    }

    private async Task SetNoiseCancellationAsync(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { NoiseCancellation = enabled });
        await RestartMicrophoneTestAsync();
    }

    private string SystemAudioText =>
        PicksVoiceChat
            ? "Your game and voice chat, without music or other apps"
            : "Everything this output plays";

    // Only A Game Window Knows Its Game And Voice Apps
    private bool PicksVoiceChat =>
        Controller.Settings is { GamesOnly: true, OnlyGameAndDiscord: true };

    // The Pick Shows Greyed Too, Only Its Volume Waits For The Switch
    private bool RecordsVoiceChat => PicksVoiceChat && Controller.Settings.SystemAudio;

    // Noise Cancellation Cleans The Microphone And Voice Chat
    private bool CleansNothing => !Controller.Settings.Microphone && !RecordsVoiceChat;

    private void ToggleVoiceVolume()
    {
        // A Press Mutes, The Next Gives The Level It Muted Back
        if (Controller.Settings.VoiceVolume > 0)
        {
            s_voiceLevel = Controller.Settings.VoiceVolume;
        }

        SetVoiceVolume(Controller.Settings.VoiceVolume > 0 ? 0 : s_voiceLevel);
    }

    private void SetVoiceVolume(double level)
    {
        Controller.UpdateSettings(settings => settings with { VoiceVolume = level });
    }

    private void ToggleMicrophoneVolume()
    {
        if (Controller.Settings.MicrophoneVolume > 0)
        {
            s_microphoneLevel = Controller.Settings.MicrophoneVolume;
        }

        SetMicrophoneVolume(Controller.Settings.MicrophoneVolume > 0 ? 0 : s_microphoneLevel);
    }

    private void SetMicrophoneVolume(double level)
    {
        Controller.UpdateSettings(settings => settings with { MicrophoneVolume = level });
        _testTimer ??= new Timer(_ => _ = InvokeAsync(RestartMicrophoneTestAsync));
        _testTimer.Change(s_testSettle, Timeout.InfiniteTimeSpan);
    }

    private async Task SetMicrophoneDeviceAsync(string id)
    {
        Controller.UpdateSettings(settings => settings with { MicrophoneDeviceId = id });
        await RestartMicrophoneTestAsync();
    }

    // From The Press Until Stopped, A Start Under Way Included
    private bool Testing() => _meter is not null || _testStarting;

    private async Task RestartMicrophoneTestAsync()
    {
        // A Running Test Follows What Was Just Picked, Without The Hint
        if (Testing())
        {
            StopMicrophoneTest();
            await StartMicrophoneTestAsync(pressed: false);
        }
    }

    private async Task ToggleMicrophoneTestAsync()
    {
        if (Testing())
        {
            StopMicrophoneTest();
            return;
        }

        await StartMicrophoneTestAsync(pressed: true);
    }

    private async Task StartMicrophoneTestAsync(bool pressed)
    {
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
            if (pressed)
            {
                Snackbar.Add(
                    "You hear yourself as clips will, headphones avoid an echo",
                    Severity.Info
                );
            }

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
            s_logger.Warn($"Failed To Test A Microphone: Error={exception.GetType().Name}");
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
            s_logger.Warn("Failed To Test A Microphone: Reason=Heard Only Silence");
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
            s_logger.Warn("Failed To Test A Microphone: Reason=Lost Its Device");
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

    #region Recording And Clips Folder
    private async Task ResetAsync()
    {
        // Picking Keys Ends First, The Question Takes Keys Too
        if (_capturingKey)
        {
            await CancelKeysAsync();
        }

        if (
            !await ConfirmDialog.AskAsync(
                DialogService,
                "Reset to Default",
                "Every setting goes back to its default, the clips folder, games, Discord and the cloud stay",
                removes: true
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

        s_keptHotkey = taken ? saved : null;
        Controller.UpdateSettings(settings =>
            settings.WithDefaults() with
            {
                Hotkey = taken ? saved : Hotkey.Default.ToString(),
            }
        );

        // Written At Once, An Exit Right After Keeps It
        await Task.Run(Controller.FlushSettings);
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
        // One Change At A Time, Never While A Copy Or Upload Reads The Clips
        if (_changingFolder)
        {
            return;
        }

        if (
            (
                Controller.Exports.Running
                ?? (Controller.Exports.Waiting is [var first, ..] ? first : null)
            ) is
            { } busy
        )
        {
            var work = busy.Cloud is not null || busy.Send is not null ? "upload" : "copy";
            Snackbar.Add(
                $"Wait for the {work} to finish, then change the folder",
                Severity.Warning
            );
            return;
        }

        if (DesktopShell.PickFolder(Controller.Settings.ClipsDirectory) is not { } folder)
        {
            return;
        }

        // LetsClip's Own Folders Get Deleted, Clips Never Live There
        var full = Path.GetFullPath(folder);
        if (
            Paths.IsInside(full, AppInfo.LocalDirectory)
            || Paths.IsInside(full, Updater.App.InstallDirectory)
            || Paths.IsInside(full, Path.Combine(AppInfo.DataDirectory, "WebView2"))
        )
        {
            Snackbar.Add("Pick a folder outside LetsClip's own folders", Severity.Warning);
            return;
        }

        // A Subfolder Would Turn Every Clip Into An Export
        var current = Controller.Settings.ClipsDirectory;
        if (!Paths.AreSame(full, current) && Paths.IsInside(full, current))
        {
            Snackbar.Add("Pick a folder outside the clips folder", Severity.Warning);
            return;
        }

        if (!ClipLibrary.CanWriteTo(full))
        {
            Snackbar.Add("LetsClip cannot write there, pick another folder", Severity.Warning);
            return;
        }

        // A Double Click Never Starts A Second Move
        _changingFolder = true;
        try
        {
            await MoveToAsync(full);
        }
        finally
        {
            _changingFolder = false;
        }
    }

    private static string Plural(int count, string noun)
    {
        return $"{count} {noun}{(count == 1 ? "" : "s")}";
    }

    private async Task MoveToAsync(string to)
    {
        var from = Controller.Settings.ClipsDirectory;
        if (!Paths.AreSame(from, to))
        {
            // Every Clip Moves Along, Waiting Deletes Finish First
            await FinishDeletesAsync();
            var bytes = await Task.Run(() => ClipLibrary.BytesToMove(from));
            if (bytes > 0)
            {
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
                        $"The clips could not be moved, they stay in {FilePaths.ShownPath(from)}",
                        Severity.Warning
                    );
                    return;
                }

                Snackbar.Add(
                    failed > 0
                        ? $"Moved {Plural(moved, "clip")}, {Plural(failed, "file")} in use stayed in {FilePaths.ShownPath(from)}"
                        : $"Moved {Plural(moved, "clip")} to {FilePaths.ShownPath(to)}",
                    failed > 0 ? Severity.Warning : Severity.Success
                );
            }
            else
            {
                // Cloud Cards Are Details Alone, They Move Without A Dialog
                try
                {
                    await Task.Run(() =>
                        ClipLibrary.MoveAllAsync(from, to, new Progress<(long, long)>())
                    );
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException)
                {
                    Snackbar.Add(
                        $"The clips could not be moved, they stay in {FilePaths.ShownPath(from)}",
                        Severity.Warning
                    );
                    return;
                }
            }
        }

        // The Usual Folder Is Kept As No Pick
        var picked = Paths.AreSame(to, AppInfo.DefaultClipsDirectory) ? null : to;
        Controller.UpdateSettings(settings => settings with { ClipsFolder = picked });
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
        Shell.WindowClosed -= OnWindowClosed;
        Controller.Recorder.ClipSaved -= OnClipSaved;
        Controller.Library.Changed -= OnSpaceChanged;
        if (System.Windows.Application.Current.MainWindow is { } window)
        {
            window.IsVisibleChanged -= OnVisibleChanged;
        }

        StopMicrophoneTest();

        // Leaving Mid Pick Restores The Hotkey And Stops Listening
        if (_capturingKey)
        {
            RestoreHotkey();
            _ = StopKeysAsync();
        }

        _reference?.Dispose();
        _chimeTimer?.Dispose();
        _testTimer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
