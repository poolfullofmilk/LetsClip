using System.Diagnostics;
using System.Runtime.InteropServices;
using LetsClip.Services.Games;
using NAudio.CoreAudioApi;
using NLog;

namespace LetsClip.Services.Capture;

public sealed partial class AudioMixer : IDisposable
{
    public const int SampleRate = 48000;
    private const int Channels = 2;

    private const int TrailFrames = SampleRate * 300 / 1000;

    private const int BufferMilliseconds = 1000;

    private const string ThreadClass = "Audio";

    private const int ChunkFrames = SampleRate / 25;

    private const int NoDevice = unchecked((int)0x80070490);

    private static readonly TimeSpan s_lookPeriod = TimeSpan.FromSeconds(2);

    private const int RetryLooks = 5;
    private const string GameKind = "Game Audio";
    private const string VoiceKind = "Voice Chat Audio";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly long _origin;
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notifications;
    private readonly int _outputChannels;

    private readonly NoiseCleaner? _cleaner;
    private readonly bool _microphoneApart;
    private readonly int _voiceOffset;

    private volatile AudioSource[] _sources = [];
    private readonly Lock _sourcesGate = new();
    private readonly Timer? _processWatch;

    private readonly int _game;
    private readonly HashSet<int> _sounding = [];
    private int _looks;
    private Thread? _writer;
    private volatile bool _stopping;
    private long _emittedFrames;
    private long _muteUntilFrame = long.MinValue;

    private volatile float _halfMicrophoneVolume;

    private volatile float _halfVoiceVolume;
    private readonly bool _voiceApart;

    public AudioMixer(long originTimestamp, CaptureOptions options)
    {
        _origin = originTimestamp;
        _microphoneApart = options.SeparatesMicrophone;
        _voiceApart = options.SeparatesVoice;
        _voiceOffset = Channels + (_microphoneApart ? Channels + 1 : 0);
        _outputChannels = _voiceOffset + (_voiceApart ? Channels + 1 : 0);
        SetMicrophoneVolume(options.MicrophoneVolume);
        SetVoiceVolume(options.VoiceVolume);
        if (_voiceApart)
        {
            _game = options.GameProcess;
            _sources = [new AudioSource(this, GameKind, "", true, 0, _game)];
        }
        else if (options.SystemAudio)
        {
            _sources = [new AudioSource(this, "System Audio", AudioDevices.AutomaticId, true, 0)];
        }

        if (options.MicrophoneId is { } microphoneId)
        {
            _cleaner = options.CleanMicrophone ? NoiseCleaner.Start() : null;
            _sources =
            [
                .. _sources,
                new AudioSource(
                    this,
                    "Microphone",
                    microphoneId,
                    false,
                    _microphoneApart ? Channels : 0,
                    leadFrames: _cleaner is null ? 0 : NoiseCleaner.DelayFrames
                ),
            ];
        }

        _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notifications.DefaultDeviceChanged += (_, eventArgs) =>
            Reconnect(source =>
                source.FollowsDefault
                && eventArgs.Flow == source.Flow
                && eventArgs.Role == Role.Console
            );
        _notifications.DeviceStateChanged += (_, eventArgs) =>
            Reconnect(source =>
                eventArgs.NewState == DeviceState.Active && source.Wants(eventArgs.DeviceId)
            );
        _notifications.DeviceAdded += (_, eventArgs) =>
            Reconnect(source => source.Wants(eventArgs.DeviceId));
        foreach (var source in _sources)
        {
            _ = Task.Run(source.Connect);
        }

        if (_voiceApart)
        {
            _processWatch = new Timer(_ => FollowProcesses());
            _processWatch.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    public string? Problem =>
        _sources
            .Select(source => source.Problem ?? (source.IsDeaf ? $"{source.Kind} Not Heard" : null))
            .FirstOrDefault(problem => problem is not null);

    private void FollowProcesses()
    {
        try
        {
            var tree = ProcessTree.Read();
            var sounding = AudioDevices.SoundingProcesses();
            lock (_sourcesGate)
            {
                if (!_stopping && tree.Nodes.Count > 0)
                {
                    Follow(tree, sounding);
                }
            }
        }
        catch (Exception exception)
        {
            s_logger.Debug($"Failed To Look For Sound: Error={exception.GetType().Name}");
        }
        finally
        {
            try
            {
                if (!_stopping)
                {
                    _processWatch?.Change(s_lookPeriod, Timeout.InfiniteTimeSpan);
                }
            }
            catch (ObjectDisposedException) { }
        }
    }

    private void Follow(ProcessTree tree, IReadOnlyDictionary<int, bool> sounding)
    {
        _sounding.UnionWith(sounding.Keys);
        _sounding.RemoveWhere(process => !tree.Contains(process));
        var plan = SoundPlan.PlanFor(tree, _game, GameWatcher.VoiceApps(tree), _sounding);

        foreach (
            var gone in _sources.Where(source =>
                source.ProcessId != 0 && !plan.Any(planned => IsFor(source, planned))
            )
        )
        {
            _sources = [.. _sources.Where(source => source != gone)];
            gone.Dispose();
        }

        if (++_looks % RetryLooks == 0)
        {
            foreach (
                var failed in _sources.Where(source =>
                    source is { ProcessId: not 0, Problem: not null }
                )
            )
            {
                failed.Connect();
            }
        }

        foreach (var planned in plan)
        {
            if (_stopping || _sources.Any(source => IsFor(source, planned)))
            {
                continue;
            }

            var source = new AudioSource(
                this,
                planned.IsVoice ? VoiceKind : GameKind,
                "",
                true,
                planned.IsVoice ? _voiceOffset : 0,
                planned.ProcessId
            );
            source.Connect();
            _sources = [.. _sources, source];
        }

        foreach (var source in _sources.Where(source => source.ProcessId != 0))
        {
            source.CompareWithWindows(
                sounding.Any(process =>
                    process.Value
                    && (
                        process.Key == source.ProcessId
                        || tree.ParentOf(process.Key) == source.ProcessId
                    )
                )
            );
        }

        static bool IsFor(AudioSource source, (int ProcessId, bool IsVoice) planned)
        {
            return source.ProcessId == planned.ProcessId
                && source.Kind == (planned.IsVoice ? VoiceKind : GameKind);
        }
    }

    public void Attach(Stream output)
    {
        _writer = new Thread(() => WriteLoop(output))
        {
            IsBackground = true,
            Name = "LetsClip Audio Writer",
            Priority = ThreadPriority.AboveNormal,
        };
        _writer.Start();
    }

    public void SetMicrophoneVolume(double volume)
    {
        _halfMicrophoneVolume = (float)(volume / 2);
    }

    public void SetVoiceVolume(double volume)
    {
        _halfVoiceVolume = (float)(volume / 2);
    }

    public void MuteSystemAudio(TimeSpan duration)
    {
        Interlocked.Exchange(
            ref _muteUntilFrame,
            CurrentFrame() + (long)(duration.TotalSeconds * SampleRate)
        );
    }

    private long CurrentFrame()
    {
        return (long)(
            (Stopwatch.GetTimestamp() - _origin) * (double)SampleRate / Stopwatch.Frequency
        );
    }

    private long FrameOfPerformanceCounter(long hundredNanoseconds)
    {
        var originHundreds = _origin * 10_000_000.0 / Stopwatch.Frequency;
        return (long)((hundredNanoseconds - originHundreds) * SampleRate / 10_000_000);
    }

    private void Reconnect(Func<AudioSource, bool> matches)
    {
        var targets = _sources.Where(matches).ToList();
        if (targets.Count == 0 || _stopping)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            foreach (var source in targets)
            {
                source.Connect();
            }
        });
    }

    private void WriteLoop(Stream output)
    {
        var mix = new float[ChunkFrames * _outputChannels];
        try
        {
            while (!_stopping)
            {
                if (_emittedFrames + ChunkFrames > CurrentFrame() - TrailFrames)
                {
                    Thread.Sleep(20);
                    continue;
                }

                Array.Clear(mix);
                foreach (var source in _sources)
                {
                    source.Drain(_emittedFrames, mix, _outputChannels);
                }

                _cleaner?.Clean(mix, Channels, _outputChannels);
                if (_microphoneApart)
                {
                    WriteLevel(mix, Channels * 2, _halfMicrophoneVolume);
                }

                if (_voiceApart)
                {
                    WriteLevel(mix, _voiceOffset + Channels, _halfVoiceVolume);
                }

                for (var index = 0; index < mix.Length; index++)
                {
                    if (!float.IsFinite(mix[index]))
                    {
                        mix[index] = 0;
                    }
                }

                output.Write(MemoryMarshal.AsBytes(mix.AsSpan()));
                _emittedFrames += ChunkFrames;
                foreach (var source in _sources)
                {
                    source.ReportLate(closing: false);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
        catch (Exception exception)
        {
            s_logger.Warn($"Failed To Write Audio: Error={exception.GetType().Name}");
        }
    }

    private void WriteLevel(float[] mix, int channel, float level)
    {
        for (var index = channel; index < mix.Length; index += _outputChannels)
        {
            mix[index] = level;
        }
    }

    public void Dispose()
    {
        _stopping = true;
        _processWatch?.Dispose();
        _writer?.Join(TimeSpan.FromSeconds(2));
        _cleaner?.Dispose();
        _notifications.Dispose();
        lock (_sourcesGate)
        {
            foreach (var source in _sources)
            {
                source.Dispose();
            }
        }

        _enumerator.Dispose();
        GC.SuppressFinalize(this);
    }
}
