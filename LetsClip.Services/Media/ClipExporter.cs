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
    long CropBytes = 0,
    string? SoundName = null,
    DiscordSend? Send = null,
    string? Done = null,
    CloudSend? Cloud = null
)
{
    // Sound Parts Mixed Anew, Each At Its Own Level
    public bool IsBalanced => AudioTrack == 0 && Balance is { Count: > 1 };
}

public sealed record DiscordSend(
    string Webhook,
    string? Message,
    double Limit,
    ExportRequest? Smaller = null,
    bool Itself = false,
    bool Trial = false
);

// The Clip's Own File Goes Up, Then Leaves The PC
public sealed record CloudSend(string Token);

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

// Itself Means The Clip's Own File Already Fits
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

    // Single Pass AMF Overshot Its Average By 5 To 8%
    private const double HardwareAim = 0.9;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan s_stall = TimeSpan.FromSeconds(15);

    // AMF Shows Progress Within A Second, A Silent Start Hung
    private static readonly TimeSpan s_hardwareStart = TimeSpan.FromSeconds(5);

    // A Copy As It Is, Never Shrunk For A Limit
    internal const double UnlimitedMegabytes = 1_000_000;

    // Past This No Server Takes A File, However Boosted
    private const double MostTrialMegabytes = 100;

    private const string BlurryWarning = "This is long for Discord, it will look very blurry";

    private const string TooSmallMessage = "Too long for Discord's limit, pick a shorter selection";

    private const string RejectedMessage = "The exported file did not check out, nothing was kept";

    // Encoded Sound Lands Near Streaming Loudness, Peaks Kept Under
    private const double TargetLoudness = -14;
    private const double MostBoost = 10;
    private const double PeakCeiling = -3;
    private const double MostLimiting = 6;
    private const string PeakLimit = "alimiter=limit=0.708:level=0:latency=1";

    // Probing, Testing The Encoder And Checking, Measured Beside The Encode
    private const double StartSeconds = 1;

    // Measured Over 1080p60 HEVC On AMF And Two x264 Passes
    private const double HardwarePixelsPerSecond = 500_000_000;
    private const double SoftwarePixelsPerSecond = 160_000_000;
    private const double CopyBytesPerSecond = 400_000_000;

    // Decoding A Source Frame Weighs Like Half A Megapixel, Measured
    private const double FramePixels = 500_000;

    // Times Faster Than Real Time, Measured Over 30 Minutes
    private const double LoudnessSpeed = 700;
    private const double OpusSpeed = 200;

    // The Last Export's Pace, Unknown Until One Ran
    private static double? s_pixelsPerSecond;

    static ClipExporter()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static double EncodeSeconds(
        (int Width, int Height, double FrameRate) output,
        double sourceFrameRate,
        double seconds,
        bool video,
        bool sound
    )
    {
        // Ponytail: Measured Per Run, The First Takes The Usual Pace
        var pace = s_pixelsPerSecond ??= VideoEncoders
            .Candidates()
            .Any(encoder => encoder.IsHardware)
            ? HardwarePixelsPerSecond
            : SoftwarePixelsPerSecond;
        var pictures = video ? PixelsOf(output, sourceFrameRate, seconds) / pace : 0;

        // Sound Is Measured First, Opus Then Encodes It Alone
        var sounds = sound ? (seconds / LoudnessSpeed) + (video ? 0 : seconds / OpusSpeed) : 0;
        return Rounded(StartSeconds + pictures + sounds);
    }

    private static double PixelsOf(
        (int Width, int Height, double FrameRate) output,
        double sourceFrameRate,
        double seconds
    )
    {
        // Tiny Frames Still Cost Their Source Frame's Decoding
        return seconds
            * (
                (output.Width * (double)output.Height * output.FrameRate)
                + (FramePixels * sourceFrameRate)
            );
    }

    public static double CopySeconds(long bytes)
    {
        return Rounded((StartSeconds / 2) + (bytes / CopyBytesPerSecond));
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

    public static long CropBytes(
        long clipBytes,
        MediaInfo media,
        TrimRange range,
        CropBox crop,
        bool withAudio
    )
    {
        // Off Keeps The Selection's Bits Per Pixel Over The Crop
        var (width, height, _, _) = crop.PixelsOf(media.Width, media.Height);
        var kept = width * height / (double)(media.Width * media.Height);
        var soundBytesPerSecond = media.AudioTrackCount * SizeBudget.AudioBitsPerSecond / 8;
        var pictureBytes = media.Packets is { } packets
            ? SizeBudget.PictureBytes(packets, range)
            : Math.Max(0, (clipBytes / media.Duration) - soundBytesPerSecond) * range.Length;

        // One Sound Track Encoded Beside It, Or None
        var soundBytes = withAudio ? SizeBudget.AudioBitsPerSecond / 8 * range.Length : 0;
        return (long)((pictureBytes * kept) + soundBytes);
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
            1 => (picks[0].Track, null),
            _ when kept.Count == media.HeardParts.Count && picks.All(pick => pick.Volume == 1) => (
                0,
                null
            ),
            _ => (0, picks),
        };
    }

    public static string? SoundNameOf(MediaInfo media, SoundMix mix)
    {
        // Named For Its Parts, So Exported Says What Left
        var kept = media.HeardParts.Where(mix.Keeps).ToList();
        return kept.Count > 0 ? AudioTracks.MixOf(kept) : null;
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
        bool video = true
    )
    {
        // The Whole Clip Is The File, A Part Never More
        if (video && !range.CutsShort(media.Duration) && tracks.Count == media.AudioTrackCount)
        {
            return clipBytes;
        }

        // Without Packets, A Share Of The File Or Usual Sound
        var estimate = video
            ? clipBytes * range.Length / media.Duration
            : tracks.Count * range.Length * SizeBudget.AudioBitsPerSecond / 8;
        return Math.Min(
            clipBytes,
            media.Packets is { } packets
                ? SizeBudget.CopyBytes(packets, range, tracks, video)
                : (long)estimate
        );
    }

    public static string KeyOf(ExportChoice choice, string? destination = null)
    {
        // The Selection As Chosen, Any Edit Or Cut Gives Another
        var (clip, _, range, mix, video, crop, _) = choice;
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{range.Start:0.000}|{range.End:0.000}|{mix}|{video}|{crop}|{clip.WrittenUtc.Ticks}|{destination}"
        );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    public static DiscordCopy ForDiscord(ExportChoice choice, double limit)
    {
        // The Editor's Rules From A Card, Crop And Balance Included
        var (clip, media, range, mix, video, crop, folder) = choice;
        var (track, balance) = SoundOf(media, mix);
        var keepsVideo = KeepsVideo(media, video, mix);
        var cropped = keepsVideo && crop is { } box && box.Changes(media.Width, media.Height);
        var balanced = balance is not null;
        var copied = CopyBytes(
            clip.SizeBytes,
            media,
            range,
            track is { } kept ? [kept] : [],
            keepsVideo
        );

        var (frameWidth, frameHeight, _, _) = cropped
            ? crop!.PixelsOf(media.Width, media.Height)
            : (media.Width, media.Height, 0, 0);
        var cropBytes = cropped
            ? CropBytes(clip.SizeBytes, media, range, crop!, track is not null)
            : 0;

        // A Crop Fitting The Limit Exports Like Off, Floor Included
        var offShape = new ExportShape(
            range.Length,
            frameWidth,
            frameHeight,
            FrameRateOf(media, planned: false),
            track is not null
        );
        var weighed = cropped ? SizeBudget.Keep(cropBytes / 1e6, offShape).TargetBytes : copied;

        // Sound Alone Becomes Opus, Which Discord Plays Inline
        var planned = !keepsVideo || weighed > limit * 1e6;
        var everyTrack = media.HasSeparateTracks
            ? track == 0 && !balanced
            : track is not null == media.HasAudio;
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
            return new(null, $"Too long for Discord, about {Formatter.FormatDuration(shown)} fit");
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
                Balance: balance,
                CropBytes: cropBytes,
                SoundName: SoundNameOf(media, mix)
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
            && asIs.Megabytes <= MostTrialMegabytes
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
            false,
            null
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
            && OutputSize(2550, 1434, SizeBudget.Keep(30, new(3, 2550, 1434, 144, true)).Lines)
                == (2550, 1434)
            && OutputSize(2550, 1434) == (1920, 1080)
            && Rounded(0.2) == 1
            && Rounded(7.4) == 7
            && Rounded(23) == 25
            && Rounded(84) == 80;
    }
}
