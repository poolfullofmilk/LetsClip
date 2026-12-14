using System.ComponentModel;
using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Games;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Desktop.Updates;
using NLog;

namespace LetsClip.Services.Capture;

public sealed class CaptureController : IDisposable
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // Presses Closer Than This Are One, Hammering Saves One Clip
    private static readonly TimeSpan s_pressGap = TimeSpan.FromSeconds(2);
    private long _lastPress;

    // Failures In A Row Wait Longer, At Most A Minute
    private static readonly int[] s_retrySeconds = [2, 5, 15, 30, 60];

    // Failures In A Row Kept Out Of Sight
    private const int QuietFailures = 4;

    // Retries Come Within Two Minutes, Later Ones Count Anew
    private static readonly TimeSpan s_failuresForgotten = TimeSpan.FromMinutes(5);

    // Settings Changed In A Burst Restart Capture Once
    private static readonly TimeSpan s_settle = TimeSpan.FromSeconds(2);

    // Settings Changed In A Burst Reach The Disk Once
    private static readonly TimeSpan s_writeSettle = TimeSpan.FromMilliseconds(300);

    // A Session Lost To A Display Change Restarts Soon
    private static readonly TimeSpan s_displayGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_displayRetry = TimeSpan.FromSeconds(0.5);

    // Cloud Sync Soon After A Start, Then Every Ten Minutes
    private static readonly TimeSpan s_firstSync = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_syncEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_syncLimit = TimeSpan.FromSeconds(30);
    private long _displaysChanged;

    private readonly Lock _gate = new();
    private readonly Lock _registering = new();

    // Written In Turn, Always The Newest, Off The Window's Thread
    private readonly Lock _writing = new();
    private UserSettings? _unwritten;
    private int _writes;

    // Starts And Stops Run One At A Time, Whoever Asks
    private readonly SemaphoreSlim _steps = new(1, 1);
    private readonly CancellationTokenSource _closing = new();

    // One Cloud Sync At A Time
    private readonly SemaphoreSlim _syncing = new(1, 1);
    private int _syncAsks;
    private readonly Timer _cloudSync;

    // A Recorded Game's Own Monitor Sets Its Limits
    private MonitorInfo? _gameMonitor;

    // The Window Last Asked For, Skipped When Windows Refuses It
    private nint _wantedWindow;

    // A Game Windows Refused, Twice In A Row Is A Lasting Problem
    private string? _refusedGame;
    private volatile int _refusals;

    // Presses From The Press To Their Save's End, Waits Included
    private int _presses;
    private CaptureHolds _holds;
    private string? _lastGame;
    private IReadOnlyDictionary<string, AddedGame>? _installedGames;

    // App Names, Redone When Settings Or The Scan Change
    private (UserSettings Settings, object Installed, HashSet<string> Names)? _apps;
    private int _failures;
    private long _lastFailure;
    private int _retry;
    private int _settings;
    private int _settled;
    private volatile bool _quietRetry;
    private readonly Lazy<bool> _hasHardwareEncoder = new(() =>
        VideoEncoders.Candidates().Any(encoder => encoder.IsHardware)
    );

    public CaptureController()
    {
        Settings = UserSettings.Load();
        Library = new ClipLibrary(Settings.ClipsDirectory)
        {
            ShowsCloud = Settings.CloudUser is not null,
        };
        Recorder = new ReplayRecorder(Library);
        Recorder.Failed += failure => _ = RetryAsync(failure);
        Games.GameChanged += name => _ = OnGameChangedAsync(name);
        Games.MayTakeOver = () => Recorder.RecordingSince is null && !IsSaving;
        Games.WindowChanged += () => _ = StepAsync(null);
        RefreshMonitors();
        _ = ScanGamesAsync();

        Exports.Finished += LearnDiscordLimit;
        CloudUpload.Renewed += KeepCloudKey;

        // Uploads And Removals Of Other PCs Show Here, Ours There
        Exports.Finished += outcome => _ = outcome.Link is null ? null : SyncCloudAsync();
        _cloudSync = new Timer(_ => _ = SyncCloudAsync(), null, s_firstSync, s_syncEvery);
    }

    public async Task SyncCloudAsync()
    {
        if (Settings.CloudToken is null)
        {
            return;
        }

        // One Runs, One Waits, Later Asks Join The Wait
        if (Interlocked.Increment(ref _syncAsks) > 2)
        {
            Interlocked.Decrement(ref _syncAsks);
            return;
        }

        await _syncing.WaitAsync();
        try
        {
            // Read Once Its Turn Comes, A Renewed Key Included
            if (Settings.CloudToken is { } token)
            {
                using var limit = new CancellationTokenSource(s_syncLimit);
                await Task.Run(() => Library.SyncCloudAsync(token, limit.Token));
            }
        }
        catch (Exception exception)
        {
            // A Failed Sync Never Ends LetsClip, The Next Tries Again
            s_logger.Warn($"Failed To Sync With The Cloud: Error={exception.GetType().Name}");
        }
        finally
        {
            Interlocked.Decrement(ref _syncAsks);
            _syncing.Release();
        }
    }

    private void KeepCloudKey(string used, string? renewed)
    {
        // Renewed It Lasts Longer, Refused The Account Waits Signed Out
        UpdateSettings(settings =>
            settings.CloudToken != used ? settings
            : renewed is null ? settings with { CloudToken = null }
            : settings with { CloudToken = renewed }
        );
    }

    private void LearnDiscordLimit(ExportOutcome outcome)
    {
        // What The Channel Took Or Refused, Later Uploads Fit
        if (
            outcome.Request.Send is not { } send
            || send.Webhook != Settings.DiscordWebhook
            || outcome is { SentLimit: null, RefusedLimit: null }
        )
        {
            return;
        }

        UpdateSettings(settings =>
            settings.WithDiscordAnswer(outcome.SentLimit, outcome.RefusedLimit)
        );
    }

    public event Action? Changed;

    public event Action? SaveFailed;

    public UserSettings Settings { get; private set; }

    public ReplayRecorder Recorder { get; }

    public ClipLibrary Library { get; }

    public GameWatcher Games { get; } = new();

    public ExportRunner Exports { get; } = new();

    public IReadOnlyList<MonitorInfo> Monitors { get; private set; } = [];

    // Nothing Picked Or Unplugged Means The Primary Monitor
    public MonitorInfo? SelectedMonitor =>
        MonitorCatalog.Find(Monitors, Settings.MonitorDevicePath)
        ?? Monitors.FirstOrDefault(monitor => monitor.IsPrimary);

    // Up To The Monitor's Rounded Refresh Rate, 30 Always Offered
    public IReadOnlyList<int> FrameRateChoices => RatesFor(_gameMonitor ?? SelectedMonitor);

    private static int[] RatesFor(MonitorInfo? monitor)
    {
        return
        [
            .. UserSettings.FrameRateChoices.Where(rate =>
                rate <= Math.Max(30, monitor?.RefreshRate ?? 60)
            ),
        ];
    }

    public int FrameRate => FrameRateChoices.Where(rate => rate <= Settings.FrameRate).Max();

    // Lines Below The Monitor's Short Side, Then Its Own Size
    public IReadOnlyList<int> ResolutionChoices
    {
        get
        {
            var own = (_gameMonitor ?? SelectedMonitor) is { } monitor
                ? Math.Min(monitor.Width, monitor.Height)
                : 1080;
            return [.. UserSettings.ResolutionChoices.Where(lines => lines < own), own];
        }
    }

    public int Resolution => ResolutionChoices.Where(lines => lines <= Settings.Resolution).Max();

    // A Graphics Card Records 1080p60 Lightly, The CPU 720p30
    public int RecommendedResolution =>
        ResolutionChoices.Where(lines => lines <= (HasHardwareEncoder ? 1080 : 720)).Max();

    public bool HasHardwareEncoder => _hasHardwareEncoder.Value;

    public int RecommendedFrameRate =>
        FrameRateChoices.Where(rate => rate <= (HasHardwareEncoder ? 60 : 30)).Max();

    // Only What Lasts Or Needs The Person Is Ever Shown
    public bool ShowsError => Recorder.Status.State == CaptureState.Error && !_quietRetry;

    // Starting And A Restart Already Read As Recording
    public bool IsRecording =>
        Recorder.Status.State is CaptureState.Recording or CaptureState.Starting
        || (Recorder.Status.State == CaptureState.Stopping && _holds == CaptureHolds.None)
        || RetriesQuietly;

    // A Quick Retry Reads As Recording, Never For A Refused Game
    private bool RetriesQuietly =>
        _quietRetry && !WasRefused && Recorder.Status.State == CaptureState.Error;

    // From The Press, A Wait For A Start Included, Until It Is Saved
    public bool IsSaving => Volatile.Read(ref _presses) > 0 || Recorder.Status.IsSaving;

    // Recording Names The Game It Records
    public string StatusText =>
        IsSaving ? "Saving Clip"
        : ShowsError ? "Recording Error"
        : IsRecording
            ? Settings.GamesOnly && Games.GameName is { } game ? $"Recording {game}"
                : "Recording"
        : Settings.GamesOnly ? "Waiting for a Game or App"
        : "Not Recording";

    // Still Filling, A Press Gives Less Than The Replay Length
    public bool IsFilling => IsRecording && Recorder.HeldSeconds < (Recorder.Options?.Seconds ?? 0);

    // The Longest Clip A Press Gives Now, An Ended Session's Included
    public double SaveSeconds =>
        Math.Max(
            IsRecording ? Math.Max(1, Math.Floor(Recorder.HeldSeconds)) : 0,
            Math.Ceiling(Recorder.KeptSeconds)
        );

    public string SaveText => $"Save Last {Formatter.FormatDuration(SaveSeconds)}";

    public string ReplaySizeText(int seconds, GameCapture? game = null)
    {
        // What A Whole Replay's Save Weighs, To Two Digits
        var bytes = ReplayBytes(seconds, game);
        var step = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(bytes, 10))) - 1);
        return $"About {Formatter.FormatSize((long)(Math.Round(bytes / step) * step))}";
    }

    public long ReplayBytes(int seconds, GameCapture? game = null)
    {
        // A Replay's Cache At The Picked Or A Game's Settings
        var (width, height) = (_gameMonitor ?? SelectedMonitor) is { } monitor
            ? ReplayRecorder.OutputSize(monitor, game?.Resolution ?? Settings.Resolution)
            : (1920, 1080);
        var rate = FrameRateChoices.Where(choice => choice <= (game?.FrameRate ?? FrameRate)).Max();
        return VideoEncoders.AverageBytesPerSecond(width, height, rate) * seconds;
    }

    public bool GamesScanned => _installedGames is not null;

    private void RefreshMonitors()
    {
        Monitors = MonitorCatalog.Enumerate();
        Games.Monitors = Monitors;
        s_logger.Info(
            $"Found Monitors: Count={Monitors.Count}, List=[{string.Join("; ", Monitors.Select(monitor => $"{monitor.Label} At {monitor.RefreshRate} Hz{(monitor.IsPrimary ? ", Primary" : "")}{(monitor.IsHdr ? ", HDR" : "")}{(monitor.Rotation != 0 ? $", Turned {monitor.Rotation}" : "")}, Adapter {monitor.AdapterIndex} Output {monitor.OutputIndex}"))}]"
        );
        Changed?.Invoke();
    }

    public void UpdateSettings(Func<UserSettings, UserSettings> change)
    {
        UserSettings before;
        UserSettings updated;
        lock (_gate)
        {
            // Applied At Once, Numbers Follow Live, The Disk Waits
            before = Settings;
            updated = change(Settings);
            if (updated == before)
            {
                return;
            }

            Settings = updated;
            _unwritten = updated;
        }

        _ = WriteWhenSettledAsync();
        foreach (var changed in updated.ChangesFrom(before))
        {
            s_logger.Info($"Changed A Setting: {changed}");
        }

        Library.SetFolder(updated.ClipsDirectory);
        Library.ShowsCloud = updated.CloudUser is not null;
        if (before.StartWithWindows != updated.StartWithWindows)
        {
            RegisterWithWindows();
        }

        Changed?.Invoke();

        // A Sort, A Window Or A Volume Never Restarts Or Holds A Press
        if (!Equals(CaptureReads(before), CaptureReads(updated)))
        {
            _ = StepWhenSettledAsync();
        }
    }

    private static object CaptureReads(UserSettings settings)
    {
        // Every Setting A Step Reads, Lists Compared As The Same List
        return (
            settings.MonitorDevicePath,
            settings.ReplaySeconds,
            settings.FrameRate,
            settings.Resolution,
            settings.GamesOnly,
            settings.RemovedGames,
            settings.AddedGames,
            settings.GameSettings,
            settings.SystemAudio,
            settings.SystemAudioDeviceId,
            settings.OnlyGameAndDiscord,
            settings.VoiceVolume,
            settings.Microphone,
            settings.MicrophoneDeviceId,
            settings.MicrophoneVolume,
            settings.NoiseCancellation
        );
    }

    private async Task WriteWhenSettledAsync()
    {
        // A Later Change Takes Over The Wait, Then Off The Window's Thread
        var write = Interlocked.Increment(ref _writes);
        await Task.Delay(s_writeSettle).ConfigureAwait(false);
        if (write == Volatile.Read(ref _writes))
        {
            FlushSettings();
        }
    }

    public void FlushSettings()
    {
        // In Turn And Always The Newest, Exit And Updates Wait For It
        lock (_writing)
        {
            UserSettings? unwritten;
            lock (_gate)
            {
                (unwritten, _unwritten) = (_unwritten, null);
            }

            unwritten?.Save();
        }
    }

    private async Task StepWhenSettledAsync()
    {
        // A Later Change Takes Over The Wait
        var settings = Interlocked.Increment(ref _settings);
        try
        {
            await Task.Delay(s_settle, _closing.Token);
        }
        catch (OperationCanceledException)
        {
            // LetsClip Is Closing, Nothing Starts Again
            return;
        }

        if (settings == Volatile.Read(ref _settings))
        {
            try
            {
                await StepAsync(null);
            }
            finally
            {
                // A Waiting Record Press Goes On Once Applied
                Volatile.Write(ref _settled, settings);
            }
        }
    }

    public void RegisterWithWindows(bool isInstall = false)
    {
        // A Shortcut Write Took 0.8 s, Off The Window's Thread
        _ = Task.Run(() =>
        {
            // In Turn, Each Reads The Setting As It Is Now
            lock (_registering)
            {
                Updater.Register(isInstall, Settings.StartWithWindows);
            }
        });
    }

    #region Games
    public async Task ScanGamesAsync(string? frontExecutable = null)
    {
        // At Launch, On Opening And Before An Offer
        var scanning = Stopwatch.StartNew();
        try
        {
            var found = await Task.Run(() => GameScanner.Scan(frontExecutable))
                .ConfigureAwait(false);

            // A Game Installed Since Arrives Switched On
            if (
                _installedGames
                    ?.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
                    .SetEquals(found.Keys) != true
            )
            {
                s_logger.Info(
                    $"Found Installed Games: Count={found.Count}, Took={scanning.ElapsedMilliseconds} ms"
                );
            }

            _installedGames = found;
        }
        catch (Exception exception)
        {
            // A Failed Scan Keeps The Last List, Recording Still Starts
            s_logger.Warn($"Failed To Scan For Games: Error={exception.GetType().Name}");
            _installedGames ??= new Dictionary<string, AddedGame>();
        }

        if (_closing.IsCancellationRequested)
        {
            return;
        }

        // Applied Inside A Step, Never Racing One
        await StepAsync(null).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private void ApplyGames()
    {
        if (_installedGames is null)
        {
            return;
        }

        // No Scanning While Locked Or Asleep
        Games.SetGames(
            GameList()
                .Where(game => !game.IsRemoved)
                .ToDictionary(game => game.Key, StringComparer.OrdinalIgnoreCase)
        );
        Games.SetEnabled(Settings.GamesOnly && _holds == CaptureHolds.None);
    }

    public bool IsApp(string name)
    {
        // Ponytail: Today's List Decides, A Removed App Reads As A Game
        if (_installedGames is not { } installed)
        {
            return false;
        }

        var settings = Settings;
        if (
            _apps is not { } known
            || !ReferenceEquals(known.Settings, settings)
            || !ReferenceEquals(known.Installed, installed)
        )
        {
            known = (
                settings,
                installed,
                GameList()
                    .Where(game => !game.IsGame)
                    .Select(game => game.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase)
            );
            _apps = known;
        }

        return known.Names.Contains(name);
    }

    public IReadOnlyList<GameEntry> GameList()
    {
        // Found And Added Games, Each Marked If Switched Off
        var settings = Settings;
        var games = new Dictionary<string, AddedGame>(
            _installedGames ?? new Dictionary<string, AddedGame>(),
            StringComparer.OrdinalIgnoreCase
        );
        foreach (var added in settings.AddedGames ?? [])
        {
            games[added.Key] = added;
        }

        var removed = new HashSet<string>(
            settings.RemovedGames ?? [],
            StringComparer.OrdinalIgnoreCase
        );
        return
        [
            .. games.Values.Select(game =>
            {
                var installed = _installedGames?.ContainsKey(game.Key) == true;
                return new GameEntry(
                    game.Key,
                    game.Name,
                    game.Path,
                    removed.Contains(game.Key),
                    installed,
                    installed || game.IsGame
                );
            }),
        ];
    }

    public GameCapture? GameSettingsOf(string? key)
    {
        return Settings.GameSettings?.FirstOrDefault(game =>
            string.Equals(game.Key, key, StringComparison.OrdinalIgnoreCase)
        );
    }

    public void SetGameSettings(GameCapture picked)
    {
        // Picks Back At Default Leave No Entry Behind
        UpdateSettings(settings =>
            settings with
            {
                GameSettings =
                [
                    .. (settings.GameSettings ?? []).Where(game =>
                        !string.Equals(game.Key, picked.Key, StringComparison.OrdinalIgnoreCase)
                    ),
                    .. picked.IsDefault ? [] : new[] { picked },
                ],
            }
        );
    }

    public void SetRecorded(IReadOnlyCollection<AddedGame> games, bool recorded)
    {
        // Listed Ones Switch, Apps Join The List, In One Write
        var listed = GameList()
            .Select(game => game.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keys = games.Select(game => game.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<AddedGame> joining =
        [
            .. recorded ? games.Where(game => !listed.Contains(game.Key)) : [],
        ];
        foreach (var app in joining)
        {
            LogAdded(app, "Picked");
        }

        UpdateSettings(settings =>
            settings with
            {
                AddedGames = [.. settings.AddedGames ?? [], .. joining],

                // Switched Off Stays Listed, Only Remove Forgets An App
                RemovedGames =
                [
                    .. (settings.RemovedGames ?? []).Where(key => !keys.Contains(key)),
                    .. recorded ? [] : keys.Where(listed.Contains),
                ],
            }
        );
    }

    public void AddApp(AddedGame app)
    {
        // Browsed For, Switched On As The Game Or App Picked
        LogAdded(app, "Browsed");
        bool IsOther(string key) => !key.Equals(app.Key, StringComparison.OrdinalIgnoreCase);
        UpdateSettings(settings =>
            settings with
            {
                AddedGames = [.. (settings.AddedGames ?? []).Where(game => IsOther(game.Key)), app],
                RemovedGames = [.. (settings.RemovedGames ?? []).Where(IsOther)],
            }
        );
    }

    private static void LogAdded(AddedGame app, string reason)
    {
        s_logger.Info(
            app.IsGame
                ? $"Added A Game: Game={app.Name}, Reason={reason}"
                : $"Added An App: App={app.Name}, Reason={reason}"
        );
    }

    public void RemoveApp(AddedGame app)
    {
        // Its Own Recording Settings Stay For A Return
        s_logger.Info(
            app.IsGame ? $"Removed A Game: Game={app.Name}" : $"Removed An App: App={app.Name}"
        );
        bool IsOther(string key) => !key.Equals(app.Key, StringComparison.OrdinalIgnoreCase);
        UpdateSettings(settings =>
            settings with
            {
                AddedGames = [.. (settings.AddedGames ?? []).Where(game => IsOther(game.Key))],
                RemovedGames = [.. (settings.RemovedGames ?? []).Where(IsOther)],
            }
        );
    }
    #endregion

    #region Starts And Stops
    public Task StartAutomaticallyAsync()
    {
        // With No Game Yet, The Encoder Test Runs Unwatched
        if (Settings.GamesOnly)
        {
            _ = Task.Run(WarmUpEncoderAsync);
        }

        return StepAsync(null);
    }

    private async Task WarmUpEncoderAsync()
    {
        // First Tests After An Update Took 9 s, Then Cached
        if (SelectedMonitor is not { } monitor || !FFmpeg.IsAvailable)
        {
            return;
        }

        var (width, height) = ReplayRecorder.OutputSize(monitor, Settings.Resolution);
        try
        {
            await VideoEncoders.WorksAsync(
                VideoEncoders.Candidates()[0],
                width,
                height,
                FrameRate,
                _closing.Token
            );
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or Win32Exception
                        or InvalidOperationException
            )
        {
            // The Real Start Tests Again And Says Why
        }
    }

    public async Task<SaveOutcome> SaveAsync()
    {
        // Each Press Holds The Next Off, Ignored Ones Too
        var pressed = Stopwatch.GetTimestamp();
        var previous = Interlocked.Exchange(ref _lastPress, pressed);
        if (Stopwatch.GetElapsedTime(previous, pressed) < s_pressGap)
        {
            s_logger.Info("Ignored A Press: Reason=Pressed Again Within 2 s");
            return new SaveOutcome(null, null);
        }

        // A Monitor Clip Takes A Listed Front Game's Name
        var front =
            !Settings.GamesOnly && GameWatcher.ForegroundApp() is { } app
                ? GameList()
                    .FirstOrDefault(game =>
                        !game.IsRemoved
                        && game.Key.Equals(app.Key, StringComparison.OrdinalIgnoreCase)
                    )
                    ?.Name
                : null;

        // Saving From The Press, A Start Still Under Way Waited Out
        SaveOutcome outcome;
        Interlocked.Increment(ref _presses);
        Changed?.Invoke();
        try
        {
            await WaitForStartAsync();
            outcome = await Recorder.SaveAsync(MonitorNumberOf, front);
        }
        finally
        {
            Interlocked.Decrement(ref _presses);
            Changed?.Invoke();
        }

        if (outcome.Error is not null)
        {
            SaveFailed?.Invoke();
        }

        return outcome;
    }

    // Recording, Or An Ended Session's Replay Still Kept
    public bool CanSave => IsRecording || Recorder.KeptSeconds > 0;

    // Set While A Recording Runs Until Stopped
    public DateTimeOffset? RecordingSince => Recorder.RecordingSince;

    public async Task<bool> StartRecordingAsync()
    {
        // A Restart Just Asked For Would Stop It, So It Comes First
        await WaitForStartAsync(settled: true);
        return Recorder.StartRecording(MonitorNumberOf(Recorder.Options));
    }

    private async Task WaitForStartAsync(bool settled = false)
    {
        // A Press During A Start Or Restart Takes What Follows It
        var waited = Stopwatch.StartNew();
        while (
            (
                (settled && Volatile.Read(ref _settled) != Volatile.Read(ref _settings))
                || _steps.CurrentCount == 0
                || Recorder.Status.State is CaptureState.Starting or CaptureState.Stopping
                || RetriesQuietly
            )
            && waited.Elapsed.TotalSeconds < ReplayRecorder.PressWaitSeconds
        )
        {
            await Task.Delay(100);
        }
    }

    public async Task<SaveOutcome> StopRecordingAsync()
    {
        var outcome = await Recorder.StopRecordingAsync();
        if (outcome.Error is not null)
        {
            SaveFailed?.Invoke();
        }

        return outcome;
    }

    private int? MonitorNumberOf(CaptureOptions? recorded)
    {
        // A Monitor Clip Is Named By Its Monitor's Place
        var number = recorded is { GameWindow: 0 } options
            ? Monitors
                .ToList()
                .FindIndex(monitor =>
                    string.Equals(
                        monitor.DevicePath,
                        options.Monitor.DevicePath,
                        StringComparison.OrdinalIgnoreCase
                    )
                ) + 1
            : 0;
        return number > 0 ? number : null;
    }

    public Task DisplaysChangedAsync()
    {
        // The Running Monitor Unplugged Or Changed Ends Its Session
        Volatile.Write(ref _displaysChanged, Stopwatch.GetTimestamp());
        var running = Recorder.Options?.Monitor;
        RefreshMonitors();
        var now = MonitorCatalog.Find(Monitors, running?.DevicePath);
        var reason =
            running is null || now == running ? null
            : now is null ? $"Stopped because {running.FriendlyName} was disconnected"
            : $"Stopped because the display settings of {running.FriendlyName} changed";

        // The Step Restarts Only What Differs
        return StepAsync(null, reason);
    }

    public Task HoldAsync(CaptureHolds hold, string reason)
    {
        return StepAsync(() => SetHolds(_holds | hold, $"Held Capture: Hold={hold}"), reason);
    }

    public Task ReleaseAsync(CaptureHolds hold)
    {
        return StepAsync(() => SetHolds(_holds & ~hold, $"Released Capture: Hold={hold}"));
    }

    private void SetHolds(CaptureHolds holds, string what)
    {
        // Windows Repeats Its Events, Only A Change Is Logged
        if (holds == _holds)
        {
            return;
        }

        _holds = holds;
        s_logger.Info($"{what}, Holding={holds}");
    }

    private Task OnGameChangedAsync(string? game)
    {
        // The Game Closing Ends The Recording It Started, Refusals Too
        return game is null
            ? StepAsync(() => _refusals = 0, $"Stopped because {_lastGame ?? "the app"} closed")
            : StepAsync(() => (_lastGame, _refusals) = (game, 0));
    }

    // Refused Before, Tried Again Out Of Sight, Twice In A Row It Lasts
    private bool WasRefused =>
        _refusals > 0 && _refusedGame is not null && _refusedGame == Games.GameKey;

    private bool RefusalLasts => _refusals >= 2 && WasRefused;

    private async Task RetryAsync(CaptureFailure failure)
    {
        // A Refused Window Is Skipped, The Next One Tried
        if (failure == CaptureFailure.WindowRefused)
        {
            Games.Refuse(_wantedWindow);
            var game = Games.GameKey;
            _refusals = game is not null && game == _refusedGame ? _refusals + 1 : 1;
            _refusedGame = game;
        }

        // Every Failure Starts Over By Itself, Set Once And Forget
        var failures =
            failure
                is CaptureFailure.RanLong
                    or CaptureFailure.WindowClosed
                    or CaptureFailure.WindowRefused
            || Stopwatch.GetElapsedTime(_lastFailure) > s_failuresForgotten
                ? 1
                : _failures + 1;
        _failures = failures;
        _lastFailure = Stopwatch.GetTimestamp();
        var retry = Interlocked.Increment(ref _retry);
        _quietRetry =
            failure != CaptureFailure.Blocked && !RefusalLasts && failures <= QuietFailures;
        Changed?.Invoke();

        // A Display Change Broke It, Nothing To Wait Out
        var wait =
            Stopwatch.GetElapsedTime(Volatile.Read(ref _displaysChanged)) < s_displayGrace
                ? s_displayRetry
                : TimeSpan.FromSeconds(
                    s_retrySeconds[Math.Min(failures, s_retrySeconds.Length) - 1]
                );

        // A Closed Or Refused Window Is No Failure Of LetsClip
        s_logger.Info(
            failure switch
            {
                CaptureFailure.WindowClosed =>
                    $"Scheduled A New Start: Wait={wait.TotalSeconds:0.#} s, Reason=Window Closed",
                CaptureFailure.WindowRefused =>
                    $"Scheduled Another Window: Wait={wait.TotalSeconds:0.#} s, Refusals={_refusals}",
                _ =>
                    $"Scheduled A Retry: Wait={wait.TotalSeconds:0.#} s, Failures={failures}, Kind={failure}, Quiet={_quietRetry}",
            }
        );
        try
        {
            await Task.Delay(wait, _closing.Token);
        }
        catch (OperationCanceledException)
        {
            // LetsClip Is Closing, Nothing Starts Again
            return;
        }

        if (retry != Volatile.Read(ref _retry))
        {
            return;
        }

        await StepAsync(null);
        if (retry == Volatile.Read(ref _retry))
        {
            _quietRetry = false;
        }
    }

    private async Task StepAsync(Action? change, string? stopReason = null)
    {
        // Each Ask Runs Alone, Then Capture Matches What Is Wanted
        await _steps.WaitAsync();
        try
        {
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            change?.Invoke();
            ApplyGames();
            var wanted = _holds == CaptureHolds.None ? WantedOptions() : null;

            // Locked, Asleep, Dark Or Closing, No Replay Is Kept
            if (_holds != CaptureHolds.None)
            {
                Recorder.DiscardKeptReplay();
            }

            // Nothing To Do Unless Options Differ Or An Error Clears
            var running = Recorder.Options;
            var clearsError =
                wanted is null && Recorder.Status.State == CaptureState.Error && !RefusalLasts;
            if (running == wanted && (stopReason is null || wanted is not null) && !clearsError)
            {
                return;
            }

            // Only The Length Or Volume Differs, The History Stays
            if (
                wanted is not null
                && running is not null
                && stopReason is null
                && CaptureSession.CanAdjust(running, wanted)
            )
            {
                Recorder.Adjust(wanted);
                s_logger.Info(
                    running.Seconds != wanted.Seconds
                        ? $"Changed The Replay Length: From={running.Seconds} s, To={wanted.Seconds} s"
                    : running.VoiceVolume != wanted.VoiceVolume
                        ? $"Changed The Voice Chat Volume: From={running.VoiceVolume * 100:0}%, To={wanted.VoiceVolume * 100:0}%"
                    : $"Changed The Microphone Volume: From={running.MicrophoneVolume * 100:0}%, To={wanted.MicrophoneVolume * 100:0}%"
                );
                return;
            }

            s_logger.Debug(
                $"Compared Capture: Wanted=[{Describe(wanted)}], Running=[{Describe(running)}], Holds={_holds}, State={Recorder.Status.State}"
            );

            // A Restart Reads As Recording Throughout, No Stopped Between
            // A Window Refused Before Is Tried Without Saying Recording
            var quietly = wanted is { GameWindow: not 0 } && WasRefused;
            var restarts = false;
            if (running is not null || stopReason is not null || clearsError)
            {
                // Named For The Log, The Line Above Compares Both
                var why =
                    _holds != CaptureHolds.None ? $"Held For {_holds}"
                    : wanted is null ? "Nothing To Record"
                    : running is null ? "Error Cleared"
                    : running.GameWindow != wanted.GameWindow ? "Game Window Changed"
                    : running.Monitor != wanted.Monitor ? "Monitor Changed"
                    : "Settings Changed";

                // A Running Save Gets Its Last Segments First
                await Recorder.WaitForSavesAsync(TimeSpan.FromSeconds(5));
                restarts = wanted is not null && !quietly;
                await Recorder.StopAsync(
                    stopReason,
                    why,
                    keepReplay: _holds == CaptureHolds.None,
                    restarts
                );
            }

            if (wanted is not null && (restarts || Recorder.Status.CanStart))
            {
                _wantedWindow = wanted.GameWindow;
                await Recorder.StartAsync(wanted, quietly);
                if (Recorder.Status.State == CaptureState.Recording)
                {
                    _refusals = 0;

                    // The Recorder Names The Monitor, This Names The Game
                    if (wanted.GameWindow != 0)
                    {
                        s_logger.Info(
                            $"Found The Game Recorded: Name={Games.GameName ?? "Unknown"}"
                        );
                    }
                }
            }
        }
        finally
        {
            _steps.Release();
        }

        Changed?.Invoke();
    }

    private static string Describe(CaptureOptions? options)
    {
        // One Line A Log Reader Can Compare Between Steps
        return options is null
            ? "Nothing"
            : $"{(options.GameWindow != 0 ? "A Game Window On " : "")}{options.Monitor.Label}, {options.Seconds} s, {options.Resolution}p, {options.FrameRate} FPS, System Audio {(options.GameProcess != 0 ? $"Of The Game And Voice Chat At {options.VoiceVolume * 100:0}%{(options.CleanVoice ? ", Voice Chat Cleaned" : "")}" : options.SystemAudioId switch { null => "Off", "" => "Automatic", _ => "Picked" })}, Microphone {options.MicrophoneId switch { null => "Off", "" => "Automatic", _ => "Picked" }}{(options.CleanMicrophone ? " Cleaned" : "")}{(options.MicrophoneId is null ? "" : $" At {options.MicrophoneVolume * 100:0}%")}";
    }

    private CaptureOptions? WantedOptions()
    {
        // Games Only Records The Game's Window, Wherever It Sits
        var settings = Settings;
        var window = settings.GamesOnly ? Games.GameWindow() : 0;
        var monitor = window != 0 ? MonitorCatalog.MonitorOf(Monitors, window) : null;
        _gameMonitor = monitor;
        if ((settings.GamesOnly && window == 0) || (monitor ?? SelectedMonitor) is not { } shown)
        {
            return null;
        }

        // Moved, Renumbered Or No Longer Primary, The Same Picture Records
        if (
            Recorder.Options?.Monitor is { } running
            && running with
            {
                FriendlyName = shown.FriendlyName,
                Left = shown.Left,
                Top = shown.Top,
                IsPrimary = shown.IsPrimary,
            } == shown
        )
        {
            shown = running;
        }

        // The Same Window Keeps Recording Through Its Monitor's Mode Changes
        if (Recorder.Options is { GameWindow: not 0 } recorded && recorded.GameWindow == window)
        {
            shown = recorded.Monitor;
        }

        // Only The Game's And Discord's Sound, Else Everything Windows Plays
        var gameAudio =
            window != 0 && settings.SystemAudio && settings.OnlyGameAndDiscord
                ? Games.GameProcessId
                : 0;

        // A Game's Own Picks Go Before The Settings Page's
        var own = window != 0 ? GameSettingsOf(Games.GameKey) : null;
        return new CaptureOptions(
            shown,
            own?.Seconds ?? settings.ReplaySeconds,
            RatesFor(shown).Where(rate => rate <= (own?.FrameRate ?? settings.FrameRate)).Max(),
            own?.Resolution ?? settings.Resolution,
            settings.SystemAudio ? settings.SystemAudioDeviceId : null,
            settings.Microphone ? settings.MicrophoneDeviceId : null,
            settings.Microphone && settings.NoiseCancellation,
            settings.Microphone ? settings.MicrophoneVolume : 1,
            window,
            window != 0 ? Games.GameName : null,
            gameAudio,
            gameAudio != 0 ? settings.VoiceVolume : 1,
            gameAudio != 0 && settings.NoiseCancellation
        );
    }
    #endregion

    public void Dispose()
    {
        // No Change Made Before An Exit Is Lost
        FlushSettings();
        _closing.Cancel();
        _cloudSync.Dispose();
        Games.Dispose();
        Recorder.Dispose();
        Library.Dispose();
        GC.SuppressFinalize(this);
    }
}
