using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Media;

namespace LetsClip.Services.Capture;

public sealed partial class ReplayRecorder
{
    private const double ClockTurnSeconds = (1L << 33) / 90_000.0;
    private const double ClockTurnMargin = 60;

    private const double ShortReplaySeconds = 10;

    public async Task<SaveOutcome> SaveAsync(
        Func<CaptureOptions, int?> monitorOf,
        string? gameInFront,
        bool byVoice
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
                                gameInFront,
                                byVoice: byVoice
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
                            gameInFront,
                            byVoice: byVoice
                        ),
                    pressed,
                    "Replay"
                );

                if (saved.Clip is not null)
                {
                    Cover(session, end);
                }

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
            _interrupted = null;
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
            _interrupted = null;
            _saves++;
            var session = manual.Session;
            end = session.HasEnded ? session.NewestEnd : session.MediaNow();
        }

        var stopped = Stopwatch.GetTimestamp();
        var keeps = false;
        try
        {
            RefreshSaving();
            StatusChanged?.Invoke();
            SaveStarted?.Invoke();
            var outcome = await SaveSafelyAsync(SaveAsync, stopped, "Recording");
            if (outcome.Clip is not null && end - manual.From >= manual.Session.Options.Seconds)
            {
                Cover(manual.Session, end);
            }

            lock (_gate)
            {
                keeps &= _manual is null;
                if (keeps)
                {
                    _manual = manual with { HasFailed = true };
                }
            }

            return outcome with
            {
                IsKept = keeps,
            };
        }
        finally
        {
            if (!keeps)
            {
                manual.Session.Unpin(manual.From);
            }

            EndSave();
            StatusChanged?.Invoke();
        }

        async Task<ClipInfo> SaveAsync()
        {
            try
            {
                return await SaveFromAsync(
                    manual.Session,
                    end,
                    manual.StartedAt,
                    manual.Monitor,
                    null,
                    manual.From
                );
            }
            catch (Exception exception) when (exception is not InvalidDataException)
            {
                keeps = true;
                throw;
            }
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
            var message = SaveErrorOf(exception);
            s_logger.Warn(
                $"Failed To Save A Clip: Kind={kind}, Error={exception.GetType().Name}, Shown={message}"
            );
            return new SaveOutcome(null, message);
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
        if (session.NewestEnd <= CaptureSession.LeadSeconds || session.IsCovered)
        {
            session.Discard();
            return;
        }

        var held = session.HeldAt(session.NewestEnd);
        var kept = new KeptReplay(session);
        KeptReplay? replaced;
        lock (_gate)
        {
            if (
                held < ShortReplaySeconds
                && _kept is { IsFresh: true } longer
                && longer.Session.HeldAt(longer.Session.NewestEnd) > held
            )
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
        s_logger.Info($"Kept The Ended Session's Replay: Length={Formatter.FormatDuration(held)}");
        StatusChanged?.Invoke();
    }

    private void Cover(CaptureSession session, double end)
    {
        session.CoveredUntil = end;
        KeptReplay? kept;
        lock (_gate)
        {
            kept = _kept;
        }

        if (kept?.Session == session && session.IsCovered)
        {
            Forget(kept);
        }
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
        ManualRecording? manual;
        lock (_gate)
        {
            manual = _manual;
        }

        if (manual?.Session != session)
        {
            return;
        }

        var saving = EndRecordingAsync();
        if (!manual.HasFailed)
        {
            lock (_gate)
            {
                _interrupted = new Interruption(session.Source, manual.Monitor, saving);
            }
        }
    }

    private async Task GoOnAsync(CaptureSession session)
    {
        Interruption? interrupted;
        lock (_gate)
        {
            interrupted = _interrupted;
        }

        if (interrupted is not { IsFresh: true } || interrupted.Source != session.Source)
        {
            return;
        }

        var began = DateTimeOffset.Now - Stopwatch.GetElapsedTime(session.OriginTimestamp);
        session.Pin(CaptureSession.LeadSeconds);
        await interrupted.Saving;
        bool goesOn;
        lock (_gate)
        {
            goesOn = _manual is null && _interrupted == interrupted && _session == session;
            if (goesOn)
            {
                _interrupted = null;
                _manual = new ManualRecording(
                    session,
                    CaptureSession.LeadSeconds,
                    began,
                    interrupted.Monitor
                );
            }
        }

        if (!goesOn)
        {
            session.Unpin(CaptureSession.LeadSeconds);
            return;
        }

        s_logger.Info("Went On Recording Until Stopped");
        RecordingWentOn?.Invoke();
        StatusChanged?.Invoke();
    }

    public async Task EndRecordingAsync(string? reason = null)
    {
        var outcome = await StopRecordingAsync();
        if (outcome.Error is not null)
        {
            RecordingNotSaved?.Invoke(outcome);
        }
        else if (outcome.Clip is { } clip)
        {
            RecordingEnded?.Invoke(clip, reason);
        }
    }

    private bool RecordingNeedsStop(CaptureSession session)
    {
        ManualRecording? manual;
        lock (_gate)
        {
            manual = _manual;
        }

        if (
            manual?.Session != session
            || manual.HasFailed
            || (
                ClipSaver.FreeBytes(_library.Folder)
                ?? ClipSaver.FreeBytes(AppInfo.DefaultClipsDirectory)
            )
                is not { } free
        )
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
        int? Monitor,
        bool HasFailed = false
    );

    private sealed record Interruption(string Source, int? Monitor, Task Saving)
    {
        private readonly long _ended = Stopwatch.GetTimestamp();

        public bool IsFresh => Stopwatch.GetElapsedTime(_ended) < s_goOnLimit;
    }

    private async Task<ClipInfo> SaveFromAsync(
        CaptureSession session,
        double end,
        DateTimeOffset recordedAt,
        int? monitor,
        string? gameInFront,
        double? since = null,
        bool byVoice = false
    )
    {
        var from = since ?? end - session.Options.Seconds;
        var limit = s_saveTimeout + TimeSpan.FromSeconds(Math.Max(0, end - session.MediaNow()));
        var waited = Stopwatch.StartNew();
        bool StillGrows()
        {
            return !session.HasFinished && !session.WaitsForWindow && waited.Elapsed < limit;
        }

        while (StillGrows() && session.NewestEnd <= Math.Max(from, 0))
        {
            await Waiting.AtMostAsync(session.SegmentAdded, s_segmentWait);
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

        double ShiftOf(Segment oldest)
        {
            return (
                    Math.Floor((oldest.Start + ClockTurnMargin) / ClockTurnSeconds)
                    * ClockTurnSeconds
                ) - start;
        }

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

                await Waiting.AtMostAsync(added, s_segmentWait);
            }
        }

        return await ClipSaver.SaveAsync(
            new SavedSpan(
                ReadAsync(pictures),
                audio.Count > 0 ? ReadAsync(session.Audio!.Segments) : null,
                audio.Count > 0 ? session.Options.Stems : [],
                session.Options.FrameRate,
                ShiftOf(first),
                audio.Count > 0 ? ShiftOf(audio[0]) : 0,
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
                Monitor: monitor,
                SavedByVoice: byVoice
            ),
            _library
        );
    }

    private const string RecorderFailed = "The recorder could not start this time";

    private static string SaveErrorOf(Exception exception)
    {
        return ClipSaver.ProblemOf(exception)
            ?? exception switch
            {
                TimeoutException => "Saving took too long this time",
                Win32Exception => RecorderFailed,
                InvalidDataException => exception.Message,
                _ => "The clip could not be written",
            };
    }

    private static string StartErrorOf(Exception exception)
    {
        return exception switch
        {
            CaptureBlockedException or WindowRefusedException => exception.Message,
            Win32Exception => RecorderFailed,
            IOException or UnauthorizedAccessException =>
                $"{AppInfo.DisplayName} cannot write to its own folder",
            TimeoutException => "Recording did not start in time",
            _ => "Recording could not start",
        };
    }
}
