using System.Globalization;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Media;
using Microsoft.JSInterop;

namespace LetsClip.Desktop.Components.Pages;

public partial class ClipEditor
{
    #region Player Calls
    [JSInvokable]
    public void OnPlayerTime(double time, bool paused)
    {
        _clock?.Show(time);
        if (paused != _paused)
        {
            _paused = paused;
            StateHasChanged();
        }
    }

    [JSInvokable]
    public void OnRange(double start, double end, double gapStart, double gapEnd)
    {
        _dragging = false;
        SetRange(TrimRange.Fit(start, end, Duration, gapStart, gapEnd));
        StateHasChanged();
        _panel?.ShowLive(null, null);
    }

    [JSInvokable]
    public void OnRanging(double start, double end, double gapStart, double gapEnd)
    {
        _dragging = true;
        _panel?.ShowLive(TrimRange.Fit(start, end, Duration, gapStart, gapEnd), null);
    }

    [JSInvokable]
    public void OnPlayerReady()
    {
        (_ready, _placeCrop) = (true, true);
        StateHasChanged();
    }

    [JSInvokable]
    public void OnCrop(double left, double top, double width, double height)
    {
        _dragging = false;
        if (_path is not { } path || _media is not { } media)
        {
            return;
        }

        var box = new CropBox(left, top, width, height).Clamped();
        var crop = box.Changes(media.Width, media.Height) ? box : null;
        _crop = crop;
        _ = Task.Run(() => ClipLibrary.UpdateMetadata(path, metadata => metadata.WithBox(crop)));
        StateHasChanged();
        _panel?.ShowLive(null, null);
    }

    [JSInvokable]
    public void OnCropping(double left, double top, double width, double height)
    {
        _dragging = true;
        _panel?.ShowLive(null, new CropBox(left, top, width, height).Clamped());
    }

    private void ToggleCrop()
    {
        _cropping = !_cropping;
        _placeCrop = _cropping;
        if (!_cropping && _crop is not null && _path is { } path)
        {
            (_fadingCrop, _crop) = (_crop, null);
            _ = Task.Run(() =>
                ClipLibrary.UpdateMetadata(path, metadata => metadata.WithBox(null))
            );
            _panel?.ShowLive(null, null);
        }
    }

    private async Task OnStreamsChanged((bool KeepsVideo, SoundMix Sound) picked)
    {
        (_keepsVideo, _sound, _placeCrop) = (picked.KeepsVideo, picked.Sound, true);
        await PlaySoundAsync();
    }

    private async Task PlaySoundAsync()
    {
        if (_path is not { } path || _media is not { } media || _lifetime is not { } lifetime)
        {
            return;
        }

        var tracks = ClipExporter.LevelsOf(media, _sound).Skip(1).Any(level => level > 0)
            ? await Task.WhenAll(
                media.Parts.Select(
                    (_, index) => Task.Run(() => ClipLibrary.EnsureTrackAsync(path, index + 1))
                )
            )
            : [];
        if (!lifetime.IsCancellationRequested && !tracks.Contains(null))
        {
            await JavaScript.CallAsync(
                "letsClip.balance",
                ClipExporter.LevelsOf(media, _sound),
                tracks.Select(DesktopShell.ThumbnailUrl)
            );
        }
    }

    private static string CropStyle(CropBox crop)
    {
        return $"--crop-left:{Exact(crop.Left)}; --crop-top:{Exact(crop.Top)}; --crop-width:{Exact(crop.Width)}; --crop-height:{Exact(crop.Height)}";
    }

    [JSInvokable]
    public async Task OnPlayerError(double time)
    {
        if (_swapping)
        {
            return;
        }

        if (Math.Abs(time - _failedAt) < 1 || _path is not { } path)
        {
            (_playError, _ready) = (true, false);
            StateHasChanged();
            return;
        }

        (_failedAt, _ready) = (time, false);
        StateHasChanged();
        var copied = _streamCopy?.Path == path;
        await CopyStreamAsync(stalled: true);
        if (!_closed && _path == path && !_swapping && (copied || _streamCopy?.Path != path))
        {
            await LoadAsync(opening: false);
        }
    }
    #endregion

    #region Trim
    private void SetRange(TrimRange range)
    {
        if (!range.IsValidFor(Duration) || range == _range)
        {
            return;
        }

        _range = range;
        ScheduleTrimSave();
    }

    private bool CanCutOut => _range.End - _range.Start >= 10 * TrimRange.Step;

    private bool CanStartLater =>
        (_range.HasGap ? _range.GapStart : _range.End) - _range.Start
        > TrimRange.Step + TrimRange.Tolerance;

    private bool CanEndEarlier =>
        _range.End - (_range.HasGap ? _range.GapEnd : _range.Start)
        > TrimRange.Step + TrimRange.Tolerance;

    private TrimRange? _fadingGap;

    private TrimRange ShownGap => _range.HasGap ? _range : _fadingGap ?? _range;

    private async Task ToggleGapAsync()
    {
        if (!_range.HasGap)
        {
            await JavaScript.CallAsync("letsClip.cutOut");
            return;
        }

        _fadingGap = _range;
        SetRange(_range.WithoutGap());
        _panel?.ShowLive(null, null);
    }

    private void ScheduleTrimSave()
    {
        if (_path is not { } path)
        {
            return;
        }

        var range = _range.CutsShort(Duration) ? _range : (TrimRange?)null;
        Volatile.Write(ref _pendingTrim, () =>
            ClipLibrary.UpdateMetadata(path, metadata => metadata.WithRange(range))
        );
        _saveTimer ??= new Timer(
            _ => SaveNow(),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
        _saveTimer.Change(s_saveDelay, Timeout.InfiniteTimeSpan);
    }

    private void SaveNow()
    {
        Interlocked.Exchange(ref _pendingTrim, null)?.Invoke();
    }

    private string Percent(double seconds)
    {
        var share = Duration > 0 ? Math.Clamp(seconds / Duration, 0, 1) : 0;
        return $"round({Exact(share * 100)}%, var(--device-pixel))";
    }

    private string HandleStyle(double seconds)
    {
        return $"left:{Percent(seconds)}";
    }

    private static string Exact(double value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
    #endregion
}
