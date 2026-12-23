using System.Reflection;

namespace LetsClip.Data.Helpers;

public static class AppInfo
{
    public const string DisplayName = "LetsClip";
    public const string Author = "Poolfullofmilk";

    public const string RepositoryUrl = "https://github.com/poolfullofmilk/LetsClip";

    public static Version Version { get; } =
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);

    public static string? Commit { get; } =
        Assembly
            .GetEntryAssembly()
            ?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "Commit")
            ?.Value
            is { Length: > 0 } commit
            ? commit
            : null;

    public static string VersionText { get; } = "v" + Version.ToString(3);

    public static string WindowsText { get; } =
        $"Windows 11 Build {Environment.OSVersion.Version.Build}";

#if DEBUG
    private const string FolderName = "LetsClip Debug";
#else
    private const string FolderName = "LetsClip";
#endif

    public static readonly string? SandboxRoot = Environment.GetEnvironmentVariable("LETSCLIP_ROOT")
        is { Length: > 0 } root
        ? Path.GetFullPath(root)
        : null;

    public static readonly string DataDirectory = Path.Combine(
        BaseOf(Environment.SpecialFolder.ApplicationData, "AppData"),
        FolderName
    );

    public static readonly string WebViewDirectory = Path.Combine(DataDirectory, "WebView2");

    public static readonly string LocalDirectory = Path.Combine(
        BaseOf(Environment.SpecialFolder.LocalApplicationData, "LocalAppData"),
        FolderName
    );

    public static readonly string CacheDirectory = Path.Combine(LocalDirectory, "Cache");

    public static readonly string ThumbnailsDirectory = Path.Combine(LocalDirectory, "Thumbnails");

    public static readonly string LogsDirectory = Path.Combine(LocalDirectory, "Logs");

    public static readonly string DefaultClipsDirectory = Path.Combine(
        BaseOf(Environment.SpecialFolder.MyVideos, "Videos"),
        FolderName
    );

    public static string SignalName(string signal)
    {
        return SandboxRoot is { } sandbox
            ? $"{FolderName}.{FilePaths.KeyOf(sandbox)}.{signal}"
            : $"{FolderName}.{signal}";
    }

    private static string BaseOf(Environment.SpecialFolder folder, string sandboxName)
    {
        return SandboxRoot is { } sandbox
            ? Path.Combine(sandbox, sandboxName)
            : Environment.GetFolderPath(folder);
    }
}
