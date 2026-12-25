using System.Runtime;
using NLog;

namespace LetsShared.Desktop.Interop;

public static class PageRelease
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(5);

    public static async Task LetGoAsync(
        IAsyncDisposable page,
        IDisposable? browser,
        bool browserGone = false
    )
    {
        try
        {
            await page.DisposeAsync().AsTask().WaitAsync(browserGone ? TimeSpan.Zero : s_limit);
        }
        catch (TimeoutException)
        {
            browser?.Dispose();
            s_logger.Debug("Disposed WebView2 Directly: Reason=Host Was Still Waiting");
        }
        catch (Exception exception) when (browserGone)
        {
            s_logger.Debug($"Disposed A Dead Page: Error={exception.GetType().Name}");
        }
    }

    public static void GiveMemoryBack()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }
}
