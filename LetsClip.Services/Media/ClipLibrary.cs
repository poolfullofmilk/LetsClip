using System.Collections.Concurrent;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsShared.Desktop;
using NLog;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary : IDisposable
{
    private const string PartialPrefix = ".LetsClip-";

    private const string OriginalsFolder = ".Originals";
    private const string ExportsFolder = "Exports";

    private static readonly string[] s_exportPatterns = ["*.mp4", "*.m4a", "*.ogg"];

    private const string DetailsFolder = ".Details";

    private const int CopyBuffer = 4 * 1024 * 1024;
    private const string ThumbnailSuffix = ".end.jpg";

    public const int StripCells = 40;
    private const double StripReadSeconds = 120;
    private const double StripWholeSeconds = 2;
    private const int StripHeight = 144;

    private const int ReplaceAttempts = 5;

    private static readonly TimeSpan s_replaceRetry = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan s_detailsRetry = TimeSpan.FromMilliseconds(20);
    private static readonly string s_stripSuffix = $".strip{StripCells}.jpg";

    private const string WaveSuffix = ".sound.txt";

    private const string IconSuffix = ".icon.png";
    private const int WaveColumns = 320;

    private const int EnergyRate = 50;

    private const double WaveRangeDecibels = 30;

    private const double SilentDecibels = -70;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly TimeSpan s_debounce = TimeSpan.FromMilliseconds(600);

    private static readonly TimeSpan s_arriving = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_timeTolerance = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan s_rewatch = TimeSpan.FromSeconds(15);

    private static readonly Lock s_metadataGate = new();

    private readonly SemaphoreSlim _probing = new(4, 4);
    private FileSystemWatcher? _watcher;
    private readonly Timer _changeTimer;
    private readonly Timer _rewatchTimer;
    private readonly CancellationTokenSource _closing = new();

    private readonly ConcurrentDictionary<string, byte> _gone = new(
        StringComparer.OrdinalIgnoreCase
    );

    private const int Painters = 4;
    private readonly Lock _picturesGate = new();
    private readonly List<ClipInfo> _waitingPictures = [];
    private readonly HashSet<(string Path, DateTime Written)> _failedPictures = [];
    private int _painters;
    private volatile HashSet<string> _shownFirst = [];

    private readonly ConcurrentDictionary<
        (string Path, long Size, DateTime Written),
        byte
    > _unreadable = new();

    private int _sweptLeftovers;

    private bool _watchFailed;

    public ClipLibrary(string folder)
    {
        Folder = folder;
        ShownFolder = folder;
        _changeTimer = new Timer(
            _ => Guard(Settle),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
        _rewatchTimer = new Timer(
            _ => Guard(Rewatch),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
        Watch();
    }

    public event Action? Changed;

    public event Action? Returned;

    public event Action? PicturesDone;

    public event Action<string, string>? PictureMade;

    public string Folder { get; private set; }

    public string ShownFolder { get; private set; }

    public bool IsFallback => !Paths.AreSame(ShownFolder, Folder);

    public bool IsMakingPictures
    {
        get
        {
            lock (_picturesGate)
            {
                return _painters > 0;
            }
        }
    }

    public IReadOnlyList<string> Unreadable { get; private set; } = [];

    public bool IsUnavailable { get; private set; }

    public bool IsMoving { get; set; }

    public void SetFolder(string folder)
    {
        if (Paths.AreSame(folder, Folder))
        {
            return;
        }

        Folder = folder;
        ShownFolder = folder;
        Watch();
        Changed?.Invoke();
    }

    public async Task<IReadOnlyList<ClipInfo>> ListAsync(CancellationToken token)
    {
        IsUnavailable = !Directory.Exists(Folder);
        var folder =
            IsUnavailable && Directory.Exists(AppInfo.DefaultClipsDirectory)
                ? AppInfo.DefaultClipsDirectory
                : Folder;
        if (!Paths.AreSame(folder, ShownFolder))
        {
            ShownFolder = folder;
            Changed?.Invoke();
        }

        var sweeps =
            !IsUnavailable
            && !IsMoving
            && Volatile.Read(ref _sweptLeftovers) == 0
            && ReturnSetAside(folder);

        FileInfo[] files;
        try
        {
            files = !Directory.Exists(folder)
                ? []
                :
                [
                    .. new DirectoryInfo(folder)
                        .EnumerateFiles("*.mp4")
                        .Where(file =>
                            !file.Name.StartsWith(PartialPrefix, StringComparison.Ordinal)
                        ),
                ];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            IsUnavailable = true;
            s_logger.Warn($"Failed To List Clips: Error={exception.GetType().Name}");
            return [];
        }

        var paths = files.Select(file => file.FullName).ToArray();
        var orphans = new Lazy<ConcurrentDictionary<(long Size, DateTime Written), string>>(() =>
            OrphanDetails(folder, paths)
        );

        var present = NamesIn(AppInfo.ThumbnailsDirectory);
        var clips = await Task.WhenAll(
            files.Select(file => GetAsync(file, token, orphans, present))
        );
        var arriving = DateTime.UtcNow - s_arriving;
        Unreadable =
        [
            .. files
                .Where(
                    (file, index) =>
                        clips[index] is null && file.Exists && file.LastWriteTimeUtc < arriving
                )
                .Select(file => file.Name),
        ];
        var listed = clips
            .OfType<ClipInfo>()
            .Concat(
                CloudOnlyIn(folder, KeysOf(paths))
                    .Select(clip => CloudCardOf(clip.Path, clip.Stored))
            )
            .OrderByDescending(clip => clip.RecordedAt)
            .ToList();
        FillThumbnails([.. listed.Where(clip => clip.ThumbnailPath is null)]);
        if (sweeps && Interlocked.Exchange(ref _sweptLeftovers, 1) == 0)
        {
            _ = Task.Run(() => Guard(() => SweepLeftovers(folder, paths)), CancellationToken.None);
        }

        return listed;
    }

    public void ShowFirst(IEnumerable<string> paths)
    {
        _shownFirst = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private void FillThumbnails(List<ClipInfo> missing)
    {
        int starting;
        lock (_picturesGate)
        {
            _waitingPictures.AddRange(
                missing.Where(clip =>
                    !_failedPictures.Contains((clip.Path, clip.WrittenUtc))
                    && _waitingPictures.TrueForAll(waiting => waiting.Path != clip.Path)
                )
            );
            starting = _waitingPictures.Count == 0 ? 0 : Painters - _painters;
            _painters += starting;
        }

        for (var painter = 0; painter < starting; painter++)
        {
            _ = Task.Run(PaintAsync);
        }
    }

    private async Task PaintAsync()
    {
        while (!_closing.IsCancellationRequested && NextPicture() is { } clip)
        {
            string? picture = null;
            try
            {
                picture = await ThumbnailAsync(clip.Path, clip.Duration);
            }
            catch (Exception exception)
            {
                s_logger.Warn($"Failed To Make A Picture: Error={exception.GetType().Name}");
            }

            if (picture is not null)
            {
                PictureMade?.Invoke(clip.Path, picture);
            }
            else if (!clip.IsCloudOnly)
            {
                lock (_picturesGate)
                {
                    _failedPictures.Add((clip.Path, clip.WrittenUtc));
                }
            }
        }
    }

    private ClipInfo? NextPicture()
    {
        bool done;
        lock (_picturesGate)
        {
            if (_waitingPictures.Count > 0 && !_closing.IsCancellationRequested)
            {
                var shown = _shownFirst;
                var index = Math.Max(
                    0,
                    _waitingPictures.FindIndex(clip => shown.Contains(clip.Path))
                );
                var next = _waitingPictures[index];
                _waitingPictures.RemoveAt(index);
                return next;
            }

            done = --_painters == 0;
        }

        if (done)
        {
            PicturesDone?.Invoke();
        }

        return null;
    }

    public Task<ClipInfo?> GetAsync(string path, CancellationToken token)
    {
        return GetAsync(new FileInfo(path), token);
    }

    private async Task<ClipInfo?> GetAsync(
        FileInfo file,
        CancellationToken token,
        Lazy<ConcurrentDictionary<(long Size, DateTime Written), string>>? orphans = null,
        HashSet<string>? present = null
    )
    {
        if (!file.Exists)
        {
            return null;
        }

        static bool Has(string path, HashSet<string>? names) =>
            names?.Contains(Path.GetFileName(path)) ?? File.Exists(path);

        var path = file.FullName;

        var metadata = ReadMetadata(file)
            ?? Adopt(file, orphans)
            ?? await ProbeMetadataAsync(file, token);
        if (metadata is null)
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(file.Name);
        var thumbnail = PicturePathOf(file, ThumbnailSuffix);
        return new ClipInfo(
            path,
            name,
            metadata.RecordedAt,
            metadata.Duration,
            file.Length,
            Has(thumbnail, present) ? thumbnail : null,
            metadata.Title,
            metadata.Game,
            metadata.Width,
            metadata.Height,
            metadata.FrameRate ?? 0,
            metadata.Monitor,
            file.LastWriteTimeUtc,
            metadata.Cut,
            metadata.Shrunk,
            metadata.CloudLink,
            IsCloudBehind: metadata.CloudBehind
        );
    }

    public static ClipInfo? CloudCardAt(string path)
    {
        return ReadStored(path) is { CloudLink: not null } stored
            ? CloudCardOf(path, stored)
            : null;
    }

    private static ClipInfo CloudCardOf(string path, ClipMetadata stored)
    {
        var thumbnail = PicturePathOf(
            path,
            stored.FileSize,
            stored.FileWriteTimeUtc,
            ThumbnailSuffix
        );
        return new ClipInfo(
            path,
            Path.GetFileNameWithoutExtension(path),
            stored.RecordedAt,
            stored.Duration,
            stored.FileSize,
            File.Exists(thumbnail) ? thumbnail : null,
            stored.Title,
            stored.Game,
            stored.Width,
            stored.Height,
            stored.FrameRate ?? 0,
            stored.Monitor,
            stored.FileWriteTimeUtc,
            stored.Cut,
            stored.Shrunk,
            stored.CloudLink,
            IsCloudOnly: true
        );
    }

    private void Watch()
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            Directory.CreateDirectory(Folder);

            var watcher = new FileSystemWatcher(Folder, "*.mp4")
            {
                NotifyFilter =
                    NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            watcher.Created += (_, change) => Debounce(change.Name);
            watcher.Deleted += (_, change) =>
            {
                _gone[change.FullPath] = 0;
                Debounce(change.Name);
            };
            watcher.Renamed += (_, change) => Debounce(change.Name);
            watcher.Changed += (_, change) => Debounce(change.Name);
            watcher.Error += (_, _) => OnWatcherLost();
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
            _watchFailed = false;
        }
        catch (Exception exception)
            when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            if (!_watchFailed)
            {
                s_logger.Warn($"Failed To Watch Clips: Error={exception.GetType().Name}");
            }

            _watchFailed = true;
            WatchAgain();
        }
    }

    private void OnWatcherLost()
    {
        Debounce(null);
        WatchAgain();
    }

    public void WatchAgain()
    {
        _rewatchTimer.Change(s_rewatch, Timeout.InfiniteTimeSpan);
    }

    private void Rewatch()
    {
        if (!_closing.IsCancellationRequested)
        {
            Watch();
            if (!_watchFailed)
            {
                Changed?.Invoke();
                Returned?.Invoke();
            }
        }
    }

    private void Settle()
    {
        foreach (var path in _gone.Keys)
        {
            _gone.TryRemove(path, out _);
            if (!File.Exists(path) && ReadStored(path) is var stored && !StaysInCloud(stored))
            {
                Forget(path, "Clip Gone");
                if (stored?.CloudLink is not null)
                {
                    CloudCardLost?.Invoke();
                }
            }
        }

        Changed?.Invoke();
    }

    private static void Guard(Action body)
    {
        try
        {
            body();
        }
        catch (Exception exception)
        {
            s_logger.Warn($"Failed To Follow The Clips Folder: Error={exception.GetType().Name}");
        }
    }

    private void Debounce(string? name)
    {
        if (name?.StartsWith(PartialPrefix, StringComparison.Ordinal) == true)
        {
            return;
        }

        try
        {
            _changeTimer.Change(s_debounce, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        _closing.Cancel();
        _watcher?.Dispose();
        _changeTimer.Dispose();
        _rewatchTimer.Dispose();
        GC.SuppressFinalize(this);
    }
}
