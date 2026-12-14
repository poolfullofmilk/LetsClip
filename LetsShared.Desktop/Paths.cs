using System.Diagnostics;

namespace LetsShared.Desktop;

public static class Paths
{
    static Paths()
    {
        Debug.Assert(SelfTestPasses(), "Paths SelfTest Failed");
    }

    public static bool AreSame(string? first, string? second)
    {
        // Windows Paths Ignore Case, A Trailing Slash And Dots
        return NormalPath(first) is { } one
            && NormalPath(second) is { } other
            && string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsInside(string? path, string? folder)
    {
        // The Folder Or Anything Below, Never A Similar Sibling
        if (NormalPath(path) is not { } full || NormalPath(folder) is not { } root)
        {
            return false;
        }

        var prefix = Path.EndsInDirectorySeparator(root)
            ? root
            : root + Path.DirectorySeparatorChar;
        return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static string? NormalPath(string? path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path)
                ? null
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception exception)
            when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // A Path Windows Cannot Read Matches Nothing
            return null;
        }
    }

    private static bool SelfTestPasses()
    {
        return AreSame(@"C:\Programs\App\", @"c:\programs\APP")
            && AreSame(@"C:\Programs\..\Programs\App", @"C:\Programs\App")
            && !AreSame(@"C:\Programs\App", @"C:\Programs\App 2")
            && !AreSame(@"C:\Programs\App", null)
            && IsInside(@"C:\App\Clips", @"C:\App")
            && IsInside(@"C:\App", @"C:\App\")
            && !IsInside(@"C:\App Debug", @"C:\App")
            && IsInside(@"D:\Clips", @"D:\")
            && !IsInside(@"D:\Clips", null)
            && NormalPath(" ") is null;
    }
}
