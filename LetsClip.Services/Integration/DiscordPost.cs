using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LetsClip.Data.Helpers;
using NLog;

namespace LetsClip.Services.Integration;

public static partial class DiscordPost
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // An Upload Up To A Server's Limit Takes Its Time
    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromMinutes(10) };

    static DiscordPost()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static string? WebhookOf(string? text)
    {
        // Only Discord's Own Webhook Links, Nothing Else Is Sent Anything
        var trimmed = text?.Trim() ?? "";
        return WebhookLink().IsMatch(trimmed) ? trimmed : null;
    }

    public static async Task<string?> NameOfAsync(string webhook, CancellationToken token)
    {
        // The Webhook's Own Name, Null When Discord Refuses It
        using var request = new HttpRequestMessage(HttpMethod.Get, webhook);
        request.Headers.UserAgent.ParseAdd(AppInfo.DisplayName);
        using var response = await s_client.SendAsync(request, token);
        if (!response.IsSuccessStatusCode)
        {
            s_logger.Warn($"Failed To Connect A Discord Webhook, {(int)response.StatusCode}");
            return null;
        }

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return json.RootElement.TryGetProperty("name", out var name)
            ? name.GetString() ?? "Discord"
            : "Discord";
    }

    public static async Task<(bool TooBig, string? Problem)> PostAsync(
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
                // A Name Typed With @everyone Never Pings Anyone
                content.Add(
                    new StringContent(
                        JsonSerializer.Serialize(
                            new
                            {
                                content = message,
                                allowed_mentions = new { parse = Array.Empty<string>() },
                            }
                        ),
                        Encoding.UTF8,
                        "application/json"
                    ),
                    "payload_json"
                );
            }

            var attached = new Upload(file, sent);
            attached.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(attached, "files[0]", Path.GetFileName(file));
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{webhook}?wait=true")
            {
                Content = content,
            };
            request.Headers.UserAgent.ParseAdd(AppInfo.DisplayName);
            using var response = await s_client.SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                s_logger.Info($"Posted {Path.GetFileName(file)} To Discord, {size}");
                return (false, null);
            }

            s_logger.Warn(
                $"Failed To Post {Path.GetFileName(file)} To Discord, {(int)response.StatusCode}, {size}"
            );
            return response.StatusCode switch
            {
                HttpStatusCode.RequestEntityTooLarge => (true, "Too big for this Discord server"),
                HttpStatusCode.NotFound or HttpStatusCode.Unauthorized => (
                    false,
                    "The Discord channel's link stopped working, connect it again in Settings"
                ),
                HttpStatusCode.TooManyRequests => (
                    false,
                    "Discord asked to wait, try again in a moment"
                ),
                _ => (false, "Discord did not take the clip, try again"),
            };
        }
        catch (Exception exception)
            when (exception is HttpRequestException or IOException
                || (exception is TaskCanceledException && !token.IsCancellationRequested)
            )
        {
            // Offline Or Slow, Nothing Was Posted
            s_logger.Warn(
                $"Failed To Post {Path.GetFileName(file)} To Discord {exception.GetType().Name}, {size}"
            );
            return (false, "Discord could not be reached, try again");
        }
    }

    private sealed class Upload(string file, Action<double> sent) : HttpContent
    {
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
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                done += read;
                if (done * 100 / source.Length is var percent && percent != shown)
                {
                    shown = percent;
                    sent(percent / 100.0);
                }
            }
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
