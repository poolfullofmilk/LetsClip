using System.Diagnostics;

namespace LetsShared.Desktop.Interop;

public static class ProcessStarts
{
    public static ProcessStartInfo WithoutWebView(this ProcessStartInfo startInfo)
    {
        // This App's WebView2 Profile And Flags Never Reach Another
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
