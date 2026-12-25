using System.Reflection;

namespace LetsShared.Look;

public static class AppBuild
{
    public static string Version { get; } =
        Assembly
            .GetEntryAssembly()
            ?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? "";
}
