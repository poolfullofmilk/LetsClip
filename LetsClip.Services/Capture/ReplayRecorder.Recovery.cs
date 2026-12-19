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

        var standby = new CaptureSession(options, encoder, current.Size.Width, current.Size.Height);
        try
        {
            await standby.LaunchAsync();
            await CaptureSession.WaitAtMostAsync(
                Task.WhenAny(standby.Ended, current.Ended),
                TimeSpan.FromSeconds(options.Seconds + CaptureSession.SegmentSeconds)
            );
            if (
                !standby.HasEnded
                && !current.HasEnded
                && standby.Video!.SinceLastSegment < s_stallTimeout
                && await SwapAsync(current, standby)
            )
            {
                return true;
            }
        }
        catch (Exception exception) when (IsStartFailure(exception))
        {
            s_logger.Info(
                $"Failed To Try A Better Encoder: Encoder={encoder.Name}, Error={exception.GetType().Name}"
            );
        }

        standby.Shutdown();
        return false;
    }

    private async Task<bool> SwapAsync(CaptureSession current, CaptureSession standby)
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

                if (_manual?.Session == current)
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

            await Task.Run(() => current.Shutdown());
            s_logger.Info(
                $"Moved Recording: From={current.Encoder.Name}, To={standby.Encoder.Name}, Reason=Better Encoder, Ran={RanFor(current)}"
            );
            return true;
        }
        finally
        {
            _transition.Release();
        }
    }
}
