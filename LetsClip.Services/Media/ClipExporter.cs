using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Integration;
using NLog;

namespace LetsClip.Services.Media;

public sealed record ExportRequest(
    string SourcePath,
    TrimRange Range,
    double? Limit,
    int? AudioTrack,
    string ExportsFolder,
    CropBox? Crop = null,
    bool Video = true,
    IReadOnlyList<SoundPick>? Balance = null,
    DiscordSend? Send = null,
    string? Done = null,
    CloudSend? Cloud = null,
    bool PlaysAnywhere = false
)
{
    public bool IsBalanced => Balance is not null;
}

public sealed record DiscordSend(
    DiscordTarget Target,
    string? Message,
    double Limit,
    ExportRequest? Smaller,
    bool Itself,
    bool Trial
);

public sealed record CloudSend(string Token, DiscordTarget? Target);

public sealed record ExportChoice(
    ClipInfo Clip,
    MediaInfo Media,
    TrimRange Range,
    SoundMix Mix,
    bool Video
);

public sealed record ExportProgress(string Phase, double Fraction);

public sealed class ExportException(string message) : Exception(message);

public sealed record DiscordCopy(
    ExportRequest? Request,
    string? Problem,
    bool Itself = false,
    double Megabytes = 0,
    string? Warning = null
);

public static partial class ClipExporter
{
    private const double DurationTolerance = 0.25;

    private const int AttemptsPerEncoder = 3;

    internal const double HardwareAim = 0.9;

    private const double UsualLanding = 0.93;

    private const double KeyframeShare = 6;

    private const double FitKeyframeSeconds = 2;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_stall = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan s_finish = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan s_hardwareStart = TimeSpan.FromSeconds(10);

    private const double UnlimitedMegabytes = 1_000_000;

    private const double MegabytesPerMebibyte = 1.048576;

    private const string BlurryWarning = "This is long for Discord and will look very blurry";

    internal const string RejectedMessage = "The new file did not check out so nothing was kept";
    internal const string GoneMessage = "The clip could not be read and may have moved";
    public const string InUseMessage = "The clip could not be read and may be in use";
    internal const string FullMessage = "The disk is full and needs some free space";
    internal const string RefusedMessage = "Cannot write to the clips folder";

    private const double TargetLoudness = -14;
    private const double MostBoost = 10;
    private const double PeakCeiling = -3;
    private const double MostLimiting = 6;
    private const string PeakLimit = "alimiter=limit=0.708:level=0:latency=1";
    private const string RecordedLimit = "alimiter=limit=0.95:level=0:latency=1";

    static ClipExporter()
    {
        Debug.Assert(SelfTestPasses());
    }

    internal static bool IsEncoderFault(Exception exception)
    {
        return exception
            is TimeoutException
                or ExportException { Message: not (FullMessage or RefusedMessage or InUseMessage) };
    }

    internal static ExportException Unread(string path)
    {
        return new(File.Exists(path) ? InUseMessage : GoneMessage);
    }

    internal static double Rounded(double seconds)
    {
        return seconds < 10 ? Math.Max(1, Math.Round(seconds))
            : seconds < 60 ? Math.Round(seconds / 5) * 5
            : Math.Round(seconds / 10) * 10;
    }

    public static (int Width, int Height) OutputSize(
        int width,
        int height,
        int lines = SizeBudget.FullLines
    )
    {
        var portrait = height > width;
        var across = lines * 16 / 9.0;
        var scale = Math.Min(
            1,
            Math.Min((portrait ? lines : across) / width, (portrait ? across : lines) / height)
        );
        return (EvenUp(width * scale), EvenUp(height * scale));
    }

    private static double NextBitrate(List<(double Bitrate, long Size)> tries, long target)
    {
        var (bitrate, size) = tries[^1];
        var proportional = bitrate * target / size * 0.97;
        if (tries.Count < 2)
        {
            return proportional;
        }

        var (earlierBitrate, earlierSize) = tries[^2];
        var bytesPerBit = (size - earlierSize) / (bitrate - earlierBitrate);
        var aimed =
            bytesPerBit > 0 ? bitrate - ((size - (target * 0.97)) / bytesPerBit) : bitrate / 2;

        return Math.Clamp(aimed, Math.Min(bitrate / 2, proportional), proportional);
    }

    public static (double VideoBits, long Bytes) WeighEncode(
        long clipBytes,
        MediaInfo media,
        TrimRange range,
        CropBox? crop,
        IReadOnlyList<int> tracks
    )
    {
        var (width, height, _, _) = (crop ?? CropBox.Whole).PixelsOf(media.Width, media.Height);
        var share = width * height / (media.Width * (double)media.Height);
        var frameRate = FrameRateOf(media, planned: false);
        const double UsualSound = SizeBudget.AudioBitsPerSecond / 8;
        double Pictures(double mostPerKey = double.MaxValue) =>
            share
            * (
                media.Packets is { } packets
                    ? SizeBudget.EncodedPictureBytes(packets, range, frameRate, mostPerKey)
                    : Math.Max(
                        0,
                        (clipBytes / media.Duration) - (media.AudioTrackCount * UsualSound)
                    ) * range.Length
            );
        var sound = tracks.Sum(track =>
            media.Packets is { } listed ? SizeBudget.SoundBytesPerSecond(listed, track) : UsualSound
        );

        var bits = Math.Max(
            SizeBudget.LeastGoodBits(width, height, frameRate),
            Pictures() * 8 / range.Length
        );

        var mostPerKey = KeyframeShare * bits * HardwareAim / 8 / frameRate / share;
        return (bits, (long)((Pictures(mostPerKey) * UsualLanding) + (sound * range.Length)));
    }

    public static double FrameRateOf(MediaInfo media, bool planned)
    {
        var rate = media.FrameRate is > 1 and < 241 ? Math.Round(media.FrameRate) : 60;
        return planned ? Math.Min(rate, 60) : rate;
    }

    public static (int? Track, IReadOnlyList<SoundPick>? Balance) SoundOf(
        MediaInfo media,
        SoundMix mix
    )
    {
        if (!media.HasAudio)
        {
            return (null, null);
        }

        if (!media.HasSeparateTracks)
        {
            return (mix.Game ? 0 : null, null);
        }

        var kept = media.HeardParts.Where(mix.Keeps).ToList();
        var picks = kept.Select(stem => new SoundPick(
                media.TrackOf(stem)!.Value,
                mix.LevelOf(stem)
            ))
            .ToList();
        var untouched = picks.TrueForAll(pick => pick.Volume == 1);
        return kept.Count switch
        {
            0 => (null, null),
            _ when untouched && kept.Count == media.HeardParts.Count => (0, null),
            1 when untouched => (picks[0].Track, null),
            _ => (0, picks),
        };
    }

    public static double[] LevelsOf(MediaInfo media, SoundMix mix)
    {
        var (picked, balance) = SoundOf(media, mix);
        return
        [
            .. Enumerable
                .Range(0, media.Parts.Count + 1)
                .Select(track =>
                    balance is not null
                        ? balance.FirstOrDefault(pick => pick.Track == track)?.Volume ?? 0
                    : track == picked ? 1
                    : 0
                ),
        ];
    }

    public static bool KeepsVideo(MediaInfo media, bool video, SoundMix mix)
    {
        return video || SoundOf(media, mix).Track is null;
    }

    public static long CopyBytes(
        long clipBytes,
        MediaInfo media,
        TrimRange range,
        IReadOnlyList<int> tracks,
        bool video
    )
    {
        if (video && !range.CutsShort(media.Duration) && tracks.Count == media.AudioTrackCount)
        {
            return clipBytes;
        }

        var leftOut = (media.AudioTrackCount - tracks.Count) * SizeBudget.AudioBitsPerSecond / 8;
        var estimate = video
            ? Math.Max(0, (clipBytes / media.Duration) - leftOut) * range.Length
            : tracks.Count * range.Length * SizeBudget.AudioBitsPerSecond / 8;
        return Math.Min(
            clipBytes,
            media.Packets is { } packets
                ? SizeBudget.CopyBytes(packets, range, tracks, video)
                : (long)estimate
        );
    }

    public static string KeyOf(ExportChoice choice, string destination)
    {
        var (clip, _, range, mix, video) = choice;
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{range.Start:0.000}|{range.End:0.000}|{mix}|{video}||{clip.WrittenUtc.Ticks}|{destination}{(range.HasGap ? $"|{range.GapStart:0.000}|{range.GapEnd:0.000}" : "")}"
        );
        return HashOf(text);
    }

    public static string LinkKeyOf(string link, string destination)
    {
        return HashOf($"{link}|{destination}");
    }

    private static string HashOf(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static DiscordCopy ForDiscord(ExportChoice choice, double limit)
    {
        var (clip, media, range, mix, video) = choice;
        var (track, balance) = SoundOf(media, mix);
        var keepsVideo = KeepsVideo(media, video, mix);
        var weighed = CopyBytes(
            clip.SizeBytes,
            media,
            range,
            track is { } kept ? [kept] : [],
            keepsVideo
        );

        var planned = !keepsVideo || weighed > limit * 1e6;
        var everyTrack = media.HasSeparateTracks
            ? track == 0 && balance is null
            : track is not null == media.HasAudio;

        var itself =
            !planned
            && keepsVideo
            && everyTrack
            && !range.CutsShort(media.Duration)
            && clip.SizeBytes <= limit * 1e6;

        var shape = new ExportShape(
            range.Length,
            FrameRateOf(media, planned: true),
            track is not null,
            keepsVideo
        );
        var budget = planned ? SizeBudget.Plan(limit, shape) : null;
        if (budget?.Verdict == BudgetVerdict.TooSmall)
        {
            var longest = SizeBudget.LongestSeconds(limit, shape);
            var shown = longest >= 60 ? Math.Floor(longest / 60) * 60 : Math.Floor(longest);
            return new(null, $"Only about {Formatter.FormatDuration(shown)} fit on Discord");
        }

        return new(
            new ExportRequest(
                clip.Path,
                range,
                planned ? limit : null,
                track,
                ClipLibrary.ExportsOf(clip.Path),
                Video: keepsVideo,
                Balance: balance
            ),
            null,
            itself,
            (itself ? clip.SizeBytes : budget?.TargetBytes ?? weighed) / 1e6,
            budget?.Verdict == BudgetVerdict.Blurry ? BlurryWarning : null
        );
    }

    public static DiscordCopy ToChannel(
        ExportChoice choice,
        DiscordTarget target,
        string? message,
        double limit,
        double? refused
    )
    {
        var asIs = ForDiscord(choice, UnlimitedMegabytes) is { Request.Limit: null } whole
            ? whole
            : null;
        var fitted = ForDiscord(choice, limit);
        var most = SizeBudget
            .ServerLimits.Select(size => size * MegabytesPerMebibyte)
            .LastOrDefault(size => !(size >= refused));
        var trial =
            asIs is not null
            && fitted.Request is not { Limit: null }
            && asIs.Megabytes > limit
            && asIs.Megabytes <= most;
        List<(DiscordCopy Copy, bool Trial)> tries = [];
        if (asIs is not null && (asIs.Megabytes <= limit || trial))
        {
            tries.Add((asIs, trial));
        }

        if (tries is [] || trial)
        {
            if (fitted.Problem is not null)
            {
                return fitted;
            }

            tries.Add((fitted with { Megabytes = limit }, false));
        }

        var floorNeeded = tries[^1].Copy.Megabytes > SizeBudget.ServerLimit;
        if (
            floorNeeded && ForDiscord(choice, SizeBudget.ServerLimit) is { Request: not null } floor
        )
        {
            tries.Add((floor with { Megabytes = SizeBudget.ServerLimit }, false));
        }

        ExportRequest? next = null;
        for (var index = tries.Count - 1; index >= 0; index--)
        {
            var (copy, trying) = tries[index];
            next = copy.Request! with
            {
                Send = new DiscordSend(target, message, copy.Megabytes, next, copy.Itself, trying),
            };
        }

        return new(
            next,
            null,
            Warning: tries.Exists(entry => entry.Copy.Warning is not null) ? BlurryWarning : null
        );
    }

    private static bool SelfTestPasses()
    {
        var media = new MediaInfo(60, "h264", "yuv420p", 1920, 1080, 60, "aac", null, 1);
        var clip = new ClipInfo(
            "Clip.mp4",
            "Clip.mp4",
            DateTimeOffset.UnixEpoch,
            60,
            60_000_000,
            null,
            null,
            null,
            1920,
            1080,
            60,
            null,
            DateTime.UnixEpoch,
            false
        );
        var choice = new ExportChoice(clip, media, TrimRange.Whole(60), new SoundMix(), true);
        var target = new DiscordTarget("Bot", "Channel");
        bool Tries(long bytes, double refusedAt) =>
            ToChannel(
                choice with
                {
                    Clip = clip with { SizeBytes = bytes },
                },
                target,
                null,
                20,
                refusedAt
            ).Request
                is { Send.Trial: true };
        var sent = ToChannel(choice, target, null, 20, null).Request;
        var refused = ToChannel(choice, target, null, 20, 50).Request;
        var boosted = ToChannel(choice, target, null, 50, null).Request;
        var small = ToChannel(
            choice with
            {
                Clip = clip with { SizeBytes = 10_000_000 },
            },
            target,
            null,
            20,
            null
        ).Request;

        var first = NextBitrate([(10_000_000, 51_400_000)], 47_500_000);
        var second = NextBitrate([(10_000_000, 51_400_000), (first, 50_700_000)], 47_500_000);

        var parts = media with
        {
            AudioTrackCount = 3,
            Stems = [AudioTracks.Game, AudioTracks.Microphone],
        };
        var slightlyOver = ToChannel(
            choice with
            {
                Media = parts,
                Clip = clip with { SizeBytes = 21_400_000 },
            },
            target,
            null,
            20,
            null
        ).Request;
        var quietMicrophone = parts with
        {
            Packets = new PacketMap([], [], [], 0, 0, [16_000, 100]),
        };
        return sent
                is {
                    Limit: null,
                    Send:
                    {
                        Limit: 60,
                        Trial: true,
                        Itself: true,
                        Smaller.Send: { Limit: 20, Trial: false, Smaller: null }
                    },
                }
            && boosted
                is {
                    Send:
                    {
                        Limit: 60,
                        Trial: true,
                        Smaller.Send: { Limit: 50, Smaller.Send: { Limit: 20, Smaller: null } }
                    }
                }
            && refused is { Limit: 20, Send: { Limit: 20, Trial: false, Smaller: null } }
            && Tries(52_000_000, 60)
            && !Tries(53_000_000, 60)
            && Tries(20_900_000, 50)
            && !Tries(21_000_000, 50)
            && small is { Limit: null, Send: { Itself: true, Smaller: null } }
            && slightlyOver is { Limit: null, Send: { Itself: false, Trial: false, Smaller: null } }
            && Math.Abs(first - (10_000_000 * 47.5 / 51.4 * 0.97)) < 1
            && second < first * 0.75
            && second >= first / 2
            && NextBitrate([(10_000_000, 30_000_000), (9_000_000, 31_000_000)], 20_000_000)
                == 4_500_000
            && NextBitrate([(10_000_000, 45_900_000), (4_200_000, 41_800_000)], 18_400_000)
                is var noisy
            && Math.Abs(noisy - (4_200_000.0 * 18_400_000 / 41_800_000 * 0.97)) < 1
            && FrameRateOf(new MediaInfo(5, "h264", null, 0, 0, 239.9, null, null), true) == 60
            && FrameRateOf(new MediaInfo(5, "h264", null, 0, 0, 0, null, null), false) == 60
            && FrameRateOf(new MediaInfo(5, "h264", null, 0, 0, 143.9, null, null), false) == 144
            && OutputSize(2550, 1434) == (1920, 1080)
            && Rounded(0.2) == 1
            && Rounded(7.4) == 7
            && Rounded(23) == 25
            && Rounded(84) == 80
            && SoundOf(parts, new SoundMix(Microphone: false)) is (1, null)
            && SoundOf(parts, new SoundMix()) is (0, null)
            && SoundOf(parts, new SoundMix(MicrophoneVolume: 0.5))
                is (0, [{ Track: 1, Volume: 1 }, { Track: 2, Volume: 0.5 }])
            && SoundOf(quietMicrophone, new SoundMix()) is (0, null)
            && SoundOf(quietMicrophone, new SoundMix(GameVolume: 0.5))
                is (0, [{ Track: 1, Volume: 0.5 }])
            && LevelsOf(parts, new SoundMix(Microphone: false, GameVolume: 0.3)) is [0, 0.3, 0]
            && LevelsOf(parts, new SoundMix()) is [1, 0, 0]
            && LevelsOf(parts, new SoundMix(Microphone: false)) is [0, 1, 0]
            && LevelsOf(parts, new SoundMix(MicrophoneVolume: 0.5)) is [0, 1, 0.5]
            && LevelsOf(parts, new SoundMix(false, false, false)) is [0, 0, 0];
    }
}
