using System.Diagnostics;
using System.Globalization;
using LetsClip.Data.Helpers;
using NLog;

namespace LetsClip.Services.Capture;

public static class SegmentMemory
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    public static long Budget { get; } =
        Environment.GetEnvironmentVariable("LETSCLIP_MEMORY_MB") is { } megabytes
        && AppInfo.SandboxRoot is not null
            ? long.Parse(megabytes, CultureInfo.InvariantCulture) << 20
            : Math.Min(5L << 28, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 16);

    private static readonly Lock s_gate = new();
    private static readonly List<SegmentCache> s_caches = [];
    private static long s_held;
    private static long s_lastSpill;

    private static bool s_spillFailing;

    public static long Held => Interlocked.Read(ref s_held);

    internal static void Count(long bytes)
    {
        Interlocked.Add(ref s_held, bytes);
    }

    public static void Register(SegmentCache cache)
    {
        lock (s_gate)
        {
            s_caches.Add(cache);
        }
    }

    public static void Unregister(SegmentCache cache)
    {
        lock (s_gate)
        {
            s_caches.Remove(cache);
        }
    }

    public static bool SpilledLastMinute()
    {
        var last = Interlocked.Read(ref s_lastSpill);
        return last != 0 && Stopwatch.GetElapsedTime(last) < TimeSpan.FromMinutes(1);
    }

    public static void SpillOver()
    {
        if (Held <= Budget)
        {
            return;
        }

        lock (s_gate)
        {
            var oldest = s_caches
                .SelectMany(cache => cache.InMemory())
                .OrderBy(segment => segment.Arrived)
                .ToList();
            foreach (var segment in oldest)
            {
                if (Held <= Budget)
                {
                    break;
                }

                if (!SpilledLastMinute())
                {
                    s_logger.Info(
                        $"Began Moving Segments To Disk: Budget={Formatter.FormatSize(Budget)}"
                    );
                }

                Interlocked.Exchange(ref s_lastSpill, Stopwatch.GetTimestamp());
                try
                {
                    segment.Spill();
                    s_spillFailing = false;
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException)
                {
                    if (!s_spillFailing)
                    {
                        s_spillFailing = true;
                        s_logger.Warn(
                            $"Failed To Move A Segment To Disk: Error={exception.GetType().Name}"
                        );
                    }

                    return;
                }
            }
        }
    }
}
