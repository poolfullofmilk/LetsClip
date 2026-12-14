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
    string? Link = null,
    bool LinkSent = false
);

public sealed class ExportRunner
{
    public const string CropPhase = "Saving the Crop";

    public const string SelectionPhase = "Saving the Clip";

    private const string SendPhase = "Sending to Discord";

    private const string FitPhase = "Fitting for Discord";

    private const string CloudPhase = "Uploading to Cloud";

    private const string PreviewPhase = "Making the Preview";

    private const string MakePhase = "Making the Copy";

    // A Stalled Run Says So In The Words Of What Was Pressed
    private const string CopyTooLong = "The copy took too long, try again";
    private const string SendingTooLong = "Sending took too long, try again";

    // Passing Trouble Is Posted Again, Up To This Many Times
    private const int PostAttempts = 3;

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

    public ExportProgress Progress { get; private set; } = new(MakePhase, 0);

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

    public IReadOnlyList<ExportRequest> Waiting => _waiting;

    // Running Or Waiting, The Page And Exit Wait For Both
    public bool IsBusy => Running is not null || _waiting.Count > 0;

    // Asked Before A Link Is Sent, A Channel Disconnected Since Is Skipped
    public Func<string, bool> IsConnected { get; set; } = _ => true;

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

    public async Task RunAsync(ExportRequest request)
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

        // Shown In Its Own Words From The Start
        Running = request;
        Progress = new(
            request.Cloud is not null ? CloudPhase
                : request.Send is null ? MakePhase
                : request is { Limit: null, Crop: null } ? SendPhase
                : FitPhase,
            0
        );
        _phaseStarted = Stopwatch.GetTimestamp();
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
            var sending = request.Send is not null || request.Cloud is not null;
            outcome = outcome with { Problem = sending ? SendingTooLong : CopyTooLong };
        }
        catch (FileNotFoundException)
        {
            // Renamed Or Deleted In Explorer While It Waited
            s_logger.Warn("Failed To Export: Reason=Clip Gone");
            outcome = outcome with { Problem = ClipExporter.GoneMessage };
        }
        catch (Exception exception)
        {
            // Whatever Else Ends It Clears The Chip And Says Why In Its Words
            s_logger.Warn(
                $"Failed To Export: Error={exception.GetType().Name}, Reason={exception.Message}"
            );
            outcome = outcome with
            {
                Problem =
                    !FFmpeg.IsAvailable ? "Part of LetsClip is missing, reinstall it"
                    : request.Cloud is not null ? "The clip could not be uploaded, try again"
                    : request.Send is not null ? "The clip could not be sent, try again"
                    : "The copy could not be made, try again",
            };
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
            // Remembered With Its Clip, The Last One Already In The Bin
            var name = Path.GetFileName(exported);
            ClipLibrary.UpdateMetadata(request.SourcePath, stored => stored with { Export = name });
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

        // Its Link Reads Sent Until It Or The Channel Changes
        if (outcome is { LinkSent: true, Link: { } link } && request.Cloud?.Webhook is { } channel)
        {
            ClipLibrary.UpdateMetadata(request.SourcePath, stored =>
                stored with
                {
                    Uploaded = ClipExporter.LinkKeyOf(link, channel),
                }
            );
        }

        Changed?.Invoke();
        Finished?.Invoke(outcome);
    }

    public string? Cloud(string path, double seconds, UserSettings settings, string? webhook)
    {
        // Its Link Is Copied, A Webhook Gets It Too
        if (settings.CloudToken is not { } token)
        {
            return null;
        }

        if (!CloudUpload.Fits(seconds, settings))
        {
            return $"The cloud takes clips up to {Formatter.FormatDuration(settings.CloudSeconds)}, change it in Settings";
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
                Cloud: new CloudSend(token, webhook)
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

    public void CancelSends(string webhook, bool running)
    {
        // Nothing Waiting Goes There, Nor The Running Send When Asked
        foreach (
            var send in _waiting
                .Append(running ? Running : null)
                .Where(request => request?.Send?.Webhook == webhook)
                .ToList()
        )
        {
            Cancel(send!.SourcePath);
        }
    }

    private async Task<string> MakeAsync(
        ExportRequest request,
        IProgress<double> progress,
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
            async () =>
                TakeOver(
                    request.SourcePath,
                    await ClipExporter.ExportAsync(request, progress, token)
                ),
            token
        );
        _made = (plain, source, file);
        return file;
    }

    private static string TakeOver(string clip, string made)
    {
        // The Last Copy Leaves Once This One Is Finished, Its Name Passing On
        var last = ClipLibrary.MetadataOf(clip)?.Export;
        if (last != Path.GetFileName(made))
        {
            ClipLibrary.RecycleExport(clip, last, "Replaced Copy");
        }

        var named = Path.Combine(
            Path.GetDirectoryName(made)!,
            Path.GetFileNameWithoutExtension(clip) + Path.GetExtension(made)
        );
        try
        {
            if (named != made && !File.Exists(named))
            {
                File.Move(made, named);
                return named;
            }
        }
        catch (IOException)
        {
            // Taken Meanwhile, It Keeps Its Number
        }

        return made;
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
                // A Final Post Retries Passing Trouble Thrice, A Trial Never
                var posted = file ?? attempt.SourcePath;
                answer = await RetriedAsync(
                    () =>
                        DiscordPost.PostAsync(
                            send.Webhook,
                            posted,
                            send.Message,
                            uploading.Report,
                            token
                        ),
                    send.Trial ? 1 : PostAttempts,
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

    private async Task<ExportOutcome> CloudAsync(
        ExportRequest request,
        CloudSend cloud,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        // The Clip's Own File, Its Page Named Like Its Card
        var path = request.SourcePath;
        var metadata = ClipLibrary.MetadataOf(path);
        var preview = await PreviewAsync(request, new Phased(progress, PreviewPhase), token);
        var uploading = new Phased(progress, CloudPhase);
        uploading.Report(0);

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
                ClipLibrary.RecordedAtOf(path, metadata, path),
                preview
            );
            var (link, problem) = await Task.Run(
                () =>
                    CloudUpload.UploadAsync(
                        cloud.Token,
                        path,
                        page,
                        ClipLibrary.SharedPicturesOf(path),
                        uploading.Report,
                        stored => KeepLink(path, stored),
                        token
                    ),
                token
            );
            var uploaded = new ExportOutcome(request, null, problem, Link: link);
            if (link is null || cloud.Webhook is not { } webhook || !IsConnected(webhook))
            {
                return uploaded;
            }

            try
            {
                var answer = await SendLinkAsync(webhook, link, Path.GetFileName(path), token);
                return answer == PostAnswer.Sent
                    ? uploaded with
                    {
                        LinkSent = true,
                    }
                    : uploaded with
                    {
                        Problem = ProblemOf(answer),
                    };
            }
            catch (OperationCanceledException)
            {
                // Cancelled After The Upload, The Cloud Keeps The Clip
                return uploaded;
            }
        }
        finally
        {
            if (await making is { } poster)
            {
                ClipLibrary.TryDelete(poster);
            }

            if (preview is not null)
            {
                ClipLibrary.TryDelete(preview);
            }
        }
    }

    private static bool KeepLink(string path, string link)
    {
        // Before Discord Hears Of It, So A Crash Loses Nothing
        string? replaced = null;
        ClipLibrary.UpdateMetadata(path, metadata =>
        {
            replaced = metadata.CloudLink;
            return metadata with { CloudLink = link, CloudBehind = false, CloudRenamed = false };
        });
        if (ClipLibrary.MetadataOf(path)?.CloudLink != link)
        {
            return false;
        }

        // One Cloud Copy Per Clip, A Sync Removes The Old
        if (replaced is not null)
        {
            CloudLeftovers.Leave(replaced);
        }

        return true;
    }

    private static async Task<string?> PreviewAsync(
        ExportRequest request,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        // Only Big Clips Need A Lighter Copy For Discord's Card
        var path = request.SourcePath;
        if (new FileInfo(path).Length <= CloudUpload.PreviewMegabytes * 1e6)
        {
            return null;
        }

        try
        {
            if (
                await Task.Run(() => MediaProbe.ProbeAsync(path, token), token) is not { } media
                || !media.HasVideo
            )
            {
                return null;
            }

            var fit = new ExportRequest(
                path,
                TrimRange.Whole(media.Duration),
                CloudUpload.PreviewMegabytes,
                ClipExporter.FrameRateOf(media, planned: true),
                0,
                AppInfo.ThumbnailsDirectory,
                PlaysAnywhere: true
            );
            var made = await Task.Run(() => ClipExporter.ExportAsync(fit, progress, token), token);

            // Named Like Leftovers, So A Crash Never Keeps It
            var preview = Path.Combine(
                AppInfo.ThumbnailsDirectory,
                $"preview-{Guid.NewGuid():N}.tmp.mp4"
            );
            File.Move(made, preview);
            return preview;
        }
        catch (Exception exception)
            when (exception is ExportException or IOException or TimeoutException or Win32Exception)
        {
            // The Link Works Without It, Its Card May Not
            s_logger.Warn($"Failed To Make A Cloud Preview: Error={exception.GetType().Name}");
            return null;
        }
    }

    public static Task<PostAnswer> SendLinkAsync(
        string webhook,
        string link,
        string clip,
        CancellationToken token = default
    )
    {
        // The Cloud Link As A Message, Retried Like Uploads
        return RetriedAsync(
            () => DiscordPost.PostLinkAsync(webhook, link, clip, token),
            PostAttempts,
            token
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

    private sealed class Phased(IProgress<ExportProgress> inner, string phase) : IProgress<double>
    {
        public void Report(double value)
        {
            // A Job's Own Words, Never An Encoder's Or A Try's
            inner.Report(new ExportProgress(phase, value));
        }
    }
}
