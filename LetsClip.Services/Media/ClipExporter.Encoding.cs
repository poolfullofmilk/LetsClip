using System.ComponentModel;
using System.Globalization;
using LetsClip.Data.Helpers;

namespace LetsClip.Services.Media;

public static partial class ClipExporter
{
    private static string SoundSource(ExportRequest request, int track, bool balanced)
    {
        // One Track, Or Its Parts Mixed At Their Levels
        if (!balanced || request.Balance is not { } picks)
        {
            return string.Create(CultureInfo.InvariantCulture, $"[0:a:{track}]anull");
        }

        var parts = picks.Select(
            (pick, index) =>
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[0:a:{pick.Track}]volume={pick.Volume}[part{index}];"
                )
        );
        var inputs = string.Concat(picks.Select((_, index) => $"[part{index}]"));
        return $"{string.Concat(parts)}{inputs}amix=inputs={picks.Count}:normalize=0";
    }

    private static string SoundGraph(ExportRequest request, int track, bool balanced, double gain)
    {
        // Raised Sound And A Rebuilt Mix Keep Their Peaks Under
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
        // Smaller Tries Of One Selection Reuse The Last Measure
        var file = new FileInfo(request.SourcePath);
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{request.Range}|{track}|{balanced}|{string.Join(';', request.Balance ?? [])}"
        );
        if (s_lastGain is { } last && last.Key == key)
        {
            return last.Gain;
        }

        // Only A Real Measure Is Kept, A Failed One Retries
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
        // EBU R128 Over The Selection, Silence Left Alone
        var range = request.Range;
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
                    "-ss",
                    FFmpeg.Seconds(range.SeekStart),
                    "-i",
                    request.SourcePath,
                    "-t",
                    FFmpeg.Seconds(range.Length),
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
                    // Sections Like True peak: Hold Lines Like Peak: -6.5 dBFS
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
            // Unmeasured Sound Exports As Recorded, Never A Failed Export
            s_logger.Info($"Kept The Sound As Recorded: Error={exception.GetType().Name}");
            return null;
        }

        // No Loudness Line Measured Nothing
        if (loudness is null)
        {
            return null;
        }

        // Raised Only Until Peaks Would Need 6 dB Of Limiting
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

    private static List<string> VideoArguments(
        VideoEncoder encoder,
        double bitrate,
        double frameRate
    )
    {
        string Kilobits(double share) =>
            ((int)Math.Max(1, bitrate * share / 1000)).ToString(CultureInfo.InvariantCulture) + "k";

        // Peaks Stay Near The Average, So One Pass Lands Close
        var group = (SizeBudget.EncodeKeyframeSeconds * frameRate).ToString(
            CultureInfo.InvariantCulture
        );
        List<string> rate =
        [
            "-b:v",
            Kilobits(1),
            "-maxrate",
            Kilobits(1.5),
            "-bufsize",
            Kilobits(2),
            "-g",
            group,
        ];
        var specific = QualityArguments(encoder);

        // A Card's H.264 Takes Three B Frames, Its HEVC None
        string[] frames = encoder.IsHardware && !encoder.IsHevc ? ["-bf", "3"] : [];

        // Tagged hvc1, So Apple Devices Play It Too
        string[] profile = encoder.IsHevc
            ? ["-profile:v", "main", "-tag:v", "hvc1"]
            : ["-profile:v", "high"];
        return ["-c:v", encoder.Codec, .. specific, .. frames, .. profile, .. rate];
    }

    internal static string[] QualityArguments(VideoEncoder encoder)
    {
        // Each Encoder's Best Quality Setting That Keeps Its Pace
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
        // Progress Arrives As out_time_us Lines, Throttled To Whole Percents
        var lastPercent = -1;
        var lastMicroseconds = -1L;
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
        ProcessResult result;
        try
        {
            // No Overall Limit, A Stall Alone Ends A Pass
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

                    // Only Real Progress Keeps A Pass Alive
                    lastMicroseconds = microseconds;
                    stall.CancelAfter(s_stall);
                    var fraction = Math.Clamp(microseconds / 1e6 / duration, 0, 1);
                    var percent = (int)(fraction * 100);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(offset + (fraction * share));
                    }
                },
                // Timed Once FFmpeg Runs, A Slow Start Is No Hang
                started: () => stall.CancelAfter(firstProgress ?? s_stall)
            );
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // A Hung Driver Hands Over, Its Caller Words The Stall
            var waited = lastMicroseconds < 0 ? firstProgress ?? s_stall : s_stall;
            s_logger.Warn(
                $"Stopped An Encoding Pass: Reason=No Progress, Waited={waited.TotalSeconds:0} s"
            );
            throw new TimeoutException("The Encoder Stopped Answering");
        }

        if (!result.Succeeded)
        {
            // The Exit Code Tells A Crash From A Refusal
            s_logger.Warn($"Failed An Encoding Pass: Code=0x{result.ExitCode:X8}");
            ThrowIfFull(result);
            throw new ExportException("The new file could not be made, try again");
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
