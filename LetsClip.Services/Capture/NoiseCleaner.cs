using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NLog;

namespace LetsClip.Services.Capture;

internal sealed partial class NoiseCleaner : IDisposable
{
    private const string Library = @"Voice\rnnoise.dll";
    private const int FrameSize = 480;
    private const float FullScale = 32768;

    public const int DelayFrames = FrameSize * 3;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly State _state = Create(0);
    private readonly float[] _noisy = new float[FrameSize];
    private readonly float[] _clean = new float[FrameSize];
    private int _position;

    public static NoiseCleaner? Start()
    {
        try
        {
            return new NoiseCleaner();
        }
        catch (DllNotFoundException)
        {
            s_logger.Warn("Failed To Clean The Microphone: Reason=Library Missing");
            return null;
        }
    }

    public void Clean(Span<float> samples, int first, int stride)
    {
        for (var index = first; index < samples.Length; index += stride)
        {
            var sample = (samples[index] + samples[index + 1]) / 2;
            samples[index] = samples[index + 1] = _clean[_position] / FullScale;
            _noisy[_position] = float.IsFinite(sample) ? Math.Clamp(sample, -1, 1) * FullScale : 0;
            if (++_position == FrameSize)
            {
                _ = Process(_state, _clean, _noisy);
                _position = 0;
            }
        }
    }

    public void Dispose()
    {
        _state.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class State() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle()
        {
            Destroy(handle);
            return true;
        }
    }

    [LibraryImport(Library, EntryPoint = "rnnoise_create")]
    private static partial State Create(nint model);

    [LibraryImport(Library, EntryPoint = "rnnoise_process_frame")]
    private static partial float Process(State state, Span<float> clean, ReadOnlySpan<float> noisy);

    [LibraryImport(Library, EntryPoint = "rnnoise_destroy")]
    private static partial void Destroy(nint state);
}
