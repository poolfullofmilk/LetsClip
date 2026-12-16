using System.Runtime.InteropServices;
using LetsShared.Desktop.Interop;
using Microsoft.Win32;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string UninstallKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    // Updates And Reboots Already Start It, Only Crashes And Hangs
    private const int RestartNoPatch = 4;
    private const int RestartNoReboot = 8;

    // A Background App Registers Wherever It Runs, Others Only Installed
    private static bool Registers =>
        IsReleaseRun && (App.RunsInTray || Paths.AreSame(Environment.ProcessPath, App.InstallPath));

    // The Owner's 01 Apps Folder Where It Exists, Else Programs
    private static string ShortcutPath
    {
        get
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            var apps = Path.Combine(programs, "01 Apps");
            return Path.Combine(Directory.Exists(apps) ? apps : programs, $"{App.Name}.lnk");
        }
    }

    // Named Without A Version, Made Only When The Install Asked
    private static string DesktopShortcutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"{App.Name}.lnk"
        );

    public static void Register(bool isInstall, bool startsWithWindows = false)
    {
        if (!Registers)
        {
            return;
        }

        try
        {
            if (App.RunsInTray)
            {
                // Windows Brings A Crashed Or Hung Copy Back, In Tray
                _ = RegisterApplicationRestart(
                    $"{AfterUpdateArgument} {Environment.ProcessId} \"{Environment.ProcessPath}\" {TrayArgument}",
                    RestartNoPatch | RestartNoReboot
                );

                // Rewritten Every Launch, It Points Where This Exe Runs
                using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                if (startsWithWindows)
                {
                    runKey.SetValue(App.Name, $"\"{Environment.ProcessPath}\" {TrayArgument}");
                }
                else
                {
                    runKey.DeleteValue(App.Name, throwOnMissingValue: false);
                }
            }

            WriteShortcut(ShortcutPath);

            // Ticked In The Setup Window, No Update Makes Another
            if (isInstall && Environment.GetCommandLineArgs().Contains(DesktopArgument))
            {
                WriteShortcut(DesktopShortcutPath);
            }

            WriteUninstallEntry();
            if (isInstall || IsAfterUpdate)
            {
                WindowIcon.Refresh();
            }
        }
        catch (Exception exception)
        {
            // A Locked Registry Never Stops The App
            s_logger.Warn($"Failed To Register With Windows: Error={exception.GetType().Name}");
        }
    }

    private static void Unregister()
    {
        if (!IsReleaseRun)
        {
            return;
        }

        // Every Trace Windows Keeps, What The App Saved Stays
        try
        {
            if (App.RunsInTray)
            {
                using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                runKey.DeleteValue(App.Name, throwOnMissingValue: false);
            }

            Registry.CurrentUser.DeleteSubKeyTree(
                UninstallKeyPath + App.Name,
                throwOnMissingSubKey: false
            );
            File.Delete(ShortcutPath);
            File.Delete(DesktopShortcutPath);
        }
        catch (Exception exception)
        {
            // Whatever Stays Is Harmless Without The Exe, Uninstall Goes On
            s_logger.Warn($"Failed To Unregister From Windows: Error={exception.GetType().Name}");
        }
    }

    private static void RememberInstallDirectory()
    {
        // A Picked Folder Is Where The New Copy Finds Itself Installed
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath + App.Name);
        key.SetValue("InstallLocation", App.InstallDirectory);
    }

    private static void WriteUninstallEntry()
    {
        // Listed In Settings, Apps, With Its Size And Uninstall
        var executable = Environment.ProcessPath!;
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath + App.Name);
        key.SetValue("DisplayName", App.Name);
        key.SetValue("DisplayVersion", App.VersionText.TrimStart('v'));
        key.SetValue("Publisher", App.Author);
        key.SetValue("DisplayIcon", executable);
        key.SetValue("InstallLocation", Path.GetDirectoryName(executable)!);
        key.SetValue("UninstallString", $"\"{executable}\" {UninstallArgument}");
        key.SetValue("URLInfoAbout", App.RepositoryUrl);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", SizeInKilobytes(executable), RegistryValueKind.DWord);
    }

    private static int SizeInKilobytes(string executable)
    {
        // The Exe And What It Unpacked, Both Are On Disk
        var unpacked = new DirectoryInfo(AppContext.BaseDirectory);
        var bytes =
            new FileInfo(executable).Length
            + unpacked.EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        return (int)Math.Min(int.MaxValue, bytes / 1024);
    }

    private static void WriteShortcut(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // WScript Shell Writes Shortcuts Without A Package
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = Environment.ProcessPath;
        shortcut.Description = App.Name;
        shortcut.Save();
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string commandLine, int flags);
}
