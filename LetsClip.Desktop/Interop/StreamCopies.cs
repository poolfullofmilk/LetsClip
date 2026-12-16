using System.Collections.Concurrent;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;

namespace LetsClip.Desktop.Interop;

// Cloud Clips Copied Here Side By Side: Some Networks Slow Each
// Connection, One Stream Played A 35 Mbps Clip At A Seventh Of Its Speed
public static class StreamCopies
{
    // The Newest Copies Stay Up To This, A Start Sweeps Them Within An Hour
    private const long KeptBytes = 1L << 30;

    private static readonly ConcurrentDictionary<string, Task<bool>> s_fetching = new(
        StringComparer.Ordinal
    );

    // Copies Known Without A Disk Read, So No Card's Render Touches It
    private static readonly ConcurrentDictionary<string, byte> s_copied = new(
        StringComparer.OrdinalIgnoreCase
    );

    // Once A Stream Stalled, This Network Fetches Each Opened Cloud Clip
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
        // A Stall Fetches, Unstalled Only Once Streams Proved Slow
        s_slow |= stalled;
        if (!s_slow || !CloudUpload.IsOurs(link))
        {
            return null;
        }

        var fetching = s_fetching.GetOrAdd(link, _ => Task.Run(() => CopyAsync(link)));
        try
        {
            return await fetching ? UrlOf(link) : null;
        }
        finally
        {
            s_fetching.TryRemove(new(link, fetching));
        }
    }

    private static async Task<bool> CopyAsync(string link)
    {
        var copy = PathOf(link);
        Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);

        // Timed Now, So The Sweep And The Budget Keep The Last Used
        if (File.Exists(copy))
        {
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow);
        }
        else if (await CloudUpload.DownloadAsync(link, copy, DateTime.UtcNow) is not null)
        {
            return false;
        }

        s_copied[Path.GetFileName(copy)] = 0;
        KeepNewest();
        return true;
    }

    public static void Clear()
    {
        // Disconnected, No Cloud Clip Stays On This PC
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
        // The One Just Used Stays, Even Alone Over The Budget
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
