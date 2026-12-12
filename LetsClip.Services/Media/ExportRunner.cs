using System.ComponentModel;
using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using NLog;

namespace LetsClip.Services.Media;

public sealed record ExportOutcome(
    ExportRequest Request,
    string? File,
    string? Problem,
    double? SentLimit = null,
    double? RefusedLimit = null,
    string? Link = null
);

public sealed class ExportRunner
{
    public const string CutPhase = "Saving the Cut";

    public const string CropPhase = "Saving the Crop";

    public const string SelectionPhase = "Saving the Clip";

    public const string SendPhase = "Uploading to Discord";

    public const string FitPhase = "Fitting for Discord";

    public const string CloudPhase = "Uploading to Cloud";

    private const string MakePhase = "Making the Copy";

    // Passing Trouble Is Posted Again, Up To This Many Times
    private const int PostAttempts = 3;

    private const string CutProblem = "The clip could not be cut, it may be in use";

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

    // The Open Editor Cuts Its Clip, It Holds The File
    public (string Path, Func<TrimRange, CropBox?, Task<bool>> Cut)? Editor { get; set; }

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

    public async Task RunAsync(ExportRequest request, bool saveCut = false)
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
        var outcome = new ExportOutcome(request, null, null);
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
                outcome = outcome with
                {
                    File = await MakeAsync(request, new Phased(progress, MakePhase), token),
                };
            }

            if (saveCut)
            {
                Progress = new(request.Crop is null ? CutPhase : CropPhase, 1);
                Progressed?.Invoke();
                outcome = await CutAsync(outcome);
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
            s_logger.Warn("Failed To Export: Reason=Stopped Answering");
            outcome = outcome with { Problem = "The copy stopped answering, nothing was kept" };
        }
        catch (Exception exception)
        {
            // Whatever Else Ends It Clears The Chip And Says Why
            s_logger.Warn($"Failed To Export: Error={exception.GetType().Name}");
            outcome = outcome with { Problem = "The copy could not run, reinstall LetsClip" };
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
            // Remembered With Its Clip, The One Before It Recycled
            var name = Path.GetFileName(exported);
            ClipLibrary.UpdateMetadata(request.SourcePath, stored =>
            {
                if (stored.Export != name)
                {
                    ClipLibrary.RecycleExport(request.SourcePath, stored.Export, "Replaced Copy");
                }

                return stored with
                {
                    Export = name,
                };
            });
        }

        // Uploaded Selections Read Done Until They Change
        if (outcome.SentLimit is not null && request.Done is { } sent)
        {
            ClipLibrary.UpdateMetadata(request.SourcePath, stored =>
                stored with
                {
                    Uploaded = sent,
                }
            );
        }

        // One Cloud Copy Per Clip, A Newer One Replaces It
        if (outcome.Link is { } link && request.Cloud is { } uploaded)
        {
            string? replaced = null;
            ClipLibrary.UpdateMetadata(request.SourcePath, metadata =>
            {
                replaced = metadata.CloudLink;
                return metadata with { CloudLink = link, CloudBehind = false };
            });
            if (replaced is not null)
            {
                _ = CloudUpload.RemoveAsync(uploaded.Token, replaced);
            }
        }

        Changed?.Invoke();
        Finished?.Invoke(outcome);
    }

    public string? Cloud(string path, double seconds, string token)
    {
        // The Clip As Saved, Its Link Copied Once There
        if (!CloudUpload.Fits(seconds))
        {
            return CloudUpload.TooLong;
        }

        // One Copy Per Clip, Only A Changed Clip Uploads Again
        if (ClipLibrary.MetadataOf(path) is { CloudLink: not null, CloudBehind: false })
        {
            return CloudUpload.AlreadyThere;
        }

        _ = RunAsync(
            new ExportRequest(
                path,
                TrimRange.Whole(seconds),
                null,
                0,
                0,
                "",
                Cloud: new CloudSend(token)
            )
        );
        return null;
    }

    public string? Discord(ExportChoice choice, UserSettings settings)
    {
        // The Connected Channel Gets It As It Is Or Fitted
        if (settings.DiscordWebhook is not { } webhook)
        {
            return null;
        }

        var send = ClipExporter.ToChannel(
            choice,
            webhook,
            ClipLibrary.MetadataOf(choice.Clip.Path)?.Title,
            settings.DiscordLimit,
            settings.DiscordRefused
        );
        if (send.Request is { } request)
        {
            _ = RunAsync(request with { Done = ClipExporter.KeyOf(choice, webhook) });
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
        var plain = request with { Send = null, Done = null, Cloud = null };
        var source = File.GetLastWriteTimeUtc(request.SourcePath);
        // Its Sound Picks Are A List, Compared Item By Item
        if (
            _made is { } made
            && made.Request with { Balance = null } == plain with { Balance = null }
            && (made.Request.Balance ?? []).SequenceEqual(plain.Balance ?? [])
            && made.Source == source
            && File.Exists(made.File)
        )
        {
            return made.File;
        }

        var file = await Task.Run(
            () =>
            {
                // The One Before Goes First, So This Takes Its Name
                ClipLibrary.RecycleExport(
                    request.SourcePath,
                    ClipLibrary.MetadataOf(request.SourcePath)?.Export,
                    "Replaced Copy"
                );
                return ClipExporter.ExportAsync(request, progress, token);
            },
            token
        );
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
        var outcome = new ExportOutcome(request, null, null);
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

            // Set Directly, A Report Never Moves The Bar Back
            Progress = new(SendPhase, 0);
            _phaseStarted = Stopwatch.GetTimestamp();
            Progressed?.Invoke();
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
                s_logger.Warn(
                    $"Failed To Send A Clip To Discord: Answer={answer}, Limit={send.Limit:0.#} MB"
                );
                return outcome with
                {
                    File = file,
                    Problem = ProblemOf(answer),
                    RefusedLimit = refused,
                };
            }

            // Made For This Upload Alone, The Smaller Takes Over
            s_logger.Info(
                $"Began A Smaller Upload: Refused={Formatter.FormatSize((long)(send.Limit * 1_000_000))}"
            );
            if (file is not null)
            {
                await FFmpeg.DeleteOutputAsync(file);
            }

            attempt = smaller;
        }

        return outcome;
    }

    private static async Task<ExportOutcome> CloudAsync(
        ExportRequest request,
        CloudSend cloud,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // The Clip's Own File, Its Page Named Like Its Card
        progress.Report(new(CloudPhase, 0));
        var path = request.SourcePath;
        var metadata = ClipLibrary.MetadataOf(path);

        // The Timeline's Pictures Go Along, Made Now If Never Opened
        var making = ClipLibrary.PosterAsync(path, request.Range.Length);
        try
        {
            await Task.WhenAll(
                making,
                ClipLibrary.EnsureStripAsync(path, request.Range.Length, token),
                ClipLibrary.EnsureWaveAsync(path, request.Range.Length, token)
            );
            var page = new CloudPage(
                ClipLibrary.TitleOf(path, metadata),
                await making,
                metadata?.Width ?? 0,
                metadata?.Height ?? 0,
                ClipLibrary.RecordedAtOf(path, metadata, path)
            );
            var (link, problem) = await Task.Run(
                () =>
                    CloudUpload.UploadAsync(
                        cloud.Token,
                        path,
                        page,
                        ClipLibrary.SharedPicturesOf(path),
                        fraction => progress.Report(new(CloudPhase, fraction)),
                        token
                    ),
                token
            );
            return new ExportOutcome(request, null, problem, Link: link);
        }
        finally
        {
            if (await making is { } poster)
            {
                ClipLibrary.TryDelete(poster);
            }
        }
    }

    private static Task<PostAnswer> PostWithRetriesAsync(
        DiscordSend send,
        string file,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // A Final Post Retries Passing Trouble Thrice, A Trial Never
        return RetriedAsync(
            () =>
                DiscordPost.PostAsync(
                    send.Webhook,
                    file,
                    send.Message,
                    fraction => progress.Report(new(SendPhase, fraction)),
                    token
                ),
            send.Trial ? 1 : PostAttempts,
            token
        );
    }

    public static Task<PostAnswer> SendLinkAsync(string webhook, string link, string clip)
    {
        // The Cloud Link As A Message, Retried Like Uploads
        return RetriedAsync(
            () => DiscordPost.PostLinkAsync(webhook, link, clip, CancellationToken.None),
            PostAttempts,
            CancellationToken.None
        );
    }

    private static async Task<PostAnswer> RetriedAsync(
        Func<Task<(PostAnswer Answer, TimeSpan? Wait)>> post,
        int attempts,
        CancellationToken token
    )
    {
        // Passing Trouble Waits As Discord Asks, Else Longer Each Time
        for (var attempt = 1; ; attempt++)
        {
            var (answer, wait) = await Task.Run(post, token);
            if (answer != PostAnswer.Busy || attempt >= attempts)
            {
                return answer;
            }

            await Task.Delay(wait ?? TimeSpan.FromSeconds(2 * attempt), token);
        }
    }

    public static string ProblemOf(PostAnswer answer)
    {
        // What A Person Reads When Discord Said No
        return answer switch
        {
            PostAnswer.Busy => "Discord could not be reached, try again",
            PostAnswer.Gone => "The Discord link stopped working, connect it again in Settings",
            _ => "Discord did not take the clip",
        };
    }

    private sealed class Phased(IProgress<ExportProgress> inner, string phase)
        : IProgress<ExportProgress>
    {
        public void Report(ExportProgress value)
        {
            // A Job's Own Words, Never An Encoder's Or A Try's
            inner.Report(value with { Phase = phase });
        }
    }

    private async Task<ExportOutcome> CutAsync(ExportOutcome outcome)
    {
        var request = outcome.Request;

        // The Open Editor Releases The File And Reports Itself
        if (Editor is { } editor && editor.Path == request.SourcePath)
        {
            await editor.Cut(request.Range, request.Crop);
            return outcome;
        }

        try
        {
            await Task.Run(() =>
                ClipLibrary.CutAsync(
                    request.SourcePath,
                    request.Range,
                    request.Crop,
                    null,
                    CancellationToken.None
                )
            );
            return outcome;
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or TimeoutException
                        or Win32Exception
                        or ExportException
            )
        {
            s_logger.Warn(
                $"Failed To Cut A Clip: Clip={Path.GetFileName(request.SourcePath)}, Error={exception.GetType().Name}"
            );
            return outcome with { Problem = CutProblem };
        }
    }
}
