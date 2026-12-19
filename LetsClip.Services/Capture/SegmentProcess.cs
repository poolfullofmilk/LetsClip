using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using LetsClip.Data.Helpers;
using LetsClip.Services.Media;
using NLog;

namespace LetsClip.Services.Capture;

public sealed class SegmentProcess
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private const int WaitingPipes = 8;

    private const int PipeBuffer = 8 << 20;

    private static readonly TimeSpan s_killLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_drainLimit = TimeSpan.FromSeconds(2);

    private readonly TaskCompletionSource _firstSegment = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly TaskCompletionSource _exited = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly Lock _pipeGate = new();
    private readonly Queue<NamedPipeServerStream> _waiting = new();
    private readonly Dictionary<int, TaskCompletionSource<SegmentBuffer?>> _received = [];
    private readonly string _name;
    private readonly string _prefix;
    private readonly string _folder;
    private readonly Action<SegmentProcess, Segment> _added;
    private readonly Task _readers;
    private readonly long _startedTimestamp = Stopwatch.GetTimestamp();
    private long _lastSegmentTimestamp = Stopwatch.GetTimestamp();
    private long _askedTimestamp;
    private string? _lastLine;
    private int _lineRepeats;
    private long _lastFrameTimestamp;
    private int _nextPipe;
    private int _lastLength = 1 << 16;
    private bool _stopped;
    private int _connecting = -1;
    private SegmentBuilder? _receiving;

    private readonly byte[] _chunk = new byte[1 << 16];

    public SegmentProcess(
        string name,
        string prefix,
        IReadOnlyList<string> arguments,
        string folder,
        Action<SegmentProcess, Segment> added
    )
    {
        _name = name;
        _prefix = prefix;
        _folder = folder;
        _added = added;

        OpenPipes(WaitingPipes);
        try
        {
            Process = FFmpeg.Start(
                FFmpeg.FFmpegPath,
                name,
                [.. arguments, $"//./pipe/{PipeName("%06d")}"],
                redirectInput: true,
                folder
            );
        }
        catch
        {
            ClosePipes();
            throw;
        }

        new Thread(ReceiveSegments)
        {
            IsBackground = true,
            Name = $"{name} Segments",
            Priority = ThreadPriority.AboveNormal,
        }.Start();

        try
        {
            Process.PriorityClass = ProcessPriorityClass.AboveNormal;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        { }

        SegmentMemory.Register(Segments);
        _readers = Task.WhenAll(ReadSegmentsAsync(), ReadErrorsAsync());
        _ = WaitForExitAsync();
    }

    public Process Process { get; }

    public SegmentCache Segments { get; } = new();

    public Task FirstSegment => _firstSegment.Task;

    public Task Exited => _exited.Task;

    public bool HasExited => _exited.Task.IsCompleted;

    public int? ExitCode { get; private set; }

    public double? FramesPerSecond { get; private set; }

    public long FramesSoFar { get; private set; }

    public int SlowReports { get; private set; }

    public TimeSpan SinceLastSegment =>
        Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastSegmentTimestamp));

    public string? LastError { get; private set; }

    public bool WindowRefused { get; private set; }

    public void AskToEnd(string lastInput)
    {
        _askedTimestamp = Stopwatch.GetTimestamp();
        try
        {
            Process.StandardInput.Write(lastInput);
            Process.StandardInput.Close();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException) { }
    }

    public void Stop()
    {
        try
        {
            if (!HasExited)
            {
                s_logger.Warn(
                    $"Killed FFmpeg: Purpose={_name}, Id={Process.Id}, Reason=Did Not End By Itself"
                );
                FFmpeg.Kill(Process);
            }

            var ended = _exited.Task.Wait(s_killLimit + s_drainLimit);
            ClosePipes();
            if (ended && _readers.IsCompleted)
            {
                FFmpeg.Release(Process);
            }
        }
        finally
        {
            lock (_pipeGate)
            {
                foreach (
                    var received in _received.Values.Where(received => received.Task.IsCompleted)
                )
                {
                    received.Task.Result?.Dispose();
                }

                _received.Clear();
            }
        }
    }

    private void ClosePipes()
    {
        int connecting;
        lock (_pipeGate)
        {
            _stopped = true;
            connecting = _connecting;
            while (_waiting.TryDequeue(out var server))
            {
                server.Dispose();
            }
        }

        if (connecting < 0)
        {
            return;
        }

        try
        {
            using var visitor = new NamedPipeClientStream(
                ".",
                PipeName(connecting.ToString("000000", CultureInfo.InvariantCulture)),
                PipeDirection.Out
            );
            visitor.Connect(1000);
        }
        catch (Exception exception)
            when (exception is IOException or TimeoutException or UnauthorizedAccessException) { }
    }

    public SegmentBuffer? OpenBytes()
    {
        return Volatile.Read(ref _receiving)?.Copy();
    }

    private string PipeName(string number)
    {
        return $"LetsClip-{Path.GetFileName(_folder)}-{_prefix}_{number}.ts";
    }

    private void OpenPipes(int upTo)
    {
        lock (_pipeGate)
        {
            for (; _nextPipe < upTo && !_stopped; _nextPipe++)
            {
                _waiting.Enqueue(
                    new NamedPipeServerStream(
                        PipeName(_nextPipe.ToString("000000", CultureInfo.InvariantCulture)),
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance,
                        PipeBuffer,
                        0
                    )
                );
            }
        }
    }

    private TaskCompletionSource<SegmentBuffer?> ReceivedOf(int number)
    {
        lock (_pipeGate)
        {
            if (!_received.TryGetValue(number, out var received))
            {
                received = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _received[number] = received;

                if (_stopped)
                {
                    received.TrySetResult(null);
                }
            }

            return received;
        }
    }

    private void ReceiveSegments()
    {
        try
        {
            for (var number = 0; ; number++)
            {
                NamedPipeServerStream? server;
                lock (_pipeGate)
                {
                    if (_stopped || !_waiting.TryDequeue(out server))
                    {
                        return;
                    }

                    _connecting = number;
                }

                OpenPipes(number + 1 + WaitingPipes);
                using (server)
                {
                    var received = Receive(server);
                    if (!ReceivedOf(number).TrySetResult(received))
                    {
                        received?.Dispose();
                    }
                }
            }
        }
        catch (Exception exception)
        {
            s_logger.Warn(
                $"Failed To Receive Segments: Purpose={_name}, Error={exception.GetType().Name}"
            );
            lock (_pipeGate)
            {
                _stopped = true;
                foreach (var waiting in _received.Values)
                {
                    waiting.TrySetResult(null);
                }
            }
        }
    }

    private SegmentBuffer? Receive(NamedPipeServerStream server)
    {
        try
        {
            server.WaitForConnection();
            lock (_pipeGate)
            {
                _connecting = -1;
                if (_stopped)
                {
                    return null;
                }
            }

            using var receiving = new SegmentBuilder(Volatile.Read(ref _lastLength) * 5 / 4);
            Volatile.Write(ref _receiving, receiving);
            try
            {
                int read;
                while ((read = server.Read(_chunk)) > 0)
                {
                    receiving.Append(_chunk.AsSpan(0, read));
                }
            }
            finally
            {
                Interlocked.CompareExchange(ref _receiving, null, receiving);
            }

            Volatile.Write(ref _lastLength, Math.Max(receiving.Length, 1 << 16));
            return receiving.Finish();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    private async Task ReadSegmentsAsync()
    {
        while (await Process.StandardOutput.ReadLineAsync() is { } line)
        {
            var parts = line.Split(',');
            var digits = parts[0].LastIndexOf('_') + 1;
            if (
                parts.Length != 3
                || !parts[0].EndsWith(".ts", StringComparison.Ordinal)
                || !int.TryParse(
                    parts[0].AsSpan(digits, parts[0].Length - digits - 3),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var number
                )
                || !double.TryParse(
                    parts[1],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var start
                )
                || !double.TryParse(
                    parts[2],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var end
                )
            )
            {
                continue;
            }

            var received = await ReceivedOf(number).Task;
            lock (_pipeGate)
            {
                _received.Remove(number);
            }

            if (received is null)
            {
                continue;
            }

            var path = Path.Combine(
                _folder,
                $"{_prefix}_{number.ToString("000000", CultureInfo.InvariantCulture)}.ts"
            );
            _added(this, new Segment(path, start, end, received));
            Interlocked.Exchange(ref _lastSegmentTimestamp, Stopwatch.GetTimestamp());
            _firstSegment.TrySetResult();
        }
    }

    private async Task ReadErrorsAsync()
    {
        await FFmpeg.ReadLinesAsync(Process.StandardError, line =>
        {
            if (line.StartsWith("frame=", StringComparison.Ordinal))
            {
                if (
                    long.TryParse(
                        line[6..],
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var frames
                    )
                )
                {
                    CountFrames(frames);
                }

                return;
            }

            if (!line.StartsWith('[') || line.Contains("[info]", StringComparison.Ordinal))
            {
                return;
            }

            var isError = !line.Contains("[warning]", StringComparison.Ordinal);
            if (isError)
            {
                LastError = CleanError(line);
                WindowRefused |= line.Contains(
                    "Failed to setup graphics capture",
                    StringComparison.Ordinal
                );
            }

            if (line == _lastLine && ++_lineRepeats % 100 != 0)
            {
                return;
            }

            var repeats = line == _lastLine ? $", Times={_lineRepeats}" : "";
            if (line != _lastLine)
            {
                (_lastLine, _lineRepeats) = (line, 0);
            }

            s_logger.Log(
                isError ? LogLevel.Warn : LogLevel.Debug,
                $"Got An FFmpeg {(isError ? "Error" : "Warning")}: Purpose={_name}, Line={line}{repeats}"
            );
        });
    }

    private void CountFrames(long frames)
    {
        var now = Stopwatch.GetTimestamp();
        if (_lastFrameTimestamp != 0 && frames > FramesSoFar)
        {
            var seconds = Stopwatch.GetElapsedTime(_lastFrameTimestamp, now).TotalSeconds;
            FramesPerSecond = (frames - FramesSoFar) / Math.Max(seconds, 0.001);
        }

        FramesSoFar = frames;
        _lastFrameTimestamp = now;
    }

    public void JudgeFrameRate(int target)
    {
        SlowReports = FramesPerSecond < target * 0.9 ? SlowReports + 1 : 0;
    }

    private async Task WaitForExitAsync()
    {
        try
        {
            await Process.WaitForExitAsync();
            ExitCode = Process.ExitCode;
            s_logger.Debug(
                $"Exited FFmpeg: Purpose={_name}, Id={Process.Id}, Code={ExitCode}, Ran={Formatter.FormatDuration(Stopwatch.GetElapsedTime(_startedTimestamp).TotalSeconds)}{(_askedTimestamp == 0 ? "" : $", Ended={Stopwatch.GetElapsedTime(_askedTimestamp).TotalMilliseconds:0} ms")}"
            );
            await CaptureSession.WaitAtMostAsync(_readers, s_drainLimit);
        }
        finally
        {
            _exited.TrySetResult();
        }
    }

    private static string CleanError(string line)
    {
        var cut = line.LastIndexOf("] ", StringComparison.Ordinal);
        return cut >= 0 ? line[(cut + 2)..].Trim() : line.Trim();
    }
}
