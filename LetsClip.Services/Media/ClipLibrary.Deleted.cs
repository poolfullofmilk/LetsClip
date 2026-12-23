using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using LetsShared.Desktop;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private const long InfoVersion = 2;
    private const int InfoTimeOffset = 16;
    private const int InfoLengthOffset = 24;
    private const int InfoPathOffset = 28;

    private const int ShellItemDeleted = 0x4;
    private const uint ShellPathFlag = 0x5;

    static ClipLibrary()
    {
        Debug.Assert(RecycleBinSelfTestPasses());
        Debug.Assert(WaveSelfTestPasses());
        Debug.Assert(CloudSelfTestPasses());
    }

    public static bool RecycleClip(string path, bool waitWhileBusy = true)
    {
        var details = MetadataPathOf(path);
        var stored = ReadJson(details);
        var inCloud = StaysInCloud(stored);
        var reason = inCloud ? "Removed From PC" : "Deleted";
        var attempts = waitWhileBusy ? ReplaceAttempts : 1;
        if (!Recycle(path, reason, attempts))
        {
            return false;
        }

        if (!inCloud && File.Exists(details))
        {
            _ = Recycle(details, reason, attempts);
        }

        RecycleExport(path, stored?.Export, reason, attempts);
        if (stored?.CloudLink is not null && !inCloud)
        {
            CloudCardLost?.Invoke();
        }

        return true;
    }

    public static event Action? CloudCardLost;

    private static bool StaysInCloud(ClipMetadata? stored)
    {
        return stored is { CloudLink: not null, CloudBehind: false };
    }

    internal static void RecycleExport(
        string clip,
        string? export,
        string reason,
        int attempts = ReplaceAttempts
    )
    {
        var path = export is null ? null : Path.Combine(ExportsOf(clip), Path.GetFileName(export));
        if (File.Exists(path))
        {
            _ = Recycle(path, reason, attempts);
        }
    }

    public static IReadOnlyList<DeletedClip> DeletedFrom(string folder)
    {
        var recycled = RecycledFrom(folder, "$I*.mp4", "$I*.json");
        var details = recycled
            .Where(file => file.Original.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(file => (file.Info, file.Original, Stored: ReadJson(RecycledPathOf(file.Info))))
            .ToList();
        var cards = StoredIn(folder, _ => true)
            .Where(card => File.Exists(card.Path) || StaysInCloud(card.Stored))
            .Select(card => card.Stored)
            .ToList();
        var clips = new List<DeletedClip>();
        foreach (var (info, original, deletedAt) in recycled)
        {
            var file = new FileInfo(RecycledPathOf(info));
            if (!IsClipIn(folder, original) || cards.Exists(card => Describes(card, file)))
            {
                continue;
            }

            var place = MetadataPathOf(original);
            var (detailsInfo, _, stored) = details
                .Where(left => Describes(left.Stored, file))
                .OrderByDescending(left => Paths.AreSame(left.Original, place))
                .FirstOrDefault();
            clips.Add(
                new DeletedClip(
                    info,
                    original,
                    deletedAt,
                    TitleOf(original, stored),
                    stored?.RecordedAt
                        ?? ClipNames.DateOf(Path.GetFileNameWithoutExtension(original))
                        ?? new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                    detailsInfo
                )
            );
        }

        return [.. clips.OrderByDescending(clip => clip.DeletedAt)];
    }

    public static bool HasFileLeft(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        return File.Exists(path)
            || (
                ReadStored(path) is { } stored
                && RecycledFrom(folder, "$I*.mp4")
                    .Exists(file =>
                        IsClipIn(folder, file.Original)
                        && Describes(stored, new FileInfo(RecycledPathOf(file.Info)))
                    )
            );
    }

    private static bool IsClipIn(string folder, string file)
    {
        return file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(file).StartsWith(PartialPrefix, StringComparison.Ordinal)
            && Paths.AreSame(Path.GetDirectoryName(file), folder);
    }

    public static string Restore(DeletedClip clip)
    {
        var target = Unrecycle(clip.InfoPath, clip.OriginalPath);
        if (clip.DetailsInfoPath is { } details && File.Exists(RecycledPathOf(details)))
        {
            Unrecycle(details, MetadataPathOf(target));
        }

        s_logger.Info($"Restored A Clip: Clip={Path.GetFileName(target)}, From=Recycle Bin");
        return target;
    }

    public static bool ClearDeleted(string folder, IReadOnlyList<DeletedClip> clips)
    {
        var recycled = RecycledFrom(
            folder,
            [.. s_exportPatterns.Select(pattern => "$I" + pattern)]
        );
        var exports = Path.Combine(folder, ExportsFolder);
        var infos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in clips)
        {
            infos.Add(clip.InfoPath);
            if (clip.DetailsInfoPath is { } details)
            {
                infos.Add(details);
            }

            infos.UnionWith(
                recycled
                    .Where(file => IsOriginalOf(clip, file.Original, file.DeletedAt))
                    .Select(file => file.Info)
            );
        }

        var stems = StemsOf([.. ClipsIn(folder), .. clips.Select(clip => clip.OriginalPath)]);
        infos.UnionWith(
            recycled
                .Where(file =>
                    Paths.AreSame(Path.GetDirectoryName(file.Original), exports)
                    && (
                        ClipNames.DateOf(Path.GetFileNameWithoutExtension(file.Original))
                            is not null
                        || IsCopyOf(file.Original, stems)
                    )
                )
                .Select(file => file.Info)
        );

        var cleared = infos.Count(DeleteForGood);
        _ = SHUpdateRecycleBinIcon();
        s_logger.Info(
            $"Cleared Deleted Clips: Clips={clips.Count}, Files={cleared}, Failed={infos.Count - cleared}"
        );
        return cleared == infos.Count;
    }

    private static bool IsOriginalOf(DeletedClip clip, string file, DateTimeOffset replacedAt)
    {
        var aside = AsideOf(clip.OriginalPath);
        var recorded = ClipNames.DateOf(Path.GetFileNameWithoutExtension(file));
        return Paths.AreSame(Path.GetDirectoryName(file), Path.GetDirectoryName(aside))
            && replacedAt >= clip.RecordedAt
            && replacedAt <= clip.DeletedAt
            && (
                Paths.AreSame(file, aside)
                || (clip.RecordedAt - recorded)?.TotalSeconds is >= 0 and < 1
            );
    }

    private static bool DeleteForGood(string info)
    {
        var recycled = RecycledPathOf(info);
        try
        {
            File.Delete(recycled);
            File.Delete(info);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            s_logger.Warn($"Failed To Clear A Deleted File: Error={exception.GetType().Name}");
            return false;
        }

        SHChangeNotify(ShellItemDeleted, ShellPathFlag, recycled, 0);
        return true;
    }

    private static string Unrecycle(string info, string wanted)
    {
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(wanted)!);
        var details = folder.Name == DetailsFolder;
        if (details)
        {
            folder.Attributes |= FileAttributes.Hidden;
        }

        var recycled = RecycledPathOf(info);
        var target =
            details
            || (
                !File.Exists(wanted)
                && Describes(ReadJson(MetadataPathOf(wanted)), new FileInfo(recycled))
            )
                ? wanted
                : ClipSaver.UniquePath(
                    folder.FullName,
                    Path.GetFileNameWithoutExtension(wanted),
                    Path.GetExtension(wanted)
                );
        File.Move(recycled, target, overwrite: details);
        TryDelete(info);

        SHChangeNotify(ShellItemDeleted, ShellPathFlag, recycled, 0);
        _ = SHUpdateRecycleBinIcon();
        return target;
    }

    private static List<(string Info, string Original, DateTimeOffset DeletedAt)> RecycledFrom(
        string folder,
        params string[] records
    )
    {
        var found = new List<(string Info, string Original, DateTimeOffset DeletedAt)>();
        DirectoryInfo bin;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User?.Value;
            if (user is null || Path.GetPathRoot(Path.GetFullPath(folder)) is not { } root)
            {
                return found;
            }

            bin = new DirectoryInfo(Path.Combine(root, "$Recycle.Bin", user));
            if (!bin.Exists)
            {
                return found;
            }

            foreach (var info in records.SelectMany(bin.EnumerateFiles))
            {
                if (
                    ReadInfo(info.FullName) is { } file
                    && Paths.IsInside(file.Original, folder)
                    && File.Exists(RecycledPathOf(info.FullName))
                )
                {
                    found.Add((info.FullName, file.Original, file.DeletedAt));
                }
            }
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or SecurityException
                        or ArgumentException
            )
        {
            s_logger.Warn($"Failed To Read The Recycle Bin: Error={exception.GetType().Name}");
        }

        return found;
    }

    private static (string Original, DateTimeOffset DeletedAt)? ReadInfo(string info)
    {
        try
        {
            return InfoOf(File.ReadAllBytes(info));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (string Original, DateTimeOffset DeletedAt)? InfoOf(byte[] bytes)
    {
        if (bytes.Length <= InfoPathOffset || BitConverter.ToInt64(bytes, 0) != InfoVersion)
        {
            return null;
        }

        var deleted = BitConverter.ToInt64(bytes, InfoTimeOffset);
        var characters = Math.Clamp(
            BitConverter.ToInt32(bytes, InfoLengthOffset),
            0,
            (bytes.Length - InfoPathOffset) / 2
        );
        var original = Encoding
            .Unicode.GetString(bytes, InfoPathOffset, characters * 2)
            .TrimEnd('\0');
        return original.Length == 0 || deleted <= 0 || deleted > DateTime.MaxValue.ToFileTimeUtc()
            ? null
            : (original, DateTimeOffset.FromFileTime(deleted));
    }

    private static string RecycledPathOf(string info)
    {
        return Path.Combine(Path.GetDirectoryName(info)!, "$R" + Path.GetFileName(info)[2..]);
    }

    public static string TitleOf(string clip, ClipMetadata? metadata)
    {
        var name = Path.GetFileNameWithoutExtension(clip);
        var (game, monitor) = ClipNames.SourceFrom(name);
        return metadata?.Title
            ?? (
                ClipNames.DateOf(name) is null
                    ? name
                    : ClipNames.SourceOf(metadata?.Game ?? game, metadata?.Monitor ?? monitor)
            );
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void SHChangeNotify(int eventId, uint flags, string item, nint other);

    [LibraryImport("shell32.dll")]
    private static partial int SHUpdateRecycleBinIcon();

    private static bool RecycleBinSelfTestPasses()
    {
        const string Original =
            @"C:\Users\Someone\Videos\LetsClip\Overwatch 2026-11-21 10-15-00.mp4";
        var deleted = new DateTimeOffset(2026, 11, 21, 10, 30, 0, TimeSpan.Zero);
        var path = Encoding.Unicode.GetBytes(Original + "\0");
        byte[] record =
        [
            .. BitConverter.GetBytes(InfoVersion),
            .. BitConverter.GetBytes(1_000_000L),
            .. BitConverter.GetBytes(deleted.ToFileTime()),
            .. BitConverter.GetBytes(Original.Length + 1),
            .. path,
        ];
        byte[] older = [.. BitConverter.GetBytes(1L), .. record[8..]];

        HashSet<string> stems = [with(StringComparer.OrdinalIgnoreCase), "Kept", "Twin (2)"];
        HashSet<string> named = [with(StringComparer.OrdinalIgnoreCase), "Renamed Before.ogg"];
        const string Dated = "Overwatch 2026-11-21 10-15-00";
        bool IsGone(string name) =>
            IsOrphanExport($@"C:\Clips\Exports\{name}", [.. stems, Dated + " (5)"], named);
        var recorded = ClipNames.DateOf(Dated) ?? deleted;
        var ace = new DeletedClip(
            "",
            @"C:\Clips\Ace.mp4",
            recorded.AddMinutes(15),
            "Ace",
            recorded.AddSeconds(0.4),
            null
        );
        bool Clears(string file, double minutes) =>
            IsOriginalOf(ace, $@"C:\Clips\{file}", recorded.AddMinutes(minutes));
        return IsGone(Dated + ".mp4")
            && IsGone(Dated + " (2).m4a")
            && !IsGone("My Own Film.mp4")
            && !IsGone(Dated + " (5).ogg")
            && !IsOrphanExport($@"C:\Clips\Exports\{Dated}.mp4", stems, [Dated + ".mp4"])
            && !IsOrphanExport($@"C:\Clips\Exports\{Dated} (3).mp4", [Dated], named)
            && IsCopyOf(@"C:\Clips\Exports\kept.mp4", stems)
            && IsCopyOf(@"C:\Clips\Exports\Kept (3).ogg", stems)
            && IsCopyOf(@"C:\Clips\Exports\Twin (2).mp4", stems)
            && !IsCopyOf(@"C:\Clips\Exports\Renamed Before.ogg", stems)
            && Clears(".Originals\\Ace.mp4", 5)
            && Clears($".Originals\\{Dated}.mp4", 5)
            && !Clears(".Originals\\Ace.mp4", -1)
            && !Clears(".Originals\\Ace.mp4", 16)
            && !Clears(".Originals\\Overwatch 2026-11-21 10-15-01.mp4", 5)
            && !Clears("Ace.mp4", 5)
            && InfoOf(record) is { } read
            && read.Original == Original
            && read.DeletedAt == deleted
            && InfoOf(older) is null
            && InfoOf(record[..InfoPathOffset]) is null
            && InfoOf([.. record[..InfoLengthOffset], .. BitConverter.GetBytes(9999), .. path])
                is { Original: Original }
            && RecycledPathOf(@"C:\$Recycle.Bin\S-1\$IABC123.mp4")
                == @"C:\$Recycle.Bin\S-1\$RABC123.mp4"
            && TitleOf(Original, null) == "Overwatch"
            && TitleOf(@"C:\Clips\Ceiling Shot.mp4", null) == "Ceiling Shot"
            && TitleOf(@"C:\Clips\Monitor 2 2026-11-21 10-15-00 (2).mp4", null) == "Monitor 2";
    }
}
