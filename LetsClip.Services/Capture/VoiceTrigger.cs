using System.Runtime.InteropServices;
using System.Threading.Channels;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NLog;

namespace LetsClip.Services.Capture;

public sealed class VoiceTrigger : IDisposable
{
    private static readonly TimeSpan s_reopen = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_retry = TimeSpan.FromSeconds(10);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly Lock _gate = new();
    private string? _deviceId;
    private CancellationTokenSource? _listening;

    public event Action? Heard;

    public void Follow(string? deviceId)
    {
        lock (_gate)
        {
            if (deviceId == _deviceId)
            {
                return;
            }

            _deviceId = deviceId;
            _listening?.Cancel();
            _listening = null;
            if (deviceId is not null)
            {
                _listening = new CancellationTokenSource();
                var token = _listening.Token;
                _ = Task.Run(() => ListenAsync(deviceId, token), CancellationToken.None);
            }
        }
    }

    private async Task ListenAsync(string deviceId, CancellationToken cancel)
    {
        var failed = false;
        try
        {
            using var listener = new PhraseListener();
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    await HearAsync(listener, deviceId, cancel);
                    failed = false;
                    await Task.Delay(s_reopen, cancel);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    if (!failed)
                    {
                        s_logger.Warn(
                            $"Failed To Listen For Clip That: Error={exception.GetType().Name}"
                        );
                    }

                    failed = true;
                    await Task.Delay(s_retry, cancel);
                }
            }
        }
        catch (OperationCanceledException)
        {
            s_logger.Info("Stopped Listening For Clip That");
        }
        catch (Exception exception)
        {
            s_logger.Error($"Failed To Load The Voice Model: Error={exception.GetType().Name}");
        }
    }

    private async Task HearAsync(PhraseListener listener, string deviceId, CancellationToken cancel)
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice Wanted() =>
            AudioDevices.Find(enumerator, deviceId)
            ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);

        using var microphone = Wanted();
        var sound = Channel.CreateUnbounded<float[]>();
        using var recorder = new WasapiRecorderBuilder()
            .WithDevice(microphone)
            .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(PhraseListener.SampleRate, 1))
            .WithBufferLength(500)
            .WithRawWhereOffered(microphone)
            .Build();
        recorder.DataAvailable += (buffer, flags, _, _) =>
            sound.Writer.TryWrite(
                flags.HasFlag(AudioClientBufferFlags.Silent)
                    ? new float[buffer.Length / sizeof(float)]
                    : MemoryMarshal.Cast<byte, float>(buffer).ToArray()
            );
        recorder.RecordingStopped += (_, _) => sound.Writer.TryComplete();
        recorder.StartRecording();
        s_logger.Info($"Started Listening For Clip That: Device={microphone.FriendlyName}");

        var listened = microphone.ID;
        using var watch = AudioDevices.WatchChanges(() =>
            Task.Run(() =>
            {
                try
                {
                    using var wanted = Wanted();
                    if (wanted.ID != listened)
                    {
                        sound.Writer.TryComplete();
                    }
                }
                catch (Exception)
                {
                    sound.Writer.TryComplete();
                }
            })
        );
        await foreach (var samples in sound.Reader.ReadAllAsync(cancel))
        {
            if (listener.Hears(samples))
            {
                s_logger.Info("Heard Clip That");
                Heard?.Invoke();
            }
        }
    }

    public void Dispose()
    {
        Follow(null);
        GC.SuppressFinalize(this);
    }
}
