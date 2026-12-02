using System.Buffers.Text;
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
using LetsClip.Data.Helpers;
using LetsClip.Services.Media;
using NLog;

namespace LetsClip.Services.Integration;

// What A Link's Page Shows, Its Preview In Discord Too
public sealed record CloudPage(string Title, string? Poster, int Width, int Height);

// Signed In With Microsoft, Clips Go Straight To The Owner's Storage
public static class CloudUpload
{
    public const double LongestSeconds = 30;

    public const string TooLong = "Cloud takes clips up to 30s";

    public const string CopiedText = "Link copied, paste it anywhere with Ctrl+V";

    public const string AlreadyThere = "This clip is in the cloud already, Copy Link shares it";

    public static bool Fits(double seconds)
    {
        // A Frame Over Still Counts As 30 Seconds
        return seconds <= LongestSeconds + 0.05;
    }

    private const string SignInAgain = "Sign in to the cloud again in Settings";

    private const string Unreachable = "The cloud could not be reached, try again";

    private const string Refused = "The cloud refused, check the account in Settings";

    // The Storage Answers In This Version's Words
    private const string StorageVersion = "2021-08-06";

    // The Owner's Tenant And The LetsClip App Registered In It
    private const string Tenant = "59163363-79db-4c9d-a5d8-7babebfec208";

    private const string ClientId = "93df7062-b955-4be3-8358-dc247b8f5e47";

    private const string Scope =
        "https://storage.azure.com/user_impersonation openid profile offline_access";

    // Ponytail: LETSCLIP_CLOUD Points Both At A Local Stand In For Tests
    private static readonly string? s_standIn = Environment.GetEnvironmentVariable(
        "LETSCLIP_CLOUD"
    );

    private static readonly string s_login = s_standIn ?? "https://login.microsoftonline.com";

    private static readonly string s_storage = s_standIn
        ?? "https://poolfullofmilk.blob.core.windows.net";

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

    // A Key Used Comes Back Renewed, Or Null Once It Stopped Working
    public static event Action<string, string?>? Renewed;

    // A Full Quality Clip Takes Its Time
    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromMinutes(10) };

    private static readonly TimeSpan s_signInTime = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_requestTime = TimeSpan.FromSeconds(2);

    // How Long The Port Still Answers Once Signing In Ended
    private static readonly TimeSpan s_linger = TimeSpan.FromMinutes(5);

    private sealed record Tokens(
        string? AccessToken,
        string? RefreshToken,
        string? IdToken,
        string? Error
    );

    static CloudUpload()
    {
        Debug.Assert(SelfTestPasses());
    }

    private static string TokenUrl => $"{s_login}/{Tenant}/oauth2/v2.0/token";

    public static Task<(string Token, string Name)?> SignInAsync(Action<string> open)
    {
        // Every Browser Tab Of This Sign In Reaches The Same Port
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
        // Microsoft Signs In, Then Hands This Port A Code To Trade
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

        // Explorer Cuts A Link At 260 Characters, This Port Sends It On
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
                    s_logger.Warn($"Failed To Sign In To The Cloud, {reason}");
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
                    signedIn is { } account
                        ? $"Signed In To The Cloud As {account.Name}"
                        : "Failed To Sign In To The Cloud, No Key"
                );
                return signedIn;
            }
        }
        catch (OperationCanceledException)
        {
            s_logger.Info("Failed To Sign In To The Cloud, Nobody Finished In 5 Minutes");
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
        // The Code Becomes A Key That Lasts, And The Account's Name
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
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            s_logger.Warn($"Failed To Sign In To The Cloud {exception.GetType().Name}");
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
        Action<double> sent,
        CancellationToken cancel
    )
    {
        // Clip, Still, Card, Then Page, Under A Name Nobody Guesses
        var size = Formatter.FormatSize(new FileInfo(file).Length);
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return (null, SignInAgain);
            }

            var link =
                $"{s_storage}/clips/{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(12))}";
            var poster = page.Poster is null ? null : $"{link}.jpg";
            var status = await PutAsync(
                access,
                $"{link}.mp4",
                new DiscordPost.Upload(file, sent),
                "video/mp4",
                cancel
            );
            if (page.Poster is { } still)
            {
                status ??= await PutAsync(
                    access,
                    $"{link}.jpg",
                    new StreamContent(File.OpenRead(still)),
                    "image/jpeg",
                    cancel
                );
            }

            status ??= await PutAsync(
                access,
                $"{link}.json",
                new StringContent(CardOf(page)),
                "application/json; charset=utf-8",
                cancel
            );
            status ??= await PutAsync(
                access,
                link,
                new StringContent(PageOf(page, link, poster)),
                "text/html; charset=utf-8",
                cancel
            );

            if (status is { } refused)
            {
                s_logger.Warn($"Failed To Store A Clip In The Cloud, {(int)refused}");
                return (
                    null,
                    refused is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        ? Refused
                        : Unreachable
                );
            }

            s_logger.Info($"Uploaded {Path.GetFileName(file)} To The Cloud, {size}");
            return (link, null);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException or JsonException
                || (exception is TaskCanceledException && !cancel.IsCancellationRequested)
            )
        {
            s_logger.Warn($"Failed To Upload To The Cloud {exception.GetType().Name}");
            return (null, Unreachable);
        }
    }

    public static async Task<string?> RemoveAsync(string token, string link)
    {
        // Only Our Storage's Links Are Deleted, Others Just Forgotten
        if (!link.StartsWith($"{s_storage}/clips/", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            if (await AccessAsync(token, CancellationToken.None) is not { } access)
            {
                return SignInAgain;
            }

            // A Page Takes Clip, Still And Card, Old Links Alone
            string[] parts = IsPage(link)
                ? [link, $"{link}.mp4", $"{link}.jpg", $"{link}.json"]
                : [link];
            foreach (var part in parts)
            {
                using var delete = new HttpRequestMessage(HttpMethod.Delete, part);
                delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
                delete.Headers.Add("x-ms-version", StorageVersion);
                using var answer = await s_client.SendAsync(delete);
                if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.NotFound)
                {
                    s_logger.Warn(
                        $"Failed To Remove A Clip From The Cloud, {(int)answer.StatusCode}"
                    );
                    return
                        answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                        ? Refused
                        : Unreachable;
                }
            }

            s_logger.Info($"Removed {Path.GetFileName(new Uri(link).LocalPath)} From The Cloud");
            return null;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            s_logger.Warn($"Failed To Remove A Clip From The Cloud {exception.GetType().Name}");
            return Unreachable;
        }
    }

    public static async Task<string?> DownloadAsync(string link, string target, DateTime written)
    {
        // Beside Its Details Again, With Its Old Write Time
        var temporary = ClipLibrary.PartialPathIn(Path.GetDirectoryName(target) ?? "");
        try
        {
            using (
                var answer = await s_client.GetAsync(
                    VideoOf(link),
                    HttpCompletionOption.ResponseHeadersRead
                )
            )
            {
                if (!answer.IsSuccessStatusCode)
                {
                    s_logger.Warn($"Failed To Download A Clip, {(int)answer.StatusCode}");
                    return Unreachable;
                }

                await using var file = File.Create(temporary);
                await answer.Content.CopyToAsync(file);
            }

            File.SetLastWriteTimeUtc(temporary, written);
            File.Move(temporary, target);
            s_logger.Info($"Downloaded {Path.GetFileName(target)} From The Cloud");
            return null;
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or UnauthorizedAccessException
                        or TaskCanceledException
            )
        {
            s_logger.Warn($"Failed To Download A Clip {exception.GetType().Name}");
            return Unreachable;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task<string?> AccessAsync(string token, CancellationToken cancel)
    {
        // The Lasting Key Buys A Storage Key, Renewed Or Signed Out
        var tokens = await TokensAsync(
            [new("grant_type", "refresh_token"), new("refresh_token", token)],
            cancel
        );
        if (tokens is not { AccessToken: { } access })
        {
            s_logger.Warn($"Failed To Reach The Cloud, {tokens?.Error ?? "No Key"}");
            Renewed?.Invoke(token, null);
            return null;
        }

        if (tokens.RefreshToken is { } renewed)
        {
            Renewed?.Invoke(token, renewed);
        }

        return access;
    }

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

    private static bool IsPage(string link)
    {
        // Links Before v2.1.3 Were The Clip Itself
        return !Path.HasExtension(new Uri(link).AbsolutePath);
    }

    public static string VideoOf(string link)
    {
        return IsPage(link) ? $"{link}.mp4" : link;
    }

    private static async Task<HttpStatusCode?> PutAsync(
        string access,
        string link,
        HttpContent content,
        string type,
        CancellationToken cancel
    )
    {
        // One Blob, Null Once Stored, Else Storage's Answer
        using var put = new HttpRequestMessage(HttpMethod.Put, link) { Content = content };
        put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        put.Headers.Add("x-ms-blob-type", "BlockBlob");
        put.Headers.Add("x-ms-version", StorageVersion);
        put.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        using var stored = await s_client.SendAsync(put, cancel);
        return stored.IsSuccessStatusCode ? null : stored.StatusCode;
    }

    private static string PageOf(CloudPage page, string link, string? poster)
    {
        // No Linked Title, The Card Names The Clip
        static string Tag(string property, string value) =>
            $"<meta property=\"{property}\" content=\"{WebUtility.HtmlEncode(value)}\">";
        var title = WebUtility.HtmlEncode(page.Title);
        string?[] tags =
        [
            Tag("og:site_name", "LetsClip"),
            $"<link rel=\"alternate\" type=\"application/json+oembed\" href=\"{link}.json\">",
            Tag("og:type", "video.other"),
            Tag("og:url", link),
            poster is null ? null : Tag("og:image", poster),
            Tag("og:video", $"{link}.mp4"),
            Tag("og:video:secure_url", $"{link}.mp4"),
            Tag("og:video:type", "video/mp4"),
            Tag("og:video:width", page.Width.ToString(CultureInfo.InvariantCulture)),
            Tag("og:video:height", page.Height.ToString(CultureInfo.InvariantCulture)),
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

    private static string CardOf(CloudPage page)
    {
        // LetsClip Links To Its Repository, The Name Plain
        return JsonSerializer.Serialize(
            new Dictionary<string, string>
            {
                ["version"] = "1.0",
                ["type"] = "video",
                ["provider_name"] = "LetsClip",
                ["provider_url"] = AppInfo.RepositoryUrl,
                ["author_name"] = page.Title,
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
            && PageOf(new("<b>\"x\"", null, 1920, 1080), "https://a.net/clips/Q", null) is var page
            && page.Contains("&lt;b&gt;&quot;x&quot;", StringComparison.Ordinal)
            && !page.Contains("<b>", StringComparison.Ordinal)
            && page.Contains("content=\"https://a.net/clips/Q.mp4\"", StringComparison.Ordinal)
            && page.Contains("href=\"https://a.net/clips/Q.json\"", StringComparison.Ordinal)
            && !page.Contains("og:title", StringComparison.Ordinal)
            && !page.Contains("og:image", StringComparison.Ordinal)
            && CardOf(new("<b>", null, 1920, 1080))
                .Contains(
                    "\"provider_url\":\"https://github.com/poolfullofmilk/LetsClip\"",
                    StringComparison.Ordinal
                );
    }
}
