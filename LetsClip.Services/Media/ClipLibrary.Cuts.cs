using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using Microsoft.VisualBasic.FileIO;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    public static async Task CutAsync(
        string path,
        TrimRange range,
        CropBox? crop,
        IProgress<double>? progress,
        CancellationToken token
    )
    {
        if (MetadataOf(path) is null)
        {
            throw new InvalidDataException("The clip could not be read");
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            // Lossless, Unless A Crop Asks For The Picture Anew
            var made = crop is null
                ? await CopyRangeAsync(path, range, ["-map", "0"], temporary, token)
                : await ReencodeAsync(path, range, crop, temporary, progress, token);
            // Held To Its Selection, Like A Copy Or A Shrink
            if (
                made is not { HasVideo: true, Duration: > 0 } media
                || !ClipExporter.LengthHolds(media.Duration, range.Length, video: true)
            )
            {
                throw new IOException("Failed To Cut The Clip");
            }

            var left = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored =>
                    (
                        crop is null
                            ? Remembering(stored, left)
                            : Remembering(stored, left).WithBox(null)
                    ) with
                    {
                        TrimStart = null,
                        TrimEnd = null,
                        Cut = true,
                        Width = media.Width,
                        Height = media.Height,
                    },
                media.Duration
            );
            s_logger.Info(
                $"Cut {Path.GetFileName(path)} To {Formatter.FormatDuration(range.Start)} Through {Formatter.FormatDuration(range.End)}, {Formatter.FormatDuration(media.Duration)} Kept {(crop is null ? "Losslessly" : $"Cropped To {media.Width} × {media.Height}")}"
            );
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    public static async Task SaveSelectionAsync(
        ExportRequest request,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // Made Like A Copy, Then Swapped In Like A Cut
        var path = request.SourcePath;
        if (MetadataOf(path) is null)
        {
            throw new InvalidDataException("The clip could not be read");
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            File.Move(await ClipExporter.ExportAsync(request, progress, token), temporary);
            var made = await MediaProbe.ProbeAsync(temporary, token);
            if (
                made is not { HasVideo: true, Duration: > 0 } media
                || !ClipExporter.LengthHolds(media.Duration, request.Range.Length, video: true)
            )
            {
                throw new IOException("Failed To Save The Selection");
            }

            var left = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored =>
                    Remembering(stored, left).WithBox(null) with
                    {
                        TrimStart = null,
                        TrimEnd = null,
                        Cut = true,
                        Width = media.Width,
                        Height = media.Height,
                        Sound = null,
                        NoVideo = false,
                    },
                media.Duration
            );
            s_logger.Info(
                $"Saved {Path.GetFileName(path)} As Selected, {Formatter.FormatDuration(media.Duration)} At {media.Width} × {media.Height} With {media.AudioTrackCount} Sound Tracks"
            );
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    private static bool Recycle(string file)
    {
        // To The Recycle Bin, So A Mistake Comes Back
        try
        {
            FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            s_logger.Info($"Moved {Path.GetFileName(file)} To The Recycle Bin");
            return true;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
            )
        {
            s_logger.Warn($"Failed To Recycle {Path.GetFileName(file)} {exception.GetType().Name}");
            return false;
        }
    }

    internal static async Task<MediaInfo?> CopyRangeAsync(
        string source,
        TrimRange range,
        IReadOnlyList<string> streams,
        string output,
        CancellationToken token,
        IReadOnlyList<string>? soundCodec = null
    )
    {
        // Stream Copied, The MP4 Edit List Hides The Keyframe Pre-Roll
        // A Hair Early, So The Start Frame Itself Is Kept
        var result = await FFmpeg.RunAsync(
            FFmpeg.FFmpegPath,
            [
                "-hide_banner",
                "-nostdin",
                "-loglevel",
                "error",
                "-y",
                "-ss",
                FFmpeg.Seconds(range.SeekStart),
                "-i",
                source,
                "-t",
                FFmpeg.Seconds(range.Length),
                .. streams,
                "-c",
                "copy",
                // A Rebuilt Mix Encodes, The Last Codec Given Wins
                .. soundCodec ?? [],
                // A Still Window's Held Last Frame Ends At The Selection
                "-bsf:v",
                $"setts=duration=min(DURATION\\,max(1\\,{FFmpeg.Seconds(range.Length)}/TB-PTS))",
                "-movflags",
                "+faststart",
                "-f",
                "mp4",
                output,
            ],
            FFmpeg.CopyLimit(new FileInfo(source).Length),
            token
        );
        return result.Succeeded ? await MediaProbe.ProbeAsync(output, token) : null;
    }

    internal static string PartialPathIn(string folder)
    {
        // Unfinished Outputs Stay Out Of The Library Until Renamed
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
        // The Bin's Recorded Clip, Found By Place And Time
        if (MetadataOf(path) is not { } metadata || !(metadata.Cut || metadata.Shrunk))
        {
            return null;
        }

        var whole = metadata.WholeClip
            ?? Path.Combine(
                Path.GetDirectoryName(path) ?? "",
                OriginalsFolder,
                Path.GetFileName(path)
            );
        // Every Save Sends A File Here, So Stamps Match Closely
        var (left, gap) = metadata.WholeClipRecycled is { } stamped
            ? (stamped, s_stampGap)
            : (new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero), s_companionGap);
        // Only Clip Records, A Full Bin Holds Thousands Of Others
        var recycled = RecycledFrom(Path.GetDirectoryName(whole)!, "$I*.mp4");
        return Nearest(recycled, whole, left, gap)?.Info;
    }

    public static async Task RestoreAsync(string path, string wholeClip)
    {
        // The Recorded Clip Swaps Back, The Cut To The Bin
        if (MetadataOf(path) is not { CloudLink: null } metadata)
        {
            throw new InvalidDataException("Only a clip outside the cloud restores");
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            Unrecycle(wholeClip, temporary);
            _ = SHUpdateRecycleBinIcon();
            MediaInfo? media = null;
            try
            {
                media = await MediaProbe.ProbeAsync(temporary, CancellationToken.None);
            }
            catch (Exception exception) when (exception is TimeoutException or Win32Exception)
            {
                s_logger.Warn($"Failed To Probe A Restored Clip {exception.GetType().Name}");
            }

            _ = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored =>
                    stored with
                    {
                        TrimStart = null,
                        TrimEnd = null,
                        Cut = false,
                        Shrunk = false,
                        WholeClip = null,
                        WholeClipRecycled = null,
                        Width = media?.Width ?? stored.Width,
                        Height = media?.Height ?? stored.Height,
                    },
                media?.Duration ?? metadata.Duration
            );
            s_logger.Info($"Restored The Whole Clip Of {Path.GetFileName(path)}");
        }
        finally
        {
            // A Failed Swap Sends It Back, Still Found There
            if (File.Exists(temporary) && Recycle(temporary))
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

    private static ClipMetadata Remembering(
        ClipMetadata stored,
        (string Path, DateTimeOffset At)? left
    )
    {
        // Only The Recorded Clip, Not A Later Save's File
        return left is { } whole && stored is { Cut: false, Shrunk: false }
            ? stored with
            {
                WholeClip = whole.Path,
                WholeClipRecycled = whole.At,
            }
            : stored;
    }

    private static async Task<(string Path, DateTimeOffset At)?> ReplaceClipAsync(
        string path,
        string temporary
    )
    {
        // Set Aside In One Step, Then To The Bin
        var aside = Path.Combine(
            Path.GetDirectoryName(path) ?? "",
            OriginalsFolder,
            Path.GetFileName(path)
        );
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
            // One Step, The Source Always Keeps A Name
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
        (string, DateTimeOffset)? left = Recycle(aside) ? (aside, DateTimeOffset.Now) : null;
        RecycleSetAside(Path.GetDirectoryName(path) ?? "");
        return left;
    }

    private static void RecycleSetAside(string folder, string? clipsFolder = null)
    {
        // Leftovers, And Older Versions' Kept Originals, Restorable From The Bin
        foreach (var file in FilesIn(Path.Combine(folder, OriginalsFolder), "*"))
        {
            var clip = Path.Combine(clipsFolder ?? folder, Path.GetFileName(file));
            if (Recycle(file) && File.Exists(clip))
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
        {
            // An Empty Hidden Folder Harms Nothing
        }
    }

    private static async Task ReplacedAsync(
        string path,
        Func<ClipMetadata, ClipMetadata> change,
        double duration
    )
    {
        // Applied To What Is Stored Now, A Rename Meanwhile Survives
        lock (s_metadataGate)
        {
            if (ReadStored(path) is { } stored)
            {
                // A Cloud Copy Still Holds The File From Before
                var changed = change(stored);
                WriteMetadata(
                    path,
                    changed with
                    {
                        Duration = duration,
                        CloudBehind = changed.CloudLink is not null,
                    }
                );
            }
        }

        // The File Is Already Replaced, A Picture Only Decorates It
        await ThumbnailAsync(path, duration);
    }

    public static bool CanWriteTo(string folder)
    {
        // Made If Needed, One Throwaway File Proves It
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

    public static (long Used, long Free)? SpaceOf(string folder)
    {
        try
        {
            // Clips And Exports
            return (
                BytesToMove(folder),
                new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace
            );
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Unknown Space Only Hides A Row
            return null;
        }
    }
}
