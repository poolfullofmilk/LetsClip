using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    public static ClipMetadata? MetadataOf(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? ReadMetadata(file) : null;
    }

    // The Clip's Details, A Cloud Card's Without A File
    public static ClipMetadata? DetailsOf(string path)
    {
        return MetadataOf(path) ?? (File.Exists(path) ? null : ReadStored(path));
    }

    public static void UpdateMetadata(string path, Func<ClipMetadata, ClipMetadata> change)
    {
        lock (s_metadataGate)
        {
            if (MetadataOf(path) is { } metadata)
            {
                WriteMetadata(path, change(metadata));
            }
            // A Cloud Card Keeps Its Edits Until Downloaded
            else if (!File.Exists(path) && ReadStored(path) is { CloudLink: not null } stored)
            {
                WriteJson(MetadataPathOf(path), change(stored));
            }
        }
    }

    public static void StartPicks(string path)
    {
        // Opened As If For The First Time, Written Only When Picks Were Left
        if (DetailsOf(path) is { } details && details != details.WithoutPicks())
        {
            UpdateMetadata(path, stored => stored.WithoutPicks());
        }
    }

    private static void Forget(string path, string reason)
    {
        // A Clip Gone Takes Its Pictures, Its Details Wait In The Bin
        if (Directory.Exists(AppInfo.ThumbnailsDirectory))
        {
            foreach (var picture in PicturesOf(FilePaths.KeyOf(path)))
            {
                TryDelete(picture);
            }
        }

        // So A Restore Brings Them Back With The Clip
        if (MetadataPathOf(path) is var details && File.Exists(details))
        {
            _ = Recycle(details, reason);
        }
    }

    private static void SweepLeftovers(string folder, string[] paths)
    {
        // Details And Pictures Of Clips Deleted While LetsClip Was Closed
        string[] clips =
        [
            .. paths,
            .. CloudOnlyIn(folder, KeysOf(paths)).Select(clip => clip.Path),
        ];
        var kept = KeysOf(clips);
        var details = LeftDetails(folder, kept);
        var pictures = FilesIn(AppInfo.ThumbnailsDirectory, "*.jpg")
            .Concat(FilesIn(AppInfo.ThumbnailsDirectory, "*.txt"))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name =>
                name.Length > FilePaths.KeyLength
                && !name.Contains(".tmp", StringComparison.Ordinal)
                && !kept.Contains(name[..FilePaths.KeyLength])
            )
            .Select(name => Path.Combine(AppInfo.ThumbnailsDirectory, name))
            .ToList();
        // Half Made Files And Streamed Copies, An Hour Old
        pictures.AddRange(
            FilesIn(AppInfo.ThumbnailsDirectory, "*.tmp*")
                .Union(FilesIn(AppInfo.ThumbnailsDirectory, "*.mp4"))
                .Where(file => File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1))
        );
        // Details To The Bin, Where A Restore Of Their Clip Finds Them
        foreach (var file in details)
        {
            _ = Recycle(file, "Clip Gone");
        }

        foreach (var file in pictures)
        {
            TryDelete(file);
        }

        RecycleSetAside(folder);
        var exports = SweepExports(folder, clips);
        if (details.Count + pictures.Count + exports > 0)
        {
            s_logger.Info(
                $"Swept Leftovers Of Clips Gone While Closed: Details={details.Count}, Pictures={pictures.Count}, Copies={exports}"
            );
        }
    }

    private static int SweepExports(string folder, string[] clips)
    {
        // Only A Drive With A Recycle Bin, Never Deleted Outright
        var exports = ClipsIn(Path.Combine(folder, ExportsFolder), exports: true);
        if (exports.Count == 0 || !HasRecycleBin(folder))
        {
            return 0;
        }

        // An Export Stays While Any Clip Could Own It
        var stems = clips
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = clips
            .Select(clip => ReadStored(clip)?.Export)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return exports.Count(export =>
            IsOrphanExport(export, stems, named) && Recycle(export, "Clip Gone")
        );
    }

    private static bool IsOrphanExport(string export, HashSet<string> stems, HashSet<string> named)
    {
        // Named By No Details, Like No Clip, Numbered Or Not
        var stem = Path.GetFileNameWithoutExtension(export);
        var numbered = stem.EndsWith(')') ? stem.LastIndexOf(" (", StringComparison.Ordinal) : -1;
        return !named.Contains(Path.GetFileName(export))
            && !stems.Contains(stem)
            && !(numbered > 0 && stems.Contains(stem[..numbered]));
    }

    public static bool HasRecycleBin(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).DriveType == DriveType.Fixed;
        }
        catch (Exception exception)
            when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // A Share Or An Odd Path Has None
            return false;
        }
    }

    private static ConcurrentDictionary<(long Size, DateTime Written), string> OrphanDetails(
        string folder,
        string[] paths
    )
    {
        var orphans = new ConcurrentDictionary<(long Size, DateTime Written), string>();
        foreach (var file in LeftDetails(folder, KeysOf(paths)))
        {
            if (ReadJson(file) is { } stored)
            {
                orphans.TryAdd((stored.FileSize, stored.FileWriteTimeUtc), file);
            }
        }

        return orphans;
    }

    private static IEnumerable<(string File, string Path)> DetailsIn(string folder)
    {
        // Each Details File With The Clip It Describes
        return FilesIn(Path.Combine(folder, DetailsFolder), "*.json")
            .Select(file => (file, Path.Combine(folder, Path.GetFileNameWithoutExtension(file))));
    }

    private static List<(string Path, ClipMetadata Stored)> CloudOnlyIn(
        string folder,
        HashSet<string>? listed = null
    )
    {
        // Clips Moved To The Cloud, Their Details Left Behind
        return
        [
            .. DetailsIn(folder)
                .Where(clip =>
                    !(listed?.Contains(FilePaths.KeyOf(clip.Path)) ?? File.Exists(clip.Path))
                )
                .Select(clip => (clip.Path, Stored: ReadJson(clip.File)))
                .Where(clip => clip.Stored is { CloudLink: not null })
                .Select(clip => (clip.Path, clip.Stored!)),
        ];
    }

    private static HashSet<string> KeysOf(string[] paths)
    {
        return paths
            .Select(path => FilePaths.KeyOf(path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> LeftDetails(string folder, HashSet<string> kept)
    {
        // Unlisted, Not On Disk, Never A Cloud Card
        return
        [
            .. DetailsIn(folder)
                .Where(clip =>
                    !kept.Contains(FilePaths.KeyOf(clip.Path))
                    && !File.Exists(clip.Path)
                    && ReadJson(clip.File)?.CloudLink is null
                )
                .Select(clip => clip.File),
        ];
    }

    private static ClipMetadata? Adopt(
        FileInfo file,
        Lazy<ConcurrentDictionary<(long Size, DateTime Written), string>>? orphans
    )
    {
        // Renamed Or Moved Outside LetsClip, Size And Time Find Details
        if (
            orphans?.Value.Keys.FirstOrDefault(left =>
                left.Size == file.Length && IsSameTime(left.Written, file.LastWriteTimeUtc)
            )
                is not { Size: > 0 } key
            || !orphans.Value.TryRemove(key, out var source)
            || ReadJson(source) is not { } stored
        )
        {
            return null;
        }

        // A Name Typed In Explorer Shows On Its Card And Its Cloud Page
        var stem = Path.GetFileNameWithoutExtension(file.Name);
        var title = ClipNames.DateOf(stem) is null ? stem : null;
        if (title != stored.Title)
        {
            stored = Named(stored, title);
        }

        WriteMetadata(file.FullName, stored);
        TryDelete(source);
        s_logger.Info($"Found The Details Of A Moved Clip: Clip={file.Name}, By=Size And Time");
        return ReadMetadata(file);
    }

    private async Task<ClipMetadata?> ProbeMetadataAsync(FileInfo file, CancellationToken token)
    {
        // A Clip Without Metadata Gets It From The File, Once
        if (await ProbeOnceAsync(file, token) is not { } media)
        {
            return null;
        }

        // Generated Names Know Their Time And Source, Copies Do Not
        var stem = Path.GetFileNameWithoutExtension(file.Name);
        var (game, monitor) = ClipNames.SourceFrom(stem);
        var metadata = new ClipMetadata(
            ClipNames.DateOf(stem)
                ?? new DateTimeOffset(
                    file.CreationTimeUtc < file.LastWriteTimeUtc
                        ? file.CreationTimeUtc
                        : file.LastWriteTimeUtc,
                    TimeSpan.Zero
                ),
            media.Duration,
            null,
            null,
            file.Length,
            file.LastWriteTimeUtc,
            (int)Math.Round(media.FrameRate),
            Game: game,
            Width: media.Width,
            Height: media.Height,
            Monitor: monitor
        );

        // A Cut Or Restore Stamped Meanwhile Keeps Its Details
        lock (s_metadataGate)
        {
            if (MetadataOf(file.FullName) is { } landed)
            {
                return landed;
            }

            WriteMetadata(file.FullName, metadata);
        }

        return metadata;
    }

    private async Task<MediaInfo?> ProbeOnceAsync(FileInfo file, CancellationToken token)
    {
        await _probing.WaitAsync(token);
        try
        {
            var media = await MediaProbe.ProbeAsync(file.FullName, token);
            return media is { HasVideo: true, Duration: > 0 } ? media : null;
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            // A Stuck Probe Leaves Out One New Clip, Never All
            s_logger.Warn($"Failed To Probe A Clip: Error={exception.GetType().Name}");
            return null;
        }
        finally
        {
            _probing.Release();
        }
    }

    private static ClipMetadata? ReadMetadata(FileInfo file)
    {
        // Another File Under The Same Name Is Probed Again
        if (
            ReadStored(file.FullName) is not { Duration: > 0 } metadata
            || !Describes(metadata, file)
        )
        {
            return null;
        }

        // From A Coarser Drive, Stamped Anew For Exact Reads
        if (metadata.FileWriteTimeUtc != file.LastWriteTimeUtc)
        {
            lock (s_metadataGate)
            {
                if (ReadStored(file.FullName) is { } current)
                {
                    WriteMetadata(file.FullName, current);
                }
            }
        }

        return metadata;
    }

    private static bool IsSameTime(DateTime stored, DateTime written)
    {
        // exFAT Keeps 10 ms, FAT32 And Zip Files Two Seconds
        return (stored - written).Duration() <= s_timeTolerance;
    }

    private static ClipMetadata? ReadStored(string path)
    {
        return ReadJson(MetadataPathOf(path));
    }

    private static ClipMetadata? ReadJson(string file)
    {
        // A New Clip Has No Details Yet, Never A Thrown Miss
        if (!File.Exists(file))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ClipMetadata>(File.ReadAllText(file));
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing Or Damaged Metadata Means Probing The File
            return null;
        }
    }

    public static void WriteMetadata(string path, ClipMetadata metadata)
    {
        lock (s_metadataGate)
        {
            // A Clip Gone Meanwhile Has Nothing Left To Remember
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return;
            }

            var stamped = metadata with
            {
                FileSize = file.Length,
                FileWriteTimeUtc = file.LastWriteTimeUtc,
            };

            if (!WriteJson(MetadataPathOf(path), stamped))
            {
                // The Clip Itself Is Safe, A Later Write Tries Again
                s_logger.Warn($"Failed To Save Clip Details: Clip={file.Name}");
            }
        }
    }

    private static bool WriteJson(string target, ClipMetadata metadata)
    {
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            var folder = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (folder.Name == DetailsFolder)
            {
                folder.Attributes |= FileAttributes.Hidden;
            }

            // Flushed Before The Rename, So A Power Cut Keeps The Last
            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, metadata);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, target, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            return false;
        }
    }

    internal static bool IsTaken(string path)
    {
        // A Cloud Card Holds Its Name Without A File
        return File.Exists(path) || File.Exists(MetadataPathOf(path));
    }

    private static bool Describes(ClipMetadata? stored, FileInfo file)
    {
        return stored is not null
            && stored.FileSize == file.Length
            && IsSameTime(stored.FileWriteTimeUtc, file.LastWriteTimeUtc);
    }

    private static string MetadataPathOf(string path)
    {
        return Path.Combine(
            Path.GetDirectoryName(path) ?? "",
            DetailsFolder,
            Path.GetFileName(path) + ".json"
        );
    }

    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Locked Or Refused, A Leftover Is Swept Or Rewritten Later
        }
    }
}
