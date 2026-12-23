using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;
using NLog;

namespace LetsClip.Services.Capture;

public sealed record CaptureOptions(
    MonitorInfo Monitor,
    int Seconds,
    int FrameRate,
    int Resolution,
    bool SystemAudio,
    string? MicrophoneId,
    bool CleanMicrophone,
    double MicrophoneVolume,
    nint GameWindow,
    string? GameName,
    int GameProcess,
    double VoiceVolume,
    bool CleanVoice
)
{
    public bool SeparatesVoice => SystemAudio && GameProcess != 0;

    public bool SeparatesMicrophone =>
        MicrophoneId is not null && (CleanMicrophone || MicrophoneVolume != 1 || SeparatesVoice);

    public string[] Stems =>
        SeparatesMicrophone || SeparatesVoice
            ?
            [
                AudioTracks.Game,
                .. SeparatesMicrophone ? [AudioTracks.Microphone] : Array.Empty<string>(),
                .. SeparatesVoice ? [AudioTracks.Voice] : Array.Empty<string>(),
            ]
            : [];
}

public sealed record SaveOutcome(ClipInfo? Clip, string? Error, bool IsKept = false)
{
    public string? Message => IsKept ? $"{Error}, your recording is kept" : Error;
}

public sealed class CaptureBlockedException(string message, CaptureFix fix = CaptureFix.None)
    : InvalidOperationException(message)
{
    public CaptureFix Fix { get; } = fix;
}

public sealed class WindowRefusedException(string? game)
    : InvalidOperationException($"Windows refuses to record {game ?? "the window"}");

public sealed partial class ReplayRecorder : IDisposable
{
    public const long StopFreeBytes = 1_000_000_000;
    private const double GrowthToRestart = 1.2;
    private const int LooksToRestart = 2;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_saveTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan s_segmentWait = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan s_healthPeriod = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan s_stallTimeout = TimeSpan.FromSeconds(20);

    private const double AfterPressSeconds = 2;

    internal const double PressWaitSeconds = 15;

    private static readonly TimeSpan s_ranLong = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan[] s_upgradeWaits =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
    ];

    private static readonly TimeSpan s_goOnLimit = TimeSpan.FromMinutes(15);

    private const int ProblemTicks = 5;
    private const int SlowTicks = 10;

    private readonly ClipLibrary _library;
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly Lock _gate = new();
    private readonly Timer _health;
    private CaptureSession? _session;

    private ManualRecording? _manual;

    private Interruption? _interrupted;

    private KeptReplay? _kept;
    private int _saves;
    private int _healthTicks;
    private int _checking;
    private bool _healthFailed;
    private int _problemTicks;
    private int _outgrownLooks;
    private long _stalledOrigin;

    static ReplayRecorder()
    {
        Debug.Assert(SelfTestPasses());
    }

    public ReplayRecorder(ClipLibrary library)
    {
        _library = library;
        Status = CaptureStatus.Idle;
        _health = new Timer(
            _ => CheckHealthOnce(),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
    }

    public event Action? StatusChanged;

    public event Action? SaveStarted;

    public event Action<ClipInfo>? ClipSaved;

    public event Action<CaptureFailure>? Failed;

    public event Action<SaveOutcome>? RecordingNotSaved;

    public event Action<ClipInfo, string?>? RecordingEnded;

    public event Action? RecordingWentOn;

    public event Action? Outgrown;

    public CaptureStatus Status { get; private set; }

    public DateTimeOffset? RecordingSince
    {
        get
        {
            lock (_gate)
            {
                return _manual is { Session: { HasEnded: true } ended } manual
                    ? DateTimeOffset.Now - TimeSpan.FromSeconds(ended.NewestEnd - manual.From)
                    : _manual?.StartedAt;
            }
        }
    }

    public bool IsRecordingUntilStopped
    {
        get
        {
            lock (_gate)
            {
                return _manual is not null && _manual.Session == _session;
            }
        }
    }

    public bool MayGoOn
    {
        get
        {
            lock (_gate)
            {
                return _interrupted is { IsFresh: true };
            }
        }
    }

    public bool HasOutgrown
    {
        get
        {
            lock (_gate)
            {
                return Status.State == CaptureState.Recording
                    && _session is { Options: { GameWindow: not 0 } options } session
                    && MonitorCatalog.ClientSizeOf(options.GameWindow) is not null
                    && PictureSizeOf(options, options.Monitor) is var (width, height)
                    && width * height > session.Size.Width * session.Size.Height * GrowthToRestart;
            }
        }
    }

    public double HeldSeconds
    {
        get
        {
            lock (_gate)
            {
                return _session is { } session ? session.HeldAt(session.MediaNow()) : 0;
            }
        }
    }

    public (int Width, int Height)? FrameSize
    {
        get
        {
            lock (_gate)
            {
                return Status.State == CaptureState.Recording ? _session?.Size : null;
            }
        }
    }

    public async Task<bool> StillAsync(string target)
    {
        CaptureSession? session;
        Segment? newest;
        lock (_gate)
        {
            session = Status.State == CaptureState.Recording ? _session : null;
            newest = session?.Video?.Segments.Covering(
                session.VideoEnd - (CaptureSession.SegmentSeconds / 2),
                double.MaxValue
            )
                is [.., var last]
                ? last
                : null;
            if (session is null || newest is null)
            {
                return false;
            }

            session.Pin(newest.Start);
        }

        try
        {
            return await ClipSaver.StillAsync(newest, target);
        }
        finally
        {
            session.Unpin(newest.Start);
        }
    }

    public double KeptSeconds
    {
        get
        {
            lock (_gate)
            {
                var running = Status.State == CaptureState.Recording ? _session : null;
                return KeptToSave(running) is { } kept
                    ? kept.Session.HeldAt(kept.Session.NewestEnd)
                    : 0;
            }
        }
    }

    public VideoEncoder? Encoder { get; private set; }

    public CaptureOptions? Options
    {
        get
        {
            lock (_gate)
            {
                return _session?.Options;
            }
        }
    }

    #region Start And Stop
    public async Task StartAsync(CaptureOptions options, bool quietly)
    {
        await _transition.WaitAsync();
        try
        {
            if (Options is not null)
            {
                return;
            }

            if (!quietly)
            {
                SetStatus(_ =>
                    CaptureStatus.Idle with
                    {
                        State = CaptureState.Starting,
                        IsSaving = _saves > 0,
                    }
                );
            }

            var session = await Task.Run(() => LaunchAsync(options));
            lock (_gate)
            {
                _session = session;
                Encoder = session.Encoder;
            }

            _ = WatchEndAsync(session);
            _ = Task.Run(() => UpgradeAsync(session));
            UpdateStatus(session, CaptureState.Recording);
            _health.Change(s_healthPeriod, s_healthPeriod);
            s_logger.Info(
                $"Started Recording: Source={(session.Options.GameWindow != 0 ? "Game Window" : "Monitor")}, Monitor={session.Options.Monitor.Label}, Encoder={session.Encoder.Name}, Gpu={session.Encoder.GpuFrames}, Picture={session.Size.Width} x {session.Size.Height}, Fps={session.Options.FrameRate}, Keeps={session.Options.Seconds} s"
            );
            _ = GoOnAsync(session);
        }
        catch (Exception exception)
        {
            var message = StartErrorOf(exception);
            Failed?.Invoke(
                exception switch
                {
                    CaptureBlockedException => CaptureFailure.Blocked,
                    WindowRefusedException => CaptureFailure.WindowRefused,
                    _ => CaptureFailure.Brief,
                }
            );
            SetStatus(status =>
                status with
                {
                    State = CaptureState.Error,
                    Message = message,
                    Fix = exception is CaptureBlockedException blocked
                        ? blocked.Fix
                        : CaptureFix.None,
                }
            );
            s_logger.Warn(
                $"Failed To Start Recording: Error={exception.GetType().Name}, Detail={exception.Message}, Shown={message}"
            );
        }
        finally
        {
            _transition.Release();
        }
    }

    public async Task StopAsync(string why, bool keepReplay, bool restarts)
    {
        await _transition.WaitAsync();
        try
        {
            if (!keepReplay)
            {
                Forget(null);
            }

            CaptureSession? session;
            lock (_gate)
            {
                session = _session;
            }

            if (session is null)
            {
                if (!restarts)
                {
                    SetStatus(status =>
                        status.State == CaptureState.Error
                            ? status with
                            {
                                State = CaptureState.Stopped,
                                Message = null,
                                Fix = CaptureFix.None,
                            }
                            : status
                    );
                }

                return;
            }

            UpdateStatus(session, CaptureState.Stopping);
            await Task.Run(() => session.Shutdown(keepReplay));
            lock (_gate)
            {
                _session = null;
            }

            FinishRecordingOf(session);
            if (keepReplay)
            {
                Keep(session);
            }

            _health.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

            if (!restarts)
            {
                SetStatus(status =>
                    status with
                    {
                        State = CaptureState.Stopped,
                        Message = null,
                        Warning = null,
                        Fix = CaptureFix.None,
                    }
                );
            }

            s_logger.Info($"Stopped Recording: Reason={why}, Ran={RanFor(session)}");
        }
        finally
        {
            _transition.Release();
        }
    }

    public void Adjust(CaptureOptions wanted)
    {
        lock (_gate)
        {
            _session?.Adjust(wanted);
        }
    }

    public Task WaitForSavesAsync(TimeSpan timeout)
    {
        return Waiting.WhileAsync(() => Volatile.Read(ref _saves) > 0, timeout);
    }

    private static async Task<CaptureSession> LaunchAsync(CaptureOptions options)
    {
        if (!FFmpeg.IsAvailable)
        {
            throw new CaptureBlockedException(FFmpeg.MissingMessage);
        }

        var monitors = MonitorCatalog.Enumerate();
        var monitor = MonitorCatalog.Find(monitors, options.Monitor.DevicePath)
            ?? (
                options.GameWindow != 0
                    ? MonitorCatalog.MonitorOf(monitors, options.GameWindow)
                    : null
            )
            ?? throw new CaptureBlockedException(
                $"{options.Monitor.FriendlyName} is not connected",
                CaptureFix.Monitor
            );
        if (monitor.IsHdr)
        {
            throw new CaptureBlockedException(
                $"Turn off HDR for {monitor.FriendlyName} in Display Settings to record it",
                CaptureFix.Display
            );
        }

        var (width, height) = PictureSizeOf(options, monitor);

        var spills =
            (long)(
                (
                    VideoEncoders.AverageBytesPerSecond(width, height, options.FrameRate)
                    + CaptureSession.SoundBytesPerSecond
                ) * (options.Seconds + CaptureSession.KeepMarginSeconds)
            ) - SegmentMemory.Budget;

        var needed = spills + StopFreeBytes;
        if (spills > 0 && (ClipSaver.FreeBytes(AppInfo.CacheDirectory) ?? 0) < needed)
        {
            throw new CaptureBlockedException(
                $"A {Formatter.FormatDuration(options.Seconds)} replay needs {Formatter.FormatSize(needed)} of free space",
                CaptureFix.Storage
            );
        }

        var skipped = new List<string>();

        var encoders = VideoEncoders
            .CaptureCandidates(monitor.AdapterIndex)
            .SelectMany(encoder =>
                Enumerable.Repeat(encoder, encoder.IsHardware && !encoder.GpuFrames ? 2 : 1)
            );
        foreach (var encoder in encoders)
        {
            var unavailable = $"{encoder.Name} unavailable";
            if (
                skipped.Contains(unavailable)
                || !await VideoEncoders.WorksAsync(
                    encoder,
                    width,
                    height,
                    options.FrameRate,
                    CancellationToken.None
                )
            )
            {
                skipped.Add(unavailable);
                continue;
            }

            var session = new CaptureSession(
                options with
                {
                    Monitor = monitor,
                },
                encoder,
                width,
                height
            );
            try
            {
                await session.LaunchAsync();
                return session;
            }
            catch (Exception exception)
            {
                skipped.Add($"{encoder.Name} failed");
                s_logger.Warn(
                    $"Failed To Capture: Encoder={encoder.Name}, Gpu={encoder.GpuFrames}, Error={exception.GetType().Name}"
                );
                session.Shutdown();

                if (session.Video?.WindowRefused == true)
                {
                    throw new WindowRefusedException(options.GameName);
                }

                if (!encoder.IsHardware)
                {
                    throw;
                }
            }
        }

        throw new InvalidOperationException(string.Join(", ", skipped.Distinct()));
    }

    private async Task WatchEndAsync(CaptureSession session)
    {
        await session.Ended;
        if (session.Stopping)
        {
            return;
        }

        if (session.Options.GameWindow != 0 && !MonitorCatalog.IsOpen(session.Options.GameWindow))
        {
            await FailAsync(
                session,
                "Recording stopped because the window closed",
                windowClosed: true
            );
            return;
        }

        var exited = session.Video is { HasExited: true } video ? video : session.Audio;
        s_logger.Warn(
            $"Found The Recorder Ended: Part={(exited == session.Video ? "Video" : "Audio")}, Code={exited?.ExitCode}, Error={session.Video?.LastError ?? session.Audio?.LastError ?? "None"}"
        );
        await FailAsync(session, "Recording stopped because the recorder quit unexpectedly");
    }

    private async Task FailAsync(
        CaptureSession session,
        string message,
        bool windowClosed = false,
        CaptureFix fix = CaptureFix.None
    )
    {
        await _transition.WaitAsync();
        try
        {
            lock (_gate)
            {
                if (_session != session)
                {
                    return;
                }

                _session = null;
            }

            UpdateStatus(session, CaptureState.Stopping);
            await Task.Run(() => session.Shutdown(keepReplay: true));
            _health.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            FinishRecordingOf(session);
            Keep(session);

            Failed?.Invoke(
                fix != CaptureFix.None ? CaptureFailure.Blocked
                : windowClosed ? CaptureFailure.WindowClosed
                : Stopwatch.GetElapsedTime(session.OriginTimestamp) > s_ranLong
                    ? CaptureFailure.RanLong
                : CaptureFailure.Brief
            );
            SetStatus(status =>
                status with
                {
                    State = CaptureState.Error,
                    Message = message,
                    Fix = fix,
                }
            );
            if (windowClosed)
            {
                s_logger.Info($"Stopped Recording: Reason=Window Closed, Ran={RanFor(session)}");
            }
            else
            {
                s_logger.Warn(
                    $"Stopped Recording With An Error: Error={message}, Ran={RanFor(session)}"
                );
            }
        }
        finally
        {
            _transition.Release();
        }
    }

    private static string RanFor(CaptureSession session)
    {
        var seconds = Stopwatch.GetElapsedTime(session.OriginTimestamp).TotalSeconds;
        return $"{Formatter.FormatDuration(seconds)}, Fps={session.Video?.FramesSoFar / seconds:0}";
    }
    #endregion

    #region Status
    private void CheckHealthOnce()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1)
        {
            return;
        }

        try
        {
            CheckHealth();
            _healthFailed = false;
        }
        catch (Exception exception)
        {
            if (!_healthFailed)
            {
                s_logger.Error(exception, "Failed To Check Capture Health");
            }

            _healthFailed = true;
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    private void CheckHealth()
    {
        CaptureSession? session;
        lock (_gate)
        {
            session = _session;
        }

        if (
            session?.Video is not { } video
            || session.Stopping
            || session.OriginTimestamp == _stalledOrigin
            || Status.State != CaptureState.Recording
        )
        {
            return;
        }

        if (session.WaitsForWindow)
        {
            video.MarkAlive();
        }

        var videoSince = video.SinceLastSegment;
        var audioSince = session.Audio?.SinceLastSegment ?? TimeSpan.Zero;
        if ((videoSince > audioSince ? videoSince : audioSince) > s_stallTimeout)
        {
            s_logger.Warn(
                $"Found Capture Stalled: SinceVideo={videoSince.TotalSeconds:0} s, SinceAudio={audioSince.TotalSeconds:0} s"
            );
            _stalledOrigin = session.OriginTimestamp;
            _ = FailAsync(
                session,
                $"Recording stopped because nothing was recorded for {s_stallTimeout.TotalSeconds:0} seconds"
            );
            return;
        }

        var looksCloser = ++_healthTicks % 10 == 0;
        if (looksCloser && RecordingNeedsStop(session))
        {
            _ = EndRecordingAsync("The disk is almost full");
        }

        if (looksCloser)
        {
            var isFree = RecordingSince is null && Volatile.Read(ref _saves) == 0;
            _outgrownLooks = isFree && HasOutgrown ? _outgrownLooks + 1 : 0;
            if (_outgrownLooks >= LooksToRestart)
            {
                Outgrown?.Invoke();
            }
        }

        if (
            looksCloser
            && (video.Segments.IsSpilling || SegmentMemory.Held > SegmentMemory.Budget)
            && (ClipSaver.FreeBytes(session.Folder) ?? 0) < StopFreeBytes
        )
        {
            _ = FailAsync(
                session,
                "The disk is almost full and needs some free space",
                fix: CaptureFix.Storage
            );
            return;
        }

        _problemTicks = session.Mixer?.Problem is null ? 0 : _problemTicks + 1;

        if (session.Options.GameWindow == 0)
        {
            video.JudgeFrameRate(session.Options.FrameRate);
        }

        UpdateStatus(session, null);
    }

    private void UpdateStatus(CaptureSession session, CaptureState? state)
    {
        SetStatus(status =>
        {
            if (_session != session && state is null)
            {
                return status;
            }

            var video = session.Video;
            var target = session.Options.FrameRate;
            var slow = video is { SlowReports: >= SlowTicks, FramesPerSecond: { } measured }
                ? target > 30
                    ? $"Recording at {measured:0} of {target} FPS so pick a lower frame rate"
                    : $"Recording at {measured:0} of {target} FPS"
                : null;
            return new CaptureStatus(
                state ?? status.State,
                null,
                _saves > 0,
                (_problemTicks >= ProblemTicks ? session.Mixer?.Problem : null) ?? slow
            );
        });
    }

    private void SetStatus(Func<CaptureStatus, CaptureStatus> change)
    {
        lock (_gate)
        {
            var next = change(Status);
            if (next == Status)
            {
                return;
            }

            Status = next;
        }

        StatusChanged?.Invoke();
    }
    #endregion

    #region Sizing
    internal static (int Width, int Height) OutputSize(MonitorInfo monitor, int resolution)
    {
        return OutputSize((monitor.Width, monitor.Height), monitor, resolution);
    }

    private static (int Width, int Height) OutputSize(
        (int Width, int Height) source,
        MonitorInfo monitor,
        int resolution
    )
    {
        var own = Math.Min(monitor.Width, monitor.Height);
        return resolution >= own && source.Width <= monitor.Width && source.Height <= monitor.Height
            ? (Even(source.Width), Even(source.Height))
            : ClipExporter.OutputSize(source.Width, source.Height, Math.Min(resolution, own));
    }

    private static (int Width, int Height) PictureSizeOf(
        CaptureOptions options,
        MonitorInfo monitor
    )
    {
        return OutputSize(
            MonitorCatalog.ClientSizeOf(options.GameWindow) ?? (monitor.Width, monitor.Height),
            monitor,
            options.Resolution
        );
    }

    private static int Even(int value)
    {
        return Math.Max(2, value / 2 * 2);
    }

    private static bool SelfTestPasses()
    {
        static MonitorInfo Monitor(int width, int height) =>
            new("", "", 0, 0, width, height, 0, 60, true, false, 0, 0);
        return OutputSize(Monitor(2560, 1440), 1080) == (1920, 1080)
            && OutputSize(Monitor(2560, 1440), 2160) == (2560, 1440)
            && OutputSize((2560, 1440), Monitor(3440, 1440), 1080) == (1920, 1080)
            && OutputSize((2560, 1440), Monitor(5120, 1440), 1080) == (1920, 1080)
            && OutputSize((2560, 1440), Monitor(5120, 1440), 1440) == (2560, 1440)
            && OutputSize((5120, 1440), Monitor(2560, 1440), 1440) == (2560, 720)
            && OutputSize((801, 600), Monitor(2560, 1440), 1080) == (802, 600);
    }
    #endregion

    public void Dispose()
    {
        _health.Dispose();
        CaptureSession? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }

        session?.Shutdown();
        Forget(null);
        GC.SuppressFinalize(this);
    }
}
