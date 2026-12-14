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
        // Only The Clock Follows Playback, Not The Whole Editor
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
        // The Page Script Dragged The Handles, Here The Range Settles
        _dragging = false;
        SetRange(TrimRange.Fit(start, end, Duration, gapStart, gapEnd));
        StateHasChanged();
        _panel?.ShowLive(null, null);
    }

    [JSInvokable]
    public void OnRanging(double start, double end, double gapStart, double gapEnd)
    {
        // Mid Drag The Export's Numbers Follow, Nothing Is Saved
        _dragging = true;
        _panel?.ShowLive(TrimRange.Fit(start, end, Duration, gapStart, gapEnd), null);
    }

    [JSInvokable]
    public void OnPlayerReady()
    {
        // Controls Wait For The First Frame, A Later Error Retries Again
        (_ready, _placeCrop, _retried) = (true, true, false);
        StateHasChanged();
    }

    [JSInvokable]
    public void OnCrop(double left, double top, double width, double height)
    {
        // Moved Or Sized In The Page, Remembered With The Clip
        _dragging = false;
        if (_path is not { } path || _media is not { } media)
        {
            return;
        }

        // Over The Whole Frame, Nothing Is Cropped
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
        // Mid Drag Only The Export's Numbers Follow
        _dragging = true;
        _panel?.ShowLive(null, new CropBox(left, top, width, height).Clamped());
    }

    private void ToggleCrop()
    {
        // Turned Off, The Box And What It Kept Are Gone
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

    private void OnStreamsChanged(bool keepsVideo)
    {
        // A Crop Box Shown Again Is Placed Again
        (_keepsVideo, _placeCrop) = (keepsVideo, true);
    }

    private static string CropStyle(CropBox crop)
    {
        return $"--crop-left:{Exact(crop.Left)}; --crop-top:{Exact(crop.Top)}; --crop-width:{Exact(crop.Width)}; --crop-height:{Exact(crop.Height)}";
    }

    [JSInvokable]
    public async Task OnPlayerError()
    {
        // A Clip Being Replaced Answers For Itself
        if (_swapping)
        {
            return;
        }

        // Tried Again Once By Itself, A Cloud Clip First From A Copy
        var play = !_paused || !_ready;
        if (_retried || _path is not { } path)
        {
            (_playError, _ready) = (true, false);
            StateHasChanged();
            return;
        }

        (_retried, _ready) = (true, false);
        StateHasChanged();
        await CopyStreamAsync();
        if (!_closed && _path == path && !_swapping)
        {
            await LoadAsync(opening: false, play: play);
        }
    }

    private async Task TryAgainAsync()
    {
        // Pressed After The Retry Failed, Opened Once More
        await LoadAsync(opening: false, play: true);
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
        StateHasChanged();
        ScheduleTrimSave();
    }

    // A Part Of The Clip, With Something Kept Either Side
    private bool CanCutOut => _range.End - _range.Start >= 10 * TrimRange.Step;

    // Taken Back, The Part Fades Out Where It Was
    private TrimRange? _fadingGap;

    private TrimRange ShownGap => _range.HasGap ? _range : _fadingGap ?? _range;

    private async Task ToggleGapAsync()
    {
        // The Page Script Puts It Where The Playhead Stands
        if (!_range.HasGap)
        {
            await JavaScript.CallAsync("letsClip.cutOut");
            return;
        }

        _fadingGap = _range;
        SetRange(_range.WithoutGap());
        _panel?.ShowLive(null, null);
    }

    private async Task MarkAsync(string edge)
    {
        // The Page Script Knows The Frame On Screen
        await JavaScript.CallAsync("letsClip.mark", edge);
    }

    private async Task PlaceAsync(string edge, double seconds)
    {
        // A Typed Point Snaps To Its Frame Like A Drag
        await JavaScript.CallAsync("letsClip.place", edge, seconds);
    }

    private async Task StepAsync(string edge, int direction)
    {
        await JavaScript.CallAsync("letsClip.stepEdge", edge, direction);
    }

    private void ScheduleTrimSave()
    {
        // Kept Through A Rename Or Download, Written Once Settled
        if (_path is not { } path)
        {
            return;
        }

        var range = _range == TrimRange.Whole(Duration) ? (TrimRange?)null : _range;
        Volatile.Write(ref _pendingTrim, () =>
            ClipLibrary.UpdateMetadata(path, metadata => metadata.WithRange(range))
        );
        SaveSoon();
    }

    private void SaveSoon()
    {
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
        // Taken Once, So Nothing Is Written Twice
        Interlocked.Exchange(ref _pendingTrim, null)?.Invoke();
        Interlocked.Exchange(ref _pendingVolume, null)?.Invoke();
    }

    private string Percent(double seconds)
    {
        // Over The Whole Timeline, Like The Page Script Paints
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
