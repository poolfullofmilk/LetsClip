using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;

namespace LetsClip.Services.Media;

public sealed partial class ClipLibrary
{
    private static readonly Dictionary<string, Task<string?>> s_making =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly SemaphoreSlim s_preparing = new(1, 1);
    private static string? s_toPrepare;

    public static async Task PrepareAsync(string path)
    {
        s_toPrepare = path;
        await s_preparing.WaitAsync();
        try
        {
            if (
                s_toPrepare == path
                && await MediaProbe.ProbeAsync(path, CancellationToken.None, withPackets: true)
                    is { HasVideo: true } media
            )
            {
                await Task.WhenAll(
                    EnsureStripAsync(path, media.Duration, CancellationToken.None),
                    media.HasAudio
                        ? EnsureWaveAsync(path, media.Duration, CancellationToken.None)
                        : Task.CompletedTask
                );
            }
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception) { }
        finally
        {
            s_preparing.Release();
        }
    }

    private static Task<string?> ShareAsync(string target, Func<Task<string?>> make)
    {
        lock (s_making)
        {
            if (!s_making.TryGetValue(target, out var running))
            {
                running = make();
                s_making[target] = running;
                _ = running.ContinueWith(
                    _ =>
                    {
                        lock (s_making)
                        {
                            s_making.Remove(target);
                        }
                    },
                    TaskScheduler.Default
                );
            }

            return running;
        }
    }

    public static string[] SharedSuffixes => [s_stripSuffix, WaveSuffix, IconSuffix];

    public static Func<string, Task<string?>> IconOf { get; set; } =
        _ => Task.FromResult<string?>(null);

    public static async Task<List<(string Suffix, string File)>> SharedPicturesOfAsync(string path)
    {
        var icon = DetailsOf(path)?.Game is { } game ? await IconOf(game) : null;
        return
        [
            .. SharedSuffixes
                .Select(suffix =>
                    (
                        Suffix: suffix,
                        File: suffix == IconSuffix ? icon : PicturePathOf(path, suffix)
                    )
                )
                .Where(picture => File.Exists(picture.File))
                .Select(picture => (picture.Suffix, picture.File!)),
        ];
    }

    private static async Task<string?> FetchSharedAsync(
        string path,
        string suffix,
        CancellationToken token,
        string? cloudSuffix = null
    )
    {
        var target = PicturePathOf(path, suffix);
        return
            File.Exists(target)
            || (
                ReadStored(path) is { CloudLink: { } link }
                && CloudUpload.IsOurs(link)
                && await CloudUpload.FetchAsync(link, cloudSuffix ?? suffix, target, token)
            )
            ? target
            : null;
    }

    private static Task<string?> ThumbnailAsync(string path, double duration)
    {
        if (!File.Exists(path))
        {
            return FetchSharedAsync(path, ThumbnailSuffix, CancellationToken.None, ".jpg");
        }

        return RenderAsync(
            "Thumbnail",
            PicturePathOf(path, ThumbnailSuffix),
            [.. StillOf(path, duration), "-vf", "scale=480:-2", "-q:v", "4"],
            TimeSpan.FromSeconds(30)
        );
    }

    public static Task<string?> PosterAsync(string path, double duration)
    {
        return RenderAsync(
            "Poster",
            Path.Combine(AppInfo.ThumbnailsDirectory, $"poster-{Guid.NewGuid():N}.tmp.jpg"),
            [.. StillOf(path, duration), "-vf", "scale='min(1280,iw)':-2", "-q:v", "3"],
            TimeSpan.FromSeconds(30)
        );
    }

    private static string[] StillOf(string path, double duration)
    {
        return
        [
            "-noaccurate_seek",
            "-ss",
            FFmpeg.Seconds(Math.Max(duration / 2, duration - 2)),
            FFmpeg.TrustHeader,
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
        if (!File.Exists(path))
        {
            return FetchSharedAsync(path, s_stripSuffix, token);
        }

        var target = PicturePathOf(path, s_stripSuffix);
        var step = Math.Max(duration - 1, 0.5) / StripCells;
        return ShareAsync(target, async () =>
                duration > StripReadSeconds
                    ? await MakeAsync(StripOfSeeks(path, step))
                    : (
                        duration < StripWholeSeconds
                            ? null
                            : await MakeAsync(StripOfOneRead(path, duration, step, keyframes: true))
                    ) ?? await MakeAsync(StripOfOneRead(path, duration, step, keyframes: false))
            )
            .WaitAsync(token);

        Task<string?> MakeAsync(string[] arguments)
        {
            return RenderOnceAsync(
                "Strip",
                target,
                [.. arguments, "-frames:v", "1", "-q:v", "5"],
                TimeSpan.FromSeconds(60)
            );
        }
    }

    private static string[] StripOfOneRead(
        string path,
        double duration,
        double step,
        bool keyframes
    )
    {
        var size = $"scale=-2:{StripHeight}:out_range=full";
        string[] skipped = keyframes ? ["-discard:v", "nokey", "-skip_frame", "nokey"] : [];
        return
        [
            "-threads",
            "1",
            FFmpeg.TrustHeader,
            "-i",
            path,
            .. skipped,
            FFmpeg.TrustHeader,
            "-i",
            path,
            "-filter_complex",
            string.Create(
                CultureInfo.InvariantCulture,
                $"[0:v]trim=end_frame=1,{size},tpad=stop_mode=clone:stop=1,setpts=N*{duration + 1:0.###}/TB[ends];[1:v]{size}[rest];[ends][rest]interleave,fps={1 / step:0.#########}:start_time=0:round=up,tile={StripCells}x1,setrange=full"
            ),
        ];
    }

    private static string[] StripOfSeeks(string path, double step)
    {
        var cells = Enumerable.Range(0, StripCells).ToList();
        var inputs = cells.SelectMany(cell =>
            new[]
            {
                "-threads",
                "1",
                "-noaccurate_seek",
                "-ss",
                FFmpeg.Seconds(cell * step),
                FFmpeg.TrustHeader,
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
        return [.. inputs, "-filter_complex", graph + stack];
    }

    public static Task<string?> EnsureTrackAsync(string path, int track)
    {
        return RenderAsync(
            "Sound",
            PicturePathOf(path, $".track{track}.mp4"),
            [FFmpeg.TrustHeader, "-i", path, "-map", $"0:a:{track}", "-c", "copy", "-f", "mp4"],
            TimeSpan.FromSeconds(60)
        );
    }

    private static Task<string?> RenderAsync(
        string purpose,
        string target,
        IReadOnlyList<string> arguments,
        TimeSpan timeout
    )
    {
        return ShareAsync(target, () => RenderOnceAsync(purpose, target, arguments, timeout));
    }

    private static async Task<string?> RenderOnceAsync(
        string purpose,
        string target,
        IReadOnlyList<string> arguments,
        TimeSpan timeout
    )
    {
        if (File.Exists(target))
        {
            return target;
        }

        var temporary = $"{target}.{Guid.NewGuid():N}.tmp.jpg";
        try
        {
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                purpose,
                [.. FFmpeg.Quiet, .. arguments, temporary],
                timeout,
                CancellationToken.None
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
            s_logger.Warn(
                $"Failed To Make A Picture: Kind={purpose}, Clip={Path.GetFileName(target)}, Error={exception.GetType().Name}"
            );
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
        var target = PicturePathOf(path, WaveSuffix);
        if (File.Exists(target))
        {
            return target;
        }

        if (!File.Exists(path))
        {
            return await FetchSharedAsync(path, WaveSuffix, token);
        }

        return await ShareAsync(target, () => OutlineAsync(path, duration, target))
            .WaitAsync(token);
    }

    private static async Task<string?> OutlineAsync(string path, double duration, string target)
    {
        var energy = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
            var result = await FFmpeg.RunAsync(
                FFmpeg.FFmpegPath,
                "Wave",
                [
                    .. FFmpeg.Quiet,
                    FFmpeg.TrustHeader,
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
                CancellationToken.None
            );
            if (!result.Succeeded || !File.Exists(energy))
            {
                return null;
            }

            var samples = MemoryMarshal.Cast<byte, float>(await File.ReadAllBytesAsync(energy));
            var columns = WaveColumnsOf(samples.ToArray(), WaveColumns);
            var written = $"{energy}.txt";
            await File.WriteAllTextAsync(
                written,
                string.Join(
                    ' ',
                    columns.Select(level => level.ToString("0.###", CultureInfo.InvariantCulture))
                )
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
            s_logger.Warn($"Failed To Draw A Sound Outline: Error={exception.GetType().Name}");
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

        return columns;
    }

    private static bool WaveSelfTestPasses()
    {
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
        var name = Path.GetFileName(picture);
        return name[name.IndexOf('.')..];
    }

    private static void DeleteOlderPictures(string target)
    {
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
