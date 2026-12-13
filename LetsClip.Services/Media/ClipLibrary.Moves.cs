using System.Buffers;
using LetsClip.Data.Helpers;
using LetsClip.Services.Capture;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    public static async Task<string> RenameAsync(string path, string? title)
    {
        // The File Carries The Name, A Cloud Card Just Details
        var metadata = MetadataOf(path)
            ?? ReadStored(path)
            ?? throw new InvalidDataException("The clip could not be read");
        var folder = Path.GetDirectoryName(path)!;
        var stem = ClipNames.FileSafe(title)
            ?? ClipNames.For(
                ClipNames.SourceOf(metadata.Game, metadata.Monitor),
                metadata.RecordedAt
            );

        // Only Its Own Name Changing Case Keeps The Same Path
        var target = string.Equals(
            stem,
            Path.GetFileNameWithoutExtension(path),
            StringComparison.OrdinalIgnoreCase
        )
            ? Path.Combine(folder, stem + Path.GetExtension(path))
            : ClipSaver.UniquePath(folder, stem);
        if (target != path)
        {
            if (File.Exists(path))
            {
                await ReplaceWhileBusyAsync(() => File.Move(path, target));
            }

            MoveDetails(path, target);
            s_logger.Info(
                $"Renamed A Clip: From={Path.GetFileName(path)}, To={Path.GetFileName(target)}"
            );
        }

        lock (s_metadataGate)
        {
            if (File.Exists(target))
            {
                UpdateMetadata(target, stored => Named(stored, title));
            }
            else if (ReadStored(target) is { } card)
            {
                WriteJson(MetadataPathOf(target), Named(card, title));
            }
        }

        return target;
    }

    public static void Duplicate(string path)
    {
        // A Second Clip Of Its Own, Each Cut Apart
        var folder = Path.GetDirectoryName(path)!;
        var stored = MetadataOf(path);
        var target = ClipSaver.UniquePath(folder, Path.GetFileNameWithoutExtension(path));
        var temporary = PartialPathIn(folder);
        try
        {
            File.Copy(path, temporary);
            File.Move(temporary, target);
        }
        finally
        {
            TryDelete(temporary);
        }

        // Its Cloud Copy, Export And Whole Clip Stay The First's
        if (stored is not null)
        {
            // A Given Name Takes The File's Own Mark, Like (2)
            var mark = Path.GetFileNameWithoutExtension(target)[
                Path.GetFileNameWithoutExtension(path).Length..
            ];
            WriteMetadata(
                target,
                stored with
                {
                    Title = stored.Title is { } title ? title + mark : null,
                    CloudLink = null,
                    CloudBehind = false,
                    CloudRenamed = false,
                    Uploaded = null,
                    Export = null,
                    WholeClip = null,
                    WholeClipRecycled = null,
                }
            );
        }

        s_logger.Info(
            $"Duplicated A Clip: Clip={Path.GetFileName(path)}, Copy={Path.GetFileName(target)}"
        );
    }

    public static async Task<(int Moved, int Failed)> MoveAllAsync(
        string from,
        string to,
        IProgress<(long Moved, long Total)> progress
    )
    {
        // Clips With Their Details, Then Exports, Never Overwriting
        var exportsFrom = Path.Combine(from, ExportsFolder);
        var exportsTo = Path.Combine(to, ExportsFolder);
        var total = BytesToMove(from);
        var done = 0L;
        void Moved(long bytes)
        {
            done += bytes;
            progress.Report((done, Math.Max(done, total)));
        }

        // Clips Saved Meanwhile Land In The Old Folder, Passes Repeat
        List<string> arrived = [];
        HashSet<string> stuck = [with(StringComparer.OrdinalIgnoreCase)];
        for (var pass = 0; pass < 3; pass++)
        {
            var waiting = ClipsIn(from).Where(clip => !stuck.Contains(clip)).ToList();
            foreach (var clip in waiting)
            {
                try
                {
                    var target = ClipSaver.UniquePath(to, Path.GetFileNameWithoutExtension(clip));
                    await MoveFileAsync(clip, target, Moved);
                    MoveDetails(clip, target);

                    arrived.Add(target);
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException)
                {
                    // In Use Or Unreadable, It Stays Where It Was
                    stuck.Add(clip);
                    s_logger.Warn(
                        $"Failed To Move A Clip: Clip={Path.GetFileName(clip)}, Error={exception.GetType().Name}"
                    );
                }
            }
        }

        // Clips Kept Only In The Cloud Bring Their Cards Along
        foreach (var (clip, _) in CloudOnlyIn(from))
        {
            MoveDetails(clip, ClipSaver.UniquePath(to, Path.GetFileNameWithoutExtension(clip)));
        }

        Dictionary<string, string> renamed = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (var export in ClipsIn(exportsFrom, exports: true))
        {
            try
            {
                var target = ClipSaver.UniquePath(
                    exportsTo,
                    Path.GetFileNameWithoutExtension(export),
                    Path.GetExtension(export)
                );
                await MoveFileAsync(export, target, Moved);
                if (Path.GetFileName(target) != Path.GetFileName(export))
                {
                    renamed[Path.GetFileName(export)] = Path.GetFileName(target);
                }
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                stuck.Add(export);
                s_logger.Warn(
                    $"Failed To Move An Export: File={Path.GetFileName(export)}, Error={exception.GetType().Name}"
                );
            }
        }

        // An Export Renamed On Arrival Stays Its Clip's Export
        foreach (var clip in renamed.Count > 0 ? arrived : [])
        {
            UpdateMetadata(clip, stored =>
                stored.Export is { } name && renamed.TryGetValue(name, out var now)
                    ? stored with
                    {
                        Export = now,
                    }
                    : stored
            );
        }

        // Only Emptied Folders Go, Anything Else Stays
        RecycleSetAside(from, to);
        RemoveEmptyFolder(Path.Combine(from, DetailsFolder));
        RemoveEmptyFolder(exportsFrom);
        RemoveEmptyFolder(from);
        s_logger.Info(
            $"Moved Clips: Count={arrived.Count}, Size={Formatter.FormatSize(done)}, Stayed={stuck.Count}"
        );
        return (arrived.Count, stuck.Count);
    }

    public static long BytesToMove(string from)
    {
        // Clips And The Exports
        return ClipsIn(from).Sum(clip => new FileInfo(clip).Length)
            + ClipsIn(Path.Combine(from, ExportsFolder), exports: true)
                .Sum(export => new FileInfo(export).Length);
    }

    public static bool HasRoomFor(string to, string from, long bytes)
    {
        // The Same Drive Only Renames, Another Needs The Space
        try
        {
            var target = new DriveInfo(Path.GetFullPath(to));
            return string.Equals(
                    target.Name,
                    Path.GetPathRoot(Path.GetFullPath(from)),
                    StringComparison.OrdinalIgnoreCase
                )
                || target.AvailableFreeSpace > bytes + 100_000_000;
        }
        catch (Exception exception)
            when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Unknown Space Is Tried, A Failed File Then Stays
            return true;
        }
    }

    private static List<string> ClipsIn(string folder, bool exports = false)
    {
        // Finished Files Only, Partial Saves Never Move, Sound Exports Too
        return
        [
            .. (exports ? s_exportPatterns : ["*.mp4"])
                .SelectMany(pattern => FilesIn(folder, pattern))
                .Where(path =>
                    !Path.GetFileName(path).StartsWith(PartialPrefix, StringComparison.Ordinal)
                ),
        ];
    }

    private static List<string> FilesIn(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, pattern)] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An Unreadable Folder Holds Nothing
            return [];
        }
    }

    private static async Task MoveFileAsync(string source, string target, Action<long> moved)
    {
        // The Same Drive Renames At Once, Another Copies With Progress
        var length = new FileInfo(source).Length;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (
            string.Equals(
                Path.GetPathRoot(Path.GetFullPath(source)),
                Path.GetPathRoot(Path.GetFullPath(target)),
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            await ReplaceWhileBusyAsync(() => File.Move(source, target));
            moved(length);
            return;
        }

        var temporary = PartialPathIn(folder.FullName);
        try
        {
            var times = new FileInfo(source);
            await using (
                var input = new FileStream(
                    source,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    CopyBuffer,
                    FileOptions.Asynchronous | FileOptions.SequentialScan
                )
            )
            await using (
                var output = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    CopyBuffer,
                    FileOptions.Asynchronous
                )
            )
            {
                // One Rented Buffer, A Folder Move Copies Many Files
                var buffer = ArrayPool<byte>.Shared.Rent(CopyBuffer);
                try
                {
                    int read;
                    while ((read = await input.ReadAsync(buffer)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read));
                        moved(read);
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                // On The Disk Before The Source Is Deleted
                output.Flush(flushToDisk: true);
            }

            // The Same Times As Before, So Its Details Still Match
            File.SetCreationTimeUtc(temporary, times.CreationTimeUtc);
            File.SetLastWriteTimeUtc(temporary, times.LastWriteTimeUtc);
            File.Move(temporary, target);
            try
            {
                await ReplaceWhileBusyAsync(() => File.Delete(source));
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // Held Open, It Stays Where It Was Without A Twin
                TryDelete(target);
                throw;
            }
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void MoveDetails(string from, string to)
    {
        // Its Details And Pictures Follow The File
        lock (s_metadataGate)
        {
            if (ReadStored(from) is { } stored)
            {
                // Only Its Capitals Changing, It Is The Same File
                var sameFile = FilePaths.AreSame(from, to);

                // A Cloud Card's Details Move Without Its File
                if (File.Exists(to))
                {
                    WriteMetadata(to, stored);
                    if (!sameFile)
                    {
                        DeleteDetails(from);
                    }
                }
                else if (WriteJson(MetadataPathOf(to), stored) && !sameFile)
                {
                    DeleteDetails(from);
                }
            }
        }

        if (!Directory.Exists(AppInfo.ThumbnailsDirectory))
        {
            return;
        }

        var key = FilePaths.KeyOf(to);
        foreach (var picture in PicturesOf(FilePaths.KeyOf(from)).ToList())
        {
            try
            {
                File.Move(
                    picture,
                    Path.Combine(
                        AppInfo.ThumbnailsDirectory,
                        key + Path.GetFileName(picture)[FilePaths.KeyLength..]
                    ),
                    overwrite: true
                );
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // A Missing Picture Is Made Again
            }
        }
    }
}
