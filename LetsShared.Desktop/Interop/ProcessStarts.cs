using System.Diagnostics;

namespace LetsShared.Desktop.Interop;

public static class ProcessStarts
{
    public static void DropWebViewVariables()
    {
#if !DEBUG
        foreach (var name in Environment.GetEnvironmentVariables().Keys.OfType<string>())
        {
            if (name.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase))
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
#endif
    }

    public static ProcessStartInfo WithoutWebView(this ProcessStartInfo startInfo)
    {
        foreach (
            var name in startInfo
                .Environment.Keys.Where(name =>
                    name.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)
                )
                .ToList()
        )
        {
            startInfo.Environment.Remove(name);
        }

        return startInfo;
    }
}
