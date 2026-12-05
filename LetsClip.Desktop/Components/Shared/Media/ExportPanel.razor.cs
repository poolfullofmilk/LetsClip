using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ExportPanel : IDisposable
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    [Parameter]
    public required TrimRange KeptRange { get; set; }

    [Parameter]
    public required MediaInfo Media { get; set; }

    // The Clip's Own Rows, Source And Recorded, Above The Export's
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // A Shorter Selection Or Crop Is Saved Into The Clip
    [Parameter]
    public required Func<string, TrimRange, CropBox?, Task<bool>> SaveCut { get; set; }

    // Sound Or Picture Left Out, Made Anew Into The Clip
    [Parameter]
    public required Func<ExportRequest, Task<bool>> SaveSelection { get; set; }

    // The Typed Name, Kept Once Save Or Upload Is Pressed
    [Parameter]
    public required Func<string, Task<bool>> Rename { get; set; }

    // The Clip's File, Fetched First When Only In The Cloud
    [Parameter]
    public required Func<Task<string?>> SettledPath { get; set; }

    // The Clip Is Being Replaced, Nothing May Read It
    [Parameter]
    public bool Busy { get; set; }

    // A Ready Player And No Export Running
    [Parameter]
    public bool CanCut { get; set; }

    // The Cut Is Being Written, Its Button Spins
    [Parameter]
    public bool Cutting { get; set; }

    // A Crop Being Saved, Shown Like An Export
    [Parameter]
    public ExportProgress? Saving { get; set; }

    // The Crop's Place And Size, Null Keeps The Whole Frame
    [Parameter]
    public CropBox? KeptCrop { get; set; }

    // Video, Game, Voice Chat Or Microphone Kept Or Left Out
    [Parameter]
    public EventCallback StreamsChanged { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    // Mid Drag The Page's Range Or Box, Drawn Here Alone
    private TrimRange? _liveRange;

    private TrimRange Range => _liveRange ?? KeptRange;

    private CropBox? Crop
    {
        get => field ?? KeptCrop;
        set;
    }

    private bool CanSaveCut => CanCut && (IsCut || IsCropped || NamePending);

    private string SaveCutText =>
        NamePending && (IsCut || IsCropped) ? "Save Changes"
        : NamePending ? "Save Name"
        : !IsCropped ? "Save Cut"
        : IsCut ? "Save Cut and Crop"
        : "Save Crop";

    // Typed Here, The Clip Keeps It Once Saved
    private string? _name;

    private string NameText => _name ?? Clip.Title;

    private bool NamePending =>
        _name is not null && Clip.CustomTitleFrom(_name) != Clip.CustomTitle;

    private void SetName(string typed)
    {
        _name = typed;
    }

    private async Task<bool> RenameNowAsync()
    {
        // Nothing Typed, Nothing To Do
        if (!NamePending)
        {
            return true;
        }

        var renamed = await Rename(_name!);
        if (renamed)
        {
            _name = null;
        }

        return renamed;
    }

    // What Was Uploaded
    private ClipMetadata? _marks;

    private ExportRunner Exports => Controller.Exports;

    // A Crop That Changes The Frame, While A Picture Stays
    private bool IsCropped =>
        Crop is { } crop && KeepsVideo && crop.Changes(Media.Width, Media.Height);

    private bool KeepsVideo =>
        ClipExporter.KeepsVideo(Media, Controller.Settings.ExportVideo, Sound);

    // The Frame An Export Starts From, Cropped Or Whole
    private (int Width, int Height) Frame =>
        IsCropped && Crop!.PixelsOf(Media.Width, Media.Height) is var (width, height, _, _)
            ? (width, height)
            : (Media.Width, Media.Height);

    // The Selection As The Size Budget Reads It
    private ExportShape Shape =>
        new(Range.Length, Frame.Width, Frame.Height, ClipFrameRate, WithAudio, KeepsVideo);

    private SoundMix Sound => Controller.Settings.ExportSound;

    // One Track Copied, Or Parts Mixed Anew At Their Levels
    private (int? Track, IReadOnlyList<SoundPick>? Balance) Picked =>
        ClipExporter.SoundOf(Media, Sound);

    private bool IsBalanced => Picked.Balance is not null;

    private int? Track => Picked.Track;

    // Game, Voice Chat Then Microphone, The Order The Row Shows
    private static readonly string[] s_partOrder =
    [
        AudioTracks.Game,
        AudioTracks.Voice,
        AudioTracks.Microphone,
    ];

    // Only Parts That Hold Sound, Silent Voice Chat Hidden
    private IEnumerable<string> ShownParts =>
        s_partOrder.Where(part => Media.HeardParts.Contains(part));

    private bool WithAudio => Track is not null;

    private IReadOnlyList<int> AllTracks => [.. Enumerable.Range(0, Media.AudioTrackCount)];

    // The Clip Itself Keeps Every Track, An Export One
    private IReadOnlyList<int> CopiedTracks =>
        OnlyCopies ? AllTracks
        : Track is { } track ? [track]
        : [];

    // What Plays, Never A Cut's Hidden Pre-Roll, Unlisted The File's
    private double ClipBitsPerSecond =>
        Media.Packets is { } packets
            ? (
                8
                * SizeBudget.PictureBytes(packets, TrimRange.Whole(Media.Duration))
                / Media.Duration
            ) + SoundBitsOf(AllTracks)
            : Clip.SizeBytes * 8 / Media.Duration;

    // A Copy's Packets, Weighed Once Per Range, Sound And Picture
    private readonly Dictionary<(string Tracks, bool Video), long> _copies = [];
    private (TrimRange Range, MediaInfo Media)? _copiedFrom;

    // What The Budget Was Last Worked Out For
    private (ExportShape Shape, long CropBytes)? _budgetFor;

    private long CopyBytesOf(IReadOnlyList<int> tracks)
    {
        // Weighed Once Per Range, Streams And File
        if (
            _copiedFrom is not ({ } range, { } media)
            || range != Range
            || !ReferenceEquals(media, Media)
        )
        {
            _copiedFrom = (Range, Media);
            _copies.Clear();
        }

        var key = (string.Join(',', tracks), KeepsVideo);
        if (!_copies.TryGetValue(key, out var bytes))
        {
            bytes = ClipExporter.CopyBytes(Clip.SizeBytes, Media, Range, tracks, KeepsVideo);
            _copies[key] = bytes;
        }

        return bytes;
    }

    public void ShowLive(TrimRange? range, CropBox? crop)
    {
        // Only The Numbers Follow A Drag, Never The Whole Editor
        (_liveRange, Crop) = (range, crop);
        StateHasChanged();
    }

    private bool IsExporting => Exports.IsExporting(Clip.Path);

    // Another Clip's Export Runs, This One Would Wait Its Turn
    private bool OtherExporting => Exports.Running is not null && !IsExporting;

    private ExportProgress? ShownProgress =>
        Saving is not null ? Saving
        : !IsExporting ? null
        : Exports.IsWaiting(Clip.Path) ? new("Waiting for Another Clip", 0)
        : Exports.Progress;

    private bool IsCut => Range.CutsShort(Media.Duration);

    // The Picture Kept And Every Sound Part As Recorded
    private bool IsAsRecorded =>
        KeepsVideo
        && !IsBalanced
        && (Media.HasSeparateTracks ? Track == 0 : WithAudio == Media.HasAudio);

    // Its Own Frames And Sound, The Clip Itself Is Copied
    private bool OnlyCopies => !IsCropped && IsAsRecorded;

    // A Cut Saves Its Crop Too, Then Copies The Clip
    private bool CopiesClip => OnlyCopies || (IsCut && IsAsRecorded);

    // Copied Either Way, A Crop Or Muted Sound Made First
    private string ExportText => IsCut ? "Save and Copy" : "Copy File";

    private bool CanExport => CopiesClip ? !Busy && (!IsCut || CanSaveCut) : CanSend;

    // Any Valid Selection Fits Discord Or Uploads
    private bool CanSend => !IsExporting && !Busy && Range.IsValidFor(Media.Duration);

    private ExportChoice CurrentChoice()
    {
        // The Selection As Exports Read It, Keyed When Done
        return new(
            Clip,
            Media,
            Range,
            Sound,
            Controller.Settings.ExportVideo,
            IsCropped ? Crop : null,
            Controller.Settings.ExportsDirectory
        );
    }

    // The Connected Channel Gets It, Fitted When Too Big
    private bool IsSentToDiscord =>
        Controller.Settings.DiscordWebhook is { } webhook
        && _marks?.Uploaded == ClipExporter.KeyOf(CurrentChoice(), webhook);

    private string DiscordText => IsSentToDiscord ? "Upload to Discord Again" : "Upload to Discord";

    // One Cloud Copy Per Clip, A Changed Clip Replaces It
    private string? CloudLink => Clip.CloudLink;

    private bool CloudFits => CloudUpload.Fits(Range.Length);

    // Any Change Is Saved Into The Clip Before The Upload
    private bool SavesFirst => IsCut || IsCropped || !IsAsRecorded;

    // The Cloud Holds It As Shown, Its Link Is Shared
    private bool IsInCloud =>
        CloudLink is not null && !Clip.IsCloudBehind && !SavesFirst && !NamePending;

    private bool CanCloud =>
        IsInCloud || (CanSend && CloudFits && KeepsVideo && (!SavesFirst || CanCut));

    // What A Press Does, A Save First Said Too
    private string CloudText =>
        IsInCloud ? "Copy Cloud Link"
        : !KeepsVideo ? "Cloud Needs Video"
        : !CloudFits ? "Cloud Takes Up to 30s"
        : SavesFirst ? "Save and Upload to Cloud"
        : "Upload to Cloud";

    // A Rename Or Save Lands First, Then It Goes On
    private bool _cloudAfterChange;
    private bool _cloudSaved;

    // This Clip's Job Is A Send, Exported Or Waiting
    private bool IsSending => Exports.RequestOf(Clip.Path)?.Send is not null;

    private (int Width, int Height) OutputSize =>
        Budget is { } budget
            ? ClipExporter.OutputSize(Frame.Width, Frame.Height, budget.Lines)
            : Frame;

    private double ClipFrameRate => ClipExporter.FrameRateOf(Media, planned: false);

    // Null For An Exact Copy, Crops Keep Bits Per Pixel
    private ExportBudget? Budget
    {
        get
        {
            // Every Row Reads It, Only New Inputs Work It Out
            var key = (Shape, CropBytes);
            if (key != _budgetFor)
            {
                _budgetFor = key;
                field = IsCropped ? SizeBudget.Keep(key.CropBytes / 1e6, key.Shape) : null;
            }

            return field;
        }
    }

    private long CropBytes =>
        IsCropped ? ClipExporter.CropBytes(Clip.SizeBytes, Media, Range, Crop!, WithAudio) : 0;

    // A Crop's Encode Size, Mixed Sound At The Usual Rate
    private long ExportBytes =>
        Budget is { } budget ? budget.TypicalBytes
        : IsBalanced ? CopyBytesOf([]) + (long)(KeptSoundBits / 8 * Range.Length)
        : CopyBytesOf(CopiedTracks);

    private string ClipSizeText => Formatter.FormatSize(Clip.SizeBytes);

    private string ExportSizeText => Formatter.FormatSize(ExportBytes);

    private string ClipResolutionText => Formatter.FormatResolution(Media.Width, Media.Height);

    // Sound Alone Has No Picture To Size
    private string ExportResolutionText =>
        !KeepsVideo ? NoneText : Formatter.FormatResolution(OutputSize.Width, OutputSize.Height);

    private const string NoneText = "None";

    private string ProgressText(ExportProgress progress)
    {
        // The Percent, Then The Time Left Once Its Pace Shows
        var percent = $"{progress.Fraction * 100:0}%";
        return Exports.LeftText is { } left && IsExporting && !Exports.IsWaiting(Clip.Path)
            ? $"{percent} · {left}"
            : percent;
    }

    private string ClipBitrateText => Formatter.FormatBitrate(ClipBitsPerSecond);

    // Copies Keep The Clip's Rate, A Crop's Encode Its Own
    private string BitrateText =>
        Formatter.FormatBitrate(
            Budget is null ? CopyBitsPerSecond : ExportBytes * 8 / Range.Length
        );

    // The Whole Clip's Rate, Less Each Stream Left Out
    private double CopyBitsPerSecond =>
        !KeepsVideo ? KeptSoundBits : ClipBitsPerSecond - SoundBitsOf(AllTracks) + KeptSoundBits;

    private double KeptSoundBits =>
        IsBalanced ? SizeBudget.AudioBitsPerSecond : SoundBitsOf(CopiedTracks);

    private double SoundBitsOf(IReadOnlyList<int> tracks)
    {
        // Each Track's Measured Sound, The Usual Rate Unmeasured
        return Media.Packets is { } packets
            ? 8 * tracks.Sum(track => SizeBudget.TrackBytesPerSecond(packets, track))
            : tracks.Count * SizeBudget.AudioBitsPerSecond;
    }

    // A Waiting Turn, Under The Rows
    private string? HintText =>
        OtherExporting ? "Another clip is being made, this one waits its turn" : null;

    private async Task SetStreamsAsync(Func<UserSettings, UserSettings> change)
    {
        // Remembered, And The Player's Crop Box Follows
        Controller.UpdateSettings(change);
        await StreamsChanged.InvokeAsync();
    }

    // Leaving Out The Video Needs Sound To Keep
    private bool VideoLocked => IsExporting || Busy || (KeepsVideo && !WithAudio);

    private bool SoundLocked(string part)
    {
        // Without Video, The Last Sound Part Stays
        return IsExporting
            || Busy
            || (!KeepsVideo && ClipExporter.SoundOf(Media, Toggled(part)).Track is null);
    }

    private SoundMix Toggled(string part)
    {
        var sound = Sound;
        return part switch
        {
            AudioTracks.Microphone => sound with { Microphone = !sound.Microphone },
            AudioTracks.Voice => sound with { Voice = !sound.Voice },
            _ => sound with { Game = !sound.Game },
        };
    }

    private bool Slides(string part)
    {
        // A Slider Rises Only While Another Part Is Kept
        return ShownParts.Any(other => other != part && Sound.Keeps(other));
    }

    private string VolumeText(string part)
    {
        // Named For What It Holds, Game, App Or Whole Windows
        var name = part switch
        {
            AudioTracks.Voice => "Discord and Other Voice Chat",
            // Without Voice Chat Apart, Its Track Holds All Of Windows
            AudioTracks.Game
                when Media.Parts.Contains(AudioTracks.Voice) && Clip.Game is { } game => game,
            AudioTracks.Game => "System Audio",
            _ => part,
        };
        return Sound.Keeps(part) ? $"Mute {name}" : $"Unmute {name}";
    }

    private static string? PartIcon(string part, bool on)
    {
        // The Game Keeps The Speaker, Its Level Drawn In It
        return part switch
        {
            AudioTracks.Microphone => on
                ? Icons.Material.Rounded.Mic
                : Icons.Material.Rounded.MicOff,
            AudioTracks.Voice => on
                ? Icons.Material.Rounded.Headset
                : Icons.Material.Rounded.HeadsetOff,
            _ => null,
        };
    }

    private Task ToggleVideo() =>
        SetStreamsAsync(settings => settings with { ExportVideo = !KeepsVideo });

    private Task TogglePartAsync(string part) =>
        SetStreamsAsync(settings => WithPart(settings, part, !Sound.Keeps(part), null));

    private Task SetLevelAsync(string part, double level) =>
        SetStreamsAsync(settings => WithPart(settings, part, level > 0, level > 0 ? level : null));

    private static UserSettings WithPart(
        UserSettings settings,
        string part,
        bool kept,
        double? level
    )
    {
        // Sliding To Zero Mutes, The Last Level Stays For Unmuting
        return part switch
        {
            AudioTracks.Microphone => settings with
            {
                ExportMicrophone = kept,
                ExportMicrophoneVolume = level ?? settings.ExportMicrophoneVolume,
            },
            AudioTracks.Voice => settings with
            {
                ExportVoice = kept,
                ExportVoiceVolume = level ?? settings.ExportVoiceVolume,
            },
            _ => settings with
            {
                ExportAudio = kept,
                ExportGameVolume = level ?? settings.ExportGameVolume,
            },
        };
    }

    private const string SaveQuestion =
        "The clip keeps only what is selected, the rest goes to the Recycle Bin";

    private async Task SaveCutAsync()
    {
        // Said Here Alone, Copy And Upload Say Their Own
        var saved =
            !IsCropped ? "the cut"
            : IsCut ? "the cut and crop"
            : "the crop";

        // Asked First, A Streamed Clip's File Comes Back After
        if (IsCut || IsCropped)
        {
            if (
                !await ConfirmSaveAsync()
                || await SettledPath() is not { } path
                || !await SaveCut(path, Range, IsCropped ? Crop : null)
            )
            {
                return;
            }

            Snackbar.Add($"Saved {saved}", Severity.Success);
        }

        // The Name Last, The Cut Already In Place
        await RenameNowAsync();
    }

    private Task<bool> ConfirmSaveAsync()
    {
        // The Rest Goes To The Bin, Where Restore Finds It
        return YesNoDialog.ConfirmAsync(DialogService, SaveCutText, SaveQuestion);
    }

    protected override void OnInitialized()
    {
        ReadMarks();
        Exports.Changed += OnExportsChanged;
        Exports.Progressed += OnExportsChanged;
        Exports.Finished += OnExportFinished;
    }

    private void OnExportsChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnExportFinished(ExportOutcome outcome)
    {
        _ = InvokeAsync(() =>
        {
            // What Finished Shows Done Here
            ReadMarks();
            StateHasChanged();
        });
    }

    protected override void OnParametersSet()
    {
        // Another Clip Or A Cut, Its Own Marks
        if (_marks is null || _markedPath != Clip.Path || _markedWrite != Clip.WrittenUtc)
        {
            ReadMarks();
            if (_cloudAfterChange)
            {
                var saved = _cloudSaved;
                (_cloudAfterChange, _cloudSaved) = (false, false);
                _ = CloudAsync(asked: true, saved);
            }
        }
    }

    private string? _markedPath;
    private DateTime _markedWrite;

    private void ReadMarks()
    {
        (_markedPath, _markedWrite) = (Clip.Path, Clip.WrittenUtc);
        _marks = ClipLibrary.MetadataOf(Clip.Path);
    }

    private async Task ExportAsync()
    {
        // Asked First, A Streamed Clip's File Comes Back After
        var cut = IsCut;
        if ((cut && !await ConfirmSaveAsync()) || await SettledPath() is not { } path)
        {
            return;
        }

        // Saved First With Its Crop, Then The Clip Is Copied
        if (CopiesClip)
        {
            if (!cut || await SaveCut(path, Range, IsCropped ? Crop : null))
            {
                DesktopShell.CopyFile(path, Snackbar);
            }

            return;
        }

        // Made At Full Quality, Copied Once Ready, Even After Leaving
        _ = Exports.RunAsync(RequestOf(path), cut);
    }

    private ExportRequest RequestOf(string path)
    {
        // The Selection As Shown, Its Crop And Sound
        return new ExportRequest(
            path,
            Range,
            null,
            ClipFrameRate,
            Track,
            Controller.Settings.ExportsDirectory,
            Crop: IsCropped ? Crop : null,
            Video: KeepsVideo,
            Balance: Picked.Balance,
            CropBytes: CropBytes
        );
    }

    private async Task DiscordAsync()
    {
        // A Streamed Clip's File Comes Back First
        if (await SettledPath() is not null)
        {
            SendToDiscord(Exports, CurrentChoice(), Controller.Settings, Snackbar);
        }
    }

    public static void SendToDiscord(
        ExportRunner exports,
        ExportChoice choice,
        UserSettings settings,
        ISnackbar snackbar
    )
    {
        // As It Is Or Fitted, Any Warning Said At Once
        if (exports.Discord(choice, settings) is { } say)
        {
            snackbar.Add(say, Severity.Warning);
        }
    }

    private Task CloudAsync()
    {
        return CloudAsync(asked: false);
    }

    private async Task CloudAsync(bool asked, bool saved = false)
    {
        // The Cloud Holds This Clip, Its Link Is Copied Again
        if (IsInCloud && CloudLink is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
            return;
        }

        // Asked Once, Each Thing The Press Changes On A Line
        var saves = SavesFirst && !saved;
        string?[] changes =
        [
            saves ? SaveQuestion : null,
            CloudLink is not null && (saves || Clip.IsCloudBehind)
                ? CloudUpload.ReplacesText
                : null,
        ];
        if (
            !asked
            && changes.OfType<string>().ToList() is { Count: > 0 } lines
            && !await YesNoDialog.ConfirmAsync(DialogService, CloudText, string.Join('\n', lines))
        )
        {
            return;
        }

        // The Name First, The Press Goes On Under It
        if (NamePending)
        {
            _cloudAfterChange = true;
            if (!await RenameNowAsync())
            {
                _cloudAfterChange = false;
            }

            return;
        }

        // A Streamed Clip's File Comes Back Only Now
        if (Clip.IsCloudOnly && await SettledPath() is null)
        {
            return;
        }

        // Saved First, The Changed Clip Uploads Once It Shows Here
        if (saves)
        {
            var (range, crop, written) = (Range, IsCropped ? Crop : null, Clip.WrittenUtc);

            // Another Clip Opened Meanwhile, The Press Does Nothing
            if (
                await SettledPath() is not { } path
                || path != Clip.Path
                || !await (IsAsRecorded ? SaveCut(path, range, crop) : SaveSelectionAsync(path))
            )
            {
                return;
            }

            // Already Shown Here, Else Once It Arrives
            if (Clip.WrittenUtc == written)
            {
                (_cloudAfterChange, _cloudSaved) = (true, true);
                return;
            }
        }

        var seconds = Clip.Duration;
        if (
            Controller.Settings.CloudToken is { } token
            && await SettledPath() is { } settled
            && Exports.Cloud(settled, seconds, token) is { } say
        )
        {
            Snackbar.Add(say, Severity.Warning);
        }
    }

    private async Task<bool> SaveSelectionAsync(string path)
    {
        // The Clip Holds The Picks Now, Every Part Shows Kept
        if (!await SaveSelection(RequestOf(path)))
        {
            return false;
        }

        await SetStreamsAsync(settings =>
            settings with
            {
                ExportVideo = true,
                ExportAudio = true,
                ExportVoice = true,
                ExportMicrophone = true,
            }
        );
        return true;
    }

    private void Cancel()
    {
        Exports.Cancel(Clip.Path);
    }

    public void Dispose()
    {
        Exports.Changed -= OnExportsChanged;
        Exports.Progressed -= OnExportsChanged;
        Exports.Finished -= OnExportFinished;
        GC.SuppressFinalize(this);
    }
}
