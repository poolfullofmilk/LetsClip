using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private static Task<string?> ThumbnailAsync(string path, double duration)
    {
        return RenderAsync(
            PicturePathOf(path, ThumbnailSuffix),
            [.. StillOf(path, duration), "-vf", "scale=480:-2", "-q:v", "4"],
            TimeSpan.FromSeconds(30),
            CancellationToken.None
        );
    }

    public static async Task<string?> PosterAsync(string path, double duration)
    {
        // The Card's Moment At Full Size, A Cloud Link's Preview
        var poster = Path.Combine(
            AppInfo.ThumbnailsDirectory,
            $"poster-{Guid.NewGuid():N}.tmp.jpg"
        );
        try
        {
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                [
                    "-hide_banner",
                    "-nostdin",
                    "-loglevel",
                    "error",
                    "-y",
                    .. StillOf(path, duration),
                    "-q:v",
                    "3",
                    poster,
                ],
                TimeSpan.FromSeconds(30),
                CancellationToken.None
            );
            return result.Succeeded && File.Exists(poster) ? poster : null;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or TimeoutException
                        or Win32Exception
            )
        {
            // A Link Without A Still Still Plays
            s_logger.Warn($"Failed To Make A Poster {exception.GetType().Name}");
            return null;
        }
    }

    private static string[] StillOf(string path, double duration)
    {
        // The Keyframe Two Seconds Before The Press, One Frame Decoded
        // Passed Through, So A Still Window's Last Frame Still Counts
        return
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
        ];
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

    public static async Task<string?> EnsureWaveAsync(
        string path,
        double duration,
        CancellationToken token
    )
    {
        // The Same Columns However Long, So Every Clip Draws Alike
        var target = PicturePathOf(path, WaveSuffix);
        if (File.Exists(target))
        {
            return target;
        }

        var energy = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                [
                    "-hide_banner",
                    "-nostdin",
                    "-loglevel",
                    "error",
                    "-y",
                    "-i",
                    path,
                    "-map",
                    "0:a:0",
                    "-t",
                    FFmpeg.Seconds(duration),
                    "-af",
                    $"aformat=channel_layouts=mono,aeval=val(0)*val(0),aresample={EnergyRate}",
                    "-f",
                    "f32le",
                    energy,
                ],
                TimeSpan.FromSeconds(60),
                token
            );
            if (!result.Succeeded || !File.Exists(energy))
            {
                return null;
            }

            var samples = MemoryMarshal.Cast<byte, float>(
                await File.ReadAllBytesAsync(energy, token)
            );
            var columns = WaveColumnsOf(samples.ToArray(), WaveColumns);
            var written = $"{energy}.txt";
            await File.WriteAllTextAsync(
                written,
                string.Join(
                    ' ',
                    columns.Select(level => level.ToString("0.###", CultureInfo.InvariantCulture))
                ),
                token
            );
            File.Move(written, target, overwrite: true);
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
            // The Outline Only Decorates, Its Clip Shows Without It
            s_logger.Warn($"Failed To Draw A Sound Outline {exception.GetType().Name}");
            return null;
        }
        finally
        {
            TryDelete(energy);
            TryDelete($"{energy}.txt");
        }
    }

    public static double[] ReadWave(string file)
    {
        // A Damaged Outline Draws Nothing Rather Than Throwing
        try
        {
            return
            [
                .. File.ReadAllText(file)
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(level => double.Parse(level, CultureInfo.InvariantCulture)),
            ];
        }
        catch (Exception exception) when (exception is IOException or FormatException)
        {
            return [];
        }
    }

    private static double[] WaveColumnsOf(float[] energy, int count)
    {
        // Decibels Per Column, Mapped Below The Loudest
        var columns = new double[count];
        if (energy.Length == 0)
        {
            return columns;
        }

        for (var column = 0; column < count; column++)
        {
            var from = column * energy.Length / count;
            var to = Math.Max(from + 1, (column + 1) * energy.Length / count);
            var sum = 0.0;
            for (var index = from; index < to && index < energy.Length; index++)
            {
                sum += Math.Max(energy[index], 0);
            }

            columns[column] = 10 * Math.Log10(Math.Max(sum / (to - from), 1e-12));
        }

        var top = columns.Max();
        if (top < SilentDecibels)
        {
            return new double[count];
        }

        for (var column = 0; column < count; column++)
        {
            columns[column] = Math.Clamp(
                (columns[column] - top + WaveRangeDecibels) / WaveRangeDecibels,
                0,
                1
            );
        }

        // Two Soft Passes Round Every Edge, Loudest Fills The Band
        for (var pass = 0; pass < 2; pass++)
        {
            var before = (double[])columns.Clone();
            for (var column = 0; column < count; column++)
            {
                var left = before[Math.Max(column - 1, 0)];
                var right = before[Math.Min(column + 1, count - 1)];
                columns[column] = (left + (2 * before[column]) + right) / 4;
            }
        }

        var loudest = columns.Max();
        return loudest > 0 ? [.. columns.Select(level => level / loudest)] : columns;
    }

    private static bool WaveSelfTestPasses()
    {
        // Silence Stays Flat, A Loud Middle Peaks There, Columns Fixed
        var silent = WaveColumnsOf(new float[500], 10);
        var energy = new float[1000];
        Array.Fill(energy, 0.25f, 450, 100);
        var middle = WaveColumnsOf(energy, 10);
        return silent.Length == 10
            && silent.All(level => level == 0)
            && middle.Length == 10
            && Math.Abs(middle.Max() - 1) < 1e-9
            && (middle[4] == middle.Max() || middle[5] == middle.Max())
            && middle[0] < middle[4]
            && WaveColumnsOf([], 5).Length == 5;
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
            .EnumerateFiles(AppInfo.ThumbnailsDirectory, $"{key}*")
            .Where(file => !Path.GetFileName(file).Contains(".tmp", StringComparison.Ordinal));
    }

    private static string PicturePathOf(string path, string suffix)
    {
        return PicturePathOf(new FileInfo(path), suffix);
    }

    private static string PicturePathOf(FileInfo file, string suffix)
    {
        // By The File's Generation, A Cloud Card's From Details
        return file.Exists
                ? PicturePathOf(file.FullName, file.Length, file.LastWriteTimeUtc, suffix)
            : ReadStored(file.FullName) is { CloudLink: not null } stored
                ? PicturePathOf(file.FullName, stored.FileSize, stored.FileWriteTimeUtc, suffix)
            : Path.Combine(AppInfo.ThumbnailsDirectory, FilePaths.KeyOf(file.FullName) + suffix);
    }

    private static string PicturePathOf(string path, long size, DateTime written, string suffix)
    {
        return Path.Combine(
            AppInfo.ThumbnailsDirectory,
            $"{FilePaths.KeyOf(path)}-{size:x}-{written.Ticks:x}{suffix}"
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
