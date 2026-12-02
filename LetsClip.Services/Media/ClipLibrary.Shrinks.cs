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
        return
            !clip.IsShrunk && clip.Duration > 1 && clip.SizeBytes * 8 / clip.Duration >= ShrinkFloor
            ? (long)(clip.SizeBytes * (ShrinkShare + 0.02))
            : null;
    }

    public static async Task<long> ShrinkAsync(
        string path,
        bool keepOriginal,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // HEVC At The Same Size, Rate And Frames, Sound Copied
        var source = await MediaProbe.ProbeAsync(path, token)
            ?? throw new InvalidDataException("The clip could not be read");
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
                throw new InvalidDataException("The shrunk clip did not check out");
            }

            await ReplaceLikeCutAsync(path, temporary, keepOriginal);
            await ReplacedAsync(
                path,
                stored => stored with { Shrunk = true, ForeignOriginal = false },
                output.Duration
            );
            s_logger.Info(
                $"Shrank {Path.GetFileName(path)} From {Formatter.FormatSize(before)} To {Formatter.FormatSize(after)}"
            );
            return before - after;
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    private static async Task<MediaInfo?> ReencodeAsync(
        string path,
        TrimRange? range,
        CropBox? crop,
        string output,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        // A Crop Keeps Its Bits Per Pixel, A Shrink Becomes HEVC
        var media = await MediaProbe.ProbeAsync(path, token)
            ?? throw new InvalidDataException("The clip could not be read");
        var (width, height, left, top) = crop?.PixelsOf(media.Width, media.Height)
            ?? (media.Width, media.Height, 0, 0);
        var rate = (int)(MetadataOf(path)?.FrameRate ?? ClipExporter.FrameRateOf(media, false));
        var sound = media.AudioTrackCount * SizeBudget.AudioBitsPerSecond / 8 * media.Duration;
        var picture = Math.Max(0, new FileInfo(path).Length - sound) * 8 / media.Duration;
        var share = crop is null
            ? ShrinkShare
            : width * (double)height / (media.Width * media.Height);
        var bitrate = Math.Max(1_000_000, picture * share);

        // The Card's HEVC For HEVC, Else Its H.264, x264 Last
        var plain = VideoEncoders.Candidates().Where(encoder => !encoder.GpuFrames).ToList();
        var hevc = crop is null || media.VideoCodec == "hevc";
        IEnumerable<VideoEncoder> candidates =
        [
            .. hevc ? plain.Where(encoder => encoder.IsHardware).Select(VideoEncoders.HevcOf) : [],
            .. crop is null ? [] : plain,
        ];
        VideoEncoder? encoder = null;
        foreach (var candidate in candidates)
        {
            if (await VideoEncoders.WorksAsync(candidate, width, height, rate, token))
            {
                encoder = candidate;
                break;
            }
        }

        if (encoder is null)
        {
            throw new InvalidDataException("No graphics card can encode HEVC");
        }

        string Kilobits(double times) =>
            string.Create(CultureInfo.InvariantCulture, $"{(int)(bitrate * times / 1000)}k");
        string[] part = range is { } kept
            ? ["-ss", FFmpeg.Seconds(kept.SeekStart), "-i", path, "-t", FFmpeg.Seconds(kept.Length)]
            : ["-i", path];
        string[] filter = crop is null
            ? []
            :
            [
                "-vf",
                string.Create(CultureInfo.InvariantCulture, $"crop={width}:{height}:{left}:{top}"),
            ];
        string[] profile = encoder.IsHevc ? ["-profile:v", "main", "-tag:v", "hvc1"] : [];
        await ClipExporter.RunPassAsync(
            [
                "-hide_banner",
                "-nostdin",
                "-loglevel",
                "error",
                "-y",
                "-progress",
                "pipe:2",
                "-nostats",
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
                "-c:a",
                "copy",
                "-movflags",
                "+faststart",
                "-f",
                "mp4",
                output,
            ],
            range?.Length ?? media.Duration,
            $"{(crop is null ? "Shrinking" : "Cropping")} With {encoder.Name}",
            0,
            1,
            new Progress<ExportProgress>(step => progress?.Report(step.Fraction)),
            token
        );
        return await MediaProbe.ProbeAsync(output, token);
    }

    private static async Task<bool> ReplaceLikeCutAsync(
        string path,
        string temporary,
        bool keepOriginal,
        bool inBin = false
    )
    {
        // The Whole Clip Aside Once, Recycled Unless Kept Or Already There
        var original = OwnedOriginalOf(path);
        await ReplaceWhileBusyAsync(() =>
        {
            if (original is null && !inBin)
            {
                KeepFullClip(path, temporary);
            }
            else
            {
                File.Move(temporary, path, overwrite: true);
            }
        });

        if (inBin)
        {
            return true;
        }

        var originalPath = original ?? OriginalPathOf(path);
        var recycled = !keepOriginal && Recycle(originalPath);
        if (recycled)
        {
            RemoveEmptyFolder(Path.GetDirectoryName(originalPath)!);
        }

        return recycled;
    }
}
