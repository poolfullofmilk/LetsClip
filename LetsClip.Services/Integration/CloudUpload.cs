using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using NLog;

namespace LetsClip.Services.Integration;

public sealed record CloudBlob(string? Details, int Version);

public static partial class CloudUpload
{
    public const string CopiedText = "Link copied and ready to paste anywhere";

    public const string AlreadyThere = "This clip is already in the cloud";

    public const string ReplacesText = "Replacing the cloud copy stops the links already shared";

    public static bool Fits(double seconds, UserSettings settings)
    {
        return settings.CloudToken is not null && seconds <= settings.CloudSeconds + 0.05;
    }

    public static string? LimitUnder(double seconds, UserSettings settings)
    {
        return settings.CloudToken is null || Fits(seconds, settings)
            ? null
            : Formatter.FormatDuration(settings.CloudSeconds);
    }

    public static bool Takes(ClipInfo clip, UserSettings settings)
    {
        return !clip.SharesLink && Fits(clip.Duration, settings);
    }

    public const double PreviewMegabytes = 25;

    public const string Unsaved = "The clip's details could not be saved this time";

    private const string PreviewSuffix = ".small.mp4";

    public const string PosterSuffix = ".jpg";

    private const string SignInAgain = "Sign in to the cloud again in Settings";

    private const string Unreachable = "The cloud could not be reached this time";

    private const string Removed = "The clip was removed from the cloud";

    private const int RequestAttempts = 3;

    private const int DownloadParts = 32;

    private const string Refused = "The cloud refused so check the account in Settings";

    private const string StorageVersion = "2021-08-06";

    private const string DetailsName = "details";
    private const string VersionName = "version";

    private const int GalleryVersion = 9;

    public const int PageVersion = 4;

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

    public static BrowserSignIn<(string Token, string Name)> SignIn { get; } =
        new(
            "Microsoft",
            [0],
            query =>
                $"{LoginUrl}/authorize?client_id={ClientId}&{query}"
                + $"&scope={Uri.EscapeDataString(Scope)}&prompt=select_account",
            TradeAsync
        );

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

    private static readonly ConcurrentDictionary<string, byte> s_missing = new();

    private const string Lasting = "public, max-age=31536000, immutable";
    private const string Changing = "no-cache";

    private const string Card =
        $$"""{"version":"1.0","type":"video","provider_name":"LetsClip","provider_url":"{{AppInfo.RepositoryUrl}}"}""";

    private static readonly CancellationTokenSource s_downloadsEnd = new();
    private static int s_downloads;

    public static bool IsDownloading => Volatile.Read(ref s_downloads) > 0;

    static CloudUpload()
    {
        Debug.Assert(SelfTestPasses());
    }

    private static string LoginUrl { get; } =
        $"{s_standIn ?? "https://login.microsoftonline.com"}/{Tenant}/oauth2/v2.0";

    private static async Task<(string Token, string Name)?> TradeAsync(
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

    public static async Task<(string? Link, string? Problem)> UploadAsync(
        string token,
        string file,
        string? preview,
        CloudPage page,
        IReadOnlyList<(string Suffix, string File)> pictures,
        Action<double> sent,
        Func<string, bool> keep,
        CancellationToken cancel
    )
    {
        var bytes = new FileInfo(file).Length;
        var size = Formatter.FormatSize(bytes);
        string? stranded = null;
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return (null, SignInAgain);
            }

            var link =
                $"{Storage}/clips/{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12))}";

            stranded = link;
            CloudLeftovers.Begin(link);

            var light = preview is null ? 0 : new FileInfo(preview).Length;
            var total = (double)(bytes + light);
            var status = await PutAsync(
                access,
                $"{link}.mp4",
                () => new DiscordPost.Upload(file, fraction => sent(fraction * bytes / total)),
                "video/mp4",
                Lasting,
                cancel
            );

            if (preview is not null)
            {
                status ??= await PutAsync(
                    access,
                    link + PreviewSuffix,
                    () =>
                        new DiscordPost.Upload(preview, fraction =>
                            sent((bytes + (fraction * light)) / total)
                        ),
                    "video/mp4",
                    Lasting,
                    cancel
                );
            }

            foreach (var (suffix, picture) in pictures)
            {
                status ??= await PutPictureAsync(access, link, suffix, picture, cancel);
            }

            var poster = pictures.Any(picture => picture.Suffix == PosterSuffix);
            status ??= await PutPageAsync(access, link, page, poster, preview is not null, cancel);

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
            if (!keep(link))
            {
                return (null, Unsaved);
            }

            CloudLeftovers.Clear(link);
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
            if (stranded is not null)
            {
                CloudLeftovers.Leave(stranded);
            }
        }
    }

    public static async Task<string?> RemoveAsync(string token, string link)
    {
        if (!IsOurs(link))
        {
            CloudLeftovers.Clear(link);
            return null;
        }

        var begun = false;
        string problem;
        try
        {
            if (await AccessAsync(token, CancellationToken.None) is not { } access)
            {
                return SignInAgain;
            }

            string[] parts =
            [
                $"{link}.mp4",
                link + PreviewSuffix,
                link + PosterSuffix,
                $"{link}.json",
                .. ClipLibrary.SharedSuffixes.Select(suffix => link + suffix),
                link,
            ];
            HttpStatusCode? refused = null;
            foreach (var part in parts)
            {
                refused = await SteadyAsync(
                    () => DeleteAsync(access, part),
                    CancellationToken.None
                );
                if (refused is not null)
                {
                    break;
                }

                if (!begun)
                {
                    begun = true;
                    CloudLeftovers.Leave(link);
                }
            }

            if (refused is not { } status)
            {
                CloudLeftovers.Clear(link);
                s_logger.Info("Removed A Clip From The Cloud");
                return null;
            }

            s_logger.Warn(
                $"Failed To Remove A Clip From The Cloud: Status={(int)status}, Begun={begun}"
            );
            problem = ProblemOf(status);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            s_logger.Warn(
                $"Failed To Remove A Clip From The Cloud: Error={exception.GetType().Name}, Begun={begun}"
            );
            problem = Unreachable;
        }

        return begun ? null : problem;
    }

    private static async Task<HttpStatusCode?> DeleteAsync(string access, string part)
    {
        using var delete = Request(HttpMethod.Delete, part, access);
        using var answer = await s_client.SendAsync(delete);
        return answer.IsSuccessStatusCode || answer.StatusCode == HttpStatusCode.NotFound
            ? null
            : answer.StatusCode;
    }

    private static async Task<HttpStatusCode?> SteadyAsync(
        Func<Task<HttpStatusCode?>> ask,
        CancellationToken cancel
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var answer = await ask();
                if (
                    attempt == RequestAttempts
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
                when (attempt < RequestAttempts
                    && !cancel.IsCancellationRequested
                    && exception is HttpRequestException or IOException or TaskCanceledException
                ) { }

            await Task.Delay(TimeSpan.FromSeconds(attempt), cancel);
        }
    }

    public static void EndDownloads()
    {
        s_downloadsEnd.Cancel();
    }

    public static async Task<string?> DownloadAsync(string link, string target, DateTime written)
    {
        var temporary = ClipLibrary.PartialPathIn(Path.GetDirectoryName(target) ?? "");
        var cancel = s_downloadsEnd.Token;
        Interlocked.Increment(ref s_downloads);
        try
        {
            var url = $"{link}.mp4";
            long total;
            using (var head = await s_client.SendAsync(new(HttpMethod.Head, url), cancel))
            {
                total = head.Content.Headers.ContentLength ?? 0;
                if (!head.IsSuccessStatusCode || total <= 0)
                {
                    s_logger.Warn(
                        $"Failed To Download A Clip From The Cloud: Clip={Path.GetFileName(target)}, Status={(int)head.StatusCode}"
                    );
                    return head.StatusCode == HttpStatusCode.NotFound ? Removed : Unreachable;
                }
            }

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
            using (var failed = CancellationTokenSource.CreateLinkedTokenSource(cancel))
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
            return ClipSaver.IsDiskFull(exception) ? ClipExporter.FullMessage : Unreachable;
        }
        finally
        {
            ClipLibrary.TryDelete(temporary);
            Interlocked.Decrement(ref s_downloads);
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

            foreach (var (name, type, body) in await SiteAsync())
            {
                var address = $"{Storage}/clips/{name}";
                var refused = await PutAsync(
                    access,
                    address,
                    () => new ByteArrayContent(body),
                    type,
                    Changing,
                    cancel,
                    packed: type.StartsWith("text/", StringComparison.Ordinal),
                    version: address == GalleryUrl ? GalleryVersion : null
                );
                if (refused is not null)
                {
                    s_logger.Warn(
                        $"Failed To Write The Cloud Gallery: File={name}, Status={(int)refused}"
                    );
                    return;
                }
            }

            s_logger.Info($"Wrote The Cloud Gallery: Version={GalleryVersion}");
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            s_logger.Warn($"Failed To Write The Cloud Gallery: Error={exception.GetType().Name}");
        }
    }

    private static async Task<HttpStatusCode?> PutPageAsync(
        string access,
        string link,
        CloudPage page,
        bool poster,
        bool previewed,
        CancellationToken cancel
    )
    {
        return await PutAsync(
            access,
            $"{link}.json",
            () => new StringContent(Card),
            "application/json; charset=utf-8",
            Changing,
            cancel
        )
            ?? await PutAsync(
                access,
                link,
                () => new StringContent(PageOf(page, link, poster, previewed)),
                Html,
                Changing,
                cancel,
                version: PageVersion,
                details: page.Details
            );
    }

    public static async Task<bool> RewritePageAsync(
        string token,
        string link,
        Func<string?, CloudPage> write,
        CancellationToken cancel
    )
    {
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return false;
            }

            using var get = Request(HttpMethod.Get, link, access);
            using var old = await s_client.SendAsync(
                get,
                HttpCompletionOption.ResponseHeadersRead,
                cancel
            );
            if (
                old.StatusCode == HttpStatusCode.NotFound
                || (
                    old.IsSuccessStatusCode
                    && old.Content.Headers.ContentType?.MediaType != "text/html"
                )
            )
            {
                return true;
            }

            if (!old.IsSuccessStatusCode)
            {
                s_logger.Warn($"Failed To Read A Cloud Page: Status={(int)old.StatusCode}");
                return false;
            }

            var html = await old.Content.ReadAsStringAsync(cancel);
            var page = write(
                old.Headers.TryGetValues($"x-ms-meta-{DetailsName}", out var details)
                    ? details.First()
                    : null
            );
            if (
                SizeOf(html, "width") is > 0 and var width
                && SizeOf(html, "height") is > 0 and var height
            )
            {
                page = page with { Width = width, Height = height };
            }

            if (
                await PutPageAsync(
                    access,
                    link,
                    page,
                    html.Contains(link + PosterSuffix, StringComparison.Ordinal),
                    html.Contains(link + PreviewSuffix, StringComparison.Ordinal),
                    cancel
                ) is
                { } refused
            )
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
        var address = link + suffix;
        if (s_missing.ContainsKey(address))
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
        if (pictures.Count == 0)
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
            s_logger.Warn($"Failed To Share A Cloud Picture: Error={exception.GetType().Name}");
        }
    }
    #endregion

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
            () => new StreamContent(File.OpenRead(picture)),
            Path.GetExtension(suffix) switch
            {
                ".jpg" => "image/jpeg",
                ".png" => "image/png",
                _ => "text/plain; charset=utf-8",
            },
            Lasting,
            cancel
        );
    }

    private static async Task<HttpStatusCode?> PutAsync(
        string access,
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
                using var put = Request(HttpMethod.Put, link, access);
                using var body = content();
                put.Content = body;
                put.Headers.Add("x-ms-blob-type", "BlockBlob");
                put.Headers.Add("x-ms-blob-cache-control", cache);
                if (version is { } number)
                {
                    put.Headers.Add(
                        $"x-ms-meta-{VersionName}",
                        number.ToString(CultureInfo.InvariantCulture)
                    );
                }

                if (details is not null)
                {
                    put.Headers.Add($"x-ms-meta-{DetailsName}", details);
                }

                if (packed)
                {
                    body.Headers.ContentEncoding.Add("gzip");
                }

                body.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
                using var stored = body is DiscordPost.Upload upload
                    ? await DiscordPost.SendAsync(put, upload, cancel)
                    : await s_client.SendAsync(put, cancel);
                return stored.IsSuccessStatusCode ? null : stored.StatusCode;
            },
            cancel
        );
    }

    private static bool SelfTestPasses()
    {
        Dictionary<string, CloudBlob> listed = [];
        return NameOf("e30.eyJuYW1lIjoiUG9vbCJ9.c2ln") == "Pool"
            && NameOf("broken") == "Signed In"
            && NameOf(null) == "Signed In"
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
            && SiteSelfTestPasses()
            && ListedIn(XDocument.Parse("<EnumerationResults><Blobs /></EnumerationResults>"), [])
                == ""
            && ListedIn(XDocument.Parse("<Error><Code>AuthenticationFailed</Code></Error>"), [])
                is null;
    }
}
