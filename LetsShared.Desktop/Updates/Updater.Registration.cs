using System.Runtime.InteropServices;
using LetsShared.Desktop.Interop;
using Microsoft.Win32;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    internal const string UninstallKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    private const int RestartNoPatch = 4;
    private const int RestartNoReboot = 8;

    private static bool Registers =>
        IsReleaseRun && (App.RunsInTray || Paths.AreSame(Environment.ProcessPath, App.InstallPath));

    private static string ShortcutPath
    {
        get
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            var apps = Path.Combine(programs, "01 Apps");
            return Path.Combine(Directory.Exists(apps) ? apps : programs, $"{App.Name}.lnk");
        }
    }

    private static string DesktopShortcutPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"{App.Name}.lnk"
        );

    public static bool IsStartupTurnedOff()
    {
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath);
        return Registers
            && approved?.GetValue(App.Name) is byte[] and [var mark, ..]
            && mark % 2 == 1;
    }

    private static void ForgetStartupTurnedOff()
    {
        using var approved = Registry.CurrentUser.CreateSubKey(ApprovedKeyPath);
        approved.DeleteValue(App.Name, throwOnMissingValue: false);
    }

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
                _ = RegisterApplicationRestart(
                    $"{AfterUpdateArgument} {Environment.ProcessId} \"{Environment.ProcessPath}\" {TrayArgument}",
                    RestartNoPatch | RestartNoReboot
                );

                using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                if (startsWithWindows)
                {
                    ForgetStartupTurnedOff();
                    runKey.SetValue(App.Name, $"\"{Environment.ProcessPath}\" {TrayArgument}");
                }
                else
                {
                    runKey.DeleteValue(App.Name, throwOnMissingValue: false);
                }
            }

            WriteShortcut(ShortcutPath);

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
            s_logger.Warn($"Failed To Register With Windows: Error={exception.GetType().Name}");
        }
    }

    private static void Unregister()
    {
        if (!IsReleaseRun)
        {
            return;
        }

        try
        {
            if (App.RunsInTray)
            {
                using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                runKey.DeleteValue(App.Name, throwOnMissingValue: false);
                ForgetStartupTurnedOff();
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
            s_logger.Warn($"Failed To Unregister From Windows: Error={exception.GetType().Name}");
        }
    }

    private static void RememberInstallDirectory()
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath + App.Name);
        key.SetValue("InstallLocation", App.InstallDirectory);
    }

    private static void WriteUninstallEntry()
    {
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
        var unpacked = new DirectoryInfo(AppContext.BaseDirectory);
        var bytes =
            new FileInfo(executable).Length
            + unpacked.EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
        return (int)Math.Min(int.MaxValue, bytes / 1024);
    }

    private static void WriteShortcut(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var shortcut = shell.CreateShortcut(path);
        shortcut.TargetPath = Environment.ProcessPath;
        shortcut.Description = App.Name;
        shortcut.Save();
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int RegisterApplicationRestart(string commandLine, int flags);
}
