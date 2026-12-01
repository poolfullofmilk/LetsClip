using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using NLog;

namespace LetsClip.Services.Media;

public sealed record ExportOutcome(
    ExportRequest Request,
    string? File,
    string? Problem,
    bool SavedCut,
    double? SentLimit = null,
    double? RefusedLimit = null,
    string? Link = null
);

public sealed class ExportRunner
{
    public const string CutPhase = "Saving the Cut";

    public const string SendPhase = "Uploading to Discord";

    public const string FitPhase = "Fitting for Discord";

    public const string CloudPhase = "Uploading to Cloud";

    // What A Job Finishes, Remembered With Its Selection's Key
    private const string FitMark = "fit:";
    private const string DiscordMark = "discord:";
    private const string CloudMark = "cloud:";

    private const string MakePhase = "Exporting";

    // Passing Trouble Is Posted Again, Up To This Many Times
    private const int PostAttempts = 3;

    private const string CutProblem = "Exported, but the clip could not be cut, it may be in use";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private CancellationTokenSource? _cancel;

    // One At A Time, Exports Pressed Meanwhile Wait In Line
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly List<ExportRequest> _waiting = [];

    // The Last File Made, Reused For The Same Selection
    private (ExportRequest Request, DateTime Source, string File)? _made;

    // Started Or Ended, Pages Redraw
    public event Action? Changed;

    // Whole Percents, Only Progress Redraws
    public event Action? Progressed;

    public event Action<ExportOutcome>? Finished;

    public ExportRequest? Running { get; private set; }

    public ExportProgress Progress { get; private set; } = new("Starting", 0);

    private long _phaseStarted = Stopwatch.GetTimestamp();

    // How Long The Phase Has Left, Once Its Pace Shows
    public string? LeftText
    {
        get
        {
            var elapsed = Stopwatch.GetElapsedTime(_phaseStarted).TotalSeconds;
            var fraction = Progress.Fraction;
            return elapsed < 3 || fraction < 0.02 || fraction >= 1
                ? null
                : $"About {Formatter.FormatDuration(ClipExporter.Rounded(elapsed * (1 - fraction) / fraction))} Left";
        }
    }

    // The Newest File, Its Clip Shows It Again
    public ExportOutcome? Last { get; private set; }

    // The Open Editor Cuts Its Clip, It Holds The File
    public (string Path, Func<TrimRange, Task<bool>> Cut)? Editor { get; set; }

    public IReadOnlyList<ExportRequest> Waiting => _waiting;

    // Running Or Waiting, The Page And Exit Wait For Both
    public bool IsBusy => Running is not null || _waiting.Count > 0;

    public bool IsExporting(string? path)
    {
        return RequestOf(path) is not null;
    }

    public ExportRequest? RequestOf(string? path)
    {
        // Running, Else Waiting In Line
        return path is null ? null
            : Running?.SourcePath == path ? Running
            : _waiting.FirstOrDefault(request => request.SourcePath == path);
    }

    public bool IsWaiting(string? path)
    {
        return _waiting.Any(request => request.SourcePath == path);
    }

    public void Renamed(string from, string to)
    {
        // A Renamed Clip Keeps Showing Its Last Export
        if (Last is { } last && last.Request.SourcePath == from)
        {
            Last = last with { Request = last.Request with { SourcePath = to } };
        }
    }

    public async Task RunAsync(ExportRequest request, bool saveCut, bool keepOriginal)
    {
        // A Clip Already In Line Is Not Added Twice
        if (IsExporting(request.SourcePath))
        {
            return;
        }

        _waiting.Add(request);
        Changed?.Invoke();
        await _turn.WaitAsync();

        // Cancelled While It Waited, The Next One Goes
        if (!_waiting.Remove(request))
        {
            _turn.Release();
            return;
        }

        Running = request;
        Progress = new("Starting", 0);
        _cancel = new CancellationTokenSource();
        Changed?.Invoke();

        // Reports Land Where The Export Started, The UI Thread
        // Within A Phase The Bar Never Goes Back
        var progress = new Progress<ExportProgress>(report =>
        {
            if (report.Phase == Progress.Phase && report.Fraction <= Progress.Fraction)
            {
                return;
            }

            if (report.Phase != Progress.Phase)
            {
                _phaseStarted = Stopwatch.GetTimestamp();
            }

            Progress = report;
            Progressed?.Invoke();
        });
        var outcome = new ExportOutcome(request, null, null, false);
        try
        {
            var token = _cancel.Token;
            if (request.Send is not null)
            {
                outcome = await SendAsync(request, progress, token);
            }
            else if (request.Cloud is { } cloud)
            {
                outcome = await CloudAsync(request, cloud, progress, token);
            }
            else
            {
                var phase = request.Limit is null ? MakePhase : FitPhase;
                outcome = outcome with
                {
                    File = await MakeAsync(request, new Phased(progress, phase), token),
                };
            }

            if (saveCut)
            {
                Progress = new(CutPhase, 1);
                Progressed?.Invoke();
                outcome = await CutAsync(outcome, keepOriginal);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled, Nothing Kept, Nothing Wrong
        }
        catch (ExportException exception)
        {
            outcome = outcome with { Problem = exception.Message };
        }
        catch (TimeoutException)
        {
            s_logger.Warn("Failed To Export, It Stopped Answering");
            outcome = outcome with { Problem = "Export stopped answering, nothing was kept" };
        }
        catch (Exception exception)
        {
            // Whatever Else Ends It Clears The Chip And Says Why
            s_logger.Warn($"Failed To Export {exception.GetType().Name}");
            outcome = outcome with { Problem = "Export could not run, reinstall LetsClip" };
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
            Running = null;
            _turn.Release();
        }

        if (outcome.File is { } exported)
        {
            // Remembered With Its Clip, Shown Again After A Restart
            Last = outcome;
            ClipLibrary.UpdateMetadata(request.SourcePath, stored =>
                stored with
                {
                    Export = Path.GetFileName(exported),
                    Fitted = KeyMarked(request.Done, FitMark),
                }
            );
        }

        // Uploaded Selections Read Done Until They Change
        if (outcome.SentLimit is not null && KeyMarked(request.Done, DiscordMark) is { } sent)
        {
            ClipLibrary.UpdateMetadata(request.SourcePath, stored =>
                stored with
                {
                    Uploaded = sent,
                }
            );
        }

        if (outcome.Link is { } link && KeyMarked(request.Done, CloudMark) is { } stored)
        {
            ClipLibrary.UpdateMetadata(request.SourcePath, metadata =>
                metadata with
                {
                    Cloud = stored,
                    CloudLink = link,
                }
            );
        }

        Changed?.Invoke();
        Finished?.Invoke(outcome);
    }

    public (string? CopyNow, string? Say) Fit(ExportChoice choice)
    {
        // Fitted Before, Its File Is Copied Again
        var key = ClipExporter.KeyOf(choice);
        if (FittedFile(choice.Clip.Path, key) is { } fitted)
        {
            return (fitted, null);
        }

        // Under 20 MB, What Every Server Takes, Copied Once Ready
        var copy = ClipExporter.ForDiscord(choice, SizeBudget.ServerLimit);
        if (copy.Problem is { } problem)
        {
            return (null, problem);
        }

        if (copy.Itself)
        {
            return (choice.Clip.Path, null);
        }

        _ = RunAsync(
            copy.Request! with
            {
                CopyWhenDone = true,
                Done = FitMark + key,
            },
            saveCut: false,
            keepOriginal: true
        );
        return (null, copy.Warning);
    }

    public static string? FittedFile(string path, string key)
    {
        // The Last Export, When It Was This Selection's Fit
        return
            ClipLibrary.MetadataOf(path) is { Fitted: { } fitted, Export: { } name }
            && fitted == key
            && ClipLibrary.ExportPathOf(path, name) is { } file
            && File.Exists(file)
            ? file
            : null;
    }

    public string? Cloud(ExportChoice choice, string token)
    {
        // Full Quality, Its Link Copied Once There
        if (!CloudUpload.Fits(choice.Range.Length))
        {
            return CloudUpload.TooLong;
        }

        var copy = ClipExporter.ForDiscord(choice, ClipExporter.UnlimitedMegabytes);
        if (copy.Request is not { } request)
        {
            return copy.Problem;
        }

        _ = RunAsync(
            request with
            {
                Cloud = new CloudSend(token, copy.Itself),
                Done = CloudMark + ClipExporter.KeyOf(choice),
            },
            saveCut: false,
            keepOriginal: true
        );
        return null;
    }

    private static string? KeyMarked(string? done, string mark)
    {
        return done?.StartsWith(mark, StringComparison.Ordinal) == true
            ? done[mark.Length..]
            : null;
    }

    public string? Upload(
        ExportChoice choice,
        string webhook,
        string? message,
        double limit,
        double? refused
    )
    {
        // As It Is Where It Can, Else Fitted
        var send = ClipExporter.ToChannel(choice, webhook, message, limit, refused);
        if (send.Request is { } request)
        {
            _ = RunAsync(
                request with
                {
                    Done = DiscordMark + ClipExporter.KeyOf(choice, webhook),
                },
                saveCut: false,
                keepOriginal: true
            );
        }

        return send.Problem ?? send.Warning;
    }

    public void Cancel(string? path = null)
    {
        // A Waiting Clip Leaves The Line, No Path Stops All
        if (path is null)
        {
            _waiting.Clear();
        }
        else if (_waiting.RemoveAll(request => request.SourcePath == path) > 0)
        {
            Changed?.Invoke();
            return;
        }
        else if (Running?.SourcePath != path)
        {
            return;
        }

        _cancel?.Cancel();
    }

    private async Task<string> MakeAsync(
        ExportRequest request,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // Made Moments Ago From The Same File, Never Made Twice
        var plain = request with { Send = null, CopyWhenDone = false, Done = null, Cloud = null };
        var source = File.GetLastWriteTimeUtc(request.SourcePath);
        if (
            _made is { } made
            && made.Request == plain
            && made.Source == source
            && File.Exists(made.File)
        )
        {
            return made.File;
        }

        var file = await Task.Run(() => ClipExporter.ExportAsync(request, progress, token), token);
        _made = (plain, source, file);
        return file;
    }

    private async Task<ExportOutcome> SendAsync(
        ExportRequest request,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // Each Size Made Then Posted, A Refused One Handing Over
        var outcome = new ExportOutcome(request, null, null, false);
        var uploading = new Phased(progress, SendPhase);
        double? refused = null;
        double? untaken = null;
        var attempt = request;
        while (attempt.Send is { } send)
        {
            var file = send.Itself
                ? null
                : await MakeAsync(
                    attempt,
                    attempt is { Limit: null, Crop: null }
                        ? uploading
                        : new Phased(progress, FitPhase),
                    token
                );
            uploading.Report(new(SendPhase, 0));
            PostAnswer answer;
            try
            {
                answer = await PostWithRetriesAsync(
                    send,
                    file ?? attempt.SourcePath,
                    uploading,
                    token
                );
            }
            catch (OperationCanceledException) when (file is not null)
            {
                // Cancelled Mid Upload, Its File Goes Too
                await FFmpeg.DeleteOutputAsync(file);
                throw;
            }

            if (answer == PostAnswer.Sent)
            {
                // Ponytail: A Trial Dropped Offline Reads As Refused Until Reconnected
                return outcome with
                {
                    File = file,
                    SentLimit = send.Limit,
                    RefusedLimit = refused ?? untaken,
                };
            }

            // Too Big Steps Down, Any Failure Only From A Trial
            if (answer == PostAnswer.TooBig)
            {
                refused = send.Limit;
            }
            else if (send.Trial)
            {
                untaken = send.Limit;
            }

            var steps = answer == PostAnswer.TooBig || (send.Trial && answer == PostAnswer.Busy);
            if (send.Smaller is not { } smaller || !steps)
            {
                return outcome with
                {
                    File = file,
                    Problem = answer switch
                    {
                        PostAnswer.Busy => "Discord could not be reached, try again",
                        PostAnswer.Gone =>
                            "The Discord link stopped working, connect it again in Settings",
                        _ => "Discord did not take the clip",
                    },
                    RefusedLimit = refused,
                };
            }

            // Made For This Upload Alone, The Smaller Takes Over
            s_logger.Info(
                $"Uploading Smaller, {Formatter.FormatSize((long)(send.Limit * 1_000_000))} Did Not Go Through"
            );
            if (file is not null)
            {
                await FFmpeg.DeleteOutputAsync(file);
            }

            attempt = smaller;
        }

        return outcome;
    }

    private async Task<ExportOutcome> CloudAsync(
        ExportRequest request,
        CloudSend cloud,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // Made At Full Quality Unless The Clip Itself Goes
        var uploading = new Phased(progress, CloudPhase);
        var file = cloud.Itself ? null : await MakeAsync(request, uploading, token);
        uploading.Report(new(CloudPhase, 0));
        var (link, problem) = await Task.Run(
            () =>
                CloudUpload.UploadAsync(
                    cloud.Token,
                    file ?? request.SourcePath,
                    fraction => uploading.Report(new(CloudPhase, fraction)),
                    token
                ),
            token
        );
        return new ExportOutcome(request, file, problem, false, Link: link);
    }

    private static async Task<PostAnswer> PostWithRetriesAsync(
        DiscordSend send,
        string file,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // A Final Post Retries Passing Trouble Thrice, A Trial Never
        for (var attempt = 1; ; attempt++)
        {
            var (answer, wait) = await Task.Run(
                () =>
                    DiscordPost.PostAsync(
                        send.Webhook,
                        file,
                        send.Message,
                        fraction => progress.Report(new(SendPhase, fraction)),
                        token
                    ),
                token
            );
            if (answer != PostAnswer.Busy || send.Trial || attempt == PostAttempts)
            {
                return answer;
            }

            await Task.Delay(wait ?? TimeSpan.FromSeconds(2 * attempt), token);
        }
    }

    // A Job's Own Words, Never An Encoder's Or A Try's
    private sealed class Phased(IProgress<ExportProgress> inner, string phase)
        : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value)
        {
            inner.Report(value with { Phase = phase });
        }
    }

    private async Task<ExportOutcome> CutAsync(ExportOutcome outcome, bool keepOriginal)
    {
        var request = outcome.Request;

        // The Open Editor Releases The File And Reports Itself
        if (Editor is { } editor && editor.Path == request.SourcePath)
        {
            await editor.Cut(request.Range);
            return outcome;
        }

        try
        {
            await Task.Run(() =>
                ClipLibrary.CutAsync(
                    request.SourcePath,
                    request.Range,
                    keepOriginal,
                    CancellationToken.None
                )
            );
            return outcome with { SavedCut = true };
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or TimeoutException
            )
        {
            s_logger.Warn(
                $"Failed To Cut {Path.GetFileName(request.SourcePath)} {exception.GetType().Name}"
            );
            return outcome with { Problem = CutProblem };
        }
    }
}
