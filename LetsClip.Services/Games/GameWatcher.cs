using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using Microsoft.Win32.SafeHandles;
using NLog;

namespace LetsClip.Services.Games;

public sealed partial class GameWatcher : IDisposable
{
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(2);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly HashSet<string> s_shellHosts =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "explorer",
        "ApplicationFrameHost",
        "TextInputHost",
        "SystemSettings",
        "ShellExperienceHost",
        "StartMenuExperienceHost",
        "SearchHost",
        "LockApp",
        "msedgewebview2",
    ];

    private static readonly string[] s_voiceNames =
    [
        "Discord",
        "DiscordPTB",
        "DiscordCanary",
        "DiscordDevelopment",
        "Vesktop",
        "Legcord",
        "TeamSpeak",
        "ts3client_win64",
        "mumble",
    ];

    private static readonly HashSet<string> s_notGames =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "msedge",
        "chrome",
        "firefox",
        "brave",
        "opera",
        "vivaldi",
        "arc",
        "zen",
        "vlc",
        "mpv",
        "mpchc64",
        "mpcbe64",
        "potplayermini64",
        "wmplayer",
        "microsoft.media.player",
        "video.ui",
        "kodi",
        "plex",
        "powerpnt",
        "mstsc",
        "steam",
        "steamwebhelper",
        .. s_voiceNames.Select(GameScanner.NormalizeProcessKey),
    ];

    private readonly Timer _timer;

    private readonly Lock _gate = new();
    private volatile bool _enabled;
    private int _checking;
    private bool _failing;
    private volatile GameEntry? _game;

    private nint _window;
    private readonly HashSet<nint> _refused = [];

    private static readonly TimeSpan s_refusalLife = TimeSpan.FromSeconds(30);
    private long _refusedAt;

    private readonly HashSet<string> _passedOver = [];
    private volatile IReadOnlyDictionary<string, GameEntry> _games =
        new Dictionary<string, GameEntry>();

    public GameWatcher()
    {
        _timer = new Timer(_ => Check());
    }

    public event Action? GameChanged;

    public event Action<string, string>? PassedOver;

    public event Action? WindowChanged;

    public IReadOnlyList<MonitorInfo> Monitors { get; set; } = [];

    public Func<bool> MayTakeOver { get; set; } = () => true;

    private int _lastFront;

    public string? GameName => _game?.Name;

    public string? GameKey => _game?.Key;

    public int GameProcessId { get; private set; }

    public static IReadOnlyList<int> VoiceApps(ProcessTree tree)
    {
        return
        [
            .. tree
                .Nodes.Where(node =>
                    s_voiceNames.Contains(node.Name, StringComparer.OrdinalIgnoreCase)
                    && !string.Equals(
                        tree.NameOf(tree.ParentOf(node.Id)),
                        node.Name,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .Select(node => node.Id),
        ];
    }

    public void SetGames(IReadOnlyDictionary<string, GameEntry> games)
    {
        _games = games;
        if (GameKey is { } key && !games.ContainsKey(key))
        {
            ForgetGame();
        }
    }

    private GameEntry? EntryOf(int processId)
    {
        try
        {
            return processId > 0 && Process.TryGetProcessById(processId, out var process)
                ? _games.GetValueOrDefault(GameScanner.NormalizeProcessKey(process.ProcessName))
                : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled == _enabled)
        {
            return;
        }

        _enabled = enabled;
        ForgetGame();
        _timer.Change(enabled ? TimeSpan.Zero : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public static AddedGame GameOf(string executablePath)
    {
        var file = Path.GetFileNameWithoutExtension(executablePath);

        var product = file.ToLowerInvariant() is "javaw" or "java"
            ? "Minecraft"
            : Formatter.CleanName(FileVersionInfo.GetVersionInfo(executablePath).ProductName);
        return new AddedGame(
            GameScanner.NormalizeProcessKey(file),
            product ?? file,
            executablePath
        );
    }

    public static (List<AddedGame> Apps, HashSet<string> Installed) FindApps()
    {
        var installed = GameScanner.ScanStartMenu();
        return (
            [
                .. installed
                    .Concat(RunningApps())
                    .Where(app => !app.Key.StartsWith("letsclip", StringComparison.Ordinal))
                    .DistinctBy(app => app.Key, StringComparer.OrdinalIgnoreCase),
            ],
            installed.Select(app => app.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
        );
    }

    private static List<AddedGame> RunningApps()
    {
        return
        [
            .. Process
                .GetProcesses()
                .Where(process =>
                    process.Id != Environment.ProcessId
                    && process.MainWindowHandle != 0
                    && process.MainWindowTitle.Length > 0
                    && !s_shellHosts.Contains(process.ProcessName)
                )
                .Select(AppOf)
                .Where(app => !GameScanner.IsWindowsOwn(app.Path))
                .DistinctBy(app => app.Key),
        ];
    }

    public static bool MayBeGame(AddedGame app)
    {
        return !GameScanner.IsWindowsOwn(app.Path) && !s_notGames.Contains(app.Key);
    }

    public static AddedGame? ForegroundApp()
    {
        var processId = OwnerOf(ForegroundWindow());
        if (processId == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById(processId);
            return process.Id == Environment.ProcessId || s_shellHosts.Contains(process.ProcessName)
                ? null
                : AppOf(process);
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or InvalidOperationException
                        or Win32Exception
                        or FileNotFoundException
            )
        {
            return null;
        }
    }

    private static AddedGame AppOf(Process process)
    {
        return PathOf(process.Id) is { } path
            ? GameOf(path)
            : new AddedGame(
                GameScanner.NormalizeProcessKey(process.ProcessName),
                process.ProcessName
            );
    }

    private static string? PathOf(int processId)
    {
        using var opened = OpenProcess(QueryLimitedInformation, false, processId);
        Span<char> path = stackalloc char[1024];
        var length = path.Length;
        return
            !opened.IsInvalid
            && QueryFullProcessImageName(opened, 0, path, ref length)
            && path[..length].ToString() is var found
            && File.Exists(found)
            ? found
            : null;
    }

    public nint GameWindow()
    {
        lock (_gate)
        {
            ForgiveRefusals();
            if (!HasOpenWindow || (!IsIconic(_window) && MayTakeOver()))
            {
                _window = _game is null ? 0 : BestWindowOf(GameProcessId, _refused);
            }

            return _window;
        }
    }

    private bool HasOpenWindow =>
        _window != 0 && IsWindowVisible(_window) && !_refused.Contains(_window);

    public void Refuse(nint window)
    {
        lock (_gate)
        {
            _refused.Add(window);
            _refusedAt = Stopwatch.GetTimestamp();
        }
    }

    private void ForgiveRefusals()
    {
        if (_refused.Count > 0 && Stopwatch.GetElapsedTime(_refusedAt) > s_refusalLife)
        {
            _refused.Clear();
        }
    }

    private static nint BestWindowOf(int processId, HashSet<nint> refused)
    {
        var best = (nint)0;
        var bestArea = -1L;
        foreach (var window in TopLevelWindows())
        {
            if (
                OwnerOf(window) != processId
                || refused.Contains(window)
                || !IsWindowVisible(window)
                || GetWindow(window, OwnerWindow) != 0
                || IsCloaked(window)
            )
            {
                continue;
            }

            var area =
                IsIconic(window) ? 0
                : MonitorCatalog.ClientSizeOf(window) is { } client
                    ? (long)client.Width * client.Height
                : -1;
            if (area > bestArea)
            {
                (best, bestArea) = (window, area);
            }
        }

        return best;
    }

    private bool WindowMoved()
    {
        lock (_gate)
        {
            ForgiveRefusals();
            if (_game is null || HasOpenWindow)
            {
                return false;
            }

            var best = BestWindowOf(GameProcessId, _refused);
            return best != 0 && best != _window && !IsIconic(best);
        }
    }

    private static unsafe List<nint> TopLevelWindows()
    {
        List<nint> windows = [];
        using var handle = new GCHandle<List<nint>>(windows);
        _ = EnumWindows(&CollectWindow, GCHandle<List<nint>>.ToIntPtr(handle));
        return windows;
    }

    [UnmanagedCallersOnly]
    private static int CollectWindow(nint window, nint state)
    {
        GCHandle<List<nint>>.FromIntPtr(state).Target.Add(window);
        return 1;
    }

    private static bool IsCloaked(nint window)
    {
        return DwmGetWindowAttribute(window, CloakedAttribute, out var cloaked, sizeof(int)) == 0
            && cloaked != 0;
    }

    private void Check()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        var failed = false;
        try
        {
            if (!_enabled)
            {
                return;
            }

            var running = _game;
            if (
                running is not null
                && GameProcessId is > 0 and var played
                && !Process.TryGetProcessById(played, out _)
            )
            {
                s_logger.Info($"Found A Game Closed: Game={running.Name}");
                ForgetGame();
                GameChanged?.Invoke();
                running = null;
            }

            if (running is not null && WindowMoved())
            {
                s_logger.Info($"Found A New Game Window: Game={running.Name}");
                WindowChanged?.Invoke();
            }

            var window = ForegroundWindow();
            var front = OwnerOf(window);

            var mayPass =
                running is not null
                && front == _lastFront
                && MayTakeOver()
                && front != GameProcessId;
            _lastFront = front;
            var takesOver =
                mayPass
                && running is { IsGame: true }
                && MonitorCatalog.FilledBy(Monitors, window) is not null;
            if (running is not null && (running.IsGame || !MayTakeOver()) && !takesOver)
            {
                if (mayPass)
                {
                    SayPassedOver(front, running.Name);
                }

                return;
            }

            var isHidden =
                mayPass && running is { IsGame: false } && BestWindowOf(GameProcessId, []) == 0;
            var owners = takesOver
                ? [front]
                : TopLevelWindows().Where(IsWindowVisible).Select(OwnerOf).Distinct();
            var (processId, next) = owners
                .Select(owner => (Id: owner, Game: EntryOf(owner)))
                .Where(candidate =>
                    candidate.Game is { } game
                    && (running is null || game.IsGame || isHidden)
                    && candidate.Id != Environment.ProcessId
                    && BestWindowOf(candidate.Id, []) is not 0 and var best
                    && !IsIconic(best)
                    && IsSameProgram(candidate.Id, game)
                )
                .OrderByDescending(candidate => candidate.Game!.IsGame)
                .ThenByDescending(candidate => candidate.Id == front)
                .FirstOrDefault();
            if (next is not null)
            {
                lock (_gate)
                {
                    if (!_enabled)
                    {
                        return;
                    }

                    GameProcessId = processId;
                    _game = next;
                    _window = 0;
                    _refused.Clear();
                    _passedOver.Clear();
                }

                s_logger.Info(
                    running is null ? $"Found A Game Running: Game={next.Name}"
                    : takesOver
                        ? $"Found A Game Filling A Monitor: Game={next.Name}, Before={running.Name}"
                    : $"Found A Game Running: Game={next.Name}, Reason=Goes Before {running.Name}"
                );
                GameChanged?.Invoke();
                return;
            }

            if (mayPass)
            {
                SayPassedOver(front, running!.Name);
            }
        }
        catch (Exception exception)
        {
            failed = true;
            if (!_failing)
            {
                s_logger.Warn($"Failed To Check For A Game: Error={exception.GetType().Name}");
            }
        }
        finally
        {
            _failing = failed;
            Volatile.Write(ref _checking, 0);
            if (_enabled)
            {
                _timer.Change(s_interval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void SayPassedOver(int front, string running)
    {
        if (
            EntryOf(front) is not { } waiting
            || waiting.Key == GameKey
            || !IsSameProgram(front, waiting)
        )
        {
            return;
        }

        lock (_gate)
        {
            if (!_passedOver.Add(waiting.Key))
            {
                return;
            }
        }

        s_logger.Info($"Passed Over An App In Front: App={waiting.Name}, Recording={running}");
        PassedOver?.Invoke(running, waiting.Name);
    }

    private static bool IsSameProgram(int processId, GameEntry game)
    {
        if (game.IsInstalledGame || !File.Exists(game.Path) || PathOf(processId) is not { } running)
        {
            return true;
        }

        var expected = FileVersionInfo.GetVersionInfo(game.Path).ProductName?.Trim();
        var actual = FileVersionInfo.GetVersionInfo(running).ProductName?.Trim();
        return string.IsNullOrEmpty(expected)
            || string.IsNullOrEmpty(actual)
            || string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
    }

    private void ForgetGame()
    {
        lock (_gate)
        {
            _game = null;
            GameProcessId = 0;
            _window = 0;
            _refused.Clear();
            _passedOver.Clear();
        }
    }

    public void Dispose()
    {
        _enabled = false;
        _timer.Dispose();
        ForgetGame();
        GC.SuppressFinalize(this);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    public static nint ForegroundWindow()
    {
        return GetForegroundWindow();
    }

    public static int OwnerOf(nint window)
    {
        _ = GetWindowThreadProcessId(window, out var owner);
        return (int)owner;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    private const uint OwnerWindow = 4;
    private const uint CloakedAttribute = 14;
    private const uint QueryLimitedInformation = 0x1000;

    [LibraryImport("kernel32.dll")]
    private static partial SafeProcessHandle OpenProcess(
        uint access,
        [MarshalAs(UnmanagedType.Bool)] bool inherits,
        int processId
    );

    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "QueryFullProcessImageNameW",
        StringMarshalling = StringMarshalling.Utf16
    )]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(
        SafeProcessHandle process,
        uint flags,
        Span<char> path,
        ref int length
    );

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(
        delegate* unmanaged<nint, nint, int> callback,
        nint state
    );

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(
        nint window,
        uint attribute,
        out int value,
        int size
    );
}
