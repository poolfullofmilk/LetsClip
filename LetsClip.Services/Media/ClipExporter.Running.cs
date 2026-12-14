using System.Diagnostics;
using System.Globalization;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;

namespace LetsClip.Services.Media;

public static partial class ClipExporter
{
    public static async Task<string> ExportAsync(
        ExportRequest request,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // Each Export Writes Its Own Temporary File And Work Folder
        try
        {
            return request.Range.HasGap
                ? await RunWithoutGapAsync(request, progress, token)
                : await RunAsync(request, progress, token);
        }
        catch (ExportException exception)
        {
            s_logger.Warn($"Failed To Export: Reason={exception.Message}");
            throw;
        }
        catch (OperationCanceledException)
        {
            s_logger.Info("Cancelled An Export");
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            s_logger.Warn("Failed To Export: Reason=Folder Refused Writing");
            throw new ExportException("The new file could not be written, its folder refused it");
        }
        catch (IOException exception)
        {
            s_logger.Warn($"Failed To Export: Error={exception.GetType().Name}");
            throw new ExportException(
                ClipSaver.IsDiskFull(exception)
                    ? FullMessage
                    : "The new file could not be written, try again"
            );
        }
    }

    private static async Task<string> RunWithoutGapAsync(
        ExportRequest request,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // Cut And Cropped First In The Cache, The Rest Reads That
        var folder = CacheFolders.NewFolder();
        var kept = Path.Combine(folder, Path.GetFileName(request.SourcePath));
        try
        {
            var made = await ClipLibrary.ReencodeAsync(
                request.SourcePath,
                request.Range,
                request.Crop,
                kept,
                new Progress<double>(done => progress.Report(done * 0.9)),
                token
            );
            if (made is null || !LengthHolds(made.Duration, request.Range.Length, video: true))
            {
                throw new ExportException(RejectedMessage);
            }

            var whole = request with
            {
                SourcePath = kept,
                Range = TrimRange.Whole(made.Duration),
                Crop = null,
                CropBytes = 0,
            };
            var rest = new Progress<double>(done => progress.Report(0.9 + (done * 0.1)));
            return await RunAsync(whole, rest, token);
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(kept);
            CacheFolders.Delete(folder);
        }
    }

    private static async Task<string> RunAsync(
        ExportRequest request,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        var source = await MediaProbe.ProbeAsync(request.SourcePath, token)
            ?? throw new ExportException(GoneMessage);
        if (!source.HasVideo || !request.Range.IsValidFor(source.Duration))
        {
            throw new ExportException("The selection does not fit inside the clip");
        }

        var duration = request.Range.Length;
        // The Picked Track, The First Where Only One Exists
        int? track =
            source.HasAudio && request.AudioTrack is { } picked
                ? picked < source.AudioTrackCount
                    ? picked
                    : 0
                : null;
        var withAudio = track is not null;
        var sourceBytes = new FileInfo(request.SourcePath).Length;
        var sourceRate = sourceBytes / source.Duration;
        Directory.CreateDirectory(request.ExportsFolder);
        var started = Stopwatch.StartNew();

        // Video Off Keeps The Sound Alone, Never Nothing
        var video = request.Video || !withAudio;

        // A Crop Always Encodes, Only The Part It Keeps
        var cropped = video && request.Crop is { } box && box.Changes(source.Width, source.Height);
        var (frameWidth, frameHeight, cropLeft, cropTop) = cropped
            ? request.Crop!.PixelsOf(source.Width, source.Height)
            : (source.Width, source.Height, 0, 0);

        // Game And Microphone Mixed Anew, Only From Their Own Tracks
        var balanced = request.IsBalanced && source.HasSeparateTracks;

        // Unlimited Or Small Enough Copies Exactly, Sound Alone Only Unlimited
        var copyRate = video ? sourceRate : SizeBudget.AudioBitsPerSecond / 8;
        if (
            !cropped
            && (video || request.Limit is null)
            && SizeBudget.KeepsClip(request.Limit, duration, copyRate)
            && await CopyAsync(request, track, video, balanced, progress, token) is { } copied
        )
        {
            s_logger.Info(
                $"Exported A Copy: Clip={Path.GetFileName(copied)}, Kind={(balanced ? $"Picture Copied, Mixed {MixedParts(request, source)}" : "Lossless")}{(video ? "" : ", SoundOnly=True")}, Size={Formatter.FormatSize(new FileInfo(copied).Length)}, Took={started.Elapsed.TotalSeconds:0.0} s"
            );
            return copied;
        }

        // A Limit Fits Its Box, Unlimited Keeps The Frame
        var limit = request.Limit;
        var (fullWidth, fullHeight) = limit is null
            ? (frameWidth, frameHeight)
            : OutputSize(frameWidth, frameHeight);
        var clip = new ExportShape(
            duration,
            fullWidth,
            fullHeight,
            request.FrameRate,
            withAudio,
            video
        );
        // Unlimited Aims Where The Editor Showed, Weighed From Its Packets
        var budget = limit is { } megabytes
            ? SizeBudget.Plan(megabytes, clip)
            : SizeBudget.Keep(request.CropBytes / 1e6, clip);
        var (width, height) = OutputSize(frameWidth, frameHeight, budget.Lines);
        var frameRate = Math.Min(request.FrameRate, budget.FrameRate);
        var shown = video
            ? $"Picture={width} x {height}, Fps={frameRate}, Sound={(withAudio ? $"{budget.AudioBitsPerSecond / 1000:0} kbps" : "None")}"
            : $"SoundOnly={budget.AudioBitsPerSecond / 1000:0} kbps";
        s_logger.Info(
            $"Began An Export: Clip={Path.GetFileName(request.SourcePath)}, From={Formatter.FormatDuration(request.Range.Start)}, To={Formatter.FormatDuration(request.Range.End)}, {shown}{(balanced ? $", Mixed={MixedParts(request, source)}" : "")}, Aim={Formatter.FormatSize(budget.TargetBytes)}, Verdict={budget.Verdict}"
        );
        // Unlimited Never Refuses, It Keeps The Clip's Own Bits
        if (budget.Verdict == BudgetVerdict.TooSmall && limit is not null)
        {
            throw new ExportException(TooSmallMessage);
        }

        // HEVC On The Card If Allowed, H.264, Then x264
        var encoders = new List<VideoEncoder>();
        var hardware = VideoEncoders
            .Candidates()
            .Where(candidate => video && candidate.IsHardware && !candidate.GpuFrames)
            .ToList();
        var newer = request.PlaysAnywhere ? [] : hardware.Select(VideoEncoders.HevcOf);
        foreach (var family in new[] { newer, hardware })
        {
            foreach (var candidate in family)
            {
                if (await VideoEncoders.WorksAsync(candidate, width, height, (int)frameRate, token))
                {
                    encoders.Add(candidate);
                    break;
                }
            }
        }

        encoders.Add(VideoEncoders.Software);
        var gain = track is { } measured
            ? await LoudnessGainAsync(request, measured, balanced, token)
            : 0;
        var workFolder = CacheFolders.NewFolder();
        var temporary = ClipLibrary.PartialPathIn(request.ExportsFolder);
        var crop = cropped
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"crop={frameWidth}:{frameHeight}:{cropLeft}:{cropTop},"
            )
            : "";
        try
        {
            var attempts = 0;
            foreach (var encoder in encoders)
            {
                // Sound Alone Retries On Its Own Bitrate
                var bitrate = !video
                    ? budget.AudioBitsPerSecond
                    : budget.VideoBitsPerSecond * (encoder.IsHardware ? HardwareAim : 1);
                List<(double Bitrate, long Size)> tries = [];
                var restarted = false;
                for (var attempt = 1; attempt <= AttemptsPerEncoder; attempt++)
                {
                    attempts++;
                    try
                    {
                        await EncodeAsync(encoder, bitrate);
                    }
                    catch (Exception exception)
                        when (exception is ExportException or TimeoutException
                            && encoder.IsHardware
                            && !restarted
                        )
                    {
                        // AMF Can Fail Starting Right After Another Session
                        s_logger.Warn($"Restarted An Export: Encoder={encoder.Name}");
                        restarted = true;
                        attempt--;
                        continue;
                    }
                    catch (Exception exception)
                        when (exception is ExportException or TimeoutException && encoder.IsHardware
                        )
                    {
                        // Failing Twice Hands Over To x264
                        s_logger.Warn(
                            $"Failed To Export With An Encoder: Encoder={encoder.Name}, Reason={exception.Message}"
                        );
                        break;
                    }

                    // The Real File Is Checked, Never The Encoder's Promise
                    progress.Report(1);
                    var size = new FileInfo(temporary).Length;
                    var output = await MediaProbe.ProbeAsync(temporary, token);
                    if (
                        output is null
                        || output.HasVideo != video
                        || (video && output.VideoCodec != (encoder.IsHevc ? "hevc" : "h264"))
                        || (video && output.PixelFormat != "yuv420p")
                        || !LengthHolds(output.Duration, duration, video)
                        || output.HasAudio != withAudio
                    )
                    {
                        if (encoder.IsHardware)
                        {
                            s_logger.Warn($"Rejected An Export: Encoder={encoder.Name}");
                            break;
                        }

                        throw new ExportException(RejectedMessage);
                    }

                    if (size <= budget.TargetBytes)
                    {
                        var finalPath = Keep(request, temporary, video ? ".mp4" : ".ogg");
                        var codec =
                            !video ? "Opus"
                            : encoder.IsHevc ? "HEVC"
                            : "H.264";
                        s_logger.Info(
                            $"Exported A Copy: Clip={Path.GetFileName(finalPath)}, Size={Formatter.FormatSize(size)}, Codec={codec}{(video ? $", Encoder={encoder.Name}" : "")}, Gain={gain:+0.0;-0.0;0} dB, Tries={attempts}, Took={started.Elapsed.TotalSeconds:0.0} s"
                        );
                        return finalPath;
                    }

                    // Over The Limit, Retry Lower By What The Encoder Showed
                    s_logger.Info(
                        $"Retried An Export Smaller: Made={Formatter.FormatSize(size)}, Aim={Formatter.FormatSize(budget.TargetBytes)}"
                    );
                    tries.Add((bitrate, size));
                    bitrate = NextBitrate(tries, budget.TargetBytes);
                }
            }

            throw new ExportException("Could not make it smaller, try again");
        }
        finally
        {
            // Only This Export's Own Files, The Source Is Never Touched
            await FFmpeg.DeleteOutputAsync(temporary);
            CacheFolders.Delete(workFolder);
        }

        // Cuts At Any Frame Re-Encode From The Original Clip
        async Task EncodeAsync(VideoEncoder encoder, double bitrate)
        {
            var range = request.Range;
            var rate = frameRate.ToString(CultureInfo.InvariantCulture);
            // Frames Dropped First, So Fewer Are Scaled For Nothing
            var thinned =
                frameRate < FrameRateOf(source, planned: false) - 0.5
                    ? $"fps={rate}:round=up,"
                    : "";
            var filter = string.Create(
                CultureInfo.InvariantCulture,
                $"{thinned}{crop}scale={width}:{height}:force_original_aspect_ratio=decrease:flags=lanczos,pad={width}:{height}:-1:-1:color=black,setsar=1,format=yuv420p"
            );

            // A Hair Early, So The Start Frame Itself Is Kept
            List<string> input =
            [
                "-ss",
                FFmpeg.Seconds(range.SeekStart),
                "-i",
                request.SourcePath,
                "-t",
                FFmpeg.Seconds(range.Length),
            ];
            List<string> picture =
            [
                "-map",
                "0:v:0",
                "-vf",
                filter,
                "-r",
                rate,
                "-fps_mode",
                "cfr",
                .. VideoArguments(encoder, bitrate, frameRate),
                .. VideoEncoders.ColourTags,
            ];
            List<string> output = [];
            if (track is { } index)
            {
                // Sound Alone Retries Its Own Bitrate, Else The Budget's
                var sound = video ? budget.AudioBitsPerSecond : bitrate;
                IReadOnlyList<string> codec = video
                    ? ["-c:a", "aac"]
                    : ["-c:a", "libopus", "-vbr", "constrained", "-application", "audio"];
                output.AddRange([
                    "-filter_complex",
                    SoundGraph(request, index, balanced, gain),
                    "-map",
                    "[sound]",
                    .. codec,
                    "-b:a",
                    string.Create(CultureInfo.InvariantCulture, $"{(int)(sound / 1000)}k"),
                    "-ac",
                    sound < SizeBudget.StereoBitsPerSecond ? "1" : "2",
                    "-ar",
                    "48000",
                ]);
            }

            // Sound Alone Goes In Ogg, Discord's Own Voice Message Format
            output.AddRange(
                video
                    ? ["-movflags", "+faststart", "-f", "mp4", temporary]
                    : ["-f", "ogg", temporary]
            );
            if (!video)
            {
                // Opus Lands Its Bitrate In One Pass
                await RunPassAsync(
                    [.. input, .. output],
                    range.Length,
                    "Export",
                    0,
                    1,
                    progress,
                    token
                );
                return;
            }

            if (encoder.IsHardware)
            {
                await RunPassAsync(
                    [.. input, .. picture, .. output],
                    range.Length,
                    "Export",
                    0,
                    1,
                    progress,
                    token,
                    s_hardwareStart
                );
                return;
            }

            // Two Passes Of x264 Land A Bitrate Accurately
            var passLog = Path.Combine(workFolder, "export-pass");
            await RunPassAsync(
                [
                    .. input,
                    .. picture,
                    "-passlogfile",
                    passLog,
                    "-pass",
                    "1",
                    "-an",
                    "-f",
                    "null",
                    "NUL",
                ],
                range.Length,
                "Export",
                0,
                0.5,
                progress,
                token
            );
            await RunPassAsync(
                [.. input, .. picture, "-passlogfile", passLog, "-pass", "2", .. output],
                range.Length,
                "Export",
                0.5,
                0.5,
                progress,
                token
            );
        }
    }

    private static string MixedParts(ExportRequest request, MediaInfo source)
    {
        // The Mixed Parts By Name, Voice Chat + Microphone
        return string.Join(
            " + ",
            (request.Balance ?? []).Select(pick =>
                source.Parts.ElementAtOrDefault(pick.Track - 1) ?? $"Track {pick.Track}"
            )
        );
    }

    private static async Task<string?> CopyAsync(
        ExportRequest request,
        int? track,
        bool video,
        bool balanced,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // A Rebuilt Mix Is Measured, Evened Like Any Encode
        var gain = balanced ? await LoudnessGainAsync(request, 0, true, token) : 0;

        // Stream Copied, The Clip's Own Frames, Size And Quality
        progress.Report(0.5);
        var range = request.Range;
        var temporary = ClipLibrary.PartialPathIn(request.ExportsFolder);
        try
        {
            List<string> streams = video ? ["-map", "0:v:0"] : [];
            if (balanced)
            {
                streams.AddRange([
                    "-filter_complex",
                    SoundGraph(request, 0, true, gain),
                    "-map",
                    "[sound]",
                ]);
            }
            else if (track is { } index)
            {
                streams.AddRange([
                    "-map",
                    string.Create(CultureInfo.InvariantCulture, $"0:a:{index}"),
                ]);
            }

            var output = await ClipLibrary.CopyRangeAsync(
                request.SourcePath,
                range,
                streams,
                temporary,
                token,
                balanced
                    ?
                    [
                        "-c:a",
                        "aac",
                        "-b:a",
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{(int)(SizeBudget.AudioBitsPerSecond / 1000)}k"
                        ),
                    ]
                    : null
            );
            if (
                output is null
                || output.HasVideo != video
                || !LengthHolds(output.Duration, range.Length, video)
                || output.HasAudio != (track is not null)
            )
            {
                throw new ExportException(RejectedMessage);
            }

            // The Plan's Limit Holds, Past It Encoding Takes Over
            return request.Limit is { } limit && new FileInfo(temporary).Length > limit * 1_000_000
                ? null
                : Keep(request, temporary, video ? ".mp4" : ".m4a");
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    internal static bool LengthHolds(double written, double asked, bool video)
    {
        // Sound Alone May End Before A Window's Held Last Frame
        return video
            ? Math.Abs(written - asked) <= DurationTolerance
            : written - asked <= DurationTolerance;
    }

    private static string Keep(ExportRequest request, string temporary, string extension)
    {
        // Named Like Its Clip, Never By Its Limit
        var finalPath = ClipSaver.UniquePath(
            request.ExportsFolder,
            Path.GetFileNameWithoutExtension(request.SourcePath),
            extension
        );
        File.Move(temporary, finalPath);
        return finalPath;
    }
}
