using System.Buffers;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using LetsShared.Desktop;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    public static async Task<string> RenameAsync(string path, string? title)
    {
        var metadata = MetadataOf(path)
            ?? ReadStored(path)
            ?? throw new InvalidDataException("The clip could not be read");
        var folder = Path.GetDirectoryName(path)!;
        var stem = ClipNames.FileSafe(title)
            ?? ClipNames.For(
                ClipNames.SourceOf(metadata.Game, metadata.Monitor),
                metadata.RecordedAt
            );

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

        UpdateMetadata(target, stored => Named(stored, title));
        return target;
    }

    public static async Task<(int Moved, int Failed)> MoveAllAsync(
        string from,
        string to,
        IProgress<(long Moved, long Total)>? progress = null,
        bool onlyAway = false
    )
    {
        var stuck = ReturnSetAside(from) ? 0 : 1;
        foreach (var (_, clip) in DetailsIn(from).ToList())
        {
            var landed = Path.Combine(to, Path.GetFileName(clip));
            if (!File.Exists(clip) && Describes(ReadStored(clip), new FileInfo(landed)))
            {
                MoveDetails(clip, landed);
            }
        }

        var exportsFrom = Path.Combine(from, ExportsFolder);
        var exportsTo = Path.Combine(to, ExportsFolder);
        var total = BytesToMove(from);
        var done = 0L;
        void Moved(long bytes)
        {
            done += bytes;
            progress?.Report((done, Math.Max(done, total)));
        }

        var listed = CloudOnlyIn(to);
        string TargetOf(string clip) =>
            ReadStored(clip)?.CloudLink is { } link
            && listed.Find(card => card.Stored.CloudLink == link) is { Path: { } card }
                ? card
                : ClipSaver.UniquePath(to, Path.GetFileNameWithoutExtension(clip));

        List<string> arrived = [];
        foreach (var clip in ClipsIn(from).Where(clip => !onlyAway || IsAway(ReadStored(clip))))
        {
            try
            {
                var landed = Path.Combine(to, Path.GetFileName(clip));
                if (
                    ReadStored(clip) is { } stored
                    && stored == ReadStored(landed)
                    && Describes(stored, new FileInfo(landed))
                )
                {
                    continue;
                }

                var target = TargetOf(clip);
                await MoveFileAsync(clip, target, Moved);
                MoveDetails(clip, target);

                arrived.Add(target);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                stuck++;
                s_logger.Warn(
                    $"Failed To Move A Clip: Clip={Path.GetFileName(clip)}, Error={exception.GetType().Name}"
                );
            }
        }

        foreach (var (clip, _) in CloudOnlyIn(from).Where(clip => !onlyAway || IsAway(clip.Stored)))
        {
            MoveDetails(clip, TargetOf(clip));
        }

        Dictionary<string, string> renamed = [with(StringComparer.OrdinalIgnoreCase)];
        var left = ClipsIn(from);
        var (stems, named, carried) = (StemsOf(left), NamedBy(left), NamedBy(arrived));
        foreach (var export in ClipsIn(exportsFrom, exports: true))
        {
            var name = Path.GetFileName(export);
            if (
                named.Contains(name)
                || IsCopyOf(export, stems)
                || (onlyAway && !carried.Contains(name))
            )
            {
                continue;
            }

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
                stuck++;
                s_logger.Warn(
                    $"Failed To Move An Export: File={Path.GetFileName(export)}, Error={exception.GetType().Name}"
                );
            }
        }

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

        if (stuck == 0 && !onlyAway)
        {
            RecycleSetAside(from);
        }

        RemoveEmptyFolder(Path.Combine(from, DetailsFolder));
        RemoveEmptyFolder(exportsFrom);
        RemoveEmptyFolder(from);
        s_logger.Info(
            $"Moved Clips: Count={arrived.Count}, Size={Formatter.FormatSize(done)}, Stayed={stuck}"
        );
        return (arrived.Count, stuck);
    }

    public static bool HasAway(string folder)
    {
        return !Paths.AreSame(folder, AppInfo.DefaultClipsDirectory)
            && StoredIn(AppInfo.DefaultClipsDirectory, _ => true)
                .Any(clip =>
                    IsAway(clip.Stored) && (File.Exists(clip.Path) || StaysInCloud(clip.Stored))
                )
            && CanWriteTo(folder);
    }

    private static bool IsAway(ClipMetadata? stored)
    {
        return stored?.Away == true;
    }

    public static long BytesToMove(string from)
    {
        return ClipsIn(from)
            .Concat(ClipsIn(Path.Combine(from, ExportsFolder), exports: true))
            .Select(path => new FileInfo(path))
            .Sum(file => file.Exists ? file.Length : 0);
    }

    public static bool HasRoomFor(string to, string from, long bytes)
    {
        return IsSameDrive(to, from)
            || ClipSaver.FreeBytes(to) is not { } free
            || free > bytes + 100_000_000;
    }

    private static bool IsSameDrive(string path, string other)
    {
        return string.Equals(
            Path.GetPathRoot(Path.GetFullPath(path)),
            Path.GetPathRoot(Path.GetFullPath(other)),
            StringComparison.OrdinalIgnoreCase
        );
    }

    private static List<string> ClipsIn(string folder, bool exports = false)
    {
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
            return [];
        }
    }

    private static async Task MoveFileAsync(string source, string target, Action<long> moved)
    {
        var file = new FileInfo(source);
        var length = file.Length;
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (IsSameDrive(source, target))
        {
            await ReplaceWhileBusyAsync(() => File.Move(source, target));
            moved(length);
            return;
        }

        var temporary = PartialPathIn(folder.FullName);
        try
        {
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

                output.Flush(flushToDisk: true);
            }

            File.SetCreationTimeUtc(temporary, file.CreationTimeUtc);
            File.SetLastWriteTimeUtc(temporary, file.LastWriteTimeUtc);
            File.Move(temporary, target);
            try
            {
                await ReplaceWhileBusyAsync(() => File.Delete(source));
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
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
        lock (s_metadataGate)
        {
            if (
                ReadStored(from) is { } read
                && read with
                {
                    Away =
                        read.Away
                        && Paths.AreSame(Path.GetDirectoryName(from), Path.GetDirectoryName(to)),
                }
                    is var stored
                && (
                    File.Exists(to)
                        ? WriteMetadata(to, stored)
                        : WriteJson(MetadataPathOf(to), stored)
                )
                && !Paths.AreSame(from, to)
            )
            {
                TryDelete(MetadataPathOf(from));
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
                when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}
