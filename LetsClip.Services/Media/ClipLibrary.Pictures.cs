using System.ComponentModel;
using System.Globalization;
using LetsClip.Data.Helpers;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private static Task<string?> ThumbnailAsync(string path, double duration)
    {
        // The Keyframe Two Seconds Before The Press, One Frame Decoded
        // Passed Through, So A Still Window's Last Frame Still Counts
        return RenderAsync(
            PicturePathOf(path, ThumbnailSuffix),
            [
                "-noaccurate_seek",
                "-skip_frame",
                "nokey",
                "-ss",
                FFmpeg.Seconds(Math.Max(duration / 2, duration - 2)),
                "-i",
                path,
                "-frames:v",
                "1",
                "-fps_mode",
                "passthrough",
                "-vf",
                "scale=480:-2",
                "-q:v",
                "4",
            ],
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );
    }

    public static Task<string?> EnsureStripAsync(
        string path,
        double duration,
        CancellationToken token
    )
    {
        // One Seek Per Cell, Twice As Fast As Decoding All
        var step = Math.Max(duration - 1, 0.5) / StripCells;
        var cells = Enumerable.Range(0, StripCells).ToList();
        var inputs = cells.SelectMany(cell =>
            new[]
            {
                "-threads",
                "1",
                "-noaccurate_seek",
                "-skip_frame",
                "nokey",
                "-ss",
                FFmpeg.Seconds(cell * step),
                "-i",
                path,
            }
        );
        var graph = string.Concat(
            cells.Select(cell =>
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{cell}:v]trim=end_frame=1,setpts=PTS-STARTPTS,scale=-2:{StripHeight}[c{cell}];"
                )
            )
        );
        var stack =
            string.Concat(cells.Select(cell => $"[c{cell}]")) + $"hstack=inputs={StripCells}";
        return RenderAsync(
            PicturePathOf(path, s_stripSuffix),
            [.. inputs, "-filter_complex", graph + stack, "-frames:v", "1", "-q:v", "5"],
            TimeSpan.FromSeconds(60),
            token
        );
    }

    private static async Task<string?> RenderAsync(
        string target,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken token
    )
    {
        if (File.Exists(target))
        {
            return target;
        }

        // Each Run Writes Its Own Temporary File
        var temporary = $"{target}.{Guid.NewGuid():N}.tmp.jpg";
        try
        {
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                ["-hide_banner", "-nostdin", "-loglevel", "error", "-y", .. arguments, temporary],
                timeout,
                token
            );
            if (!result.Succeeded || !File.Exists(temporary))
            {
                return null;
            }

            File.Move(temporary, target, overwrite: true);
            DeleteOlderPictures(target);
            return target;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or TimeoutException
                        or Win32Exception
            )
        {
            // A Picture Only Decorates, Its Clip Shows Without It
            s_logger.Warn($"Failed To Make A Picture {exception.GetType().Name}");
            return null;
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    public static Task<string?> EnsureWaveAsync(
        string path,
        double duration,
        CancellationToken token
    )
    {
        // Averaged Over Few Columns, Smooth However Long, Then Stretched
        var graph =
            $"[0:a:0]atrim=0:{FFmpeg.Seconds(duration)},aformat=channel_layouts=mono,showwavespic=s={WaveSize}:scale=sqrt:draw=full:filter=average:colors=white";
        return RenderAsync(
            PicturePathOf(path, WaveSuffix),
            ["-i", path, "-filter_complex", graph, "-frames:v", "1", "-q:v", "3"],
            TimeSpan.FromSeconds(60),
            token
        );
    }

    private static string KindOf(string picture)
    {
        return picture.EndsWith(s_stripSuffix, StringComparison.Ordinal) ? s_stripSuffix
            : picture.EndsWith(WaveSuffix, StringComparison.Ordinal) ? WaveSuffix
            : ThumbnailSuffix;
    }

    private static void DeleteOlderPictures(string target)
    {
        // Other Generations Of This Clip's Same Kind Of Picture
        var kind = KindOf(target);
        var name = Path.GetFileName(target);
        foreach (var older in PicturesOf(name[..FilePaths.KeyLength]))
        {
            if (older != target && KindOf(older) == kind)
            {
                TryDelete(older);
            }
        }
    }

    private static IEnumerable<string> PicturesOf(string key)
    {
        // Pictures A Running Render Still Writes Are Left Alone
        return Directory
            .EnumerateFiles(AppInfo.ThumbnailsDirectory, $"{key}*.jpg")
            .Where(file => !file.EndsWith(".tmp.jpg", StringComparison.Ordinal));
    }

    private static string PicturePathOf(string path, string suffix)
    {
        return PicturePathOf(new FileInfo(path), suffix);
    }

    private static string PicturePathOf(FileInfo file, string suffix)
    {
        // Named By The File's Generation, Replaced Files Get New Ones
        var generation = file.Exists ? $"-{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}" : "";
        return Path.Combine(
            AppInfo.ThumbnailsDirectory,
            $"{FilePaths.KeyOf(file.FullName)}{generation}{suffix}"
        );
    }

    private static HashSet<string> NamesIn(string folder)
    {
        return
        [
            with(StringComparer.OrdinalIgnoreCase),
            .. FilesIn(folder, "*").Select(Path.GetFileName).OfType<string>(),
        ];
    }
}
