using System.Globalization;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private const double ShrinkShare = 0.4;

    private const double ShrinkFloor = 4_000_000;

    public static readonly TimeSpan ShrinkAge = TimeSpan.FromDays(7);

    public static long? ShrunkBytesOf(ClipInfo clip)
    {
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
        var source = await MediaProbe.ProbeAsync(path, token)
            ?? throw new ExportException(ClipExporter.GoneMessage);
        var before = new FileInfo(path).Length;
        if (source.VideoCodec != "h264")
        {
            UpdateMetadata(path, metadata => metadata with { Shrunk = true });
            return 0;
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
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

            await ReplaceClipAsync(path, temporary, stored =>
                stored with
                {
                    Shrunk = true,
                    Duration = output.Duration,
                }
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

    internal static (string Pictures, string Sounds) KeptFilters(
        PacketMap? packets,
        TrimRange range
    )
    {
        double From(double time) => time - range.SeekStart - TrimRange.Tolerance;
        double Shown(double time) => From(packets?.ShownSince(time) ?? time);

        var (first, gap, resumes) = (Shown(range.Start), From(range.GapStart), From(range.GapEnd));
        var after = Math.Max(gap, Shown(range.GapEnd));
        var pictures = string.Create(
            CultureInfo.InvariantCulture,
            $"select='gte(t,{first:0.0000})',setpts='max(PTS,0)'"
        );
        if (!range.HasGap)
        {
            return (pictures, "");
        }

        return (
            string.Create(
                CultureInfo.InvariantCulture,
                $"select='gte(t,{first:0.0000})*(lt(t,{gap:0.0000})+gte(t,{after:0.0000}))',setpts='if(gte(T,{after:0.0000}),max(PTS-{range.Gap:0.000000}/TB,{range.GapStart - range.SeekStart:0.000000}/TB),max(PTS,0))'"
            ),
            string.Create(
                CultureInfo.InvariantCulture,
                $"asetnsamples=n=48:p=0,aselect='gte(t,0)*(lt(t,{gap:0.0000})+gte(t,{resumes:0.0000}))',asetpts='PTS-gte(T,{resumes:0.0000})*{range.Gap:0.000000}/TB'"
            )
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
            bitrate = ClipExporter
                .WeighEncode(
                    new FileInfo(path).Length,
                    media,
                    range ?? TrimRange.Whole(media.Duration),
                    crop,
                    []
                )
                .VideoBits;
        }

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
                ? ["-noaccurate_seek", .. FFmpeg.PartOf(path, kept)]
                : ["-i", path];
            var (pictures, sounds) = KeptFilters(
                media.Packets,
                range ?? TrimRange.Whole(media.Duration)
            );
            var cropping = string.Create(
                CultureInfo.InvariantCulture,
                $",crop={width}:{height}:{left}:{top}"
            );
            string[] filter = shrinks ? [] : ["-vf", pictures + (crop is null ? "" : cropping)];

            string[] sound = sounds is ""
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
                    "-fps_mode",
                    "passthrough",
                    "-c:v",
                    encoder.Codec,
                    .. ClipExporter.QualityArguments(encoder),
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
                    "-bsf:v",
                    $"setts=duration={LeftAfter(range?.Length ?? media.Duration)}",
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
