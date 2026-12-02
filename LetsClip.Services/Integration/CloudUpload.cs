using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using LetsClip.Data.Helpers;
using NLog;

namespace LetsClip.Services.Integration;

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
        using var listener = new TcpListener(IPAddress.Loopback, 0);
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
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(waiting.Token);
                await using var stream = client.GetStream();

                // A Browser's Spare Connection Says Nothing, Dropped Soon
                using var reading = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
                reading.CancelAfter(s_requestTime);
                string line;
                try
                {
                    line = await RequestLineAsync(stream, reading.Token);
                }
                catch (Exception exception)
                    when (exception is IOException
                        || (
                            exception is OperationCanceledException
                            && !waiting.IsCancellationRequested
                        )
                    )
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
                    await AnswerAsync(stream, $"Signing in failed: {reason}", waiting.Token);
                    s_logger.Warn($"Failed To Sign In To The Cloud, {reason}");
                    return null;
                }

                var signedIn = query["code"] is { Length: > 0 } code
                    ? await TradeAsync(code, redirect, verifier, waiting.Token)
                    : null;
                await AnswerAsync(
                    stream,
                    signedIn is null
                        ? "Signing in did not finish, try again in LetsClip"
                        : "LetsClip is signed in, you can close this tab",
                    waiting.Token
                );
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
        Action<double> sent,
        CancellationToken cancel
    )
    {
        // A Fresh Key For Storage, Then The Clip Under A Name Nobody Guesses
        var size = Formatter.FormatSize(new FileInfo(file).Length);
        try
        {
            if (await AccessAsync(token, cancel) is not { } access)
            {
                return (null, SignInAgain);
            }

            var name = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var link = $"{s_storage}/clips/{name}{Path.GetExtension(file).ToLowerInvariant()}";
            using var put = new HttpRequestMessage(HttpMethod.Put, link)
            {
                Content = new DiscordPost.Upload(file, sent),
            };
            put.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            put.Headers.Add("x-ms-blob-type", "BlockBlob");
            put.Headers.Add("x-ms-version", StorageVersion);
            put.Content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeOf(file));
            using var stored = await s_client.SendAsync(put, cancel);
            if (!stored.IsSuccessStatusCode)
            {
                s_logger.Warn($"Failed To Store A Clip In The Cloud, {(int)stored.StatusCode}");
                return (
                    null,
                    stored.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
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
        // Gone From Storage, Already Gone Counts, The Clip Stays Here
        // A Link Elsewhere Is Not Ours To Delete, Only Forgotten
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

            using var delete = new HttpRequestMessage(HttpMethod.Delete, link);
            delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            delete.Headers.Add("x-ms-version", StorageVersion);
            using var answer = await s_client.SendAsync(delete);
            if (!answer.IsSuccessStatusCode && answer.StatusCode != HttpStatusCode.NotFound)
            {
                s_logger.Warn($"Failed To Remove A Clip From The Cloud, {(int)answer.StatusCode}");
                return answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? Refused
                    : Unreachable;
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

    private static string MediaTypeOf(string file)
    {
        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".ogg" => "audio/ogg",
            ".m4a" => "audio/mp4",
            _ => "video/mp4",
        };
    }

    private static async Task<string> RequestLineAsync(Stream stream, CancellationToken token)
    {
        // The First Line Alone, Never More Than A Few Kilobytes
        var line = new StringBuilder();
        var buffer = new byte[1];
        while (line.Length < 8192 && await stream.ReadAsync(buffer, token) == 1)
        {
            if (buffer[0] == '\n')
            {
                break;
            }

            line.Append((char)buffer[0]);
        }

        return line.ToString().TrimEnd('\r');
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
        }
        catch (IOException)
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
            && MediaTypeOf("a.OGG") == "audio/ogg"
            && MediaTypeOf("a.mp4") == "video/mp4";
    }
}
