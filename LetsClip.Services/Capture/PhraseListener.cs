using System.Numerics.Tensors;
using System.Text.RegularExpressions;
using SherpaOnnx;

namespace LetsClip.Services.Capture;

public sealed partial class PhraseListener : IDisposable
{
    public const int SampleRate = 16000;

    private const string Keywords = "keywords.txt";
    private const string Phrase = "CLIP_THAT";

    private const float Boost = 2;
    private const float Threshold = 0.1f;
    private const int Paths = 8;

    private const int PartLength = SampleRate / 100;
    private const float Loudness = 0.2f;
    private const float LargestGain = 30;
    private const float Fading = 0.995f;

    private static readonly string s_folder = Path.Combine(AppContext.BaseDirectory, "Voice");
    private static readonly Lock s_loading = new();

    private readonly KeywordSpotter _spotter;
    private readonly OnlineRecognizer _writer;
    private readonly OnlineStream _spotted;
    private readonly OnlineStream _written;
    private float _loudest;

    public PhraseListener()
    {
        if (!File.Exists(Path.Combine(s_folder, Keywords)))
        {
            throw new FileNotFoundException(null, Keywords);
        }

        var model = new OnlineModelConfig { Tokens = "tokens.txt" };
        model.Transducer.Encoder = "encoder.onnx";
        model.Transducer.Decoder = "decoder.onnx";
        model.Transducer.Joiner = "joiner.onnx";
        var features = new FeatureConfig { SampleRate = SampleRate };

        lock (s_loading)
        {
            var folder = Environment.CurrentDirectory;
            Environment.CurrentDirectory = s_folder;
            try
            {
                _spotter = new KeywordSpotter(
                    new KeywordSpotterConfig
                    {
                        FeatConfig = features,
                        ModelConfig = model,
                        KeywordsFile = Keywords,
                        KeywordsScore = Boost,
                        KeywordsThreshold = Threshold,
                        MaxActivePaths = Paths,
                    }
                );
                _writer = new OnlineRecognizer(
                    new OnlineRecognizerConfig
                    {
                        FeatConfig = features,
                        ModelConfig = model,
                        DecodingMethod = "modified_beam_search",
                        MaxActivePaths = Paths,
                        EnableEndpoint = 1,
                    }
                );
            }
            finally
            {
                Environment.CurrentDirectory = folder;
            }
        }

        _spotted = _spotter.CreateStream();
        _written = _writer.CreateStream();
    }

    public bool Hears(float[] samples)
    {
        Level(samples);
        _spotted.AcceptWaveform(SampleRate, samples);
        _written.AcceptWaveform(SampleRate, samples);

        var heard = false;
        while (_spotter.IsReady(_spotted))
        {
            _spotter.Decode(_spotted);
            var said = _spotter.GetResult(_spotted).Keyword;
            if (said.Length > 0)
            {
                _spotter.Reset(_spotted);
                heard |= said == Phrase;
            }
        }

        while (_writer.IsReady(_written))
        {
            _writer.Decode(_written);
            heard |= PhraseInWords.IsMatch(_writer.GetResult(_written).Text);
        }

        if (heard)
        {
            _spotter.Reset(_spotted);
        }

        if (heard || _writer.IsEndpoint(_written))
        {
            _writer.Reset(_written);
        }

        return heard;
    }

    public void Dispose()
    {
        _spotted.Dispose();
        _written.Dispose();
        _spotter.Dispose();
        _writer.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Level(Span<float> samples)
    {
        while (!samples.IsEmpty)
        {
            var part = samples[..Math.Min(PartLength, samples.Length)];
            var peak = Math.Abs(TensorPrimitives.MaxMagnitude<float>(part));
            _loudest = Math.Max(peak, _loudest * Fading);
            TensorPrimitives.Multiply(part, Math.Min(LargestGain, Loudness / _loudest), part);
            samples = samples[part.Length..];
        }
    }

    [GeneratedRegex(@"\bCLIP(PED)? (TH|D|A|IT\b)")]
    private static partial Regex PhraseInWords { get; }
}
