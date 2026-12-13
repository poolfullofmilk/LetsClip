using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using NLog;

namespace LetsClip.Services.Games;

public sealed partial class GameWatcher : IDisposable
{
    // One Process Look Every Two Seconds, Nothing When Off
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(2);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // Windows' Own Windows Never Count As Apps To Add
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

    // Voice Chat Apps, Discord's Own Builds And Others Gamers Use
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

    // Browsers, Players And Voice Apps, Full Screen But No Games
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

    // The Found Game's Handle, One Thread At A Time
    private readonly Lock _gate = new();
    private volatile bool _enabled;
    private int _checking;
    private bool _failing;
    private Process? _game;

    // The Window Given Out, And Those Windows Refused To Record
    private nint _window;
    private readonly HashSet<nint> _refused = [];
    private static readonly HashSet<nint> s_noRefusals = [];

    // A Standing Window Is Tried Again After This
    private static readonly TimeSpan s_refusalLife = TimeSpan.FromSeconds(30);
    private long _refusedAt;

    // A Library Game, Never An Added App
    private bool _isGame;

    // Apps Already Said To Wait For The Game Recorded
    private readonly HashSet<string> _passedOver = [];
    private volatile IReadOnlyDictionary<string, GameEntry> _games =
        new Dictionary<string, GameEntry>();

    public GameWatcher()
    {
        _timer = new Timer(_ => Check(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public event Action<string?>? GameChanged;

    // The Game Recorded, Then The Listed App Waiting In Front
    public event Action<string, string>? PassedOver;

    // The Same Game Rebuilt Or Brought Back Its Window
    public event Action? WindowChanged;

    // A Game In Front Takes Over Only Filling One
    public IReadOnlyList<MonitorInfo> Monitors { get; set; } = [];

    public Func<bool> MayTakeOver { get; set; } = () => true;

    private uint _lastFront;

    public string? GameName { get; private set; }

    public string? GameKey { get; private set; }

    // Zero While No Game Is Found
    public int GameProcessId
    {
        get
        {
            lock (_gate)
            {
                return _game?.Id ?? 0;
            }
        }
    }

    public static IReadOnlyList<int> VoiceProcesses()
    {
        // Each App's Oldest Process, Its Tree Plays Every Voice
        var processes = Process.GetProcesses();
        try
        {
            return
            [
                .. processes
                    .Where(process =>
                        s_voiceNames.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase)
                    )
                    .GroupBy(process => process.ProcessName, StringComparer.OrdinalIgnoreCase)
                    .Select(app => app.MinBy(StartTimeOf)!.Id),
            ];
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    public static int StarterOf(int processId)
    {
        // Zero When Unknown, Or Its Number Was Reused
        var parent = ProcessTree().FirstOrDefault(entry => entry.Id == processId).Parent;
        if (parent == 0)
        {
            return 0;
        }

        try
        {
            using var started = Process.GetProcessById(processId);
            using var starter = Process.GetProcessById(parent);
            return StartTimeOf(starter) <= StartTimeOf(started) ? parent : 0;
        }
        catch (Exception exception)
            when (exception is ArgumentException or InvalidOperationException)
        {
            // Either One Exited Meanwhile
            return 0;
        }
    }

    private static List<(int Id, int Parent)> ProcessTree()
    {
        // From A Snapshot, Protected Games Refuse Their Handle
        var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot == -1)
        {
            return [];
        }

        try
        {
            List<(int Id, int Parent)> tree = [];
            var entry = new ProcessEntry { Size = ProcessEntrySize };
            for (
                var more = Process32FirstW(snapshot, ref entry);
                more;
                more = Process32NextW(snapshot, ref entry)
            )
            {
                tree.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
            }

            return tree;
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }
    }

    private static DateTime StartTimeOf(Process process)
    {
        try
        {
            return process.StartTime;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // Gone Or Hidden, Never Taken For The First
            return DateTime.MaxValue;
        }
    }

    public void SetGames(IReadOnlyDictionary<string, GameEntry> games)
    {
        _games = games;

        // A Game Taken Off The List Stops Being Recorded
        bool removed;
        lock (_gate)
        {
            removed = _game is { } game && !games.ContainsKey(KeyOf(game));
        }

        if (removed)
        {
            ForgetGame();
        }
    }

    private static string KeyOf(Process process)
    {
        try
        {
            return GameScanner.NormalizeProcessKey(process.ProcessName);
        }
        catch (InvalidOperationException)
        {
            // Exited Meanwhile, The Next Check Lets It Go
            return "";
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
        // Process Name Is The Key, Product Name Reads Best
        var file = Path.GetFileNameWithoutExtension(executablePath);
        var product = FileVersionInfo.GetVersionInfo(executablePath).ProductName?.Trim();

        // Ponytail: Any Java Program Reads Minecraft, A Rename Covers Others
        if (file.ToLowerInvariant() is "javaw" or "java")
        {
            product = "Minecraft";
        }

        return new AddedGame(
            GameScanner.NormalizeProcessKey(file),
            string.IsNullOrEmpty(product) ? file : product,
            executablePath
        );
    }

    public static (List<AddedGame> Apps, HashSet<string> Installed) FindApps()
    {
        // Start Menu Names First, Open Apps Add Portable Ones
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
        // Apps With A Titled Window, Named Like An Added Exe
        var processes = Process.GetProcesses();
        try
        {
            return
            [
                .. processes
                    .Where(process =>
                        process.Id != Environment.ProcessId
                        && process.MainWindowHandle != 0
                        && process.MainWindowTitle.Length > 0
                        && !s_shellHosts.Contains(process.ProcessName)
                    )
                    .Select(AppOf)
                    .DistinctBy(app => app.Key),
            ];
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    public static nint ForegroundWindow()
    {
        return GetForegroundWindow();
    }

    public static bool MayBeGame(AddedGame app)
    {
        // Windows' Own Exes Are Never Games
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (FilePaths.IsInside(app.Path, windows))
        {
            return false;
        }

        // Ponytail: Non Games Listed By Name, Others Get One Offer
        return !s_notGames.Contains(app.Key);
    }

    public static AddedGame? ForegroundApp()
    {
        // The App In Front, Offered When A Press Found Nothing
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0)
        {
            return null;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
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
            // Gone Meanwhile, Nothing To Offer
            return null;
        }
    }

    private static AddedGame AppOf(Process process)
    {
        return PathOf(process) is { } path
            ? GameOf(path)
            : new AddedGame(
                GameScanner.NormalizeProcessKey(process.ProcessName),
                process.ProcessName
            );
    }

    private static string? PathOf(Process process)
    {
        try
        {
            // An App Updated While Open Runs From A Renamed File
            return process.MainModule?.FileName is { } path && File.Exists(path) ? path : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            // An Elevated App Hides Its Path, The Process Name Serves
            return null;
        }
    }

    public nint GameWindow()
    {
        lock (_gate)
        {
            // Read Fresh, Games Recreate Their Window On A Mode Change
            ForgiveRefusals();
            _window = _game is { } game ? BestWindowOf(game.Id, _refused) : 0;
            return _window;
        }
    }

    public void Refuse(nint window)
    {
        // Windows Refused It, Another Window Of The Game Is Tried
        lock (_gate)
        {
            _refused.Add(window);
            _refusedAt = Stopwatch.GetTimestamp();
        }
    }

    private void ForgiveRefusals()
    {
        // Windows Once Refused A Healthy Window, None Stays Refused
        if (_refused.Count > 0 && Stopwatch.GetElapsedTime(_refusedAt) > s_refusalLife)
        {
            _refused.Clear();
        }
    }

    private static nint BestWindowOf(int processId, HashSet<nint> refused)
    {
        // Shown, Uncloaked, Unowned, The Largest Drawn One
        var best = (nint)0;
        var bestArea = -1L;
        foreach (var window in TopLevelWindows())
        {
            if (
                GetWindowThreadProcessId(window, out var owner) == 0
                || owner != processId
                || refused.Contains(window)
                || !IsWindowVisible(window)
                || GetWindow(window, OwnerWindow) != 0
                || IsCloaked(window)
            )
            {
                continue;
            }

            // A Minimised Window Counts Last, An Empty One Never
            var area = IsIconic(window) ? 0 : ClientAreaOf(window);
            if (area == 0 && !IsIconic(window))
            {
                continue;
            }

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
            // The Window Given Out Still Stands, Nothing To Do
            ForgiveRefusals();
            if (
                _game is not { } game
                || (_window != 0 && IsWindow(_window) && !_refused.Contains(_window))
            )
            {
                return false;
            }

            // A New Window To Record, Not Yet Asked For
            var best = BestWindowOf(game.Id, _refused);
            return best != 0 && best != _window && !IsIconic(best);
        }
    }

    private static unsafe List<nint> TopLevelWindows()
    {
        List<nint> windows = [];
        var handle = GCHandle.Alloc(windows);
        try
        {
            _ = EnumWindows(&CollectWindow, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return windows;
    }

    [UnmanagedCallersOnly]
    private static int CollectWindow(nint window, nint state)
    {
        ((List<nint>)GCHandle.FromIntPtr(state).Target!).Add(window);
        return 1;
    }

    private static bool IsCloaked(nint window)
    {
        // Another Desktop Or Hidden By Windows, It Draws Nothing
        return DwmGetWindowAttribute(window, CloakedAttribute, out var cloaked, sizeof(int)) == 0
            && cloaked != 0;
    }

    private static long ClientAreaOf(nint window)
    {
        return GetClientRect(window, out var client)
            ? (long)(client.Right - client.Left) * (client.Bottom - client.Top)
            : 0;
    }

    private void Check()
    {
        // One Check At A Time, The First Scan Is Slow
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        Process[] processes = [];
        try
        {
            if (!_enabled)
            {
                return;
            }

            // A Found Game Counts Until Its Own Process Exits
            var running = GameName;
            if (running is not null && GameClosed())
            {
                s_logger.Info($"Found A Game Closed: Game={running}");
                ForgetGame();
                GameChanged?.Invoke(null);
                running = null;
            }

            // A Running Game Whose Window Was Rebuilt Records Anew
            if (running is not null && WindowMoved())
            {
                s_logger.Info($"Found A New Game Window: Game={running}");
                WindowChanged?.Invoke();
            }

            // A Game Stays Until Another Fills A Monitor In Front
            var window = GetForegroundWindow();
            _ = GetWindowThreadProcessId(window, out var front);

            // Twice In A Row, Never During Record Or Save
            var mayPass =
                running is not null
                && front == _lastFront
                && MayTakeOver()
                && front != GameProcessId;
            _lastFront = front;
            var takesOver =
                mayPass && _isGame && MonitorCatalog.FilledBy(Monitors, window) is not null;
            if (running is not null && _isGame && !takesOver)
            {
                if (mayPass)
                {
                    SayPassedOver(front, running);
                }

                return;
            }

            // A New Game Needs A Window, One In Front First
            processes = takesOver ? [Process.GetProcessById((int)front)] : Process.GetProcesses();
            var found = processes
                .Select(process =>
                    (
                        Process: process,
                        Game: _games.GetValueOrDefault(
                            GameScanner.NormalizeProcessKey(process.ProcessName)
                        )
                    )
                )
                .Where(candidate =>
                    candidate.Game is { } game
                    && (running is null || game.IsInstalledGame)
                    && (!takesOver || game.Key != GameKey)
                    && candidate.Process.Id != Environment.ProcessId
                    && BestWindowOf(candidate.Process.Id, s_noRefusals) is not 0 and var best
                    && !IsIconic(best)
                    && IsSameProgram(candidate.Process, game)
                )
                .OrderByDescending(candidate => candidate.Game!.IsInstalledGame)
                .ThenByDescending(candidate => candidate.Process.Id == front)
                .FirstOrDefault();
            if (found.Game is { } next)
            {
                // Turned Off Meanwhile, The Game Waits For The Next Start
                lock (_gate)
                {
                    if (!_enabled)
                    {
                        return;
                    }

                    _game?.Dispose();
                    _game = found.Process;
                    _window = 0;
                    _refused.Clear();
                    _passedOver.Clear();
                    _isGame = next.IsInstalledGame;
                    GameName = next.Name;
                    GameKey = next.Key;
                }

                s_logger.Info(
                    running is null ? $"Found A Game Running: Game={next.Name}"
                    : takesOver
                        ? $"Found A Game Filling A Monitor: Game={next.Name}, Before={running}"
                    : $"Found A Game Running: Game={next.Name}, Reason=Goes Before {running}"
                );
                GameChanged?.Invoke(next.Name);
                return;
            }

            // An App Filling A Monitor Never Takes Over Either
            if (mayPass)
            {
                SayPassedOver(front, running!);
            }

            _failing = false;
        }
        catch (Exception exception)
        {
            // A Throwing Timer Ends LetsClip, The Next Tick Checks Again
            if (!_failing)
            {
                s_logger.Warn($"Failed To Check For A Game: Error={exception.GetType().Name}");
                _failing = true;
            }
        }
        finally
        {
            foreach (var process in processes.Where(process => process != _game))
            {
                process.Dispose();
            }

            Volatile.Write(ref _checking, 0);
            if (_enabled)
            {
                _timer.Change(s_interval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void SayPassedOver(uint front, string running)
    {
        // Once An App, Until Another Game Is Recorded
        using var process = Process.GetProcessById((int)front);
        if (
            _games.GetValueOrDefault(KeyOf(process)) is not { } waiting
            || waiting.Key == GameKey
            || !IsSameProgram(process, waiting)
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

    private static bool IsSameProgram(Process process, GameEntry game)
    {
        // Library Games Have Launchers, Only Added Exes Are Compared
        if (game.IsInstalledGame || !File.Exists(game.Path) || PathOf(process) is not { } running)
        {
            return true;
        }

        // Updates Move Exes, Another Product Under That Name Differs
        var expected = FileVersionInfo.GetVersionInfo(game.Path).ProductName?.Trim();
        var actual = FileVersionInfo.GetVersionInfo(running).ProductName?.Trim();
        return string.IsNullOrEmpty(expected)
            || string.IsNullOrEmpty(actual)
            || string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
    }

    private bool GameClosed()
    {
        lock (_gate)
        {
            // Already Let Go Means Turned Off, Not Closed
            if (_game is not { } game)
            {
                return false;
            }

            try
            {
                return game.HasExited;
            }
            catch (Exception exception)
                when (exception is InvalidOperationException or Win32Exception)
            {
                // A Protected Game Hides Its Handle, Its Id Still Shows
                return !IsRunning(game.Id);
            }
        }
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private void ForgetGame()
    {
        lock (_gate)
        {
            _game?.Dispose();
            _game = null;
            _window = 0;
            _refused.Clear();
            _passedOver.Clear();
            GameName = null;
            GameKey = null;
        }
    }

    public void Dispose()
    {
        _enabled = false;
        _timer.Dispose();
        ForgetGame();
        GC.SuppressFinalize(this);
    }

    // PROCESSENTRY32W On 64 Bit, Only The Fields Read
    private const uint SnapshotProcesses = 0x2;
    private const int ProcessEntrySize = 568;

    [StructLayout(LayoutKind.Explicit, Size = ProcessEntrySize)]
    private struct ProcessEntry
    {
        [FieldOffset(0)]
        public int Size;

        [FieldOffset(8)]
        public uint ProcessId;

        [FieldOffset(32)]
        public uint ParentProcessId;
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    // A Window's Owner, And Whether Windows Cloaked It
    private const uint OwnerWindow = 4;
    private const uint CloakedAttribute = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool EnumWindows(
        delegate* unmanaged<nint, nint, int> callback,
        nint state
    );

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindow(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(nint window, out ClientRectangle rectangle);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(
        nint window,
        uint attribute,
        out int value,
        int size
    );
}
