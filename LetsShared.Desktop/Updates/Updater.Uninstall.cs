using System.ComponentModel;
using System.Diagnostics;
using LetsShared.Desktop.Interop;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    public static bool Uninstall()
    {
        _ = App.InstallDirectory;

        string? running;
        try
        {
            using (var exitSignal = OpenExitSignal())
            {
                SignalExit(exitSignal);
            }

            running = CopyStillRunning();
        }
        catch (UnauthorizedAccessException)
        {
            running = App.Name;
        }

        if (running is not null)
        {
            s_logger.Warn(
                $"Refused To Uninstall: Running={running}, Waited={App.UninstallWait.TotalSeconds:0} s"
            );
            return false;
        }

        Unregister();
        DeleteOldUnpackedVersions();
        return true;
    }

    public static void DeleteInstallAfterExit(
        IReadOnlyList<string> folders,
        string? keptFolder = null
    )
    {
        if (!CanInstall)
        {
            return;
        }

        List<string> removed = [.. folders];
        var unpacked = new DirectoryInfo(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
        ).Parent;
        if (unpacked is { Parent.Name: ".net" } && IsUnpackedName(unpacked.Name))
        {
            removed.Add(unpacked.FullName);
        }

        removed.RemoveAll(folder => Paths.IsInside(keptFolder, folder));
        var versioned = Path.Combine(App.InstallDirectory, App.ExecutablePrefix);
        var removals = string.Join(
            " & ",
            [
                $"del /q \"{App.InstallPath}*\" \"{versioned}*\"",
                $"rmdir \"{App.InstallDirectory}\"",
                .. removed.Select(folder => $"rmdir /s /q \"{folder}\""),
            ]
        );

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
        if (!IsReleaseRun)
        {
            return null;
        }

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
                        when (exception is Win32Exception or InvalidOperationException) { }
                }
            }
        }

        while (OpenExitSignal() is { } exitSignal)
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
}
