using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using NLog;

namespace LetsClip.Services.Media;

public sealed record ExportRequest(
    string SourcePath,
    TrimRange Range,
    double? Limit,
    double FrameRate,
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
    // Sound Parts Mixed Anew, Each At Its Own Level
    public bool IsBalanced => AudioTrack == 0 && Balance is { Count: > 1 };
}

public sealed record DiscordSend(
    string Webhook,
    string? Message,
    double Limit,
    ExportRequest? Smaller,
    bool Itself,
    bool Trial
);

public sealed record CloudSend(string Token, string? Webhook);

public sealed record ExportChoice(
    ClipInfo Clip,
    MediaInfo Media,
    TrimRange Range,
    SoundMix Mix,
    bool Video,
    CropBox? Crop,
    string Folder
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
    // A Shorter Result Means Part Of The Selection Was Lost
    private const double DurationTolerance = 0.25;

    // A Third Try Follows The Line The First Two Drew
    private const int AttemptsPerEncoder = 3;

    // Single Pass AMF Overshot Its Average By 4 To 10%
    internal const double HardwareAim = 0.9;

    // Middle Of Where It Lands, Measured 88 To 98%
    private const double UsualLanding = 0.93;

    // A Keyframe's Most Over An Average Frame, Measured On AMF
    private const double KeyframeShare = 6;

    // A Fit's Keyframe Interval
    private const double FitKeyframeSeconds = 2;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_stall = TimeSpan.FromSeconds(15);

    // AMF Shows Progress In A Second, Quick Sync In Three
    private static readonly TimeSpan s_hardwareStart = TimeSpan.FromSeconds(10);

    // A Copy As It Is, Never Shrunk For A Limit
    private const double UnlimitedMegabytes = 1_000_000;

    private const string BlurryWarning = "This is long for Discord and will look very blurry";

    private const string TooSmallMessage = "Pick a shorter selection to fit Discord's limit";

    internal const string RejectedMessage = "The new file did not check out so nothing was kept";
    internal const string GoneMessage = "The clip could not be read and may have moved";
    internal const string FullMessage = "The disk is full and needs some free space";

    // Encoded Sound Lands Near Streaming Loudness, Peaks Kept Under
    private const double TargetLoudness = -14;
    private const double MostBoost = 10;
    private const double PeakCeiling = -3;
    private const double MostLimiting = 6;
    private const string PeakLimit = "alimiter=limit=0.708:level=0:latency=1";

    static ClipExporter()
    {
        Debug.Assert(SelfTestPasses());
    }

    internal static double Rounded(double seconds)
    {
        // Whole Seconds, Then Fives, Then Tens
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
        // A 16 By 9 Box In Its Orientation, Never Upscaled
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
        // The Miss Plus Margin, Then Along Two Tries' Line
        var (bitrate, size) = tries[^1];
        var proportional = bitrate * target / size * 0.97;
        if (tries.Count < 2)
        {
            return proportional;
        }

        // Quick Sync Barely Shrank At Lower Bitrates, Step Harder
        var (earlierBitrate, earlierSize) = tries[^2];
        var bytesPerBit = (size - earlierSize) / (bitrate - earlierBitrate);
        var aimed =
            bytesPerBit > 0 ? bitrate - ((size - (target * 0.97)) / bytesPerBit) : bitrate / 2;

        // Never Below Half, Unless Even The Proportional Step Is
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
        // The Selection's Bits Per Pixel Over The Crop
        // Ponytail: Kept Part Counted As Busy As The Whole
        var (width, height, _, _) = (crop ?? CropBox.Whole).PixelsOf(media.Width, media.Height);
        var share = width * height / (media.Width * (double)media.Height);
        var frameRate = FrameRateOf(media, planned: false);
        const double usualSound = SizeBudget.AudioBitsPerSecond / 8;
        double Pictures(double mostPerKey = double.MaxValue) =>
            share
            * (
                media.Packets is { } packets
                    ? SizeBudget.EncodedPictureBytes(packets, range, frameRate, mostPerKey)
                    : Math.Max(
                        0,
                        (clipBytes / media.Duration) - (media.AudioTrackCount * usualSound)
                    ) * range.Length
            );
        var sound = tracks.Sum(track =>
            media.Packets is { } listed ? SizeBudget.SoundBytesPerSecond(listed, track) : usualSound
        );

        // Never Aimed Under A Good Picture
        var bits = Math.Max(
            SizeBudget.LeastGoodBits(width, height, frameRate),
            Pictures() * 8 / range.Length
        );

        // A Still Picture's Keyframes Shrink To What The Aim Allows
        var mostPerKey = KeyframeShare * bits * HardwareAim / 8 / frameRate / share;
        return (bits, (long)((Pictures(mostPerKey) * UsualLanding) + (sound * range.Length)));
    }

    public static double FrameRateOf(MediaInfo media, bool planned)
    {
        // Odd Probes Read As 60, A Plan Stops At 60
        var rate = media.FrameRate is > 1 and < 241 ? Math.Round(media.FrameRate) : 60;
        return planned ? Math.Min(rate, 60) : rate;
    }

    public static (int? Track, IReadOnlyList<SoundPick>? Balance) SoundOf(
        MediaInfo media,
        SoundMix mix
    )
    {
        // One Track, The Mix As Recorded, Or Parts Mixed Anew
        if (!media.HasAudio)
        {
            return (null, null);
        }

        if (!media.HasSeparateTracks)
        {
            return (mix.Game ? 0 : null, null);
        }

        // A Silent Part Changes Nothing, Kept Or Not
        var kept = media.HeardParts.Where(mix.Keeps).ToList();
        var picks = kept.Select(stem => new SoundPick(
                media.TrackOf(stem)!.Value,
                mix.LevelOf(stem)
            ))
            .ToList();
        return kept.Count switch
        {
            0 => (null, null),
            _ when kept.Count == media.HeardParts.Count
                    && (kept.Count == 1 || picks.All(pick => pick.Volume == 1)) => (0, null),
            1 => (picks[0].Track, null),
            _ => (0, picks),
        };
    }

    public static bool KeepsVideo(MediaInfo media, bool video, SoundMix mix)
    {
        // Without Sound Kept, The Video Stays, Never Nothing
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
        // The Whole Clip Is The File, A Part Never More
        if (video && !range.CutsShort(media.Duration) && tracks.Count == media.AudioTrackCount)
        {
            return clipBytes;
        }

        // Without Packets, The File's Share Less Sound Left Out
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

    public static string KeyOf(ExportChoice choice, string? destination)
    {
        // The Selection As Chosen, Any Edit Or Cut Gives Another
        var (clip, _, range, mix, video, crop, _) = choice;
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{range.Start:0.000}|{range.End:0.000}|{mix}|{video}|{crop}|{clip.WrittenUtc.Ticks}|{destination}{(range.HasGap ? $"|{range.GapStart:0.000}|{range.GapEnd:0.000}" : "")}"
        );
        return HashOf(text);
    }

    public static string LinkKeyOf(string link, string destination)
    {
        // A Sent Link Holds Until The Link Or Channel Changes
        return HashOf($"{link}|{destination}");
    }

    private static string HashOf(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static DiscordCopy ForDiscord(ExportChoice choice, double limit)
    {
        // The Editor's Rules From A Card, Crop And Balance Included
        var (clip, media, range, mix, video, crop, folder) = choice;
        var (track, balance) = SoundOf(media, mix);
        var keepsVideo = KeepsVideo(media, video, mix);
        var cropped = keepsVideo && crop is { } box && box.Changes(media.Width, media.Height);
        var balanced = balance is not null;
        var (frameWidth, frameHeight, _, _) = cropped
            ? crop!.PixelsOf(media.Width, media.Height)
            : (media.Width, media.Height, 0, 0);

        // An Encode Weighs Its Aim, A Copy Its Packets
        var weighed =
            cropped || (range.HasGap && keepsVideo)
                ? (long)(
                    (
                        WeighEncode(
                            clip.SizeBytes,
                            media,
                            range,
                            cropped ? crop : null,
                            []
                        ).VideoBits + (track is null ? 0 : SizeBudget.AudioBitsPerSecond)
                    )
                    / 8
                    * range.Length
                )
                : CopyBytes(
                    clip.SizeBytes,
                    media,
                    range,
                    track is { } kept ? [kept] : [],
                    keepsVideo
                );

        // Sound Alone Becomes Opus, Which Discord Plays Inline
        var planned = !keepsVideo || weighed > limit * 1e6;
        var everyTrack = media.HasSeparateTracks
            ? track == 0 && !balanced
            : track is not null == media.HasAudio;

        // Itself Means The Clip's Own File Already Fits
        var itself =
            !cropped && !planned && keepsVideo && everyTrack && !range.CutsShort(media.Duration);

        var frameRate = FrameRateOf(media, planned);
        var (width, height) = planned
            ? OutputSize(frameWidth, frameHeight)
            : (frameWidth, frameHeight);
        var shape = new ExportShape(
            range.Length,
            width,
            height,
            frameRate,
            track is not null,
            keepsVideo
        );
        var budget = planned ? SizeBudget.Plan(limit, shape) : null;
        if (budget?.Verdict == BudgetVerdict.TooSmall)
        {
            // Whole Minutes Past A Minute, Whole Seconds Under One
            var longest = SizeBudget.LongestSeconds(limit, shape);
            var shown = longest >= 60 ? Math.Floor(longest / 60) * 60 : Math.Floor(longest);
            return new(null, $"Only about {Formatter.FormatDuration(shown)} fit on Discord");
        }

        return new(
            new ExportRequest(
                clip.Path,
                range,
                planned ? limit : null,
                frameRate,
                track,
                folder,
                Crop: cropped ? crop : null,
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
        string webhook,
        string? message,
        double limit,
        double? refused
    )
    {
        // The Selection As It Is First, When Nothing Must Encode
        var asIs = ForDiscord(choice, UnlimitedMegabytes)
            is { Request: { Limit: null, Crop: null } } whole
            ? whole
            : null;
        var trial =
            asIs is not null
            && asIs.Megabytes > limit
            && asIs.Megabytes <= SizeBudget.ServerLimits[^1]
            && !(asIs.Megabytes >= refused);
        List<(DiscordCopy Copy, bool Trial)> tries = [];
        if (asIs is not null && (asIs.Megabytes <= limit || trial))
        {
            tries.Add((asIs, trial));
        }

        // Then One Fit For What The Channel Took, Floor Behind
        var fitted = ForDiscord(choice, limit);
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

        // Built From The Smallest Up, Each Holding The Next Smaller
        ExportRequest? next = null;
        for (var index = tries.Count - 1; index >= 0; index--)
        {
            var (copy, trying) = tries[index];
            next = copy.Request! with
            {
                Send = new DiscordSend(webhook, message, copy.Megabytes, next, copy.Itself, trying),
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
        // A 60 MB Minute Goes Whole, Then 20 Or 50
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
        var choice = new ExportChoice(
            clip,
            media,
            TrimRange.Whole(60),
            new SoundMix(),
            true,
            null,
            "Exports"
        );
        var sent = ToChannel(choice, "Hook", null, 20, null).Request;
        var refused = ToChannel(choice, "Hook", null, 20, 50).Request;
        var boosted = ToChannel(choice, "Hook", null, 50, null).Request;
        var small = ToChannel(
            choice with
            {
                Clip = clip with { SizeBytes = 10_000_000 },
            },
            "Hook",
            null,
            20,
            null
        ).Request;

        // Quick Sync's Measured Miss, 51.4 Then 50.7 MB For 47.5
        var first = NextBitrate([(10_000_000, 51_400_000)], 47_500_000);
        var second = NextBitrate([(10_000_000, 51_400_000), (first, 50_700_000)], 47_500_000);

        // Parts Apart, One Alone, Both Whole, Balanced Or Heard Only
        var parts = media with
        {
            AudioTrackCount = 3,
            Stems = [AudioTracks.Game, AudioTracks.Microphone],
        };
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
            && small is { Limit: null, Send: { Itself: true, Smaller: null } }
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
            && SoundOf(quietMicrophone, new SoundMix(GameVolume: 0.5)) is (0, null);
    }
}
