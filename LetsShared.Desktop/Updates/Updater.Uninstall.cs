using System.ComponentModel;
using System.Diagnostics;
using LetsShared.Desktop.Interop;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    public static bool Uninstall(IReadOnlyList<string> folders, string? keptFolder = null)
    {
        // A Picked Folder Is Known Only Through The Entry Removed Below
        _ = App.InstallDirectory;

        // Every Running Copy Exits First, So Its Files Let Go
        SignalExit();
        if (CopyStillRunning() is { } running)
        {
            // A Live Copy Keeps Its Folders, Entry And Shortcuts
            s_logger.Warn(
                $"Refused To Uninstall: Running={running}, Waited={App.UninstallWait.TotalSeconds:0} s"
            );
            return false;
        }

        Unregister();

        // Rebuilt By Any Start, Never A Folder Holding What Stays
        foreach (var folder in folders.Where(folder => !Paths.IsInside(keptFolder, folder)))
        {
            DeleteFolder(folder);
        }

        DeleteOldUnpackedVersions();
        return true;
    }

    public static void DeleteInstallAfterExit(
        IReadOnlyList<string> folders,
        string? keptFolder = null
    )
    {
        // A Running Exe Cannot Delete Itself, Cmd Does It After
        if (!CanInstall)
        {
            return;
        }

        // The Install, Folders Once Let Go, This Exe's Unpacked Files
        List<string> removed = [App.InstallDirectory, .. folders];
        var unpacked = new DirectoryInfo(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
        ).Parent;
        if (unpacked is { Parent.Name: ".net" } && IsUnpackedName(unpacked.Name))
        {
            removed.Add(unpacked.FullName);
        }

        // Never A Folder Holding What Stays
        removed.RemoveAll(folder => Paths.IsInside(keptFolder, folder));
        var removals = string.Join(" & ", removed.Select(folder => $"rmdir /s /q \"{folder}\""));

        // Cmd Reads Its Line Raw, Ping Resolves In System32
        Process
            .Start(
                new ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    $"/c ping -n 4 127.0.0.1 > nul & {removals}"
                )
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Environment.SystemDirectory,
                }.WithoutWebView()
            )
            ?.Dispose();
    }

    private static string? CopyStillRunning()
    {
        // Debug And Sandboxed Runs Never Wait On The Installed Copy
        if (!IsReleaseRun)
        {
            return null;
        }

        // Every Other Copy, Any Version, Was Asked At Once
        var waited = Stopwatch.StartNew();
        string? running = null;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id != Environment.ProcessId && IsUnpackedName(process.ProcessName))
                {
                    try
                    {
                        var left = App.UninstallWait - waited.Elapsed;
                        if (!process.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero))
                        {
                            running ??= process.ProcessName;
                        }
                    }
                    catch (Exception exception)
                        when (exception is Win32Exception or InvalidOperationException)
                    {
                        // Gone Meanwhile, Or Another Account's Copy
                    }
                }
            }
        }

        // A Renamed Copy Still Holds The Exit Signal
        while (EventWaitHandle.TryOpenExisting(App.ExitSignalName, out var exitSignal))
        {
            exitSignal.Dispose();
            if (waited.Elapsed >= App.UninstallWait)
            {
                return running ?? App.Name;
            }

            Thread.Sleep(100);
        }

        return running;
    }

    private static void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A Locked Leftover Harms Nothing
        }
    }
}
