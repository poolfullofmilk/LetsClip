using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using NLog;

namespace LetsClip.Services.Integration;

public static partial class DiscordPost
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // Sign In, Links And Cards, All Small Answers
    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromSeconds(30) };

    // An Upload Has No Fixed Limit, A Stall Ends It
    private static readonly HttpClient s_uploads = new() { Timeout = Timeout.InfiniteTimeSpan };

    // Discord Drew Every Card Tested Within 10 Seconds
    private static readonly TimeSpan s_cardWait = TimeSpan.FromSeconds(30);

    // The Owner's Public Application, It Has No Secret
    private const string ClientId = "1581473135918588007";

    // Ponytail: LETSCLIP_CLOUD Points Signing In At A Test Stand In
    private static readonly string s_api = Environment.GetEnvironmentVariable("LETSCLIP_CLOUD")
        ?? "https://discord.com/api";

    // Its Page Asks The Channel, Back Through These Ports
    // Discord Names No Channel, Guilds Names Its Server
    public static BrowserSignIn<(string Webhook, string? Server, string? Channel)> SignIn { get; } =
        new(
            "Discord",
            [47611, 47612, 47613],
            query =>
                $"{s_api}/oauth2/authorize?client_id={ClientId}&{query}&scope=webhook.incoming%20guilds",
            TradeAsync
        );

    // A Link Discord No Longer Knows, Nothing More Goes There
    public static event Action<string>? Gone;

    static DiscordPost()
    {
        // Every Request Names Its App, As Discord Asks
        s_client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.DisplayName);
        s_uploads.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.DisplayName);
        Debug.Assert(SelfTestPasses());
    }

    public static string? WebhookOf(string? text)
    {
        // Only Discord's Own Webhook Links, Nothing Else Is Sent Anything
        var trimmed = text?.Trim() ?? "";
        return WebhookLink().IsMatch(trimmed) ? trimmed : null;
    }

    public static async Task RemoveAsync(string webhook)
    {
        // Each Sign In Makes A New One, The Last Goes
        try
        {
            // Only One Made By LetsClip, A Link Once Pasted Stays
            using var found = JsonDocument.Parse(await s_client.GetStringAsync(webhook));
            if (TextOf(found.RootElement, "application_id") != ClientId)
            {
                return;
            }

            using var answer = await s_client.DeleteAsync(webhook);
            s_logger.Info($"Removed A Discord Webhook: Status={(int)answer.StatusCode}");
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Offline It Stays In The Channel's Settings
            s_logger.Warn($"Failed To Remove A Discord Webhook: Error={exception.GetType().Name}");
        }
    }

    private static string? TextOf(JsonElement json, string name)
    {
        return
            json.ValueKind == JsonValueKind.Object
            && json.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static async Task<string?> ServerNameAsync(
        string access,
        string server,
        CancellationToken cancel
    )
    {
        // Unnamed It Still Connects
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                $"{s_api}/v10/users/@me/guilds"
            );
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var answer = await s_client.SendAsync(request, cancel);
            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(cancel));
            return json.RootElement.ValueKind == JsonValueKind.Array
                ? json
                    .RootElement.EnumerateArray()
                    .Where(guild => TextOf(guild, "id") == server)
                    .Select(guild => TextOf(guild, "name"))
                    .FirstOrDefault()
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            s_logger.Warn($"Failed To Name A Discord Server: Error={exception.GetType().Name}");
            return null;
        }
    }

    private static async Task<(string Webhook, string? Server, string? Channel)?> TradeAsync(
        KeyValuePair<string, string>[] form,
        CancellationToken cancel
    )
    {
        // The Code Becomes A Webhook In The Channel Picked There
        using var content = new FormUrlEncodedContent([.. form, new("client_id", ClientId)]);
        using var answer = await s_client.PostAsync($"{s_api}/oauth2/token", content, cancel);
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(cancel));
        if (
            !json.RootElement.TryGetProperty("webhook", out var made)
            || WebhookOf(TextOf(made, "url")) is not { } webhook
        )
        {
            s_logger.Warn($"Failed To Make A Discord Webhook: Status={(int)answer.StatusCode}");
            return null;
        }

        return TextOf(made, "guild_id") is { } server && TextOf(made, "channel_id") is { } channel
            ? (
                webhook,
                TextOf(json.RootElement, "access_token") is { } access
                    ? await ServerNameAsync(access, server, cancel)
                    : null,
                $"https://discord.com/channels/{server}/{channel}"
            )
            : (webhook, null, null);
    }

    public static async Task<(PostAnswer Answer, TimeSpan? Wait)> PostAsync(
        string webhook,
        string file,
        string? message,
        Action<double> sent,
        CancellationToken token
    )
    {
        // The File, With The Clip's Name When It Has One
        var size = Formatter.FormatSize(new FileInfo(file).Length);
        try
        {
            using var content = new MultipartFormDataContent();
            if (message is not null)
            {
                content.Add(Payload(message), "payload_json");
            }

            var attached = new Upload(file, sent);
            attached.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(attached, "files[0]", Path.GetFileName(file));
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{webhook}?wait=true")
            {
                Content = content,
            };
            using var response = await SendAsync(request, attached, token);
            if (response.IsSuccessStatusCode)
            {
                s_logger.Info(
                    $"Uploaded A Clip To Discord: Clip={Path.GetFileName(file)}, Size={size}"
                );
                return (PostAnswer.Sent, null);
            }

            // Too Big Is Expected, A Smaller Fit Follows
            if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge)
            {
                s_logger.Info(
                    $"Found A Clip Too Big For Discord: Clip={Path.GetFileName(file)}, Size={size}"
                );
            }
            else
            {
                s_logger.Warn(
                    $"Failed To Upload A Clip To Discord: Clip={Path.GetFileName(file)}, Status={(int)response.StatusCode}, Size={size}"
                );
            }

            return AnswerOf(response, webhook);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException
                || (exception is TaskCanceledException && !token.IsCancellationRequested)
            )
        {
            // Offline Or Slow, Counted As Not Posted
            s_logger.Warn(
                $"Failed To Upload A Clip To Discord: Clip={Path.GetFileName(file)}, Error={exception.GetType().Name}, Size={size}"
            );
            return (PostAnswer.Busy, null);
        }
    }

    public static async Task<(PostAnswer Answer, TimeSpan? Wait)> PostLinkAsync(
        string webhook,
        string link,
        string clip,
        CancellationToken token
    )
    {
        // The Cloud Link Alone, Discord Draws The Card
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{webhook}?wait=true")
            {
                Content = Payload(link),
            };
            using var response = await s_client.SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                s_logger.Info($"Sent A Cloud Link To Discord: Clip={clip}");
                // Already Buffered, Its Id Read Later Where Nothing Can Fail
                var sent = await response.Content.ReadAsStringAsync(token);
                _ = CheckCardAsync(webhook, sent, clip);
                return (PostAnswer.Sent, null);
            }

            s_logger.Warn(
                $"Failed To Send A Cloud Link To Discord: Clip={clip}, Status={(int)response.StatusCode}"
            );
            return AnswerOf(response, webhook);
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException
                || (exception is TaskCanceledException && !token.IsCancellationRequested)
            )
        {
            // Offline Or Slow, Counted As Not Posted
            s_logger.Warn(
                $"Failed To Send A Cloud Link To Discord: Clip={clip}, Error={exception.GetType().Name}"
            );
            return (PostAnswer.Busy, null);
        }
    }

    private static async Task CheckCardAsync(string webhook, string sent, string clip)
    {
        // Discord Draws Its Card Within Seconds, Its Absence Is Logged
        try
        {
            using var message = JsonDocument.Parse(sent);
            var id = message.RootElement.GetProperty("id").GetString();
            await Task.Delay(s_cardWait);
            using var answer = JsonDocument.Parse(
                await s_client.GetStringAsync($"{webhook}/messages/{id}")
            );
            var drawn = answer.RootElement.GetProperty("embeds").GetArrayLength() > 0;
            s_logger.Info(
                $"Checked A Cloud Link's Card On Discord: Clip={clip}, Card={(drawn ? "Drawn" : "Missing")}"
            );
        }
        catch (Exception exception)
        {
            // Only A Log Line, Never Worth A Failure
            s_logger.Debug(
                $"Failed To Check A Cloud Link's Card: Clip={clip}, Error={exception.GetType().Name}"
            );
        }
    }

    private static StringContent Payload(string content)
    {
        // A Name Typed With @everyone Never Pings Anyone
        return new StringContent(
            JsonSerializer.Serialize(
                new { content, allowed_mentions = new { parse = Array.Empty<string>() } }
            ),
            Encoding.UTF8,
            "application/json"
        );
    }

    private static (PostAnswer Answer, TimeSpan? Wait) AnswerOf(
        HttpResponseMessage response,
        string webhook
    )
    {
        // Too Big, Dead Link, Passing Trouble Or Plain No
        (PostAnswer Answer, TimeSpan? Wait) answer = response.StatusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => (PostAnswer.TooBig, null),
            HttpStatusCode.NotFound or HttpStatusCode.Unauthorized => (PostAnswer.Gone, null),
            HttpStatusCode.TooManyRequests => (PostAnswer.Busy, response.Headers.RetryAfter?.Delta),
            >= HttpStatusCode.InternalServerError => (PostAnswer.Busy, null),
            _ => (PostAnswer.Refused, null),
        };
        if (answer.Answer == PostAnswer.Gone)
        {
            Gone?.Invoke(webhook);
        }

        return answer;
    }

    internal static async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Upload upload,
        CancellationToken token
    )
    {
        // A Slow Line Finishes, A Stalled One Ends
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token, upload.Stalled);
        return await s_uploads.SendAsync(request, both.Token);
    }

    internal sealed class Upload(string file, Action<double> sent) : HttpContent
    {
        // Half A Minute Without A Byte, Two For The Answer
        private static readonly TimeSpan s_stall = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan s_answer = TimeSpan.FromMinutes(2);
        private readonly CancellationTokenSource _stall = new(s_stall);

        public CancellationToken Stalled => _stall.Token;

        protected override async Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken
        )
        {
            // Read In Pieces, Each Whole Percent Reported
            await using var source = File.OpenRead(file);
            var buffer = new byte[81920];
            var (done, shown) = (0L, -1L);
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                _stall.CancelAfter(s_stall);
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                done += read;
                if (done * 100 / source.Length is var percent && percent != shown)
                {
                    shown = percent;
                    sent(percent / 100.0);
                }
            }

            _stall.CancelAfter(s_answer);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            return SerializeToStreamAsync(stream, context, CancellationToken.None);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = new FileInfo(file).Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            _stall.Dispose();
            base.Dispose(disposing);
        }
    }

    // Discord's Own Hosts, A Numeric Id And A Token
    [GeneratedRegex(
        @"^https://(?:(?:canary|ptb)\.)?discord(?:app)?\.com/api/webhooks/\d{5,30}/[A-Za-z0-9_\-]{20,120}$"
    )]
    private static partial Regex WebhookLink();

    private static bool SelfTestPasses()
    {
        return WebhookOf(
                " https://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz_-1234 "
            )
                is not null
            && WebhookOf(
                "https://ptb.discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz"
            )
                is not null
            && WebhookOf(
                "https://discord.com.evil.example/api/webhooks/123456789012345678/abcdefghijklmnopqrstuv"
            )
                is null
            && WebhookOf(
                "http://discord.com/api/webhooks/123456789012345678/abcdefghijklmnopqrstuvwxyz"
            )
                is null
            && WebhookOf("https://discord.com/api/webhooks/123/abc") is null
            && WebhookOf(null) is null;
    }
}
