using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using NLog;

namespace LetsClip.Services.Media;

public static class MediaProbe
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(20);

    private const string HeaderBytes = "100000";

    private const double ListingBytesPerSecond = 100_000_000;
    private static readonly TimeSpan s_longestListing = TimeSpan.FromSeconds(60);

    private static readonly ConcurrentDictionary<string, byte> s_unlisted = new();

    private const byte FirstLitLevel = 25;

    private static readonly JsonSerializerOptions s_json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly List<(string Key, MediaInfo Media)> s_recent = [];
    private const int RecentProbes = 4;

    static MediaProbe()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static async Task<MediaInfo?> ProbeAsync(
        string path,
        CancellationToken token,
        bool withPackets = false
    )
    {
        var key = KeyOf(path);
        if (Known(key, withPackets) is { } known)
        {
            return known;
        }

        var media =
            await ProbeStreamsAsync(path, token) is not { } probed ? null
            : withPackets
                ? probed.Media with
                {
                    Packets = await ListPacketsAsync(path, probed, token),
                }
            : probed.Media;
        Remember(key, media);
        return media;
    }

    private static MediaInfo? Known(string? key, bool withPackets)
    {
        lock (s_recent)
        {
            return s_recent
                .FindLast(recent =>
                    recent.Key == key && (!withPackets || recent.Media.Packets is not null)
                )
                .Media;
        }
    }

    private static string? KeyOf(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : null;
    }

    private static void Remember(string? key, MediaInfo? media)
    {
        if (key is null || media is null)
        {
            return;
        }

        lock (s_recent)
        {
            s_recent.Add((key, media));
            if (s_recent.Count > RecentProbes)
            {
                s_recent.RemoveAt(0);
            }
        }
    }

    public static async Task<(MediaInfo Media, Task<PacketMap?> Packets)?> ProbeThenListAsync(
        string path,
        CancellationToken token
    )
    {
        var key = KeyOf(path);
        if (Known(key, withPackets: true) is { } known)
        {
            return (known, Task.FromResult(known.Packets));
        }

        return await ProbeStreamsAsync(path, token) is { } probed
            ? (probed.Media, ListThenRememberAsync(key, path, probed, token))
            : null;
    }

    private static async Task<PacketMap?> ListThenRememberAsync(
        string? key,
        string path,
        Probed probed,
        CancellationToken token
    )
    {
        var packets = await ListPacketsAsync(path, probed, token);
        if (packets is not null)
        {
            Remember(key, probed.Media with { Packets = packets });
        }

        return packets;
    }

    private static async Task<Probed?> ProbeStreamsAsync(string path, CancellationToken token)
    {
        Task<ProcessResult> ProbeOnceAsync()
        {
            return FFmpeg.RunAsync(
                FFmpeg.FFprobePath,
                "Probe",
                [
                    "-v",
                    "error",
                    "-probesize",
                    HeaderBytes,
                    "-print_format",
                    "json",
                    "-show_format",
                    "-show_streams",
                    path,
                ],
                s_timeout,
                token
            );
        }

        ProcessResult result;
        try
        {
            result = await ProbeOnceAsync();
        }
        catch (TimeoutException)
        {
            result = await ProbeOnceAsync();
        }

        if (!result.Succeeded)
        {
            return null;
        }

        try
        {
            return Parse(result.Output);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<PacketMap?> ListPacketsAsync(
        string path,
        Probed probed,
        CancellationToken token
    )
    {
        var file = new FileInfo(path);
        if (probed.HasPlainIndex)
        {
            try
            {
                return await Task.Run(
                    () => MapOf(Mp4Index.Read(path, probed.PictureSeconds), probed),
                    token
                );
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                s_logger.Debug(
                    $"Listed The Packets With FFprobe: Clip={file.Name}, Reason={(exception is InvalidDataException ? exception.Message : exception.GetType().Name)}"
                );
            }
        }

        var key = KeyOf(path) ?? path;
        if (s_unlisted.ContainsKey(key))
        {
            return null;
        }

        List<(int Stream, double Time, long Size, bool Key)> packets = [];
        var limit = s_timeout + TimeSpan.FromSeconds(file.Length / ListingBytesPerSecond);
        try
        {
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFprobePath,
                "Packets",
                [
                    "-v",
                    "error",
                    "-of",
                    "csv=p=0",
                    "-show_entries",
                    "packet=stream_index,pts_time,size,flags",
                    path,
                ],
                limit < s_longestListing ? limit : s_longestListing,
                token,
                outputLine: line =>
                {
                    if (ReadPacket(line) is { } packet)
                    {
                        packets.Add(packet);
                    }
                }
            );
            if (result.Succeeded)
            {
                return MapOf(packets, probed);
            }

            s_logger.Warn(
                $"Failed To List The Packets: Clip={file.Name}, Error={result.LastError}"
            );
        }
        catch (TimeoutException)
        {
            s_unlisted[key] = 0;
            s_logger.Warn(
                $"Failed To List The Packets: Clip={file.Name}, Reason=Timed Out, Sizes=Estimated"
            );
        }

        return null;
    }

    private static (int Stream, double Time, long Size, bool Key)? ReadPacket(string line)
    {
        var fields = line.Split(',');
        return
            fields.Length >= 4
            && int.TryParse(fields[0], CultureInfo.InvariantCulture, out var stream)
            && long.TryParse(fields[2], CultureInfo.InvariantCulture, out var size)
            ? (
                stream,
                double.TryParse(fields[1], CultureInfo.InvariantCulture, out var time)
                    ? time
                    : double.NaN,
                size,
                fields[3].Contains('K', StringComparison.Ordinal)
            )
            : null;
    }

    public static async Task<bool> HasSilentGameAsync(string path, CancellationToken token)
    {
        return await ProbeAsync(path, token, withPackets: true) is { HasAudio: true } media
            && media.IsSilent(AudioTracks.Game);
    }

    public static async Task<bool> IsBlackAsync(string path, CancellationToken token)
    {
        const string share = "lavfi.blackframe.pblack=";
        List<string> shares = [];
        var result = await FFmpeg.RunAsync(
            FFmpeg.FFmpegPath,
            "Black",
            [
                "-hide_banner",
                "-nostdin",
                "-nostats",
                "-sseof",
                "-10",
                "-skip_frame",
                "nokey",
                "-i",
                path,
                "-an",
                "-frames:v",
                "10",
                "-vf",
                $"blackframe=amount=0:threshold={FirstLitLevel},metadata=print:key=lavfi.blackframe.pblack",
                "-f",
                "null",
                "-",
            ],
            s_timeout,
            token,
            errorLine: line =>
            {
                if (line.IndexOf(share, StringComparison.Ordinal) is var at and >= 0)
                {
                    shares.Add(line[(at + share.Length)..].Trim());
                }
            }
        );

        return result.Succeeded && shares.Count > 0 && shares.All(black => black == "100");
    }

    private static Probed? Parse(string json)
    {
        if (JsonSerializer.Deserialize<Probe>(json, s_json) is not { Format: { } format } probe)
        {
            return null;
        }

        var streams = probe.Streams ?? [];
        var video = streams.FirstOrDefault(stream =>
            stream.CodecType == "video" && stream.Disposition?.AttachedPic != 1
        );
        var tracks = streams.Where(stream => stream.CodecType == "audio").ToList();
        var audio = tracks.FirstOrDefault();

        var nominal = RateOf(video?.RFrameRate);
        var frameRate =
            nominal is > 1 and < 241 ? nominal
            : RateOf(video?.AvgFrameRate) is > 0 and var average ? average
            : nominal;

        var whole = Math.Max(0, format.StartTime) + format.Duration;
        var duration =
            video is { Duration: > 0 and var picture }
            && Math.Max(0, video.StartTime) + picture is var shown
            && whole - shown < TrimRange.Step
                ? shown
                : whole;
        return new Probed(
            new MediaInfo(
                duration,
                video?.CodecName,
                video?.PixFmt,
                video?.Width ?? 0,
                video?.Height ?? 0,
                frameRate,
                audio?.CodecName,
                null,
                tracks.Count,
                AudioTracks.StemsOf([.. tracks.Select(track => track.Tags?.HandlerName)])
            ),
            video?.Index,
            audio?.Index,
            [.. tracks.Skip(1).Select(track => track.Index)],
            format.Duration,
            video?.Duration,
            video?.CodecName is null or "h264" or "hevc"
                && tracks.TrueForAll(track => track.CodecName == "aac")
        );
    }

    private static PacketMap MapOf(
        List<(int Stream, double Time, long Size, bool Key)> packets,
        Probed probed
    )
    {
        var frames = packets
            .Where(packet => packet.Stream == probed.VideoIndex && double.IsFinite(packet.Time))
            .OrderBy(frame => frame.Time)
            .ToArray();
        long BytesOf(int? stream)
        {
            return packets
                .Where(packet => packet.Stream == stream && packet.Time >= 0)
                .Sum(packet => packet.Size);
        }

        var seconds = Math.Max(probed.Seconds, 0.001);
        return new PacketMap(
            [.. frames.Select(frame => frame.Time)],
            [.. frames.Select(frame => frame.Size)],
            [.. Enumerable.Range(0, frames.Length).Where(index => frames[index].Key)],
            BytesOf(probed.AudioIndex) / seconds,
            packets.Count(packet => packet.Stream == probed.AudioIndex && packet.Time >= 0)
                / seconds,
            [.. probed.PartIndexes.Select(part => BytesOf(part) / seconds)]
        );
    }

    private static double RateOf(string? rate)
    {
        return
            rate?.Split('/') is [var top, var bottom]
            && double.TryParse(top, CultureInfo.InvariantCulture, out var numerator)
            && double.TryParse(bottom, CultureInfo.InvariantCulture, out var denominator)
            && numerator > 0
            && denominator > 0
            ? numerator / denominator
            : 0;
    }

    private static bool SelfTestPasses()
    {
        return ReadPacket("0,0.016667,420168,K__") == (0, 0.016667, 420168, true)
            && ReadPacket("1,-0.021333,464,_D_,") == (1, -0.021333, 464, false)
            && ReadPacket("2,N/A,12,K_") is { Stream: 2, Size: 12, Key: true } untimed
            && double.IsNaN(untimed.Time)
            && ReadPacket("") is null
            && ReadPacket("side_data,1,2,3") is null;
    }

    private sealed record Probed(
        MediaInfo Media,
        int? VideoIndex,
        int? AudioIndex,
        int[] PartIndexes,
        double Seconds,
        double? PictureSeconds,
        bool HasPlainIndex
    );

    private sealed record Probe(ProbeFormat? Format, ProbeStream[]? Streams);

    private sealed record ProbeFormat(double StartTime, double Duration);

    private sealed record ProbeStream(
        int Index,
        string? CodecType,
        string? CodecName,
        string? PixFmt,
        int Width,
        int Height,
        double StartTime,
        double? Duration,
        string? AvgFrameRate,
        string? RFrameRate,
        ProbeDisposition? Disposition,
        ProbeTags? Tags
    );

    private sealed record ProbeTags(string? HandlerName);

    private sealed record ProbeDisposition(int AttachedPic);
}
