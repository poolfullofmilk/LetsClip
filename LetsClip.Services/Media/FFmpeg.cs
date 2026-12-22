using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LetsClip.Data.Helpers;
using LetsClip.Services.Capture;
using LetsShared.Desktop.Interop;
using NLog;

namespace LetsClip.Services.Media;

public sealed record ProcessResult(int ExitCode, string Output, string? LastErrorLine)
{
    public bool Succeeded => ExitCode == 0;

    public string LastError => LastErrorLine ?? $"Exit code {ExitCode}";
}

public static partial class FFmpeg
{
    private static readonly string s_folder = Path.Combine(AppContext.BaseDirectory, "FFmpeg");
    public static readonly string FFmpegPath = Path.Combine(s_folder, "ffmpeg.exe");
    public static readonly string FFprobePath = Path.Combine(s_folder, "ffprobe.exe");

    public static readonly string[] Quiet =
    [
        "-hide_banner",
        "-nostdin",
        "-loglevel",
        "error",
        "-y",
    ];

    public const string TrustHeader = "-nofind_stream_info";

    public static readonly string[] OwnTimes = ["-seek_timestamp", "1"];

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly TimeSpan s_drainLimit = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_killLimit = TimeSpan.FromSeconds(10);

    private const double AudioPacketsPerSecond = AudioMixer.SampleRate / 1024.0;
    private const int IndexBytesPerPacket = 24;
    private const int IndexFloor = 1 << 16;

    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformation = 9;
    private static readonly nint s_job = CreateKillOnCloseJob();

    private static List<FileStream> s_heldFiles = [];

    private const int ProcessPowerThrottling = 4;
    private const uint ThrottleExecutionSpeed = 0x1;
    private const uint ThrottleTimerResolution = 0x4;

    public static bool IsAvailable => File.Exists(FFmpegPath) && File.Exists(FFprobePath);

    public static void HoldFiles()
    {
        try
        {
            s_heldFiles =
            [
                .. Directory
                    .EnumerateFiles(s_folder)
                    .Concat(Directory.EnumerateFiles(VoiceTrigger.Folder))
                    .Select(path => new FileStream(
                        path,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read
                    )),
            ];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            s_logger.Warn($"Failed To Hold FFmpeg Files: Error={exception.GetType().Name}");
        }
    }

    public static Process Start(
        string executable,
        string purpose,
        IEnumerable<string> arguments,
        bool redirectInput = false,
        string? workingDirectory = null
    )
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory ?? s_folder,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var starting = Stopwatch.GetTimestamp();
        var process = Process.Start(startInfo.WithoutWebView())
            ?? throw new InvalidOperationException($"Failed To Start {executable}");
        _ = AssignProcessToJobObject(s_job, process.Handle);
        KeepFullSpeed(process.Handle);

        var took = Stopwatch.GetElapsedTime(starting).TotalMilliseconds;
        s_logger.Debug(
            $"Started {NameOf(executable)}: Purpose={purpose}, Id={process.Id}{(took >= 100 ? $", Took={took:0} ms" : "")}, Command={string.Join(' ', startInfo.ArgumentList.Select(argument => argument.Contains(' ') ? $"\"{argument}\"" : argument))}"
        );
        return process;
    }

    private static string NameOf(string executable)
    {
        return executable == FFprobePath ? "FFprobe" : "FFmpeg";
    }

    private static void KeepFullSpeed(nint process)
    {
        var state = new PowerThrottlingState
        {
            Version = 1,
            ControlMask = ThrottleExecutionSpeed | ThrottleTimerResolution,
            StateMask = 0,
        };
        _ = SetProcessInformation(
            process,
            ProcessPowerThrottling,
            ref state,
            (uint)Marshal.SizeOf<PowerThrottlingState>()
        );
    }

    public static async Task<ProcessResult> RunAsync(
        string executable,
        string purpose,
        IEnumerable<string> arguments,
        TimeSpan timeout,
        CancellationToken token,
        Action<string>? errorLine = null,
        Action<string>? outputLine = null,
        Action? started = null
    )
    {
        token.ThrowIfCancellationRequested();
        var process = Start(executable, purpose, arguments);
        started?.Invoke();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);

        string? lastError = null;

        var outputTask = outputLine is null
            ? process.StandardOutput.ReadToEndAsync(CancellationToken.None)
            : ReadOutputAsync();
        async Task<string> ReadOutputAsync()
        {
            await ReadLinesAsync(process.StandardOutput, outputLine);
            return "";
        }

        var errorTask = ReadLinesAsync(process.StandardError, line =>
        {
            if (!string.IsNullOrWhiteSpace(line) && !IsProgress(line))
            {
                lastError = line.Trim();
            }

            errorLine?.Invoke(line);
        });
        try
        {
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                var killed = Stopwatch.GetTimestamp();
                Kill(process);
                await Waiting.AtMostAsync(
                    process.WaitForExitAsync(CancellationToken.None),
                    s_killLimit
                );
                s_logger.Log(
                    process.HasExited ? LogLevel.Debug : LogLevel.Warn,
                    $"Killed {NameOf(executable)}: Purpose={purpose}, Id={process.Id}, {(process.HasExited ? "Died" : "StillAlive")}={Stopwatch.GetElapsedTime(killed).TotalMilliseconds:0} ms"
                );
                token.ThrowIfCancellationRequested();

                s_logger.Warn(
                    $"Stopped {NameOf(executable)}: Purpose={purpose}, Id={process.Id}, Reason=Took Too Long, Limit={timeout.TotalSeconds:0} s"
                );
                throw new TimeoutException($"{NameOf(executable)} Took Too Long");
            }

            var output = await outputTask;
            await errorTask;

            var ran = (process.ExitTime - process.StartTime).TotalMilliseconds;
            s_logger.Debug(
                $"Exited {NameOf(executable)}: Purpose={purpose}, Id={process.Id}, Code={process.ExitCode}, Ran={ran:0} ms{(process.ExitCode == 0 ? "" : $", Error={lastError}")}"
            );
            return new ProcessResult(process.ExitCode, output, lastError);
        }
        finally
        {
            await ReleaseAsync(process, outputTask, errorTask);
        }
    }

    public static async Task ReleaseAsync(Process process, params Task[] readers)
    {
        using (var drained = new CancellationTokenSource())
        {
            await Task.WhenAny(Task.WhenAll(readers), Task.Delay(s_drainLimit, drained.Token));
            drained.Cancel();
        }

        if (readers.All(reader => reader.IsCompleted))
        {
            Release(process);
            return;
        }

        process.Dispose();
    }

    public static void Release(Process process)
    {
        var start = process.StartInfo;
        try
        {
            if (start.RedirectStandardInput)
            {
                process.StandardInput.Dispose();
            }

            if (start.RedirectStandardOutput)
            {
                process.StandardOutput.Dispose();
            }

            if (start.RedirectStandardError)
            {
                process.StandardError.Dispose();
            }
        }
        catch (IOException) { }

        process.Dispose();
    }

    public static async Task ReadLinesAsync(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
        }
    }

    public static async Task DeleteOutputAsync(string path)
    {
        for (var attempt = 1; File.Exists(path); attempt++)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20)
                {
                    s_logger.Warn(
                        $"Failed To Delete An Unfinished File: File={Path.GetFileName(path)}, Error={exception.GetType().Name}"
                    );
                    return;
                }

                await Task.Delay(100);
            }
        }
    }

    public static void Kill(Process process)
    {
        try
        {
            process.Kill();
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        { }
    }

    public static TimeSpan CopyLimit(long bytes)
    {
        return TimeSpan.FromMinutes(2 + (bytes / 500_000_000.0));
    }

    internal static IReadOnlyList<string> IndexInFront(
        double seconds,
        double frameRate,
        int tracks,
        double bytes
    )
    {
        var packets = seconds * (frameRate + (tracks * AudioPacketsPerSecond));
        var room = (long)(packets * IndexBytesPerPacket) + IndexFloor;
        return room < bytes / 100
            ? ["-moov_size", room.ToString(CultureInfo.InvariantCulture)]
            : ["-movflags", "+faststart"];
    }

    public static string Seconds(double value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    internal static IReadOnlyList<string> PartOf(string path, TrimRange range)
    {
        IReadOnlyList<string> seek = range.SeekStart > 0 ? ["-ss", Seconds(range.SeekStart)] : [];
        return [.. OwnTimes, .. seek, "-i", path, "-t", Seconds(range.Length)];
    }

    internal static string HeldPicture(double frameRate, string hidden)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"ts=if(lt(TS\\,0)\\,st(0\\,TS+ceil(-TS*TB*{frameRate})/{frameRate}/TB);if(eq(NEXT_PTS\\,NOPTS)+gt(NEXT_PTS\\,ld(0)+0.5/{frameRate}/TB)\\,ld(0)\\,{hidden})\\,TS)"
        );
    }

    private static bool IsProgress(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Contains('=') && !trimmed.Contains(' ');
    }

    private static nint CreateKillOnCloseJob()
    {
        var job = CreateJobObjectW(0, null);
        var limits = new ExtendedLimits { LimitFlags = KillOnJobClose };
        _ = SetInformationJobObject(
            job,
            ExtendedLimitInformation,
            ref limits,
            (uint)Marshal.SizeOf<ExtendedLimits>()
        );
        return job;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct ExtendedLimits
    {
        [FieldOffset(16)]
        public uint LimitFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(
        nint process,
        int informationClass,
        ref PowerThrottlingState information,
        uint size
    );

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObjectW(nint attributes, string? name);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        nint job,
        int informationClass,
        ref ExtendedLimits information,
        uint length
    );

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);
}
