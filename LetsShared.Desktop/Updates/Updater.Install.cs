using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using LetsShared.Desktop.Interop;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    public static bool CanInstall =>
        IsReleaseRun
        && (
            IsVersioned(Environment.ProcessPath, App.ExecutablePrefix)
            || string.Equals(
                Path.GetFileName(Environment.ProcessPath),
                Path.GetFileName(App.InstallPath),
                StringComparison.OrdinalIgnoreCase
            )
        );

    public static bool IsAfterUpdate =>
        Environment.GetCommandLineArgs().Contains(AfterUpdateArgument);

#if DEBUG
    private static bool IsReleaseRun => false;
#else
    private static bool IsReleaseRun => !App.IsSandboxed;
#endif

    private static string NewInstallPath => App.InstallPath + ".new";

    private static readonly List<FileStream> s_held = [];

    public static bool MoveToInstallFolder(string[] arguments)
    {
        var running = Environment.ProcessPath!;
        if (!CanInstall || Paths.AreSame(running, App.InstallPath))
        {
            return false;
        }

        if (!arguments.Contains(TrayArgument) && !arguments.Contains(AfterUpdateArgument))
        {
            SetupWindow.Ask(arguments);
            return true;
        }

        try
        {
            Install(running, arguments, []).Dispose();
            return true;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            s_logger.Warn(
                $"Failed To Move Into The Install Folder: Error={exception.GetType().Name}"
            );
            return false;
        }
    }

    internal static Process Install(string running, string[] arguments, string[] extra)
    {
        Directory.CreateDirectory(App.InstallDirectory);
        RememberInstallDirectory();
        ShareUnpacked();

        if (File.Exists(App.InstallPath))
        {
            return TakeOver(running, [.. arguments, .. extra]);
        }

        File.Copy(running, NewInstallPath, overwrite: true);
        File.Move(NewInstallPath, App.InstallPath);
        return StartProcess(
            App.InstallPath,
            [.. arguments, .. extra, InstalledFromArgument, running]
        );
    }

    private static void ShareUnpacked()
    {
        var unpacked = new DirectoryInfo(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
        );
        if (
            unpacked.Parent is not { } version
            || !IsUnpackedName(version.Name)
            || version.Parent is not { Name: ".net" } root
        )
        {
            return;
        }

        var shared = Path.Combine(root.FullName, App.Name, unpacked.Name);
        if (Directory.Exists(shared))
        {
            return;
        }

        var half = shared + ".new";
        try
        {
            foreach (var file in unpacked.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var link = Path.Combine(
                    half,
                    Path.GetRelativePath(unpacked.FullName, file.FullName)
                );
                Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                if (!File.Exists(link))
                {
                    File.CreateHardLink(link, file.FullName);
                }
            }

            Directory.Move(half, shared);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            s_logger.Warn($"Failed To Share The Unpacked Files: Error={exception.GetType().Name}");
        }
    }

    private static Process TakeOver(string running, string[] arguments)
    {
        var installed = VersionOf(App.InstallPath);
        if (installed >= App.Version)
        {
            return StartProcess(App.InstallPath, arguments);
        }

        using var exitSignal = OpenExitSignal();
        using var leaving = RunningInstall() ?? Process.GetCurrentProcess();
        File.Copy(running, NewInstallPath, overwrite: true);
        var aside = AsidePath(installed);
        File.Move(App.InstallPath, aside, overwrite: true);
        try
        {
            File.Move(NewInstallPath, App.InstallPath, overwrite: true);
            var started = StartProcess(
                App.InstallPath,
                [
                    AfterUpdateArgument,
                    leaving.Id.ToString(CultureInfo.InvariantCulture),
                    aside,
                    .. arguments,
                    InstalledFromArgument,
                    running,
                ]
            );
            SignalExit(exitSignal);
            return started;
        }
        catch
        {
            File.Move(aside, App.InstallPath, overwrite: true);
            throw;
        }
    }

    private static Process? RunningInstall()
    {
        var name = Path.GetFileNameWithoutExtension(App.InstallPath);
        Process? found = null;
        foreach (var process in Process.GetProcessesByName(name))
        {
            try
            {
                if (
                    found is null
                    && process.Id != Environment.ProcessId
                    && Paths.AreSame(process.MainModule?.FileName, App.InstallPath)
                )
                {
                    found = process;
                    continue;
                }
            }
            catch (Exception exception)
                when (exception is Win32Exception or InvalidOperationException) { }

            process.Dispose();
        }

        return found;
    }

    internal static Version VersionOf(string path)
    {
        return Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var version)
            ? version
            : new Version(0, 0);
    }

    private static string AsidePath(Version version)
    {
        return Path.Combine(
            App.InstallDirectory,
            $"{App.ExecutablePrefix}{ReleasedApp.TextOf(version)}.exe"
        );
    }

    private static EventWaitHandle? OpenExitSignal()
    {
        return EventWaitHandle.TryOpenExisting(App.ExitSignalName, out var signal) ? signal : null;
    }

    private static void SignalExit(EventWaitHandle? signal)
    {
        for (var copy = 0; signal is not null && copy < MostCopies; copy++)
        {
            signal.Set();
            if (signal.WaitOne(0))
            {
                break;
            }
        }
    }

    internal static Process StartProcess(string executablePath, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(executablePath) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Process.Start(start.WithoutWebView()) ?? throw new Win32Exception();
    }

    public static void ShowSetup(string[] arguments)
    {
        SetupWindow.ShowHandedOver(arguments);
    }

    public static void EndSetup()
    {
        SetupWindow.CloseHandedOver();
    }

    public static string? DownloadOf(string[] arguments)
    {
        var index = Array.IndexOf(arguments, InstalledFromArgument);
        return IsReleaseRun && index >= 0 && index + 1 < arguments.Length
            ? arguments[index + 1]
            : null;
    }

    public static void DeleteDownload(string download)
    {
        if (
            !IsVersioned(download, App.ExecutablePrefix)
            || Paths.AreSame(download, Environment.ProcessPath)
        )
        {
            return;
        }

        for (var attempt = 1; File.Exists(download); attempt++)
        {
            try
            {
                File.Delete(download);
                s_logger.Info($"Deleted A Download: File={Path.GetFileName(download)}");
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == DownloadDeleteAttempts)
                {
                    s_logger.Info(
                        $"Kept A Download: File={Path.GetFileName(download)}, Error={exception.GetType().Name}"
                    );
                    return;
                }

                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }
    }

    public static async Task<string> DownloadNewestAsync(
        ReleaseInfo release,
        IProgress<(long Received, long Total)>? progress
    )
    {
        if (await CheckAsync() is { } latest && latest.Version > release.Version)
        {
            release = latest;
        }

        return await Task.Run(() => DownloadAsync(release, progress));
    }

    public static void Launch(string executablePath, bool inTray = false)
    {
        var (child, _) = Replace(executablePath, inTray, []);
        child.Dispose();
    }

    public static async Task LaunchAsync(string executablePath, bool inTray = false)
    {
        var name = $"{App.Name}.Started.{Guid.NewGuid():N}";
        using var started = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var (child, putBack) = await Task.Run(() =>
            Replace(executablePath, inTray, [StartedArgument, name])
        );
        using (child)
        {
            var ended = child.WaitForExitAsync();
            await Task.WhenAny(ended, Task.Run(() => started.WaitOne(s_startWait)));

            if (child.HasExited && !started.WaitOne(0))
            {
                await Task.Run(putBack);
                throw new IOException("The New Version Ended At Once");
            }
        }
    }

    private static (Process Child, Action PutBack) Replace(
        string executablePath,
        bool inTray,
        string[] extra
    )
    {
        var previous = Environment.ProcessPath!;
        var target = executablePath;
        var swapped = false;
        if (
            Paths.AreSame(previous, App.InstallPath)
            && !Paths.AreSame(executablePath, App.InstallPath)
        )
        {
            var aside = AsidePath(App.Version);
            try
            {
                File.Move(previous, aside, overwrite: true);
                try
                {
                    File.Move(executablePath, App.InstallPath);
                }
                catch
                {
                    File.Move(aside, previous);
                    throw;
                }

                (previous, target, swapped) = (aside, App.InstallPath, true);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                s_logger.Warn(
                    $"Failed To Swap The Installed Exe: Error={exception.GetType().Name}"
                );
            }
        }

        s_logger.Info(
            $"Started An Update: File={Path.GetFileName(target)}, Tray={(inTray ? "Yes" : "No")}"
        );
        try
        {
            var child = StartProcess(
                target,
                [
                    AfterUpdateArgument,
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                    previous,
                    .. inTray ? [TrayArgument] : Array.Empty<string>(),
                    .. extra,
                ]
            );
            return (child, PutBack);
        }
        catch (Win32Exception)
        {
            PutBack();
            throw;
        }

        void PutBack()
        {
            if (!swapped)
            {
                return;
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(target))
                    {
                        File.Move(target, executablePath, overwrite: true);
                    }

                    File.Move(previous, target);
                    return;
                }
                catch (Exception exception)
                    when (exception is IOException or UnauthorizedAccessException)
                {
                    if (attempt == PutBackAttempts)
                    {
                        s_logger.Warn(
                            $"Failed To Put The Names Back: Error={exception.GetType().Name}"
                        );
                        return;
                    }

                    Thread.Sleep(TimeSpan.FromSeconds(1));
                }
            }
        }
    }

    public static string? WaitForPreviousVersion(string[] arguments)
    {
        var index = Array.IndexOf(arguments, AfterUpdateArgument);
        if (
            !IsReleaseRun
            || index < 0
            || index + 1 >= arguments.Length
            || !int.TryParse(arguments[index + 1], out var processId)
        )
        {
            return null;
        }

        var started = Array.IndexOf(arguments, StartedArgument);
        if (
            started >= 0
            && started + 1 < arguments.Length
            && EventWaitHandle.TryOpenExisting(arguments[started + 1], out var waiting)
        )
        {
            using (waiting)
            {
                waiting.Set();
            }
        }

        var previousPath = index + 2 < arguments.Length ? arguments[index + 2] : null;
        try
        {
            using var previous = Process.GetProcessById(processId);
            previousPath ??= previous.MainModule?.FileName;

            if (!previous.WaitForExit(App.PreviousExitWait))
            {
                return null;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or Win32Exception) { }

        return File.Exists(previousPath) && VersionOf(previousPath) < App.Version
            ? previousPath
            : null;
    }

    public static void DeleteOtherVersions()
    {
        if (!IsReleaseRun || !Paths.AreSame(Environment.ProcessPath, App.InstallPath))
        {
            return;
        }

        foreach (
            var older in Directory
                .EnumerateFiles(App.InstallDirectory, App.ExecutablePrefix + "*")
                .Append(NewInstallPath)
                .Where(File.Exists)
        )
        {
            try
            {
                File.Delete(older);
                s_logger.Info($"Deleted An Older Version: File={Path.GetFileName(older)}");
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                s_logger.Warn(
                    $"Failed To Delete An Older Version: File={Path.GetFileName(older)}, Error={exception.GetType().Name}"
                );
            }
        }
    }

    public static void HoldUnpackedFiles()
    {
        if (!IsReleaseRun)
        {
            return;
        }

        foreach (
            var file in Directory.EnumerateFiles(
                AppContext.BaseDirectory,
                "*",
                SearchOption.AllDirectories
            )
        )
        {
            try
            {
                s_held.Add(File.OpenRead(file));
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void DeleteOldUnpackedVersions()
    {
        var current = new DirectoryInfo(
            Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)
        );
        if (
            !IsReleaseRun
            || current.Parent is not { } version
            || !IsUnpackedName(version.Name)
            || version.Parent is not { Name: ".net" } root
        )
        {
            return;
        }

        var unpackedFolders = root.EnumerateDirectories()
            .Where(folder => IsUnpackedName(folder.Name))
            .SelectMany(folder => folder.EnumerateDirectories())
            .Where(unpacked => !Paths.AreSame(unpacked.FullName, current.FullName))
            .ToList();
        foreach (var unpacked in unpackedFolders)
        {
            DeleteUnpacked(unpacked);
        }
    }

    private static bool IsUnpackedName(string name)
    {
        return name.Equals(App.Name, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(App.ExecutablePrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void DeleteUnpacked(DirectoryInfo unpacked)
    {
        var version = unpacked.Parent!;
        try
        {
            if (!unpacked.Name.EndsWith("-old", StringComparison.Ordinal))
            {
                unpacked.MoveTo(unpacked.FullName + "-old");
            }

            unpacked.Delete(recursive: true);
            if (!version.EnumerateFileSystemInfos().Any())
            {
                version.Delete();
            }

            s_logger.Info($"Deleted An Unpacked Version: Version={version.Name}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            s_logger.Debug(
                $"Kept An Unpacked Version: Version={version.Name}, Error={exception.GetType().Name}"
            );
        }
    }

    private static bool IsVersioned(string? path, string prefix)
    {
        var name = Path.GetFileName(path) ?? "";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }
}
