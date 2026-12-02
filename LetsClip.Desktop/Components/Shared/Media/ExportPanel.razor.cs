using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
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

    // The Clip's Own Rows, Name And Recorded, Above The Export's
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // A Shorter Selection Or A Crop Is Saved Into The Clip
    [Parameter]
    public required Func<string, TrimRange, CropBox?, Task<bool>> SaveCut { get; set; }

    // The Clip's File Once A Typed Name Reached It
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

    // Video, The Game, Voice Chat Or Microphone Kept Or Left Out
    [Parameter]
    public EventCallback StreamsChanged { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    // Mid Drag The Page's Range Or Box, Drawn Here Alone
    private TrimRange? _liveRange;

    private TrimRange Range => _liveRange ?? KeptRange;

    private CropBox? Crop
    {
        get => field ?? KeptCrop;
        set;
    }

    private bool CanSaveCut => CanCut && (Range.CutsShort(Media.Duration) || IsCropped);

    private string SaveCutText =>
        !IsCropped ? "Save Cut"
        : IsCut ? "Save Cut and Crop"
        : "Save Crop";

    // What Was Fitted, Uploaded Or Put In The Cloud
    private ClipMetadata? _marks;
    private bool FittedFileThere { get; set; }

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

    private IEnumerable<string> ShownParts => s_partOrder.Where(part => Media.Parts.Contains(part));

    private bool WithAudio => Track is not null;

    // The Clip Itself Keeps Every Track, An Export One
    private int CopiedTracks =>
        OnlyCopies ? Media.AudioTrackCount
        : WithAudio ? 1
        : 0;

    // What Plays, Never A Cut's Hidden Pre-Roll, Unlisted The File's
    private double ClipBitsPerSecond =>
        Media.Packets is { } packets
            ? 8
                * (
                    (
                        SizeBudget.PictureBytes(packets, TrimRange.Whole(Media.Duration))
                        / Media.Duration
                    ) + (Media.AudioTrackCount * packets.AudioBytesPerSecond)
                )
            : Clip.SizeBytes * 8 / Media.Duration;

    // A Copy's Packets, Weighed Once Per Range, Sound And Picture
    private readonly Dictionary<(int Tracks, bool Video), long> _copies = [];
    private TrimRange? _copiedRange;

    // What The Budget Was Last Worked Out For
    private (ExportShape Shape, long CropBytes)? _budgetFor;

    private long CopyBytesOf(int tracks)
    {
        // Weighed From The Packets Once Per Range And Streams
        if (_copiedRange != Range)
        {
            _copiedRange = Range;
            _copies.Clear();
        }

        if (!_copies.TryGetValue((tracks, KeepsVideo), out var bytes))
        {
            bytes = ClipExporter.CopyBytes(Clip.SizeBytes, Media, Range, tracks, KeepsVideo);
            _copies[(tracks, KeepsVideo)] = bytes;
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
        : Exports.IsWaiting(Clip.Path) ? new("Waiting for Another Export", 0)
        : Exports.Progress;

    private bool IsCut => Range.CutsShort(Media.Duration);

    // Off With Its Sound As Recorded, An Export Just Copies
    // Its Own Frames And Sound, The Clip Itself Is Copied
    private bool OnlyCopies =>
        !IsCropped
        && KeepsVideo
        && !IsBalanced
        && (Media.HasSeparateTracks ? Track == 0 : WithAudio == Media.HasAudio);

    // Copied Either Way, A Crop Or Muted Sound Made First
    private string ExportText => IsCut ? "Save and Copy" : "Copy File";

    private bool CanExport => OnlyCopies ? !Busy && (!IsCut || CanSaveCut) : CanSend;

    // Any Valid Selection Fits Discord Or Uploads
    private bool CanSend => !IsExporting && !Busy && Range.IsValidFor(Media.Duration);

    // The Selection As Exports Read It, Keyed When Done
    private ExportChoice CurrentChoice()
    {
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

    private string Key => ClipExporter.KeyOf(CurrentChoice());

    private bool IsFitted => FittedFileThere && _marks?.Fitted == Key;

    // Already Under 20 MB, Nothing To Fit
    private bool FitsAlready => KeepsVideo && ExportBytes <= SizeBudget.ServerLimit * 1_000_000;

    private bool CanFit => CanSend && (IsFitted || !FitsAlready);

    private bool IsUploaded =>
        Controller.Settings.DiscordWebhook is { } webhook
        && _marks?.Uploaded == ClipExporter.KeyOf(CurrentChoice(), webhook);

    // One Cloud Copy Per Clip, Whatever Was Picked Since
    private string? CloudLink => Clip.CloudLink;

    private bool CloudFits => CloudUpload.Fits(Range.Length);

    // A Cut Selection Is Saved First, Then The Clip Goes Up Whole
    private bool CanCloud =>
        CloudLink is not null || (CanSend && CloudFits && (!IsCut || CanSaveCut));

    private string CloudText =>
        CloudLink is not null ? "Copy Link"
        : !CloudFits ? "Up to 30s"
        : "Cloud";

    private string CloudTip =>
        CloudLink is not null ? "Copy the Cloud Link"
        : IsCut ? "Save the Cut, Then Upload It to the Cloud"
        : "Upload to the Cloud";

    // Set While A Cut Saves, The Whole New Clip Then Uploads
    private bool _cloudAfterCut;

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

    // Ponytail: Never Above Its Source, Thin Foreign Sound Reads Low
    private long ExportBytes =>
        Budget is not { } budget
            ? CopyBytesOf(CopiedTracks)
            : Math.Min(budget.TypicalBytes, IsCropped ? CropBytes : CopyBytesOf(CopiedTracks));

    private string ClipSizeText => Formatter.FormatSize(Clip.SizeBytes);

    private string ExportSizeText => Formatter.FormatSize(ExportBytes);

    private string ClipResolutionText => Formatter.FormatResolution(Media.Width, Media.Height);

    // Sound Alone Has No Picture To Size
    private string ExportResolutionText =>
        !KeepsVideo ? NoneText : Formatter.FormatResolution(OutputSize.Width, OutputSize.Height);

    private string ClipFrameRateText => Formatter.FormatFrameRate(ClipFrameRate);

    // A Long Selection's Budget Can Lower The Frame Rate
    private double ExportFrameRate => Math.Min(ClipFrameRate, Budget?.FrameRate ?? ClipFrameRate);

    private string ExportFrameRateText =>
        !KeepsVideo ? NoneText : Formatter.FormatFrameRate(ExportFrameRate);

    // Encodes Take The Last Export's Pace, Copies A Moment
    private string ExportTimeText =>
        Budget is not null
            ? $"About {Formatter.FormatDuration(ClipExporter.EncodeSeconds((OutputSize.Width, OutputSize.Height, ExportFrameRate), ClipFrameRate, Range.Length, KeepsVideo, WithAudio))}"
            : $"About {Formatter.FormatDuration(ClipExporter.CopySeconds(ExportBytes))}";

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

    // Copies Keep The Clip's Rate, Opus Its Sound's, Encodes Theirs
    private string BitrateText =>
        Budget is not { } budget ? Formatter.FormatBitrate(CopyBitsPerSecond)
        : !KeepsVideo
            ? Formatter.FormatBitrate(Math.Min(budget.AudioBitsPerSecond, SoundBitsPerSecond))
        : Formatter.FormatBitrate(ExportBytes * 8 / Range.Length);

    // The Whole Clip's Rate, Less Each Stream Left Out
    private double CopyBitsPerSecond =>
        !KeepsVideo
            ? SoundBitsPerSecond * CopiedTracks
            : ClipBitsPerSecond - ((Media.AudioTrackCount - CopiedTracks) * SoundBitsPerSecond);

    // One Track's Measured Sound, The Usual Rate Unmeasured
    private double SoundBitsPerSecond =>
        Media.Packets is { } packets
            ? packets.AudioBytesPerSecond * 8
            : SizeBudget.AudioBitsPerSecond;

    // A Waiting Turn, Under The Rows
    private string? HintText =>
        OtherExporting ? "Another clip is exporting, this one waits its turn" : null;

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
        // Named For What It Holds, The Game Or App, Or Whole Windows
        var name = part switch
        {
            AudioTracks.Voice => "Discord and Other Voice Chat",
            // Without Voice Chat Apart, Its Track Holds All Of Windows
            AudioTracks.Game when ShownParts.Contains(AudioTracks.Voice) && Clip.Game is { } game =>
                game,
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

    private async Task SaveCutAsync()
    {
        var (range, crop) = (Range, IsCropped ? Crop : null);
        if (await SettledPath() is { } path)
        {
            await SaveCut(path, range, crop);
        }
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
            if (_cloudAfterCut)
            {
                _cloudAfterCut = false;
                _ = CloudAsync();
            }
        }
    }

    private string? _markedPath;
    private DateTime _markedWrite;

    private void ReadMarks()
    {
        (_markedPath, _markedWrite) = (Clip.Path, Clip.WrittenUtc);
        _marks = ClipLibrary.MetadataOf(Clip.Path);
        FittedFileThere =
            _marks is { Fitted: not null, Export: { } name }
            && ClipLibrary.ExportPathOf(Clip.Path, name) is { } file
            && File.Exists(file);
    }

    private async Task CopyAsync()
    {
        // A Cut Is Saved First, Then The Clip Is Copied
        var (range, cut) = (Range, IsCut);
        if (await SettledPath() is not { } path)
        {
            return;
        }

        if (!cut || await SaveCut(path, range, null))
        {
            DesktopShell.CopyFile(path, Snackbar);
        }
    }

    private async Task ExportAsync()
    {
        if (OnlyCopies)
        {
            await CopyAsync();
            return;
        }

        // Read Before A Rename Replaces This Panel
        var (cut, keepOriginal) = (IsCut, !Controller.Settings.DeleteOriginals);
        var (range, frameRate, track, video) = (Range, ClipFrameRate, Track, KeepsVideo);
        var (crop, cropBytes) = (IsCropped ? Crop : null, CropBytes);
        var (balance, soundName) = (Picked.Balance, ClipExporter.SoundNameOf(Media, Sound));
        var folder = Controller.Settings.ExportsDirectory;
        if (await SettledPath() is not { } path)
        {
            return;
        }

        // Made At Full Quality, Copied Once Ready, Even After Leaving
        var request = new ExportRequest(
            path,
            range,
            null,
            frameRate,
            track,
            folder,
            CopyWhenDone: true,
            Crop: crop,
            Video: video,
            Balance: balance,
            CropBytes: cropBytes,
            SoundName: soundName
        );
        _ = Exports.RunAsync(request, cut, keepOriginal);
    }

    private async Task<ExportChoice?> ChoiceAsync()
    {
        // Read Before A Rename Replaces This Panel
        var (range, crop, settings) = (Range, IsCropped ? Crop : null, Controller.Settings);
        if (await SettledPath() is not { } path)
        {
            return null;
        }

        return new ExportChoice(
            Clip with
            {
                Path = path,
            },
            Media,
            range,
            settings.ExportSound,
            settings.ExportVideo,
            crop,
            settings.ExportsDirectory
        );
    }

    private async Task FitAsync()
    {
        // Under 20 MB, Then Copied
        if (await ChoiceAsync() is not { } choice)
        {
            return;
        }

        var (copyNow, say) = Exports.Fit(choice);
        if (copyNow is not null)
        {
            DesktopShell.CopyFile(copyNow, Snackbar, FittedText);
        }
        else if (say is not null)
        {
            Snackbar.Add(say, Severity.Warning);
        }
    }

    private async Task UploadAsync()
    {
        // As It Is Or Fitted To The Channel, Then Posted
        if (
            await ChoiceAsync() is { } choice
            && Exports.Upload(choice, Controller.Settings) is { } say
        )
        {
            Snackbar.Add(say, Severity.Warning);
        }
    }

    private const string FittedText = "Fitted for Discord and copied, paste it anywhere";

    private async Task CloudAsync()
    {
        // Uploaded Before, Its Link Is Copied Again
        if (CloudLink is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
            return;
        }

        // Saved First, The Cut Clip Uploads Once It Shows Here
        if (IsCut)
        {
            var (range, crop, written) = (Range, IsCropped ? Crop : null, Clip.WrittenUtc);
            if (await SettledPath() is not { } path || !await SaveCut(path, range, crop))
            {
                return;
            }

            // Already Shown Here, Else Once It Arrives
            if (Clip.WrittenUtc == written)
            {
                _cloudAfterCut = true;
                return;
            }
        }

        if (
            Controller.Settings.CloudToken is not { } token
            || await ChoiceAsync() is not { } choice
        )
        {
            return;
        }

        if (Exports.Cloud(choice, token) is { } say)
        {
            Snackbar.Add(say, Severity.Warning);
        }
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
