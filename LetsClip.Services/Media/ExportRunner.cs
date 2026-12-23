using System.ComponentModel;
using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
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

    private const string MakePhase = "Making the Copy";

    private const string CopyTooLong = "The copy took too long this time";
    private const string SendingTooLong = "Sending took too long this time";

    private const int PostAttempts = 3;

    private const double SoundMegabytes = 0.5;

    private const double OpusLead = 0.01;

    private static readonly TimeSpan s_longestWait = TimeSpan.FromSeconds(30);

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private CancellationTokenSource? _cancel;

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly List<ExportRequest> _waiting = [];

    private (ExportRequest Request, DateTime Source, string File)? _made;

    public event Action? Changed;

    public event Action? Progressed;

    public event Action<ExportOutcome>? Finished;

    public ExportRequest? Running { get; private set; }

    public ExportProgress Progress { get; private set; } = new(MakePhase, 0);

    private long _phaseStarted = Stopwatch.GetTimestamp();

    public string? LeftText => LeftAfter(_phaseStarted, Progress.Fraction);

    public static string? LeftAfter(long started, double fraction)
    {
        var elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
        return elapsed < 3 || fraction < 0.02 || fraction >= 1
            ? null
            : $"About {Formatter.FormatDuration(ClipExporter.Rounded(elapsed * (1 - fraction) / fraction))} Left";
    }

    public IReadOnlyList<ExportRequest> Waiting => _waiting;

    public bool IsBusy => Running is not null || _waiting.Count > 0;

    public Func<string, bool> IsConnected { get; set; } = _ => true;

    public bool IsExporting(string? path)
    {
        return RequestOf(path) is not null;
    }

    public ExportRequest? RequestOf(string? path)
    {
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
        if (IsExporting(request.SourcePath))
        {
            return;
        }

        _waiting.Add(request);
        Changed?.Invoke();
        await _turn.WaitAsync();

        if (!_waiting.Remove(request))
        {
            _turn.Release();
            return;
        }

        Running = request;
        Progress = new(
            request.Cloud is not null ? CloudPhase
                : request.Send is null ? MakePhase
                : request.Limit is null ? SendPhase
                : FitPhase,
            0
        );
        _phaseStarted = Stopwatch.GetTimestamp();
        _cancel = new CancellationTokenSource();
        Changed?.Invoke();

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
            if (await Task.Run(() => ClipLibrary.IsHeld(request.SourcePath)))
            {
                throw new ExportException(ClipExporter.InUseMessage);
            }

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
        catch (OperationCanceledException) { }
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
            s_logger.Warn("Failed To Export: Reason=Clip Gone");
            outcome = outcome with { Problem = ClipExporter.GoneMessage };
        }
        catch (Exception exception)
        {
            s_logger.Warn(
                $"Failed To Export: Error={exception.GetType().Name}, Reason={exception.Message}"
            );
            outcome = outcome with
            {
                Problem =
                    !FFmpeg.IsAvailable ? FFmpeg.MissingMessage
                    : request.Cloud is not null ? "The clip could not be uploaded this time"
                    : request.Send is not null ? "The clip could not be sent this time"
                    : "The copy could not be made this time",
            };
        }
        finally
        {
            _cancel.Dispose();
            _cancel = null;
            Running = null;
            _turn.Release();
        }

        var uploaded =
            outcome.SentLimit is not null ? request.Done
            : outcome is { LinkSent: true, Link: { } link } && request.Cloud?.Webhook is { } channel
                ? ClipExporter.LinkKeyOf(link, channel)
            : null;
        if (outcome.File is not null || uploaded is not null)
        {
            ClipLibrary.UpdateMetadata(request.SourcePath, stored =>
                stored with
                {
                    Export = Path.GetFileName(outcome.File) ?? stored.Export,
                    Uploaded = uploaded ?? stored.Uploaded,
                }
            );
        }

        if (_waiting.Count == 0)
        {
            Changed?.Invoke();
        }

        Finished?.Invoke(outcome);
    }

    public string? Cloud(string path, double seconds, UserSettings settings, string? webhook)
    {
        if (settings.CloudToken is not { } token)
        {
            return null;
        }

        if (!CloudUpload.Fits(seconds, settings))
        {
            return $"The cloud takes clips up to {CloudUpload.LimitUnder(seconds, settings)}";
        }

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
                "",
                Cloud: new CloudSend(token, webhook)
            )
        );
        return null;
    }

    public string? Discord(ExportChoice choice, UserSettings settings)
    {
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
        var plain = request with { Send = null, Done = null, Cloud = null };
        var source = File.GetLastWriteTimeUtc(request.SourcePath);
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
        catch (IOException) { }

        return made;
    }

    private async Task<ExportOutcome> SendAsync(
        ExportRequest request,
        IProgress<ExportProgress> progress,
        CancellationToken token
    )
    {
        var outcome = new ExportOutcome(request, null, null);
        var uploading = new Phased(progress, SendPhase);
        double? refused = null;
        var attempt = request;
        while (attempt.Send is { } send)
        {
            var making = attempt.Limit is null ? uploading : new Phased(progress, FitPhase);
            making.Report(0);
            var file = send.Itself ? null : await MakeAsync(attempt, making, token);

            Progress = new(SendPhase, 0);
            _phaseStarted = Stopwatch.GetTimestamp();
            Progressed?.Invoke();
            PostAnswer answer;
            try
            {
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
                await FFmpeg.DeleteOutputAsync(file);
                throw;
            }

            if (answer == PostAnswer.Sent)
            {
                return outcome with { File = file, SentLimit = send.Limit, RefusedLimit = refused };
            }

            if (answer == PostAnswer.TooBig)
            {
                refused = send.Limit;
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
        var path = request.SourcePath;
        var metadata = ClipLibrary.MetadataOf(path) ?? throw ClipExporter.Unread(path);
        var uploading = new Phased(progress, CloudPhase);
        var light = CloudUpload.PreviewBytesOf(path, request.Range.Length);
        var total = new FileInfo(path).Length + light;
        var (sent, made) = (0.0, 0.0);
        void Report() => uploading.Report(Math.Min(sent, made));
        Report();

        using var ending = CancellationTokenSource.CreateLinkedTokenSource(token);
        var previewing = PreviewAsync(
            path,
            light / 1e6,
            new Progress<double>(fraction =>
            {
                made = Math.Max(made, fraction);
                Report();
            }),
            ending.Token
        );
        var making = Task.Run(() => ClipLibrary.PosterAsync(path, request.Range.Length));
        try
        {
            var (link, problem) = await Task.Run(
                async () =>
                {
                    Task pictures = Task.WhenAll(
                        ClipLibrary.EnsureStripAsync(path, request.Range.Length, token),
                        ClipLibrary.EnsureWaveAsync(path, request.Range.Length, token)
                    );
                    var answer = await CloudUpload.UploadAsync(
                        cloud.Token,
                        path,
                        previewing,
                        making,
                        ClipLibrary.CloudPageOf(path, metadata),
                        bytes =>
                        {
                            sent = bytes / total;
                            Report();
                        },
                        stored => KeepLink(path, stored),
                        token
                    );
                    await Data.Helpers.Waiting.AtMostAsync(pictures, TimeSpan.FromSeconds(10));
                    return answer;
                },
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
                return uploaded;
            }
        }
        finally
        {
            if (await making is { } poster)
            {
                ClipLibrary.TryDelete(poster);
            }

            await ending.CancelAsync();
            await ((Task)previewing).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (previewing is { IsCompletedSuccessfully: true, Result: { } preview })
            {
                ClipLibrary.TryDelete(preview);
            }
        }
    }

    private static bool KeepLink(string path, string link)
    {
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

        if (replaced is not null)
        {
            CloudLeftovers.Leave(replaced);
        }

        return true;
    }

    private static async Task<string?> PreviewAsync(
        string path,
        double megabytes,
        IProgress<double> progress,
        CancellationToken token
    )
    {
        try
        {
            if (
                megabytes == 0
                || await Task.Run(
                    () => MediaProbe.ProbeAsync(path, token, withPackets: true),
                    token
                )
                    is not { } media
                || !media.HasVideo
            )
            {
                return null;
            }

            var fit = new ExportRequest(
                path,
                TrimRange.Whole(media.Duration),
                megabytes,
                0,
                AppInfo.ThumbnailsDirectory,
                PlaysAnywhere: true
            );
            var made = await Task.Run(() => ClipExporter.ExportAsync(fit, progress, token), token);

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
            s_logger.Warn($"Failed To Make A Cloud Preview: Error={exception.GetType().Name}");
            return null;
        }
        finally
        {
            progress.Report(1);
        }
    }

    public static Task<PostAnswer> SendLinkAsync(
        string webhook,
        string link,
        string clip,
        CancellationToken token = default
    )
    {
        return RetriedAsync(
            () => DiscordPost.PostLinkAsync(webhook, link, clip, token),
            PostAttempts,
            token
        );
    }

    public static async Task<(string? Sound, string? Problem)> AddSoundAsync(
        ExportRequest selection,
        string name,
        string bot,
        string server
    )
    {
        var range = selection.Range;
        var longest = range.Start + range.Gap + DiscordPost.SoundSeconds - OpusLead;
        var request = selection with
        {
            Range = range with { End = Math.Min(range.End, longest) },
            Limit = SoundMegabytes,
            ExportsFolder = AppInfo.ThumbnailsDirectory,
            Crop = null,
            Video = false,
        };
        string? file = null;
        try
        {
            file = await Task.Run(() =>
                ClipExporter.ExportAsync(request, new Progress<double>(), CancellationToken.None)
            );
            return await DiscordPost.AddSoundAsync(
                bot,
                server,
                name,
                await File.ReadAllBytesAsync(file)
            );
        }
        catch (Exception exception)
            when (exception is ExportException or TimeoutException or IOException or Win32Exception)
        {
            s_logger.Warn($"Failed To Make A Soundboard Sound: Error={exception.GetType().Name}");
            return (
                null,
                exception is ExportException ? exception.Message
                : !FFmpeg.IsAvailable ? FFmpeg.MissingMessage
                : "The sound could not be made this time"
            );
        }
        finally
        {
            if (file is not null)
            {
                await FFmpeg.DeleteOutputAsync(file);
            }
        }
    }

    private static async Task<PostAnswer> RetriedAsync(
        Func<Task<(PostAnswer Answer, TimeSpan? Wait)>> post,
        int attempts,
        CancellationToken token
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            var (answer, wait) = await Task.Run(post, token);
            if (answer != PostAnswer.Busy || attempt >= attempts || wait > s_longestWait)
            {
                return answer;
            }

            await Task.Delay(wait ?? TimeSpan.FromSeconds(2 * attempt), token);
        }
    }

    public static string ProblemOf(PostAnswer answer)
    {
        return answer switch
        {
            PostAnswer.Busy => DiscordPost.Unreachable,
            PostAnswer.Gone => "The Discord link stopped working so connect it again in Settings",
            _ => "Discord did not take the clip",
        };
    }

    private sealed class Phased(IProgress<ExportProgress> inner, string phase) : IProgress<double>
    {
        public void Report(double value)
        {
            inner.Report(new ExportProgress(phase, value));
        }
    }
}
