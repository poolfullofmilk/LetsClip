using System.ComponentModel;
using System.Globalization;
using LetsClip.Data.Helpers;

namespace LetsClip.Services.Media;

public static partial class ClipExporter
{
    private static string SoundSource(ExportRequest request, int track, bool balanced)
    {
        var kept = request.Range.HasGap
            ? $",{ClipLibrary.KeptFilters(null, request.Range).Sounds}"
            : "";
        if (!balanced || request.Balance is not { } picks)
        {
            return string.Create(CultureInfo.InvariantCulture, $"[0:a:{track}]atrim=start=0{kept}");
        }

        var parts = picks.Select(
            (pick, index) =>
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[0:a:{pick.Track}]atrim=start=0,volume={pick.Volume}[part{index}];"
                )
        );
        var inputs = string.Concat(picks.Select((_, index) => $"[part{index}]"));
        return $"{string.Concat(parts)}{inputs}amix=inputs={picks.Count}:normalize=0{kept}";
    }

    private static string SoundGraph(ExportRequest request, int track, bool balanced, double gain)
    {
        var level = string.Create(CultureInfo.InvariantCulture, $"volume={gain}dB");
        var limit = gain > 0 || balanced ? $",{PeakLimit}" : "";
        return $"{SoundSource(request, track, balanced)},{level}{limit}[sound]";
    }

    private static async Task<double> LoudnessGainAsync(
        ExportRequest request,
        int track,
        bool balanced,
        CancellationToken token
    )
    {
        var file = new FileInfo(request.SourcePath);
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{request.Range}|{track}|{balanced}|{string.Join(';', request.Balance ?? [])}"
        );
        if (s_lastGain is { } last && last.Key == key)
        {
            return last.Gain;
        }

        if (await MeasureGainAsync(request, track, balanced, token) is not { } gain)
        {
            return 0;
        }

        s_lastGain = (key, gain);
        return gain;
    }

    private static (string Key, double Gain)? s_lastGain;

    private static async Task<double?> MeasureGainAsync(
        ExportRequest request,
        int track,
        bool balanced,
        CancellationToken token
    )
    {
        double? loudness = null;
        double? peak = null;
        var section = "";
        try
        {
            await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                "Loudness",
                [
                    "-hide_banner",
                    "-nostdin",
                    "-nostats",
                    FFmpeg.TrustHeader,
                    .. FFmpeg.PartOf(request.SourcePath, request.Range),
                    "-filter_complex",
                    $"{SoundSource(request, track, balanced)},ebur128=peak=true:framelog=quiet[sound]",
                    "-map",
                    "[sound]",
                    "-f",
                    "null",
                    "-",
                ],
                FFmpeg.CopyLimit(new FileInfo(request.SourcePath).Length),
                token,
                errorLine: line =>
                {
                    var trimmed = line.Trim();
                    if (trimmed.EndsWith(':'))
                    {
                        section = trimmed;
                        return;
                    }

                    var colon = trimmed.IndexOf(':');
                    if (
                        colon <= 0
                        || !double.TryParse(
                            trimmed[(colon + 1)..]
                                .Replace("LUFS", "", StringComparison.Ordinal)
                                .Replace("dBFS", "", StringComparison.Ordinal),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out var value
                        )
                    )
                    {
                        return;
                    }

                    if (
                        section == "Integrated loudness:"
                        && trimmed.StartsWith("I:", StringComparison.Ordinal)
                    )
                    {
                        loudness = value;
                    }
                    else if (
                        section == "True peak:"
                        && trimmed.StartsWith("Peak:", StringComparison.Ordinal)
                    )
                    {
                        peak = value;
                    }
                }
            );
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            s_logger.Info($"Kept The Sound As Recorded: Error={exception.GetType().Name}");
            return null;
        }

        if (loudness is null)
        {
            return null;
        }

        if (loudness is not (> -60 and < 0))
        {
            return 0;
        }

        var headroom = PeakCeiling - (peak ?? 0) + MostLimiting;
        var gain = Math.Min(TargetLoudness - loudness.Value, Math.Min(MostBoost, headroom));
        s_logger.Debug(
            $"Measured The Loudness: Loudness={loudness:0.0} LUFS, Peak={peak:0.0} dBFS, Gain={gain:0.0} dB"
        );
        return Math.Round(gain, 1);
    }

    private static string[] VideoArguments(VideoEncoder encoder, double bitrate, double frameRate)
    {
        return
        [
            "-c:v",
            encoder.Codec,
            .. QualityArguments(encoder),
            .. encoder.IsHardware && !encoder.IsHevc ? ["-bf", "3"] : Array.Empty<string>(),
            .. encoder.IsHevc ? HevcProfile : ["-profile:v", "high"],
            .. RateArguments(bitrate, FitKeyframeSeconds * frameRate),
        ];
    }

    internal static string[] HevcProfile => ["-profile:v", "main", "-tag:v", "hvc1"];

    internal static string[] RateArguments(double bitrate, double keyframeGap)
    {
        return
        [
            "-b:v",
            Kilobits(bitrate),
            "-maxrate",
            Kilobits(bitrate * 1.5),
            "-bufsize",
            Kilobits(bitrate * 2),
            "-g",
            keyframeGap.ToString(CultureInfo.InvariantCulture),
        ];
    }

    internal static string Kilobits(double bitrate)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{(int)Math.Max(1, bitrate / 1000)}k");
    }

    internal static string[] QualityArguments(VideoEncoder encoder)
    {
        return encoder.Codec switch
        {
            "h264_amf" or "hevc_amf" =>
            [
                "-usage",
                "transcoding",
                "-quality",
                "quality",
                "-rc",
                "vbr_peak",
            ],
            "h264_nvenc" or "hevc_nvenc" =>
            [
                "-preset",
                "p6",
                "-tune",
                "hq",
                "-rc",
                "vbr",
                "-multipass",
                "fullres",
                "-spatial-aq",
                "1",
            ],
            "h264_qsv" or "hevc_qsv" => ["-preset", "slower"],
            _ => ["-preset", "medium"],
        };
    }

    internal static async Task RunPassAsync(
        IReadOnlyList<string> arguments,
        double duration,
        string purpose,
        double offset,
        double share,
        IProgress<double>? progress,
        CancellationToken token,
        TimeSpan? firstProgress = null
    )
    {
        var lastPercent = -1;
        var lastMicroseconds = -1L;
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
        ProcessResult result;
        try
        {
            result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                purpose,
                [.. FFmpeg.Quiet, "-progress", "pipe:2", "-nostats", .. arguments],
                Timeout.InfiniteTimeSpan,
                stall.Token,
                line =>
                {
                    if (
                        !line.StartsWith("out_time_us=", StringComparison.Ordinal)
                        || !long.TryParse(
                            line[12..],
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out var microseconds
                        )
                        || microseconds <= lastMicroseconds
                    )
                    {
                        return;
                    }

                    lastMicroseconds = microseconds;
                    stall.CancelAfter(microseconds / 1e6 > duration * 0.95 ? s_finish : s_stall);
                    var fraction = Math.Clamp(microseconds / 1e6 / duration, 0, 1);
                    var percent = (int)(fraction * 100);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(offset + (fraction * share));
                    }
                },
                started: () => stall.CancelAfter(firstProgress ?? s_stall)
            );
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            s_logger.Warn(
                $"Stopped An Encoding Pass: Reason=No Progress, Reached={Formatter.FormatDuration(Math.Max(0, lastMicroseconds) / 1e6)}, Length={Formatter.FormatDuration(duration)}"
            );
            throw new TimeoutException("The Encoder Stopped Answering");
        }

        if (!result.Succeeded)
        {
            s_logger.Warn($"Failed An Encoding Pass: Code=0x{result.ExitCode:X8}");
            ThrowIfFull(result);
            throw new ExportException("The new file could not be made this time");
        }
    }

    internal static void ThrowIfFull(ProcessResult result)
    {
        if (
            !result.Succeeded
            && result.LastError.Contains("No space", StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new ExportException(FullMessage);
        }
    }

    private static int EvenUp(double value)
    {
        return Math.Max(2, (int)Math.Ceiling(Math.Round(value, 6) / 2) * 2);
    }
}
