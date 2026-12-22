using System.ComponentModel;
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
                return await MediaProbe.ProbeAsync(temporary, token);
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
            throw new ExportException(ClipExporter.GoneMessage);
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
        foreach (var expected in new[] { copied, 0 }.Distinct())
        {
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                "Cut",
                [
                    .. FFmpeg.Quiet,
                    FFmpeg.TrustHeader,
                    .. FFmpeg.PartOf(source, range),
                    .. streams,
                    "-c",
                    "copy",
                    .. soundCodec ?? [],
                    "-bsf:v",
                    $"setts={(isHeld ? $"{FFmpeg.HeldPicture(media!.FrameRate, "TS")}:" : "")}duration=min(DURATION\\,{LeftAfter(range.Length)})",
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
                FFmpeg.CopyLimit(size),
                token
            );
            ClipExporter.ThrowIfFull(result);
            if (result.Succeeded)
            {
                return await MediaProbe.ProbeAsync(output, token);
            }
        }

        return null;
    }

    private static string LeftAfter(double length)
    {
        return $"max(1\\,{FFmpeg.Seconds(length)}/TB-max(PTS\\,0))";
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

    public static string? WholeClipOf(string path)
    {
        if (
            MetadataOf(path) is not { WholeClip: { } whole, WholeClipRecycled: { } left } metadata
            || !(metadata.Cut || metadata.Shrunk)
        )
        {
            return null;
        }

        var recycled = RecycledFrom(Path.GetDirectoryName(whole)!, "$I*.mp4");
        return Nearest(recycled, whole, left, s_stampGap)?.Info;
    }

    private static string AsideOf(string path)
    {
        return Path.Combine(
            Path.GetDirectoryName(path) ?? "",
            OriginalsFolder,
            Path.GetFileName(path)
        );
    }

    public static bool CanUndoSave(string path, DateTimeOffset savedAt)
    {
        return ReplacedFileOf(path, savedAt) is not null;
    }

    public static Task UndoSaveAsync(string path, ClipMetadata before, DateTimeOffset savedAt)
    {
        return ReplacedFileOf(path, savedAt) is { } replaced
            ? RestoreAsync(path, replaced, before)
            : throw new ExportException(BinMessage);
    }

    private static string? ReplacedFileOf(string path, DateTimeOffset savedAt)
    {
        var aside = AsideOf(path);
        var recycled = RecycledFrom(Path.GetDirectoryName(aside)!, "$I*.mp4");
        return Nearest(recycled, aside, savedAt)?.Info;
    }

    public static async Task RestoreAsync(
        string path,
        string wholeClip,
        ClipMetadata? before = null
    )
    {
        var metadata = MetadataOf(path) ?? throw new ExportException(ClipExporter.GoneMessage);
        if (before is null && metadata.CloudLink is not null)
        {
            throw new InvalidDataException("Only a clip outside the cloud restores");
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            try
            {
                Unrecycle(wholeClip, temporary);
            }
            catch (Exception exception)
                when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new ExportException(BinMessage);
            }

            MediaInfo? media = null;
            try
            {
                media = await MediaProbe.ProbeAsync(temporary, CancellationToken.None);
            }
            catch (Exception exception) when (exception is TimeoutException or Win32Exception)
            {
                s_logger.Warn(
                    $"Failed To Probe A Restored Clip: Clip={Path.GetFileName(path)}, Error={exception.GetType().Name}"
                );
            }

            await ReplaceClipAsync(path, temporary, stored =>
                before
                ?? stored.WithRange(null) with
                {
                    Cut = false,
                    Shrunk = false,
                    WholeClip = null,
                    WholeClipRecycled = null,
                    Width = media?.Width ?? stored.Width,
                    Height = media?.Height ?? stored.Height,
                    Duration = media?.Duration ?? stored.Duration,
                }
            );
            s_logger.Info(
                $"{(before is null ? "Restored The Whole Clip" : "Undid A Save")}: Clip={Path.GetFileName(path)}"
            );
        }
        finally
        {
            if (
                File.Exists(temporary)
                && Recycle(temporary, "Whole Clip")
                && before is null or { Cut: false, WholeClip: null }
            )
            {
                UpdateMetadata(path, stored =>
                    stored with
                    {
                        WholeClip = temporary,
                        WholeClipRecycled = DateTimeOffset.Now,
                    }
                );
            }
        }
    }

    private static async Task ReplaceClipAsync(
        string path,
        string temporary,
        Func<ClipMetadata, ClipMetadata> change
    )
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

        await ReplaceWhileBusyAsync(() =>
        {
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

        var wasWhole = false;
        lock (s_metadataGate)
        {
            if (ReadStored(path) is { } stored)
            {
                wasWhole = stored is { Cut: false, WholeClip: null };
                WriteMetadata(path, change(stored));
            }
        }

        if (Recycle(aside, "Whole Clip") && wasWhole)
        {
            UpdateMetadata(path, stored =>
                stored with
                {
                    WholeClip = aside,
                    WholeClipRecycled = DateTimeOffset.Now,
                }
            );
        }

        RemoveEmptyFolder(folder.FullName);
        if (MetadataOf(path) is { } saved)
        {
            await ThumbnailAsync(path, saved.Duration);
        }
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

    private static void RecycleSetAside(string folder, string? clipsFolder = null)
    {
        foreach (var file in FilesIn(Path.Combine(folder, OriginalsFolder), "*"))
        {
            var clip = Path.Combine(clipsFolder ?? folder, Path.GetFileName(file));
            if (Recycle(file, "Whole Clip") && File.Exists(clip))
            {
                UpdateMetadata(clip, stored =>
                    stored.WholeClipRecycled is null && (stored.Cut || stored.Shrunk)
                        ? stored with
                        {
                            WholeClip = file,
                            WholeClipRecycled = DateTimeOffset.Now,
                        }
                        : stored
                );
            }
        }

        RemoveEmptyFolder(Path.Combine(folder, OriginalsFolder));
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

    public static bool CanWriteTo(string folder)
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
            return false;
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
