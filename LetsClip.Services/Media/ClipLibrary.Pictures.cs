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

    private static async Task<List<(string Suffix, string File)>> SharedPicturesOfAsync(string path)
    {
        var icon = DetailsOf(path)?.Game is { } game ? await IconOf(game) : null;
        return
        [
            .. SharedSuffixes
                .Select(suffix =>
                    (
                        Suffix: suffix,
                        File: (suffix == IconSuffix ? icon : PicturePathOf(path, suffix)) ?? ""
                    )
                )
                .Where(picture => File.Exists(picture.File)),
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

    public static Task<string?> ThumbnailAsync(string path, double duration)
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

    public static Task<string?> PartsAsync(string path)
    {
        return RenderAsync(
            "Parts",
            Path.Combine(AppInfo.ThumbnailsDirectory, $"parts-{Guid.NewGuid():N}.tmp.mp4"),
            [
                FFmpeg.TrustHeader,
                "-i",
                path,
                "-map",
                "0:a",
                "-map",
                "-0:a:0",
                "-c",
                "copy",
                "-movflags",
                "+faststart",
                "-f",
                "mp4",
            ],
            FFmpeg.CopyLimit(new FileInfo(path).Length)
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
        return ShareAsync(target, async () =>
                (duration < StripWholeSeconds ? null : await MakeAsync(keyframes: true))
                ?? await MakeAsync(keyframes: false)
            )
            .WaitAsync(token);

        Task<string?> MakeAsync(bool keyframes)
        {
            return RenderOnceAsync(
                "Strip",
                target,
                [.. StripOfOneRead(path, duration, keyframes), "-frames:v", "1", "-q:v", "5"],
                TimeSpan.FromSeconds(60)
            );
        }
    }

    private static string[] StripOfOneRead(string path, double duration, bool keyframes)
    {
        var step = Math.Max(duration - 1, 0.5) / StripCells;
        var size = $"scale=-2:{StripHeight}:out_range=full";
        string[] skipped = keyframes
            ?
            [
                "-discard:v",
                "nokey",
                "-skip_frame",
                "nokey",
                "-bsf:v",
                $"noise=drop='gte(mod(-pts*tb,{FFmpeg.Seconds(step)}),{StripReach})'",
            ]
            : [];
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
        TimeSpan timeout,
        Func<string, Task>? then = null
    )
    {
        return ShareAsync(target, () => RenderOnceAsync(purpose, target, arguments, timeout, then));
    }

    private static async Task<string?> RenderOnceAsync(
        string purpose,
        string target,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        Func<string, Task>? then = null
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

            if (then is not null)
            {
                await then(temporary);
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
                $"Failed To Make A Picture: Kind={purpose}, File={Path.GetFileName(target)}, Error={exception.GetType().Name}"
            );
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
        if (!File.Exists(path))
        {
            return FetchSharedAsync(path, WaveSuffix, token);
        }

        return RenderAsync(
                "Wave",
                PicturePathOf(path, WaveSuffix),
                [
                    FFmpeg.TrustHeader,
                    "-i",
                    path,
                    "-map",
                    "0:a:0",
                    "-t",
                    FFmpeg.Seconds(duration),
                    "-af",
                    $"aformat=channel_layouts=mono,asplit[sound][same];[sound][same]amultiply,aresample={EnergyRate}",
                    "-f",
                    "f32le",
                ],
                TimeSpan.FromSeconds(60),
                WriteColumnsAsync
            )
            .WaitAsync(token);
    }

    private static async Task WriteColumnsAsync(string energy)
    {
        var samples = MemoryMarshal.Cast<byte, float>(await File.ReadAllBytesAsync(energy));
        var columns = WaveColumnsOf(samples.ToArray(), WaveColumns);
        await File.WriteAllTextAsync(
            energy,
            string.Join(
                ' ',
                columns.Select(level => level.ToString("0.###", CultureInfo.InvariantCulture))
            )
        );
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
            var level = energy[from..to].Average(value => (double)Math.Max(value, 0));
            columns[column] = 10 * Math.Log10(Math.Max(level, 1e-12));
        }

        var top = columns.Max();
        return top < SilentDecibels
            ? new double[count]
            :
            [
                .. columns.Select(level =>
                    Math.Clamp((level - top + WaveRangeDecibels) / WaveRangeDecibels, 0, 1)
                ),
            ];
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

    private static void DeleteOlderPictures(string target)
    {
        var name = Path.GetFileName(target);
        var alike = $"{name[..FilePaths.KeyLength]}*{name[name.IndexOf('.')..]}";
        foreach (var older in FilesIn(AppInfo.ThumbnailsDirectory, alike))
        {
            if (older != target)
            {
                TryDelete(older);
            }
        }
    }

    private static IEnumerable<string> PicturesOf(string key)
    {
        return FilesIn(AppInfo.ThumbnailsDirectory, $"{key}*")
            .Where(file => !Path.GetFileName(file).Contains(".tmp", StringComparison.Ordinal));
    }

    private static string PicturePathOf(string path, string suffix)
    {
        var file = new FileInfo(path);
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
}
