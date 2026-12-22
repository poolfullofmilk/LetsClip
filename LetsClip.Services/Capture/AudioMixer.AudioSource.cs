using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LetsClip.Services.Capture;

public sealed partial class AudioMixer
{
    private sealed class AudioSource(
        AudioMixer mixer,
        string kind,
        string deviceId,
        bool loopback,
        int channelOffset,
        int processId = 0,
        int leadFrames = 0
    ) : IDisposable
    {
        private const int RingFrames = SampleRate * 8;

        private const int ContinuityFrames = SampleRate / 50;

        private const int DriftFrames = SampleRate / 500;

        private static readonly TimeSpan s_lateQuiet = TimeSpan.FromSeconds(10);

        private static readonly TimeSpan s_handover = TimeSpan.FromSeconds(1);

        private static readonly TimeSpan s_reconnect = TimeSpan.FromSeconds(10);

        private const int DeafLooks = 5;

        private readonly float[] _ring = new float[RingFrames * Channels];
        private readonly Lock _gate = new();
        private readonly Lock _connection = new();
        private readonly ManualResetEventSlim _tookOver = new();
        private WasapiRecorder? _recorder;
        private MMDevice? _endpoint;
        private WasapiRecorder? _pending;
        private bool _pendingStopped;
        private string? _deviceId;
        private string? _from;
        private volatile bool _offDefault;
        private long? _expectedFrame;
        private long _drainedFrame = leadFrames;
        private long _slewedFrames;
        private bool _disposed;
        private int _reconnecting;
        private volatile bool _heard;
        private int _deafLooks;

        private DateTime? _lateSince;
        private DateTime _lateUntil;
        private long _lateSeen;
        private long _lateFrames;
        private long _lateWorstFrames;
        private int _lateGaps;
        private bool _lastWasLate;

        public string? Problem { get; private set; }

        public bool IsDeaf => !IsVoice && _deafLooks > DeafLooks * 3;

        private bool IsVoice => kind == VoiceKind;

        public string Kind => kind;

        public int ProcessId => processId;

        public bool FollowsDefault { get; private set; } = deviceId.Length == 0 && processId == 0;

        public DataFlow Flow => loopback ? DataFlow.Render : DataFlow.Capture;

        public bool Wants(string changedId)
        {
            var isPicked = string.Equals(changedId, deviceId, StringComparison.OrdinalIgnoreCase);
            var isFailing = Problem is not null || _offDefault;
            return processId == 0
                && (FollowsDefault ? isFailing || isPicked : isFailing && isPicked);
        }

        public void Connect()
        {
            lock (_connection)
            {
                if (_disposed)
                {
                    return;
                }

                var starting = Stopwatch.GetTimestamp();
                WasapiRecorder? recorder = null;
                MMDevice? endpoint = null;
                try
                {
                    endpoint = Target();
                    if (
                        endpoint is not null
                        && Problem is null
                        && _recorder is not null
                        && endpoint.ID == _deviceId
                    )
                    {
                        _offDefault = false;
                        return;
                    }

                    (recorder, var from) = Build(endpoint);
                    var built = recorder;
                    recorder.DataAvailable += (buffer, flags, _, counter) =>
                        OnData(built, buffer, flags, counter);
                    recorder.RecordingStopped += (_, eventArgs) => OnStopped(built, eventArgs);
                    WasapiRecorder? previous;
                    lock (_gate)
                    {
                        previous = _recorder;
                        (_pending, _pendingStopped) = (recorder, false);
                    }

                    _tookOver.Reset();
                    recorder.StartRecording();
                    var took = Stopwatch.GetElapsedTime(starting).TotalMilliseconds;

                    if (previous is not null)
                    {
                        _tookOver.Wait(s_handover);
                    }

                    lock (_gate)
                    {
                        _pending = null;
                        if (_pendingStopped)
                        {
                            throw new InvalidOperationException("The new recorder stopped");
                        }

                        if (_recorder != recorder)
                        {
                            _recorder = recorder;
                            _expectedFrame = null;
                        }

                        Problem = null;
                    }

                    Release(previous);
                    (_deviceId, _from, _offDefault) = (endpoint?.ID, from, false);
                    (_endpoint, endpoint) = (endpoint, _endpoint);
                    s_logger.Info(
                        $"Started Recording Sound: Kind={kind}, From={from}{(took >= 100 ? $", Took={took:0} ms" : "")}"
                    );
                }
                catch (Exception exception)
                    when (exception
                            is COMException
                                or InvalidOperationException
                                or ArgumentException
                                or NotSupportedException
                                or UnauthorizedAccessException
                    )
                {
                    lock (_gate)
                    {
                        _pending = null;
                    }

                    if (recorder is not null && recorder != _recorder)
                    {
                        Release(recorder);
                    }

                    if (Problem is null && _recorder is not null)
                    {
                        _offDefault = true;
                        s_logger.Warn(
                            $"Failed To Start Recording Sound: Kind={kind}, Error={exception.GetType().Name}, Kept={_from}"
                        );
                        return;
                    }

                    if (Problem is null)
                    {
                        s_logger.Warn(
                            $"Failed To Start Recording Sound: Kind={kind}, Error={exception.GetType().Name}"
                        );
                    }

                    Disconnect();

                    Problem =
                        FollowsDefault && exception.HResult == NoDevice
                            ? null
                            : $"{kind} Unavailable";
                    if (Problem is not null)
                    {
                        KeepConnecting();
                    }
                }
                finally
                {
                    endpoint?.Dispose();
                }
            }
        }

        private MMDevice? Target()
        {
            if (processId != 0)
            {
                return null;
            }

            var picked = AudioDevices.Find(mixer._enumerator, deviceId);
            FollowsDefault = picked is null;
            return picked ?? mixer._enumerator.GetDefaultAudioEndpoint(Flow, Role.Console);
        }

        private (WasapiRecorder Recorder, string From) Build(MMDevice? endpoint)
        {
            var format = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, Channels);
            if (processId != 0)
            {
                using var process = Process.GetProcessById(processId);
                var name = process.ProcessName;

                var recorder = new WasapiRecorderBuilder()
                    .WithProcessLoopback(
                        (uint)processId,
                        ProcessLoopbackMode.IncludeTargetProcessTree
                    )
                    .WithFormat(format)
                    .WithBufferLength(BufferMilliseconds)
                    .WithMmcssThreadPriority(ThreadClass)
                    .BuildAsync()
                    .GetAwaiter()
                    .GetResult();
                return (recorder, $"{name} ({processId}) And Its Children");
            }

            var builder = new WasapiRecorderBuilder()
                .WithDevice(endpoint!)
                .WithFormat(format)
                .WithBufferLength(BufferMilliseconds)
                .WithMmcssThreadPriority(ThreadClass);
            builder = loopback
                ? builder.WithLoopbackCapture()
                : builder.WithRawWhereOffered(endpoint!);

            return (builder.Build(), endpoint!.FriendlyName);
        }

        public void CompareWithWindows(bool isPlaying)
        {
            if (_heard)
            {
                if (_deafLooks >= DeafLooks)
                {
                    s_logger.Debug($"Heard A Playing Process Again: Kind={kind}, From={_from}");
                }

                (_heard, _deafLooks) = (false, 0);
                return;
            }

            if (!isPlaying || ++_deafLooks % DeafLooks != 0)
            {
                return;
            }

            if (!BitOperations.IsPow2(_deafLooks / DeafLooks))
            {
                return;
            }

            s_logger.Debug(
                $"Got No Sound From A Playing Process: Kind={kind}, From={_from}, Looks={_deafLooks}"
            );
            Connect();
        }

        private void Disconnect()
        {
            WasapiRecorder? recorder;
            lock (_gate)
            {
                recorder = _recorder;
                _recorder = null;
            }

            Release(recorder);
            _endpoint?.Dispose();
            (_endpoint, _deviceId) = (null, null);
        }

        private static void Release(WasapiRecorder? recorder)
        {
            try
            {
                recorder?.Dispose();
            }
            catch (COMException) { }
        }

        private void OnStopped(WasapiRecorder from, StoppedEventArgs eventArgs)
        {
            lock (_gate)
            {
                if (from == _pending)
                {
                    _pendingStopped = true;
                    _tookOver.Set();
                    return;
                }

                if (from != _recorder)
                {
                    return;
                }
            }

            if (eventArgs.Exception is { } exception && !_disposed)
            {
                s_logger.Warn(
                    $"Lost A Sound Device: Kind={kind}, Error={exception.GetType().Name}"
                );
                Problem = $"{kind} Disconnected";
                KeepConnecting();
            }
        }

        private void KeepConnecting()
        {
            if (Interlocked.Exchange(ref _reconnecting, 1) == 1)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var wait = TimeSpan.FromSeconds(1);
                    do
                    {
                        await Task.Delay(wait);
                        Connect();
                        wait = s_reconnect;
                    } while (Problem is not null && !_disposed);
                }
                finally
                {
                    _reconnecting = 0;
                }
            });
        }

        private void OnData(
            WasapiRecorder from,
            ReadOnlySpan<byte> buffer,
            AudioClientBufferFlags flags,
            long performanceCounter
        )
        {
            var samples = MemoryMarshal.Cast<byte, float>(buffer);
            var frames = samples.Length / Channels;
            if (frames == 0)
            {
                return;
            }

            var silent = flags.HasFlag(AudioClientBufferFlags.Silent);
            var mutedUntil =
                loopback && processId == 0
                    ? Interlocked.Read(ref mixer._muteUntilFrame)
                    : long.MinValue;
            var hasSound = !silent && samples.ContainsAnyExcept(0f);
            lock (_gate)
            {
                if (from == _pending)
                {
                    if (!hasSound)
                    {
                        return;
                    }

                    (_recorder, _pending, _expectedFrame) = (from, null, null);
                    _tookOver.Set();
                }
                else if (from != _recorder)
                {
                    return;
                }

                _heard |= hasSound;

                var trusted =
                    performanceCounter > 0 && !flags.HasFlag(AudioClientBufferFlags.TimestampError);
                var frame = trusted
                    ? mixer.FrameOfPerformanceCounter(performanceCounter)
                    : _expectedFrame ?? mixer.CurrentFrame();
                if (
                    _expectedFrame is { } expected
                    && Math.Abs(frame - expected) <= ContinuityFrames
                    && !flags.HasFlag(AudioClientBufferFlags.DataDiscontinuity)
                )
                {
                    var step =
                        Math.Abs(frame - expected) > DriftFrames ? Math.Sign(frame - expected) : 0;
                    if (step > 0 && expected - 1 >= _drainedFrame)
                    {
                        var gap = (int)(expected % RingFrames) * Channels;
                        var previous = (int)((expected - 1) % RingFrames) * Channels;
                        _ring[gap] = _ring[previous];
                        _ring[gap + 1] = _ring[previous + 1];
                    }

                    _slewedFrames += step;
                    frame = expected + step;
                }

                _expectedFrame = frame + frames;
                var late = Math.Clamp(_drainedFrame - Math.Max(frame, leadFrames), 0, frames);
                if (late > 0 && frame + frames > leadFrames)
                {
                    NoteLate(late, mixer.CurrentFrame() - frame);
                }
                else
                {
                    _lastWasLate = false;
                }

                for (var index = 0; index < frames; index++)
                {
                    var position = frame + index;
                    if (position < _drainedFrame || position >= _drainedFrame + RingFrames)
                    {
                        continue;
                    }

                    var slot = (int)(position % RingFrames) * Channels;
                    var quiet = silent || position < mutedUntil;
                    _ring[slot] = quiet ? 0 : samples[index * Channels];
                    _ring[slot + 1] = quiet ? 0 : samples[(index * Channels) + 1];
                }
            }
        }

        private void NoteLate(long frames, long behind)
        {
            var now = DateTime.Now;
            _lateSince ??= now;
            _lateUntil = now;
            _lateSeen = Stopwatch.GetTimestamp();
            _lateFrames += frames;
            _lateWorstFrames = Math.Max(_lateWorstFrames, behind);
            _lateGaps += _lastWasLate ? 0 : 1;
            _lastWasLate = true;
        }

        public void ReportLate(bool closing)
        {
            string report;
            lock (_gate)
            {
                if (
                    _lateSince is not { } since
                    || (!closing && Stopwatch.GetElapsedTime(_lateSeen) < s_lateQuiet)
                )
                {
                    return;
                }

                report = string.Create(
                    CultureInfo.InvariantCulture,
                    $"Dropped Late Sound: Kind={kind}, Dropped={_lateFrames * 1000 / SampleRate} ms, Gaps={_lateGaps}, From={since:HH:mm:ss}, To={_lateUntil:HH:mm:ss}, Worst={_lateWorstFrames * 1000 / SampleRate} ms"
                );
                (_lateSince, _lateFrames, _lateWorstFrames, _lateGaps) = (null, 0, 0, 0);
            }

            s_logger.Warn(report);
        }

        public void Drain(long fromFrame, float[] mix, int stride)
        {
            lock (_gate)
            {
                var frames = mix.Length / stride;
                for (var index = 0; index < frames; index++)
                {
                    var slot = (int)((fromFrame + leadFrames + index) % RingFrames) * Channels;
                    var target = (index * stride) + channelOffset;
                    mix[target] += _ring[slot];
                    mix[target + 1] += _ring[slot + 1];
                    _ring[slot] = 0;
                    _ring[slot + 1] = 0;
                }

                _drainedFrame = fromFrame + leadFrames + frames;
            }
        }

        public void Dispose()
        {
            lock (_connection)
            {
                _disposed = true;
                Disconnect();
                _tookOver.Dispose();
            }

            ReportLate(closing: true);

            if (_slewedFrames != 0)
            {
                s_logger.Debug($"Slewed A Device Clock: Kind={kind}, Frames={_slewedFrames}");
            }
        }
    }
}
