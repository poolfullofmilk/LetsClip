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
    string? SystemAudioId,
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
    // Voice Apps Record Apart Only Beside A Game's Own Sound
    public bool SeparatesVoice => SystemAudioId is not null && GameProcess != 0;

    // Cleaning, Volume Or Voice Apart Separate The Microphone
    public bool SeparatesMicrophone =>
        MicrophoneId is not null && (CleanMicrophone || MicrophoneVolume != 1 || SeparatesVoice);

    // Every Part Apart Becomes A Track Beside The Mix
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

public sealed record SaveOutcome(ClipInfo? Clip, string? Error);

public sealed class CaptureBlockedException(string message, CaptureFix fix)
    : InvalidOperationException(message)
{
    public CaptureFix Fix { get; } = fix;
}

public sealed class WindowRefusedException(string? game)
    : InvalidOperationException($"Windows refuses to record {game ?? "the window"}");

public sealed partial class ReplayRecorder : IDisposable
{
    // Room Beside What Spills, And The Floor That Stops Spilling
    public const long StopFreeBytes = 1_000_000_000;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_saveTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan s_healthPeriod = TimeSpan.FromSeconds(1);

    // A Disk Froze 9 s Once, Only Longer Is Dead
    private static readonly TimeSpan s_stallTimeout = TimeSpan.FromSeconds(20);

    // A Save Keeps The Moment Just After The Press
    private const double AfterPressSeconds = 2;

    // A Press Waits This Long For A Start To Finish
    internal const double PressWaitSeconds = 15;

    // A Moving Window Closes Its Segment Within This
    private static readonly TimeSpan s_windowWait = TimeSpan.FromSeconds(1.5);

    // A Fresh Capture Of A Moving Window Draws Within This
    private static readonly TimeSpan s_windowProbe = TimeSpan.FromSeconds(5);

    // A Session This Old Had Worked, Its Retry Comes Quick
    private static readonly TimeSpan s_ranLong = TimeSpan.FromSeconds(30);

    // How Long A Fallback Waits Before Trying Better Encoders
    private static readonly TimeSpan[] s_upgradeWaits =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30),
    ];

    // Readings Before A Passing Problem Is Worth Showing
    private const int ProblemTicks = 5;
    private const int SlowTicks = 10;

    private readonly ClipLibrary _library;
    private readonly SemaphoreSlim _transition = new(1, 1);
    private readonly Lock _gate = new();
    private readonly Timer _health;
    private CaptureSession? _session;

    // Kept From Start Until Stopped, Its Session Holds Every Segment
    private ManualRecording? _manual;

    // An Ended Session's Replay, Saveable For Its Own Length
    private KeptReplay? _kept;
    private int _saves;
    private int _healthTicks;
    private int _checking;
    private bool _healthFailed;
    private int _problemTicks;
    private bool _windowProbed;

    // A Still Window's Next Probe Waits Twice As Long
    private const int LongestProbeWaitSeconds = 80;
    private volatile int _probeAfterSeconds;
    private long _probedOrigin;

    // A Stalled Session Fails Once, Its Shutdown Takes Seconds
    private long _stalledOrigin;

    public ReplayRecorder(ClipLibrary library)
    {
        _library = library;
        Status = CaptureStatus.Idle;
        // The Health Check Only Ticks While A Session Runs
        _health = new Timer(
            _ => CheckHealthOnce(),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
    }

    public event Action? StatusChanged;

    // Raised The Moment A Save Is Accepted, Before Any Waiting
    public event Action? SaveStarted;

    public event Action<ClipInfo>? ClipSaved;

    public event Action<CaptureFailure>? Failed;

    // A Recording Ended By Itself And Was Not Saved
    public event Action<string>? RecordingNotSaved;

    // A Recording Ended By Itself And Saved This Clip
    public event Action<ClipInfo>? RecordingEnded;

    public CaptureStatus Status { get; private set; }

    // Set While A Recording Runs Until Stopped
    public DateTimeOffset? RecordingSince
    {
        get
        {
            lock (_gate)
            {
                return _manual?.StartedAt;
            }
        }
    }

    // What A Save Gives Now, Growing Until Full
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

    // The Recorded Picture's Shape, While Something Records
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
        // The Newest Keyframe Of What Records, Held While Read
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

    // What A Press Still Saves Of An Ended Session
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

    // The Encoder Recording Now, Or Last, For About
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
            // A Running Session Stays, A Restart Comes Straight From Stopping
            if (Options is not null)
            {
                return;
            }

            // Quietly, What Shows Stays Until It Records, A Save Keeps Showing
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
        }
        catch (Exception exception)
        {
            // Whatever A Start Throws Ends On Error And Retries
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

    public async Task StopAsync(string? reason, string why, bool keepReplay, bool restarts)
    {
        await _transition.WaitAsync();
        try
        {
            CaptureSession? session;
            lock (_gate)
            {
                session = _session;
            }

            // A Session Gone To An Error Still Takes The Reason
            if (session is null)
            {
                if (!restarts)
                {
                    SetStatus(status =>
                        status.State == CaptureState.Error
                            ? status with
                            {
                                State = CaptureState.Stopped,
                                Message = reason,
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

            // A Restart Stays Stopping Until Its Start, No Stopped Between
            if (!restarts)
            {
                SetStatus(status =>
                    status with
                    {
                        State = CaptureState.Stopped,
                        Message = reason,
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
        // A New Length Or Volume Keeps The Session's History
        lock (_gate)
        {
            _session?.Adjust(wanted);
        }
    }

    public void MuteSystemAudio(TimeSpan duration)
    {
        lock (_gate)
        {
            _session?.Mixer?.MuteSystemAudio(duration);
        }
    }

    public async Task WaitForSavesAsync(TimeSpan timeout)
    {
        // Exit Lets A Running Save Finish, Within Reason
        var waited = Stopwatch.StartNew();
        while (Volatile.Read(ref _saves) > 0 && waited.Elapsed < timeout)
        {
            await Task.Delay(100);
        }
    }

    private static async Task<CaptureSession> LaunchAsync(CaptureOptions options)
    {
        if (!FFmpeg.IsAvailable)
        {
            throw new CaptureBlockedException(
                "Reinstall LetsClip because part of it is missing",
                CaptureFix.Reinstall
            );
        }

        // The Saved Monitor Is Found By Device Path, Never Number
        var monitor = MonitorCatalog.Find(MonitorCatalog.Enumerate(), options.Monitor.DevicePath)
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

        // A Window Keeps Its Own Shape, No Bars
        var box = OutputSize(monitor, options.Resolution);
        var (width, height) =
            options.GameWindow != 0 && MonitorCatalog.ClientSizeOf(options.GameWindow) is { } client
                ? FitInside(box, client)
                : box;

        // Only What Outgrows Memory Waits On Disk, With Room Beside
        Directory.CreateDirectory(AppInfo.CacheDirectory);
        var spills =
            (long)(
                (
                    VideoEncoders.AverageBytesPerSecond(width, height, options.FrameRate)
                    + CaptureSession.SoundBytesPerSecond
                ) * (options.Seconds + CaptureSession.KeepMarginSeconds)
            ) - SegmentMemory.Budget;

        // An Unreadable Drive Is Treated As Full
        var needed = spills + StopFreeBytes;
        if (spills > 0 && (ClipSaver.FreeBytes(AppInfo.CacheDirectory) ?? 0) < needed)
        {
            throw new CaptureBlockedException(
                $"A {Formatter.FormatDuration(options.Seconds)} replay needs {Formatter.FormatSize(needed)} of free space",
                CaptureFix.Storage
            );
        }

        var skipped = new List<string>();

        // AMF Can Hang After A Killed Session, Two Starts
        var encoders = VideoEncoders
            .CaptureCandidates(
                ConvertsOnGpu(options with { Monitor = monitor }, width, height),
                monitor.AdapterIndex
            )
            .SelectMany(encoder =>
                Enumerable.Repeat(encoder, encoder.IsHardware && !encoder.GpuFrames ? 2 : 1)
            );
        foreach (var encoder in encoders)
        {
            // A Failed Or Hung Test Is Never Run Twice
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
            catch (Exception exception) when (IsStartFailure(exception))
            {
                skipped.Add($"{encoder.Name} failed");
                s_logger.Warn(
                    $"Failed To Capture: Encoder={encoder.Name}, Gpu={encoder.GpuFrames}, Error={exception.GetType().Name}"
                );
                session.Shutdown();

                // No Encoder Records A Window Windows Refused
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

        // A Closed Game Ends Its Capture First, No Error
        if (
            session.Options.GameWindow != 0
            && MonitorCatalog.ClientSizeOf(session.Options.GameWindow) is null
        )
        {
            await FailAsync(
                session,
                "Recording stopped because the window closed",
                windowClosed: true
            );
            return;
        }

        // FFmpeg's Own Words Stay In The Log, The Screen Gets Plain Ones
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
        // A Broken Session Ends, Its Finished Segments Kept A While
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

            // A Press Meanwhile Waits For The Kept Replay
            UpdateStatus(session, CaptureState.Stopping);
            await Task.Run(() => session.Shutdown(keepReplay: true));
            _health.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            FinishRecordingOf(session);
            Keep(session);

            // The Controller Hears First, A Quick Retry Shows No Error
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
        return Formatter.FormatDuration(
            Stopwatch.GetElapsedTime(session.OriginTimestamp).TotalSeconds
        );
    }
    #endregion

    #region Status
    private void CheckHealthOnce()
    {
        // A Slow Check Never Runs Twice At Once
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
            // A Timer's Throw Would End LetsClip, Logged Once A Streak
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

        // Ponytail: Minimised Games Send Nothing, Only Their Exit Ends It
        var isWindow = session.Options.GameWindow != 0;
        var videoSince = isWindow ? TimeSpan.Zero : video.SinceLastSegment;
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

        // A Still Window And A Hung Encoder Look Alike
        var quietFor = isWindow ? video.SinceLastSegment : TimeSpan.Zero;
        if (session.OriginTimestamp != _probedOrigin)
        {
            _probedOrigin = session.OriginTimestamp;
            _probeAfterSeconds = (int)s_stallTimeout.TotalSeconds;
        }

        // One Probe A Quiet Spell, Later Spells Wait Longer
        if (quietFor <= s_stallTimeout)
        {
            _windowProbed = false;
        }
        else if (!_windowProbed && quietFor.TotalSeconds > _probeAfterSeconds)
        {
            _windowProbed = true;
            _ = ProbeWindowAsync(session);
        }

        if (_healthTicks % 10 == 0 && RecordingNeedsStop(session))
        {
            _ = EndRecordingAsync();
        }

        // A Nearly Full Disk Matters Only While Segments Spill
        if (
            ++_healthTicks % 10 == 0
            && SegmentMemory.SpilledLastMinute()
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

        // A Problem That Clears Itself Is Never Shown
        _problemTicks = session.Mixer?.Problem is null ? 0 : _problemTicks + 1;

        if (!isWindow)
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
        // Worked Out Under The Lock, Only A Real Change Wakes The Tray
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
        // A 16 By 9 Box, Or The Monitor's Own Size
        return resolution >= Math.Min(monitor.Width, monitor.Height)
            ? (Even(monitor.Width), Even(monitor.Height))
            : ClipExporter.OutputSize(monitor.Width, monitor.Height, resolution);
    }

    private static (int Width, int Height) FitInside(
        (int Width, int Height) box,
        (int Width, int Height) source
    )
    {
        // The Box Turns With The Window, Whatever Its Monitor
        if (box.Width > box.Height != source.Width > source.Height)
        {
            box = (box.Height, box.Width);
        }

        // Never Upscaled, Even Sizes For The Encoder
        var scale = Math.Min(
            1,
            Math.Min(box.Width / (double)source.Width, box.Height / (double)source.Height)
        );
        return (Even(source.Width * scale), Even(source.Height * scale));
    }

    private static int Even(double value)
    {
        return Math.Max(2, (int)Math.Round(value / 2) * 2);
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
        DiscardKeptReplay();
        GC.SuppressFinalize(this);
    }
}
