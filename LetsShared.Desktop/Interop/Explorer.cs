using System.ComponentModel;
using System.Diagnostics;
using NLog;

namespace LetsShared.Desktop.Interop;

public static class Explorer
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly string s_explorer = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        "explorer.exe"
    );

    public static void Open(string target)
    {
        try
        {
            Process
                .Start(new ProcessStartInfo(s_explorer, $"\"{target}\"").WithoutWebView())
                ?.Dispose();
        }
        catch (Win32Exception exception)
        {
            s_logger.Warn($"Failed To Open Explorer: Error={exception.GetType().Name}");
        }
    }

    public static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Open(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            s_logger.Warn($"Failed To Open A Folder: Error={exception.GetType().Name}");
        }
    }
}
