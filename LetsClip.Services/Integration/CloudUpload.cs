using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using System.Xml;
using System.Xml.Linq;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;
using NLog;

namespace LetsClip.Services.Integration;

public sealed record CloudPage(
    string Title,
    string? Poster,
    int Width,
    int Height,
    DateTimeOffset Recorded,
    string? Preview = null
);

public sealed record CloudBlob(string? Details, int Version);

public static class CloudUpload
{
    public const double LongestSeconds = 30;

    public const string TooLong = "Cloud takes clips up to 30s";

    public const string CopiedText = "Link copied, paste it anywhere with Ctrl+V";

    public const string AlreadyThere = "This clip is in the cloud already, Copy Link shares it";

    public const string ReplacesText =
        "The cloud copy is replaced, links already shared stop working";

    public static bool Fits(double seconds)
    {
        // A Frame Over Still Counts As 30 Seconds
        return seconds <= LongestSeconds + 0.05;
    }

    public static bool Takes(ClipInfo clip)
    {
        // Short Enough, And Not There As It Is Now
        return !clip.SharesLink && Fits(clip.Duration);
    }

    // Discord Draws No Card For A Slow, Big Video
    public const double PreviewMegabytes = 25;

    private const string PreviewSuffix = ".small.mp4";

    private const string SignInAgain = "Sign in to the cloud again in Settings";

    private const string Unreachable = "The cloud could not be reached, try again";

    // Connections A Download Runs At Once
    private const int DownloadParts = 16;

    private const string Refused = "The cloud refused, check the account in Settings";

    // The Storage Answers In This Version's Words
    private const string StorageVersion = "2021-08-06";

    // Metadata Names For A Clip's Details And A Page's Version
    private const string DetailsName = "details";
    private const string VersionName = "version";

    // The Phone Gallery's Page, Raised Whenever It Changes
    private const int GalleryVersion = 3;

    // A Clip's Page, Older Ones Written Again By A Sync
    public const int PageVersion = 2;

    // The Owner's Tenant And The LetsClip App Registered In It
    private const string Tenant = "59163363-79db-4c9d-a5d8-7babebfec208";

    private const string ClientId = "93df7062-b955-4be3-8358-dc247b8f5e47";

    private const string Scope =
        "https://storage.azure.com/user_impersonation openid profile offline_access";

    // Ponytail: LETSCLIP_CLOUD Points Both At A Test Stand In
    private static readonly string? s_standIn = Environment.GetEnvironmentVariable(
        "LETSCLIP_CLOUD"
    );

    private static readonly string s_login = s_standIn ?? "https://login.microsoftonline.com";

    // Every Clip's Address Starts With This
    private static string Storage { get; } =
        s_standIn ?? "https://poolfullofmilk.blob.core.windows.net";

    public static string GalleryUrl => $"{Storage}/clips/gallery";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly JsonSerializerOptions s_json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    // The One Sign In Waiting, And The Page It Opened
    public static Task<(string Token, string Name)?>? SigningIn
    {
        get => field is { IsCompleted: false } running ? running : null;
        private set;
    }

    private static string? s_signInPage;

    public static bool IsSigningIn => SigningIn is not null;

    // A Used Key Returns Renewed, Or Null Once Refused
    public static event Action<string, string?>? Renewed;

    // Small Requests And Headers, Clips Stream Outside This Limit
    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly TimeSpan s_signInTime = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_requestTime = TimeSpan.FromSeconds(2);

    // How Long The Port Still Answers Once Signing In Ended
    private static readonly TimeSpan s_linger = TimeSpan.FromMinutes(5);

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

    // One Renewal At A Time, The Rest Share Its Key
    private static readonly SemaphoreSlim s_renewing = new(1, 1);

    // Many Renewals In A Row, Not A Sign Out
    private const int RequestLoop = 50196;

    private static readonly TimeSpan s_accessMargin = TimeSpan.FromMinutes(5);

    // A Listing That Failed Is Logged Once Until One Works
    private static bool s_listFailed;

    // A Picture The Cloud Lacks Is Not Asked Again
    private static readonly ConcurrentDictionary<string, byte> s_missing = new();

    // Clips And Pictures Never Change Under Their Name, Pages Do
    private const string Lasting = "public, max-age=31536000, immutable";
    private const string Changing = "no-cache";

    static CloudUpload()
    {
        Debug.Assert(SelfTestPasses());
    }

    private static string TokenUrl => $"{s_login}/{Tenant}/oauth2/v2.0/token";

    public static Task<(string Token, string Name)?> SignInAsync(Action<string> open)
    {
        // Every Tab Of This Sign In Reaches One Port
        var signIn = SignInOnceAsync(open);
        SigningIn = signIn;
        return signIn;
    }

    public static void OpenSignInAgain(Action<string> open)
    {
        if (IsSigningIn && s_signInPage is { } page)
        {
            open(page);
        }
    }

    private static async Task<(string Token, string Name)?> SignInOnceAsync(Action<string> open)
    {
        // Microsoft Signs In, Then Hands This Port A Code
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(
            SHA256.HashData(Encoding.ASCII.GetBytes(verifier))
        );
        var microsoft =
            $"{s_login}/{Tenant}/oauth2/v2.0/authorize?client_id={ClientId}&response_type=code"
            + $"&redirect_uri={Uri.EscapeDataString(redirect)}&scope={Uri.EscapeDataString(Scope)}"
            + $"&state={state}&code_challenge={challenge}&code_challenge_method=S256"
            + "&prompt=select_account";

        // Explorer Cuts Links At 260 Characters, This Port Forwards
        s_signInPage = $"{redirect}/";
        open(s_signInPage);
        using var waiting = new CancellationTokenSource(s_signInTime);
        string? ended = null;
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(waiting.Token);
                await using var stream = client.GetStream();
                if (await RequestLineAsync(stream, waiting.Token) is not { } line)
                {
                    continue;
                }

                if (line.StartsWith("GET / ", StringComparison.Ordinal))
                {
                    await AnswerAsync(stream, "Opening Microsoft", waiting.Token, microsoft);
                    continue;
                }

                var query = QueryOf(line);
                if (query?["state"] != state)
                {
                    await AnswerAsync(stream, "Nothing to do here", waiting.Token);
                    continue;
                }

                if (query["error"] is { } error)
                {
                    // Microsoft Refused, Said At Once Rather Than In 5 Minutes
                    var reason = query["error_description"]?.Split('\n')[0].Trim() ?? error;
                    ended = $"Signing in failed: {reason}";
                    await AnswerAsync(stream, ended, waiting.Token);
                    s_logger.Warn($"Failed To Sign In To The Cloud: Reason={error}");
                    return null;
                }

                var signedIn = query["code"] is { Length: > 0 } code
                    ? await TradeAsync(code, redirect, verifier, waiting.Token)
                    : null;
                ended = signedIn is null
                    ? "Signing in did not finish, try again in LetsClip"
                    : "LetsClip is signed in, you can close this tab";
                await AnswerAsync(stream, ended, waiting.Token);
                s_logger.Info(
                    signedIn is null
                        ? "Failed To Sign In To The Cloud: Reason=No Key"
                        : "Signed In To The Cloud"
                );
                return signedIn;
            }
        }
        catch (OperationCanceledException)
        {
            s_logger.Info("Failed To Sign In To The Cloud: Reason=Nobody Finished In 5 Minutes");
            return null;
        }
        finally
        {
            // A Retry Or Reload Of The Tab Reads The Same
            if (ended is null)
            {
                listener.Dispose();
            }
            else
            {
                _ = AnswerLateAsync(listener, ended);
            }
        }
    }

    private static async Task AnswerLateAsync(TcpListener listener, string text)
    {
        // Edge Resends On A Spare Socket After The Answer
        using var lingering = new CancellationTokenSource(s_linger);
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(lingering.Token);
                await using var stream = client.GetStream();
                if (await RequestLineAsync(stream, lingering.Token) is not null)
                {
                    await AnswerAsync(stream, text, lingering.Token);
                }
            }
        }
        catch (Exception exception)
            when (exception is OperationCanceledException or IOException or SocketException)
        {
            // Long Enough For A Retry Or Reload, Then Closed
        }
        finally
        {
            listener.Dispose();
        }
    }

    private static async Task<(string Token, string Name)?> TradeAsync(
        string code,
        string redirect,
        string verifier,
        CancellationToken cancel
    )
    {
        // The Code Becomes A Lasting Key And The Account's Name
        try
        {
            var tokens = await TokensAsync(
                [
                    new("grant_type", "authorization_code"),
                    new("code", code),
                    new("redirect_uri", redirect),
                    new("code_verifier", verifier),
                ],
                cancel
            );
            return tokens is { RefreshToken: { } key } ? (key, NameOf(tokens.IdToken)) : null;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException
                || (exception is TaskCanceledException && !cancel.IsCancellationRequested)
            )
        {
            s_logger.Warn($"Failed To Sign In To The Cloud: Error={exception.GetType().Name}");
            return null;
        }
    }

    private static async Task<Tokens?> TokensAsync(
        KeyValuePair<string, string>[] form,
        CancellationToken cancel
    )
    {
        // Microsoft Answers A Refused Key With JSON Too
        using var content = new FormUrlEncodedContent([
            .. form,
            new("client_id", ClientId),
            new("scope", Scope),
        ]);
        using var answer = await s_client.PostAsync(TokenUrl, content, cancel);
        return await answer.Content.ReadFromJsonAsync<Tokens>(s_json, cancel);
    }

    public static async Task<(string? Link, string? Problem)> UploadAsync(
        string token,
        string file,
        CloudPage page,
        IReadOnlyList<(string Suffix, string File)> pictures,
        Action<double> sent,
        CancellationToken cancel
    )
    {
        // Clip, Pictures, Card, Then Page, Under A Name Nobody Guesses
        var size = Formatter.FormatSize(new FileInfo(file).Length);
        string? stranded = null;
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return (null, SignInAgain);
            }

            var link =
                $"{Storage}/clips/{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12))}";
            var poster = page.Poster is null ? null : $"{link}.jpg";
            var status = await PutAsync(
                access,
                $"{link}.mp4",
                new DiscordPost.Upload(file, sent),
                "video/mp4",
                Lasting,
                cancel
            );

            // Stored From Here, Removed Again Unless Its Page Lands
            if (status is null)
            {
                stranded = link;
            }

            if (page.Preview is { } preview)
            {
                status ??= await PutAsync(
                    access,
                    link + PreviewSuffix,
                    new DiscordPost.Upload(preview, _ => { }),
                    "video/mp4",
                    Lasting,
                    cancel
                );
            }

            if (page.Poster is { } still)
            {
                status ??= await PutAsync(
                    access,
                    $"{link}.jpg",
                    new StreamContent(File.OpenRead(still)),
                    "image/jpeg",
                    Lasting,
                    cancel
                );
            }

            foreach (var (suffix, picture) in pictures)
            {
                status ??= await PutPictureAsync(access, link, suffix, picture, cancel);
            }

            status ??= await PutAsync(
                access,
                $"{link}.json",
                new StringContent(Card()),
                "application/json; charset=utf-8",
                Changing,
                cancel
            );
            status ??= await PutAsync(
                access,
                link,
                new StringContent(PageOf(page, link, poster, page.Preview is not null)),
                "text/html; charset=utf-8",
                Changing,
                cancel,
                PageVersion
            );

            if (status is { } refused)
            {
                s_logger.Warn(
                    $"Failed To Upload A Clip To The Cloud: Clip={Path.GetFileName(file)}, Status={(int)refused}"
                );
                return (null, ProblemOf(refused));
            }

            s_logger.Info(
                $"Uploaded A Clip To The Cloud: Clip={Path.GetFileName(file)}, Size={size}"
            );
            stranded = null;
            return (link, null);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException or JsonException
                || (exception is TaskCanceledException && !cancel.IsCancellationRequested)
            )
        {
            s_logger.Warn(
                $"Failed To Upload A Clip To The Cloud: Clip={Path.GetFileName(file)}, Error={exception.GetType().Name}"
            );
            return (null, Unreachable);
        }
        finally
        {
            // Refused, Failed Or Cancelled After The Clip Was Stored
            if (stranded is not null)
            {
                _ = RemoveAsync(token, stranded);
            }
        }
    }

    public static async Task<string?> RemoveAsync(string token, string link)
    {
        // Only Our Storage's Links Are Deleted, Others Just Forgotten
        if (!IsOurs(link))
        {
            return null;
        }

        try
        {
            if (await AccessAsync(token, CancellationToken.None) is not { } access)
            {
                return SignInAgain;
            }

            // A Page Takes Clip, Pictures And Card, Old Links Alone
            string[] parts = IsPage(link)
                ?
                [
                    link,
                    $"{link}.mp4",
                    link + PreviewSuffix,
                    $"{link}.jpg",
                    $"{link}.json",
                    .. ClipLibrary.SharedSuffixes.Select(suffix => link + suffix),
                ]
                : [link];
            foreach (var part in parts)
            {
                using var delete = Request(HttpMethod.Delete, part, access);
                using var answer = await s_client.SendAsync(delete);
                if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.NotFound)
                {
                    s_logger.Warn(
                        $"Failed To Remove A Clip From The Cloud: Status={(int)answer.StatusCode}"
                    );
                    return ProblemOf(answer.StatusCode);
                }
            }

            s_logger.Info("Removed A Clip From The Cloud");
            return null;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            s_logger.Warn(
                $"Failed To Remove A Clip From The Cloud: Error={exception.GetType().Name}"
            );
            return Unreachable;
        }
    }

    public static async Task<string?> DownloadAsync(string link, string target, DateTime written)
    {
        // Beside Its Details Again, With Its Old Write Time
        var temporary = ClipLibrary.PartialPathIn(Path.GetDirectoryName(target) ?? "");
        try
        {
            var url = VideoOf(link);
            long total;
            using (var head = await s_client.SendAsync(new(HttpMethod.Head, url)))
            {
                total = head.Content.Headers.ContentLength ?? 0;
                if (!head.IsSuccessStatusCode || total <= 0)
                {
                    s_logger.Warn(
                        $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Status={(int)head.StatusCode}"
                    );
                    return Unreachable;
                }
            }

            // Side By Side, Since Some Networks Slow Each Connection
            var part = Math.Clamp(total / DownloadParts, 1L << 20, 16L << 20);
            using (
                var file = File.OpenHandle(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    FileOptions.Asynchronous,
                    total
                )
            )
            using (var failed = new CancellationTokenSource())
            using (var gate = new SemaphoreSlim(DownloadParts))
            {
                await Task.WhenAll(
                    Enumerable
                        .Range(0, (int)((total + part - 1) / part))
                        .Select(async index =>
                        {
                            await gate.WaitAsync(failed.Token);
                            try
                            {
                                var from = index * part;
                                await FetchPartAsync(
                                    url,
                                    file,
                                    from,
                                    Math.Min(total, from + part) - 1,
                                    failed.Token
                                );
                            }
                            catch
                            {
                                // One Part Lost Ends The Others
                                await failed.CancelAsync();
                                throw;
                            }
                            finally
                            {
                                gate.Release();
                            }
                        })
                );
            }

            File.SetLastWriteTimeUtc(temporary, written);
            File.Move(temporary, target);
            s_logger.Info($"Downloaded A Clip From The Cloud: Clip={Path.GetFileName(target)}");
            return null;
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
            )
        {
            s_logger.Warn(
                $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Error={exception.GetType().Name}"
            );
            return Unreachable;
        }
        finally
        {
            ClipLibrary.TryDelete(temporary);
        }
    }

    private static async Task FetchPartAsync(
        string url,
        Microsoft.Win32.SafeHandles.SafeFileHandle file,
        long from,
        long to,
        CancellationToken cancel
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(from, to);
        using var answer = await s_client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancel
        );
        if (answer.StatusCode != HttpStatusCode.PartialContent)
        {
            throw new HttpRequestException(null, null, answer.StatusCode);
        }

        await using var body = await answer.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[1 << 16];
        // Half A Minute Without A Byte Ends It
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        for (var at = from; at <= to; )
        {
            stall.CancelAfter(TimeSpan.FromSeconds(30));
            var read = await body.ReadAsync(buffer, stall.Token);
            if (read == 0)
            {
                throw new IOException();
            }

            await RandomAccess.WriteAsync(file, buffer.AsMemory(0, read), at, cancel);
            at += read;
        }
    }

    private static async Task<string?> AccessAsync(string token, CancellationToken cancel)
    {
        await s_renewing.WaitAsync(cancel);
        try
        {
            // The Key Before A Renewal Finds The Kept Key
            if (
                s_access is { } kept
                && (kept.Key == token || kept.Used == token)
                && DateTime.UtcNow < kept.Until
            )
            {
                return kept.Access;
            }

            // Lasting Key Buys A Storage Key, Renewed Or Signed Out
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

                // Microsoft Stumbling Signs Nobody Out, A Refused Key Does
                if (
                    tokens?.Error is not ("temporarily_unavailable" or "server_error")
                    && code != RequestLoop
                )
                {
                    Renewed?.Invoke(token, null);
                }

                return null;
            }

            if (tokens.RefreshToken is { } renewed)
            {
                Renewed?.Invoke(token, renewed);
            }

            // A Storage Key Lasts An Hour, Renewed Near Its End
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

    private static string ProblemOf(HttpStatusCode refused)
    {
        return refused is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? Refused
            : Unreachable;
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

    #region Sync
    public static async Task<Dictionary<string, CloudBlob>?> ListAsync(
        string token,
        CancellationToken cancel
    )
    {
        // Every Stored Link With Its Details, Null Unless Read Whole
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return null;
            }

            Dictionary<string, CloudBlob> listed = [];
            var marker = "";
            do
            {
                using var list = Request(
                    HttpMethod.Get,
                    $"{Storage}/clips?restype=container&comp=list&include=metadata&marker={Uri.EscapeDataString(marker)}",
                    access
                );
                using var answer = await s_client.SendAsync(list, cancel);
                await using var body = await answer.Content.ReadAsStreamAsync(cancel);
                if (
                    !answer.IsSuccessStatusCode
                    || ListedIn(await XDocument.LoadAsync(body, LoadOptions.None, cancel), listed)
                        is not { } next
                )
                {
                    return ListFailed($"{(int)answer.StatusCode}");
                }

                marker = next;
            } while (marker.Length > 0);

            s_listFailed = false;
            return listed;
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or XmlException
                        or JsonException
                        or OperationCanceledException
            )
        {
            return ListFailed(exception.GetType().Name);
        }
    }

    private static Dictionary<string, CloudBlob>? ListFailed(string reason)
    {
        if (!s_listFailed)
        {
            s_logger.Warn($"Failed To List The Cloud's Clips: Error={reason}");
        }

        s_listFailed = true;
        return null;
    }

    private static string? ListedIn(XDocument page, Dictionary<string, CloudBlob> listed)
    {
        // Next Page's Marker, Empty At The End, Null When Odd
        if (page.Root is not { Name.LocalName: "EnumerationResults" } root)
        {
            return null;
        }

        foreach (var blob in root.Descendants("Blob"))
        {
            if (blob.Element("Name")?.Value is { Length: > 0 } name)
            {
                var metadata = blob.Element("Metadata")?.Elements().ToList() ?? [];
                string? Read(string key) =>
                    metadata
                        .FirstOrDefault(entry =>
                            entry.Name.LocalName.Equals(key, StringComparison.OrdinalIgnoreCase)
                        )
                        ?.Value;
                listed[$"{Storage}/clips/{name}"] = new(
                    Read(DetailsName),
                    int.TryParse(Read(VersionName), CultureInfo.InvariantCulture, out var version)
                        ? version
                        : 0
                );
            }
        }

        return root.Element("NextMarker")?.Value ?? "";
    }

    public static async Task KeepGalleryAsync(
        string token,
        Dictionary<string, CloudBlob> listed,
        CancellationToken cancel
    )
    {
        // Written When Missing Or Older, Never Over A Newer One
        if ((listed.GetValueOrDefault(GalleryUrl)?.Version ?? 0) >= GalleryVersion)
        {
            return;
        }

        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return;
            }

            var refused = await PutAsync(
                access,
                GalleryUrl,
                new StringContent(GalleryPage()),
                "text/html; charset=utf-8",
                Changing,
                cancel,
                GalleryVersion
            );
            if (refused is not null)
            {
                s_logger.Warn($"Failed To Write The Cloud Gallery: Status={(int)refused}");
                return;
            }

            s_logger.Info($"Wrote The Cloud Gallery: Version={GalleryVersion}");
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            // The Next Sync Writes It Again
            s_logger.Warn($"Failed To Write The Cloud Gallery: Error={exception.GetType().Name}");
        }
    }

    private static string GalleryPage()
    {
        // The Page In The App, Sign In And The App's Font Filled Here
        var assembly = typeof(CloudUpload).Assembly;
        using var stream = assembly.GetManifestResourceStream("Gallery.html");
        using var reader = new StreamReader(stream!);
        using var woff = assembly.GetManifestResourceStream("Nunito-Latin.woff2");
        using var font = new MemoryStream();
        woff!.CopyTo(font);
        return reader
            .ReadToEnd()
            .Replace("__FONT__", Convert.ToBase64String(font.ToArray()), StringComparison.Ordinal)
            .Replace("__TENANT__", Tenant, StringComparison.Ordinal)
            .Replace("__CLIENT__", ClientId, StringComparison.Ordinal)
            .Replace("__SCOPE__", Scope, StringComparison.Ordinal)
            .Replace("__LOGIN__", s_login, StringComparison.Ordinal);
    }

    public static async Task DescribeAsync(
        string token,
        string link,
        string details,
        CancellationToken cancel
    )
    {
        // Details Ride On The Clip's Blob, Other PCs List Them
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return;
            }

            // Metadata Is Replaced Whole, So The Page's Version Rides Along
            using var put = Request(HttpMethod.Put, $"{link}?comp=metadata", access);
            put.Headers.Add($"x-ms-meta-{DetailsName}", details);
            put.Headers.Add(
                $"x-ms-meta-{VersionName}",
                PageVersion.ToString(CultureInfo.InvariantCulture)
            );
            using var answer = await s_client.SendAsync(put, cancel);
            if (!answer.IsSuccessStatusCode)
            {
                s_logger.Warn($"Failed To Describe A Cloud Clip: Status={(int)answer.StatusCode}");
            }
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            // The Next Sync Describes It Again
            s_logger.Warn($"Failed To Describe A Cloud Clip: Error={exception.GetType().Name}");
        }
    }

    public static async Task<bool> RewritePageAsync(
        string token,
        string link,
        CloudPage page,
        string details,
        CancellationToken cancel
    )
    {
        // Links To The Clip Itself Have No Page
        if (!IsPage(link))
        {
            return true;
        }

        // A New Page Drops Its Details, They Ride Again
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return false;
            }

            using var head = new HttpRequestMessage(HttpMethod.Head, $"{link}.jpg");
            using var still = await s_client.SendAsync(head, cancel);
            var poster = still.IsSuccessStatusCode ? $"{link}.jpg" : null;

            // The Videos Are Untouched, What Describes Them Stays
            var previewed = false;
            using var old = await s_client.GetAsync(link, cancel);
            if (old.IsSuccessStatusCode)
            {
                var html = await old.Content.ReadAsStringAsync(cancel);
                previewed = html.Contains(link + PreviewSuffix, StringComparison.Ordinal);
                if (
                    SizeOf(html, "width") is > 0 and var width
                    && SizeOf(html, "height") is > 0 and var height
                )
                {
                    page = page with { Width = width, Height = height };
                }
            }
            var status = await PutAsync(
                access,
                $"{link}.json",
                new StringContent(Card()),
                "application/json; charset=utf-8",
                Changing,
                cancel
            );
            status ??= await PutAsync(
                access,
                link,
                new StringContent(PageOf(page, link, poster, previewed)),
                "text/html; charset=utf-8",
                Changing,
                cancel,
                PageVersion
            );
            if (status is { } refused)
            {
                s_logger.Warn($"Failed To Write A Cloud Page: Status={(int)refused}");
                return false;
            }
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException or OperationCanceledException)
        {
            s_logger.Warn($"Failed To Write A Cloud Page: Error={exception.GetType().Name}");
            return false;
        }

        await DescribeAsync(token, link, details, cancel);
        s_logger.Info($"Wrote A Cloud Page: Version={PageVersion}");
        return true;
    }

    public static async Task<bool> IsGoneAsync(string link, CancellationToken cancel)
    {
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, link);
            using var answer = await s_client.SendAsync(head, cancel);
            return answer.StatusCode == HttpStatusCode.NotFound;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or OperationCanceledException)
        {
            // Unreachable Is Not Gone
            return false;
        }
    }

    public static async Task<bool> FetchAsync(
        string link,
        string suffix,
        string target,
        CancellationToken cancel
    )
    {
        // Ponytail: The Full Size Still Is The Card's Picture, Unscaled
        var address = link + suffix;
        if (!IsPage(link) || s_missing.ContainsKey(address))
        {
            return false;
        }

        var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            using var answer = await s_client.GetAsync(address, cancel);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                s_missing[address] = 0;
                return false;
            }

            if (!answer.IsSuccessStatusCode)
            {
                return false;
            }

            // Whole Under Another Name First, Never Half A Picture
            var picture = await answer.Content.ReadAsByteArrayAsync(cancel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await File.WriteAllBytesAsync(temporary, picture, cancel);
            File.Move(temporary, target, overwrite: true);
            return true;
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
            )
        {
            // A Card Or Timeline Without Its Picture Still Opens
            if (!cancel.IsCancellationRequested)
            {
                s_logger.Warn(
                    $"Failed To Fetch A Cloud Picture: Kind={suffix}, Error={exception.GetType().Name}"
                );
            }

            return false;
        }
        finally
        {
            ClipLibrary.TryDelete(temporary);
        }
    }

    public static async Task ShareAsync(
        string token,
        string link,
        IReadOnlyList<(string Suffix, string File)> pictures,
        CancellationToken cancel
    )
    {
        // Pictures Older Uploads Lacked, For PCs Without The Clip
        if (!IsPage(link) || pictures.Count == 0)
        {
            return;
        }

        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return;
            }

            foreach (var (suffix, picture) in pictures)
            {
                if (await PutPictureAsync(access, link, suffix, picture, cancel) is { } refused)
                {
                    s_logger.Warn($"Failed To Share A Cloud Picture: Status={(int)refused}");
                    return;
                }
            }

            s_logger.Info($"Shared Timeline Pictures With The Cloud: Count={pictures.Count}");
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or OperationCanceledException
            )
        {
            // The Next Sync Tries Again
            s_logger.Warn($"Failed To Share A Cloud Picture: Error={exception.GetType().Name}");
        }
    }
    #endregion

    private static string NameOf(string? idToken)
    {
        // The Middle Of The ID Token Holds The Account's Name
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

    private static int SizeOf(string page, string side)
    {
        var marker = $"og:video:{side}\" content=\"";
        var start = page.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return 0;
        }

        start += marker.Length;
        var end = page.IndexOf('"', start);
        return
            end > start
            && int.TryParse(page[start..end], CultureInfo.InvariantCulture, out var size)
            ? size
            : 0;
    }

    public static bool IsPage(string link)
    {
        // Links Before v2.1.3 Were The Clip Itself
        return !Path.HasExtension(new Uri(link).AbsolutePath);
    }

    public static string VideoOf(string link)
    {
        return IsPage(link) ? $"{link}.mp4" : link;
    }

    private static Task<HttpStatusCode?> PutPictureAsync(
        string access,
        string link,
        string suffix,
        string picture,
        CancellationToken cancel
    )
    {
        return PutAsync(
            access,
            link + suffix,
            new StreamContent(File.OpenRead(picture)),
            suffix.EndsWith(".jpg", StringComparison.Ordinal)
                ? "image/jpeg"
                : "text/plain; charset=utf-8",
            Lasting,
            cancel
        );
    }

    private static async Task<HttpStatusCode?> PutAsync(
        string access,
        string link,
        HttpContent content,
        string type,
        string cache,
        CancellationToken cancel,
        int? version = null
    )
    {
        // One Blob, Null Once Stored, Else Storage's Answer
        using var put = Request(HttpMethod.Put, link, access);
        put.Content = content;
        put.Headers.Add("x-ms-blob-type", "BlockBlob");
        put.Headers.Add("x-ms-blob-cache-control", cache);
        if (version is { } number)
        {
            put.Headers.Add(
                $"x-ms-meta-{VersionName}",
                number.ToString(CultureInfo.InvariantCulture)
            );
        }

        put.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        using var stored = content is DiscordPost.Upload upload
            ? await DiscordPost.SendAsync(put, upload, cancel)
            : await s_client.SendAsync(put, cancel);
        return stored.IsSuccessStatusCode ? null : stored.StatusCode;
    }

    private static string PageOf(CloudPage page, string link, string? poster, bool previewed)
    {
        // Cards Play The Lighter Copy, The Page The Clip Itself
        var video = previewed ? link + PreviewSuffix : $"{link}.mp4";

        // WhatsApp Shows No Card Without A Title
        static string Tag(string property, string value) =>
            $"<meta property=\"{property}\" content=\"{WebUtility.HtmlEncode(value)}\">";
        var title = WebUtility.HtmlEncode(page.Title);
        var sized = page.Width > 0 && page.Height > 0;

        // Recorded Time: Discord Words It Per Viewer, WhatsApp Reads Ours
        var recorded = page.Recorded.ToString(
            "yyyy-MM-dd'T'HH:mm:sszzz",
            CultureInfo.InvariantCulture
        );

        // Measured From Year One, So The Year Always Shows
        var words = Formatter.FormatDateTime(page.Recorded, DateTime.MinValue);
        string?[] tags =
        [
            Tag("og:site_name", "LetsClip"),
            $"<link rel=\"alternate\" type=\"application/json+oembed\" href=\"{link}.json\">",
            Tag("og:title", page.Title),
            Tag("og:type", "video.other"),
            Tag("og:url", link),
            Tag("og:description", words),
            Tag("og:pubdate", recorded),
            poster is null ? null : Tag("og:image", poster),
            Tag("og:video", video),
            Tag("og:video:secure_url", video),
            Tag("og:video:type", "video/mp4"),
            sized ? Tag("og:video:width", page.Width.ToString(CultureInfo.InvariantCulture)) : null,
            sized
                ? Tag("og:video:height", page.Height.ToString(CultureInfo.InvariantCulture))
                : null,
            "<meta name=\"theme-color\" content=\"#3d8bfd\">",
        ];
        var posterAttribute = poster is null ? "" : $" poster=\"{poster}\"";
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{title}}</title>
            {{string.Join("\n", tags.OfType<string>())}}
            <style>html,body{margin:0;height:100%;background:#141414}video{display:block;width:100%;height:100%;object-fit:contain}</style>
            </head>
            <body><video src="{{link}}.mp4"{{posterAttribute}} controls autoplay playsinline></video></body>
            </html>
            """;
    }

    private static string Card()
    {
        // LetsClip Links To Its Repository, The Page Names The Clip
        return JsonSerializer.Serialize(
            new Dictionary<string, string>
            {
                ["version"] = "1.0",
                ["type"] = "video",
                ["provider_name"] = "LetsClip",
                ["provider_url"] = AppInfo.RepositoryUrl,
            }
        );
    }

    private static async Task<string?> RequestLineAsync(Stream stream, CancellationToken token)
    {
        // A Browser's Spare Connection Says Nothing, Dropped Soon
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(token);
        reading.CancelAfter(s_requestTime);

        // The Whole Head, Since Unread Headers Reset The Socket
        var head = new StringBuilder();
        var buffer = new byte[1];
        try
        {
            while (head.Length < 16384 && await stream.ReadAsync(buffer, reading.Token) == 1)
            {
                head.Append((char)buffer[0]);
                if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n")
                {
                    break;
                }
            }
        }
        catch (Exception exception)
            when (exception is IOException
                || (exception is OperationCanceledException && !token.IsCancellationRequested)
            )
        {
            return null;
        }

        var text = head.ToString();
        var end = text.IndexOf('\n');
        return (end < 0 ? text : text[..end]).TrimEnd('\r');
    }

    private static System.Collections.Specialized.NameValueCollection? QueryOf(string line)
    {
        // GET /?code=..&state=.. HTTP/1.1
        var parts = line.Split(' ');
        return parts is ["GET", var target, ..] && target.IndexOf('?') is var mark and >= 0
            ? HttpUtility.ParseQueryString(target[(mark + 1)..])
            : null;
    }

    private static async Task AnswerAsync(
        Stream stream,
        string text,
        CancellationToken token,
        string? moveTo = null
    )
    {
        var page =
            $"<!doctype html><meta charset=utf-8><title>LetsClip</title><body style=\"background:#202020;color:#e0e0e0;font:16px 'Segoe UI',sans-serif;display:grid;place-items:center;height:100vh;margin:0\">{WebUtility.HtmlEncode(text)}</body>";
        var body = Encoding.UTF8.GetBytes(page);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {(moveTo is null ? "200 OK" : $"302 Found\r\nLocation: {moveTo}")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"
        );
        try
        {
            await stream.WriteAsync(head, token);
            await stream.WriteAsync(body, token);
            if (stream is NetworkStream network)
            {
                network.Socket.Shutdown(SocketShutdown.Send);
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            // The Tab Closed First, What It Brought Still Counts
        }
    }

    private static bool SelfTestPasses()
    {
        // {"name":"Pool"} In An ID Token's Middle
        Dictionary<string, CloudBlob> listed = [];
        var recorded = new DateTimeOffset(new DateTime(2026, 12, 10, 14, 5, 0, DateTimeKind.Local));
        return QueryOf("GET /?state=AB&code=x%2By HTTP/1.1") is { } query
            && query["state"] == "AB"
            && query["code"] == "x+y"
            && QueryOf("GET /favicon.ico HTTP/1.1") is null
            && NameOf("e30.eyJuYW1lIjoiUG9vbCJ9.c2ln") == "Pool"
            && NameOf("broken") == "Signed In"
            && NameOf(null) == "Signed In"
            && IsPage("https://a.net/clips/Ab-_9")
            && !IsPage("https://a.net/clips/0f.mp4")
            && VideoOf("https://a.net/clips/Q") == "https://a.net/clips/Q.mp4"
            && VideoOf("https://a.net/clips/0f.mp4") == "https://a.net/clips/0f.mp4"
            && PageOf(
                new("<b>\"x\"", null, 1920, 1080, recorded),
                "https://a.net/clips/Q",
                null,
                false
            )
                is var page
            && page.Contains("&lt;b&gt;&quot;x&quot;", StringComparison.Ordinal)
            && !page.Contains("<b>", StringComparison.Ordinal)
            && page.Contains("content=\"https://a.net/clips/Q.mp4\"", StringComparison.Ordinal)
            && page.Contains("href=\"https://a.net/clips/Q.json\"", StringComparison.Ordinal)
            && page.Contains("og:title\" content=\"&lt;b&gt;", StringComparison.Ordinal)
            && !page.Contains("og:image", StringComparison.Ordinal)
            && page.Contains("content=\"10th of December 2026 at 14:05\"", StringComparison.Ordinal)
            && page.Contains("og:pubdate\" content=\"2026-12-10T14:05:00", StringComparison.Ordinal)
            && page.Contains("og:video:width\" content=\"1920\"", StringComparison.Ordinal)
            && PageOf(new("x", null, 0, 0, recorded), "https://a.net/clips/Q", null, true)
                is var light
            && !light.Contains("og:video:width", StringComparison.Ordinal)
            && light.Contains(
                "og:video\" content=\"https://a.net/clips/Q.small.mp4\"",
                StringComparison.Ordinal
            )
            && light.Contains("<video src=\"https://a.net/clips/Q.mp4\"", StringComparison.Ordinal)
            && SizeOf(page, "width") == 1920
            && SizeOf(page, "height") == 1080
            && SizeOf("<meta>", "width") == 0
            && ListedIn(
                XDocument.Parse(
                    "<EnumerationResults><Blobs><Blob><Name>Q</Name><Metadata><Details>e30=</Details></Metadata></Blob><Blob><Name>Q.mp4</Name></Blob><Blob><Name>gallery</Name><Metadata><version>2</version></Metadata></Blob></Blobs><NextMarker>2!8</NextMarker></EnumerationResults>"
                ),
                listed
            ) == "2!8"
            && listed[$"{Storage}/clips/Q"] == new CloudBlob("e30=", 0)
            && listed[$"{Storage}/clips/Q.mp4"] == new CloudBlob(null, 0)
            && listed[GalleryUrl] == new CloudBlob(null, 2)
            && GalleryPage() is var gallery
            && gallery.Contains(ClientId, StringComparison.Ordinal)
            && !gallery.Contains("__", StringComparison.Ordinal)
            && ListedIn(XDocument.Parse("<EnumerationResults><Blobs /></EnumerationResults>"), [])
                == ""
            && ListedIn(XDocument.Parse("<Error><Code>AuthenticationFailed</Code></Error>"), [])
                is null
            && Card()
                .Contains(
                    "\"provider_url\":\"https://github.com/poolfullofmilk/LetsClip\"",
                    StringComparison.Ordinal
                );
    }
}
