using System.Globalization;
using System.IO.Pipes;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;
using NLog;

namespace LetsClip.Services.Capture;

public static class ClipSaver
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private const int RemuxAttempts = 2;
    private static readonly TimeSpan s_retryWait = TimeSpan.FromSeconds(1);

    private const int DiskFullCode = unchecked((int)0x80070070);
    private const int DiskHandleFullCode = unchecked((int)0x80070027);
    private const long DiskMargin = 50_000_000;

    public static bool IsDiskFull(Exception exception)
    {
        return exception is IOException { HResult: DiskFullCode or DiskHandleFullCode };
    }

    public static long? FreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
        }
        catch (Exception exception)
            when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<ClipInfo> SaveAsync(
        IReadOnlyList<Segment> video,
        IReadOnlyList<Segment> audio,
        double from,
        double to,
        DateTimeOffset recordedAt,
        int frameRate,
        (int Width, int Height) size,
        string? game,
        int? monitor,
        IReadOnlyList<string> stems,
        ClipLibrary library
    )
    {
        var clipsFolder = FolderFor(library.Folder);

        var needed = video.Sum(segment => segment.Bytes) + audio.Sum(segment => segment.Bytes);
        if (FreeBytes(clipsFolder) < needed + DiskMargin)
        {
            throw new IOException("Not Enough Space For The Clip", DiskFullCode);
        }

        var temporary = ClipLibrary.PartialPathIn(clipsFolder);
        var length = to - from;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(clipsFolder);
                    var missing = await RemuxAsync(
                        video,
                        audio,
                        from,
                        to,
                        frameRate,
                        stems,
                        needed,
                        FFmpeg.IndexInFront(
                            to - from,
                            frameRate,
                            stems.Count + 1,
                            attempt == 1 ? needed : 0
                        ),
                        temporary
                    );
                    if (missing > 0)
                    {
                        var written = await MediaProbe.ProbeAsync(
                            temporary,
                            CancellationToken.None
                        );
                        length = written?.Duration ?? length;
                        s_logger.Warn(
                            $"Saved A Short Clip: Missing={missing}, Length={Formatter.FormatDuration(length)}, Asked={Formatter.FormatDuration(to - from)}"
                        );
                    }

                    break;
                }
                catch (Exception exception)
                    when (attempt < RemuxAttempts && exception is IOException or TimeoutException)
                {
                    s_logger.Info(
                        $"Retried A Save: Error={exception.GetType().Name}, Tries={attempt}"
                    );
                    await Task.Delay(s_retryWait);
                }
            }

            var finalPath = UniquePath(
                clipsFolder,
                ClipNames.For(ClipNames.SourceOf(game, monitor), recordedAt)
            );
            await ClipLibrary.ReplaceWhileBusyAsync(() => File.Move(temporary, finalPath));
            ClipLibrary.WriteMetadata(
                finalPath,
                new ClipMetadata(
                    recordedAt,
                    length,
                    null,
                    null,
                    0,
                    default,
                    frameRate,
                    null,
                    game,
                    size.Width,
                    size.Height,
                    Monitor: monitor
                )
            );
            return await library.GetAsync(finalPath, CancellationToken.None)
                ?? throw new InvalidDataException("The saved clip did not read back");
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    private static async Task<int> RemuxAsync(
        IReadOnlyList<Segment> video,
        IReadOnlyList<Segment> audio,
        double from,
        double to,
        int frameRate,
        IReadOnlyList<string> stems,
        long needed,
        IReadOnlyList<string> index,
        string temporary
    )
    {
        var name = $"LetsClip-{Guid.NewGuid():N}";
        using var feeding = new CancellationTokenSource();
        List<Task<int>> feeders = [FeedAsync($"{name}-video", video, feeding.Token)];
        IReadOnlyList<string> audioInput = ["-map", "0:v"];
        if (audio.Count > 0)
        {
            feeders.Add(FeedAsync($"{name}-audio", audio, feeding.Token));
            audioInput =
            [
                "-itsoffset",
                FFmpeg.Seconds(-from),
                "-f",
                "mpegts",
                "-i",
                $"//./pipe/{name}-audio",
                "-map",
                "0:v",
                "-map",
                "1:a",
            ];
        }

        IReadOnlyList<string> heldPicture =
            video[0].End < from
                ?
                [
                    "-bsf:v",
                    $"setts={FFmpeg.HeldPicture(frameRate, $"ld(0)+(N/{frameRate}-2)/TB")}",
                ]
                : [];

        try
        {
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                "Save",
                [
                    .. FFmpeg.Quiet,
                    "-nostats",
                    "-progress",
                    "pipe:1",
                    "-copyts",
                    "-itsoffset",
                    FFmpeg.Seconds(-from),
                    "-f",
                    "mpegts",
                    "-i",
                    $"//./pipe/{name}-video",
                    .. audioInput,
                    "-c",
                    "copy",
                    .. heldPicture,
                    .. TrackNames(stems),
                    "-to",
                    FFmpeg.Seconds(to - from),
                    .. index,
                    "-f",
                    "mp4",
                    temporary,
                ],
                FFmpeg.CopyLimit(needed),
                CancellationToken.None
            );

            if (!result.Succeeded || !WroteVideo(result.Output))
            {
                throw new IOException($"Failed To Write The Clip, {result.LastError}");
            }
        }
        finally
        {
            await feeding.CancelAsync();
            await Task.WhenAll(feeders);
        }

        return feeders.Sum(feeder => feeder.Result);
    }

    public static async Task<bool> StillAsync(Segment segment, string target)
    {
        var name = $"LetsClip-{Guid.NewGuid():N}-still";
        using var feeding = new CancellationTokenSource();
        var feeder = FeedAsync(name, [segment], feeding.Token);
        try
        {
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                "Still",
                [
                    .. FFmpeg.Quiet,
                    "-f",
                    "mpegts",
                    "-i",
                    $"//./pipe/{name}",
                    "-frames:v",
                    "1",
                    "-vf",
                    "scale=w=480:h=480:force_original_aspect_ratio=decrease",
                    "-q:v",
                    "4",
                    target,
                ],
                TimeSpan.FromSeconds(10),
                CancellationToken.None
            );
            return result.Succeeded && File.Exists(target);
        }
        finally
        {
            await feeding.CancelAsync();
            await feeder;
        }
    }

    private static async Task<int> FeedAsync(
        string pipeName,
        IReadOnlyList<Segment> segments,
        CancellationToken token
    )
    {
        await using var pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.Out,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance,
            0,
            1 << 20
        );
        var missing = 0;
        try
        {
            await pipe.WaitForConnectionAsync(token);
            foreach (var segment in segments)
            {
                try
                {
                    await segment.CopyToAsync(pipe, token);
                }
                catch (Exception exception)
                    when (exception is FileNotFoundException or DirectoryNotFoundException)
                {
                    missing++;
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        { }

        return missing;
    }

    private static bool WroteVideo(string progress)
    {
        var frames = progress
            .Split('\n')
            .LastOrDefault(line => line.StartsWith("frame=", StringComparison.Ordinal));
        return progress.Contains("progress=end", StringComparison.Ordinal)
            && int.TryParse(
                frames?["frame=".Length..].Trim(),
                CultureInfo.InvariantCulture,
                out var count
            )
            && count > 0;
    }

    private static List<string> TrackNames(IReadOnlyList<string> stems)
    {
        string[] names = stems.Count > 0 ? [AudioTracks.MixOf(stems), .. stems] : [];
        List<string> arguments = [];
        for (var index = 0; index < names.Length; index++)
        {
            arguments.AddRange([
                $"-metadata:s:a:{index}",
                $"handler_name={names[index]}",
                $"-disposition:a:{index}",
                index == 0 ? "default" : "0",
            ]);
        }

        return arguments;
    }

    private static string FolderFor(string picked)
    {
        if (ClipLibrary.CanWriteTo(picked))
        {
            return picked;
        }

        s_logger.Warn("Fell Back To The Default Folder: Reason=Clips Folder Not Writable");
        Directory.CreateDirectory(AppInfo.DefaultClipsDirectory);
        return AppInfo.DefaultClipsDirectory;
    }

    public static string UniquePath(string folder, string baseName, string extension = ".mp4")
    {
        var path = Path.Combine(folder, baseName + extension);
        for (var copy = 2; ClipLibrary.IsTaken(path); copy++)
        {
            path = Path.Combine(
                folder,
                string.Create(CultureInfo.InvariantCulture, $"{baseName} ({copy}){extension}")
            );
        }

        return path;
    }
}
