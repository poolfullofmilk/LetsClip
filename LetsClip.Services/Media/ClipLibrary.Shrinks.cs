using System.Globalization;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    // HEVC Matches The Picture With About Two Fifths Of Bits
    private const double ShrinkShare = 0.4;

    // Below This A Clip Is Already Small, Bits Per Second
    private const double ShrinkFloor = 4_000_000;

    // Clips Under A Week Old May Still Change, Off First
    public static readonly TimeSpan ShrinkAge = TimeSpan.FromDays(7);

    public static long? ShrunkBytesOf(ClipInfo clip)
    {
        // A Clip's Weight As HEVC, Null When Already Small
        // A Cloud Copy Holds The Same Picture, Never Made Behind By It
        return
            clip.CloudLink is null
            && !clip.IsShrunk
            && clip.Duration > 1
            && clip.SizeBytes * 8 / clip.Duration >= ShrinkFloor
            ? (long)(clip.SizeBytes * (ShrinkShare + 0.02))
            : null;
    }

    public static async Task<long> ShrinkAsync(
        string path,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // HEVC At The Same Size, Rate And Frames, Sound Copied
        var source = await MediaProbe.ProbeAsync(path, token)
            ?? throw new ExportException(ClipExporter.GoneMessage);
        var before = new FileInfo(path).Length;
        if (source.VideoCodec != "h264")
        {
            // Another Recorder's HEVC Or AV1 Is Small Already
            UpdateMetadata(path, metadata => metadata with { Shrunk = true });
            return 0;
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            // The Real File Is Checked, Never The Encoder's Promise
            var output = await ReencodeAsync(path, null, null, temporary, progress, token);
            var after = new FileInfo(temporary).Length;
            if (
                output is not { VideoCodec: "hevc" }
                || Math.Abs(output.Duration - source.Duration) > 0.25
                || output.AudioTrackCount != source.AudioTrackCount
                || after >= before
            )
            {
                s_logger.Warn(
                    $"Rejected A Shrunk Clip: Clip={Path.GetFileName(path)}, Codec={output?.VideoCodec ?? "None"}, Length={Formatter.FormatDuration(output?.Duration ?? 0)}, Asked={Formatter.FormatDuration(source.Duration)}, From={Formatter.FormatSize(before)}, To={Formatter.FormatSize(after)}"
                );
                throw new ExportException(ClipExporter.RejectedMessage);
            }

            var left = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored => Remembering(stored, left) with { Shrunk = true },
                output.Duration
            );
            s_logger.Info(
                $"Shrank A Clip: Clip={Path.GetFileName(path)}, From={Formatter.FormatSize(before)}, To={Formatter.FormatSize(after)}"
            );
            return before - after;
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    private static (string Pictures, string Sounds) GapFilters(TrimRange range)
    {
        // Times Count From The Seek, Half A Millisecond Absorbs Rounding
        // Ponytail: A Held Frame Inside The Gap Goes
        var from = range.GapStart - range.SeekStart - 0.0005;
        var to = range.GapEnd - range.SeekStart - 0.0005;
        var kept = string.Create(
            CultureInfo.InvariantCulture,
            $"lt(t,{from:0.0000})+gte(t,{to:0.0000})"
        );
        var moved = string.Create(
            CultureInfo.InvariantCulture,
            $"PTS-gte(T,{to:0.0000})*{range.Gap:0.000000}/TB"
        );

        // Sound In Blocks Of A Millisecond, So Both Cut Alike
        return (
            $"select='{kept}',setpts='{moved}'",
            $"asetnsamples=n=48:p=0,aselect='{kept}',asetpts='{moved}'"
        );
    }

    internal static async Task<MediaInfo?> ReencodeAsync(
        string path,
        TrimRange? range,
        CropBox? crop,
        string output,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        // A Cut Keeps Bits Per Pixel, A Shrink Becomes HEVC
        var shrinks = crop is null && range is not { HasGap: true };
        var media = await MediaProbe.ProbeAsync(path, token, withPackets: !shrinks)
            ?? throw new ExportException(ClipExporter.GoneMessage);
        var (width, height, left, top) = crop?.PixelsOf(media.Width, media.Height)
            ?? (media.Width, media.Height, 0, 0);
        var rate = (int)(MetadataOf(path)?.FrameRate ?? ClipExporter.FrameRateOf(media, false));
        var sound = media.AudioTrackCount * SizeBudget.AudioBitsPerSecond / 8 * media.Duration;
        var picture = Math.Max(0, new FileInfo(path).Length - sound) * 8 / media.Duration;
        var bitrate = Math.Max(1_000_000, picture * ShrinkShare);
        if (!shrinks)
        {
            // Aims At The Details Panel's Number, Like Exports
            var selection = range ?? TrimRange.Whole(media.Duration);
            var bytes = ClipExporter.CropBytes(
                new FileInfo(path).Length,
                media,
                selection,
                crop ?? CropBox.Whole,
                media.HasAudio
            );
            var shape = new ExportShape(selection.Length, width, height, rate, media.HasAudio);
            bitrate = SizeBudget.Keep(bytes / 1e6, shape).VideoBitsPerSecond;
        }

        // The Card's HEVC For HEVC, Else Its H.264, x264 Last
        var plain = VideoEncoders.Candidates().Where(encoder => !encoder.GpuFrames).ToList();
        var hevc = shrinks || media.VideoCodec == "hevc";
        IEnumerable<VideoEncoder> candidates =
        [
            .. hevc ? plain.Where(encoder => encoder.IsHardware).Select(VideoEncoders.HevcOf) : [],
            .. shrinks ? [] : plain,
        ];
        Exception? failed = null;
        foreach (var candidate in candidates)
        {
            if (!await VideoEncoders.WorksAsync(candidate, width, height, rate, token))
            {
                continue;
            }

            try
            {
                await EncodeWithAsync(candidate);
                return await MediaProbe.ProbeAsync(output, token);
            }
            catch (Exception exception)
                when (exception is ExportException or TimeoutException && candidate.IsHardware)
            {
                // A Card Can Pass Its Test And Still Hang
                s_logger.Warn($"Failed To Reencode A Clip: Encoder={candidate.Name}");
                failed = exception;
            }
        }

        throw failed ?? new InvalidDataException("No graphics card can encode HEVC");

        Task EncodeWithAsync(VideoEncoder encoder)
        {
            var aim = !shrinks && encoder.IsHardware ? bitrate * ClipExporter.HardwareAim : bitrate;
            string Kilobits(double times) =>
                string.Create(CultureInfo.InvariantCulture, $"{(int)(aim * times / 1000)}k");
            string[] part = range is { } kept
                ?
                [
                    "-ss",
                    FFmpeg.Seconds(kept.SeekStart),
                    "-i",
                    path,
                    "-t",
                    FFmpeg.Seconds(kept.Length),
                ]
                : ["-i", path];
            var (pictures, sounds) = range is { HasGap: true } gapped
                ? GapFilters(gapped)
                : (null, null);
            string?[] changes =
            [
                pictures,
                crop is null
                    ? null
                    : string.Create(
                        CultureInfo.InvariantCulture,
                        $"crop={width}:{height}:{left}:{top}"
                    ),
            ];
            string[] filter = shrinks ? [] : ["-vf", string.Join(',', changes.OfType<string>())];

            // Sound Cut Out Too Is Made Anew, Track By Track
            string[] sound = sounds is null
                ? ["-c:a", "copy"]
                :
                [
                    "-filter:a",
                    sounds,
                    "-c:a",
                    "aac",
                    "-b:a",
                    $"{(int)(SizeBudget.AudioBitsPerSecond / 1000)}k",
                ];
            var purpose =
                shrinks ? "Shrink"
                : crop is null ? "Cut"
                : "Crop";
            string[] profile = encoder.IsHevc ? ["-profile:v", "main", "-tag:v", "hvc1"] : [];
            return ClipExporter.RunPassAsync(
                [
                    .. part,
                    "-map",
                    "0:v:0",
                    "-map",
                    "0:a?",
                    "-map_metadata",
                    "0",
                    .. filter,
                    // Every Frame At Its Own Time, Like The Recording
                    "-fps_mode",
                    "passthrough",
                    "-c:v",
                    encoder.Codec,
                    .. ClipExporter.QualityArguments(encoder),
                    // Keyframes Each Second, No B Frames, Cut Like A Recording
                    "-bf",
                    "0",
                    "-g",
                    rate.ToString(CultureInfo.InvariantCulture),
                    "-b:v",
                    Kilobits(1),
                    "-maxrate",
                    Kilobits(1.5),
                    "-bufsize",
                    Kilobits(2),
                    .. profile,
                    .. VideoEncoders.ColourTags,
                    .. sound,
                    "-movflags",
                    "+faststart",
                    "-f",
                    "mp4",
                    output,
                ],
                range?.Length ?? media.Duration,
                purpose,
                0,
                1,
                progress,
                token
            );
        }
    }
}
