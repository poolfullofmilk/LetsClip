using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Look.Components;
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

    // The Clip's File, Fetched First When Only In The Cloud
    [Parameter]
    public required Func<Task<string?>> SettledPath { get; set; }

    // The Clip Is Being Replaced, Nothing May Read It
    [Parameter]
    public bool Busy { get; set; }

    // A Ready Player And No Export Running
    [Parameter]
    public bool CanCut { get; set; }

    // The File Is Written, Fetched Or Renamed, Saves Wait
    [Parameter]
    public bool Cutting { get; set; }

    // Says What Was Saved, Beside Its Undo
    [Parameter]
    public EventCallback<string> Saved { get; set; }

    // A Crop Being Saved, Shown Like An Export
    [Parameter]
    public ExportProgress? Saving { get; set; }

    // The Crop's Place And Size, Null Keeps The Whole Frame
    [Parameter]
    public CropBox? KeptCrop { get; set; }

    // Video, Game, Voice Chat Or Microphone Kept Or Left Out
    [Parameter]
    public EventCallback<bool> StreamsChanged { get; set; }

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

    // A Shorter Selection, Crop Or Sound Change Rewrites The File
    private bool ChangesFile => IsCut || IsCropped || !IsAsRecorded;

    // A Clip Always Keeps Its Picture
    private bool CanSaveCut => CanCut && ChangesFile && KeepsVideo;

    private string[] Changes =>
        [
            .. IsCut ? ["Cut"] : Array.Empty<string>(),
            .. IsCropped ? ["Crop"] : Array.Empty<string>(),
            .. IsAsRecorded ? Array.Empty<string>() : ["Sound"],
        ];

    // One Change Named, Several Together
    private string SaveCutText =>
        !KeepsVideo ? "Save Needs Video"
        : Changes is [var change] ? $"Save {change}"
        : "Save Changes";

    // What Was Uploaded
    private ClipMetadata? _marks;

    private ExportRunner Exports => Controller.Exports;

    // A Crop That Changes The Frame, While A Picture Stays
    private bool IsCropped =>
        Crop is { } crop && KeepsVideo && crop.Changes(Media.Width, Media.Height);

    private bool KeepsVideo => ClipExporter.KeepsVideo(Media, VideoPicked, Sound);

    // This Clip's Own Picks, As Recorded Until Changed
    private bool VideoPicked => _marks?.NoVideo != true;

    // The Frame An Export Starts From, Cropped Or Whole
    private (int Width, int Height) Frame =>
        IsCropped && Crop!.PixelsOf(Media.Width, Media.Height) is var (width, height, _, _)
            ? (width, height)
            : (Media.Width, Media.Height);

    // The Selection As The Size Budget Reads It
    private ExportShape Shape =>
        new(Range.Length, Frame.Width, Frame.Height, ClipFrameRate, WithAudio, KeepsVideo);

    private SoundMix Sound => _marks?.Mix ?? s_asRecorded;

    private static readonly SoundMix s_asRecorded = new();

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

    // Copied Either Way, A Crop Or Muted Sound Made First
    private string ExportText => SavesCut ? "Save and Copy" : "Copy File";

    // A Clip Keeps Its Picture, Sound Alone Is Only Copied
    private bool SavesCut => IsCut && KeepsVideo;

    private bool CanExport =>
        SavesCut ? !Busy && CanSaveCut
        : OnlyCopies ? !Busy
        : CanSend;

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
            VideoPicked,
            IsCropped ? Crop : null,
            Controller.Settings.ExportsDirectory
        );
    }

    // The Cloud Holds It As Shown, Its Link Is Shared
    private bool IsInCloud => Clip.SharesLink && !ChangesFile;

    // The Channel Gets The Link, Or The Clip Fitted
    private bool IsSentToDiscord =>
        Controller.Settings.DiscordWebhook is { } webhook
        && _marks?.Uploaded
            == (
                IsInCloud && CloudLink is { } link
                    ? ClipExporter.LinkKeyOf(link, webhook)
                    : ClipExporter.KeyOf(CurrentChoice(), webhook)
            );

    private string DiscordText =>
        IsInCloud
            ? (IsSentToDiscord ? "Send Link Again" : "Send Link to Discord")
            : (IsSentToDiscord ? "Upload to Discord Again" : "Upload to Discord");

    // A Link Goes At Once, An Upload Needs A Selection
    private bool CanDiscord => IsInCloud ? !IsExporting && !Busy : CanSend;

    // Each Press Spins Its Own Button Until It Is Done
    private bool _sendingLink;
    private bool _copying;
    private bool _saving;

    // One Cloud Copy Per Clip, A Changed Clip Replaces It
    private string? CloudLink => Clip.CloudLink;

    private bool CloudFits => CloudUpload.Fits(Range.Length);

    // Signed In And It Fits, Else The Button Only Saves
    private bool Uploads => Controller.Settings.CloudToken is not null && CloudFits && KeepsVideo;

    // One Button For What Comes Next, Save, Upload Or Share
    private bool CanNext =>
        IsInCloud || (Uploads && !ChangesFile ? CanSend : CanSaveCut && !Cutting);

    private string NextText =>
        IsInCloud ? "Copy Link"
        : !Uploads ? SaveCutText
        : ChangesFile ? "Save and Upload"
        : "Upload to Cloud";

    private string NextIcon =>
        IsInCloud ? Icons.Material.Rounded.Link
        : Uploads ? Icons.Material.Rounded.CloudUpload
        : Icons.Material.Rounded.Save;

    // The Editor Header Shows Copy And Discord
    public const string ShareSection = "EditorShare";

    // What Goes On Once A Save Shows Here
    private Func<Task>? _afterChange;

    // This Clip's Job Is A Send, Exported Or Waiting
    private bool IsSending =>
        Exports.RequestOf(Clip.Path) is { } request
        && (request.Send is not null || request.Cloud is not null);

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
        Budget is { } budget ? CropEncodeBytes(budget) + SavedTracksBytes(budget)
        : IsBalanced ? CopyBytesOf([]) + (long)(KeptSoundBits / 8 * Range.Length)
        : CopyBytesOf(CopiedTracks);

    private long CropEncodeBytes(ExportBudget budget)
    {
        // Lands At Its Aim, An Easy Picture Under It
        if (Media.Packets is not { } packets)
        {
            return budget.TypicalBytes;
        }

        // Ponytail: Kept Part Counted As Busy As The Whole
        var share = Frame.Width * (double)Frame.Height / (Media.Width * (double)Media.Height);
        var landing =
            (SizeBudget.EncodedPictureBytes(packets, Range) * share)
            + (budget.AudioBitsPerSecond / 8 * Range.Length);
        return Math.Min(budget.TypicalBytes, (long)landing);
    }

    private long SavedTracksBytes(ExportBudget budget)
    {
        // A Crop Saved Into The Clip Copies Every Track
        return IsAsRecorded && (IsCut || !IsCropped) && WithAudio
            ? (long)((SoundBitsOf(AllTracks) - budget.AudioBitsPerSecond) / 8 * Range.Length)
            : 0;
    }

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

    // Copies Show Their Selection's Rate, Crops Their Encode's
    private string BitrateText =>
        Formatter.FormatBitrate(
            Budget is null ? CopyBitsPerSecond : ExportBytes * 8 / Range.Length
        );

    // Selection's Pictures Without Hidden Pre-Roll, Plus Kept Sound
    private double CopyBitsPerSecond =>
        !KeepsVideo ? KeptSoundBits
        : Media.Packets is { } packets
            ? (8 * SizeBudget.PictureBytes(packets, Range) / Range.Length) + KeptSoundBits
        : ClipBitsPerSecond - SoundBitsOf(AllTracks) + KeptSoundBits;

    private double KeptSoundBits =>
        IsBalanced ? SizeBudget.AudioBitsPerSecond : SoundBitsOf(CopiedTracks);

    private double SoundBitsOf(IReadOnlyList<int> tracks)
    {
        // Each Track's Measured Sound, The Usual Rate Unmeasured
        return Media.Packets is { } packets
            ? 8 * tracks.Sum(track => SizeBudget.TrackBytesPerSecond(packets, track))
            : tracks.Count * SizeBudget.AudioBitsPerSecond;
    }

    // A Waiting Turn Or Too Long A Clip
    private string? HintText =>
        OtherExporting ? "Another clip is being copied or uploaded first"
        : Controller.Settings.CloudToken is not null && !CloudFits ? CloudUpload.TooLong
        : null;

    private async Task SetPicksAsync(SoundMix sound, bool video)
    {
        // Kept With This Clip, And The Player's Crop Box Follows
        sound = Effective(sound);
        ClipLibrary.UpdateMetadata(Clip.Path, metadata => metadata.WithPicks(sound, video));
        _marks = _marks?.WithPicks(sound, video);
        await StreamsChanged.InvokeAsync(KeepsVideo);
    }

    private SoundMix Effective(SoundMix sound)
    {
        // Once Listed, Picks On Silent Parts Are As Recorded
        return
            Media.Packets is not null
            && ClipExporter.SoundOf(Media, sound) == ClipExporter.SoundOf(Media, s_asRecorded)
            ? s_asRecorded
            : sound;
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
        return WithPart(Sound, part, !Sound.Keeps(part), null);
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

    private Task ToggleVideo() => SetPicksAsync(Sound, !KeepsVideo);

    private Task TogglePartAsync(string part) =>
        SetPicksAsync(WithPart(Sound, part, !Sound.Keeps(part), null), VideoPicked);

    private Task SetLevelAsync(string part, double level) =>
        SetPicksAsync(WithPart(Sound, part, level > 0, level > 0 ? level : null), VideoPicked);

    private SoundMix WithPart(SoundMix sound, string part, bool kept, double? level)
    {
        // One Button Without Separate Tracks, Every Part Follows
        if (!Media.HasSeparateTracks)
        {
            return sound with { Game = kept, Voice = kept, Microphone = kept };
        }

        // Sliding To Zero Mutes, The Last Level Stays For Unmuting
        return part switch
        {
            AudioTracks.Microphone => sound with
            {
                Microphone = kept,
                MicrophoneVolume = level ?? sound.MicrophoneVolume,
            },
            AudioTracks.Voice => sound with
            {
                Voice = kept,
                VoiceVolume = level ?? sound.VoiceVolume,
            },
            _ => sound with { Game = kept, GameVolume = level ?? sound.GameVolume },
        };
    }

    private Task NextAsync()
    {
        // A Press While It Saves Does Nothing
        return _saving ? Task.CompletedTask
            : IsInCloud || Uploads ? CloudAsync()
            : SaveCutAsync();
    }

    private async Task SaveCutAsync()
    {
        // A Streamed Clip's File Comes Back First
        _saving = true;
        try
        {
            if (await SettledPath() is { } path)
            {
                await SaveAndSayAsync(path);
            }
        }
        finally
        {
            _saving = false;
        }
    }

    private async Task<bool> SaveAndSayAsync(string path)
    {
        // Named Before The Save Clears What Changed
        var saved = $"Saved the {SaveCutText["Save ".Length..].ToLowerInvariant()}";
        if (!await SaveFileAsync(path))
        {
            return false;
        }

        await Saved.InvokeAsync(saved);
        return true;
    }

    private Task<bool> SaveFileAsync(string path)
    {
        // Cuts And Crops Keep Every Track, Sound Is Made Anew
        return IsAsRecorded
            ? SaveCut(path, Range, IsCropped ? Crop : null)
            : SaveSelection(RequestOf(path));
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
            if (_afterChange is { } next)
            {
                _afterChange = null;
                _ = next();
            }
        }

        // Packets Arrived, A Pick That Changes Nothing Goes
        if (_marks?.Sound is not null && Effective(Sound) == s_asRecorded)
        {
            _ = SetPicksAsync(s_asRecorded, VideoPicked);
        }
    }

    private string? _markedPath;
    private DateTime _markedWrite;

    private void ReadMarks()
    {
        (_markedPath, _markedWrite) = (Clip.Path, Clip.WrittenUtc);
        _marks = ClipLibrary.DetailsOf(Clip.Path);
    }

    private async Task ExportAsync()
    {
        // A Streamed Clip's File Comes Back First
        _copying = true;
        try
        {
            var (cut, copies) = (SavesCut, SavesCut || OnlyCopies);
            if (await SettledPath() is not { } path)
            {
                return;
            }

            if (!copies)
            {
                // Made At Full Quality, Copied Once Ready, Even After Leaving
                _ = Exports.RunAsync(RequestOf(path));
            }
            else if (!cut || await SaveAndSayAsync(path))
            {
                // Saved As Shown First, Then The Clip Is Copied
                DesktopShell.CopyFile(path, Snackbar);
            }
        }
        finally
        {
            _copying = false;
        }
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
        // The Cloud's Link Needs No File Back
        if (IsInCloud && CloudLink is { } link)
        {
            _sendingLink = true;
            try
            {
                await SendLinkToDiscordAsync(Clip.Path, link, Controller.Settings, Snackbar);
            }
            finally
            {
                _sendingLink = false;
                ReadMarks();
            }

            return;
        }

        // A Streamed Clip's File Comes Back First
        if (await SettledPath() is not null)
        {
            SendToDiscord(Exports, CurrentChoice(), Controller.Settings, Snackbar);
        }
    }

    public static async Task SendLinkToDiscordAsync(
        string path,
        string link,
        UserSettings settings,
        ISnackbar snackbar
    )
    {
        // Posted As A Message, Remembered Like An Upload
        if (settings.DiscordWebhook is not { } webhook)
        {
            return;
        }

        var answer = await ExportRunner.SendLinkAsync(webhook, link, Path.GetFileName(path));
        if (answer != PostAnswer.Sent)
        {
            snackbar.Add(ExportRunner.ProblemOf(answer), Severity.Warning);
            return;
        }

        ClipLibrary.UpdateMetadata(path, stored =>
            stored with
            {
                Uploaded = ClipExporter.LinkKeyOf(link, webhook),
            }
        );
        snackbar.Add("Sent the cloud link to Discord", Severity.Success);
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

    private async Task CloudAsync()
    {
        // The Cloud Holds This Clip, Its Link Is Copied Again
        if (IsInCloud && CloudLink is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
            return;
        }

        // Links Already Shared Would Break, Only That Is Asked
        if (
            CloudLink is not null
            && !await ConfirmDialog.AskAsync(
                DialogService,
                NextText,
                CloudUpload.ReplacesText,
                removes: true
            )
        )
        {
            return;
        }

        if (!ChangesFile)
        {
            await UploadAsync();
            return;
        }

        // Saved First, The Changed Clip Uploads Once It Shows Here
        _saving = true;
        var written = Clip.WrittenUtc;
        try
        {
            // Another Clip Opened Meanwhile, The Press Does Nothing
            if (
                await SettledPath() is not { } path
                || path != Clip.Path
                || !await SaveFileAsync(path)
            )
            {
                return;
            }

            // Already Shown Here, Else Once It Arrives
            if (Clip.WrittenUtc == written)
            {
                _afterChange = UploadAsync;
                return;
            }

            await UploadAsync();
        }
        finally
        {
            // Spins On Until The Upload's Bar Takes Over
            _saving = _afterChange is not null;
        }
    }

    private async Task UploadAsync()
    {
        _saving = false;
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
