using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Services.Storage;
using NLog;

namespace LetsClip.Services.Integration;

public sealed record DiscordTarget(string Bot, string Channel);

public static partial class DiscordPost
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly HttpClient s_client = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly HttpClient s_uploads = new() { Timeout = Timeout.InfiniteTimeSpan };

    public const string Unreachable = "Discord could not be reached this time";
    public const string Stopped = "Discord refused so check it in Settings";

    public const double SoundSeconds = 5.2;

    private const int LongestSoundName = 32;

    private const long Administrator = 1L << 3;
    private const long ViewChannels = 1L << 10;
    private const long SendMessages = 1L << 11;
    private const long EmbedLinks = 1L << 14;
    private const long AttachFiles = 1L << 15;
    private const long CreateExpressions = 1L << 43;
    private const long Rights =
        ViewChannels | SendMessages | EmbedLinks | AttachFiles | CreateExpressions;

    private const int TextChannel = 0;
    private const int AnnouncementChannel = 5;

    private const string BotRefused = "Discord refused that token";
    private const string SoundboardFull =
        "The soundboard is full so remove a sound in Discord first";
    private const string SoundRefused = "Discord did not take the sound";

    private static readonly TimeSpan s_joinLook = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_joinTime = TimeSpan.FromMinutes(3);

    private static readonly string s_api = Environment.GetEnvironmentVariable("LETSCLIP_CLOUD")
        ?? "https://discord.com/api";

    public static event Action<Func<UserSettings, UserSettings>>? Lost;

    static DiscordPost()
    {
        s_client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.DisplayName);
        s_uploads.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.DisplayName);
        Debug.Assert(SelfTestPasses());
    }

    public static async Task<(string? Server, string? Name, string? Problem)> ConnectAsync(
        string bot,
        Action<string> invite
    )
    {
        if (BotOf(bot) != bot)
        {
            return (null, null, BotRefused);
        }

        var waited = Stopwatch.StartNew();
        var isInvited = false;
        while (waited.Elapsed < s_joinTime)
        {
            try
            {
                var (status, servers) = await AskAsync(HttpMethod.Get, "users/@me/guilds", bot);
                if (ServerWithRights(servers) is var (server, name))
                {
                    s_logger.Info(
                        $"Connected A Discord Bot: Waited={waited.Elapsed.TotalSeconds:0} s"
                    );
                    return (server, name, null);
                }

                if (status == HttpStatusCode.Unauthorized)
                {
                    s_logger.Warn("Failed To Connect A Discord Bot: Status=401");
                    Forget(bot, status);
                    return (null, null, BotRefused);
                }

                if (!isInvited)
                {
                    if (await InviteAsync(bot, servers) is not { } page)
                    {
                        s_logger.Warn($"Failed To Connect A Discord Bot: Status={(int)status}");
                        return (null, null, Unreachable);
                    }

                    isInvited = true;
                    invite(page);
                }
            }
            catch (Exception exception)
                when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
            {
                if (!isInvited)
                {
                    s_logger.Warn(
                        $"Failed To Connect A Discord Bot: Error={exception.GetType().Name}"
                    );
                    return (null, null, Unreachable);
                }
            }

            await Task.Delay(s_joinLook);
        }

        s_logger.Info("Failed To Connect A Discord Bot: Reason=Nobody Finished In 3 Minutes");
        return (null, null, NetworkTrouble.UnfinishedSignIn);
    }

    private static async Task<string?> InviteAsync(string bot, JsonElement servers)
    {
        var (_, application) = await AskAsync(HttpMethod.Get, "oauth2/applications/@me", bot);
        if (servers.ValueKind != JsonValueKind.Array || TextOf(application, "id") is not { } id)
        {
            return null;
        }

        var joined = servers
            .EnumerateArray()
            .Select(server => $"&guild_id={TextOf(server, "id")}")
            .FirstOrDefault();
        return $"{s_api}/oauth2/authorize?client_id={id}&scope=bot&permissions={Rights}{joined}";
    }

    private static (string Id, string Name)? ServerWithRights(JsonElement servers)
    {
        return servers.ValueKind != JsonValueKind.Array
            ? null
            : servers
                .EnumerateArray()
                .Where(server =>
                    long.TryParse(TextOf(server, "permissions"), out var permissions)
                    && ((permissions & Administrator) != 0 || (permissions & Rights) == Rights)
                )
                .Select(server =>
                    ((string, string)?)(TextOf(server, "id") ?? "", TextOf(server, "name") ?? "")
                )
                .FirstOrDefault();
    }

    public static async Task<IReadOnlyList<(string Id, string Name)>?> ChannelsAsync(
        string bot,
        string server
    )
    {
        try
        {
            var (status, json) = await AskAsync(HttpMethod.Get, $"{PathOf(server)}/channels", bot);
            if (ChannelsOf(json) is { Count: > 0 } channels)
            {
                return channels;
            }

            s_logger.Warn($"Failed To List Discord Channels: Status={(int)status}");
            if (
                status
                is HttpStatusCode.OK
                    or HttpStatusCode.Unauthorized
                    or HttpStatusCode.Forbidden
                    or HttpStatusCode.NotFound
            )
            {
                Forget(bot, status);
            }
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
        {
            s_logger.Warn($"Failed To List Discord Channels: Error={exception.GetType().Name}");
        }

        return null;
    }

    private static List<(string Id, string Name)> ChannelsOf(JsonElement channels)
    {
        return channels.ValueKind != JsonValueKind.Array
            ? []
            :
            [
                .. channels
                    .EnumerateArray()
                    .Where(channel =>
                        NumberOf(channel, "type") is TextChannel or AnnouncementChannel
                    )
                    .Select(channel => (TextOf(channel, "id") ?? "", TextOf(channel, "name") ?? ""))
                    .OrderBy(channel => channel.Item2, StringComparer.CurrentCulture),
            ];
    }

    private static void Forget(string bot, HttpStatusCode status)
    {
        Lost?.Invoke(settings =>
            settings.DiscordBot != bot
                ? settings
                : settings with
                {
                    DiscordBot = status == HttpStatusCode.Unauthorized ? null : bot,
                    DiscordServer = null,
                }
        );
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

    public static async Task<(PostAnswer Answer, TimeSpan? Wait)> PostAsync(
        DiscordTarget target,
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
            using var request = MessageTo(target, content);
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

            return AnswerOf(response, target);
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
        DiscordTarget target,
        string link,
        string clip,
        CancellationToken token
    )
    {
        try
        {
            using var request = MessageTo(target, Payload(link));
            using var response = await s_client.SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                s_logger.Info($"Sent A Cloud Link To Discord: Clip={clip}");
                return (PostAnswer.Sent, null);
            }

            s_logger.Warn(
                $"Failed To Send A Cloud Link To Discord: Clip={clip}, Status={(int)response.StatusCode}"
            );
            return AnswerOf(response, target);
        }
        catch (Exception exception) when (NetworkTrouble.IsPassing(exception, token))
        {
            s_logger.Warn(
                $"Failed To Send A Cloud Link To Discord: Clip={clip}, Error={exception.GetType().Name}"
            );
            return (PostAnswer.Busy, null);
        }
    }

    private static HttpRequestMessage MessageTo(DiscordTarget target, HttpContent content)
    {
        return RequestOf(
            HttpMethod.Post,
            $"channels/{Uri.EscapeDataString(target.Channel)}/messages",
            target.Bot,
            content
        );
    }

    private static HttpRequestMessage RequestOf(
        HttpMethod method,
        string path,
        string bot,
        HttpContent? content
    )
    {
        var request = new HttpRequestMessage(method, $"{s_api}/v10/{path}") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bot", bot);
        return request;
    }

    private static StringContent Payload(string content)
    {
        return JsonOf(new { content, allowed_mentions = new { parse = Array.Empty<string>() } });
    }

    private static StringContent JsonOf(object body)
    {
        return new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
    }

    private static (PostAnswer Answer, TimeSpan? Wait) AnswerOf(
        HttpResponseMessage response,
        DiscordTarget target
    )
    {
        (PostAnswer Answer, TimeSpan? Wait) answer = response.StatusCode switch
        {
            HttpStatusCode.RequestEntityTooLarge => (PostAnswer.TooBig, null),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound => (
                PostAnswer.Gone,
                null
            ),
            HttpStatusCode.TooManyRequests => (PostAnswer.Busy, response.Headers.RetryAfter?.Delta),
            >= HttpStatusCode.InternalServerError => (PostAnswer.Busy, null),
            _ => (PostAnswer.Refused, null),
        };
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            Forget(target.Bot, response.StatusCode);
        }
        else if (answer.Answer == PostAnswer.Gone)
        {
            Lost?.Invoke(settings =>
                settings.DiscordTarget != target
                    ? settings
                    : settings with
                    {
                        DiscordChannel = null,
                        DiscordChannelName = null,
                    }
            );
        }

        return answer;
    }

    public static string? BotOf(string? text)
    {
        var trimmed = text?.Trim() ?? "";
        return BotToken().IsMatch(trimmed) ? trimmed : null;
    }

    public static async Task<(string? Sound, string? Problem)> AddSoundAsync(
        string bot,
        string server,
        string name,
        byte[] sound
    )
    {
        var size = Formatter.FormatSize(sound.Length);
        try
        {
            var (status, json) = await AskAsync(
                HttpMethod.Post,
                SoundsOf(server),
                bot,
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
                $"Failed To Add A Soundboard Sound: Status={(int)status}, Code={NumberOf(json, "code")}, Size={size}"
            );
            return (null, ProblemOf(status, json, bot));
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None))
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
                bot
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

    private static string PathOf(string server)
    {
        return $"guilds/{Uri.EscapeDataString(server)}";
    }

    private static string SoundsOf(string server)
    {
        return $"{PathOf(server)}/soundboard-sounds";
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

    private static int NumberOf(JsonElement json, string name)
    {
        return
            json.ValueKind == JsonValueKind.Object
            && json.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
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
            Forget(bot, status);
            return Stopped;
        }

        return NumberOf(json, "code") is >= 30000 and <= 30999 ? SoundboardFull
            : status is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError
                ? Unreachable
            : SoundRefused;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Json)> AskAsync(
        HttpMethod method,
        string path,
        string bot,
        object? body = null
    )
    {
        using var request = RequestOf(method, path, bot, body is null ? null : JsonOf(body));
        using var answer = await s_client.SendAsync(request);
        var text = await answer.Content.ReadAsStringAsync();
        return (answer.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text));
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

    [GeneratedRegex(@"^[A-Za-z0-9._\-]+$")]
    private static partial Regex BotToken();

    private static bool SelfTestPasses()
    {
        var servers = JsonElement.Parse(
            """[{"id":"1","name":"Few","permissions":"8796093073408"},{"id":"2","name":"Enough","permissions":"8796093074432"}]"""
        );
        var channels = JsonElement.Parse(
            """[{"id":"1","name":"voice","type":2},{"id":"2","name":"news","type":5},{"id":"3","name":"clips","type":0}]"""
        );
        return ServerWithRights(servers) == ("2", "Enough")
            && ServerWithRights(JsonElement.Parse("""[{"id":"3","name":"","permissions":"8"}]"""))
                == ("3", "")
            && ServerWithRights(JsonElement.Parse("[]")) is null
            && ServerWithRights(default) is null
            && ChannelsOf(channels) is [("3", "clips"), ("2", "news")]
            && ChannelsOf(default) is []
            && BotOf(" abc.DEF-ghi_123 ") == "abc.DEF-ghi_123"
            && BotOf("abc def") is null
            && BotOf(null) is null
            && SoundNameOf(" A ") == "AA"
            && SoundNameOf("Ace") == "Ace"
            && SoundNameOf(new string('x', 31) + " yz") == new string('x', 31)
            && SoundNameOf(new string('x', 31) + "\U0001F600") == new string('x', 31);
    }
}
