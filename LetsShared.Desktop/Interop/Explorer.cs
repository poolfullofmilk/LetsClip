using System.ComponentModel;
using System.Diagnostics;
using NLog;

namespace LetsShared.Desktop.Interop;

public static class Explorer
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // Windows' Own, Never One Planted Beside The Exe
    private static readonly string s_explorer = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "explorer.exe"
    );

    public static void Open(string target)
    {
        // A File Or Folder In Its Default App, Through Explorer
        try
        {
            var start = new ProcessStartInfo(s_explorer, $"\"{target}\"");

            // What It Opens Never Inherits This App's WebView2 Profile
            foreach (
                var name in start
                    .Environment.Keys.Where(key =>
                        key.StartsWith("WEBVIEW2_", StringComparison.OrdinalIgnoreCase)
                    )
                    .ToList()
            )
            {
                start.Environment.Remove(name);
            }

            Process.Start(start)?.Dispose();
        }
        catch (Win32Exception exception)
        {
            // A Failed Shell Launch Never Fails What Asked
            s_logger.Warn($"Failed To Open Explorer {exception.GetType().Name}");
        }
    }

    public static void OpenFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        Open(folder);
    }
}
