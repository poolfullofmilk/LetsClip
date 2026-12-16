using Microsoft.Win32;

namespace LetsShared.Desktop.Updates;

public sealed record ReleasedApp
{
    // Names The Exe, Its Folder, Shortcuts And Apps Entry
    public required string Name { get; init; }
    public required string Author { get; init; }

    // Owner And Name On GitHub, Whose Releases Carry The Exe
    public required string Repository { get; init; }

    // The Owner's Public Key, The Private Half Stays Off GitHub
    public required string SigningKey { get; init; }

    public required Version Version { get; init; }

    // Built From This Commit, GitHub Lists What Changed Since
    public string? Commit { get; init; }

    // Every Version Listens, Newer Installs And The Uninstall Set It
    public required string ExitSignalName { get; init; }

    // Tests Never Install, Update Or Register
    public bool IsSandboxed { get; init; }

    // Can Start With Windows And Comes Back In The Tray
    public bool RunsInTray { get; init; }

    // Waits For A Replaced Copy, Then For Copies At Uninstall
    public TimeSpan PreviousExitWait { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan UninstallWait { get; init; } = TimeSpan.FromSeconds(5);

    // Shown Like The Release Tags, v1.8 Or v2.1.20
    public string VersionText => "v" + Version.ToString(Version.Build > 0 ? 3 : 2);

    public string RepositoryUrl => $"https://github.com/{Repository}";

    // Redirects To The Newest Release, How Updates Are Found
    public string ReleasePage => $"{RepositoryUrl}/releases/latest";

    // Where It Was Installed, A Picked Folder Too, Else Under Programs
    public string InstallDirectory
    {
        get => field ??= InstalledDirectory() ?? DefaultInstallDirectory;
        internal set;
    }

    // One Exe Name For Every Version, Windows Keeps Its Settings
    public string InstallPath => Path.Combine(InstallDirectory, Name + ".exe");

    private string DefaultInstallDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            Name
        );

    private string? InstalledDirectory()
    {
        // Listed In Settings, Apps, Gone Once Uninstalled
        using var key = Registry.CurrentUser.OpenSubKey(Updater.UninstallKeyPath + Name);
        return
            key?.GetValue("InstallLocation") is string { Length: > 0 } folder
            && File.Exists(Path.Combine(folder, Name + ".exe"))
            ? folder
            : null;
    }

    // Releases, Downloads And Versions Set Aside Carry The Version
    internal string ExecutablePrefix => Name + "_v";
}
