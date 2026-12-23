using System.Collections.Concurrent;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;

namespace LetsClip.Desktop.Interop;

public static class StreamCopies
{
    private const long KeptBytes = 1L << 30;

    private static readonly ConcurrentDictionary<string, Task<string?>> s_fetching = new(
        StringComparer.Ordinal
    );

    private static readonly ConcurrentDictionary<string, byte> s_copied = new(
        StringComparer.OrdinalIgnoreCase
    );

    private static bool s_slow;

    public static bool IsFetching => !s_fetching.IsEmpty;

    public static string PathOf(string link)
    {
        return Path.Combine(AppInfo.ThumbnailsDirectory, $"cloud-{FilePaths.KeyOf(link)}.mp4");
    }

    public static string? UrlOf(string link)
    {
        return s_copied.ContainsKey(Path.GetFileName(PathOf(link)))
            ? DesktopShell.ThumbnailUrl(PathOf(link))
            : null;
    }

    public static async Task<string?> FetchAsync(string link, bool stalled)
    {
        s_slow |= stalled;
        return s_slow && CloudUpload.IsOurs(link) && await CopyAsync(link) is null
            ? UrlOf(link)
            : null;
    }

    public static async Task<string?> CopyAsync(string link)
    {
        var fetching = s_fetching.GetOrAdd(link, _ => Task.Run(() => DownloadAsync(link)));
        try
        {
            return await fetching;
        }
        finally
        {
            s_fetching.TryRemove(new(link, fetching));
        }
    }

    private static async Task<string?> DownloadAsync(string link)
    {
        var copy = PathOf(link);
        Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);

        if (File.Exists(copy))
        {
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
        }
        else if (await CloudUpload.DownloadAsync(link, copy, DateTime.UtcNow) is { } problem)
        {
            return problem;
        }

        s_copied[Path.GetFileName(copy)] = 0;
        KeepNewest();
        return null;
    }

    public static void Clear()
    {
        s_copied.Clear();
        if (Directory.Exists(AppInfo.ThumbnailsDirectory))
        {
            foreach (var copy in Directory.GetFiles(AppInfo.ThumbnailsDirectory, "cloud-*.mp4"))
            {
                ClipLibrary.TryDelete(copy);
            }
        }
    }

    private static void KeepNewest()
    {
        long kept = 0;
        foreach (
            var file in new DirectoryInfo(AppInfo.ThumbnailsDirectory)
                .EnumerateFiles("cloud-*.mp4")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Skip(1)
        )
        {
            kept += file.Length;
            if (kept > KeptBytes)
            {
                s_copied.TryRemove(file.Name, out _);
                ClipLibrary.TryDelete(file.FullName);
            }
        }
    }
}
