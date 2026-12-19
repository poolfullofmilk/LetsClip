using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;

namespace LetsClip.Services.Capture;

public sealed partial class ReplayRecorder
{
    public async Task<SaveOutcome> SaveAsync(
        Func<CaptureOptions, int?> monitorOf,
        string? gameInFront
    )
    {
        CaptureSession? session;
        KeptReplay? kept;
        var end = 0.0;
        var pinned = 0.0;
        var recordedAt = DateTimeOffset.Now;
        var pressed = Stopwatch.GetTimestamp();
        lock (_gate)
        {
            session = Status.State == CaptureState.Recording ? _session : null;
            kept = KeptToSave(session);
            if (session is null && kept is null)
            {
                s_logger.Info(
                    $"Saved Nothing For A Press: Reason=Nothing Recording, State={Status.State}"
                );
                return new SaveOutcome(null, "Nothing is being recorded right now");
            }

            if (_saves > 0)
            {
                s_logger.Info("Ignored A Press: Reason=Save Running");
                return new SaveOutcome(null, null);
            }

            _saves++;
            if (session is not null)
            {
                end = session.MediaNow() + AfterPressSeconds;
                pinned = end - session.Options.Seconds - (CaptureSession.SegmentSeconds * 2);
                session.Pin(pinned);
            }

            kept?.Session.Pin(0);
        }

        try
        {
            RefreshSaving();
            SaveStarted?.Invoke();
            List<SaveOutcome> outcomes = [];
            if (kept is not null)
            {
                outcomes.Add(
                    await SaveSafelyAsync(
                        () =>
                            SaveFromAsync(
                                kept.Session,
                                kept.Session.NewestEnd,
                                kept.EndedAt,
                                monitorOf(kept.Session.Options),
                                gameInFront
                            ),
                        pressed,
                        "Kept Replay"
                    )
                );

                if (outcomes[0].Error is null)
                {
                    Forget(kept);
                }
            }

            if (session is not null)
            {
                var saved = await SaveSafelyAsync(
                    () =>
                        SaveFromAsync(
                            session,
                            end,
                            recordedAt,
                            monitorOf(session.Options),
                            gameInFront
                        ),
                    pressed,
                    "Replay"
                );

                if (saved.Clip is not null || kept is null || !session.WaitsForWindow)
                {
                    outcomes.Add(saved);
                }
            }

            return outcomes.FirstOrDefault(outcome => outcome.Error is not null) ?? outcomes[^1];
        }
        finally
        {
            session?.Unpin(pinned);
            kept?.Session.Unpin(0);
            EndSave();
        }
    }

    public bool StartRecording(int? monitor)
    {
        lock (_gate)
        {
            if (
                _session is not { } session
                || Status.State != CaptureState.Recording
                || _manual is not null
            )
            {
                return false;
            }

            var from = session.MediaNow();
            session.Pin(from);
            _manual = new ManualRecording(session, from, DateTimeOffset.Now, monitor);
        }

        s_logger.Info("Started Recording Until Stopped");
        StatusChanged?.Invoke();
        return true;
    }

    public async Task<SaveOutcome> StopRecordingAsync()
    {
        ManualRecording? manual;
        double end;
        lock (_gate)
        {
            manual = _manual;
            if (manual is null)
            {
                return new SaveOutcome(null, null);
            }

            _manual = null;
            _saves++;
            var session = manual.Session;
            end = session.HasEnded ? session.NewestEnd : session.MediaNow();
        }

        var stopped = Stopwatch.GetTimestamp();
        try
        {
            RefreshSaving();
            StatusChanged?.Invoke();
            SaveStarted?.Invoke();
            return await SaveSafelyAsync(
                () =>
                    SaveFromAsync(
                        manual.Session,
                        end,
                        manual.StartedAt,
                        manual.Monitor,
                        null,
                        manual.From
                    ),
                stopped,
                "Recording"
            );
        }
        finally
        {
            manual.Session.Unpin(manual.From);
            EndSave();
            StatusChanged?.Invoke();
        }
    }

    private void EndSave()
    {
        lock (_gate)
        {
            _saves--;
        }

        RefreshSaving();
    }

    private async Task<SaveOutcome> SaveSafelyAsync(
        Func<Task<ClipInfo>> save,
        long started,
        string kind
    )
    {
        ClipInfo clip;
        try
        {
            clip = await save();
        }
        catch (Exception exception)
        {
            s_logger.Warn(
                $"Failed To Save A Clip: Kind={kind}, Error={exception.GetType().Name}, Detail={exception.Message}"
            );
            return new SaveOutcome(null, SaveErrorOf(exception));
        }

        s_logger.Info(
            $"Saved A Clip: Clip={Path.GetFileName(clip.Path)}, Kind={kind}, Length={Formatter.FormatDuration(clip.Duration)}, Size={Formatter.FormatSize(clip.SizeBytes)}, Took={Stopwatch.GetElapsedTime(started).TotalSeconds:0.0} s"
        );
        ClipSaved?.Invoke(clip);
        return new SaveOutcome(clip, null);
    }

    private void RefreshSaving()
    {
        SetStatus(status => status with { IsSaving = _saves > 0 });
    }

    private void Keep(CaptureSession session)
    {
        if (session.NewestEnd <= CaptureSession.LeadSeconds)
        {
            session.Discard();
            return;
        }

        var kept = new KeptReplay(session);
        KeptReplay? replaced;
        lock (_gate)
        {
            if (_kept is { IsFresh: true } longer && HeldBy(longer.Session) > HeldBy(session))
            {
                replaced = kept;
            }
            else
            {
                replaced = _kept;
                _kept = kept;
            }
        }

        replaced?.Session.Discard();
        if (replaced == kept)
        {
            s_logger.Info("Let Go Of The Ended Session's Replay: Reason=Kept One Holds More");
            return;
        }

        _ = Task.Run(() => ForgetLaterAsync(kept));
        s_logger.Info(
            $"Kept The Ended Session's Replay: Length={Formatter.FormatDuration(HeldBy(session))}"
        );
        StatusChanged?.Invoke();
    }

    private static double HeldBy(CaptureSession session)
    {
        return Math.Min(session.NewestEnd, session.Options.Seconds);
    }

    private KeptReplay? KeptToSave(CaptureSession? session)
    {
        return
            _kept is { IsFresh: true } fresh
            && (session is null || session.HeldAt(session.MediaNow()) < session.Options.Seconds)
            ? fresh
            : null;
    }

    private async Task ForgetLaterAsync(KeptReplay kept)
    {
        await Task.Delay(TimeSpan.FromSeconds(kept.Session.Options.Seconds + PressWaitSeconds));
        Forget(kept);
    }

    public void DiscardKeptReplay()
    {
        Forget(null);
    }

    private void Forget(KeptReplay? only)
    {
        KeptReplay? kept;
        lock (_gate)
        {
            kept = _kept;
            if (kept is null || (only is not null && kept != only))
            {
                return;
            }

            _kept = null;
        }

        kept.Session.Discard();
        StatusChanged?.Invoke();
    }

    private sealed class KeptReplay(CaptureSession session)
    {
        private readonly long _ended = Stopwatch.GetTimestamp();

        public CaptureSession Session { get; } = session;

        public DateTimeOffset EndedAt { get; } = DateTimeOffset.Now;

        public bool IsFresh =>
            Stopwatch.GetElapsedTime(_ended).TotalSeconds
            < Session.Options.Seconds + PressWaitSeconds;
    }

    private void FinishRecordingOf(CaptureSession session)
    {
        bool ends;
        lock (_gate)
        {
            ends = _manual?.Session == session;
        }

        if (ends)
        {
            _ = EndRecordingAsync();
        }
    }

    private async Task EndRecordingAsync()
    {
        var outcome = await StopRecordingAsync();
        if (outcome.Error is { } error)
        {
            RecordingNotSaved?.Invoke(error);
        }
        else if (outcome.Clip is { } clip)
        {
            RecordingEnded?.Invoke(clip);
        }
    }

    private bool RecordingNeedsStop(CaptureSession session)
    {
        ManualRecording? manual;
        lock (_gate)
        {
            manual = _manual;
        }

        if (manual?.Session != session || ClipSaver.FreeBytes(_library.Folder) is not { } free)
        {
            return false;
        }

        var now = session.MediaNow();
        var recorded =
            (session.Video?.Segments.Covering(manual.From, now).Sum(segment => segment.Bytes) ?? 0)
            + (
                session.Audio?.Segments.Covering(manual.From, now).Sum(segment => segment.Bytes)
                ?? 0
            );
        if (free >= recorded + StopFreeBytes)
        {
            return false;
        }

        s_logger.Warn("Stopped Recording Until Stopped: Reason=Drive Nearly Full");
        return true;
    }

    private sealed record ManualRecording(
        CaptureSession Session,
        double From,
        DateTimeOffset StartedAt,
        int? Monitor
    );

    private async Task<ClipInfo> SaveFromAsync(
        CaptureSession session,
        double end,
        DateTimeOffset recordedAt,
        int? monitor,
        string? gameInFront,
        double? since = null
    )
    {
        var from = since ?? end - session.Options.Seconds;
        var limit = s_saveTimeout + TimeSpan.FromSeconds(Math.Max(0, end - session.MediaNow()));
        var waited = Stopwatch.StartNew();
        bool StillGrows()
        {
            return !session.HasEnded && !session.WaitsForWindow && waited.Elapsed < limit;
        }

        while (StillGrows() && session.NewestEnd <= Math.Max(from, 0))
        {
            await CaptureSession.WaitAtMostAsync(session.SegmentAdded, s_segmentWait);
        }

        if (
            session.Video?.Segments is not { } pictures
            || pictures.Covering(from, end) is not [var first, ..] video
        )
        {
            throw new InvalidDataException("Nothing recorded yet");
        }

        var audio = session.Audio?.Segments.Covering(from, end) ?? [];
        var history = Math.Max(first.Start, audio.Count > 0 ? audio[0].Start : 0);
        var wanted = Math.Max(from, CaptureSession.LeadSeconds);
        var start = history - wanted > CaptureSession.SegmentSeconds ? history : wanted;

        async IAsyncEnumerable<Segment> ReadAsync(
            SegmentCache segments,
            [EnumeratorCancellation] CancellationToken token = default
        )
        {
            var read = double.NegativeInfinity;
            while (!token.IsCancellationRequested)
            {
                var added = session.SegmentAdded;
                var isLast = !StillGrows() || segments.NewestEnd >= end;
                foreach (var segment in segments.Covering(from, end))
                {
                    if (segment.Start > read)
                    {
                        read = segment.Start;
                        yield return segment;
                    }
                }

                if (isLast)
                {
                    yield break;
                }

                await CaptureSession.WaitAtMostAsync(added, s_segmentWait);
            }
        }

        return await ClipSaver.SaveAsync(
            new SavedSpan(
                ReadAsync(pictures),
                audio.Count > 0 ? ReadAsync(session.Audio!.Segments) : null,
                audio.Count > 0 ? session.Options.Stems : [],
                session.Options.FrameRate,
                start,
                () => (StillGrows() ? end : Math.Min(end, session.NewestEnd)) - start,
                video.Concat(audio).Sum(segment => segment.Bytes),
                first.End < start
            ),
            new ClipMetadata(
                recordedAt,
                0,
                null,
                null,
                0,
                default,
                session.Options.FrameRate,
                null,
                session.Options.GameName ?? gameInFront,
                session.Size.Width,
                session.Size.Height,
                Monitor: monitor
            ),
            _library
        );
    }

    private const string RecorderBroken = "Reinstall LetsClip because the recorder could not start";

    private static string SaveErrorOf(Exception exception)
    {
        return exception switch
        {
            _ when ClipSaver.IsDiskFull(exception) => ClipExporter.FullMessage,
            UnauthorizedAccessException => "Cannot write to the clips folder",
            DirectoryNotFoundException => "The clips folder is not available",
            TimeoutException => "Saving took too long this time",
            Win32Exception => RecorderBroken,
            InvalidDataException => exception.Message,
            _ => "The clip could not be written",
        };
    }

    private static string StartErrorOf(Exception exception)
    {
        return exception switch
        {
            CaptureBlockedException or WindowRefusedException => exception.Message,
            Win32Exception => RecorderBroken,
            IOException or UnauthorizedAccessException => "LetsClip cannot write to its own folder",
            TimeoutException => "Recording did not start in time",
            _ => "Recording could not start",
        };
    }

    private static bool IsStartFailure(Exception exception)
    {
        return exception
            is TimeoutException
                or IOException
                or UnauthorizedAccessException
                or Win32Exception
                or InvalidOperationException
                or COMException
                or NotSupportedException;
    }
}
