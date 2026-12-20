using System.Diagnostics;

namespace LetsClip.Data.Helpers;

public static class Waiting
{
    public static async Task WhileAsync(Func<bool> isBusy, TimeSpan limit)
    {
        var waited = Stopwatch.StartNew();
        while (isBusy() && waited.Elapsed < limit)
        {
            await Task.Delay(100);
        }
    }

    public static async Task AtMostAsync(Task task, TimeSpan limit)
    {
        await task.WaitAsync(limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
