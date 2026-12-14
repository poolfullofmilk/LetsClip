using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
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
    // Bundled With The App, Never Taken From PATH
    private static readonly string s_folder = Path.Combine(AppContext.BaseDirectory, "FFmpeg");
    public static readonly string FFmpegPath = Path.Combine(s_folder, "ffmpeg.exe");
    public static readonly string FFprobePath = Path.Combine(s_folder, "ffprobe.exe");

    // Errors Only, Written Over Without Asking
    public static readonly string[] Quiet =
    [
        "-hide_banner",
        "-nostdin",
        "-loglevel",
        "error",
        "-y",
    ];

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // A Killed Process's Pipes Close At Once, A Limit
    private static readonly TimeSpan s_drainLimit = TimeSpan.FromSeconds(2);

    // Children Die With The App, Even After A Crash
    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformation = 9;
    private static readonly nint s_job = CreateKillOnCloseJob();

    // Open Files Survive Temp Cleaners, FFmpeg Sits In %Temp%
    private static List<FileStream> s_heldFiles = [];

    // Windows Throttles A Shown App's Children, Capture Then Drops Frames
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
            // Only A Cleaner Could Now Remove Them, Recording Still Runs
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

        // The Exact Command, And A Start Slower Than 100 ms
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
        // Control Bits Set With State Clear Opt Out Of EcoQoS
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
        var process = Start(executable, purpose, arguments);
        started?.Invoke();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(timeout);

        // Both Pipes Drain Together, Only The Last Error Line Kept
        string? lastError = null;

        // A Long Listing Reads Line By Line, Never Held Whole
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
            // Progress Pairs Like progress=continue Are Never The Error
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
                // Stuck In A Driver, It Can Take Seconds To Die
                var killed = Stopwatch.GetTimestamp();
                Kill(process);
                await process.WaitForExitAsync(CancellationToken.None);
                s_logger.Debug(
                    $"Killed {NameOf(executable)}: Purpose={purpose}, Id={process.Id}, Died={Stopwatch.GetElapsedTime(killed).TotalMilliseconds:0} ms"
                );
                token.ThrowIfCancellationRequested();

                // Past Its Limit Says So, Its Caller Decides What Follows
                s_logger.Warn(
                    $"Stopped {NameOf(executable)}: Purpose={purpose}, Id={process.Id}, Reason=Took Too Long, Limit={timeout.TotalSeconds:0} s"
                );
                throw new TimeoutException($"{NameOf(executable)} Took Too Long");
            }

            var output = await outputTask;
            await errorTask;

            // Windows' Own Times, A Stalled Caller Never Shortens Them
            var ran = (process.ExitTime - process.StartTime).TotalMilliseconds;
            s_logger.Debug(
                $"Exited {NameOf(executable)}: Purpose={purpose}, Id={process.Id}, Code={process.ExitCode}, Ran={ran:0} ms{(process.ExitCode == 0 ? "" : $", Error={lastError}")}"
            );
            return new ProcessResult(process.ExitCode, output, lastError);
        }
        finally
        {
            // Pipes Close Once Read, Whatever The Ending
            await ReleaseAsync(process, outputTask, errorTask);
        }
    }

    public static async Task ReleaseAsync(Process process, params Task[] readers)
    {
        // A Killed Child's Pipes Close At Once, A Limit Anyway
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

        // Still Reading, Its Pipes Wait For The Next GC
        process.Dispose();
    }

    public static void Release(Process process)
    {
        // Read Pipes Stay Open Until Closed, Two Handles A Run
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
        catch (IOException)
        {
            // A Dead Child's Input Pipe Can Fail Its Last Flush
        }

        process.Dispose();
    }

    public static async Task ReadLinesAsync(StreamReader reader, Action<string> onLine)
    {
        // Progress Lines End In A Carriage Return, ReadLine Handles It
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
        }
    }

    public static async Task DeleteOutputAsync(string path)
    {
        // A Killed Child's File Stays Locked A Moment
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
                    // Its Temporary Name Keeps It Out Of The Library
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
            // FFmpeg Starts No Children, An Exited One Is Left Alone
            process.Kill();
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // Already Disposed, Or Windows Refused While It Was Exiting
        }
    }

    public static TimeSpan CopyLimit(long bytes)
    {
        // Two Minutes, Plus One Per 500 MB Copied
        return TimeSpan.FromMinutes(2 + (bytes / 500_000_000.0));
    }

    public static string Seconds(double value)
    {
        // Invariant Seconds To The Microsecond
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static bool IsProgress(string line)
    {
        // One Pair With No Spaces, Like out_time_us=1000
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
        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION On 64 Bit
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
