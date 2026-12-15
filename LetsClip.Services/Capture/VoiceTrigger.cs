using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NLog;
using SherpaOnnx;

namespace LetsClip.Services.Capture;

public sealed class VoiceTrigger : IDisposable
{
    // The Phrase, As Accents Say It, And Its Sound-Alikes
    private const string Keywords = "keywords.txt";
    private const string Phrase = "CLIP_THAT";

    // What The Keyword Model Was Trained On
    private const int SampleRate = 16000;

    // Measured, A Higher Bar Only Missed More
    private const float Boost = 2;
    private const float Threshold = 0.1f;
    private const int Paths = 8;

    internal static string Folder { get; } = Path.Combine(AppContext.BaseDirectory, "Voice");

    // A Listen That Failed Is Tried Again This Often
    private static readonly TimeSpan s_retry = TimeSpan.FromSeconds(10);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // The Process Has One Current Folder
    private static readonly Lock s_loading = new();

    private readonly Lock _gate = new();
    private string? _deviceId;
    private CancellationTokenSource? _listening;

    public event Action? Heard;

    public void Follow(string? deviceId)
    {
        // Null Stops, The Same Microphone Goes On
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
        // Every Failure Tries Again, Logged Once Until It Works
        var failed = false;
        try
        {
            using var spotter = LoadModel();
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    await HearAsync(spotter, deviceId, cancel);
                    failed = false;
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
            // A Missing File Or Library Only Costs The Voice
            s_logger.Error($"Failed To Load The Voice Model: Error={exception.GetType().Name}");
        }
    }

    private static KeywordSpotter LoadModel()
    {
        // Without Its Files It Would Fail On The First Sound
        if (!File.Exists(Path.Combine(Folder, Keywords)))
        {
            throw new FileNotFoundException(null, Keywords);
        }

        var config = new KeywordSpotterConfig
        {
            KeywordsFile = Keywords,
            KeywordsScore = Boost,
            KeywordsThreshold = Threshold,
            MaxActivePaths = Paths,
        };
        config.FeatConfig.SampleRate = SampleRate;
        config.ModelConfig.Transducer.Encoder = "encoder.onnx";
        config.ModelConfig.Transducer.Decoder = "decoder.onnx";
        config.ModelConfig.Transducer.Joiner = "joiner.onnx";
        config.ModelConfig.Tokens = "tokens.txt";

        // Names Alone, It Cannot Read Every Folder Name
        lock (s_loading)
        {
            var folder = Environment.CurrentDirectory;
            Environment.CurrentDirectory = Folder;
            try
            {
                return new KeywordSpotter(config);
            }
            finally
            {
                Environment.CurrentDirectory = folder;
            }
        }
    }

    private async Task HearAsync(KeywordSpotter spotter, string deviceId, CancellationToken cancel)
    {
        // The Picked Microphone, Or The Default While It Is Gone
        using var enumerator = new MMDeviceEnumerator();
        MMDevice Wanted() =>
            AudioDevices.Find(enumerator, deviceId)
            ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);

        using var microphone = Wanted();
        using var stream = spotter.CreateStream();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var recorder = new WasapiRecorderBuilder()
            .WithDevice(microphone)
            .WithFormat(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1))
            .WithBufferLength(500)
            .WithRawWhereOffered(microphone)
            .Build();
        recorder.DataAvailable += (buffer, flags, _, _) =>
        {
            var samples = flags.HasFlag(AudioClientBufferFlags.Silent)
                ? new float[buffer.Length / sizeof(float)]
                : MemoryMarshal.Cast<byte, float>(buffer).ToArray();
            stream.AcceptWaveform(SampleRate, samples);
            while (spotter.IsReady(stream))
            {
                spotter.Decode(stream);
                var said = spotter.GetResult(stream).Keyword;
                if (said.Length > 0)
                {
                    spotter.Reset(stream);
                }

                if (said == Phrase)
                {
                    s_logger.Info("Heard Clip That");
                    Heard?.Invoke();
                }
            }
        };
        recorder.RecordingStopped += (_, _) => ended.TrySetResult();
        recorder.StartRecording();
        s_logger.Info($"Started Listening For Clip That: Device={microphone.FriendlyName}");

        // Unplugged, Back Again Or Another Default Starts Over
        // Windows Tells Of Each Change, Checked Off Its Callback Thread
        var listened = microphone.ID;
        using var watch = AudioDevices.WatchChanges(() =>
            Task.Run(() =>
            {
                try
                {
                    using var wanted = Wanted();
                    if (wanted.ID != listened)
                    {
                        ended.TrySetResult();
                    }
                }
                catch (Exception)
                {
                    // None Found Or Already Ended, The Next Listen Looks Anew
                    ended.TrySetResult();
                }
            })
        );
        await ended.Task.WaitAsync(cancel);
    }

    public void Dispose()
    {
        Follow(null);
        GC.SuppressFinalize(this);
    }
}
