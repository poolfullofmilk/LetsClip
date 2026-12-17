using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Look;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using MudBlazor;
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

public static partial class CloudUpload
{
    public const string CopiedText = "Link copied and ready to paste anywhere";

    public const string AlreadyThere = "This clip is already in the cloud";

    public const string ReplacesText = "Replacing the cloud copy stops the links already shared";

    public static bool Fits(double seconds, UserSettings settings)
    {
        // Signed In, A Frame Over The Limit Still Counts
        return settings.CloudToken is not null && seconds <= settings.CloudSeconds + 0.05;
    }

    public static string? LimitUnder(double seconds, UserSettings settings)
    {
        // Signed In, Only The Person's Own Limit Stops It
        return settings.CloudToken is null || Fits(seconds, settings)
            ? null
            : Formatter.FormatDuration(settings.CloudSeconds);
    }

    public static bool Takes(ClipInfo clip, UserSettings settings)
    {
        // Short Enough, And Not There As It Is Now
        return !clip.SharesLink && Fits(clip.Duration, settings);
    }

    // Discord Draws No Card For A Slow, Big Video
    public const double PreviewMegabytes = 25;

    private const string PreviewSuffix = ".small.mp4";

    private const string SignInAgain = "Sign in to the cloud again in Settings";

    private const string Unreachable = "The cloud could not be reached this time";

    private const string Removed = "The clip was removed from the cloud";

    // Tries A Request Gets While The Line Stumbles
    private const int RequestAttempts = 3;

    // Connections A Download Runs At Once, Where Each Is Slowed:
    // 6.1 MB/s With 16, 8.9 With 32 And 9.9 With 64 On The Laptop
    private const int DownloadParts = 32;

    private const string Refused = "The cloud refused so check the account in Settings";

    // The Storage Answers In This Version's Words
    private const string StorageVersion = "2021-08-06";

    // Metadata Names For A Clip's Details And A Page's Version
    private const string DetailsName = "details";
    private const string VersionName = "version";

    // The Phone Gallery's Page, Raised Whenever It Changes
    private const int GalleryVersion = 8;

    // A Clip's Page, Older Ones Written Again By A Sync
    public const int PageVersion = 3;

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

    // Microsoft's Own Page, Back Through Any Free Port
    public static BrowserSignIn<(string Token, string Name)> SignIn { get; } =
        new(
            "Microsoft",
            [0],
            query =>
                $"{s_login}/{Tenant}/oauth2/v2.0/authorize?client_id={ClientId}&{query}"
                + $"&scope={Uri.EscapeDataString(Scope)}&prompt=select_account",
            TradeAsync
        );

    // A Used Key Returns Renewed, Or Null Once Refused
    public static event Action<string, string?>? Renewed;

    // Small Requests And Headers, Clips Stream Outside This Limit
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

    // One Renewal At A Time, The Rest Share Its Key
    private static readonly SemaphoreSlim s_renewing = new(1, 1);

    // Only These Mean Signing In Again, Anything Else Passes
    private static readonly string[] s_signedOut =
    [
        "invalid_grant",
        "interaction_required",
        "login_required",
        "consent_required",
    ];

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

    // LetsClip Links To Its Repository, The Page Names The Clip
    private const string Card =
        $$"""{"version":"1.0","type":"video","provider_name":"LetsClip","provider_url":"{{AppInfo.RepositoryUrl}}"}""";

    // Exit Ends Every Download, Each Deleting Its Unfinished File
    private static readonly CancellationTokenSource s_downloadsEnd = new();
    private static int s_downloads;

    public static bool IsDownloading => Volatile.Read(ref s_downloads) > 0;

    static CloudUpload()
    {
        Debug.Assert(SelfTestPasses());
    }

    private static string TokenUrl => $"{s_login}/{Tenant}/oauth2/v2.0/token";

    private static async Task<(string Token, string Name)?> TradeAsync(
        KeyValuePair<string, string>[] form,
        CancellationToken cancel
    )
    {
        // The Code Becomes A Lasting Key And The Account's Name
        return await TokensAsync(form, cancel) is { RefreshToken: { } key } tokens
            ? (key, NameOf(tokens.IdToken))
            : null;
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
        Func<string, bool> keep,
        CancellationToken cancel
    )
    {
        // Clip, Pictures, Card, Then Page, Under A Name Nobody Guesses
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
            var poster = page.Poster is null ? null : $"{link}.jpg";

            // Left Over Until Its Page Lands
            stranded = link;
            CloudLeftovers.Begin(link);

            // One Bar Over The Clip And Its Lighter Copy
            var light = page.Preview is { } lighter ? new FileInfo(lighter).Length : 0;
            var total = (double)(bytes + light);
            var status = await PutAsync(
                access,
                $"{link}.mp4",
                () => new DiscordPost.Upload(file, fraction => sent(fraction * bytes / total)),
                "video/mp4",
                Lasting,
                cancel
            );

            if (page.Preview is { } preview)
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

            if (page.Poster is { } still)
            {
                status ??= await PutPictureAsync(access, link, ".jpg", still, cancel);
            }

            foreach (var (suffix, picture) in pictures)
            {
                status ??= await PutPictureAsync(access, link, suffix, picture, cancel);
            }

            var html = PageOf(page, link, poster, page.Preview is not null);
            status ??= await PutPageAsync(access, link, html, cancel);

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
                return (null, "The clip's details could not be saved this time");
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
            // A Piece May Still Land, So A Sync Removes All
            if (stranded is not null)
            {
                CloudLeftovers.Leave(stranded);
            }
        }
    }

    public static async Task<string?> RemoveAsync(string token, string link)
    {
        // Only Our Storage's Links Are Deleted, Others Just Forgotten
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

            // The Video First, Its Page Last
            string[] parts =
            [
                $"{link}.mp4",
                link + PreviewSuffix,
                $"{link}.jpg",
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

                // No Way Back From Here, Cut Short It Ends Later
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

        // Its Video Is Gone, A Sync Removes The Rest
        return begun ? null : problem;
    }

    private static async Task<HttpStatusCode?> DeleteAsync(string access, string part)
    {
        // Null Once Gone, However It Went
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
        // Passing Trouble Is Asked Again, A Refusal Stands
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
                )
            {
                // A Dropped Line, Asked Again Below
            }

            await Task.Delay(TimeSpan.FromSeconds(attempt), cancel);
        }
    }

    public static void EndDownloads()
    {
        s_downloadsEnd.Cancel();
    }

    public static async Task<string?> DownloadAsync(string link, string target, DateTime written)
    {
        // Beside Its Details Again, With Its Old Write Time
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

            var page = GalleryPage(await ThemeAsync());
            var refused = await PutAsync(
                access,
                GalleryUrl,
                () => Packed(page),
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

    private static string GalleryPage(string theme)
    {
        // Built From The App's Own Styles, Icons And Preview
        static string FontOf(string name) =>
            $"data:font/woff2;base64,{Convert.ToBase64String(Embedded(name))}";
        var look = TextOf("Look.css")
            .Replace(
                "../Fonts/Nunito-Latin.woff2",
                FontOf("Nunito-Latin.woff2"),
                StringComparison.Ordinal
            )
            .Replace(
                "../Fonts/Nunito-LatinExt.woff2",
                FontOf("Nunito-LatinExt.woff2"),
                StringComparison.Ordinal
            );
        (string Place, string Text)[] parts =
        [
            (
                "__STYLES__",
                TextOf("MudBlazor.min.css") + look + TextOf("LetsClip.css") + TextOf("Clips.css")
            ),
            ("__THEME__", theme),
            ("__PREVIEW__", TextOf("Preview.js")),
            ("__COPIED__", CopiedText),
            ("__GAME__", Icons.Material.Rounded.SportsEsports),
            ("__MONITOR__", Icons.Material.Rounded.Monitor),
            ("__SHARE__", Icons.Material.Rounded.Share),
            ("__LINK__", Icons.Material.Rounded.Link),
            ("__PLAY__", Icons.Material.Rounded.PlayArrow),
            ("__CLOUD__", Icons.Material.Rounded.Cloud),
            ("__OFFLINE__", Icons.Material.Rounded.CloudOff),
            ("__CLIPS__", Icons.Material.Rounded.VideoLibrary),
            ("__DONE__", Icons.Material.Rounded.CheckCircle),
            ("__WARNING__", Icons.Material.Rounded.Warning),
            ("__TENANT__", Tenant),
            ("__CLIENT__", ClientId),
            ("__SCOPE__", Scope),
            ("__LOGIN__", s_login),
        ];
        return parts.Aggregate(TextOf("Gallery.html"), (page, part) =>
            page.Replace(part.Place, part.Text, StringComparison.Ordinal)
        );
    }

    private static string TextOf(string name)
    {
        return Encoding.UTF8.GetString(Embedded(name));
    }

    private static byte[] Embedded(string name)
    {
        using var stream = typeof(CloudUpload).Assembly.GetManifestResourceStream(name)!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static async Task<string> ThemeAsync()
    {
        // The Theme's Colours And Sizes As The App Gets Them
        await using var services = new ServiceCollection()
            .AddSingleton<IJSRuntime, NoScript>()
            .AddSingleton(typeof(ILogger<>), typeof(NullLogger<>))
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var theme = ParameterView.FromDictionary(
            new Dictionary<string, object?>
            {
                [nameof(MudThemeProvider.Theme)] = AppTheme.Custom,
                [nameof(MudThemeProvider.IsDarkMode)] = true,
                [nameof(MudThemeProvider.DefaultScrollbar)] = true,
            }
        );
        return await renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<MudThemeProvider>(theme)).ToHtmlString()
        );
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? arguments)
        {
            return default;
        }

        public ValueTask<TValue> InvokeAsync<TValue>(
            string identifier,
            CancellationToken cancellationToken,
            object?[]? arguments
        )
        {
            return default;
        }
    }

    private static ByteArrayContent Packed(string page)
    {
        // Kept Packed, Browsers Unpack It, A Fifth Of The Size
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.SmallestSize))
        {
            zip.Write(Encoding.UTF8.GetBytes(page));
        }

        var content = new ByteArrayContent(packed.ToArray());
        content.Headers.ContentEncoding.Add("gzip");
        return content;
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

    private static async Task<HttpStatusCode?> PutPageAsync(
        string access,
        string link,
        string page,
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
                () => new StringContent(page),
                "text/html; charset=utf-8",
                Changing,
                cancel,
                PageVersion
            );
    }

    public static async Task<bool> RewritePageAsync(
        string token,
        string link,
        CloudPage page,
        string details,
        CancellationToken cancel
    )
    {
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
            using var old = await s_client.GetAsync(
                link,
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
                // Removed Meanwhile, Or No Page, Never Written Over
                return true;
            }

            if (
                !old.IsSuccessStatusCode
                || (poster is null && still.StatusCode != HttpStatusCode.NotFound)
            )
            {
                // Storage Hiccuped, A Guess Would Lose Its Card
                s_logger.Warn(
                    $"Failed To Read A Cloud Page: Status={(int)old.StatusCode}, Still={(int)still.StatusCode}"
                );
                return false;
            }

            var html = await old.Content.ReadAsStringAsync(cancel);
            var previewed = html.Contains(link + PreviewSuffix, StringComparison.Ordinal);
            if (
                SizeOf(html, "width") is > 0 and var width
                && SizeOf(html, "height") is > 0 and var height
            )
            {
                page = page with { Width = width, Height = height };
            }

            var written = PageOf(page, link, poster, previewed);
            var status = await PutPageAsync(access, link, written, cancel);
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
        Func<HttpContent> content,
        string type,
        string cache,
        CancellationToken cancel,
        int? version = null
    )
    {
        // One Blob, Null Once Stored, Else Storage's Answer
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

                body.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
                using var stored = body is DiscordPost.Upload upload
                    ? await DiscordPost.SendAsync(put, upload, cancel)
                    : await s_client.SendAsync(put, cancel);
                return stored.IsSuccessStatusCode ? null : stored.StatusCode;
            },
            cancel
        );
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

    // What GalleryPage Must Fill, Every One
    [GeneratedRegex("__[A-Z]+__")]
    private static partial Regex Placeholder();

    private static bool SelfTestPasses()
    {
        // {"name":"Pool"} In An ID Token's Middle
        Dictionary<string, CloudBlob> listed = [];
        var recorded = new DateTimeOffset(new DateTime(2026, 12, 10, 14, 5, 0, DateTimeKind.Local));
        return NameOf("e30.eyJuYW1lIjoiUG9vbCJ9.c2ln") == "Pool"
            && NameOf("broken") == "Signed In"
            && NameOf(null) == "Signed In"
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
            && page.Contains("content=\"10th of December 2026 at 14h05\"", StringComparison.Ordinal)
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
            && GalleryPage("") is var gallery
            && gallery.Contains(ClientId, StringComparison.Ordinal)
            && !Placeholder().IsMatch(gallery)
            && !gallery.Contains("../Fonts", StringComparison.Ordinal)
            && ListedIn(XDocument.Parse("<EnumerationResults><Blobs /></EnumerationResults>"), [])
                == ""
            && ListedIn(XDocument.Parse("<Error><Code>AuthenticationFailed</Code></Error>"), [])
                is null;
    }
}
