using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Desktop;
using LetsShared.Desktop.Updates;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Pages;

public partial class Settings : IDisposable
{
    private const string GameAndVoiceText = "Game and Voice Chat";
    private const string AllAudioText = "All Audio";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly TimeSpan s_chimeDelay = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan s_deviceSettle = TimeSpan.FromMilliseconds(400);

    [Parameter]
    public int Tab { get; set; }

    public const string Route = "Settings";

    public const string SavingRoute = $"{Route}/1";

    public const string SharingRoute = $"{Route}/2";

    private int _tab;

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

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
    private bool _changingFolder;
    private Hotkey? _pendingKey;
    private string? _keysHint;
    private (long Clips, long Used, long Free)? _space;
    private bool _hasDeleted = true;

    private bool IsAlmostFull =>
        _space is var (_, _, free)
        && ProblemChips.IsAlmostFull(
            free,
            Controller.ReplayBytes(Controller.Settings.ReplaySeconds)
        );

    private string ClipsFolderText => Paths.Shown(Controller.Settings.ClipsDirectory);

    private string HotkeyButtonText =>
        !_capturingKey ? Shell.HotkeyText : _pendingKey?.ToString() ?? "Waiting for Keys";

    private string? HotkeyChipText =>
        _capturingKey
            ? _keysHint is null
                ? null
                : _pendingKey is null
                    ? "Pick Another Key"
                    : "Add Ctrl, Alt or Win"
            : Shell.HotkeyProblem is null
                ? null
                : "Taken by Another App";

    private string HotkeyChipTooltip => _capturingKey ? _keysHint ?? "" : "Change Hotkey";

    private bool IsDefault => Controller.Settings.WithChoicesOf(new()) == Controller.Settings;

    private bool SaveByVoiceDisabled => !Controller.Settings.SaveByVoice && _microphones is [];

    private bool NothingDeleted() => !_hasDeleted && Clips.PendingDeletes is [];

    private bool SystemAudioDisabled => !Controller.Settings.SystemAudio && _playback is [];

    private bool RecordedAudioDisabled => !Controller.Settings.SystemAudio || _playback is [];

    private string? RecordedAudioDetail =>
        !Controller.Settings.SystemAudio && _playback is not [] ? "Not Used" : null;

    private bool PicksVoiceChat =>
        Controller.Settings is { GamesOnly: true, OnlyGameAndDiscord: true };

    private bool RecordsVoiceChat => PicksVoiceChat && Controller.Settings.SystemAudio;

    private bool MicrophoneDisabled => !Controller.Settings.Microphone && _microphones is [];

    private bool HearsMicrophone =>
        Controller.Settings.Microphone || Controller.Settings.SaveByVoice;

    private bool TestDisabled =>
        !Testing() && (!HearsMicrophone || _microphones is [] || _playback is []);

    private bool NoiseCancellationDisabled =>
        Controller.Settings is { NoiseCancellation: false, Microphone: false } && !RecordsVoiceChat;

    private void OnLocationChanged(object? sender, LocationChangedEventArgs location)
    {
        if (!_closed)
        {
            _ = InvokeAsync(async () =>
            {
                await ShowTabAsync(Tab);
                StateHasChanged();
            });
        }
    }

    private async Task ShowTabAsync(int tab)
    {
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
        _tab = Tab;
        Controller.Changed += OnChanged;
        Shell.HotkeyChanged += OnChanged;

        NavigationManager.LocationChanged += OnLocationChanged;
        Controller.Library.Changed += OnSpaceChanged;
        Clips.ClipsChanged += OnSpaceChanged;
        if (System.Windows.Application.Current.MainWindow is { } window)
        {
            window.IsVisibleChanged += OnVisibleChanged;
            window.Activated += OnActivated;
        }

        _deviceTimer = new Timer(_ => OnDevicesSettled());
        _deviceWatch = await Task.Run(() => AudioDevices.WatchChanges(OnDevicesChanged));
        if (_closed)
        {
            _deviceWatch.Dispose();
        }

        await RefreshDevicesAsync();
        await MeasureSpaceAsync();
    }

    private async Task RefreshDevicesAsync()
    {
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

    private void OnVisibleChanged(
        object sender,
        System.Windows.DependencyPropertyChangedEventArgs shown
    )
    {
        if (shown.NewValue is false)
        {
            _ = InvokeAsync(() =>
            {
                StopMicrophoneTest();
                StateHasChanged();
            });
        }
    }

    private void OnActivated(object? sender, EventArgs activated)
    {
        OnSpaceChanged();
    }

    private void OnSpaceChanged()
    {
        _ = InvokeAsync(async () =>
        {
            if (System.Windows.Application.Current.MainWindow is { IsVisible: true })
            {
                await MeasureSpaceAsync();
                StateHasChanged();
            }
        });
    }

    private async Task MeasureSpaceAsync()
    {
        (_space, _hasDeleted) = await Task.Run(() =>
        {
            var folder = Controller.Library.FindFolder();
            return (ClipLibrary.SpaceOf(folder), ClipLibrary.DeletedFrom(folder) is not []);
        });

        ProblemChips.Remeasure();
    }

    private static string SpaceShares(long clips, long used, long free)
    {
        var whole = Math.Max(used + free, 1.0);
        return FormattableString.Invariant(
            $"--clips:max({(clips > 0 ? 4 : 0)}px,{100 * clips / whole:0.##}%);--used:{100 * used / whole:0.##}%"
        );
    }

    private void SetSaveByVoice(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { SaveByVoice = enabled });
        StopTestIfUnheard();
    }

    #region Audio Devices
    private string RecordedAudioText(bool onlyGameAndVoice)
    {
        return _playback is [] ? "No Output Device Detected"
            : onlyGameAndVoice ? GameAndVoiceText
            : AllAudioText;
    }

    private void SetMicrophone(bool enabled)
    {
        Controller.UpdateSettings(settings => settings with { Microphone = enabled });
        StopTestIfUnheard();
    }

    private void StopTestIfUnheard()
    {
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

    private void ToggleVoiceVolume()
    {
        Controller.UpdateSettings(settings => settings with { VoiceMuted = !settings.VoiceMuted });
    }

    private void SetVoiceVolume(double level)
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                VoiceMuted = level <= 0,
                VoiceVolume = level > 0 ? level : settings.VoiceVolume,
            }
        );
    }

    private void ToggleMicrophoneVolume()
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                MicrophoneMuted = !settings.MicrophoneMuted,
            }
        );
        _meter?.SetVolume(Controller.Settings.MicrophoneLevel);
    }

    private void SetMicrophoneVolume(double level)
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                MicrophoneMuted = level <= 0,
                MicrophoneVolume = level > 0 ? level : settings.MicrophoneVolume,
            }
        );
        _meter?.SetVolume(Controller.Settings.MicrophoneLevel);
    }

    private async Task SetMicrophoneDeviceAsync(string id)
    {
        Controller.UpdateSettings(settings => settings with { MicrophoneDeviceId = id });
        await RestartMicrophoneTestAsync();
    }

    private bool Testing() => _meter is not null || _testStarting;

    private async Task RestartMicrophoneTestAsync()
    {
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
        var id = Controller.Settings.MicrophoneDeviceId;
        var noiseCancellation = Controller.Settings.NoiseCancellation;
        var volume = Controller.Settings.MicrophoneLevel;
        var start = ++_testStart;
        _testStarting = true;
        try
        {
            var meter = await Task.Run(() => new MicrophoneMeter(id, noiseCancellation, volume));

            if (start != _testStart)
            {
                meter.Dispose();
                return;
            }

            (_meter, _testStarting) = (meter, false);
            meter.SetVolume(Controller.Settings.MicrophoneLevel);
            if (pressed)
            {
                Snackbar.Add("Wear headphones to hear yourself without an echo", Severity.Info);
            }

            _ = WarnIfSilentAsync(meter);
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
                    "The microphone could not be opened so check it in Windows",
                    Severity.Warning
                );
            }
        }
    }

    private async Task WarnIfSilentAsync(MicrophoneMeter meter)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (_meter == meter && !meter.HeardSound)
        {
            s_logger.Warn("Failed To Test A Microphone: Reason=Heard Only Silence");
            Snackbar.Add(
                "This microphone is silent so check its mute key and Windows privacy settings",
                Severity.Warning
            );
        }
    }

    private async Task StopWhenLostAsync(MicrophoneMeter meter)
    {
        await meter.Ended;
        if (_meter == meter)
        {
            s_logger.Warn("Failed To Test A Microphone: Reason=Lost Its Device");
            Snackbar.Add(
                "The test stopped so check your microphone and output in Windows",
                Severity.Warning
            );
            StopMicrophoneTest();
            StateHasChanged();
        }
    }

    private void StopMicrophoneTest()
    {
        _testStart++;
        _testStarting = false;
        _meter?.Dispose();
        _meter = null;
    }
    #endregion

    #region Saving
    private void ToggleSaveSound()
    {
        var enabled = !Controller.Settings.SaveSound;
        Controller.UpdateSettings(settings => settings with { SaveSound = enabled });
        _chimeTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (enabled)
        {
            SaveChime.Play(Controller);
        }
    }

    private static string? DetailOf(SaveTone tone)
    {
        return tone == new UserSettings().SaveTone ? "Default" : null;
    }

    private void SetSaveTone(SaveTone tone)
    {
        Controller.UpdateSettings(settings => settings with { SaveTone = tone });
        SaveChime.Play(Controller);
    }

    private void SetSaveSoundVolume(double level)
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                SaveSound = level > 0,
                SaveSoundVolume = level > 0 ? level : settings.SaveSoundVolume,
            }
        );
        _chimeTimer ??= new Timer(_ => SaveChime.Play(Controller));
        _chimeTimer.Change(
            level > 0 ? s_chimeDelay : Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
    }

    private async Task StartKeysAsync()
    {
        if (_capturingKey)
        {
            return;
        }

        (_keysHint, _pendingKey, _capturingKey) = (null, null, true);
        Shell.PauseHotkey();
        _reference ??= DotNetObjectReference.Create(this);
        await JavaScript.CallAsync("letsClip.watchKeys", _reference);
    }

    [JSInvokable]
    public void OnKeys(string code, string key, bool control, bool alt, bool shift, bool meta)
    {
        _pendingKey = Hotkey.FromBrowser(code, key, control, alt, shift, meta);
        _keysHint = _pendingKey is { IsUsable: true } ? null : "Or Pick a Function Key Alone";
        StateHasChanged();
    }

    [JSInvokable]
    public async Task OnKeysDone(bool keep)
    {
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
            RestoreHotkey();
            Snackbar.Add(
                $"{chosen} is taken by another app so {Controller.Settings.Hotkey} stays",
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

    #region Reset And Clips Folder
    private async Task ResetAsync()
    {
        StopMicrophoneTest();
        var before = Controller.Settings;
        await ChooseAsync(new UserSettings());
        Snackbar.AddUndo(
            "Reset everything but the clips folder, games, Discord and the cloud",
            () => InvokeAsync(() => ChooseAsync(before))
        );
    }

    private async Task ChooseAsync(UserSettings choices)
    {
        if (_capturingKey)
        {
            await CancelKeysAsync();
        }

        var saved = Controller.Settings.Hotkey;
        var wanted = Hotkey.Parse(choices.Hotkey);
        var taken = choices.Hotkey != saved && !Shell.ApplyHotkey(wanted);
        if (taken)
        {
            RestoreHotkey();
            Snackbar.Add($"{wanted} is taken by another app so {saved} stays", Severity.Warning);
        }

        Controller.UpdateSettings(settings =>
            settings.WithChoicesOf(choices) with
            {
                Hotkey = taken ? saved : choices.Hotkey,
            }
        );
        StopTestIfUnheard();

        await Task.Run(Controller.FlushSettings);
    }

    private async Task PickFolderAsync()
    {
        if (_changingFolder)
        {
            return;
        }

        var busy = Controller.Exports.Running
            ?? (Controller.Exports.Waiting is [var first, ..] ? first : null);
        var work = busy is not null
            ? busy.Cloud is not null || busy.Send is not null
                ? "upload"
                : "copy"
            : CloudUpload.IsDownloading
                ? "download"
                : Clips.IsSavingAny
                    ? "save"
                    : Controller.Library.IsMoving
                        ? "move"
                        : null;
        if (work is not null)
        {
            Snackbar.Add(
                $"Wait for the {work} to finish before changing the folder",
                Severity.Warning
            );
            return;
        }

        if (DesktopShell.PickFolder(Controller.Settings.ClipsDirectory) is not { } folder)
        {
            return;
        }

        var full = Path.GetFullPath(folder);
        if (
            Paths.IsInside(full, AppInfo.LocalDirectory)
            || Paths.IsInside(full, Updater.App.InstallDirectory)
            || Paths.IsInside(full, AppInfo.WebViewDirectory)
        )
        {
            Snackbar.Add(
                $"Pick a folder outside {AppInfo.DisplayName}'s own folders",
                Severity.Warning
            );
            return;
        }

        var current = Controller.Settings.ClipsDirectory;
        if (!Paths.AreSame(full, current) && Paths.IsInside(full, current))
        {
            Snackbar.Add("Pick a folder outside the clips folder", Severity.Warning);
            return;
        }

        if (!ClipLibrary.CanWriteTo(full))
        {
            Snackbar.Add(
                $"{AppInfo.DisplayName} cannot write there so pick another folder",
                Severity.Warning
            );
            return;
        }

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
        if (Paths.AreSame(from, to))
        {
            return;
        }

        var isAway = !Directory.Exists(from);
        await Clips.FinishDeletesAsync(Snackbar);
        var bytes = await Task.Run(() => ClipLibrary.BytesToMove(from));
        if (bytes > 0 && !ClipLibrary.HasRoomFor(to, from, bytes))
        {
            Snackbar.Add(
                $"There is no room there for {Formatter.FormatSize(bytes)} of clips",
                Severity.Warning
            );
            return;
        }

        (int Moved, int Failed)? result;
        try
        {
            result =
                bytes > 0
                    ? await MoveDialog.MoveAsync(DialogService, to)
                    : await Task.Run(() => Controller.MoveClipsAsync(from, to));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            result = null;
        }

        if (result is not var (moved, failed))
        {
            Snackbar.Add(
                $"The clips could not be moved and stay in {Paths.Shown(from)}",
                Severity.Warning
            );
            return;
        }

        if (moved > 0 || failed > 0)
        {
            Snackbar.Add(
                failed > 0
                    ? $"Moved {Plural(moved, "clip")} and moves {Plural(failed, "file")} in use at the next start"
                    : $"Moved {Plural(moved, "clip")} to {Paths.Shown(to)}",
                failed > 0 ? Severity.Warning : Severity.Success
            );
        }
        else if (isAway)
        {
            Snackbar.Add(
                "The clips in the old folder follow at the next start once it is back",
                Severity.Info
            );
        }

        await MeasureSpaceAsync();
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
        NavigationManager.LocationChanged -= OnLocationChanged;
        Controller.Library.Changed -= OnSpaceChanged;
        Clips.ClipsChanged -= OnSpaceChanged;
        if (System.Windows.Application.Current.MainWindow is { } window)
        {
            window.IsVisibleChanged -= OnVisibleChanged;
            window.Activated -= OnActivated;
        }

        StopMicrophoneTest();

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
