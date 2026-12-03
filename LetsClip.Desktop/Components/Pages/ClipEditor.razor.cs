using System.ComponentModel;
using System.Globalization;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Pages;

public partial class ClipEditor : IAsyncDisposable
{
    // Writes Wait For Dragging Or Typing To Settle
    private static readonly TimeSpan s_saveDelay = TimeSpan.FromMilliseconds(400);

    // A Usual Clip Lists Within This And Shows Whole
    private static readonly TimeSpan s_listingWait = TimeSpan.FromMilliseconds(300);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    [Parameter]
    public required string FileName { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    // Each Loaded Clip Has Its Own Lifetime
    private CancellationTokenSource? _lifetime;
    private DotNetObjectReference<ClipEditor>? _reference;
    private Action? _pendingTrim;
    private PlayerClock? _clock;
    private ElementReference _video;
    private ElementReference _playhead;
    private ElementReference _timeline;
    private ElementReference _strip;
    private string? _drawnStrip;
    private string? _waveFile;
    private string? _drawnWave;

    private static int StripCells => ClipLibrary.StripCells;
    private string? _path;
    private ClipInfo? _clip;

    // A Cut's Whole Clip In The Recycle Bin
    private string? _wholeClip;
    private MediaInfo? _media;
    private string? _stripUrl;
    private string? _loadedName;
    private bool _missing;
    private bool _ready;
    private bool _attached;

    // A Clip Or File Is Changing Behind The Held Frame
    private bool _swapping;
    private bool _closed;
    private bool _cutting;
    private bool _restoring;

    // In The Cloud Only, It Plays And Nothing Edits It
    private bool _cloudOnly;

    private ExportProgress? _saving;
    private bool _stripLoading;
    private LoadedClip? _loaded;
    private DotNetObjectReference<ClipEditor>? _page;
    private bool _playError;
    private bool _paused = true;
    private bool _autoPlay;
    private bool _muted;
    private double _volume;
    private int _volumeShown;
    private double _duration;
    private TrimRange _range;

    // The Export's Crop, Null Keeps The Whole Frame
    private CropBox? _crop;

    // Turned Off, The Box Fades Out Where It Was
    private CropBox? _fadingCrop;

    // The Crop Button Shows The Box, Off Until Pressed
    private bool _cropping;
    private bool _placeCrop;

    // Corners Size Freely, Sides Move One Edge
    private static readonly string[] s_cropGrips = ["nw", "ne", "sw", "se", "n", "e", "s", "w"];

    // Mid Drag Only Its Numbers Follow
    private ExportPanel? _panel;

    private Timer? _saveTimer;
    private MudTextField<string>? _titleField;
    private string _titleText = "";

    // The File's Name, Typing Changes Only The Shown One
    private string? _savedTitle;

    // No Disk Read, The Loaded Clip Knows Its Write Time
    private string VideoUrl => _clip is null ? "" : DesktopShell.ClipUrl(_clip);

    private string Title => _clip?.Title ?? "";

    private string RecordedText =>
        _clip is { } clip ? Formatter.FormatDateTime(clip.RecordedAt) : "";

    private string MuteTip => _muted ? "Unmute Preview" : "Mute Preview";

    private string VolumeText => _muted ? "Muted" : $"{_volume * 100:0}%";

    // The Side Panel Gives The Player Just The Clip's Width
    private double ClipAspect =>
        _media is { Width: > 0, Height: > 0 } media ? media.Width / (double)media.Height : 16 / 9.0;

    // Its Export Reads The File, Nothing May Replace It
    private bool Exporting => Controller.Exports.IsExporting(_path);

    // A Cut Or Restore Swapping The File Locks Every Edit
    private bool Editable => _ready && !_swapping;

    private bool CanCrop =>
        _ready
        && !_cloudOnly
        && _media is { } media
        && ClipExporter.KeepsVideo(
            media,
            Controller.Settings.ExportVideo,
            Controller.Settings.ExportSound
        );

    // A Clip Without Sound Has No Volume To Change
    private bool Audible => Editable && _media?.HasAudio == true;

    private string PlayTip => _paused ? "Play" : "Pause";

    private string TimelineClass =>
        !_ready ? "timeline loading"
        : _cloudOnly ? "timeline locked"
        : "timeline";

    // Back On The PC Only Once Its Own File Left
    private bool CanDownload => _clip is { } clip && !File.Exists(clip.Path);

    private static (string Label, string Value)[] CloudFacts(ClipInfo clip)
    {
        // What The Cloud Holds, Read From Its Details
        return
        [
            ("Length", Formatter.FormatDuration(clip.Duration)),
            ("Size", Formatter.FormatSize(clip.SizeBytes)),
            ("Resolution", Formatter.FormatResolution(clip.Width, clip.Height)),
            ("Frame Rate", Formatter.FormatFrameRate(clip.FrameRate)),
            ("Bitrate", Formatter.FormatBitrate(clip.SizeBytes * 8 / Math.Max(clip.Duration, 0.1))),
        ];
    }

    protected override void OnInitialized()
    {
        Controller.Exports.Changed += OnExportsChanged;
        Clips.DeletingChanged += OnDeletingChanged;
    }

    private void OnDeletingChanged()
    {
        _ = InvokeAsync(async () =>
        {
            // Moved Or Undone, The Same Clip Opens The Other Way
            if (
                _path is { } path
                && _clip?.CloudLink is not null
                && IsCloudOnly(path) != _cloudOnly
            )
            {
                await LoadAsync(opening: false);
            }

            StateHasChanged();
        });
    }

    private static bool IsCloudOnly(string path)
    {
        return Clips.IsDeleting(path) || !File.Exists(path);
    }

    private void OnExportsChanged()
    {
        _ = InvokeAsync(() =>
        {
            // An Upload Just Done Shows Its Link Here
            if (_clip is { } clip && _path is { } path)
            {
                _clip = clip with { CloudLink = ClipLibrary.MetadataOf(path)?.CloudLink };
            }

            StateHasChanged();
        });
    }

    protected override async Task OnParametersSetAsync()
    {
        // The Tray Balloon Can Open Another Clip Here
        if (FileName != _loadedName)
        {
            _loadedName = FileName;
            await LoadAsync(opening: true);
        }
    }

    private async Task LoadAsync(bool opening, MediaInfo? known = null)
    {
        // The Clip On Screen Stays Until The Next Is Ready
        var seamless = _clip is not null;
        _swapping = seamless;
        _autoPlay = opening;
        EndClip();
        var lifetime = new CancellationTokenSource();
        _lifetime = lifetime;
        var token = lifetime.Token;
        if (!seamless)
        {
            (_missing, _ready, _playError, _paused) = (false, false, false, true);
        }

        await DetachAsync(seamless);

        // Another Clip Opening Here Leaves This One Named
        if (opening)
        {
            RenameLeftClip();
        }

        // Only A Plain File Name In The Clips Folder
        if (
            _loadedName is not { } fileName
            || Path.GetFileName(fileName) != fileName
            || !fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
        )
        {
            ShowMissing();
            return;
        }

        var path = Path.Combine(Controller.Settings.ClipsDirectory, fileName);

        // A Cloud Clip Plays From There, Nothing To Edit
        if (IsCloudOnly(path) && ClipLibrary.CloudCardAt(path) is { } cloud)
        {
            await ShowCloudAsync(cloud, seamless, opening, token);
            return;
        }

        // A Renamed Clip Keeps What Was Read, Else Its Streams
        var clip = await Task.Run(() => Controller.Library.GetAsync(path, token), token);
        var media = known;
        Task<PacketMap?>? listing = null;
        try
        {
            if (
                clip is not null
                && media is null
                && await Task.Run(() => MediaProbe.ProbeThenListAsync(path, token), token)
                    is ({ } streams, { } packets)
            )
            {
                // A Long Clip Shows First, Its Packets Follow
                var listed =
                    seamless
                    || await Task.WhenAny(packets, Task.Delay(s_listingWait, token)) == packets;
                media = listed ? streams with { Packets = await packets } : streams;
                listing = listed ? null : packets;
            }
        }
        catch (OperationCanceledException)
        {
            // Left Or Replaced Meanwhile, Nothing To Show
            return;
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            // An Unreadable Clip Says So, The Page Never Throws
            s_logger.Warn($"Failed To Open {fileName} {exception.GetType().Name}");
            Snackbar.Add("The clip could not be read, it may be in use", Severity.Warning);
            Back();
            return;
        }

        // Another Clip Opened Meanwhile, This Result Belongs To Nobody
        if (token.IsCancellationRequested)
        {
            return;
        }

        if (clip is null || media is not { HasVideo: true, Duration: > 0 })
        {
            ShowMissing();
            return;
        }

        // Its Timeline Is Ready Before Anything Changes On Screen
        var strip = seamless
            ? await Task.Run(() => ClipLibrary.EnsureStripAsync(path, media.Duration, token), token)
            : null;

        // Window Clips Keep Their Capture Rate, Probes Read Low
        var metadata = ClipLibrary.MetadataOf(path);

        // A Cut Whose Whole Clip Waits In The Recycle Bin
        var wholeClip = metadata is { Cut: true } or { Shrunk: true }
            ? await Task.Run(() => ClipLibrary.WholeClipOf(path), token)
            : null;

        var loaded = new LoadedClip(
            clip,
            media with
            {
                FrameRate = metadata?.FrameRate ?? media.FrameRate,
            },
            path,
            strip is null ? null : DesktopShell.ThumbnailUrl(strip),
            metadata is { TrimStart: { } start, TrimEnd: { } end }
                ? TrimRange.Fit(start, end, media.Duration)
                : TrimRange.Whole(media.Duration),
            metadata?.Box,
            wholeClip,
            opening,
            token
        );
        if (!seamless)
        {
            Show(loaded);
            _stripLoading = true;
            _ = LoadStripAsync(path, media.Duration, token);
            if (listing is not null)
            {
                _ = ShowPacketsAsync(listing, path, token);
            }

            return;
        }

        await SwapToAsync(loaded);
    }

    private async Task ShowPacketsAsync(
        Task<PacketMap?> listing,
        string path,
        CancellationToken token
    )
    {
        // Frames And Exact Sizes Arrive Behind A Long Clip
        try
        {
            if (
                await listing is { } packets
                && !token.IsCancellationRequested
                && _path == path
                && _media is { } media
            )
            {
                _media = media with { Packets = packets };
                if (_attached)
                {
                    await JavaScript.CallAsync("letsClip.setFrames", packets.Times);
                }

                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or Win32Exception)
        {
            // Left Or Unlisted, The Clip Keeps Its Estimates
        }
    }

    private async Task ShowCloudAsync(
        ClipInfo cloud,
        bool seamless,
        bool opening,
        CancellationToken token
    )
    {
        // Its Facts From Its Details, Its Pictures Those Made Before
        var media = new MediaInfo(
            cloud.Duration,
            "h264",
            null,
            cloud.Width,
            cloud.Height,
            cloud.FrameRate,
            "aac",
            null,
            1
        );
        var strip = await Task.Run(
            () => ClipLibrary.EnsureStripAsync(cloud.Path, cloud.Duration, token),
            token
        );
        if (token.IsCancellationRequested)
        {
            return;
        }

        var loaded = new LoadedClip(
            cloud,
            media,
            cloud.Path,
            strip is null ? null : DesktopShell.ThumbnailUrl(strip),
            TrimRange.Whole(cloud.Duration),
            null,
            null,
            opening,
            token,
            CloudOnly: true
        );
        if (seamless)
        {
            await SwapToAsync(loaded);
        }
        else
        {
            Show(loaded);
        }
    }

    private async Task SwapToAsync(LoadedClip loaded)
    {
        _loaded = loaded;
        _page ??= DotNetObjectReference.Create(this);
        await JavaScript.CallAsync("letsClip.transition", _page, nameof(ShowLoaded));
    }

    [JSInvokable]
    public void ShowLoaded()
    {
        // A Newer Clip Wins, This One Is Dropped
        if (
            Interlocked.Exchange(ref _loaded, null) is { } loaded
            && !loaded.Token.IsCancellationRequested
        )
        {
            Show(loaded);
            StateHasChanged();
        }
    }

    private void Show(LoadedClip loaded)
    {
        // One Step, So Nothing On Screen Changes Piecemeal
        (_clip, _media, _path) = (loaded.Clip, loaded.Media, loaded.Path);
        Controller.Exports.Editor = (loaded.Path, CutHereAsync);
        (_stripUrl, _duration, _range) = (loaded.StripUrl, loaded.Media.Duration, loaded.Range);
        (_crop, _cropping, _placeCrop) = (loaded.Crop, loaded.Crop is not null, true);
        (_wholeClip, _cloudOnly) = (loaded.WholeClip, loaded.CloudOnly);
        _waveFile = null;
        if (loaded.Media.HasAudio)
        {
            _ = LoadWaveAsync(loaded.Path, loaded.Media.Duration, loaded.Token);
        }

        _savedTitle = loaded.Clip.CustomTitle;
        (_titleText, _swapping, _playError, _paused) = (
            loaded.Clip.CustomTitle ?? "",
            false,
            false,
            true
        );

        // Opens At The Last Level, A Cut Keeps Its Own
        if (loaded.Opening)
        {
            var settings = Controller.Settings;
            (_muted, _volume, _volumeShown) = (settings.PlayerMuted, settings.PlayerVolume, 0);
        }

        s_logger.Info(
            $"Opened {_loadedName} In The Editor, {Formatter.FormatDuration(_duration)} At {loaded.Media.Width} × {loaded.Media.Height}, {loaded.Media.FrameRate:0} FPS, Kept {Formatter.FormatDuration(_range.Start)} To {Formatter.FormatDuration(_range.End)}"
        );
    }

    private void ShowMissing()
    {
        (_clip, _media, _path, _stripUrl) = (null, null, null, null);
        (_missing, _swapping) = (true, false);
        LetGoOfCuts();
    }

    private void LetGoOfCuts()
    {
        // Exports Ending Later Cut The File Directly
        if (Controller.Exports.Editor?.Cut.Target == this)
        {
            Controller.Exports.Editor = null;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // A New Strip Is Drawn To Fit, Whole Frames Only
        if (_stripUrl != _drawnStrip && !string.IsNullOrEmpty(_strip.Id))
        {
            (_drawnStrip, _drawnWave) = (_stripUrl, null);
            await JavaScript.CallAsync("letsClip.showStrip", _strip);
        }

        // The Sound's Outline Joins The Strip Whenever It Is Ready
        if (_waveFile != _drawnWave && _drawnStrip is not null && !string.IsNullOrEmpty(_strip.Id))
        {
            _drawnWave = _waveFile;
            await JavaScript.CallAsync(
                "letsClip.showWave",
                _strip,
                _waveFile is null ? null : ClipLibrary.ReadWave(_waveFile)
            );
        }

        // The Crop Box Lies Over The Picture Once Drawn
        if (_placeCrop && _ready)
        {
            _placeCrop = false;
            await JavaScript.CallAsync("letsClip.placeCrop");
        }

        // Element References Arrive One Render After The Markup
        if (_attached || _swapping || _path is null || string.IsNullOrEmpty(_video.Id))
        {
            return;
        }

        // A Reference Of This Clip's Own, Let Go On Detach
        _attached = true;
        _reference = DotNetObjectReference.Create(this);
        await JavaScript.CallAsync(
            "letsClip.attach",
            _video,
            VideoUrl,
            _playhead,
            _timeline,
            _reference,
            _duration,
            _range.Start,
            _range.End,
            _volume,
            _muted,
            CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator,
            _media?.Packets?.Times ?? [],
            _autoPlay
        );
    }

    private async Task DetachAsync(bool holdFrame = false)
    {
        if (!_attached)
        {
            return;
        }

        // Playback Stops And The File Is Released
        _attached = false;
        var reference = _reference;
        _reference = null;
        try
        {
            await JavaScript.CallAsync("letsClip.detach", holdFrame);
        }
        finally
        {
            reference?.Dispose();
        }
    }

    private void EndClip()
    {
        // Its Loads Stop And Its Pending Trim Is Written
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        SaveNow();
    }

    private async Task LoadWaveAsync(string path, double duration, CancellationToken token)
    {
        // A Missing Outline Leaves The Plain Strip
        var wave = await Task.Run(() => ClipLibrary.EnsureWaveAsync(path, duration, token), token);
        if (!token.IsCancellationRequested)
        {
            _waveFile = wave;
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task LoadStripAsync(string path, double duration, CancellationToken token)
    {
        var strip = await Task.Run(
            () => ClipLibrary.EnsureStripAsync(path, duration, token),
            token
        );
        if (!token.IsCancellationRequested)
        {
            // A Strip That Failed Stops Its Spinner Too
            _stripLoading = false;
            _stripUrl = strip is null ? null : DesktopShell.ThumbnailUrl(strip);
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task TogglePlayAsync()
    {
        if (_paused)
        {
            await JavaScript.CallAsync("letsClip.play", _range.Start, _range.End);
        }
        else
        {
            await JavaScript.CallAsync("letsClip.pause");
        }
    }

    private async Task ToggleMuteAsync()
    {
        await ApplyVolumeAsync(!_muted, _volume);
    }

    private async Task SetVolumeAsync(double level)
    {
        // Zero Mutes, The Last Level Stays For Unmuting
        await ApplyVolumeAsync(level <= 0, level > 0 ? level : _volume);
    }

    private async Task ApplyVolumeAsync(bool muted, double volume)
    {
        // Each Change Shows Its Level Over The Clip
        (_muted, _volume) = (muted, volume);
        _volumeShown++;

        // The Next Clip Opens At This Level
        Controller.UpdateSettings(settings =>
            settings with
            {
                PlayerMuted = muted,
                PlayerVolume = volume,
            }
        );
        await JavaScript.CallAsync("letsClip.setVolume", volume, muted);
    }

    private async Task FullScreenAsync()
    {
        await JavaScript.CallAsync("letsClip.fullScreen");
    }

    private async Task DeleteAsync()
    {
        if (_path is not { } path)
        {
            return;
        }

        // The Preview Lets Go First, A Typed Name Goes Too
        await DetachAsync();
        Clips.DeleteLater(path, Snackbar);
        _path = null;
        Back();
    }

    private async Task ShowInFolderAsync()
    {
        if (await SettledPathAsync() is { } path)
        {
            Explorer.ShowFile(path);
        }
    }

    private void ShowSourceClips()
    {
        if (_clip is { } clip)
        {
            Clips.ShowOnly(clip.Source);
            Back();
        }
    }

    private void Back()
    {
        NavigationManager.NavigateTo(Clips.Route);
    }

    private static async Task RenameAfterLeavingAsync(string path, string? title)
    {
        try
        {
            await ClipLibrary.RenameAsync(path, title);
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Kept Under Its Old Name, Nothing Is Lost
            s_logger.Warn($"Failed To Rename A Left Clip {exception.GetType().Name}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Writes A Pending Trim, Then Lets Go Of The File
        _closed = true;
        Controller.Exports.Changed -= OnExportsChanged;
        Clips.DeletingChanged -= OnDeletingChanged;
        LetGoOfCuts();
        _saveTimer?.Dispose();
        EndClip();
        await DetachAsync();
        RenameLeftClip();
        _page?.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed record LoadedClip(
        ClipInfo Clip,
        MediaInfo Media,
        string Path,
        string? StripUrl,
        TrimRange Range,
        CropBox? Crop,
        string? WholeClip,
        bool Opening,
        CancellationToken Token,
        bool CloudOnly = false
    );
}
