using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using NLog;
using HotkeyGesture = LetsClip.Data.Helpers.Hotkey;

namespace LetsClip.Services.Storage;

public sealed partial record UserSettings(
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
    bool Notifications = false,
    bool SystemAudio = true,
    string SystemAudioDeviceId = "",
    bool OnlyGameAndDiscord = true,
    double VoiceVolume = 1,
    bool Microphone = true,
    string MicrophoneDeviceId = "",
    double MicrophoneVolume = 0.8,
    bool NoiseCancellation = true,
    string Hotkey = "F10",
    string? ClipsFolder = null,
    bool ExportAudio = true,
    bool ExportMicrophone = true,
    double ExportGameVolume = 1,
    double ExportMicrophoneVolume = 1,
    bool ExportVideo = true,
    bool ExportVoice = true,
    double ExportVoiceVolume = 1,
    int DefaultsVersion = 0,
    ClipSort ClipSort = ClipSort.Newest,
    string? AttemptedUpdate = null,
    string? SeenCommit = null,
    DateTimeOffset? ClipsSeenAt = null,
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
    bool CloudOffered = false
)
{
    // Raised When New Defaults Reach Existing Users Once
    private const int CurrentDefaults = 4;

    // First Clip At Half Volume, The Microphone Test Too
    public const double OpeningVolume = 0.5;

    // A Quiet Microphone Or Friend Can Be Doubled
    public const double MaximumVolume = 2;

    public const int RecommendedReplaySeconds = 60;
    public static readonly int[] ReplayChoices = [30, 60, 120, 300, 600, 1200, 1800];
    public static readonly int[] FrameRateChoices = [30, 60, 120, 144, 165, 240];

    // Marks A Secret Encrypted For This Windows User
    private const string ProtectedPrefix = "dpapi:";
    private const int NoPrompt = 1;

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

    [JsonIgnore]
    public string ClipsDirectory =>
        string.IsNullOrWhiteSpace(ClipsFolder) ? AppInfo.DefaultClipsDirectory : ClipsFolder;

    [JsonIgnore]
    public string ExportsDirectory => Path.Combine(ClipsDirectory, ClipLibrary.ExportsFolder);

    // What An Export Keeps Of Each Part Of The Sound
    [JsonIgnore]
    public SoundMix ExportSound =>
        new(
            ExportAudio,
            ExportMicrophone,
            ExportVoice,
            ExportGameVolume,
            ExportMicrophoneVolume,
            ExportVoiceVolume
        );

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
                when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // A Damaged File Is Kept Aside Before Defaults Replace It
                s_logger.Warn($"Failed To Read Settings {exception.GetType().Name}, Kept A Copy");
                try
                {
                    File.Copy(s_filePath, s_filePath + ".damaged", overwrite: true);
                }
                catch (Exception copyFailure)
                    when (copyFailure is IOException or UnauthorizedAccessException)
                {
                    // Unreadable For The Copy Too, Defaults Still Start
                }

                return new UserSettings(DefaultsVersion: CurrentDefaults);
            }
        }
    }

    private static UserSettings Read()
    {
        var json = File.ReadAllText(s_filePath);
        var settings = JsonSerializer.Deserialize<UserSettings>(json)
            ?? new UserSettings(DefaultsVersion: CurrentDefaults);

        // Another PC's Or User's Secrets Read As Signed Out
        var token = Unprotect(settings.CloudToken);
        settings = settings with
        {
            DiscordWebhook = Unprotect(settings.DiscordWebhook),
            CloudToken = token,
            CloudUser = token is null ? null : settings.CloudUser,
        };

        if (settings.DefaultsVersion >= CurrentDefaults)
        {
            return settings.Normalized();
        }

        // Version 1 Gives Everyone F10 And Automatic Audio, Once
        var defaults = new UserSettings();
        if (settings.DefaultsVersion < 1)
        {
            settings = settings with
            {
                Hotkey = defaults.Hotkey,
                SystemAudioDeviceId = defaults.SystemAudioDeviceId,
                MicrophoneDeviceId = defaults.MicrophoneDeviceId,
            };
        }

        // Version 3 Gives Everyone The Owner's Settings Of 13 November
        if (settings.DefaultsVersion < 3)
        {
            settings = settings with
            {
                ReplaySeconds = defaults.ReplaySeconds,
                FrameRate = defaults.FrameRate,
                Resolution = defaults.Resolution,
                GamesOnly = defaults.GamesOnly,
                StartWithWindows = defaults.StartWithWindows,
                SaveSound = defaults.SaveSound,
                SystemAudio = defaults.SystemAudio,
                OnlyGameAndDiscord = defaults.OnlyGameAndDiscord,
                Microphone = defaults.Microphone,
                MicrophoneVolume = defaults.MicrophoneVolume,
                NoiseCancellation = defaults.NoiseCancellation,
            };
        }

        // Version 4 Corrects The Length, Save Sound And Game Audio
        var updated = (
            settings with
            {
                ReplaySeconds = defaults.ReplaySeconds,
                SaveSound = defaults.SaveSound,
                OnlyGameAndDiscord = defaults.OnlyGameAndDiscord,
                DefaultsVersion = CurrentDefaults,
            }
        ).Normalized();
        updated.Save();
        return updated;
    }

    public UserSettings WithDefaults()
    {
        // The Settings Page's Values, Its Clips Folder And Games Stay
        return new UserSettings() with
        {
            ClipsFolder = ClipsFolder,
            RemovedGames = RemovedGames,
            AddedGames = AddedGames,
            GameSettings = GameSettings,
            ExportAudio = ExportAudio,
            ExportMicrophone = ExportMicrophone,
            ExportGameVolume = ExportGameVolume,
            ExportMicrophoneVolume = ExportMicrophoneVolume,
            ExportVideo = ExportVideo,
            ExportVoice = ExportVoice,
            ExportVoiceVolume = ExportVoiceVolume,
            DefaultsVersion = DefaultsVersion,
            ClipSort = ClipSort,
            AttemptedUpdate = AttemptedUpdate,
            SeenCommit = SeenCommit,
            ClipsSeenAt = ClipsSeenAt,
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
            if (old != now)
            {
                // Masked By ForLog, Only Set Or Removed Shows
                yield return property.GetValue(masked) is MaskedSecret
                || property.GetValue(maskedBefore) is MaskedSecret
                    ? $"{property.Name} {(property.GetValue(this) is null ? "Removed" : "Set")}"
                    : $"{property.Name} {old} -> {now}";
            }
        }
    }

    public void Save()
    {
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
            s_logger.Warn($"Failed To Save Settings {exception.GetType().Name}");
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
            // A Renewed Key Reads Set, Plain Values Old Then New
            && Changes(fresh with { CloudToken = "new" }, fresh with { CloudToken = "old" })
                is ["CloudToken Set"]
            && Changes(fresh, fresh with { DiscordWebhook = "old" }) is ["DiscordWebhook Removed"]
            && Changes(fresh with { FrameRate = 30 }, fresh) is ["FrameRate 60 -> 30"];
    }

    private static string? Protect(string? secret)
    {
        if (secret is null)
        {
            return null;
        }

        var plain = Encoding.UTF8.GetBytes(secret);
        var handle = GCHandle.Alloc(plain, GCHandleType.Pinned);
        try
        {
            var input = new DataBlob(plain.Length, handle.AddrOfPinnedObject());

            // Windows Refusing Keeps The Value Plain, Never Loses It
            return CryptProtectData(in input, 0, 0, 0, 0, NoPrompt, out var output)
                ? ProtectedPrefix + Convert.ToBase64String(Taken(output))
                : secret;
        }
        finally
        {
            handle.Free();
        }
    }

    private static string? Unprotect(string? stored)
    {
        // Older Files Hold It Plain, Encrypted At The Next Save
        if (stored?.StartsWith(ProtectedPrefix, StringComparison.Ordinal) != true)
        {
            return stored;
        }

        var sealedBytes = new byte[stored.Length];
        if (
            !Convert.TryFromBase64String(
                stored[ProtectedPrefix.Length..],
                sealedBytes,
                out var length
            )
        )
        {
            return null;
        }

        var handle = GCHandle.Alloc(sealedBytes, GCHandleType.Pinned);
        try
        {
            var input = new DataBlob(length, handle.AddrOfPinnedObject());
            return CryptUnprotectData(in input, 0, 0, 0, 0, NoPrompt, out var output)
                ? Encoding.UTF8.GetString(Taken(output))
                : null;
        }
        finally
        {
            handle.Free();
        }
    }

    private static byte[] Taken(DataBlob blob)
    {
        // Windows Allocated It, Copied Out And Freed
        var bytes = new byte[blob.Size];
        Marshal.Copy(blob.Data, bytes, 0, blob.Size);
        Marshal.FreeHGlobal(blob.Data);
        return bytes;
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
            CloudOffered = CloudOffered || CloudUser is not null,
            SystemAudioDeviceId = SystemAudioDeviceId ?? "",
            MicrophoneDeviceId = MicrophoneDeviceId ?? "",
            Hotkey = HotkeyGesture.Parse(Hotkey).ToString(),
            ClipsFolder = Path.IsPathFullyQualified(ClipsFolder ?? "") ? ClipsFolder : null,
            SaveSoundVolume = double.IsFinite(SaveSoundVolume)
                ? Math.Clamp(Math.Round(SaveSoundVolume, 1), 0.1, 1)
                : defaults.SaveSoundVolume,
            MicrophoneVolume = double.IsFinite(MicrophoneVolume)
                ? Math.Clamp(Math.Round(MicrophoneVolume, 1), 0.1, MaximumVolume)
                : defaults.MicrophoneVolume,
            VoiceVolume = double.IsFinite(VoiceVolume)
                ? Math.Clamp(Math.Round(VoiceVolume, 1), 0.1, MaximumVolume)
                : defaults.VoiceVolume,
            ExportGameVolume = double.IsFinite(ExportGameVolume)
                ? Math.Clamp(Math.Round(ExportGameVolume, 1), 0.1, 1)
                : defaults.ExportGameVolume,
            ExportMicrophoneVolume = double.IsFinite(ExportMicrophoneVolume)
                ? Math.Clamp(Math.Round(ExportMicrophoneVolume, 1), 0.1, 1)
                : defaults.ExportMicrophoneVolume,
            ExportVoiceVolume = double.IsFinite(ExportVoiceVolume)
                ? Math.Clamp(Math.Round(ExportVoiceVolume, 1), 0.1, 1)
                : defaults.ExportVoiceVolume,
            OfferedApps = OfferedApps?.Where(key => !string.IsNullOrWhiteSpace(key)).ToArray(),
            DiscordWebhook = DiscordPost.WebhookOf(DiscordWebhook),
            DiscordChannel = DiscordPost.WebhookOf(DiscordWebhook) is null
                ? null
                : DiscordChannel ?? "Discord",
            DiscordLimit =
                double.IsFinite(DiscordLimit) && DiscordLimit >= SizeBudget.ServerLimit
                    ? DiscordLimit
                    : defaults.DiscordLimit,
            DiscordRefused =
                DiscordRefused is { } refused && double.IsFinite(refused) && refused >= DiscordLimit
                    ? refused
                    : null,
            PlayerVolume = double.IsFinite(PlayerVolume)
                ? Math.Clamp(Math.Round(PlayerVolume, 1), 0.1, 1)
                : defaults.PlayerVolume,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DataBlob(int Size, nint Data);

    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        in DataBlob input,
        nint description,
        nint entropy,
        nint reserved,
        nint prompt,
        int flags,
        out DataBlob output
    );

    [LibraryImport("crypt32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        in DataBlob input,
        nint description,
        nint entropy,
        nint reserved,
        nint prompt,
        int flags,
        out DataBlob output
    );
}
