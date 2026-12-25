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

    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly HttpClient s_uploads = new() { Timeout = Timeout.InfiniteTimeSpan };

    private const string ClientId = "1581473135918588007";

    public const string Unreachable = "Discord could not be reached this time";

    public const double SoundSeconds = 5.2;

    private const int LongestSoundName = 32;

    private const long CreateExpressions = 1L << 43;
    private const long Administrator = 1L << 3;

    private const string BotRefused = "Discord refused that token";
    private const string SoundboardGone =
        "The soundboard stopped working so add the sound again to connect it";
    private const string SoundboardFull =
        "The soundboard is full so remove a sound in Discord first";
    private const string SoundRefused = "Discord did not take the sound";

    private static readonly TimeSpan s_joinLook = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_joinTime = TimeSpan.FromMinutes(3);

    private static readonly string s_api = Environment.GetEnvironmentVariable("LETSCLIP_CLOUD")
        ?? "https://discord.com/api";

    public static BrowserSignIn<(string Webhook, string? Server, string? Channel)> SignIn { get; } =
        new(
            "Discord",
            [47611, 47612, 47613],
            query =>
                $"{s_api}/oauth2/authorize?client_id={ClientId}&{query}&scope=webhook.incoming%20guilds",
            TradeAsync
        );

    public static event Action<string>? Gone;

    public static event Action<string, bool>? BotGone;

    static DiscordPost()
    {
        s_client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.DisplayName);
        s_uploads.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.DisplayName);
        Debug.Assert(SelfTestPasses());
    }

    public static string? WebhookOf(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        return WebhookLink().IsMatch(trimmed) ? trimmed : null;
    }

    public static async Task RemoveAsync(string webhook)
    {
        try
        {
            using var found = JsonDocument.Parse(await s_client.GetStringAsync(webhook));
            if (TextOf(found.RootElement, "application_id") != ClientId)
            {
                return;
            }

            using var answer = await s_client.DeleteAsync(webhook);
            s_logger.Info($"Removed A Discord Webhook: Status={(int)answer.StatusCode}");
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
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
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, cancel))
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
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, token))
        {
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
                return (PostAnswer.Sent, null);
            }

            s_logger.Warn(
                $"Failed To Send A Cloud Link To Discord: Clip={clip}, Status={(int)response.StatusCode}"
            );
            return AnswerOf(response, webhook);
        }
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, token))
        {
            s_logger.Warn(
                $"Failed To Send A Cloud Link To Discord: Clip={clip}, Error={exception.GetType().Name}"
            );
            return (PostAnswer.Busy, null);
        }
    }

    private static StringContent Payload(string content)
    {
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

    public static string? BotOf(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        return BotToken().IsMatch(trimmed) ? trimmed : null;
    }

    public static string? ServerOf(string? channel)
    {
        return ChannelLink().Match(channel ?? "") is { Success: true } link
            ? link.Groups["server"].Value
            : null;
    }

    public static async Task<(string? Server, string? Invite, string? Problem)> InviteAsync(
        string bot,
        string? channel,
        string webhook,
        CancellationToken cancel = default
    )
    {
        if (BotOf(bot) != bot)
        {
            return (null, null, BotRefused);
        }

        try
        {
            var (status, application) = await AskAsync(
                HttpMethod.Get,
                "oauth2/applications/@me",
                bot,
                cancel
            );
            if (status != HttpStatusCode.OK || TextOf(application, "id") is not { } id)
            {
                s_logger.Warn($"Failed To Check A Discord Bot: Status={(int)status}");
                if (status != HttpStatusCode.Unauthorized)
                {
                    return (null, null, Unreachable);
                }

                BotGone?.Invoke(bot, true);
                return (null, null, BotRefused);
            }

            if ((ServerOf(channel) ?? await WebhookServerAsync(webhook, cancel)) is not { } server)
            {
                s_logger.Warn("Failed To Check A Discord Bot: Reason=No Server");
                return (null, null, Unreachable);
            }

            if ((await MayAddSoundsAsync(bot, server, cancel)).May)
            {
                return (server, null, null);
            }

            return (
                server,
                $"{s_api}/oauth2/authorize?client_id={Uri.EscapeDataString(id)}&scope=bot&permissions={CreateExpressions}&guild_id={Uri.EscapeDataString(server)}&disable_guild_select=true",
                null
            );
        }
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, cancel))
        {
            s_logger.Warn($"Failed To Check A Discord Bot: Error={exception.GetType().Name}");
            return (null, null, Unreachable);
        }
    }

    private static async Task<string?> WebhookServerAsync(string webhook, CancellationToken cancel)
    {
        using var found = JsonDocument.Parse(await s_client.GetStringAsync(webhook, cancel));
        return TextOf(found.RootElement, "guild_id");
    }

    public static async Task<bool> JoinedAsync(
        string bot,
        string server,
        CancellationToken cancel = default
    )
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var (status, may) = await MayAddSoundsAsync(bot, server, cancel);
                if (may)
                {
                    s_logger.Info(
                        $"Found A Discord Bot In Its Server: Waited={waited.Elapsed.TotalSeconds:0} s"
                    );
                    return true;
                }

                if (status == HttpStatusCode.Unauthorized)
                {
                    s_logger.Warn("Failed To Find A Discord Bot In Its Server: Status=401");
                    BotGone?.Invoke(bot, true);
                    return false;
                }
            }
            catch (Exception exception) when (NetworkTrouble.IsPassing(exception, cancel)) { }

            if (waited.Elapsed >= s_joinTime)
            {
                s_logger.Info(
                    "Failed To Find A Discord Bot In Its Server: Reason=Nobody Finished In 3 Minutes"
                );
                return false;
            }

            await Task.Delay(s_joinLook, cancel);
        }
    }

    private static async Task<(HttpStatusCode Status, bool May)> MayAddSoundsAsync(
        string bot,
        string server,
        CancellationToken cancel
    )
    {
        var (status, servers) = await AskAsync(HttpMethod.Get, "users/@me/guilds", bot, cancel);
        return (status, MayAddSounds(servers, server));
    }

    private static bool MayAddSounds(JsonElement servers, string server)
    {
        return servers.ValueKind == JsonValueKind.Array
            && servers
                .EnumerateArray()
                .Any(joined =>
                    TextOf(joined, "id") == server
                    && long.TryParse(TextOf(joined, "permissions"), out var permissions)
                    && (permissions & (CreateExpressions | Administrator)) != 0
                );
    }

    public static async Task<(string? Sound, string? Problem)> AddSoundAsync(
        string bot,
        string server,
        string name,
        byte[] sound,
        CancellationToken cancel = default
    )
    {
        var size = Formatter.FormatSize(sound.Length);
        try
        {
            var (status, json) = await AskAsync(
                HttpMethod.Post,
                SoundsOf(server),
                bot,
                cancel,
                new
                {
                    name = SoundNameOf(name),
                    sound = $"data:audio/ogg;base64,{Convert.ToBase64String(sound)}",
                }
            );
            if (status < HttpStatusCode.MultipleChoices && TextOf(json, "sound_id") is { } id)
            {
                s_logger.Info($"Added A Soundboard Sound: Size={size}");
                return (id, null);
            }

            s_logger.Warn(
                $"Failed To Add A Soundboard Sound: Status={(int)status}, Code={CodeOf(json)}, Size={size}"
            );
            return (null, ProblemOf(status, json, bot));
        }
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, cancel))
        {
            s_logger.Warn(
                $"Failed To Add A Soundboard Sound: Error={exception.GetType().Name}, Size={size}"
            );
            return (null, Unreachable);
        }
    }

    public static async Task<string?> RemoveSoundAsync(string bot, string server, string sound)
    {
        try
        {
            var (status, json) = await AskAsync(
                HttpMethod.Delete,
                $"{SoundsOf(server)}/{Uri.EscapeDataString(sound)}",
                bot,
                CancellationToken.None
            );
            if (status is < HttpStatusCode.MultipleChoices or HttpStatusCode.NotFound)
            {
                s_logger.Info($"Removed A Soundboard Sound: Status={(int)status}");
                return null;
            }

            s_logger.Warn($"Failed To Remove A Soundboard Sound: Status={(int)status}");
            return ProblemOf(status, json, bot);
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            s_logger.Warn($"Failed To Remove A Soundboard Sound: Error={exception.GetType().Name}");
            return Unreachable;
        }
    }

    private static string SoundsOf(string server)
    {
        return $"guilds/{Uri.EscapeDataString(server)}/soundboard-sounds";
    }

    private static string SoundNameOf(string title)
    {
        var name = title.Trim();
        if (name.Length > LongestSoundName)
        {
            var cut = char.IsHighSurrogate(name[LongestSoundName - 1])
                ? LongestSoundName - 1
                : LongestSoundName;
            name = name[..cut].TrimEnd();
        }

        return name.Length == 1 ? name + name : name;
    }

    private static int CodeOf(JsonElement json)
    {
        return
            json.ValueKind == JsonValueKind.Object
            && json.TryGetProperty("code", out var code)
            && code.ValueKind == JsonValueKind.Number
            && code.TryGetInt32(out var number)
            ? number
            : 0;
    }

    private static string ProblemOf(HttpStatusCode status, JsonElement json, string bot)
    {
        if (
            status
            is HttpStatusCode.Unauthorized
                or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound
        )
        {
            BotGone?.Invoke(bot, status == HttpStatusCode.Unauthorized);
            return SoundboardGone;
        }

        return CodeOf(json) is >= 30000 and <= 30999 ? SoundboardFull
            : status is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError
                ? Unreachable
            : SoundRefused;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Json)> AskAsync(
        HttpMethod method,
        string path,
        string bot,
        CancellationToken cancel,
        object? body = null
    )
    {
        using var request = new HttpRequestMessage(method, $"{s_api}/v10/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", bot);
        if (body is not null)
        {
            request.Content = new StringContent(
                JsonSerializer.Serialize(body),
                Encoding.UTF8,
                "application/json"
            );
        }

        using var answer = await s_client.SendAsync(request, cancel);
        var text = await answer.Content.ReadAsStringAsync(cancel);
        if (text.Length == 0)
        {
            return (answer.StatusCode, default);
        }

        using var json = JsonDocument.Parse(text);
        return (answer.StatusCode, json.RootElement.Clone());
    }

    internal static async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Upload upload,
        CancellationToken token
    )
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(token, upload.Stalled);
        return await s_uploads.SendAsync(request, both.Token);
    }

    internal sealed class Upload(string file, Action<double> sent) : HttpContent
    {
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

    [GeneratedRegex(
        @"^https://(?:(?:canary|ptb)\.)?discord(?:app)?\.com/api/webhooks/\d{5,30}/[A-Za-z0-9_\-]{20,120}$"
    )]
    private static partial Regex WebhookLink();

    [GeneratedRegex(@"^https://discord\.com/channels/(?<server>\d{5,30})/\d{5,30}$")]
    private static partial Regex ChannelLink();

    [GeneratedRegex(@"^[A-Za-z0-9._\-]+$")]
    private static partial Regex BotToken();

    private static bool SelfTestPasses()
    {
        using var servers = JsonDocument.Parse(
            """[{"id":"1","permissions":"52224"},{"id":"2","permissions":"8796093022208"},{"id":"3","permissions":"8"}]"""
        );
        return !MayAddSounds(servers.RootElement, "1")
            && MayAddSounds(servers.RootElement, "2")
            && MayAddSounds(servers.RootElement, "3")
            && !MayAddSounds(servers.RootElement, "4")
            && !MayAddSounds(default, "1")
            && ServerOf("https://discord.com/channels/123456789012345678/876543210987654321")
                == "123456789012345678"
            && ServerOf("https://discord.com/channels/@me/876543210987654321") is null
            && ServerOf(null) is null
            && BotOf(" abc.DEF-ghi_123 ") == "abc.DEF-ghi_123"
            && BotOf("abc def") is null
            && BotOf(null) is null
            && SoundNameOf(" A ") == "AA"
            && SoundNameOf("Ace") == "Ace"
            && SoundNameOf(new string('x', 31) + " yz") == new string('x', 31)
            && SoundNameOf(new string('x', 31) + "\U0001F600") == new string('x', 31)
            && WebhookOf(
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
