using LetsClip.Data.Helpers;
using LetsClip.Services.Media;

namespace LetsClip.Services.Capture;

public sealed partial class ReplayRecorder
{
    private async Task UpgradeAsync(CaptureSession current)
    {
        var better = VideoEncoders
            .CaptureCandidates(current.Options.Monitor.AdapterIndex)
            .TakeWhile(encoder => encoder != current.Encoder)
            .ToList();
        for (var attempt = 0; better.Count > 0; attempt++)
        {
            var wait = s_upgradeWaits[Math.Min(attempt, s_upgradeWaits.Length - 1)];

            await Waiting.AtMostAsync(current.Ended, wait);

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
        CaptureSession? standby = null;
        try
        {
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

            standby = new CaptureSession(options, encoder, current.Size.Width, current.Size.Height);
            await standby.LaunchAsync();
            await Waiting.AtMostAsync(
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
        catch (Exception exception)
        {
            s_logger.Info(
                $"Failed To Try A Better Encoder: Encoder={encoder.Name}, Error={exception.GetType().Name}"
            );
        }

        standby?.Shutdown();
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
                if (_session != current || _saves > 0)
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
