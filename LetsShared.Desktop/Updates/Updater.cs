using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using NLog;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    public const string ShowSignal = "Show";
    public const string ExitSignal = "Exit";
    public const string UninstallArgument = "--uninstall";
    public const string TrayArgument = "--tray";
    private const string AfterUpdateArgument = "--after-update";
    private const string InstalledFromArgument = "--installed-from";

    private const string StartedArgument = "--started";
    private static readonly TimeSpan s_startWait = TimeSpan.FromMinutes(2);

    internal const string SetupArgument = "--setup";
    internal const string DesktopArgument = "--desktop";

    private const int DownloadDeleteAttempts = 10;
    private const int PutBackAttempts = 5;

    private const int MostCopies = 16;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly HttpClient s_checkClient = new(
        new HttpClientHandler { AllowAutoRedirect = false }
    )
    {
        Timeout = TimeSpan.FromSeconds(10),
    };
    private static readonly HttpClient s_downloadClient = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
    };
    private static readonly TimeSpan s_stallTimeout = TimeSpan.FromMinutes(1);

    private static readonly ConcurrentDictionary<string, bool> s_refusedTags = new();

    static Updater()
    {
        Debug.Assert(SelfTestPasses(), "Updater SelfTest Failed");
    }

    public static ReleasedApp App
    {
        get => field ?? throw new InvalidOperationException("Updater.Use Was Not Called");
        private set;
    }

    public static void Use(ReleasedApp app)
    {
        Debug.Assert(
            app.Name.Length > 0
                && app.Name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                && IsRepository(app.Repository)
                && IsKey(app.SigningKey),
            "Updater Got A Bad App"
        );
        App = app;
    }

    public static async Task<ReleaseInfo?> CheckAsync()
    {
        try
        {
            using var response = await s_checkClient.GetAsync(
                App.ReleasePage,
                HttpCompletionOption.ResponseHeadersRead
            );
            var location = response.Headers.Location?.ToString() ?? string.Empty;
            var tag = location[(location.LastIndexOf('/') + 1)..];
            if (VersionOfTag(tag) is { } latest)
            {
                s_logger.Debug($"Checked For Updates: Latest={tag}");
                return new ReleaseInfo(tag, latest);
            }

            s_logger.Info(
                $"Failed To Check For Updates: Status={(int)response.StatusCode}, Reason={(location.Length == 0 ? "No Release" : "Unreadable Tag")}"
            );
            return null;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException)
        {
            s_logger.Info($"Failed To Check For Updates: Error={exception.GetType().Name}");
            return null;
        }
    }

    public static async Task<IReadOnlyList<string>?> FindChangesAsync(string? seenCommit)
    {
        if (!CanInstall || App.Commit is not { Length: > 0 } commit || seenCommit == commit)
        {
            return null;
        }

        return await ChangesAsync(seenCommit ?? (IsAfterUpdate ? commit + "^" : null), commit);
    }

    private static async Task<IReadOnlyList<string>?> ChangesAsync(string? from, string to)
    {
        if (from is null || !IsCommit(from) || !IsCommit(to))
        {
            return [];
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.github.com/repos/{App.Repository}/compare/{from}...{to}"
            );
            request.Headers.UserAgent.ParseAdd(App.Name);
            using var response = await s_checkClient.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                var unknown = response.StatusCode == HttpStatusCode.NotFound;
                s_logger.Info(
                    $"Failed To Read What Changed: Status={(int)response.StatusCode}, Adopted={unknown}"
                );
                return unknown ? [] : null;
            }

            using var comparison = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return
            [
                .. comparison
                    .RootElement.GetProperty("commits")
                    .EnumerateArray()
                    .Reverse()
                    .Select(entry =>
                        entry
                            .GetProperty("commit")
                            .GetProperty("message")
                            .GetString()
                            ?.Split('\n')[0]
                            .Trim()
                    )
                    .OfType<string>()
                    .Where(title => title.Length > 0)
                    .Distinct(),
            ];
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or TaskCanceledException
                        or JsonException
                        or KeyNotFoundException
                        or InvalidOperationException
            )
        {
            s_logger.Info($"Failed To Read What Changed: Error={exception.GetType().Name}");
            return null;
        }
    }

    public static async Task<string> DownloadAsync(
        ReleaseInfo release,
        IProgress<(long Received, long Total)>? progress
    )
    {
        if (VersionOfTag(release.Tag) != release.Version || release.Version <= App.Version)
        {
            throw new InvalidDataException($"Not An Update: {release.Tag}");
        }

        if (s_refusedTags.ContainsKey(release.Tag))
        {
            throw new InvalidDataException($"Refused Before: {release.Tag}");
        }

        var started = Stopwatch.StartNew();
        var asset = $"{App.ExecutablePrefix}{release.Version}.exe";
        Directory.CreateDirectory(App.InstallDirectory);
        var targetPath = Path.Combine(App.InstallDirectory, asset);

        var partialPath = $"{targetPath}.{Guid.NewGuid():N}.download";
        var (expectedDigest, signature) = await ExpectedDetailsAsync(release.Tag, asset);

        using var stall = new CancellationTokenSource(s_stallTimeout);
        try
        {
            using var response = await s_downloadClient.GetAsync(
                $"{App.RepositoryUrl}/releases/download/{release.Tag}/{asset}",
                HttpCompletionOption.ResponseHeadersRead,
                stall.Token
            );
            response.EnsureSuccessStatusCode();
            await using (
                var file = new FileStream(
                    partialPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous
                )
            )
            {
                var total = response.Content.Headers.ContentLength ?? 0;
                await using var download = await response.Content.ReadAsStreamAsync(stall.Token);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await download.ReadAsync(buffer, stall.Token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                    stall.CancelAfter(s_stallTimeout);
                    received += read;
                    progress?.Report((received, total));
                }

                file.Flush(flushToDisk: true);
            }

            await using (var downloaded = File.OpenRead(partialPath))
            {
                var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(downloaded));
                if (digest != expectedDigest)
                {
                    throw new InvalidDataException($"Checksum Mismatch For {release.Tag}");
                }

                downloaded.Position = 0;
                if (!IsSigned(downloaded, signature, App.SigningKey))
                {
                    throw new InvalidDataException($"Bad Signature For {release.Tag}");
                }
            }

            if (!IsSameVersion(VersionOf(partialPath), release.Version))
            {
                throw new InvalidDataException($"Wrong Version Inside {release.Tag}");
            }

            File.Move(partialPath, targetPath, overwrite: true);
            s_logger.Info(
                FormattableString.Invariant(
                    $"Downloaded An Update: Version={release.Tag}, Took={started.Elapsed.TotalSeconds:0.0} s, File={asset}"
                )
            );
            return targetPath;
        }
        catch (Exception exception)
        {
            if (exception is InvalidDataException)
            {
                s_refusedTags.TryAdd(release.Tag, true);
            }

            TryDelete(partialPath);
            throw;
        }
    }

    private static async Task<(string Digest, string? Signature)> ExpectedDetailsAsync(
        string tag,
        string asset
    )
    {
        string? digest = null;
        string? signature = null;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"https://api.github.com/repos/{App.Repository}/releases/tags/{tag}"
            );
            request.Headers.UserAgent.ParseAdd(App.Name);
            using var response = await s_checkClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            signature = release.RootElement.TryGetProperty("body", out var body)
                ? body.GetString()?.Trim()
                : null;
            if (release.RootElement.TryGetProperty("assets", out var assets))
            {
                foreach (var listed in assets.EnumerateArray())
                {
                    if (
                        listed.TryGetProperty("name", out var name)
                        && name.GetString() == asset
                        && listed.TryGetProperty("digest", out var value)
                    )
                    {
                        digest = value.GetString();
                    }
                }
            }
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Unreadable Release Details For {tag}", exception);
        }

        const string prefix = "sha256:";
        return digest?.StartsWith(prefix, StringComparison.Ordinal) == true
            ? (digest[prefix.Length..].ToLowerInvariant(), signature)
            : throw new InvalidDataException($"Release {tag} Lists No Checksum");
    }

    private static bool IsSigned(Stream file, string? signature, string publicKey)
    {
        var bytes = new byte[128];
        using var key = KeyOf(publicKey);
        if (key is null || !Convert.TryFromBase64String(signature ?? "", bytes, out var length))
        {
            return false;
        }

        try
        {
            return key.VerifyData(
                file,
                bytes.AsSpan(0, length).ToArray(),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence
            );
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static ECDsa? KeyOf(string publicKey)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (key.KeySize == 256)
            {
                return key;
            }
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        { }

        key.Dispose();
        return null;
    }

    private static bool IsKey(string publicKey)
    {
        using var key = KeyOf(publicKey);
        return key is not null;
    }

    private static Version? VersionOfTag(string tag)
    {
        return
            tag.StartsWith('v')
            && Version.TryParse(tag[1..], out var version)
            && tag == "v" + version
            ? version
            : null;
    }

    private static bool IsSameVersion(Version file, Version tag)
    {
        return file.Major == tag.Major
            && file.Minor == tag.Minor
            && Math.Max(file.Build, 0) == Math.Max(tag.Build, 0)
            && Math.Max(file.Revision, 0) == Math.Max(tag.Revision, 0);
    }

    private static bool IsCommit(string text)
    {
        var hash = text.EndsWith('^') ? text[..^1] : text;
        return hash.Length is >= 7 and <= 40 && hash.All(char.IsAsciiHexDigit);
    }

    private static bool IsRepository(string repository)
    {
        return repository.Split('/') is [{ Length: > 0 } owner, { Length: > 0 } name]
            && (owner + name).All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'
            );
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }
    }

    private static bool SelfTestPasses()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKey = Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo());
        var signed = Convert.ToBase64String(
            signer.SignData(
                "Signed"u8,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence
            )
        );
        return IsSigned(new MemoryStream("Signed"u8.ToArray()), signed, publicKey)
            && !IsSigned(new MemoryStream("Signet"u8.ToArray()), signed, publicKey)
            && !IsSigned(new MemoryStream("Signed"u8.ToArray()), null, publicKey)
            && !IsSigned(new MemoryStream("Signed"u8.ToArray()), "not a signature", publicKey)
            && !IsSigned(new MemoryStream("Signed"u8.ToArray()), signed, "bm90IGEga2V5")
            && IsSameVersion(new Version(2, 0, 14, 0), new Version(2, 0, 14))
            && IsSameVersion(new Version(2, 1, 0, 0), new Version(2, 1))
            && !IsSameVersion(new Version(2, 0, 13, 0), new Version(2, 0, 14))
            && !IsSameVersion(new Version(2, 0, 14, 0), new Version(2, 1))
            && VersionOfTag("v2.1.20") == new Version(2, 1, 20)
            && VersionOfTag("v2.1") == new Version(2, 1)
            && VersionOfTag("2.1") is null
            && VersionOfTag("v2. 1") is null
            && VersionOfTag("v02.1") is null
            && VersionOfTag("v2.1.exe") is null
            && IsCommit("4812561")
            && IsCommit(new string('a', 40) + "^")
            && !IsCommit("master")
            && !IsCommit("481..61")
            && IsRepository("owner/App")
            && !IsRepository("owner/App/releases")
            && IsVersioned(@"C:\Downloads\App_v2.1.exe", "App_v")
            && !IsVersioned(@"C:\Programs\App\App.exe", "App_v")
            && !IsVersioned(@"C:\Programs\App\App_v2.1.exe.download", "App_v");
    }
}
