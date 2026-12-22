using System.ComponentModel;
using System.Globalization;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Pages;

public partial class ClipEditor : IAsyncDisposable
{
    private static readonly TimeSpan s_saveDelay = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan s_listingWait = TimeSpan.FromMilliseconds(300);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    [Parameter]
    public required string FileName { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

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
    private string? _path;
    private ClipInfo? _clip;

    private ClipInfo? Listed => Clips.ListedAs(FileName);

    private string? StripShown =>
        _stripUrl
        ?? (
            (_clip ?? Listed)?.ThumbnailPath is { } still ? DesktopShell.ThumbnailUrl(still) : null
        );

    private string? _wholeClip;
    private MediaInfo? _media;
    private string? _stripUrl;
    private string? _loadedName;
    private bool _missing;
    private bool _ready;
    private bool _attached;

    private bool _swapping;
    private bool _naming;
    private bool _closed;
    private bool _cutting;
    private bool _restoring;
    private bool _downloading;

    private (string Path, ClipMetadata Details, DateTimeOffset SavedAt)? _beforeSave;
    private static Snackbar? s_undo;

    private static int s_replacing;

    public static bool IsReplacing => s_replacing > 0;

    private CancellationTokenSource? _saveCancel;

    private readonly List<IDialogReference> _questions = [];

    private (string Path, Task<bool> Task)? _bringing;

    private bool _dragging;

    private ExportProgress? _saving;
    private LoadedClip? _loaded;
    private DotNetObjectReference<ClipEditor>? _page;
    private bool _playError;

    private double _failedAt = double.NaN;
    private bool _paused = true;

    private bool _opening;
    private bool _waits;
    private TrimRange _range;

    private CropBox? _crop;

    private CropBox? _fadingCrop;

    private bool _cropping;
    private bool _placeCrop;

    private static readonly string[] s_cropGrips = ["nw", "ne", "sw", "se", "n", "e", "s", "w"];

    private IDisposable? _leaving;

    private string? _tint;

    private ExportPanel? _panel;

    private Timer? _saveTimer;

    private string? VideoUrl
    {
        get =>
            field ?? (Listed is { IsCloudOnly: false } listed ? DesktopShell.ClipUrl(listed) : "");
        set;
    }

    private (string Path, string Url)? _streamCopy;

    private bool _copying;

    private string Title => _clip?.Title ?? "";

    private string? _panelKey;

    private bool Renaming => _path is { } path && Clips.IsRenaming(path);

    private bool Duplicating => _path is { } path && Clips.IsDuplicating(path);

    private bool CanRename =>
        _clip is not null
        && !Exporting
        && !_swapping
        && !_cutting
        && !Fetching
        && !Renaming
        && !Duplicating
        && !SavedElsewhere
        && (
            _path is null || !(CloudAccount.IsDownloading(_path) || CloudAccount.IsRemoving(_path))
        );

    private bool SavedElsewhere => !_swapping && _path is { } path && Clips.IsSaving(path);

    private string RecordedText =>
        _clip is { } clip ? Formatter.FormatDateTime(clip.RecordedAt) : "";

    private string SourceKind =>
        _clip?.Game is not { } source ? "Monitor"
        : Controller.IsApp(source) ? "App"
        : "Game";

    private double Duration => _media?.Duration ?? 0;

    private double ClipAspect =>
        _media is { Width: > 0, Height: > 0 } media ? media.Width / (double)media.Height
        : Listed is { Width: > 0, Height: > 0 } listed ? listed.Width / (double)listed.Height
        : 16 / 9.0;

    private bool Exporting => Controller.Exports.IsExporting(_path);

    private bool Editable => _ready && !_swapping && !SavedElsewhere;

    private bool Changeable => Editable && !Exporting;

    private bool CanCrop => _ready && _media is not null && _keepsVideo;

    private bool _keepsVideo = true;

    private SoundMix _sound = new();

    private bool Audible => Editable && _media?.HasAudio == true;

    private string PlayTip => _paused ? "Play" : "Pause";

    private string TimelineClass => _ready ? "timeline" : "timeline loading";

    private bool IsStreamed => _clip is { IsCloudOnly: true };

    private bool Fetching => IsStreamed && _bringing is not null;

    protected override void OnInitialized()
    {
        Controller.Changed += OnChanged;
        Controller.Exports.Changed += OnWorkChanged;
        CloudAccount.DownloadsChanged += OnWorkChanged;
        Clips.ClipsChanged += OnClipsChanged;
        Controller.Library.Changed += OnClipsChanged;
        Shell.WindowClosed += OnWindowClosed;
        DialogService.DialogInstanceAddedAsync += OnDialogShown;
        _leaving = NavigationManager.RegisterLocationChangingHandler(LiftPicture);
    }

    private ValueTask LiftPicture(LocationChangingContext context)
    {
        _closed |= !context.TargetLocation.Contains($"{Clips.Route}/", StringComparison.Ordinal);
        if (context.TargetLocation.Split('/')[^1] == Clips.Route)
        {
            _ = JavaScript.CallAsync("letsClip.lift", _path);
        }

        return ValueTask.CompletedTask;
    }

    private Task OnDialogShown(IDialogReference dialog)
    {
        _questions.Add(dialog);
        return Task.CompletedTask;
    }

    private void OnWindowClosed()
    {
        _ = InvokeAsync(() =>
        {
            foreach (var question in _questions.Where(shown => shown.Dialog is ConfirmDialog))
            {
                question.Close(DialogResult.Cancel());
            }

            _questions.Clear();
            Back();
        });
    }

    private void OnClipsChanged()
    {
        _ = InvokeAsync(async () =>
        {
            if (
                !_swapping
                && _bringing is null
                && !Renaming
                && _path is { } path
                && !Clips.IsDeleting(path)
                && (
                    (_clip?.CloudLink is not null && IsCloudOnly(path) != IsStreamed)
                    || (IsCloudOnly(path) && ClipLibrary.CloudCardAt(path) is null)
                    || HasChanged(path)
                )
            )
            {
                await LoadAsync(opening: false);
            }

            RefreshLink();
            StateHasChanged();
        });
    }

    private bool HasChanged(string path)
    {
        return !IsStreamed
            && _clip is { } clip
            && new FileInfo(path) is { Exists: true } file
            && (file.Length, file.LastWriteTimeUtc) != (clip.SizeBytes, clip.WrittenUtc);
    }

    private static bool IsCloudOnly(string path)
    {
        return Clips.IsDeleting(path) || !File.Exists(path);
    }

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnWorkChanged()
    {
        _ = InvokeAsync(() =>
        {
            if (Exporting)
            {
                ForgetUndo();
            }

            RefreshLink();
            StateHasChanged();
        });
    }

    private void RefreshLink()
    {
        if (!IsStreamed && _clip is { } clip && _path is { } path)
        {
            var stored = ClipLibrary.MetadataOf(path);
            _clip = clip with
            {
                CloudLink = stored?.CloudLink,
                IsCloudBehind = stored?.CloudBehind == true,
            };
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (FileName != _loadedName)
        {
            (_loadedName, _panelKey) = (FileName, FileName);
            (_cutting, _saving, _saveCancel) = (false, null, null);
            await LoadAsync(opening: true);
        }
    }

    private async Task LoadAsync(bool opening, bool waits = false)
    {
        var seamless = _clip is not null;
        _swapping = seamless;
        (_opening, _waits) = (_opening || opening, waits);
        ForgetUndo();
        EndClip();
        var lifetime = new CancellationTokenSource();
        _lifetime = lifetime;
        var token = lifetime.Token;
        if (!seamless)
        {
            (_missing, _ready, _playError, _paused) = (false, false, false, true);
        }

        await DetachAsync(seamless);

        if (
            _loadedName is not { } fileName
            || Path.GetFileName(fileName) != fileName
            || !fileName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
        )
        {
            ShowMissing();
            return;
        }

        var path = Path.Combine(Controller.Library.ShownFolder, fileName);
        if (opening && await Clips.NowAtAsync(path) is var now && now != path)
        {
            if (!token.IsCancellationRequested)
            {
                NavigationManager.NavigateTo(Clips.EditorOf(now), replace: true);
            }

            return;
        }

        if (opening)
        {
            await Task.Run(() => ClipLibrary.StartPicks(path), CancellationToken.None);
        }

        if (IsCloudOnly(path) && ClipLibrary.CloudCardAt(path) is { } cloud)
        {
            await ShowCloudAsync(cloud, seamless, opening, token);
            return;
        }

        var clip = await Task.Run(() => Controller.Library.GetAsync(path, token), token);

        var media =
            clip is not null
            && !IsStreamed
            && _media is { Packets: not null } known
            && _clip is { } shown
            && shown.SizeBytes == clip.SizeBytes
            && shown.WrittenUtc == clip.WrittenUtc
                ? known
                : null;
        Task<PacketMap?>? listing = null;
        try
        {
            if (
                media is null
                && clip is not null
                && await Task.Run(() => MediaProbe.ProbeThenListAsync(path, token), token)
                    is ({ } streams, { } packets)
            )
            {
                var listed =
                    seamless
                    || await Task.WhenAny(packets, Task.Delay(s_listingWait, token)) == packets;
                media = listed ? streams with { Packets = await packets } : streams;
                listing = listed ? null : packets;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            s_logger.Warn(
                $"Failed To Open A Clip: Clip={fileName}, Error={exception.GetType().Name}"
            );
            Snackbar.Add("The clip could not be read and may be in use", Severity.Warning);
            Back();
            return;
        }

        if (token.IsCancellationRequested)
        {
            return;
        }

        if (clip is null || media is not { HasVideo: true, Duration: > 0 })
        {
            ShowMissing();
            return;
        }

        var metadata = ClipLibrary.MetadataOf(path);

        var wholeClip = metadata is { Cut: true } or { Shrunk: true }
            ? await Task.Run(() => ClipLibrary.WholeClipOf(path), token)
            : null;

        await PresentAsync(
            new LoadedClip(
                clip,
                media with
                {
                    FrameRate = metadata?.FrameRate ?? media.FrameRate,
                },
                path,
                metadata?.RangeOf(media.Duration) ?? TrimRange.Whole(media.Duration),
                metadata?.Box,
                wholeClip,
                opening,
                token
            ),
            seamless,
            listing
        );
    }

    private async Task ShowPacketsAsync(
        Task<PacketMap?> listing,
        string path,
        CancellationToken token
    )
    {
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
                _keepsVideo = KeepsVideoOf(path, _media);
                if (_attached)
                {
                    await JavaScript.CallAsync("letsClip.setFrames", packets.Times);
                }

                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or Win32Exception)
        { }
    }

    private async Task ShowCloudAsync(
        ClipInfo cloud,
        bool seamless,
        bool opening,
        CancellationToken token
    )
    {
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

        if (
            cloud.CloudLink is { } link
            && StreamCopies.PathOf(link) is var copy
            && File.Exists(copy)
        )
        {
            _streamCopy = (cloud.Path, DesktopShell.ThumbnailUrl(copy));
        }

        var details = ClipLibrary.DetailsOf(cloud.Path);
        await PresentAsync(
            new LoadedClip(
                cloud,
                media,
                cloud.Path,
                details?.RangeOf(cloud.Duration) ?? TrimRange.Whole(cloud.Duration),
                details?.Box,
                null,
                opening,
                token
            ),
            seamless
        );

        if (_streamCopy?.Path != cloud.Path)
        {
            _ = CopyStreamAsync(stalled: false);
        }
    }

    private async Task PresentAsync(
        LoadedClip loaded,
        bool seamless,
        Task<PacketMap?>? listing = null
    )
    {
        if (loaded.Token.IsCancellationRequested)
        {
            return;
        }

        if (!seamless)
        {
            Show(loaded);
            _ = LoadStripAsync(loaded.Path, loaded.Media.Duration, loaded.Token);
            if (listing is not null)
            {
                _ = ShowPacketsAsync(listing, loaded.Path, loaded.Token);
            }

            return;
        }

        var strip = Task.Run(
            () => ClipLibrary.EnsureStripAsync(loaded.Path, loaded.Media.Duration, loaded.Token),
            loaded.Token
        );
        var wave = loaded.Media.HasAudio
            ? await Task.Run(
                () => ClipLibrary.EnsureWaveAsync(loaded.Path, loaded.Media.Duration, loaded.Token),
                loaded.Token
            )
            : null;
        _loaded = loaded with
        {
            StripUrl = await strip is { } made ? DesktopShell.ThumbnailUrl(made) : null,
            WaveFile = wave,
        };
        _page ??= DotNetObjectReference.Create(this);
        await JavaScript.CallAsync("letsClip.transition", _page, nameof(ShowLoaded));
    }

    [JSInvokable]
    public void ShowLoaded()
    {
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
        (_clip, _media, _path) = (loaded.Clip, loaded.Media, loaded.Path);
        (_stripUrl, _range) = (loaded.StripUrl, loaded.Range);
        (_crop, _placeCrop) = (loaded.Crop, true);
        _cropping = loaded.Crop is not null || (_naming && _cropping);
        _wholeClip = loaded.WholeClip;
        VideoUrl =
            IsStreamed && _streamCopy is { } copy && copy.Path == loaded.Path
                ? copy.Url
                : DesktopShell.ClipUrl(loaded.Clip);
        _keepsVideo = KeepsVideoOf(loaded.Path, loaded.Media);
        _sound = ClipLibrary.DetailsOf(loaded.Path)?.Mix ?? new();
        _waveFile = loaded.WaveFile;
        if (loaded.Media.HasAudio && _waveFile is null)
        {
            _ = LoadWaveAsync(loaded.Path, loaded.Media.Duration, loaded.Token);
        }

        (_swapping, _naming, _playError, _paused) = (false, false, false, true);

        if (loaded.Opening)
        {
            _failedAt = double.NaN;
        }

        s_logger.Info(
            $"Opened A Clip: Clip={_loadedName}, Length={Formatter.FormatDuration(Duration)}, Picture={loaded.Media.Width} x {loaded.Media.Height}, Fps={loaded.Media.FrameRate:0}, From={Formatter.FormatDuration(_range.Start)}, To={Formatter.FormatDuration(_range.End)}"
        );
    }

    private static bool KeepsVideoOf(string path, MediaInfo media)
    {
        return ClipLibrary.DetailsOf(path) is not { } details
            || ClipExporter.KeepsVideo(media, !details.NoVideo, details.Mix);
    }

    private void ShowMissing()
    {
        (_clip, _media, _path, _stripUrl, VideoUrl) = (null, null, null, null, null);
        (_missing, _swapping, _naming) = (true, false, false);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _ = JavaScript.CallAsync("letsClip.land");
        }

        if (_clip?.ThumbnailPath is { } still && still != _tint)
        {
            _tint = still;
            _ = JavaScript.CallAsync("letsClip.tint", DesktopShell.ThumbnailUrl(still));
        }

        if (StripShown != _drawnStrip && !string.IsNullOrEmpty(_strip.Id))
        {
            _drawnStrip = StripShown;
            _ = JavaScript.CallAsync(
                "letsClip.showStrip",
                _strip,
                _drawnStrip,
                _stripUrl is null ? 1 : ClipLibrary.StripCells
            );
        }

        if (_waveFile != _drawnWave && !string.IsNullOrEmpty(_strip.Id))
        {
            _drawnWave = _waveFile;
            _ = JavaScript.CallAsync(
                "letsClip.showWave",
                _strip,
                _waveFile is null ? null : ClipLibrary.ReadWave(_waveFile)
            );
        }

        if (_placeCrop && _ready)
        {
            _placeCrop = false;
            _ = JavaScript.CallAsync("letsClip.placeCrop");
        }

        if (_closed || _attached || _swapping || _path is null || string.IsNullOrEmpty(_video.Id))
        {
            return;
        }

        _attached = true;
        _reference = DotNetObjectReference.Create(this);
        var opening = _opening;
        _opening = false;
        await JavaScript.CallAsync(
            "letsClip.attach",
            _video,
            VideoUrl,
            _playhead,
            _timeline,
            _reference,
            Duration,
            _range.Start,
            _range.End,
            _range.GapStart,
            _range.GapEnd,
            CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator,
            _media?.Packets?.Times ?? [],
            opening,
            _waits
        );
        await PlaySoundAsync();
    }

    private async Task DetachAsync(bool holdFrame = false)
    {
        if (!_attached)
        {
            return;
        }

        _attached = false;
        if (_dragging)
        {
            _dragging = false;
            _panel?.ShowLive(null, null);
        }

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
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        SaveNow();
    }

    private async Task LoadWaveAsync(string path, double duration, CancellationToken token)
    {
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
            _stripUrl = strip is null ? null : DesktopShell.ThumbnailUrl(strip);
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task TogglePlayAsync()
    {
        await JavaScript.CallAsync(_paused ? "letsClip.play" : "letsClip.pause");
    }

    private async Task DeleteAsync()
    {
        if (_path is not { } path || _clip is not { } clip)
        {
            return;
        }

        var kept = clip.CloudLink is not null;
        _paused = true;
        await DetachAsync(holdFrame: kept);
        Clips.DeleteLater(path, Snackbar, Clips.DeletedText(clip));

        if (!kept)
        {
            _path = null;
            Back();
        }
    }

    private IEnumerable<ClipMenu.Step> FileSteps()
    {
        var locked = Exporting || _swapping || Duplicating || Fetching;
        yield return IsStreamed
            ? new(
                ClipMenu.Place.Download,
                "Download to PC",
                EventCallback.Factory.Create(this, DownloadAsync),
                locked
            )
            : new(
                ClipMenu.Place.Duplicate,
                "Duplicate",
                EventCallback.Factory.Create(this, DuplicateAsync),
                locked
            );
        if (!IsStreamed && _wholeClip is not null && _clip is { CloudLink: null })
        {
            yield return new(
                ClipMenu.Place.Restore,
                "Restore Original",
                EventCallback.Factory.Create(this, RestoreOriginalAsync),
                locked
            );
        }

        if (_clip?.CloudLink is not null && Controller.Settings.CloudToken is not null)
        {
            yield return new(
                ClipMenu.Place.RemoveCloud,
                "Remove From Cloud",
                EventCallback.Factory.Create(this, RemoveCloudAsync),
                !CanRename
            );
        }

        if (!IsStreamed && _clip is { } clip)
        {
            yield return new(
                ClipMenu.Place.Delete,
                clip.DeleteText,
                EventCallback.Factory.Create(this, DeleteAsync),
                locked
            );
        }
    }

    private bool FileWorking()
    {
        return Duplicating
            || _restoring
            || _downloading
            || (_path is { } path && CloudAccount.IsRemoving(path));
    }

    private async Task DuplicateAsync()
    {
        if (_path is { } path && await Clips.DuplicateAsync(path, Snackbar))
        {
            Snackbar.Add("The copy is on the Clips page", Severity.Success);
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

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        _leaving?.Dispose();
        _ = JavaScript.CallAsync("letsClip.tint", [null]);
        Controller.Changed -= OnChanged;
        Controller.Exports.Changed -= OnWorkChanged;
        CloudAccount.DownloadsChanged -= OnWorkChanged;
        Clips.ClipsChanged -= OnClipsChanged;
        Controller.Library.Changed -= OnClipsChanged;
        Shell.WindowClosed -= OnWindowClosed;
        DialogService.DialogInstanceAddedAsync -= OnDialogShown;
        _saveTimer?.Dispose();
        EndClip();
        await DetachAsync();
        _page?.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed record LoadedClip(
        ClipInfo Clip,
        MediaInfo Media,
        string Path,
        TrimRange Range,
        CropBox? Crop,
        string? WholeClip,
        bool Opening,
        CancellationToken Token,
        string? StripUrl = null,
        string? WaveFile = null
    );
}
