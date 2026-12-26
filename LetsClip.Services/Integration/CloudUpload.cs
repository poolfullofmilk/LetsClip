using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml.Linq;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using NLog;

namespace LetsClip.Services.Integration;

public sealed record CloudBlob(
    string? Details,
    int Version,
    long Size = 0,
    DateTime WrittenUtc = default
)
{
    public bool IsLeft => Details is null && Version >= CloudUpload.PageVersion;
}

public static partial class CloudUpload
{
    public const string CopiedText = "Link copied and ready to paste anywhere";

    public const string AlreadyThere = "This clip is already in the cloud";

    private const double LongestSeconds = 300;
    private const double LimitMargin = 0.05;

    public const long LargestFile = 5000L << 20;

    public static bool Fits(double seconds, UserSettings settings)
    {
        return settings.CloudToken is not null && seconds <= LongestSeconds + LimitMargin;
    }

    public static string? LimitUnder(double seconds, UserSettings settings)
    {
        return settings.CloudToken is null || Fits(seconds, settings)
            ? null
            : Formatter.FormatDuration(LongestSeconds);
    }

    public static bool Takes(ClipInfo clip, UserSettings settings)
    {
        return !clip.SharesLink && Fits(clip.Duration, settings);
    }

    private const double PreviewMegabytes = 25;
    private const double PreviewMegabytesPerSecond = 1.5;

    public static double PreviewBytesOf(string file, double seconds)
    {
        return new FileInfo(file).Length > PreviewMegabytes * 1e6
            ? Math.Min(PreviewMegabytes, seconds * PreviewMegabytesPerSecond) * 1e6
            : 0;
    }

    private static readonly TimeSpan s_strayAge = TimeSpan.FromDays(1);
    private static readonly TimeSpan s_leftAge = TimeSpan.FromDays(30);

    private const string Unsaved = "The clip's details could not be saved this time";

    private const string PreviewSuffix = ".small.mp4";

    private const string PosterSuffix = ".jpg";

    private const string PartsSuffix = ".parts.mp4";

    private const string SignInAgain = "Connect to the cloud again in Settings";

    private const string Unreachable = "The cloud could not be reached this time";

    private const string Removed = "The clip was removed from the cloud";

    private const int RequestAttempts = 3;

    private const int UploadAttempts = 6;

    private const int DownloadParts = 32;

    private const string Refused = "The cloud refused so check the account in Settings";

    private const string StorageVersion = "2021-08-06";

    private const string DetailsName = "details";
    private const string VersionName = "version";

    public const int PageVersion = 5;

    private const string Tenant = "59163363-79db-4c9d-a5d8-7babebfec208";

    private const string ClientId = "93df7062-b955-4be3-8358-dc247b8f5e47";

    private const string Scope =
        "https://storage.azure.com/user_impersonation openid profile offline_access";

    private static readonly string? s_standIn = Environment.GetEnvironmentVariable(
        "LETSCLIP_CLOUD"
    );

    private static string Storage { get; } =
        s_standIn ?? "https://poolfullofmilk.blob.core.windows.net";

    public static string GalleryUrl => $"{Storage}/clips/gallery";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly JsonSerializerOptions s_json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static event Action<string, string?>? Renewed;

    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromSeconds(30) };

    private sealed record Tokens(
        string? AccessToken,
        string? RefreshToken,
        string? IdToken,
        string? Error,
        int ExpiresIn = 0,
        int[]? ErrorCodes = null
    );

    private sealed record KeptAccess(string Key, string Used, string Access, DateTime Until);

    private static KeptAccess? s_access;

    private static readonly SemaphoreSlim s_renewing = new(1, 1);

    private static readonly string[] s_signedOut =
    [
        "invalid_grant",
        "interaction_required",
        "login_required",
        "consent_required",
    ];

    private const int RequestLoop = 50196;

    private static readonly TimeSpan s_accessMargin = TimeSpan.FromMinutes(5);

    private static bool s_listFailed;

    private const string Lasting = "public, max-age=31536000, immutable";
    private const string Changing = "no-cache";

    private const string Card =
        $$"""{"version":"1.0","type":"video","provider_name":"{{AppInfo.DisplayName}}","provider_url":"{{AppInfo.RepositoryUrl}}"}""";

    private static readonly CancellationTokenSource s_downloadsEnd = new();
    private static int s_downloads;

    public static bool IsDownloading => Volatile.Read(ref s_downloads) > 0;

    static CloudUpload()
    {
        Debug.Assert(SelfTestPasses());
    }

    private static string LoginUrl { get; } =
        $"{s_standIn ?? "https://login.microsoftonline.com"}/{Tenant}/oauth2/v2.0";

    internal static string SignInPage(string query)
    {
        return $"{LoginUrl}/authorize?client_id={ClientId}&{query}"
            + $"&scope={Uri.EscapeDataString(Scope)}&prompt=select_account";
    }

    internal static async Task<(string Token, string Name)?> TradeAsync(
        KeyValuePair<string, string>[] form,
        CancellationToken cancel
    )
    {
        return await TokensAsync(form, cancel) is { RefreshToken: { } key } tokens
            ? (key, NameOf(tokens.IdToken))
            : null;
    }

    private static async Task<Tokens?> TokensAsync(
        KeyValuePair<string, string>[] form,
        CancellationToken cancel
    )
    {
        using var content = new FormUrlEncodedContent([
            .. form,
            new("client_id", ClientId),
            new("scope", Scope),
        ]);
        using var answer = await s_client.PostAsync($"{LoginUrl}/token", content, cancel);
        return await answer.Content.ReadFromJsonAsync<Tokens>(s_json, cancel);
    }

    private static async Task<string?> AccessAsync(string token, CancellationToken cancel)
    {
        await s_renewing.WaitAsync(cancel);
        try
        {
            if (
                s_access is { } kept
                && (kept.Key == token || kept.Used == token)
                && DateTime.UtcNow < kept.Until
            )
            {
                return kept.Access;
            }

            var tokens = await TokensAsync(
                [new("grant_type", "refresh_token"), new("refresh_token", token)],
                cancel
            );
            if (tokens is not { AccessToken: { } access })
            {
                var code = tokens?.ErrorCodes?.FirstOrDefault() ?? 0;
                s_logger.Warn(
                    $"Failed To Reach The Cloud: Reason={tokens?.Error ?? "No Key"}, Code={code}"
                );

                if (!s_signedOut.Contains(tokens?.Error) || code == RequestLoop)
                {
                    throw new HttpRequestException();
                }

                Renewed?.Invoke(token, null);
                return null;
            }

            if (tokens.RefreshToken is { } renewed)
            {
                Renewed?.Invoke(token, renewed);
            }

            s_access = new(
                tokens.RefreshToken ?? token,
                token,
                access,
                DateTime.UtcNow.AddSeconds(tokens.ExpiresIn) - s_accessMargin
            );
            return access;
        }
        finally
        {
            s_renewing.Release();
        }
    }

    private static string NameOf(string? idToken)
    {
        try
        {
            using var claims = JsonDocument.Parse(
                Base64Url.DecodeFromChars(idToken?.Split('.') is [_, var middle, ..] ? middle : "")
            );
            return
                claims.RootElement.TryGetProperty("name", out var name)
                && name.GetString() is { Length: > 0 } text
                ? text
                : "Signed In";
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return "Signed In";
        }
    }

    private static string ProblemOf(HttpStatusCode refused)
    {
        return refused switch
        {
            HttpStatusCode.Unauthorized => SignInAgain,
            HttpStatusCode.Forbidden => Refused,
            _ => Unreachable,
        };
    }

    private static HttpRequestMessage Request(HttpMethod method, string link, string access)
    {
        var request = new HttpRequestMessage(method, link);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Headers.Add("x-ms-version", StorageVersion);
        return request;
    }

    public static bool IsOurs(string link)
    {
        return link.StartsWith($"{Storage}/clips/", StringComparison.Ordinal);
    }

    private static string[] PartsOf(string link)
    {
        return
        [
            $"{link}.mp4",
            link + PreviewSuffix,
            link + PosterSuffix,
            link + PartsSuffix,
            .. ClipLibrary.SharedSuffixes.Select(suffix => link + suffix),
            link,
        ];
    }

    public static IReadOnlyList<string> StraysIn(Dictionary<string, CloudBlob> listed)
    {
        TimeSpan? AgeOf(string link) =>
            listed.GetValueOrDefault(link) switch
            {
                null => s_strayAge,
                { IsLeft: true } => s_leftAge,
                _ => null,
            };
        return
        [
            .. listed
                .Keys.Where(name => name.EndsWith(".mp4", StringComparison.Ordinal))
                .Select(name => name[..name.IndexOf('.', $"{Storage}/clips/".Length)])
                .Distinct()
                .Where(link =>
                    AgeOf(link) is { } age
                    && PartsOf(link)
                        .Select(part => listed.GetValueOrDefault(part)?.WrittenUtc)
                        .All(written =>
                            written is null
                            || (written > default(DateTime) && DateTime.UtcNow - written > age)
                        )
                ),
        ];
    }

    private static async Task<HttpStatusCode?> SteadyAsync(
        Func<Task<HttpStatusCode?>> ask,
        CancellationToken cancel,
        int attempts = RequestAttempts
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var answer = await ask();
                if (
                    attempt == attempts
                    || answer
                        is not (
                            >= HttpStatusCode.InternalServerError
                            or HttpStatusCode.TooManyRequests
                            or HttpStatusCode.RequestTimeout
                        )
                )
                {
                    return answer;
                }
            }
            catch (Exception exception)
                when (attempt < attempts
                    && !cancel.IsCancellationRequested
                    && NetworkTrouble.IsPassing(exception, cancel)
                ) { }

            await Task.Delay(TimeSpan.FromSeconds(1 << (attempt - 1)), cancel);
        }
    }

    private static async Task<HttpStatusCode?> PutAsync(
        string token,
        string link,
        Func<HttpContent> content,
        string type,
        string cache,
        CancellationToken cancel,
        bool packed = false,
        int? version = null,
        string? details = null
    )
    {
        return await SteadyAsync(
            async () =>
            {
                if (await AccessAsync(token, cancel) is not { } access)
                {
                    return HttpStatusCode.Unauthorized;
                }

                using var put = Request(HttpMethod.Put, link, access);
                using var body = content();
                put.Content = body;
                put.Headers.Add("x-ms-blob-type", "BlockBlob");
                put.Headers.Add("x-ms-blob-cache-control", cache);
                if (version is not null)
                {
                    put.Headers.Add($"x-ms-meta-{VersionName}", $"{version}");
                }

                if (details is not null)
                {
                    put.Headers.Add($"x-ms-meta-{DetailsName}", details);
                }

                if (packed)
                {
                    body.Headers.ContentEncoding.Add("br");
                }

                body.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
                using var stored = body is DiscordPost.Upload upload
                    ? await DiscordPost.SendAsync(put, upload, cancel)
                    : await s_client.SendAsync(put, cancel);
                return stored.IsSuccessStatusCode ? null : stored.StatusCode;
            },
            cancel,
            UploadAttempts
        );
    }

    private static bool SelfTestPasses()
    {
        var clip = $"{Storage}/clips/Q";
        CloudBlob Sent(double days, string? details = null, int version = 0) =>
            new(details, version, 1, DateTime.UtcNow.AddDays(-days));
        bool IsStray(double days, CloudBlob? page)
        {
            var sent = new Dictionary<string, CloudBlob> { [$"{clip}.mp4"] = Sent(days) };
            if (page is not null)
            {
                sent[clip] = page;
            }

            return StraysIn(sent) is [_];
        }

        Dictionary<string, CloudBlob> listed = [];
        var connected = new UserSettings { CloudToken = "token" };
        return IsStray(1.1, null)
            && !IsStray(0.9, null)
            && !IsStray(40, Sent(40, "e30=", PageVersion))
            && !IsStray(40, Sent(40, null, PageVersion - 1))
            && !IsStray(40, Sent(29, null, PageVersion))
            && IsStray(40, Sent(31, null, PageVersion))
            && NameOf("e30.eyJuYW1lIjoiUG9vbCJ9.c2ln") == "Pool"
            && Fits(300, connected)
            && !Fits(301, connected)
            && !Fits(20, new UserSettings())
            && LimitUnder(300, connected) is null
            && LimitUnder(301, connected) == "5m"
            && NameOf("broken") == "Signed In"
            && NameOf(null) == "Signed In"
            && ListedIn(
                XDocument.Parse(
                    "<EnumerationResults><Blobs><Blob><Name>Q</Name><Metadata><Details>e30=</Details></Metadata></Blob><Blob><Name>Q.mp4</Name><Properties><Last-Modified>Sat, 19 Dec 2026 12:00:00 GMT</Last-Modified><Content-Length>7</Content-Length></Properties></Blob><Blob><Name>gallery</Name><Metadata><version>2</version></Metadata></Blob></Blobs><NextMarker>2!8</NextMarker></EnumerationResults>"
                ),
                listed
            ) == "2!8"
            && listed[$"{Storage}/clips/Q"] == new CloudBlob("e30=", 0)
            && listed[$"{Storage}/clips/Q.mp4"]
                == new CloudBlob(null, 0, 7, new DateTime(2026, 12, 19, 12, 0, 0))
            && listed[GalleryUrl] == new CloudBlob(null, 2)
            && StampOf(new Version(2, 1, 55, 0)) == 2001055
            && StampOf(new Version(2, 2)) == 2002000
            && SiteSelfTestPasses()
            && ListedIn(XDocument.Parse("<EnumerationResults><Blobs /></EnumerationResults>"), [])
                == ""
            && ListedIn(XDocument.Parse("<Error><Code>AuthenticationFailed</Code></Error>"), [])
                is null;
    }
}
