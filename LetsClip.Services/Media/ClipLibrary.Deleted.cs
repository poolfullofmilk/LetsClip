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
    // Windows Writes Version 2: Size, Deletion Time, Length, Path
    private const long InfoVersion = 2;
    private const int InfoTimeOffset = 16;
    private const int InfoLengthOffset = 24;
    private const int InfoPathOffset = 28;

    // Shell Events That Keep Explorer's Recycle Bin Current
    private const int ShellItemDeleted = 0x4;
    private const uint ShellPathFlag = 0x5;

    // Details Leave With Their Clip Within This
    private static readonly TimeSpan s_companionGap = TimeSpan.FromMinutes(1);

    // Stamps Land 18 To 30 ms After The Bin's Record
    private static readonly TimeSpan s_stampGap = TimeSpan.FromSeconds(2);

    static ClipLibrary()
    {
        Debug.Assert(RecycleBinSelfTestPasses());
        Debug.Assert(WaveSelfTestPasses());
        Debug.Assert(CloudSelfTestPasses());
    }

    public static bool RecycleClip(string path, bool waitWhileBusy = true)
    {
        // Its Details Follow, A Restore Returns Both
        var details = MetadataPathOf(path);
        var stored = ReadJson(details);
        var inCloud = stored?.CloudLink is not null;
        var reason = inCloud ? "Removed From PC" : "Deleted";
        var attempts = waitWhileBusy ? ReplaceAttempts : 1;
        if (!Recycle(path, reason, attempts))
        {
            return false;
        }

        // Before The Watcher Forgets Them, Cloud Cards Stay
        if (!inCloud && File.Exists(details))
        {
            _ = Recycle(details, reason, attempts);
        }

        RecycleExport(path, stored?.Export, reason, attempts);
        return true;
    }

    internal static void RecycleExport(
        string clip,
        string? export,
        string reason,
        int attempts = ReplaceAttempts
    )
    {
        // One Export A Clip By Its Name Alone, It Leaves With Its Clip Too
        var path = export is null
            ? null
            : Path.Combine(
                Path.GetDirectoryName(clip) ?? "",
                ExportsFolder,
                Path.GetFileName(export)
            );
        if (File.Exists(path))
        {
            _ = Recycle(path, reason, attempts);
        }
    }

    public static IReadOnlyList<DeletedClip> DeletedFrom(string folder)
    {
        // Clips Deleted From This Folder, Their Details Beside Them
        var recycled = RecycledFrom(folder, "$I*.mp4", "$I*.json");
        var clips = new List<DeletedClip>();
        foreach (var (info, original, deletedAt) in recycled)
        {
            if (
                original.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                && !Path.GetFileName(original).StartsWith(PartialPrefix, StringComparison.Ordinal)
                && Paths.AreSame(Path.GetDirectoryName(original), folder)
            )
            {
                var details = DetailsWith(recycled, info, original, deletedAt) is { } kept
                    ? ReadJson(RecycledPathOf(kept))
                    : null;
                clips.Add(
                    new DeletedClip(
                        info,
                        original,
                        deletedAt,
                        TitleOf(original, details),
                        RecordedAtOf(original, details, RecycledPathOf(info))
                    )
                );
            }
        }

        return [.. clips.OrderByDescending(clip => clip.DeletedAt)];
    }

    public static string Restore(DeletedClip clip)
    {
        // Back Where It Was, A Taken Name Gets A Number
        var recycled = RecycledFrom(Path.GetDirectoryName(clip.OriginalPath)!, "$I*.json");
        var details = DetailsWith(recycled, clip.InfoPath, clip.OriginalPath, clip.DeletedAt);
        var target = Unrecycle(clip.InfoPath, clip.OriginalPath);

        // Its Details Return With It
        if (details is not null)
        {
            Unrecycle(details, MetadataPathOf(target));
        }

        s_logger.Info($"Restored A Clip: Clip={Path.GetFileName(target)}, From=Recycle Bin");
        return target;
    }

    private static string Unrecycle(string info, string wanted)
    {
        // Details Come Back Hidden, Replacing A Stale Copy
        var folder = Directory.CreateDirectory(Path.GetDirectoryName(wanted)!);
        var details = folder.Name == DetailsFolder;
        if (details)
        {
            folder.Attributes |= FileAttributes.Hidden;
        }

        // A Clip Returns To Its Own Cloud Card, Never Another's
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

        // Explorer's Bin And Its Icon Show The Change
        SHChangeNotify(ShellItemDeleted, ShellPathFlag, recycled, 0);
        _ = SHUpdateRecycleBinIcon();
        return target;
    }

    private static List<(string Info, string Original, DateTimeOffset DeletedAt)> RecycledFrom(
        string folder,
        params string[] records
    )
    {
        // The Person's Own Bin On The Folder's Drive
        var found = new List<(string Info, string Original, DateTimeOffset DeletedAt)>();
        DirectoryInfo bin;
        try
        {
            var user = WindowsIdentity.GetCurrent().User?.Value;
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
            // An Unreadable Bin Lists What It Read So Far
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
            // One Unreadable Record Leaves Out One File
            return null;
        }
    }

    private static (string Original, DateTimeOffset DeletedAt)? InfoOf(byte[] bytes)
    {
        // A Recycled File's Record, Anything Else Reads As None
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
        // $IABC123.mp4 Holds The Record, $RABC123.mp4 The File
        return Path.Combine(Path.GetDirectoryName(info)!, "$R" + Path.GetFileName(info)[2..]);
    }

    private static string? DetailsWith(
        List<(string Info, string Original, DateTimeOffset DeletedAt)> recycled,
        string info,
        string original,
        DateTimeOffset deletedAt
    )
    {
        // Left With Its Clip, Or Later With Its Cloud Copy
        var details = MetadataPathOf(original);
        if (Nearest(recycled, details, deletedAt) is { } companion)
        {
            return companion.Info;
        }

        var clip = new FileInfo(RecycledPathOf(info));
        return recycled
            .Where(file => Paths.AreSame(file.Original, details))
            .Select(file => file.Info)
            .FirstOrDefault(file => Describes(ReadJson(RecycledPathOf(file)), clip));
    }

    private static (string Info, string Original, DateTimeOffset DeletedAt)? Nearest(
        List<(string Info, string Original, DateTimeOffset DeletedAt)> recycled,
        string original,
        DateTimeOffset deletedAt,
        TimeSpan? gap = null
    )
    {
        // The Companion That Left Closest To The Clip
        var within = gap ?? s_companionGap;
        return recycled
            .Where(file =>
                Paths.AreSame(file.Original, original)
                && (file.DeletedAt - deletedAt).Duration() <= within
            )
            .OrderBy(file => (file.DeletedAt - deletedAt).Duration())
            .Cast<(string, string, DateTimeOffset)?>()
            .FirstOrDefault();
    }

    public static string TitleOf(string clip, ClipMetadata? metadata)
    {
        // Its Given Name, Else Its Source, Else Its File
        var name = Path.GetFileNameWithoutExtension(clip);
        var (game, monitor) = ClipNames.SourceFrom(name);
        return metadata?.Title
            ?? (
                ClipNames.DateOf(name) is null
                    ? name
                    : ClipNames.SourceOf(metadata?.Game ?? game, metadata?.Monitor ?? monitor)
            );
    }

    internal static DateTimeOffset RecordedAtOf(string clip, ClipMetadata? metadata, string file)
    {
        // Its Details, Else Its Saved Name, Else Its Write Time
        return metadata?.RecordedAt
            ?? ClipNames.DateOf(Path.GetFileNameWithoutExtension(clip))
            ?? new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero);
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial void SHChangeNotify(int eventId, uint flags, string item, nint other);

    [LibraryImport("shell32.dll")]
    private static partial int SHUpdateRecycleBinIcon();

    private static bool RecycleBinSelfTestPasses()
    {
        // A Record Windows Wrote, Then Records To Refuse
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

        // Only An Export No Clip Could Own Is Swept
        HashSet<string> stems = [with(StringComparer.OrdinalIgnoreCase), "Kept", "Twin (2)"];
        HashSet<string> named = [with(StringComparer.OrdinalIgnoreCase), "Renamed Before.ogg"];
        return IsOrphanExport(@"C:\Clips\Exports\Gone.mp4", stems, named)
            && IsOrphanExport(@"C:\Clips\Exports\Gone (2).m4a", stems, named)
            && !IsOrphanExport(@"C:\Clips\Exports\kept.mp4", stems, named)
            && !IsOrphanExport(@"C:\Clips\Exports\Kept (3).ogg", stems, named)
            && !IsOrphanExport(@"C:\Clips\Exports\Twin (2).mp4", stems, named)
            && !IsOrphanExport(@"C:\Clips\Exports\Renamed Before.ogg", stems, named)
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
