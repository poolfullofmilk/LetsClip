using System.ComponentModel;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    // What A Failed Save Says, Beside The Sentences Copies Use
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
        if (MetadataOf(path) is null)
        {
            throw new ExportException(ClipExporter.GoneMessage);
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            // Lossless, Unless The Picture Is Made Anew
            var lossless = crop is null && !range.HasGap;
            var made = lossless
                ? await CopyRangeAsync(
                    path,
                    range,
                    ["-map", "0:v:0", "-map", "0:a?"],
                    temporary,
                    token
                )
                : await ReencodeAsync(path, range, crop, temporary, progress, token);
            var media = HeldTo(path, made, range.Length);

            // Cancelled By Now, Nothing Is Replaced
            token.ThrowIfCancellationRequested();
            var left = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored =>
                    (
                        crop is null
                            ? Remembering(stored, left)
                            : Remembering(stored, left).WithBox(null)
                    ).WithRange(null) with
                    {
                        Cut = true,
                        Width = media.Width,
                        Height = media.Height,
                    },
                media.Duration
            );
            s_logger.Info(
                $"Cut A Clip: Clip={Path.GetFileName(path)}, From={Formatter.FormatDuration(range.Start)}, To={Formatter.FormatDuration(range.End)}, {(range.HasGap ? $"CutOut={Formatter.FormatDuration(range.GapStart)} To {Formatter.FormatDuration(range.GapEnd)}, " : "")}Length={Formatter.FormatDuration(media.Duration)}, {(lossless ? "Lossless=True" : $"Picture={media.Width} x {media.Height}")}"
            );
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

    public static async Task SaveSelectionAsync(
        ExportRequest request,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // Made Like A Copy, Then Swapped In Like A Cut
        var path = request.SourcePath;
        if (MetadataOf(path) is null)
        {
            throw new ExportException(ClipExporter.GoneMessage);
        }

        var temporary = PartialPathIn(Path.GetDirectoryName(path) ?? "");
        try
        {
            File.Move(await ClipExporter.ExportAsync(request, progress, token), temporary);
            var media = HeldTo(
                path,
                await MediaProbe.ProbeAsync(temporary, token),
                request.Range.Length
            );

            // Cancelled By Now, Nothing Is Replaced
            token.ThrowIfCancellationRequested();
            var left = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored =>
                    Remembering(stored, left).WithoutPicks() with
                    {
                        Cut = true,
                        Width = media.Width,
                        Height = media.Height,
                    },
                media.Duration
            );
            s_logger.Info(
                $"Saved A Clip As Selected: Clip={Path.GetFileName(path)}, Length={Formatter.FormatDuration(media.Duration)}, Picture={media.Width} x {media.Height}, SoundTracks={media.AudioTrackCount}"
            );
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
        // Held To Its Selection, Like A Copy Or A Shrink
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
        // To The Recycle Bin Silently, Busy Files Tried Again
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
        // Double Null Ended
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

    // To The Bin Without Any Shell Dialog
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
        // Stream Copied, The MP4 Edit List Hides The Keyframe Pre-Roll
        // A Hair Early, So The Start Frame Itself Is Kept
        var result = await FFmpeg.RunAsync(
            FFmpeg.FFmpegPath,
            "Cut",
            [
                .. FFmpeg.Quiet,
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
                $"setts=duration=min(DURATION\\,{LeftAfter(range.Length)})",
                "-movflags",
                "+faststart",
                "-f",
                "mp4",
                output,
            ],
            FFmpeg.CopyLimit(new FileInfo(source).Length),
            token
        );
        ClipExporter.ThrowIfFull(result);
        return result.Succeeded ? await MediaProbe.ProbeAsync(output, token) : null;
    }

    private static string LeftAfter(double length)
    {
        // From A Frame's Start To The Selection's End
        return $"max(1\\,{FFmpeg.Seconds(length)}/TB-PTS)";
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
        // The Bin's Recorded Clip, Found By Place And Stamped Time
        if (
            MetadataOf(path) is not { WholeClip: { } whole, WholeClipRecycled: { } left } metadata
            || !(metadata.Cut || metadata.Shrunk)
        )
        {
            return null;
        }

        // Only Clip Records, A Full Bin Holds Thousands Of Others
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
        // Only While The File The Save Replaced Waits In The Bin
        return ReplacedFileOf(path, savedAt) is not null;
    }

    public static Task UndoSaveAsync(string path, ClipMetadata before, DateTimeOffset savedAt)
    {
        // A Save's Or A Restore's Replaced File Swaps Back
        return ReplacedFileOf(path, savedAt) is { } replaced
            ? RestoreAsync(path, replaced, before)
            : throw new ExportException(BinMessage);
    }

    private static string? ReplacedFileOf(string path, DateTimeOffset savedAt)
    {
        // Every Save Sends The File It Replaced Through Here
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
        // The Recorded Clip Swaps Back, The Cut To The Bin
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
                // Emptied From The Bin Since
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

            var left = await ReplaceClipAsync(path, temporary);
            await ReplacedAsync(
                path,
                stored =>
                    stored.WithRange(null) with
                    {
                        Cut = false,
                        Shrunk = false,
                        WholeClip = null,
                        WholeClipRecycled = null,
                        Width = media?.Width ?? stored.Width,
                        Height = media?.Height ?? stored.Height,
                    },
                media?.Duration ?? metadata.Duration
            );
            if (before is not null)
            {
                // An Undone Save Gives Its Picks And Marks Back, An Undone
                // Restore Finds Its Whole Clip In The Bin Again
                UpdateMetadata(path, _ =>
                    metadata is { Cut: false, Shrunk: false } && left is { } whole
                        ? before with
                        {
                            WholeClip = whole.Path,
                            WholeClipRecycled = whole.At,
                        }
                        : before
                );
            }

            s_logger.Info(
                $"{(before is null ? "Restored The Whole Clip" : "Undid A Save")}: Clip={Path.GetFileName(path)}"
            );
        }
        finally
        {
            // A Failed Swap Sends It Back, Still Found There
            if (
                File.Exists(temporary)
                && Recycle(temporary, "Whole Clip")
                && before is null or { Cut: false, Shrunk: false }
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

        // Stamped At Once, A Listing Meanwhile Keeps Name And Link
        lock (s_metadataGate)
        {
            if (ReadStored(path) is { } stored)
            {
                WriteMetadata(path, stored);
            }
        }

        (string, DateTimeOffset)? left = Recycle(aside, "Whole Clip")
            ? (aside, DateTimeOffset.Now)
            : null;
        RecycleSetAside(Path.GetDirectoryName(path) ?? "");
        return left;
    }

    private static void RecycleSetAside(string folder, string? clipsFolder = null)
    {
        // Files A Crash Or A Busy Bin Left, Restorable From The Bin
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
            Directory.Delete(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Windows Keeps One Still Holding Files, As It Should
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
            // Unknown Space Only Leaves Its Line Blank
            return null;
        }
    }
}
