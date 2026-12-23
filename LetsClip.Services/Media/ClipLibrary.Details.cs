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
            else if (!File.Exists(path) && ReadStored(path) is { CloudLink: not null } stored)
            {
                WriteJson(MetadataPathOf(path), change(stored));
            }
        }
    }

    public static void StartPicks(string path)
    {
        if (DetailsOf(path) is { } details && details != details.WithoutPicks())
        {
            UpdateMetadata(path, stored => stored.WithoutPicks());
        }
    }

    private static void Forget(string path, string reason)
    {
        DeletePictures(path);
        if (MetadataPathOf(path) is var details && File.Exists(details))
        {
            _ = Recycle(details, reason);
        }
    }

    private static void DeletePictures(string path)
    {
        if (Directory.Exists(AppInfo.ThumbnailsDirectory))
        {
            foreach (var picture in PicturesOf(FilePaths.KeyOf(path)))
            {
                TryDelete(picture);
            }
        }
    }

    private static void SweepLeftovers(string folder, string[] paths)
    {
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
        pictures.AddRange(
            FilesIn(AppInfo.ThumbnailsDirectory, "*.tmp*")
                .Union(FilesIn(AppInfo.ThumbnailsDirectory, "*.mp4"))
                .Where(file => File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddHours(-1))
        );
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
        var exports = ClipsIn(Path.Combine(folder, ExportsFolder), exports: true);
        if (exports.Count == 0 || !HasRecycleBin(folder))
        {
            return 0;
        }

        var stems = StemsOf(clips);
        var named = NamedBy(clips);
        return exports.Count(export =>
            IsOrphanExport(export, stems, named) && Recycle(export, "Clip Gone")
        );
    }

    private static HashSet<string> NamedBy(IEnumerable<string> clips)
    {
        return clips
            .Select(clip => ReadStored(clip)?.Export)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static HashSet<string> StemsOf(IEnumerable<string> clips)
    {
        return clips
            .Select(clip => Path.GetFileNameWithoutExtension(clip))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsOrphanExport(string export, HashSet<string> stems, HashSet<string> named)
    {
        return ClipNames.DateOf(Path.GetFileNameWithoutExtension(export)) is not null
            && !named.Contains(Path.GetFileName(export))
            && !IsCopyOf(export, stems);
    }

    private static bool IsCopyOf(string export, HashSet<string> stems)
    {
        var stem = Path.GetFileNameWithoutExtension(export);
        var numbered = stem.EndsWith(')') ? stem.LastIndexOf(" (", StringComparison.Ordinal) : -1;
        return stems.Contains(stem) || (numbered > 0 && stems.Contains(stem[..numbered]));
    }

    private static bool HasRecycleBin(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).DriveType == DriveType.Fixed;
        }
        catch (Exception exception)
            when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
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
        return FilesIn(Path.Combine(folder, DetailsFolder), "*.json")
            .Select(file => (file, Path.Combine(folder, Path.GetFileNameWithoutExtension(file))));
    }

    private static IEnumerable<(string Path, ClipMetadata Stored)> StoredIn(
        string folder,
        Func<string, bool> isWanted
    )
    {
        foreach (var (file, path) in DetailsIn(folder))
        {
            if (isWanted(path) && ReadJson(file) is { } stored)
            {
                yield return (path, stored);
            }
        }
    }

    private static List<(string Path, ClipMetadata Stored)> CloudOnlyIn(
        string folder,
        HashSet<string>? listed = null
    )
    {
        return
        [
            .. StoredIn(folder, path =>
                    !(listed?.Contains(FilePaths.KeyOf(path)) ?? File.Exists(path))
                )
                .Where(clip => StaysInCloud(clip.Stored)),
        ];
    }

    private static HashSet<string> KeysOf(string[] paths)
    {
        return paths.Select(FilePaths.KeyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> LeftDetails(string folder, HashSet<string> kept)
    {
        return
        [
            .. DetailsIn(folder)
                .Where(clip =>
                    !kept.Contains(FilePaths.KeyOf(clip.Path)) && !File.Exists(clip.Path)
                )
                .Select(clip => clip.File),
        ];
    }

    private static ClipMetadata? Adopt(
        FileInfo file,
        Lazy<ConcurrentDictionary<(long Size, DateTime Written), string>>? orphans
    )
    {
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

        var stem = Path.GetFileNameWithoutExtension(file.Name);
        var title = ClipNames.DateOf(stem) is null ? stem : stored.Title;
        if (title != stored.Title)
        {
            stored = Named(stored, title);
        }

        if (WriteMetadata(file.FullName, stored))
        {
            TryDelete(source);
        }

        s_logger.Info($"Found The Details Of A Moved Clip: Clip={file.Name}, By=Size And Time");
        return ReadMetadata(file);
    }

    private async Task<ClipMetadata?> ProbeMetadataAsync(FileInfo file, CancellationToken token)
    {
        if (await ProbeOnceAsync(file, token) is not { } media)
        {
            return null;
        }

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

        lock (s_metadataGate)
        {
            var held = IsHeld(MetadataPathOf(file.FullName));
            if (MetadataOf(file.FullName) is { } landed)
            {
                return landed;
            }

            if (!held)
            {
                WriteMetadata(file.FullName, metadata);
            }
        }

        return metadata;
    }

    internal static bool IsHeld(string path)
    {
        try
        {
            using (File.OpenRead(path)) { }
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            s_logger.Warn(
                $"Failed To Open A File: File={Path.GetFileName(path)}, Error={exception.GetType().Name}"
            );
            return true;
        }
    }

    private async Task<MediaInfo?> ProbeOnceAsync(FileInfo file, CancellationToken token)
    {
        var version = (file.FullName, file.Length, file.LastWriteTimeUtc);
        if (_unreadable.ContainsKey(version))
        {
            return null;
        }

        await _probing.WaitAsync(token);
        try
        {
            var media = await MediaProbe.ProbeAsync(file.FullName, token);
            if (media is { HasVideo: true, Duration: > 0 })
            {
                return media;
            }

            if (file.LastWriteTimeUtc < DateTime.UtcNow - s_arriving && !IsHeld(file.FullName))
            {
                _unreadable[version] = 0;
            }

            return null;
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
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
        if (
            ReadStored(file.FullName) is not { Duration: > 0 } metadata
            || metadata.FileSize != file.Length
        )
        {
            return null;
        }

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
        return (stored - written).Duration() <= s_timeTolerance;
    }

    private static ClipMetadata? ReadStored(string path)
    {
        return ReadJson(MetadataPathOf(path));
    }

    private static ClipMetadata? ReadJson(string file)
    {
        for (var attempt = 1; File.Exists(file); attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize<ClipMetadata>(File.ReadAllText(file));
            }
            catch (Exception exception)
                when (attempt < ReplaceAttempts
                    && exception is IOException or UnauthorizedAccessException
                )
            {
                Thread.Sleep(s_detailsRetry);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        return null;
    }

    public static bool WriteMetadata(string path, ClipMetadata metadata)
    {
        lock (s_metadataGate)
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                return false;
            }

            var stamped = metadata with
            {
                FileSize = file.Length,
                FileWriteTimeUtc = file.LastWriteTimeUtc,
            };

            if (WriteJson(MetadataPathOf(path), stamped))
            {
                return true;
            }

            s_logger.Warn($"Failed To Save Clip Details: Clip={file.Name}");
            return false;
        }
    }

    private static bool WriteJson(string target, ClipMetadata metadata)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(target)!, $"{Guid.NewGuid():N}.tmp");
        try
        {
            var folder = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (folder.Name == DetailsFolder)
            {
                folder.Attributes |= FileAttributes.Hidden;
            }

            using (var stream = File.Create(temporary))
            {
                JsonSerializer.Serialize(stream, metadata);
                stream.Flush(flushToDisk: true);
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temporary, target, overwrite: true);
                    return true;
                }
                catch (Exception exception)
                    when (attempt < ReplaceAttempts
                        && exception is IOException or UnauthorizedAccessException
                    )
                {
                    Thread.Sleep(s_detailsRetry);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            return false;
        }
    }

    internal static bool IsTaken(string path)
    {
        return File.Exists(path) || File.Exists(MetadataPathOf(path));
    }

    private static bool Describes(ClipMetadata? stored, FileInfo file)
    {
        return stored is not null
            && file.Exists
            && stored.FileSize == file.Length
            && IsSameTime(stored.FileWriteTimeUtc, file.LastWriteTimeUtc);
    }

    public static string ExportsOf(string clip)
    {
        return Path.Combine(Path.GetDirectoryName(clip) ?? "", ExportsFolder);
    }

    private static string MetadataPathOf(string path)
    {
        return Path.Combine(
            Path.GetDirectoryName(path) ?? "",
            DetailsFolder,
            Path.GetFileName(path) + ".json"
        );
    }

    public static void TryDelete(string? path)
    {
        try
        {
            if (path is not null)
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }
    }
}
