using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace LetsClip.Data.Helpers;

public static class FilePaths
{
    public const int KeyLength = 32;

    static FilePaths()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static string ShownPath(string path)
    {
        // Relative To The Profile, Whole Only Outside It
        var profile =
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            + Path.DirectorySeparatorChar;
        return path.StartsWith(profile, StringComparison.OrdinalIgnoreCase)
            ? path[profile.Length..]
            : path;
    }

    public static string KeyOf(string path)
    {
        // One File Name Safe Key Per Path, Any Spelling
        var normalized = Path.GetFullPath(path).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[
            ..KeyLength
        ];
    }

    private static bool SelfTestPasses()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return ShownPath(Path.Combine(profile, "Videos", "LetsClip")) == @"Videos\LetsClip"
            && ShownPath(@"D:\Clips") == @"D:\Clips"
            && ShownPath(profile + @" Old\Clips") == profile + @" Old\Clips";
    }
}
