using System.Globalization;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private const string SavingTooLong = "Saving took too long this time";
    private const string BinMessage = "The clip is no longer in the Recycle Bin";

    public static async Task CutAsync(
        string path,
        TrimRange range,
        CropBox? crop,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        var lossless = crop is null && !range.HasGap;
        var media = await SaveOverAsync(
            path,
            range.Length,
            temporary =>
                lossless
                    ? CopyRangeAsync(
                        path,
                        range,
                        ["-map", "0:v:0", "-map", "0:a?"],
                        temporary,
                        progress,
                        token
                    )
                    : ReencodeAsync(path, range, crop, temporary, progress, token),
            stored => (crop is null ? stored : stored.WithBox(null)).WithRange(null),
            token
        );
        s_logger.Info(
            $"Cut A Clip: Clip={Path.GetFileName(path)}, From={Formatter.FormatDuration(range.Start)}, To={Formatter.FormatDuration(range.End)}, {(range.HasGap ? $"CutOut={Formatter.FormatDuration(range.GapStart)} To {Formatter.FormatDuration(range.GapEnd)}, " : "")}Length={Formatter.FormatDuration(media.Duration)}, {(lossless ? "Lossless=True" : $"Picture={media.Width} x {media.Height}")}"
        );
    }

    public static async Task SaveSelectionAsync(
        ExportRequest request,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        var path = request.SourcePath;
        var media = await SaveOverAsync(
            path,
            request.Range.Length,
            async temporary =>
            {
                var made = await ClipExporter.ExportAsync(request, progress, token);
                await ReplaceWhileBusyAsync(() => File.Move(made, temporary));
                return await MediaProbe.ProbeAsync(temporary, token, withPackets: true);
            },
            stored => stored.WithoutPicks(),
            token
        );
        s_logger.Info(
            $"Saved A Clip As Selected: Clip={Path.GetFileName(path)}, Length={Formatter.FormatDuration(media.Duration)}, Picture={media.Width} x {media.Height}, SoundTracks={media.AudioTrackCount}"
        );
    }

    private static async Task<MediaInfo> SaveOverAsync(
        string path,
        double length,
        Func<string, Task<MediaInfo?>> make,
        Func<ClipMetadata, ClipMetadata> change,
        CancellationToken token
    )
    {
        if (MetadataOf(path) is null)
        {
            throw ClipExporter.Unread(path);
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            var media = HeldTo(path, await make(temporary), length);

            token.ThrowIfCancellationRequested();
            await ReplaceClipAsync(path, temporary, stored =>
                change(stored) with
                {
                    Cut = true,
                    Width = media.Width,
                    Height = media.Height,
                    Duration = media.Duration,
                    CloudBehind = stored.CloudLink is not null,
                }
            );
            return media;
        }
        catch (TimeoutException)
        {
            throw new ExportException(SavingTooLong);
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    private static MediaInfo HeldTo(string path, MediaInfo? made, double asked)
    {
        if (
            made is { HasVideo: true, Duration: > 0 } media
            && ClipExporter.LengthHolds(media.Duration, asked, video: true)
        )
        {
            return media;
        }

        s_logger.Warn(
            $"Rejected A Saved Clip: Clip={Path.GetFileName(path)}, Length={Formatter.FormatDuration(made?.Duration ?? 0)}, Asked={Formatter.FormatDuration(asked)}"
        );
        throw new ExportException(ClipExporter.RejectedMessage);
    }

    private static bool Recycle(string file, string reason, int attempts = ReplaceAttempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            var failure = SendToBin(file);
            if (failure == 0)
            {
                s_logger.Info(
                    $"Moved A File To The Recycle Bin: File={Path.GetFileName(file)}, Reason={reason}"
                );
                return true;
            }

            if (attempt >= attempts || !File.Exists(file))
            {
                s_logger.Warn(
                    $"Failed To Recycle A File: File={Path.GetFileName(file)}, Reason={reason}, Code={failure}, Tries={attempt}"
                );
                return false;
            }

            Thread.Sleep(s_replaceRetry);
        }
    }

    private static int SendToBin(string file)
    {
        var from = Marshal.StringToHGlobalUni(file + '\0');
        try
        {
            var operation = new ShellFileOperation
            {
                Function = ShellDelete,
                From = from,
                Flags = ShellToBinQuietly,
            };
            var result = SHFileOperationW(ref operation);
            return result != 0 ? result
                : operation.Aborted != 0 ? -1
                : 0;
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    private const uint ShellDelete = 3;
    private const ushort ShellToBinQuietly = 0x0004 | 0x0010 | 0x0040 | 0x0400 | 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellFileOperation
    {
        public nint Window;
        public uint Function;
        public nint From;
        public nint To;
        public ushort Flags;
        public int Aborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHFileOperationW(ref ShellFileOperation operation);

    internal static async Task<MediaInfo?> CopyRangeAsync(
        string source,
        TrimRange range,
        IReadOnlyList<string> streams,
        string output,
        IProgress<double>? progress,
        CancellationToken token,
        IReadOnlyList<string>? soundCodec = null
    )
    {
        var media = await MediaProbe.ProbeAsync(source, token, withPackets: true);
        var isHeld =
            media?.Packets is { } packets
            && range.Start - packets.ShownSince(range.Start) > TrimRange.Tolerance;
        var size = new FileInfo(source).Length;
        var copied =
            media is { Duration: > 0 } && streams.Contains("0:v:0")
                ? size * range.Length / media.Duration
                : 0;
        var times = isHeld ? FFmpeg.HeldPicture(media!.FrameRate, "TS") : "pts=PTS:dts=DTS";
        try
        {
            await CopyAsync(copied);
        }
        catch (ExportException exception)
            when (copied > 0 && ClipExporter.IsEncoderFault(exception))
        {
            await CopyAsync(0);
        }

        return await MediaProbe.ProbeAsync(output, token, withPackets: copied > 0);

        Task CopyAsync(double expected)
        {
            return ClipExporter.RunPassAsync(
                [
                    FFmpeg.TrustHeader,
                    .. FFmpeg.PartOf(source, range),
                    .. streams,
                    "-c",
                    "copy",
                    .. soundCodec ?? [],
                    "-bsf:v",
                    $"setts={times}:duration=min(DURATION\\,{LeftAfter(range.Length)})",
                    .. FFmpeg.IndexInFront(
                        range.Length,
                        media?.FrameRate ?? 0,
                        media?.AudioTrackCount ?? 0,
                        expected
                    ),
                    "-f",
                    "mp4",
                    output,
                ],
                range.Length,
                "Cut",
                0,
                1,
                progress,
                token
            );
        }
    }

    private static string LeftAfter(double length)
    {
        return $"max(1\\,{FFmpeg.Seconds(length)}/TB-max(PTS\\,0))";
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
        TrimRange range,
        CropBox? crop,
        string output,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        var media = await MediaProbe.ProbeAsync(path, token, withPackets: true)
            ?? throw ClipExporter.Unread(path);
        var (width, height, left, top) = crop?.PixelsOf(media.Width, media.Height)
            ?? (media.Width, media.Height, 0, 0);
        var rate = (int)(MetadataOf(path)?.FrameRate ?? ClipExporter.FrameRateOf(media, false));
        var size = new FileInfo(path).Length;
        var bitrate = ClipExporter.WeighEncode(size, media, range, crop, []).VideoBits;
        var plain = VideoEncoders.Candidates();
        var hardware = plain.Where(encoder => encoder.IsHardware);
        IEnumerable<VideoEncoder> candidates =
        [
            .. media.VideoCodec == "hevc" ? hardware.Select(VideoEncoders.HevcOf) : [],
            .. plain,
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
                return await MediaProbe.ProbeAsync(output, token, withPackets: true);
            }
            catch (Exception exception)
                when (candidate.IsHardware && ClipExporter.IsEncoderFault(exception))
            {
                s_logger.Warn($"Failed To Reencode A Clip: Encoder={candidate.Name}");
                failed = exception;
            }
        }

        throw failed ?? new InvalidDataException("No encoder works for this clip");

        Task EncodeWithAsync(VideoEncoder encoder)
        {
            var aim = encoder.IsHardware ? bitrate * ClipExporter.HardwareAim : bitrate;
            var (pictures, sounds) = KeptFilters(media.Packets, range);
            var cropping = string.Create(
                CultureInfo.InvariantCulture,
                $",crop={width}:{height}:{left}:{top}"
            );
            string[] sound = sounds is ""
                ? ["-c:a", "copy"]
                :
                [
                    "-filter:a",
                    sounds,
                    "-c:a",
                    "aac",
                    "-b:a",
                    ClipExporter.Kilobits(SizeBudget.AudioBitsPerSecond),
                ];
            return ClipExporter.RunPassAsync(
                [
                    "-noaccurate_seek",
                    .. FFmpeg.PartOf(path, range),
                    "-map",
                    "0:v:0",
                    "-map",
                    "0:a?",
                    "-map_metadata",
                    "0",
                    "-vf",
                    pictures + (crop is null ? "" : cropping),
                    "-fps_mode",
                    "passthrough",
                    "-c:v",
                    encoder.Codec,
                    .. ClipExporter.QualityArguments(encoder),
                    "-bf",
                    "0",
                    .. ClipExporter.RateArguments(aim, rate),
                    .. encoder.IsHevc ? ClipExporter.HevcProfile : [],
                    .. VideoEncoders.ColourTags,
                    .. sound,
                    "-bsf:v",
                    $"setts=duration={LeftAfter(range.Length)}",
                    "-movflags",
                    "+faststart",
                    "-f",
                    "mp4",
                    output,
                ],
                range.Length,
                crop is null ? "Cut" : "Crop",
                0,
                1,
                progress,
                token
            );
        }
    }

    internal static string PartialPathIn(string folder)
    {
        return Path.Combine(folder, $"{PartialPrefix}{Guid.NewGuid():N}.mp4");
    }

    internal static async Task ReplaceWhileBusyAsync(Action replace)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                replace();
                return;
            }
            catch (Exception exception)
                when (attempt < ReplaceAttempts
                    && exception is IOException or UnauthorizedAccessException
                )
            {
                await Task.Delay(s_replaceRetry);
            }
        }
    }

    private static string AsideOf(string path)
    {
        return Path.Combine(
            Path.GetDirectoryName(path) ?? "",
            OriginalsFolder,
            Path.GetFileName(path)
        );
    }

    private static string RoomAside(string path)
    {
        var aside = AsideOf(path);
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
        folder.Attributes |= FileAttributes.Hidden;
        if (File.Exists(aside))
        {
            File.Move(
                aside,
                ClipSaver.UniquePath(folder.FullName, Path.GetFileNameWithoutExtension(aside))
            );
        }

        return aside;
    }

    private static void RecycleAside(string aside)
    {
        _ = Recycle(aside, "Whole Clip");
        RemoveEmptyFolder(Path.GetDirectoryName(aside)!);
    }

    public static bool CanUndoSave(string path, ClipMetadata before)
    {
        return ReplacedFileOf(path, before) is not null;
    }

    private static string? ReplacedFileOf(string path, ClipMetadata before)
    {
        return RecycledFrom(Path.GetDirectoryName(AsideOf(path))!, "$I*.mp4")
            .Select(file => file.Info)
            .FirstOrDefault(info => Describes(before, new FileInfo(RecycledPathOf(info))));
    }

    public static async Task UndoSaveAsync(string path, ClipMetadata before)
    {
        if (MetadataOf(path) is null)
        {
            throw ClipExporter.Unread(path);
        }

        var replaced = ReplacedFileOf(path, before) ?? throw new ExportException(BinMessage);
        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            try
            {
                Unrecycle(replaced, temporary);
            }
            catch (Exception exception)
                when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new ExportException(BinMessage);
            }

            await ReplaceClipAsync(path, temporary, _ => before);
            s_logger.Info($"Undid A Save: Clip={Path.GetFileName(path)}");
        }
        finally
        {
            if (File.Exists(temporary))
            {
                var aside = RoomAside(path);
                await ReplaceWhileBusyAsync(() =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
                    File.Move(temporary, aside);
                });
                RecycleAside(aside);
            }
        }
    }

    private static async Task ReplaceClipAsync(
        string path,
        string temporary,
        Func<ClipMetadata, ClipMetadata> change
    )
    {
        var aside = RoomAside(path);
        await ReplaceWhileBusyAsync(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(aside)!);
            try
            {
                File.Replace(temporary, path, aside);
            }
            catch (IOException) when (!File.Exists(path) && File.Exists(aside))
            {
                File.Move(aside, path);
                throw;
            }
        });

        lock (s_metadataGate)
        {
            if (ReadStored(path) is { } stored)
            {
                WriteMetadata(path, change(stored));
            }
        }

        var picture = MetadataOf(path) is { } saved
            ? ThumbnailAsync(path, saved.Duration)
            : Task.CompletedTask;
        RecycleAside(aside);
        await picture;
    }

    private static bool ReturnSetAside(string folder)
    {
        var allBack = true;
        foreach (var file in FilesIn(Path.Combine(folder, OriginalsFolder), "*.mp4"))
        {
            var clip = Path.Combine(folder, Path.GetFileName(file));
            if (File.Exists(clip) || !Describes(ReadStored(clip), new FileInfo(file)))
            {
                continue;
            }

            try
            {
                File.Move(file, clip);
                s_logger.Warn(
                    $"Brought Back A Clip Left Half Saved: Clip={Path.GetFileName(clip)}"
                );
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                s_logger.Warn(
                    $"Failed To Bring Back A Clip: Clip={Path.GetFileName(clip)}, Error={exception.GetType().Name}"
                );
                allBack = false;
            }
        }

        return allBack;
    }

    private static void RecycleSetAside(string folder)
    {
        var originals = Path.Combine(folder, OriginalsFolder);
        foreach (var file in FilesIn(originals, "*"))
        {
            _ = Recycle(file, "Whole Clip");
        }

        RemoveEmptyFolder(originals);
    }

    private static void RemoveEmptyFolder(string folder)
    {
        try
        {
            if (!Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }
    }

    public static bool CanWriteTo(string folder, bool orIsFull = false)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $"{PartialPrefix}{Guid.NewGuid():N}.probe");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return orIsFull && ClipSaver.IsDiskFull(exception);
        }
    }

    public static (long Clips, long Used, long Free)? SpaceOf(string folder)
    {
        try
        {
            var drive = new DriveInfo(Path.GetFullPath(folder));
            return (
                BytesToMove(folder),
                drive.TotalSize - drive.TotalFreeSpace,
                drive.AvailableFreeSpace
            );
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
