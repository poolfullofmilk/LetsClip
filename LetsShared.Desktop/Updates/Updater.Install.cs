using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using LetsShared.Desktop.Interop;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    // A Sandboxed, Debug Or Renamed Run Never Replaces An Exe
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

    // Started By The Version It Replaced, Which Updates Do
    public static bool IsAfterUpdate =>
        Environment.GetCommandLineArgs().Contains(AfterUpdateArgument);

    // Debug Builds And Tests Never Install, Update Or Register
#if DEBUG
    private static bool IsReleaseRun => false;
#else
    private static bool IsReleaseRun => !App.IsSandboxed;
#endif

    // Copied Whole First, A Cut Copy Never Takes The Name
    private static string NewInstallPath => App.InstallPath + ".new";

    public static bool MoveToInstallFolder(string[] arguments)
    {
        // Every Release Runs From The One Install Path
        var running = Environment.ProcessPath!;
        if (!CanInstall || Paths.AreSame(running, App.InstallPath))
        {
            return false;
        }

        // A Person Started It, So The Window Asks First
        if (!arguments.Contains(TrayArgument))
        {
            SetupWindow.Ask(arguments);
            return true;
        }

        try
        {
            // An Older Download Starts The Newer Install Instead
            if (File.Exists(App.InstallPath) && VersionOf(App.InstallPath) > App.Version)
            {
                StartProcess(App.InstallPath, arguments).Dispose();
                return true;
            }

            Install(running, arguments, []).Dispose();
            return true;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            // Unwritable Or Blocked, It Runs From Where It Is
            return false;
        }
    }

    internal static Process Install(string running, string[] arguments, string[] extra)
    {
        Directory.CreateDirectory(App.InstallDirectory);
        ShareUnpacked();

        // A Newer Download Takes Over From A Running Install
        if (RunningInstall() is { } occupant)
        {
            using (occupant)
            {
                return TakeOver(occupant, running, [.. arguments, .. extra]);
            }
        }

        File.Copy(running, NewInstallPath, overwrite: true);
        File.Move(NewInstallPath, App.InstallPath, overwrite: true);
        RememberInstallDirectory();
        return StartProcess(
            App.InstallPath,
            [.. arguments, InstalledFromArgument, running, .. extra]
        );
    }

    private static void ShareUnpacked()
    {
        // .NET Unpacks By Exe Name, The Installed One Again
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

        // Linked, Not Copied, And Named Only Once Whole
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
                if (!File.Exists(link) && !CreateHardLink(link, file.FullName, 0))
                {
                    throw new IOException();
                }
            }

            Directory.Move(half, shared);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It Unpacks Itself Instead, Only Slower
            s_logger.Warn($"Failed To Share The Unpacked Files: Error={exception.GetType().Name}");
        }
    }

    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateHardLinkW",
        StringMarshalling = StringMarshalling.Utf16
    )]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateHardLink(string link, string existing, nint security);

    private static Process TakeOver(Process occupant, string running, string[] arguments)
    {
        // The Same Or A Newer Install Shows Its Own Window
        var installed = VersionOf(App.InstallPath);
        if (installed >= App.Version)
        {
            return StartProcess(App.InstallPath, arguments);
        }

        // Copied Whole, Then The Running Install Is Set Aside
        File.Copy(running, NewInstallPath, overwrite: true);
        var aside = AsidePath(installed);
        File.Move(App.InstallPath, aside, overwrite: true);
        try
        {
            File.Move(NewInstallPath, App.InstallPath, overwrite: true);
        }
        catch
        {
            File.Move(aside, App.InstallPath, overwrite: true);
            throw;
        }

        SignalExit();
        return StartProcess(
            App.InstallPath,
            [
                .. arguments,
                AfterUpdateArgument,
                occupant.Id.ToString(CultureInfo.InvariantCulture),
                aside,
                InstalledFromArgument,
                running,
            ]
        );
    }

    private static Process? RunningInstall()
    {
        // Another Copy Running From The Install Path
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
                when (exception is Win32Exception or InvalidOperationException)
            {
                // Gone Or Elevated, Not Ours To Replace
            }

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
        // Named Like Its Release, So Every Cleanup Knows It
        return Path.Combine(
            App.InstallDirectory,
            $"{App.ExecutablePrefix}{version.ToString(version.Build > 0 ? 3 : 2)}.exe"
        );
    }

    private static void SignalExit()
    {
        // Every Running Copy Listens, Nothing Happens If None Runs
        if (!EventWaitHandle.TryOpenExisting(App.ExitSignalName, out var handle))
        {
            return;
        }

        using (handle)
        {
            // Auto Reset Wakes One Copy, A Set Nobody Took Returns
            for (var copy = 0; copy < MostCopies; copy++)
            {
                handle.Set();
                if (handle.WaitOne(0))
                {
                    break;
                }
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
        // Started From The Setup Window, Its Twin Shows Where It Stood
        SetupWindow.ShowHandedOver(arguments);
    }

    public static void EndSetup()
    {
        // The App's Own Window Shows, Or It Starts Without One
        SetupWindow.CloseHandedOver();
    }

    public static string? DownloadOf(string[] arguments)
    {
        // Set Only By The Copy That Just Installed This One
        var index = Array.IndexOf(arguments, InstalledFromArgument);
        return IsReleaseRun && index >= 0 && index + 1 < arguments.Length
            ? arguments[index + 1]
            : null;
    }

    public static void DeleteDownload(string download)
    {
        // Only A Versioned Exe, Never The One Running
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
                // Still Running Or Locked, In The End It Stays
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
        // A Release Found Earlier May Be Gone, The Newest Wins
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
        // The Running App Stays Up While The New One Unpacks
        var name = $"{App.Name}.Started.{Guid.NewGuid():N}";
        using var started = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var (child, putBack) = Replace(executablePath, inTray, [StartedArgument, name]);
        using (child)
        {
            var ended = child.WaitForExitAsync();
            await Task.WhenAny(ended, Task.Run(() => started.WaitOne(s_startWait)));

            // Ended Before It Ran, So This Version Stays
            if (child.HasExited && !started.WaitOne(0))
            {
                putBack();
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
        // The Installed Exe Steps Aside Until The New One Starts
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
                // The New Exe Takes The Name Once This One Exits
                s_logger.Warn(
                    $"Failed To Swap The Installed Exe: Error={exception.GetType().Name}"
                );
            }
        }

        // An Update While Hidden Stays In The Tray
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
            // Windows Refused The New Exe
            PutBack();
            throw;
        }

        void PutBack()
        {
            if (!swapped)
            {
                return;
            }

            try
            {
                File.Move(target, executablePath, overwrite: true);
                File.Move(previous, target);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                s_logger.Warn($"Failed To Put The Names Back: Error={exception.GetType().Name}");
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

        // Running At Last, So The Version Waiting For It Closes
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

        // Newer Versions Name Themselves, Older Ones Are Asked
        var previousPath = index + 2 < arguments.Length ? arguments[index + 2] : null;
        try
        {
            using var previous = Process.GetProcessById(processId);
            previousPath ??= previous.MainModule?.FileName;

            // Still Running After The Wait, Its Exe Stays
            if (!previous.WaitForExit(App.PreviousExitWait))
            {
                return null;
            }
        }
        catch (Exception exception) when (exception is ArgumentException or Win32Exception)
        {
            // Already Gone, Or It Would Not Say Where It Lives
        }

        return previousPath;
    }

    public static void DeleteOtherVersions()
    {
        // The Installed Exe Started Well, So Older Ones Go
        if (!IsReleaseRun || !Paths.AreSame(Environment.ProcessPath, App.InstallPath))
        {
            return;
        }

        // Older Versions, Downloads And Copies Cut Off Midway Alike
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
                // A Running Or Locked Old Exe Goes Next Time
                s_logger.Warn(
                    $"Failed To Delete An Older Version: File={Path.GetFileName(older)}, Error={exception.GetType().Name}"
                );
            }
        }
    }

    public static void DeleteOldUnpackedVersions()
    {
        // Each Version Unpacks Into %Temp%\.net, Never Removed By Windows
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
        // Named After The Exe, The App Or A Versioned Download
        return name.Equals(App.Name, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(App.ExecutablePrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static void DeleteUnpacked(DirectoryInfo unpacked)
    {
        var version = unpacked.Parent!;
        try
        {
            // Open Files Block A Rename, A Running Copy Stays Whole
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
            // In Use Or Locked, The Next Start Tries Again
            s_logger.Debug(
                $"Kept An Unpacked Version: Version={version.Name}, Error={exception.GetType().Name}"
            );
        }
    }

    private static bool IsVersioned(string? path, string prefix)
    {
        // A Download Or Version Set Aside, Never The Installed Exe
        var name = Path.GetFileName(path) ?? "";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }
}
