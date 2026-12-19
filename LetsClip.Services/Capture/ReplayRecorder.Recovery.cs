using LetsClip.Services.Media;

namespace LetsClip.Services.Capture;

public sealed partial class ReplayRecorder
{
    private static bool ConvertsOnGpu(CaptureOptions options, int width, int height)
    {
        var monitor = options.Monitor;
        return options.GameWindow != 0
            || (monitor.Rotation == 0 && width == monitor.Width && height == monitor.Height);
    }

    private async Task UpgradeAsync(CaptureSession current)
    {
        var better = VideoEncoders
            .CaptureCandidates(
                ConvertsOnGpu(current.Options, current.Size.Width, current.Size.Height),
                current.Options.Monitor.AdapterIndex
            )
            .TakeWhile(encoder => encoder != current.Encoder)
            .ToList();
        for (var attempt = 0; better.Count > 0; attempt++)
        {
            var wait = s_upgradeWaits[Math.Min(attempt, s_upgradeWaits.Length - 1)];

            await CaptureSession.WaitAtMostAsync(current.Ended, wait);

            foreach (var encoder in better)
            {
                if (current.Stopping || current.HasEnded || await TryMoveToAsync(current, encoder))
                {
                    return;
                }
            }
        }
    }

    private async Task<bool> TryMoveToAsync(CaptureSession current, VideoEncoder encoder)
    {
        var options = current.Options;
        if (
            RecordingSince is not null
            || !await VideoEncoders.WorksAsync(
                encoder,
                current.Size.Width,
                current.Size.Height,
                options.FrameRate,
                CancellationToken.None
            )
        )
        {
            return false;
        }

        return await TryStandbyAsync(
            current,
            encoder,
            async standby =>
            {
                await CaptureSession.WaitAtMostAsync(
                    Task.WhenAny(standby.Ended, current.Ended),
                    TimeSpan.FromSeconds(options.Seconds + CaptureSession.SegmentSeconds)
                );

                return !standby.HasEnded
                    && !current.HasEnded
                    && standby.Video!.SinceLastSegment < s_stallTimeout;
            },
            isUpgrade: true
        );
    }

    private async Task<bool> TryStandbyAsync(
        CaptureSession current,
        VideoEncoder encoder,
        Func<CaptureSession, Task<bool>> readyAsync,
        bool isUpgrade
    )
    {
        var standby = new CaptureSession(
            current.Options,
            encoder,
            current.Size.Width,
            current.Size.Height
        );
        try
        {
            await standby.LaunchAsync();
            if (await readyAsync(standby) && await SwapAsync(current, standby, isUpgrade))
            {
                return true;
            }
        }
        catch (Exception exception) when (IsStartFailure(exception))
        {
            s_logger.Info(
                $"{(isUpgrade ? "Failed To Try A Better Encoder" : "Failed To Probe The Window")}: Encoder={encoder.Name}, Error={exception.GetType().Name}"
            );
        }

        standby.Shutdown();
        return false;
    }

    private async Task<bool> SwapAsync(
        CaptureSession current,
        CaptureSession standby,
        bool isUpgrade
    )
    {
        await _transition.WaitAsync();
        try
        {
            await WaitForSavesAsync(TimeSpan.FromSeconds(5));
            lock (_gate)
            {
                if (_session != current)
                {
                    return false;
                }

                if (isUpgrade && _manual?.Session == current)
                {
                    s_logger.Info(
                        $"Kept The Encoder: Encoder={current.Encoder.Name}, Reason=Recording Until Stopped"
                    );
                    return false;
                }

                standby.Adjust(current.Options);
                _session = standby;
                Encoder = standby.Encoder;
            }

            _ = WatchEndAsync(standby);
            _ = Task.Run(() => UpgradeAsync(standby));
            UpdateStatus(standby, null);
            FinishRecordingOf(current);

            await Task.Run(() => current.Shutdown(keepReplay: !isUpgrade));
            if (!isUpgrade)
            {
                Keep(current);
            }

            s_logger.Info(
                $"Moved Recording: From={current.Encoder.Name}, To={standby.Encoder.Name}, Reason={(isUpgrade ? "Better Encoder" : "Hung Capture")}, Ran={RanFor(current)}"
            );
            return true;
        }
        finally
        {
            _transition.Release();
        }
    }

    private async Task ProbeWindowAsync(CaptureSession current)
    {
        var encoders = new[] { current.Encoder, VideoEncoders.Software }.Distinct();
        foreach (var encoder in encoders)
        {
            if (current.Stopping || current.HasEnded)
            {
                return;
            }

            var swapped = await TryStandbyAsync(
                current,
                encoder,
                async standby =>
                {
                    await CaptureSession.WaitAtMostAsync(
                        Task.WhenAny(standby.Video!.FirstSegment, current.Ended),
                        s_windowProbe
                    );

                    await Task.Delay(s_windowWait);
                    return standby.Video.FirstSegment.IsCompletedSuccessfully
                        && current.Video!.SinceLastSegment > s_stallTimeout;
                },
                isUpgrade: false
            );
            if (swapped)
            {
                return;
            }
        }

        _probeAfterSeconds = Math.Min(_probeAfterSeconds * 2, LongestProbeWaitSeconds);
        s_logger.Debug($"Kept The Capture Of A Still Window: NextProbe={_probeAfterSeconds} s");
    }
}
