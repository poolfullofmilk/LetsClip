using System.Security.Cryptography;
using System.Text;

namespace LetsClip.Data.Helpers;

public static class FilePaths
{
    public const int KeyLength = 32;

    public static string KeyOf(string path)
    {
        var normalized = Path.GetFullPath(path).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[
            ..KeyLength
        ];
    }
}
