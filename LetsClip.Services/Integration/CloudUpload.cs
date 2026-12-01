using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using LetsClip.Data.Helpers;
using NLog;

namespace LetsClip.Services.Integration;

public static class CloudUpload
{
    public const double LongestSeconds = 30;

    public const string TooLong = "Cloud takes clips up to 30s";

    public const string CopiedText = "Link copied, paste it anywhere with Ctrl+V";

    public static bool Fits(double seconds)
    {
        // A Frame Over Still Counts As 30 Seconds
        return seconds <= LongestSeconds + 0.05;
    }

    private const string SignInAgain = "Sign in to the cloud again in Settings";

    private const string Unreachable = "The cloud could not be reached, try again";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // Ponytail: LETSCLIP_CLOUD Points Tests At A Local LetsWatch
    private static readonly string s_site = Environment.GetEnvironmentVariable("LETSCLIP_CLOUD")
        ?? "https://letswatch.one";

    // A Full Quality Clip Takes Its Time
    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromMinutes(10) };

    private static readonly TimeSpan s_signInTime = TimeSpan.FromMinutes(5);

    private sealed record Slot(string UploadUrl, string Link);

    static CloudUpload()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static async Task<(string Token, string Name)?> SignInAsync(
        Action<string> open,
        CancellationToken token
    )
    {
        // LetsWatch Signs In, Then Hands This Port The Key
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        open($"{s_site}/Account/LetsClip?port={port}&state={state}");
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token);
        waiting.CancelAfter(s_signInTime);
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(waiting.Token);
                await using var stream = client.GetStream();
                var query = QueryOf(await RequestLineAsync(stream, waiting.Token));
                var handed =
                    query?["state"] == state && query["token"] is { Length: > 0 } key
                        ? (key, query["name"] ?? "Signed In")
                        : ((string, string)?)null;
                await AnswerAsync(stream, handed is not null, waiting.Token);
                if (handed is { } signedIn)
                {
                    s_logger.Info($"Signed In To The Cloud As {signedIn.Item2}");
                    return signedIn;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            s_logger.Info("Failed To Sign In To The Cloud, Nobody Finished In 5 Minutes");
            return null;
        }
    }

    public static async Task<(string? Link, string? Problem)> UploadAsync(
        string token,
        string file,
        Action<double> sent,
        CancellationToken cancel
    )
    {
        // LetsWatch Hands Out A Write Link, Then Straight To Storage
        var size = Formatter.FormatSize(new FileInfo(file).Length);
        try
        {
            using var ask = new HttpRequestMessage(HttpMethod.Post, $"{s_site}/Api/Clips")
            {
                Content = JsonContent.Create(new { Name = Path.GetFileName(file) }),
            };
            ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var answer = await s_client.SendAsync(ask, cancel);
            if (answer.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                s_logger.Warn($"Failed To Upload To The Cloud, {(int)answer.StatusCode}");
                return (null, SignInAgain);
            }

            if (
                !answer.IsSuccessStatusCode
                || await answer.Content.ReadFromJsonAsync<Slot>(cancel) is not { } slot
            )
            {
                s_logger.Warn($"Failed To Upload To The Cloud, {(int)answer.StatusCode}");
                return (null, Unreachable);
            }

            using var put = new HttpRequestMessage(HttpMethod.Put, slot.UploadUrl)
            {
                Content = new DiscordPost.Upload(file, sent),
            };
            put.Headers.Add("x-ms-blob-type", "BlockBlob");
            put.Headers.Add("x-ms-version", "2021-08-06");
            put.Content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypeOf(file));
            using var stored = await s_client.SendAsync(put, cancel);
            if (!stored.IsSuccessStatusCode)
            {
                s_logger.Warn($"Failed To Store A Clip In The Cloud, {(int)stored.StatusCode}");
                return (null, Unreachable);
            }

            s_logger.Info($"Uploaded {Path.GetFileName(file)} To The Cloud, {size}");
            return (slot.Link, null);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException
                || (exception is TaskCanceledException && !cancel.IsCancellationRequested)
            )
        {
            s_logger.Warn($"Failed To Upload To The Cloud {exception.GetType().Name}");
            return (null, Unreachable);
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
        // GET /?state=..&token=.. HTTP/1.1
        var parts = line.Split(' ');
        return parts is ["GET", var target, ..] && target.IndexOf('?') is var mark and >= 0
            ? HttpUtility.ParseQueryString(target[(mark + 1)..])
            : null;
    }

    private static async Task AnswerAsync(Stream stream, bool signedIn, CancellationToken token)
    {
        var text = signedIn
            ? "LetsClip is signed in, you can close this tab"
            : "Nothing to do here";
        var page =
            $"<!doctype html><meta charset=utf-8><title>LetsClip</title><body style=\"background:#202020;color:#e0e0e0;font:16px 'Segoe UI',sans-serif;display:grid;place-items:center;height:100vh;margin:0\">{text}</body>";
        var body = Encoding.UTF8.GetBytes(page);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"
        );
        await stream.WriteAsync(head, token);
        await stream.WriteAsync(body, token);
    }

    private static bool SelfTestPasses()
    {
        return QueryOf("GET /?state=AB&token=x%2By&name=pool HTTP/1.1") is { } query
            && query["state"] == "AB"
            && query["token"] == "x+y"
            && QueryOf("GET /favicon.ico HTTP/1.1") is null
            && MediaTypeOf("a.OGG") == "audio/ogg"
            && MediaTypeOf("a.mp4") == "video/mp4";
    }
}
