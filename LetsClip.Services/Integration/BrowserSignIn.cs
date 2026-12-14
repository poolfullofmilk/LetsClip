using System.Buffers.Text;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using LetsShared.Desktop.Interop;
using NLog;

namespace LetsClip.Services.Integration;

public sealed class BrowserSignIn<T>(
    string service,
    int[] ports,
    Func<string, string> page,
    Func<KeyValuePair<string, string>[], CancellationToken, Task<T?>> trade
)
    where T : struct
{
    private static readonly Logger s_logger = LogManager.GetLogger("BrowserSignIn");

    private static readonly TimeSpan s_signInTime = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan s_requestTime = TimeSpan.FromSeconds(2);

    // How Long The Port Still Answers Once Signing In Ended
    private static readonly TimeSpan s_linger = TimeSpan.FromMinutes(5);

    // The Browser Tab And LetsClip Say It Alike, The Reason Is Logged
    private const string Unfinished = "Connecting did not finish, try again";

    static BrowserSignIn()
    {
        Debug.Assert(SelfTestPasses());
    }

    // The One Waiting, And The Page It Opened
    public Task<T?>? Running
    {
        get => field is { IsCompleted: false } running ? running : null;
        private set;
    }

    private string? _opened;

    // The Last Sign In Answering Late, Ended When A New One Starts
    private Task _lingering = Task.CompletedTask;
    private CancellationTokenSource _endLinger = new();

    public Task<T?> StartAsync()
    {
        // One At A Time, Asked Again It Reopens
        if (Running is { } running)
        {
            if (_opened is { } opened)
            {
                Explorer.Open(opened);
            }

            return running;
        }

        var signIn = SignInAsync();
        Running = signIn;
        return signIn;
    }

    private async Task<T?> SignInAsync()
    {
        // The Port The Last Sign In Still Holds Is Free Again
        await _endLinger.CancelAsync();
        await _lingering;
        _endLinger = new CancellationTokenSource();

        // The Service Signs In, Then Hands This Port A Code
        if (Listen() is not { } listener)
        {
            s_logger.Warn($"Failed To Sign In: Service={service}, Reason=No Free Port");
            return null;
        }

        var redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var state = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(
            SHA256.HashData(Encoding.ASCII.GetBytes(verifier))
        );
        var address = page(
            $"response_type=code&redirect_uri={Uri.EscapeDataString(redirect)}&state={state}"
                + $"&code_challenge={challenge}&code_challenge_method=S256"
        );

        // Explorer Cuts Links At 260 Characters, This Port Forwards
        _opened = $"{redirect}/";
        Explorer.Open(_opened);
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
                    await AnswerAsync(stream, $"Opening {service}", waiting.Token, address);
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
                    // Refused There, Said At Once Rather Than In 5 Minutes
                    var reason = query["error_description"]?.Split('\n')[0].Trim() ?? error;
                    ended = Unfinished;
                    await AnswerAsync(stream, ended, waiting.Token);
                    s_logger.Warn($"Failed To Sign In: Service={service}, Reason={reason}");
                    return null;
                }

                var signedIn = query["code"] is { Length: > 0 } code
                    ? await TradeAsync(code, redirect, verifier, waiting.Token)
                    : null;
                ended = signedIn is null
                    ? Unfinished
                    : "LetsClip is connected, you can close this tab";
                await AnswerAsync(stream, ended, waiting.Token);
                s_logger.Info(
                    signedIn is null
                        ? $"Failed To Sign In: Service={service}, Reason=No Key"
                        : $"Signed In: Service={service}"
                );
                return signedIn;
            }
        }
        catch (OperationCanceledException)
        {
            s_logger.Info(
                $"Failed To Sign In: Service={service}, Reason=Nobody Finished In 5 Minutes"
            );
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
                _lingering = AnswerLateAsync(listener, ended, _endLinger.Token);
            }
        }
    }

    private TcpListener? Listen()
    {
        // Every Tab Of This Sign In Reaches One Port
        foreach (var port in ports)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start();
                return listener;
            }
            catch (SocketException)
            {
                // Taken By Another App Or An Earlier Sign In
                listener.Dispose();
            }
        }

        return null;
    }

    private static async Task AnswerLateAsync(
        TcpListener listener,
        string text,
        CancellationToken ended
    )
    {
        // Edge Resends On A Spare Socket After The Answer
        using var lingering = CancellationTokenSource.CreateLinkedTokenSource(ended);
        lingering.CancelAfter(s_linger);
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

    private async Task<T?> TradeAsync(
        string code,
        string redirect,
        string verifier,
        CancellationToken cancel
    )
    {
        // The Code Becomes What The Service Hands Out For It
        try
        {
            return await trade(
                [
                    new("grant_type", "authorization_code"),
                    new("code", code),
                    new("redirect_uri", redirect),
                    new("code_verifier", verifier),
                ],
                cancel
            );
        }
        catch (Exception exception)
            when (exception is HttpRequestException or JsonException
                || (exception is TaskCanceledException && !cancel.IsCancellationRequested)
            )
        {
            s_logger.Warn(
                $"Failed To Sign In: Service={service}, Error={exception.GetType().Name}"
            );
            return null;
        }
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

    private static NameValueCollection? QueryOf(string line)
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
        return QueryOf("GET /?state=AB&code=x%2By HTTP/1.1") is { } query
            && query["state"] == "AB"
            && query["code"] == "x+y"
            && QueryOf("GET /favicon.ico HTTP/1.1") is null;
    }
}
