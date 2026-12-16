using System.Runtime.InteropServices;
using LetsClip.Services.Capture;
using NAudio.Wave;

namespace LetsClip.Desktop.Interop;

public static partial class SaveChime
{
    // Played Straight From Memory, Without Waiting Or A Fallback Beep
    private const uint PlayAsync = 0x1;
    private const uint NoDefault = 0x2;
    private const uint FromMemory = 0x4;

    // Two Soft Bell Notes, A Fifth Apart
    private const int SampleRate = 48000;
    private const double Length = 0.34;

    // Full Volume In Settings Plays At This Share
    private const double Loudness = 0.16;
    private static readonly (double Frequency, double Delay)[] s_notes =
    [
        (1046.5, 0),
        (1568, 0.07),
    ];

    // A Press That Saved Nothing Falls Instead, An Octave Lower
    private static readonly (double Frequency, double Delay)[] s_failedNotes =
    [
        (784, 0),
        (523.25, 0.07),
    ];

    // An Idle Output Wakes Slowly And Swallows What Comes First
    private const double WakeLength = 0.5;

    // The Chime Starts A Moment Late, Its Mute Covers That
    private const double MuteMargin = 0.4;

    // One Pinned Wave Per Tenth, Awake Or Waking, Each Chime
    private const int Tenths = 11;
    private static readonly byte[]?[] s_waves = new byte[Tenths * 4][];

    public static TimeSpan Play(CaptureController controller, bool failed = false)
    {
        // Every Sound Is Ours, Under The One Save Sound Setting
        if (!controller.Settings.SaveSound)
        {
            return default;
        }

        // The Loopback Hears Silence, So No Clip Holds The Chime
        var lead = AudioDevices.IsOutputPlaying() ? 0 : WakeLength;
        controller.Recorder.MuteSystemAudio(TimeSpan.FromSeconds(lead + Length + MuteMargin));
        var tenth = (int)Math.Round(Math.Clamp(controller.Settings.SaveSoundVolume, 0, 1) * 10);
        var slot = tenth + (lead > 0 ? Tenths : 0) + (failed ? Tenths * 2 : 0);
        var wave = Volatile.Read(ref s_waves[slot])
            ?? Interlocked.CompareExchange(
                ref s_waves[slot],
                Render(tenth / 10.0, lead, failed ? s_failedNotes : s_notes),
                null
            )
            ?? s_waves[slot]!;

        // Safe From Any Thread, No Output Device Plays Nothing
        _ = PlaySoundW(
            Marshal.UnsafeAddrOfPinnedArrayElement(wave, 0),
            0,
            FromMemory | PlayAsync | NoDefault
        );

        // Its Pill Waits Until It Is Heard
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

        // Inaudible, Pure Zeros Leave Some Outputs Asleep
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

                // A Quick Rise, Then A Bell's Fade
                var envelope = Math.Min(1, local / 0.004) * Math.Exp(-local / 0.085);
                sample +=
                    envelope
                    * (
                        Math.Sin(2 * Math.PI * frequency * local)
                        + (0.25 * Math.Sin(4 * Math.PI * frequency * local))
                    );
            }

            // The Last 30 ms Fade Out, Ending Without A Click
            var fade = Math.Min(1, (Length - time) / 0.03);
            samples[leadFrames + frame] = (short)(
                Math.Clamp(sample * Loudness * volume * fade, -1, 1) * short.MaxValue
            );
        }

        // A Plain 16 Bit Mono WAV, Its Header Sized On Closing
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
