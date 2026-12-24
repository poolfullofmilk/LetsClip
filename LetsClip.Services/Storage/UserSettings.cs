using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Integration;
using LetsShared.Desktop;
using NLog;
using HotkeyGesture = LetsClip.Data.Helpers.Hotkey;

namespace LetsClip.Services.Storage;

public sealed record UserSettings(
    string? MonitorDevicePath = null,
    int ReplaySeconds = UserSettings.RecommendedReplaySeconds,
    int FrameRate = 60,
    int Resolution = 1080,
    bool GamesOnly = true,
    string[]? RemovedGames = null,
    AddedGame[]? AddedGames = null,
    GameCapture[]? GameSettings = null,
    bool StartWithWindows = true,
    bool SaveSound = true,
    double SaveSoundVolume = 1,
    bool Notifications = true,
    bool SystemAudio = true,
    bool OnlyGameAndDiscord = true,
    double VoiceVolume = 0.8,
    bool VoiceMuted = false,
    bool Microphone = true,
    string MicrophoneDeviceId = "",
    double MicrophoneVolume = 0.2,
    bool MicrophoneMuted = false,
    bool NoiseCancellation = true,
    string Hotkey = "F10",
    string? ClipsFolder = null,
    string? MovingFrom = null,
    ClipSort ClipSort = ClipSort.Newest,
    string? AttemptedUpdate = null,
    string? SeenCommit = null,
    double PlayerVolume = UserSettings.OpeningVolume,
    bool PlayerMuted = false,
    WindowBounds? Window = null,
    string? DiscordWebhook = null,
    string? DiscordChannel = null,
    double DiscordLimit = SizeBudget.ServerLimit,
    double? DiscordRefused = null,
    string? DiscordChannelUrl = null,
    string? CloudToken = null,
    string? CloudUser = null,
    int CloudSeconds = UserSettings.RecommendedCloudSeconds,
    bool SaveByVoice = true,
    string? SoundboardBot = null,
    string? SoundboardServer = null
)
{
    public const double OpeningVolume = 0.5;

    public const double MaximumVolume = 2;

    public const int RecommendedReplaySeconds = 60;
    public static readonly int[] ReplayChoices = [30, 60, 120, 300, 600, 1200, 1800];
    public static readonly int[] FrameRateChoices = [30, 60, 120, 144, 165, 240];

    public const int RecommendedCloudSeconds = 30;
    public static readonly int[] CloudChoices = [30, 60, 120, 300];

    private const string ProtectedPrefix = "dpapi:";

    private const string MaskedSecret = "Set";

    public static readonly int[] ResolutionChoices = [480, 720, 1080, 1440, 2160];

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly string s_filePath = Path.Combine(
        AppInfo.DataDirectory,
        "settings.json"
    );
    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions s_logged = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static volatile bool s_unreadable;

    [JsonIgnore]
    public string ClipsDirectory =>
        string.IsNullOrWhiteSpace(ClipsFolder) ? AppInfo.DefaultClipsDirectory : ClipsFolder;

    [JsonIgnore]
    public double VoiceLevel => VoiceMuted ? 0 : VoiceVolume;

    [JsonIgnore]
    public double MicrophoneLevel => MicrophoneMuted ? 0 : MicrophoneVolume;

    [JsonIgnore]
    public bool HasSoundboard => SoundboardBot is not null && SoundboardServer is not null;

    static UserSettings()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static bool IsRead { get; private set; } = true;

    public static UserSettings Load()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return Read();
            }
            catch (Exception exception)
                when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return new UserSettings();
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(500);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                return Unsaved(exception);
            }
            catch (JsonException exception)
            {
                try
                {
                    File.Copy(s_filePath, s_filePath + ".damaged", overwrite: true);
                }
                catch (Exception copyFailure)
                    when (copyFailure is IOException or UnauthorizedAccessException)
                {
                    return Unsaved(exception);
                }

                s_logger.Warn(
                    $"Failed To Read Settings: Error={exception.GetType().Name}, Kept=A Copy"
                );
                IsRead = false;
                return new UserSettings();
            }
        }
    }

    private static UserSettings Unsaved(Exception exception)
    {
        s_logger.Warn(
            $"Failed To Read Settings: Error={exception.GetType().Name}, Kept=The File, Saving=Off"
        );
        s_unreadable = true;
        IsRead = false;
        return new UserSettings();
    }

    private static UserSettings Read()
    {
        var settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(s_filePath))
            ?? new();

        return (
            settings with
            {
                DiscordWebhook = Unprotect(settings.DiscordWebhook),
                CloudToken = Unprotect(settings.CloudToken),
                SoundboardBot = Unprotect(settings.SoundboardBot),
            }
        ).Normalized();
    }

    public UserSettings WithChoicesOf(UserSettings other)
    {
        return other with
        {
            ClipsFolder = ClipsFolder,
            MovingFrom = MovingFrom,
            RemovedGames = RemovedGames,
            AddedGames = AddedGames,
            GameSettings = GameSettings,
            ClipSort = ClipSort,
            AttemptedUpdate = AttemptedUpdate,
            SeenCommit = SeenCommit,
            PlayerVolume = PlayerVolume,
            PlayerMuted = PlayerMuted,
            Window = Window,
            DiscordWebhook = DiscordWebhook,
            DiscordChannel = DiscordChannel,
            DiscordLimit = DiscordLimit,
            DiscordRefused = DiscordRefused,
            DiscordChannelUrl = DiscordChannelUrl,
            CloudToken = CloudToken,
            CloudUser = CloudUser,
            CloudSeconds = CloudSeconds,
            SoundboardBot = SoundboardBot,
            SoundboardServer = SoundboardServer,
        };
    }

    public UserSettings WithDiscordAnswer(double? sent, double? refused)
    {
        var limit = Math.Max(DiscordLimit, sent ?? 0);
        if (refused <= limit)
        {
            limit =
                sent < refused
                    ? sent.Value
                    : SizeBudget
                        .ServerLimits.Where(size => size < refused)
                        .DefaultIfEmpty(SizeBudget.ServerLimit)
                        .Max();
        }

        return this with
        {
            DiscordLimit = limit,
            DiscordRefused = refused ?? DiscordRefused,
        };
    }

    public string ToLog()
    {
        return JsonSerializer.Serialize(ForLog(), s_logged);
    }

    private UserSettings ForLog()
    {
        return this with
        {
            DiscordWebhook = DiscordWebhook is null ? null : MaskedSecret,
            DiscordChannel = DiscordChannel is null ? null : MaskedSecret,
            DiscordChannelUrl = DiscordChannelUrl is null ? null : MaskedSecret,
            CloudToken = CloudToken is null ? null : MaskedSecret,
            CloudUser = CloudUser is null ? null : MaskedSecret,
            SoundboardBot = SoundboardBot is null ? null : MaskedSecret,
            SoundboardServer = SoundboardServer is null ? null : MaskedSecret,
        };
    }

    public IEnumerable<string> ChangesFrom(UserSettings before)
    {
        var masked = ForLog();
        var maskedBefore = before.ForLog();
        foreach (var property in typeof(UserSettings).GetProperties())
        {
            if (property.IsDefined(typeof(JsonIgnoreAttribute), true))
            {
                continue;
            }

            var old = JsonSerializer.Serialize(
                property.GetValue(before),
                property.PropertyType,
                s_logged
            );
            var now = JsonSerializer.Serialize(
                property.GetValue(this),
                property.PropertyType,
                s_logged
            );
            if (old == now)
            {
                continue;
            }

            var wasSet = property.GetValue(maskedBefore) is MaskedSecret;
            var isSet = property.GetValue(masked) is MaskedSecret;
            if (!wasSet && !isSet)
            {
                yield return $"Setting={property.Name}, From={old}, To={now}";
            }
            else if (wasSet != isSet)
            {
                yield return $"Setting={property.Name}, Change={(isSet ? "Set" : "Removed")}";
            }
        }
    }

    public bool Save()
    {
        if (s_unreadable)
        {
            return true;
        }

        try
        {
            Directory.CreateDirectory(AppInfo.DataDirectory);
            var temporary = s_filePath + ".tmp";
            using (var stream = File.Create(temporary))
            {
                var stored = this with
                {
                    DiscordWebhook = Protect(DiscordWebhook),
                    CloudToken = Protect(CloudToken),
                    SoundboardBot = Protect(SoundboardBot),
                };
                JsonSerializer.Serialize(stream, stored, s_json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, s_filePath, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            s_logger.Warn($"Failed To Save Settings: Error={exception.GetType().Name}");
            return false;
        }
    }

    private static bool SelfTestPasses()
    {
        var fresh = new UserSettings();
        static List<string> Changes(UserSettings now, UserSettings before) =>
            [.. now.ChangesFrom(before)];
        return fresh.WithDiscordAnswer(50, null) is { DiscordLimit: 50, DiscordRefused: null }
            && fresh.WithDiscordAnswer(20, 50) is { DiscordLimit: 20, DiscordRefused: 50 }
            && (fresh with { DiscordLimit = 50 }).WithDiscordAnswer(null, 50)
                is { DiscordLimit: 20, DiscordRefused: 50 }
            && fresh.WithDiscordAnswer(null, 20) is { DiscordLimit: 20, DiscordRefused: 20 }
            && (fresh with { DiscordLimit = 60 }).WithDiscordAnswer(20, 50.5)
                is { DiscordLimit: 20, DiscordRefused: 50.5 }
            && Protect("secret") is { } secret
            && secret.StartsWith(ProtectedPrefix, StringComparison.Ordinal)
            && Unprotect(secret) == "secret"
            && Unprotect("plain") == "plain"
            && Unprotect(ProtectedPrefix + "AAAA") is null
            && Unprotect(ProtectedPrefix + "?") is null
            && Changes(fresh with { CloudToken = "new" }, fresh with { CloudToken = "old" }) is []
            && Changes(fresh with { CloudToken = "new" }, fresh)
                is ["Setting=CloudToken, Change=Set"]
            && Changes(fresh, fresh with { DiscordWebhook = "old" })
                is ["Setting=DiscordWebhook, Change=Removed"]
            && Changes(fresh with { SoundboardBot = "new" }, fresh)
                is ["Setting=SoundboardBot, Change=Set"]
            && Changes(fresh with { FrameRate = 30 }, fresh)
                is ["Setting=FrameRate, From=60, To=30"]
            && (
                fresh with
                {
                    MicrophoneVolume = 0,
                    VoiceVolume = 0.04,
                    PlayerVolume = 0,
                }
            ).Normalized()
                is {
                    MicrophoneMuted: true,
                    MicrophoneVolume: 0.2,
                    MicrophoneLevel: 0,
                    VoiceLevel: 0.1,
                    PlayerVolume: 0.1,
                };
    }

    private static string? Protect(string? secret)
    {
        if (secret is null)
        {
            return null;
        }

        try
        {
            return ProtectedPrefix
                + Convert.ToBase64String(
                    ProtectedData.Protect(
                        Encoding.UTF8.GetBytes(secret),
                        null,
                        DataProtectionScope.CurrentUser
                    )
                );
        }
        catch (CryptographicException)
        {
            return secret;
        }
    }

    private static string? Unprotect(string? stored)
    {
        if (stored?.StartsWith(ProtectedPrefix, StringComparison.Ordinal) != true)
        {
            return stored;
        }

        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(
                    Convert.FromBase64String(stored[ProtectedPrefix.Length..]),
                    null,
                    DataProtectionScope.CurrentUser
                )
            );
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private UserSettings Normalized()
    {
        var defaults = new UserSettings();
        return this with
        {
            ReplaySeconds = ReplayChoices.Contains(ReplaySeconds)
                ? ReplaySeconds
                : defaults.ReplaySeconds,
            FrameRate = FrameRateChoices.Contains(FrameRate) ? FrameRate : defaults.FrameRate,
            Resolution = Resolution >= ResolutionChoices[0] ? Resolution : defaults.Resolution,
            RemovedGames = RemovedGames?.Where(key => !string.IsNullOrWhiteSpace(key)).ToArray()
                ?? [],
            AddedGames = AddedGames
                ?.Where(game =>
                    !string.IsNullOrWhiteSpace(game?.Key) && !string.IsNullOrWhiteSpace(game.Name)
                )
                .DistinctBy(game => game.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray()
                ?? [],
            GameSettings = GameSettings
                ?.Where(game => !string.IsNullOrWhiteSpace(game?.Key))
                .Select(game =>
                    game with
                    {
                        Seconds = ReplayChoices.Contains(game.Seconds ?? 0) ? game.Seconds : null,
                        FrameRate = FrameRateChoices.Contains(game.FrameRate ?? 0)
                            ? game.FrameRate
                            : null,
                        Resolution =
                            game.Resolution >= ResolutionChoices[0] ? game.Resolution : null,
                    }
                )
                .Where(game => !game.IsDefault)
                .DistinctBy(game => game.Key, StringComparer.OrdinalIgnoreCase)
                .ToArray()
                ?? [],
            ClipSort = Enum.IsDefined(ClipSort) ? ClipSort : defaults.ClipSort,
            CloudSeconds = CloudChoices.Contains(CloudSeconds)
                ? CloudSeconds
                : defaults.CloudSeconds,
            MicrophoneDeviceId = MicrophoneDeviceId ?? "",
            Hotkey = HotkeyGesture.Parse(Hotkey).ToString(),
            ClipsFolder = Path.IsPathFullyQualified(ClipsFolder ?? "") ? ClipsFolder : null,
            SaveSoundVolume = SoundMix.Level(SaveSoundVolume, 1, defaults.SaveSoundVolume),
            MicrophoneMuted = MicrophoneMuted || MicrophoneVolume == 0,
            MicrophoneVolume =
                MicrophoneVolume == 0
                    ? defaults.MicrophoneVolume
                    : SoundMix.Level(MicrophoneVolume, MaximumVolume, defaults.MicrophoneVolume),
            VoiceMuted = VoiceMuted || VoiceVolume == 0,
            VoiceVolume =
                VoiceVolume == 0
                    ? defaults.VoiceVolume
                    : SoundMix.Level(VoiceVolume, MaximumVolume, defaults.VoiceVolume),
            DiscordWebhook = DiscordPost.WebhookOf(DiscordWebhook),
            SoundboardBot = DiscordPost.BotOf(SoundboardBot),
            DiscordLimit =
                double.IsFinite(DiscordLimit) && DiscordLimit >= SizeBudget.ServerLimit
                    ? DiscordLimit
                    : defaults.DiscordLimit,
            DiscordRefused =
                DiscordRefused is { } refused && double.IsFinite(refused) && refused >= DiscordLimit
                    ? refused
                    : null,
            PlayerVolume = SoundMix.Level(PlayerVolume, 1, defaults.PlayerVolume),
        };
    }
}
