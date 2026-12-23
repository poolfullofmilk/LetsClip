using System.ComponentModel;
using System.Globalization;
using System.IO.Pipes;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;
using LetsShared.Desktop;
using NLog;

namespace LetsClip.Services.Capture;

public static class ClipSaver
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly TimeSpan s_retryWait = TimeSpan.FromSeconds(1);

    private const int DiskFullCode = unchecked((int)0x80070070);
    private const int DiskHandleFullCode = unchecked((int)0x80070027);
    private const long DiskMargin = 50_000_000;

    public static bool IsDiskFull(Exception exception)
    {
        return exception is IOException { HResult: DiskFullCode or DiskHandleFullCode };
    }

    public static string? ProblemOf(Exception exception)
    {
        return exception switch
        {
            _ when IsDiskFull(exception) => ClipExporter.FullMessage,
            UnauthorizedAccessException => ClipExporter.RefusedMessage,
            DirectoryNotFoundException => "The clips folder is not available",
            _ => null,
        };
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
        SavedSpan span,
        ClipMetadata details,
        ClipLibrary library
    )
    {
        var clipsFolder = FolderFor(library.Folder);
        if (FreeBytes(clipsFolder) < span.Bytes + DiskMargin)
        {
            throw new IOException("Not Enough Space For The Clip", DiskFullCode);
        }

        var temporary = ClipLibrary.PartialPathIn(clipsFolder);
        double length;
        var failed = false;
        try
        {
            while (true)
            {
                length = span.Length();
                try
                {
                    Directory.CreateDirectory(clipsFolder);
                    var missing = await RemuxAsync(
                        span,
                        length,
                        FFmpeg.IndexInFront(
                            length,
                            span.FrameRate,
                            span.Stems.Count + 1,
                            failed ? 0 : span.Bytes
                        ),
                        temporary
                    );
                    if (span.Length() < length)
                    {
                        s_logger.Info("Began A Save Again: Reason=Recording Ended Meanwhile");
                        continue;
                    }

                    if (missing > 0)
                    {
                        var written = await MediaProbe.ProbeAsync(
                            temporary,
                            CancellationToken.None
                        );
                        s_logger.Warn(
                            $"Saved A Short Clip: Missing={missing}, Length={Formatter.FormatDuration(written?.Duration ?? length)}, Asked={Formatter.FormatDuration(length)}"
                        );
                        length = written?.Duration ?? length;
                    }

                    break;
                }
                catch (Exception exception)
                    when (!failed
                        && !IsDiskFull(exception)
                        && exception is IOException or TimeoutException or Win32Exception
                    )
                {
                    failed = true;
                    s_logger.Info($"Retried A Save: Error={exception.GetType().Name}");
                    await Task.Delay(s_retryWait);
                }
            }

            var finalPath = await KeepAsync(
                temporary,
                clipsFolder,
                ClipNames.For(ClipNames.SourceOf(details.Game, details.Monitor), details.RecordedAt)
            );
            var away = !Paths.AreSame(clipsFolder, library.Folder);
            ClipLibrary.WriteMetadata(finalPath, details with { Duration = length, Away = away });
            if (away)
            {
                library.WatchAgain();
            }

            return await library.GetAsync(finalPath, CancellationToken.None)
                ?? throw new InvalidDataException("The saved clip did not read back");
        }
        finally
        {
            await FFmpeg.DeleteOutputAsync(temporary);
        }
    }

    private static async Task<int> RemuxAsync(
        SavedSpan span,
        double length,
        IReadOnlyList<string> index,
        string temporary
    )
    {
        var name = $"LetsClip-{Guid.NewGuid():N}";
        using var feeding = new CancellationTokenSource();
        List<Task<int>> feeders = [FeedAsync($"{name}-video", span.Video, feeding.Token)];
        IReadOnlyList<string> audioInput = ["-map", "0:v"];
        if (span.Audio is { } audio)
        {
            feeders.Add(FeedAsync($"{name}-audio", audio, feeding.Token));
            audioInput =
            [
                "-itsoffset",
                FFmpeg.Seconds(span.AudioShift),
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

        IReadOnlyList<string> heldPicture = span.StartsHeld
            ?
            [
                "-bsf:v",
                $"setts={FFmpeg.HeldPicture(span.FrameRate, $"ld(0)+(N/{span.FrameRate}-2)/TB")}",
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
                    FFmpeg.Seconds(span.VideoShift),
                    "-f",
                    "mpegts",
                    "-i",
                    $"//./pipe/{name}-video",
                    .. audioInput,
                    "-c",
                    "copy",
                    .. heldPicture,
                    .. TrackNames(span.Stems),
                    "-to",
                    FFmpeg.Seconds(length),
                    .. index,
                    "-f",
                    "mp4",
                    temporary,
                ],
                FFmpeg.CopyLimit(span.Bytes),
                CancellationToken.None
            );

            if (!result.Succeeded || !WroteVideo(result.Output))
            {
                var said = $"Failed To Write The Clip, {result.LastError}";
                throw ClipExporter.ReasonOf(result) switch
                {
                    ClipExporter.FullMessage => new IOException(said, DiskFullCode),
                    ClipExporter.RefusedMessage => new UnauthorizedAccessException(said),
                    _ => new IOException(said),
                };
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
        var feeder = FeedAsync(name, new[] { segment }.ToAsyncEnumerable(), feeding.Token);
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
        IAsyncEnumerable<Segment> segments,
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
            await foreach (var segment in segments.WithCancellation(token))
            {
                try
                {
                    await segment.CopyToAsync(pipe, token);
                }
                catch (Exception exception)
                    when (pipe.IsConnected
                        && exception is IOException or UnauthorizedAccessException
                    )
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

    internal static async Task<string> KeepAsync(
        string temporary,
        string folder,
        string baseName,
        string extension = ".mp4"
    )
    {
        var path = "";
        await ClipLibrary.ReplaceWhileBusyAsync(() =>
        {
            path = UniquePath(folder, baseName, extension);
            File.Move(temporary, path);
        });
        return path;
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
