using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using LetsClip.Data.Enums;
using LetsClip.Services.Capture;
using NAudio.Wave;

namespace LetsClip.Desktop.Interop;

public static partial class SaveChime
{
    private const uint PlayAsync = 0x1;
    private const uint NoDefault = 0x2;
    private const uint FromMemory = 0x4;

    private const int SampleRate = 48000;

    private sealed record Sound(
        double Length,
        double Loudness,
        (double Frequency, double Delay)[] Notes,
        (double Ratio, double Level, double Decay)[] Partials,
        double Rise = 0
    );

    private static readonly Sound s_chime = new(
        0.34,
        0.16,
        [(1046.5, 0), (1568, 0.07)],
        [(1, 1, 0.085), (2, 0.25, 0.085)]
    );

    private static readonly Sound s_failed = s_chime with { Notes = [(784, 0), (523.25, 0.07)] };

    private static readonly Dictionary<SaveTone, Sound> s_sounds = new()
    {
        [SaveTone.Chime] = s_chime,
        [SaveTone.Bell] = new(
            0.9,
            0.142,
            [(1318.5, 0)],
            [(1, 1, 0.24), (2.756, 0.45, 0.12), (5.404, 0.2, 0.05)]
        ),
        [SaveTone.Marimba] = new(
            0.42,
            0.215,
            [(523.25, 0), (783.99, 0.09)],
            [(1, 1, 0.1), (3.93, 0.3, 0.03), (9.2, 0.08, 0.012)]
        ),
        [SaveTone.Bubble] = new(0.3, 0.294, [(420, 0), (630, 0.1)], [(1, 1, 0.05)], Rise: 14),
        [SaveTone.Arcade] = new(
            0.42,
            0.159,
            [(987.77, 0), (1318.5, 0.075)],
            [(1, 1, 0.09), (3, 0.3, 0.08), (5, 0.15, 0.06), (7, 0.08, 0.05)]
        ),
    };

    private const double WakeLength = 0.5;

    private static readonly ConcurrentDictionary<
        (double Volume, double Lead, Sound Sound),
        byte[]
    > s_waves = [];

    public static TimeSpan Play(CaptureController controller, bool failed = false)
    {
        if (!controller.Settings.SaveSound)
        {
            return default;
        }

        var lead = AudioDevices.IsOutputPlaying() ? 0 : WakeLength;
        var sound = failed ? s_failed : s_sounds[controller.Settings.SaveTone];
        var wave = s_waves.GetOrAdd((controller.Settings.SaveSoundVolume, lead, sound), played =>
            Render(played.Volume, played.Lead, played.Sound)
        );

        _ = PlaySoundW(
            Marshal.UnsafeAddrOfPinnedArrayElement(wave, 0),
            0,
            FromMemory | PlayAsync | NoDefault
        );

        return TimeSpan.FromSeconds(lead);
    }

    private static byte[] Render(double volume, double lead, Sound sound)
    {
        var leadFrames = (int)(SampleRate * lead);
        var frames = (int)(SampleRate * sound.Length);
        var samples = new short[leadFrames + frames];

        for (var frame = 0; frame < leadFrames; frame++)
        {
            samples[frame] = (short)(frame % 2 == 0 ? 1 : -1);
        }

        for (var frame = 0; frame < frames; frame++)
        {
            var time = frame / (double)SampleRate;
            var sample = 0.0;
            foreach (var (frequency, delay) in sound.Notes)
            {
                var local = time - delay;
                if (local < 0)
                {
                    continue;
                }

                var turn = 2 * Math.PI * frequency * local * (1 + (sound.Rise * local / 2));
                sample +=
                    Math.Min(1, local / 0.004)
                    * sound.Partials.Sum(partial =>
                        partial.Level
                        * Math.Exp(-local / partial.Decay)
                        * Math.Sin(turn * partial.Ratio)
                    );
            }

            var fade = Math.Min(1, (sound.Length - time) / 0.03);
            samples[leadFrames + frame] = (short)(
                Math.Clamp(sample * sound.Loudness * volume * fade, -1, 1) * short.MaxValue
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
