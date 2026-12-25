using System.ComponentModel;
using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Games;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Desktop;
using LetsShared.Desktop.Updates;
using NLog;

namespace LetsClip.Services.Capture;

public sealed class CaptureController : IDisposable
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly TimeSpan s_pressGap = TimeSpan.FromSeconds(2);
    private long _lastPress;

    private static readonly int[] s_retrySeconds = [2, 5, 15, 30, 60];

    private const int QuietFailures = 4;

    private static readonly TimeSpan s_failuresForgotten = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_settle = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan s_writeSettle = TimeSpan.FromMilliseconds(300);

    private static readonly TimeSpan s_displayGrace = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_displayRetry = TimeSpan.FromSeconds(0.5);

    private static readonly TimeSpan s_firstSync = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_syncLimit = TimeSpan.FromSeconds(30);
    private long _displaysChanged;

    private readonly Lock _gate = new();
    private readonly Lock _registering = new();

    private readonly Lock _writing = new();
    private UserSettings? _unwritten;
    private int _writes;

    private readonly SemaphoreSlim _steps = new(1, 1);
    private readonly CancellationTokenSource _closing = new();

    private readonly SemaphoreSlim _syncing = new(1, 1);
    private int _syncAsks;
    private readonly Timer _cloudSync;

    private MonitorInfo? _gameMonitor;

    private nint _wantedWindow;

    private string? _refusedGame;
    private volatile int _refusals;

    private int _presses;
    private CaptureHolds _holds;
    private IReadOnlyDictionary<string, AddedGame>? _installedGames;

    private NamedGames? _named;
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
        Library = new ClipLibrary(Settings.ClipsDirectory);
        if (Settings.CloudUser is null && UserSettings.IsRead)
        {
            _ = Task.Run(Library.DropCloud);
        }

        Recorder = new ReplayRecorder(Library);
        Recorder.Failed += failure => _ = RetryAsync(failure);
        Recorder.Outgrown += () => _ = StepAsync(null, grew: true);
        Games.GameChanged += name => _ = StepAsync(() => _refusals = 0);
        Games.MayTakeOver = () => !Recorder.IsRecordingUntilStopped && !IsSaving;
        Games.WindowChanged += () => _ = StepAsync(null);
        RefreshMonitors();
        _ = ScanGamesAsync();

        Exports.Finished += LearnDiscordLimit;
        CloudUpload.Renewed += KeepCloudKey;
        DiscordPost.BotGone += ForgetBot;

        Exports.Finished += outcome => _ = outcome.Link is null ? null : SyncCloudAsync();
        ClipLibrary.CloudCardLost += () => _ = SyncCloudAsync();
        _cloudSync = new Timer(
            _ => _ = SyncCloudAsync(),
            null,
            s_firstSync,
            Timeout.InfiniteTimeSpan
        );
        if (
            Settings.MovingFrom is { } left
            && Directory.Exists(left)
            && Directory.Exists(Settings.ClipsDirectory)
            && ClipLibrary.HasRoomFor(Settings.ClipsDirectory, left, ClipLibrary.BytesToMove(left))
        )
        {
            s_logger.Info("Continued Moving Clips: Reason=Some Were Left Behind");
            _ = Task.Run(() =>
                MoveClipsAsync(left, Settings.ClipsDirectory, new Progress<(long, long)>())
            );
        }
        else
        {
            _ = BringHomeAsync();
        }
    }

    public async Task SyncCloudAsync()
    {
        if (Settings.CloudToken is null)
        {
            return;
        }

        if (Interlocked.Increment(ref _syncAsks) > 2)
        {
            Interlocked.Decrement(ref _syncAsks);
            return;
        }

        await _syncing.WaitAsync();
        try
        {
            if (Settings.CloudToken is { } token)
            {
                using var limit = new CancellationTokenSource(s_syncLimit);
                await Task.Run(() => Library.SyncCloudAsync(token, limit.Token));
            }
        }
        catch (Exception exception)
        {
            s_logger.Warn($"Failed To Sync With The Cloud: Error={exception.GetType().Name}");
        }
        finally
        {
            Interlocked.Decrement(ref _syncAsks);
            _syncing.Release();
        }
    }

    public async Task<(int Moved, int Failed)> MoveClipsAsync(
        string from,
        string to,
        IProgress<(long Moved, long Total)> progress
    )
    {
        Library.IsMoving = true;
        await _syncing.WaitAsync();
        try
        {
            var isAway = !Directory.Exists(from);
            var earlier =
                Settings.MovingFrom is { } left
                && !Paths.AreSame(left, from)
                && !Paths.AreSame(left, to)
                    ? left
                    : null;
            UpdateSettings(settings =>
                settings with
                {
                    ClipsFolder = Paths.AreSame(to, AppInfo.DefaultClipsDirectory) ? null : to,
                    MovingFrom = from,
                }
            );
            FlushSettings();
            var (moved, stayed) = await ClipLibrary.MoveAllAsync(from, to, progress);
            await Recorder.WaitForSavesAsync(TimeSpan.MaxValue);
            var (late, failed) = await BringAsync(from, stayed);
            var (_, behind) = earlier is null ? (0, 0) : await BringAsync(earlier, 1);
            await BringAwayAsync(to);
            UpdateSettings(settings =>
                settings with
                {
                    MovingFrom =
                        failed > 0 || isAway ? from
                        : behind > 0 ? earlier
                        : null,
                }
            );
            return (moved + late, failed);
        }
        finally
        {
            _syncing.Release();
            Library.IsMoving = false;
        }

        async Task<(int Moved, int Failed)> BringAsync(string folder, int left)
        {
            return Directory.Exists(folder)
                ? await ClipLibrary.MoveAllAsync(folder, to, new Progress<(long, long)>())
                : (0, left);
        }
    }

    public async Task BringHomeAsync()
    {
        if (!await Task.Run(() => ClipLibrary.HasAway(Library.Folder)) || Library.IsMoving)
        {
            return;
        }

        Library.IsMoving = true;
        await _syncing.WaitAsync();
        try
        {
            s_logger.Info("Began Moving Clips: Reason=Clips Folder Returned");
            await Task.Run(() => BringAwayAsync(Library.Folder));
        }
        finally
        {
            _syncing.Release();
            Library.IsMoving = false;
        }
    }

    private static async Task BringAwayAsync(string folder)
    {
        if (ClipLibrary.HasAway(folder))
        {
            await ClipLibrary.MoveAllAsync(
                AppInfo.DefaultClipsDirectory,
                folder,
                new Progress<(long, long)>(),
                onlyAway: true
            );
        }
    }

    public async Task<UserSettings> DisconnectCloudAsync()
    {
        await SyncCloudAsync();
        await _syncing.WaitAsync();
        try
        {
            var before = Settings;
            UpdateSettings(settings => settings with { CloudToken = null, CloudUser = null });
            await Task.Run(Library.DropCloud);
            return before;
        }
        finally
        {
            _syncing.Release();
        }
    }

    private void KeepCloudKey(string used, string? renewed)
    {
        UpdateSettings(settings =>
            settings.CloudToken != used ? settings
            : renewed is null ? settings with { CloudToken = null }
            : settings with { CloudToken = renewed }
        );
    }

    private void ForgetBot(string bot, bool isRefused)
    {
        UpdateSettings(settings =>
            settings.SoundboardBot != bot
                ? settings
                : settings with
                {
                    SoundboardBot = isRefused ? null : bot,
                    SoundboardServer = null,
                }
        );
    }

    private void LearnDiscordLimit(ExportOutcome outcome)
    {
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

    public event Action? SaveStarted;

    public UserSettings Settings { get; private set; }

    public ReplayRecorder Recorder { get; }

    public ClipLibrary Library { get; }

    public GameWatcher Games { get; } = new();

    public ExportRunner Exports { get; } = new();

    public IReadOnlyList<MonitorInfo> Monitors { get; private set; } = [];

    public MonitorInfo? SelectedMonitor =>
        MonitorCatalog.Find(Monitors, Settings.MonitorDevicePath)
        ?? Monitors.FirstOrDefault(monitor => monitor.IsPrimary);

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

    public int RecommendedResolution =>
        ResolutionChoices.Where(lines => lines <= (HasHardwareEncoder ? 1080 : 720)).Max();

    public bool HasHardwareEncoder => _hasHardwareEncoder.Value;

    public int RecommendedFrameRate =>
        FrameRateChoices.Where(rate => rate <= (HasHardwareEncoder ? 60 : 30)).Max();

    public bool ShowsError => Recorder.Status.State == CaptureState.Error && !_quietRetry;

    public bool IsRecording =>
        Recorder.Status.State is CaptureState.Recording or CaptureState.Starting
        || (Recorder.Status.State == CaptureState.Stopping && _holds == CaptureHolds.None)
        || RetriesQuietly;

    private bool RetriesQuietly =>
        _quietRetry && !WasRefused && Recorder.Status.State == CaptureState.Error;

    private bool WasRefused =>
        _refusals > 0 && _refusedGame is not null && _refusedGame == Games.GameKey;

    private bool RefusalLasts => _refusals >= 2 && WasRefused;

    public DateTimeOffset? RecordingSince => Recorder.RecordingSince;

    public bool CanSave => IsRecording || Recorder.KeptSeconds > 0;

    public bool IsSaving => Volatile.Read(ref _presses) > 0 || Recorder.Status.IsSaving;

    public bool IsOnlySaving => IsSaving && !CanSave;

    public string StatusText =>
        IsOnlySaving ? "Saving Clip"
        : ShowsError ? "Recording Error"
        : !Settings.GamesOnly ? "Recording"
        : !IsRecording ? "Waiting for a Game or App"
        : Games.GameName is { } game ? $"Recording {game}"
        : "Recording";

    public bool IsFilling => IsRecording && Recorder.HeldSeconds < (Recorder.Options?.Seconds ?? 0);

    public double SaveSeconds =>
        Math.Max(
            IsRecording ? Math.Max(1, Math.Floor(Recorder.HeldSeconds)) : 0,
            Math.Ceiling(Recorder.KeptSeconds)
        );

    public string SaveText => $"Save Last {Formatter.FormatDuration(SaveSeconds)}";

    public string ReplaySizeText(int seconds, GameCapture? game = null)
    {
        var bytes = ReplayBytes(seconds, game);
        var step = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(bytes, 10))) - 1);
        return Formatter.FormatSize((long)(Math.Round(bytes / step) * step));
    }

    public long ReplayBytes(int seconds, GameCapture? game = null)
    {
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

        Library.SetFolder(Settings.ClipsDirectory);
        if (before.StartWithWindows != updated.StartWithWindows)
        {
            RegisterWithWindows();
        }

        Changed?.Invoke();

        if (!Equals(CaptureReads(before), CaptureReads(updated)))
        {
            _ = StepWhenSettledAsync();
        }
    }

    private static object CaptureReads(UserSettings settings)
    {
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
            settings.OnlyGameAndDiscord,
            settings.VoiceLevel,
            settings.Microphone,
            settings.MicrophoneDeviceId,
            settings.MicrophoneLevel,
            settings.NoiseCancellation
        );
    }

    private async Task WriteWhenSettledAsync()
    {
        var write = Interlocked.Increment(ref _writes);
        await Task.Delay(s_writeSettle).ConfigureAwait(false);
        if (write == Volatile.Read(ref _writes))
        {
            FlushSettings();
        }
    }

    public void FlushSettings()
    {
        lock (_writing)
        {
            UserSettings? unwritten;
            lock (_gate)
            {
                (unwritten, _unwritten) = (_unwritten, null);
            }

            if (unwritten?.Save() == false)
            {
                lock (_gate)
                {
                    _unwritten ??= unwritten;
                }
            }
        }
    }

    private async Task StepWhenSettledAsync()
    {
        var settings = Interlocked.Increment(ref _settings);
        try
        {
            await Task.Delay(s_settle, _closing.Token);
        }
        catch (OperationCanceledException)
        {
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
                Volatile.Write(ref _settled, settings);
            }
        }
    }

    public void RegisterWithWindows(bool isInstall = false)
    {
        _ = Task.Run(() =>
        {
            lock (_registering)
            {
                Updater.Register(isInstall, Settings.StartWithWindows);
            }
        });
    }

    #region Games
    public async Task ScanGamesAsync(string? frontExecutable = null)
    {
        var scanning = Stopwatch.StartNew();
        try
        {
            var found = await Task.Run(() => GameScanner.Scan(frontExecutable))
                .ConfigureAwait(false);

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
            s_logger.Warn($"Failed To Scan For Games: Error={exception.GetType().Name}");
            _installedGames ??= new Dictionary<string, AddedGame>();
        }

        if (_closing.IsCancellationRequested)
        {
            return;
        }

        await StepAsync(null).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private void ApplyGames()
    {
        if (_installedGames is null)
        {
            return;
        }

        Games.SetGames(
            GameList()
                .Where(game => !game.IsRemoved)
                .ToDictionary(game => game.Key, StringComparer.OrdinalIgnoreCase)
        );
        Games.SetEnabled(Settings.GamesOnly && _holds == CaptureHolds.None);
    }

    public bool IsApp(string name)
    {
        return GameNamed(name) is { IsGame: false };
    }

    public GameEntry? GameNamed(string name)
    {
        if (_installedGames is not { } installed)
        {
            return null;
        }

        var settings = Settings;
        if (
            _named is not { } known
            || !ReferenceEquals(known.Settings, settings)
            || !ReferenceEquals(known.Installed, installed)
        )
        {
            known = new NamedGames(
                settings,
                installed,
                GameList()
                    .OrderBy(game => game.IsGame)
                    .DistinctBy(game => game.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(game => game.Name, StringComparer.OrdinalIgnoreCase)
            );
            _named = known;
        }

        return known.Games.GetValueOrDefault(name);
    }

    public IReadOnlyList<GameEntry> GameList()
    {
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
        LogAdded(app, "Browsed");
        UpdateSettings(settings =>
        {
            var others = Without(settings, app);
            return others with { AddedGames = [.. others.AddedGames!, app] };
        });
    }

    private static UserSettings Without(UserSettings settings, AddedGame app)
    {
        bool IsOther(string key) => !key.Equals(app.Key, StringComparison.OrdinalIgnoreCase);
        return settings with
        {
            AddedGames = [.. (settings.AddedGames ?? []).Where(game => IsOther(game.Key))],
            RemovedGames = [.. (settings.RemovedGames ?? []).Where(IsOther)],
        };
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
        s_logger.Info(
            app.IsGame ? $"Removed A Game: Game={app.Name}" : $"Removed An App: App={app.Name}"
        );
        UpdateSettings(settings => Without(settings, app));
    }
    #endregion

    #region Starts And Stops
    public Task StartAutomaticallyAsync()
    {
        if (Settings.GamesOnly && Games.GameName is null)
        {
            _ = Task.Run(WarmUpEncoderAsync);
        }

        return StepAsync(null);
    }

    private async Task WarmUpEncoderAsync()
    {
        if (SelectedMonitor is not { } monitor || !FFmpeg.IsAvailable)
        {
            return;
        }

        var (width, height) = ReplayRecorder.OutputSize(monitor, Settings.Resolution);
        try
        {
            await VideoEncoders.WorksAsync(
                VideoEncoders.CaptureCandidates(monitor.AdapterIndex).First(),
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
            ) { }
    }

    public async Task<SaveOutcome> SaveAsync(bool byVoice)
    {
        var pressed = Stopwatch.GetTimestamp();
        var previous = Interlocked.Exchange(ref _lastPress, pressed);
        if (Stopwatch.GetElapsedTime(previous, pressed) < s_pressGap)
        {
            s_logger.Info("Ignored A Press: Reason=Pressed Again Within 2 s");
            return new SaveOutcome(null, null);
        }

        if (CanSave && !IsSaving)
        {
            SaveStarted?.Invoke();
        }

        var front =
            !Settings.GamesOnly && GameWatcher.ForegroundApp() is { } app
                ? GameList()
                    .FirstOrDefault(game =>
                        !game.IsRemoved
                        && game.Key.Equals(app.Key, StringComparison.OrdinalIgnoreCase)
                    )
                    ?.Name
                : null;

        Interlocked.Increment(ref _presses);
        Changed?.Invoke();
        try
        {
            await WaitForStartAsync();
            return await Recorder.SaveAsync(MonitorNumberOf, front, byVoice);
        }
        finally
        {
            Interlocked.Decrement(ref _presses);
            Changed?.Invoke();
        }
    }

    public async Task<bool> StartRecordingAsync()
    {
        await WaitForStartAsync(settled: true);
        return Recorder.StartRecording(MonitorNumberOf(Recorder.Options));
    }

    private Task WaitForStartAsync(bool settled = false)
    {
        return Waiting.WhileAsync(
            () =>
                (settled && Volatile.Read(ref _settled) != Volatile.Read(ref _settings))
                || _steps.CurrentCount == 0
                || Recorder.Status.State is CaptureState.Starting or CaptureState.Stopping
                || RetriesQuietly,
            TimeSpan.FromSeconds(ReplayRecorder.PressWaitSeconds)
        );
    }

    private int? MonitorNumberOf(CaptureOptions? recorded)
    {
        var monitors = Monitors;
        return
            recorded is { GameWindow: 0 } options
            && MonitorCatalog.Find(monitors, options.Monitor.DevicePath) is { } monitor
            ? monitors.ToList().IndexOf(monitor) + 1
            : null;
    }

    public Task DisplaysChangedAsync()
    {
        Volatile.Write(ref _displaysChanged, Stopwatch.GetTimestamp());
        RefreshMonitors();
        return StepAsync(null);
    }

    public Task HoldAsync(CaptureHolds hold)
    {
        return StepAsync(() => SetHolds(_holds | hold, $"Held Capture: Hold={hold}"));
    }

    public Task ReleaseAsync(CaptureHolds hold)
    {
        return StepAsync(() => SetHolds(_holds & ~hold, $"Released Capture: Hold={hold}"));
    }

    private void SetHolds(CaptureHolds holds, string what)
    {
        if (holds == _holds)
        {
            return;
        }

        _holds = holds;
        s_logger.Info($"{what}, Holding={holds}");
    }

    private async Task RetryAsync(CaptureFailure failure)
    {
        if (failure == CaptureFailure.WindowRefused)
        {
            Games.Refuse(_wantedWindow);
            var game = Games.GameKey;
            _refusals = game is not null && game == _refusedGame ? _refusals + 1 : 1;
            _refusedGame = game;
        }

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

        var wait =
            Stopwatch.GetElapsedTime(Volatile.Read(ref _displaysChanged)) < s_displayGrace
                ? s_displayRetry
                : TimeSpan.FromSeconds(
                    s_retrySeconds[Math.Min(failures, s_retrySeconds.Length) - 1]
                );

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

    private async Task StepAsync(Action? change, bool grew = false)
    {
        await _steps.WaitAsync();
        try
        {
            if (_closing.IsCancellationRequested)
            {
                return;
            }

            change?.Invoke();
            ApplyGames();
            var held = _holds != CaptureHolds.None;
            var wanted = held ? null : WantedOptions();

            var running = Recorder.Options;
            var clearsError =
                wanted is null && Recorder.Status.State == CaptureState.Error && !RefusalLasts;
            var outgrown = grew && Recorder.HasOutgrown;
            if (running == wanted && !held && !clearsError && !outgrown)
            {
                return;
            }

            if (
                wanted is not null
                && running is not null
                && !outgrown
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
                Changed?.Invoke();
                return;
            }

            s_logger.Debug(
                $"Compared Capture: Wanted=[{Describe(wanted)}], Running=[{Describe(running)}], Holds={_holds}, State={Recorder.Status.State}"
            );

            var quietly = ShowsError || (wanted is { GameWindow: not 0 } && WasRefused);
            var restarts = false;
            if (running is not null || held || clearsError)
            {
                var why =
                    held ? $"Held For {_holds}"
                    : wanted is null ? "Nothing To Record"
                    : running is null ? "Error Cleared"
                    : running.GameWindow != wanted.GameWindow ? "Game Window Changed"
                    : running.Monitor != wanted.Monitor ? "Monitor Changed"
                    : outgrown ? "Window Grew"
                    : "Settings Changed";

                await Recorder.WaitForSavesAsync(TimeSpan.FromSeconds(5));
                restarts = wanted is not null && !quietly;
                await Recorder.StopAsync(why, keepReplay: !held, restarts);
            }

            if (wanted is not null && (restarts || Recorder.Status.CanStart))
            {
                _wantedWindow = wanted.GameWindow;
                await Recorder.StartAsync(wanted, quietly);
                if (Recorder.Status.State == CaptureState.Recording)
                {
                    _refusals = 0;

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
        return options is null
            ? "Nothing"
            : $"{(options.GameWindow != 0 ? "A Game Window On " : "")}{options.Monitor.Label}, {options.Seconds} s, {options.Resolution}p, {options.FrameRate} FPS, System Audio {(options.GameProcess != 0 ? $"Of The Game And Voice Chat At {options.VoiceVolume * 100:0}%{(options.CleanVoice ? ", Voice Chat Cleaned" : "")}" : options.SystemAudio ? "On" : "Off")}, Microphone {options.MicrophoneId switch { null => "Off", "" => "Automatic", _ => "Picked" }}{(options.CleanMicrophone ? " Cleaned" : "")}{(options.MicrophoneId is null ? "" : $" At {options.MicrophoneVolume * 100:0}%")}";
    }

    private CaptureOptions? WantedOptions()
    {
        var settings = Settings;
        var window = settings.GamesOnly ? Games.GameWindow() : 0;
        var monitor = window != 0 ? MonitorCatalog.MonitorOf(Monitors, window) : null;
        _gameMonitor = monitor;
        if ((settings.GamesOnly && window == 0) || (monitor ?? SelectedMonitor) is not { } shown)
        {
            return null;
        }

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

        if (Recorder.Options is { GameWindow: not 0 } recorded && recorded.GameWindow == window)
        {
            shown = recorded.Monitor;
        }

        var gameAudio =
            window != 0 && settings.SystemAudio && settings.OnlyGameAndDiscord
                ? Games.GameProcessId
                : 0;

        var own = window != 0 ? GameSettingsOf(Games.GameKey) : null;
        return new CaptureOptions(
            shown,
            own?.Seconds ?? settings.ReplaySeconds,
            RatesFor(shown).Where(rate => rate <= (own?.FrameRate ?? settings.FrameRate)).Max(),
            own?.Resolution ?? settings.Resolution,
            settings.SystemAudio,
            settings.Microphone ? settings.MicrophoneDeviceId : null,
            settings.Microphone && settings.NoiseCancellation,
            settings.Microphone ? settings.MicrophoneLevel : 1,
            window,
            window != 0 ? Games.GameName : null,
            gameAudio,
            gameAudio != 0 ? settings.VoiceLevel : 1,
            gameAudio != 0 && settings.NoiseCancellation
        );
    }
    #endregion

    public void Dispose()
    {
        FlushSettings();
        _closing.Cancel();
        _cloudSync.Dispose();
        Games.Dispose();
        Recorder.Dispose();
        Library.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed record NamedGames(
        UserSettings Settings,
        object Installed,
        Dictionary<string, GameEntry> Games
    );
}
