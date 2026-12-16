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
using LetsClip.Services.Media;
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
    bool StartWithWindows = false,
    bool SaveSound = true,
    double SaveSoundVolume = 1,
    bool Notifications = true,
    bool SystemAudio = true,
    bool OnlyGameAndDiscord = true,
    double VoiceVolume = 1,
    bool Microphone = true,
    string MicrophoneDeviceId = "",
    double MicrophoneVolume = 0.8,
    bool NoiseCancellation = true,
    string Hotkey = "F10",
    string? ClipsFolder = null,
    int DefaultsVersion = 0,
    ClipSort ClipSort = ClipSort.Newest,
    string? AttemptedUpdate = null,
    string? SeenCommit = null,
    double PlayerVolume = UserSettings.OpeningVolume,
    bool PlayerMuted = false,
    WindowBounds? Window = null,
    string[]? OfferedApps = null,
    string? DiscordWebhook = null,
    string? DiscordChannel = null,
    double DiscordLimit = SizeBudget.ServerLimit,
    double? DiscordRefused = null,
    string? DiscordChannelUrl = null,
    string? CloudToken = null,
    string? CloudUser = null,
    bool CloudOffered = false,
    int CloudSeconds = UserSettings.RecommendedCloudSeconds,
    bool SaveByVoice = false
)
{
    // Raised When New Defaults Reach Existing Users Once
    private const int CurrentDefaults = 5;

    // First Clip At Half Volume, The Microphone Test Too
    public const double OpeningVolume = 0.5;

    // A Quiet Microphone Or Friend Can Be Doubled
    public const double MaximumVolume = 2;

    public const int RecommendedReplaySeconds = 60;
    public static readonly int[] ReplayChoices = [30, 60, 120, 300, 600, 1200, 1800];
    public static readonly int[] FrameRateChoices = [30, 60, 120, 144, 165, 240];

    // The Longest Clip An Upload Takes
    public const int RecommendedCloudSeconds = 30;
    public static readonly int[] CloudChoices = [30, 60, 120, 300];

    // Marks A Secret Encrypted For This Windows User
    private const string ProtectedPrefix = "dpapi:";

    // What The Log Shows For A Secret Held
    private const string MaskedSecret = "Set";

    // Lines Of A 16 By 9 Box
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

    // A File Still Held At Load Is Never Written Over
    private static volatile bool s_unreadable;

    [JsonIgnore]
    public string ClipsDirectory =>
        string.IsNullOrWhiteSpace(ClipsFolder) ? AppInfo.DefaultClipsDirectory : ClipsFolder;

    [JsonIgnore]
    public string ExportsDirectory => Path.Combine(ClipsDirectory, ClipLibrary.ExportsFolder);

    static UserSettings()
    {
        Debug.Assert(SelfTestPasses());
    }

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
                // A Missing File Means Defaults
                return new UserSettings(DefaultsVersion: CurrentDefaults);
            }
            catch (IOException) when (attempt < 10)
            {
                // Held By A Scanner At Sign In, Retried 5 s
                Thread.Sleep(500);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // Still Held Or Refused, The File Is Never Written Over
                return Unsaved(exception);
            }
            catch (JsonException exception)
            {
                // A Damaged File Is Kept Aside Before Defaults Replace It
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
                return new UserSettings(DefaultsVersion: CurrentDefaults);
            }
        }
    }

    private static UserSettings Unsaved(Exception exception)
    {
        // Defaults Run, Saving Waits For A Start That Reads The File
        s_logger.Warn(
            $"Failed To Read Settings: Error={exception.GetType().Name}, Kept=The File, Saving=Off"
        );
        s_unreadable = true;
        return new UserSettings(DefaultsVersion: CurrentDefaults);
    }

    private static UserSettings Read()
    {
        var settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(s_filePath))
            ?? new UserSettings(DefaultsVersion: CurrentDefaults);

        // Version 5 Turns Notifications On For Everyone, Once
        if (settings.DefaultsVersion < CurrentDefaults)
        {
            settings = settings with { Notifications = true, DefaultsVersion = CurrentDefaults };
        }

        // Another PC's Or User's Secrets Read As Signed Out
        return (
            settings with
            {
                DiscordWebhook = Unprotect(settings.DiscordWebhook),
                CloudToken = Unprotect(settings.CloudToken),
            }
        ).Normalized();
    }

    public UserSettings WithDefaults()
    {
        // Defaults, But The Clips Folder, Games, Discord And Cloud Stay
        return new UserSettings() with
        {
            ClipsFolder = ClipsFolder,
            RemovedGames = RemovedGames,
            AddedGames = AddedGames,
            GameSettings = GameSettings,
            DefaultsVersion = DefaultsVersion,
            ClipSort = ClipSort,
            AttemptedUpdate = AttemptedUpdate,
            SeenCommit = SeenCommit,
            PlayerVolume = PlayerVolume,
            PlayerMuted = PlayerMuted,
            Window = Window,
            OfferedApps = OfferedApps,
            DiscordWebhook = DiscordWebhook,
            DiscordChannel = DiscordChannel,
            DiscordLimit = DiscordLimit,
            DiscordRefused = DiscordRefused,
            DiscordChannelUrl = DiscordChannelUrl,
            CloudToken = CloudToken,
            CloudUser = CloudUser,
            CloudOffered = CloudOffered,
        };
    }

    public UserSettings WithDiscordAnswer(double? sent, double? refused)
    {
        // Taken Sizes Raise The Limit, Refused Ones Lower It
        var limit = Math.Max(DiscordLimit, sent ?? 0);
        if (refused <= limit)
        {
            // What Went Through Instead, Else The Size Below The Refusal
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

    public UserSettings ForLog()
    {
        // No Secret, Account Or Channel Name Reaches The Log
        return this with
        {
            DiscordWebhook = DiscordWebhook is null ? null : MaskedSecret,
            DiscordChannel = DiscordChannel is null ? null : MaskedSecret,
            DiscordChannelUrl = DiscordChannelUrl is null ? null : MaskedSecret,
            CloudToken = CloudToken is null ? null : MaskedSecret,
            CloudUser = CloudUser is null ? null : MaskedSecret,
        };
    }

    public IEnumerable<string> ChangesFrom(UserSettings before)
    {
        // Each Saved Value That Moved, Old Then New
        var masked = ForLog();
        var maskedBefore = before.ForLog();
        foreach (var property in typeof(UserSettings).GetProperties())
        {
            if (property.IsDefined(typeof(JsonIgnoreAttribute), true))
            {
                continue;
            }

            var old = JsonSerializer.Serialize(property.GetValue(before), property.PropertyType);
            var now = JsonSerializer.Serialize(property.GetValue(this), property.PropertyType);
            if (old == now)
            {
                continue;
            }

            // Masked By ForLog, Only Set Or Removed, Never A Renewal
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

    public void Save()
    {
        if (s_unreadable)
        {
            return;
        }

        try
        {
            // A Rename Replaces The Old File Whole, Never Half Written
            Directory.CreateDirectory(AppInfo.DataDirectory);
            var temporary = s_filePath + ".tmp";
            using (var stream = File.Create(temporary))
            {
                // On Disk Before The Rename, Power Cuts Never Empty It
                var stored = this with
                {
                    DiscordWebhook = Protect(DiscordWebhook),
                    CloudToken = Protect(CloudToken),
                };
                JsonSerializer.Serialize(stream, stored, s_json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, s_filePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Losing A Setting Must Never Stop Recording
            s_logger.Warn($"Failed To Save Settings: Error={exception.GetType().Name}");
        }
    }

    private static bool SelfTestPasses()
    {
        // Taken, Refused Above, At The Limit And At The Floor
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
            // Secrets Come Back, Plain Ones Stay, Foreign Ones Go
            && Protect("secret") is { } secret
            && secret.StartsWith(ProtectedPrefix, StringComparison.Ordinal)
            && Unprotect(secret) == "secret"
            && Unprotect("plain") == "plain"
            && Unprotect(ProtectedPrefix + "AAAA") is null
            && Unprotect(ProtectedPrefix + "?") is null
            // A Renewed Key Says Nothing, Plain Values Old Then New
            && Changes(fresh with { CloudToken = "new" }, fresh with { CloudToken = "old" }) is []
            && Changes(fresh with { CloudToken = "new" }, fresh)
                is ["Setting=CloudToken, Change=Set"]
            && Changes(fresh, fresh with { DiscordWebhook = "old" })
                is ["Setting=DiscordWebhook, Change=Removed"]
            && Changes(fresh with { FrameRate = 30 }, fresh)
                is ["Setting=FrameRate, From=60, To=30"]
            // Zero Mutes The Microphone And Voice Chat Only
            && (
                fresh with
                {
                    MicrophoneVolume = 0,
                    VoiceVolume = 0.04,
                    PlayerVolume = 0,
                }
            ).Normalized()
                is { MicrophoneVolume: 0, VoiceVolume: 0.1, PlayerVolume: 0.1 };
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
            // Windows Refusing Keeps The Value Plain, Never Loses It
            return secret;
        }
    }

    private static string? Unprotect(string? stored)
    {
        // Plain Only Where Windows Refused To Encrypt It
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

    private static double LevelOf(double level, double most, double fallback, bool mutes = false)
    {
        // A Tenth Up To The Most, Zero Only Where A Press Mutes
        return mutes && level == 0 ? 0
            : double.IsFinite(level) ? Math.Clamp(Math.Round(level, 1), 0.1, most)
            : fallback;
    }

    private UserSettings Normalized()
    {
        // Values From Disk Are Checked, Anything Odd Takes Its Default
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
            SaveSoundVolume = LevelOf(SaveSoundVolume, 1, defaults.SaveSoundVolume),
            MicrophoneVolume = LevelOf(
                MicrophoneVolume,
                MaximumVolume,
                defaults.MicrophoneVolume,
                mutes: true
            ),
            VoiceVolume = LevelOf(VoiceVolume, MaximumVolume, defaults.VoiceVolume, mutes: true),
            OfferedApps = OfferedApps?.Where(key => !string.IsNullOrWhiteSpace(key)).ToArray(),
            DiscordWebhook = DiscordPost.WebhookOf(DiscordWebhook),
            DiscordLimit =
                double.IsFinite(DiscordLimit) && DiscordLimit >= SizeBudget.ServerLimit
                    ? DiscordLimit
                    : defaults.DiscordLimit,
            DiscordRefused =
                DiscordRefused is { } refused && double.IsFinite(refused) && refused >= DiscordLimit
                    ? refused
                    : null,
            PlayerVolume = LevelOf(PlayerVolume, 1, defaults.PlayerVolume),
        };
    }
}
