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
    public required DesktopShell Shell { get; set; }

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
    private Action? _pendingVolume;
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

    // The Card It Came From, Until The Clip Is Read
    private ClipInfo? Listed => Clips.ListedAs(FileName);

    // The Clip's Own Picture Until Its Timeline's Are Made
    private string? StripShown =>
        _stripUrl
        ?? (
            (_clip ?? Listed)?.ThumbnailPath is { } still ? DesktopShell.ThumbnailUrl(still) : null
        );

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
    private bool _downloading;

    // The Clip And Its Details Before The Last Save, For Its Undo
    private (string Path, ClipMetadata Details, DateTimeOffset SavedAt)? _beforeSave;
    private Snackbar? _undo;

    // An Encoding Save's Cancel, Pressed In Its Progress
    private CancellationTokenSource? _saveCancel;

    // Questions Asked Over The Editor, Closed With The Window
    private readonly List<IDialogReference> _questions = [];

    // Streamed From The Cloud Until A Save Fetches It
    private bool _cloudOnly;

    // The Fetch That Brings This Clip Back, Asked Once
    private (string Path, Task<bool> Task)? _bringing;

    // A Handle Or The Crop Box Is Held
    private bool _dragging;

    private ExportProgress? _saving;
    private LoadedClip? _loaded;
    private DotNetObjectReference<ClipEditor>? _page;
    private bool _playError;

    // A Failed Play Was Tried Again, Since It Last Played
    private bool _retried;
    private bool _paused = true;
    private bool _autoPlay;
    private bool _muted;
    private double _volume;
    private TrimRange _range;

    // The Cut Button Shows The Frame, Off Until Pressed
    private bool _trimming;

    // The Export's Crop, Null Keeps The Whole Frame
    private CropBox? _crop;

    // Turned Off, The Box Fades Out Where It Was
    private CropBox? _fadingCrop;

    // The Crop Button Shows The Box, Off Until Pressed
    private bool _cropping;
    private bool _placeCrop;

    // Corners Size Freely, Sides Move One Edge
    private static readonly string[] s_cropGrips = ["nw", "ne", "sw", "se", "n", "e", "s", "w"];

    private IDisposable? _leaving;

    // The Still Whose Colours The Window Shows
    private string? _tint;

    // Mid Drag Only Its Numbers Follow
    private ExportPanel? _panel;

    private Timer? _saveTimer;

    // No Disk Read, The Loaded Clip Knows Its Write Time
    private string VideoUrl =>
        _clip is null
            ? Listed is { IsCloudOnly: false } listed
                ? DesktopShell.ClipUrl(listed)
                : ""
            : _cloudOnly && _streamCopy is { } copy && copy.Path == _path
                ? copy.Url
                : DesktopShell.ClipUrl(_clip);

    // A Cloud Clip's Copy Here, Fetched When Streaming Stalled
    private (string Path, string Url)? _streamCopy;

    private bool _copying;

    private string Title => _clip?.Title ?? "";

    // One Panel Per Opened Clip, Kept Through A Rename
    private string? _panelKey;

    private bool Renaming => _path is { } path && Clips.IsRenaming(path);

    // Its File Is Being Copied, Nothing May Replace Or Delete It
    private bool Duplicating => _path is { } path && Clips.IsDuplicating(path);

    // Fetched, Leaving The Cloud, Cut, Copied Or Retitled, The Name Waits
    private bool CanRename =>
        _clip is not null
        && !Exporting
        && !_swapping
        && !_cutting
        && !Fetching
        && !Renaming
        && !Duplicating
        && (
            _path is null || !(CloudAccount.IsDownloading(_path) || CloudAccount.IsRemoving(_path))
        );

    private string RecordedText =>
        _clip is { } clip ? Formatter.FormatDateTime(clip.RecordedAt) : "";

    private string SourceKind =>
        _clip?.Game is not { } source ? "Monitor"
        : Controller.IsApp(source) ? "App"
        : "Game";

    private string MuteTip => _muted ? "Unmute Preview" : "Mute Preview";

    private double Duration => _media?.Duration ?? 0;

    // The Side Panel Gives The Player Just The Clip's Width
    private double ClipAspect =>
        _media is { Width: > 0, Height: > 0 } media ? media.Width / (double)media.Height
        : Listed is { Width: > 0, Height: > 0 } listed ? listed.Width / (double)listed.Height
        : 16 / 9.0;

    // Its Export Reads The File, Nothing May Replace It
    private bool Exporting => Controller.Exports.IsExporting(_path);

    // A Cut Or Restore Swapping The File Locks Every Edit
    private bool Editable => _ready && !_swapping;

    // An Export Reads The File, Nothing Changes It Meanwhile
    private bool Changeable => Editable && !Exporting;

    private bool CanCrop => _ready && _media is not null && _keepsVideo;

    // The Clip's Own Pick, Told By The Panel
    private bool _keepsVideo = true;

    // A Clip Without Sound Has No Volume To Change
    private bool Audible => Editable && _media?.HasAudio == true;

    private string PlayTip => _paused ? "Play" : "Pause";

    private string TimelineClass => _ready ? "timeline" : "timeline loading";

    // Coming Back From The Cloud Behind A Save, Never Named
    private bool Fetching => _cloudOnly && _bringing is not null;

    protected override void OnInitialized()
    {
        // A Sign Out Elsewhere Takes The Cloud Buttons Away Too
        Controller.Changed += OnChanged;
        Controller.Exports.Changed += OnChanged;
        CloudAccount.DownloadsChanged += OnChanged;
        Clips.ClipsChanged += OnClipsChanged;
        Controller.Library.Changed += OnClipsChanged;
        Shell.WindowClosed += OnWindowClosed;
        DialogService.DialogInstanceAddedAsync += OnDialogShown;
        _leaving = NavigationManager.RegisterLocationChangingHandler(LiftPicture);
    }

    private ValueTask LiftPicture(LocationChangingContext context)
    {
        // Not Awaited, A Resting Page Would Hold The Way Back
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
        // Closing Leaves The Editor Like Going Back, Its Questions Unanswered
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
            // Moved Or Undone, The Same Clip Opens The Other Way
            // Gone Outside LetsClip Or From Another PC's Cloud, It Says So
            if (
                !_swapping
                && _bringing is null
                && !Renaming
                && _path is { } path
                && !Clips.IsDeleting(path)
                && (
                    (_clip?.CloudLink is not null && IsCloudOnly(path) != _cloudOnly)
                    || (IsCloudOnly(path) && ClipLibrary.CloudCardAt(path) is null)
                )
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

    private void OnChanged()
    {
        _ = InvokeAsync(() =>
        {
            if (Exporting)
            {
                ForgetUndo();
            }

            // An Upload Just Done Shows Its Link Here, A Disconnect Hides It
            if (!_cloudOnly && _clip is { } clip && _path is { } path)
            {
                var stored = ClipLibrary.MetadataOf(path);
                _clip = clip with
                {
                    CloudLink = Controller.Library.ShowsCloud ? stored?.CloudLink : null,
                    IsCloudBehind = stored?.CloudBehind == true,
                };
            }

            StateHasChanged();
        });
    }

    protected override async Task OnParametersSetAsync()
    {
        // A Rename Or The Export Chip Opens Another Clip Here
        if (FileName != _loadedName)
        {
            (_loadedName, _panelKey) = (FileName, FileName);
            await LoadAsync(opening: true);
        }
    }

    private async Task LoadAsync(bool opening, bool play = false)
    {
        // The Clip On Screen Stays Until The Next Is Ready
        var seamless = _clip is not null;
        _swapping = seamless;
        _autoPlay = opening || play;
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

        // Where The Cards Are, Videos While The Picked Folder Is Gone
        var path = Path.Combine(Controller.Library.ShownFolder, fileName);
        if (opening)
        {
            // Every Visit Starts Anew, From The Clip As Saved
            await Task.Run(() => ClipLibrary.StartPicks(path), CancellationToken.None);
        }

        // A Cloud Clip Streams Until A Save Fetches It
        if (IsCloudOnly(path) && ClipLibrary.CloudCardAt(path) is { } cloud)
        {
            await ShowCloudAsync(cloud, seamless, opening, token);
            return;
        }

        var clip = await Task.Run(() => Controller.Library.GetAsync(path, token), token);

        // A Rename Keeps The Same Bytes, Already Read
        var media =
            clip is not null
            && !_cloudOnly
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
            s_logger.Warn(
                $"Failed To Open A Clip: Clip={fileName}, Error={exception.GetType().Name}"
            );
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

        // Window Clips Keep Their Capture Rate, Probes Read Low
        var metadata = ClipLibrary.MetadataOf(path);

        // A Cut's Whole Clip, Not Behind A Hidden Link
        var wholeClip =
            metadata is { Cut: true } or { Shrunk: true }
            && (metadata.CloudLink is null || Controller.Library.ShowsCloud)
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
                _keepsVideo = KeepsVideoOf(path, _media);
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
        // Its Details, With Pictures From Here Or The Cloud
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

        // Fetched Here Before, A Copy Plays At Once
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
                token,
                CloudOnly: true
            ),
            seamless
        );

        // Where Streams Stalled Before, The Copy Is Fetched At Once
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
        // Another Clip Opened Meanwhile, This One Is Dropped
        if (loaded.Token.IsCancellationRequested)
        {
            return;
        }

        // Shown At Once, Its Strip And Packets Land When Made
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

        // Replacing A Clip, Its Timeline Is Ready Before Anything Changes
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
        (_stripUrl, _range) = (loaded.StripUrl, loaded.Range);
        (_crop, _cropping, _placeCrop) = (loaded.Crop, loaded.Crop is not null, true);
        (_wholeClip, _cloudOnly) = (loaded.WholeClip, loaded.CloudOnly);
        _trimming = loaded.Range.WithoutGap() != TrimRange.Whole(loaded.Media.Duration);
        _keepsVideo = KeepsVideoOf(loaded.Path, loaded.Media);
        _waveFile = loaded.WaveFile;
        if (loaded.Media.HasAudio && _waveFile is null)
        {
            _ = LoadWaveAsync(loaded.Path, loaded.Media.Duration, loaded.Token);
        }

        (_swapping, _playError, _paused) = (false, false, true);

        // Opens At The Last Level, A Cut Keeps Its Own, A New Clip Retries
        if (loaded.Opening)
        {
            var settings = Controller.Settings;
            (_muted, _volume) = (settings.PlayerMuted, settings.PlayerVolume);
            _retried = false;
        }

        s_logger.Info(
            $"Opened A Clip: Clip={_loadedName}, Length={Formatter.FormatDuration(Duration)}, Picture={loaded.Media.Width} x {loaded.Media.Height}, Fps={loaded.Media.FrameRate:0}, From={Formatter.FormatDuration(_range.Start)}, To={Formatter.FormatDuration(_range.End)}"
        );
    }

    private static bool KeepsVideoOf(string path, MediaInfo media)
    {
        // The Clip's Own Picks, Silent Parts Read Once Listed
        return ClipLibrary.DetailsOf(path) is not { } details
            || ClipExporter.KeepsVideo(media, !details.NoVideo, details.Mix);
    }

    private void ShowMissing()
    {
        (_clip, _media, _path, _stripUrl) = (null, null, null, null);
        (_missing, _swapping) = (true, false);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // The Pressed Card's Picture Grows Into The Player
        if (firstRender)
        {
            _ = JavaScript.CallAsync("letsClip.land");
        }

        // The Window Takes The Clip's Colours
        if (_clip?.ThumbnailPath is { } still && still != _tint)
        {
            _tint = still;
            _ = JavaScript.CallAsync("letsClip.tint", DesktopShell.ThumbnailUrl(still));
        }

        // Each New Strip Fades Over The Last
        if (StripShown != _drawnStrip && !string.IsNullOrEmpty(_strip.Id))
        {
            _drawnStrip = StripShown;
            await JavaScript.CallAsync(
                "letsClip.showStrip",
                _strip,
                _drawnStrip,
                _stripUrl is null ? 1 : ClipLibrary.StripCells
            );
        }

        // The Sound's Outline Joins The Strip Whenever It Is Ready
        if (_waveFile != _drawnWave && !string.IsNullOrEmpty(_strip.Id))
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
            Duration,
            _range.Start,
            _range.End,
            _range.GapStart,
            _range.GapEnd,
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
        // Its Loads Stop And What Waits Is Written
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
            // A Strip That Failed Leaves The Clip's Picture
            _stripUrl = strip is null ? null : DesktopShell.ThumbnailUrl(strip);
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task TogglePlayAsync()
    {
        await JavaScript.CallAsync(_paused ? "letsClip.play" : "letsClip.pause");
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
        (_muted, _volume) = (muted, volume);
        await JavaScript.CallAsync("letsClip.setVolume", volume, muted);

        // The Next Clip Opens At This Level
        Volatile.Write(ref _pendingVolume, () =>
            Controller.UpdateSettings(settings =>
                settings with
                {
                    PlayerMuted = muted,
                    PlayerVolume = volume,
                }
            )
        );
        SaveSoon();
    }

    private async Task DeleteAsync()
    {
        if (_path is not { } path || _clip is not { } clip)
        {
            return;
        }

        // The Preview Lets Go, Its Frame Held While The Cloud Copy Comes
        var kept = clip.CloudLink is not null;
        _paused = true;
        await DetachAsync(holdFrame: kept);
        Clips.DeleteLater(path, Snackbar, Clips.DeletedText(clip));

        // A Clip In The Cloud Stays Open, Played From There
        if (!kept)
        {
            _path = null;
            Back();
        }
    }

    // Pressed In The Panel, Each Draws The Editor Too
    private IEnumerable<ExportPanel.MenuStep> DrawnSteps =>
        FileSteps()
            .Select(step =>
                step with
                {
                    Press = () => EventCallback.Factory.Create(this, step.Press).InvokeAsync(),
                }
            );

    // After The Sharing Steps In The Menu, Removals Last
    private IEnumerable<ExportPanel.MenuStep> FileSteps()
    {
        var locked = Exporting || _swapping || Duplicating || Fetching;
        if (_cloudOnly)
        {
            yield return new(
                "Download to PC",
                Icons.Material.Rounded.Download,
                DownloadAsync,
                Disabled: locked
            );
        }
        else
        {
            yield return new(
                "Duplicate",
                Icons.Material.Rounded.FileCopy,
                DuplicateAsync,
                Disabled: locked
            );
            if (_wholeClip is not null && _clip is { CloudLink: null })
            {
                yield return new(
                    "Restore Original",
                    Icons.Material.Rounded.Restore,
                    RestoreOriginalAsync,
                    Disabled: locked
                );
            }
        }

        if (_clip?.CloudLink is not null && Controller.Settings.CloudToken is not null)
        {
            yield return new(
                "Remove From Cloud",
                Icons.Material.Rounded.CloudOff,
                RemoveCloudAsync,
                Danger: true,
                Disabled: !CanRename
            );
        }

        if (!_cloudOnly && _clip is { } clip)
        {
            yield return new(
                clip.DeleteText,
                Icons.Material.Rounded.Delete,
                DeleteAsync,
                Danger: true,
                Disabled: locked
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
        // The Copy Shows On Clips, This One Stays Open
        if (_path is { } path && await Clips.DuplicateAsync(path, Snackbar))
        {
            Snackbar.Add("Duplicated, the copy is on the Clips page", Severity.Success);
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
        // Writes A Pending Trim, Then Lets Go Of The File
        _closed = true;
        _leaving?.Dispose();
        _ = JavaScript.CallAsync("letsClip.tint", [null]);
        ForgetUndo();
        Controller.Changed -= OnChanged;
        Controller.Exports.Changed -= OnChanged;
        CloudAccount.DownloadsChanged -= OnChanged;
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
        bool CloudOnly = false,
        string? StripUrl = null,
        string? WaveFile = null
    );
}
