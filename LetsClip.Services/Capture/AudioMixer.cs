using System.Diagnostics;
using System.Runtime.InteropServices;
using LetsClip.Services.Games;
using NAudio.CoreAudioApi;
using NLog;

namespace LetsClip.Services.Capture;

public sealed partial class AudioMixer : IDisposable
{
    // Stereo Float At 48 kHz, The Encoder Reads It Raw
    public const int SampleRate = 48000;
    private const int Channels = 2;

    // Writes Trail Real Time So Late Packets Still Land
    private const int TrailFrames = SampleRate * 300 / 1000;

    // Windows Keeps A Second While A Capture Thread Waits
    private const int BufferMilliseconds = 1000;

    // Capture Threads Run In Windows' Audio Class, Never Starved
    private const string ThreadClass = "Audio";

    // 40 ms Chunks, Fewer Wakeups Keep The CPU Asleep
    private const int ChunkFrames = SampleRate / 25;

    // E_NOTFOUND, Windows Has No Device Of That Kind At All
    private const int NoDevice = unchecked((int)0x80070490);

    // A Voice App Started Or Closed Is Noticed Within This
    private static readonly TimeSpan s_voiceCheckPeriod = TimeSpan.FromSeconds(10);
    private const string VoiceKind = "Voice Chat Audio";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly long _origin;
    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _notifications;
    private readonly int _outputChannels;

    // Microphone On Three And Four, Volume Five, Voice After
    private readonly bool _microphoneApart;
    private readonly int _voiceOffset;

    // Replaced Whole, The Writer Reads One List Per Chunk
    private volatile AudioSource[] _sources = [];
    private readonly Lock _sourcesGate = new();
    private readonly Timer? _voiceWatch;

    // The Game And Its Starter, Both Trees Hold It
    private readonly int[] _holdingGame = [];
    private Thread? _writer;
    private volatile bool _stopping;
    private long _emittedFrames;
    private long _muteUntilFrame = long.MinValue;

    // Halved On Its Channel, FFmpeg Doubles It Back
    private volatile float _halfMicrophoneVolume;

    // Voice Chat's Level Rides Its Own Channel, Halved Too
    private volatile float _halfVoiceVolume;
    private readonly bool _voiceApart;

    public AudioMixer(
        long originTimestamp,
        string? systemId,
        string? microphoneId,
        bool separateMicrophone,
        bool separateVoice,
        double microphoneVolume,
        int gameProcess,
        double voiceVolume
    )
    {
        // A Separate Microphone Takes Three Channels, Voice Two More
        _origin = originTimestamp;
        _microphoneApart = separateMicrophone;
        _voiceApart = separateVoice;
        _voiceOffset = separateVoice ? Channels + (separateMicrophone ? Channels + 1 : 0) : 0;
        _outputChannels =
            Channels + (separateMicrophone ? Channels + 1 : 0) + (separateVoice ? Channels + 1 : 0);
        SetMicrophoneVolume(microphoneVolume);
        SetVoiceVolume(voiceVolume);
        if (systemId is not null && gameProcess != 0)
        {
            // Only The Game And Voice Chat, Each With Its Children
            _holdingGame = [gameProcess, GameWatcher.StarterOf(gameProcess)];
            _sources = [new AudioSource(this, "Game Audio", "", true, 0, gameProcess)];
        }
        else if (systemId is not null)
        {
            _sources = [new AudioSource(this, "System Audio", systemId, true, 0)];
        }

        if (microphoneId is not null)
        {
            _sources =
            [
                .. _sources,
                new AudioSource(
                    this,
                    "Microphone",
                    microphoneId,
                    false,
                    separateMicrophone ? Channels : 0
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
            // A Slow Device Joins Later, Capture Starts Without It
            _ = Task.Run(source.Connect);
        }

        if (systemId is not null && gameProcess != 0)
        {
            _voiceWatch = new Timer(_ => FollowVoiceApps());
            _voiceWatch.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    public string? Problem =>
        _sources.Select(source => source.Problem).FirstOrDefault(problem => problem is not null);

    private void FollowVoiceApps()
    {
        // Voice Apps Get Recorders, Closed Ones Go
        try
        {
            // Ponytail: A Voice App That Started The Game Stays Out
            var voices = GameWatcher.VoiceProcesses().Except(_holdingGame).ToList();
            lock (_sourcesGate)
            {
                Follow(voices);
            }
        }
        catch (Exception exception)
        {
            // A Throwing Timer Ends LetsClip, The Game Still Records
            s_logger.Debug($"Failed To Look For Voice Apps: Error={exception.GetType().Name}");
        }
        finally
        {
            try
            {
                if (!_stopping)
                {
                    _voiceWatch?.Change(s_voiceCheckPeriod, Timeout.InfiniteTimeSpan);
                }
            }
            catch (ObjectDisposedException)
            {
                // The Session Ended Meanwhile
            }
        }
    }

    private void Follow(List<int> running)
    {
        // Swapped Whole, The Writer Reads One List Per Chunk
        foreach (
            var gone in _sources.Where(source =>
                source.Kind == VoiceKind && !running.Contains(source.ProcessId)
            )
        )
        {
            _sources = [.. _sources.Where(source => source != gone)];
            gone.Dispose();
        }

        // A Source That Failed To Connect Tries Again
        foreach (
            var silent in _sources.Where(source =>
                source is { ProcessId: not 0, Problem: not null }
            )
        )
        {
            silent.Connect();
        }

        foreach (var process in running)
        {
            if (_stopping || _sources.Any(source => source.ProcessId == process))
            {
                continue;
            }

            var source = new AudioSource(this, VoiceKind, "", true, _voiceOffset, process);
            source.Connect();
            _sources = [.. _sources, source];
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
        // The Encoder Multiplies The Cleaned Microphone By It, No Restart
        _halfMicrophoneVolume = (float)(volume / 2);
    }

    public void SetVoiceVolume(double volume)
    {
        // The Encoder Multiplies Cleaned Voice Chat By It, No Restart
        _halfVoiceVolume = (float)(volume / 2);
    }

    public void MuteSystemAudio(TimeSpan duration)
    {
        // Our Own Save Chime Never Lands In The Next Clip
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
        // WASAPI Hands Its QPC Time In 100 ns Units
        var originHundreds = _origin * 10_000_000.0 / Stopwatch.Frequency;
        return (long)((hundredNanoseconds - originHundreds) * SampleRate / 10_000_000);
    }

    private void Reconnect(Func<AudioSource, bool> matches)
    {
        // Notifications Run On The Audio Thread, WASAPI Calls Deadlock There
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

                // Each Level Rides Its Own Channel, Applied After Cleaning
                if (_microphoneApart)
                {
                    WriteLevel(mix, Channels * 2, _halfMicrophoneVolume);
                }

                if (_voiceApart)
                {
                    WriteLevel(mix, _voiceOffset + Channels, _halfVoiceVolume);
                }

                // Loud Sums Stay Whole For FFmpeg's Limiter, Never Clipped Here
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
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            // The Encoder Closed Its Input, The Recorder Reports Why
        }
        catch (Exception exception)
        {
            // A Throwing Thread Ends LetsClip, The Stall Check Restarts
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
        _voiceWatch?.Dispose();
        _writer?.Join(TimeSpan.FromSeconds(2));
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
