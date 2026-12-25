using System.Reflection;
using Microsoft.Win32;

namespace LetsShared.Desktop.Updates;

public sealed record ReleasedApp
{
    public required string Name { get; init; }
    public required string Author { get; init; }

    public required string Repository { get; init; }

    public required string SigningKey { get; init; }

    public required Version Version { get; init; }

    public string? Commit { get; } =
        Assembly
            .GetEntryAssembly()
            ?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "Commit")
            ?.Value;

    public required string ShowSignalName { get; init; }
    public required string ExitSignalName { get; init; }

    public bool IsSandboxed { get; init; }

    public bool RunsInTray { get; init; }

    public TimeSpan PreviousExitWait { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan UninstallWait { get; init; } = TimeSpan.FromSeconds(5);

    public string VersionText => "v" + TextOf(Version);

    public string RepositoryUrl => $"https://github.com/{Repository}";

    public string ReleasePage => $"{RepositoryUrl}/releases/latest";

    public string InstallDirectory
    {
        get => field ??= InstalledDirectory() ?? DefaultInstallDirectory;
        internal set;
    }

    public string InstallPath => Path.Combine(InstallDirectory, Name + ".exe");

    private string DefaultInstallDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            Name
        );

    private string? InstalledDirectory()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Updater.UninstallKeyPath + Name);
        return
            key?.GetValue("InstallLocation") is string { Length: > 0 } folder
            && File.Exists(Path.Combine(folder, Name + ".exe"))
            ? folder
            : null;
    }

    internal string ExecutablePrefix => Name + "_v";

    internal static string TextOf(Version version)
    {
        return version.ToString(version.Build < 0 ? 2 : 3);
    }
}
