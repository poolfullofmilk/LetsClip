using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LetsClip.Services.Capture;
using NAudio.Wave;

namespace LetsClip.Desktop.Interop;

public static partial class SaveChime
{
    private const uint PlayAsync = 0x1;
    private const uint NoDefault = 0x2;
    private const uint FromMemory = 0x4;

    private const int SampleRate = 48000;
    private const double Length = 0.34;

    private const double Loudness = 0.16;
    private static readonly (double Frequency, double Delay)[] s_notes =
    [
        (1046.5, 0),
        (1568, 0.07),
    ];

    private static readonly (double Frequency, double Delay)[] s_failedNotes =
    [
        (784, 0),
        (523.25, 0.07),
    ];

    private const double WakeLength = 0.5;

    private static readonly ConcurrentDictionary<
        (double Volume, double Lead, bool Failed),
        byte[]
    > s_waves = [];

    public static TimeSpan Play(CaptureController controller, bool failed = false)
    {
        if (!controller.Settings.SaveSound)
        {
            return default;
        }

        var lead = AudioDevices.IsOutputPlaying() ? 0 : WakeLength;
        var wave = s_waves.GetOrAdd((controller.Settings.SaveSoundVolume, lead, failed), sound =>
            Render(sound.Volume, sound.Lead, sound.Failed ? s_failedNotes : s_notes)
        );

        _ = PlaySoundW(
            Marshal.UnsafeAddrOfPinnedArrayElement(wave, 0),
            0,
            FromMemory | PlayAsync | NoDefault
        );

        return TimeSpan.FromSeconds(lead);
    }

    private static byte[] Render(
        double volume,
        double lead,
        (double Frequency, double Delay)[] notes
    )
    {
        var leadFrames = (int)(SampleRate * lead);
        var frames = (int)(SampleRate * Length);
        var samples = new short[leadFrames + frames];

        for (var frame = 0; frame < leadFrames; frame++)
        {
            samples[frame] = (short)(frame % 2 == 0 ? 1 : -1);
        }

        for (var frame = 0; frame < frames; frame++)
        {
            var time = frame / (double)SampleRate;
            var sample = 0.0;
            foreach (var (frequency, delay) in notes)
            {
                var local = time - delay;
                if (local < 0)
                {
                    continue;
                }

                var envelope = Math.Min(1, local / 0.004) * Math.Exp(-local / 0.085);
                sample +=
                    envelope
                    * (
                        Math.Sin(2 * Math.PI * frequency * local)
                        + (0.25 * Math.Sin(4 * Math.PI * frequency * local))
                    );
            }

            var fade = Math.Min(1, (Length - time) / 0.03);
            samples[leadFrames + frame] = (short)(
                Math.Clamp(sample * Loudness * volume * fade, -1, 1) * short.MaxValue
            );
        }

        using var stream = new MemoryStream();
        using (var writer = new WaveFileWriter(stream, new WaveFormat(SampleRate, 16, 1)))
        {
            writer.WriteSamples(samples, 0, samples.Length);
        }

        var wave = GC.AllocateArray<byte>((int)stream.Length, pinned: true);
        stream.GetBuffer().AsSpan(0, wave.Length).CopyTo(wave);
        return wave;
    }

    [LibraryImport("winmm.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PlaySoundW(nint sound, nint module, uint flags);
}
