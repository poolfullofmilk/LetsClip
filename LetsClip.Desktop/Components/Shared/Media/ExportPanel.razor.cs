using System.Diagnostics;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Dialogs;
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

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public required Func<string, TrimRange, CropBox?, Task<ClipMetadata?>> SaveCut { get; set; }

    [Parameter]
    public required Func<ExportRequest, Task<ClipMetadata?>> SaveSelection { get; set; }

    [Parameter]
    public required Func<Task<string?>> SettledPath { get; set; }

    [Parameter]
    public bool Busy { get; set; }

    [Parameter]
    public bool CanCut { get; set; }

    [Parameter]
    public bool Cutting { get; set; }

    [Parameter]
    public EventCallback<SavedChange> Saved { get; set; }

    [Parameter]
    public ExportProgress? Saving { get; set; }

    [Parameter]
    public EventCallback CancelSaving { get; set; }

    [Parameter]
    public CropBox? KeptCrop { get; set; }

    [Parameter]
    public EventCallback<(bool KeepsVideo, SoundMix Sound)> StreamsChanged { get; set; }

    [Parameter]
    public IEnumerable<ClipMenu.Step> FileSteps { get; set; } = [];

    [Parameter]
    public bool FileWorking { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    private TrimRange? _liveRange;

    private TrimRange Range => _liveRange ?? KeptRange;

    private CropBox? Crop
    {
        get => field ?? KeptCrop;
        set;
    }

    private bool ChangesFile => IsCut || IsCropped || !IsAsRecorded;

    private string[] Changes =>
        [
            .. IsCut ? ["Cut"] : Array.Empty<string>(),
            .. IsCropped ? ["Crop"] : Array.Empty<string>(),
            .. IsAsRecorded ? Array.Empty<string>() : ["Audio"],
        ];

    private string SaveCutText => Changes is [var change] ? $"Save {change}" : "Save Changes";

    private ClipMetadata? _marks;

    private ExportRunner Exports => Controller.Exports;

    private bool IsCropped =>
        Crop is { } crop && KeepsVideo && crop.Changes(Media.Width, Media.Height);

    private bool KeepsVideo => ClipExporter.KeepsVideo(Media, VideoPicked, Sound);

    private bool VideoPicked => _marks?.NoVideo != true;

    private (int Width, int Height) Frame =>
        IsCropped && Crop!.PixelsOf(Media.Width, Media.Height) is var (width, height, _, _)
            ? (width, height)
            : (Media.Width, Media.Height);

    private SoundMix Sound => _marks?.Mix ?? s_asRecorded;

    private static readonly SoundMix s_asRecorded = new();

    private (int? Track, IReadOnlyList<SoundPick>? Balance) Picked =>
        ClipExporter.SoundOf(Media, Sound);

    private bool IsBalanced => Picked.Balance is not null;

    private int? Track => Picked.Track;

    private static readonly string[] s_partOrder =
    [
        AudioTracks.Game,
        AudioTracks.Voice,
        AudioTracks.Microphone,
    ];

    private IEnumerable<string> ShownParts =>
        s_partOrder.Where(part => Media.HeardParts.Contains(part));

    private bool WithAudio => Track is not null;

    private IReadOnlyList<int> AllTracks => [.. Enumerable.Range(0, Media.AudioTrackCount)];

    private IReadOnlyList<int> CopiedTracks =>
        IsBalanced ? []
        : IsAsRecorded ? AllTracks
        : Track is { } track ? [track]
        : [];

    public void ShowLive(TrimRange? range, CropBox? crop)
    {
        (_liveRange, Crop) = (range, crop);
        StateHasChanged();
    }

    private bool IsExporting => Exports.IsExporting(Clip.Path);

    private ExportProgress? ShownProgress =>
        Saving is not null ? Saving
        : !IsExporting ? null
        : Exports.IsWaiting(Clip.Path) ? new("Waiting for Another Clip", 0)
        : Exports.Progress;

    private bool IsCut => Range.CutsShort(Media.Duration);

    private bool IsAsRecorded =>
        KeepsVideo
        && !IsBalanced
        && (Media.HasSeparateTracks ? Track == 0 : WithAudio == Media.HasAudio);

    private bool OnlyCopies => !IsCropped && IsAsRecorded;

    private string CopyText =>
        NeedsSave ? "Save and Copy"
        : KeepsVideo ? "Copy File"
        : "Copy Audio";

    private bool CanCopy =>
        NeedsSave ? CanSave
        : OnlyCopies ? !Busy
        : CanSend;

    private bool CanSave => CanCut && !Cutting;

    private bool CanSend => !IsExporting && !Busy && Range.IsValidFor(Media.Duration);

    private ExportChoice CurrentChoice()
    {
        return new(
            Clip,
            Media,
            IsCut ? Range : TrimRange.Whole(Media.Duration),
            Sound,
            VideoPicked
        );
    }

    private bool Encodes => IsCropped || (Range.HasGap && KeepsVideo);

    private bool IsInCloud => Clip.SharesLink && !ChangesFile;

    private bool IsSentToDiscord =>
        Controller.Settings.DiscordWebhook is { } webhook
        && _marks?.Uploaded
            == (
                IsInCloud && Clip.CloudLink is { } link
                    ? ClipExporter.LinkKeyOf(link, webhook)
                    : ClipExporter.KeyOf(CurrentChoice(), webhook)
            );

    private string? _working;

    private bool HasChannel => Controller.Settings.DiscordWebhook is not null;

    private bool CanSound =>
        CanSend && WithAudio && Range.Length < DiscordPost.SoundSeconds + (TrimRange.Step / 2);

    private bool NeedsSave => ChangesFile && KeepsVideo;

    private bool NeedsUpload =>
        CloudUpload.Fits(Range.Length, Controller.Settings) && KeepsVideo && !IsInCloud;

    private string? OverLimit =>
        KeepsVideo && !IsInCloud ? CloudUpload.LimitUnder(Range.Length, Controller.Settings) : null;

    private bool IsDone => !NeedsSave && !NeedsUpload && (!HasChannel || IsSentToDiscord);

    private bool CopiesNext => IsDone && !IsInCloud;

    private bool CanNext =>
        NeedsSave ? CanSave
        : IsInCloud ? !IsExporting && !Busy
        : CopiesNext ? CanCopy
        : CanSend;

    private string NextText =>
        CopiesNext ? CopyText
        : IsDone ? "Copy Link"
        : HasChannel
            ? (NeedsSave, NeedsUpload) switch
            {
                (true, true) => "Save, Upload and Send",
                (true, false) => "Save and Send",
                (false, true) => "Upload and Send",
                _ => "Send to Discord",
            }
        : !NeedsUpload ? SaveCutText
        : NeedsSave ? "Save and Upload"
        : "Upload to Cloud";

    private string NextIcon =>
        ClipMenu.IconOf(
            CopiesNext ? ClipMenu.Place.CopyFile
            : IsDone ? ClipMenu.Place.CopyLink
            : HasChannel ? ClipMenu.Place.Send
            : NeedsUpload ? ClipMenu.Place.Upload
            : ClipMenu.Place.Save
        );

    private IEnumerable<ClipMenu.Step> MenuSteps => SharingSteps().Concat(FileSteps);

    private IEnumerable<ClipMenu.Step> SharingSteps()
    {
        if (HasChannel && IsDone)
        {
            yield return new(
                ClipMenu.Place.Send,
                "Send to Discord Again",
                EventCallback.Factory.Create(this, DiscordAsync),
                Disabled: !(IsInCloud ? CanNext : CanSend)
            );
        }

        if (HasChannel && NeedsUpload)
        {
            var text = NeedsSave ? "Save and Upload" : "Upload to Cloud";
            yield return new(
                ClipMenu.Place.Upload,
                text,
                EventCallback.Factory.Create(this, () =>
                    ShareAsync(text, upload: true, send: false)
                ),
                Disabled: !CanNext
            );
        }

        if (!CopiesNext || IsExporting)
        {
            yield return new(
                ClipMenu.Place.CopyFile,
                CopyText,
                EventCallback.Factory.Create(this, CopyFileAsync),
                Disabled: !CanCopy
            );
        }

        if (IsInCloud && !IsDone)
        {
            yield return new(
                ClipMenu.Place.CopyLink,
                "Copy Link",
                EventCallback.Factory.Create(this, CopyLinkAsync),
                Disabled: !CanNext
            );
        }

        if (HasChannel)
        {
            yield return new(
                ClipMenu.Place.Soundboard,
                "Add to Soundboard",
                EventCallback.Factory.Create(this, SoundboardAsync),
                Disabled: !CanSound
            );
        }

        if (NeedsSave && (HasChannel || NeedsUpload))
        {
            yield return new(
                ClipMenu.Place.Save,
                "Save Only",
                EventCallback.Factory.Create(this, SaveCutAsync),
                Disabled: !CanNext
            );
        }
    }

    private bool MenuLocked => _working is not null || MenuSteps.All(step => step.Disabled);

    private long ExportBytes =>
        (
            Encodes
                ? ClipExporter
                    .WeighEncode(
                        Clip.SizeBytes,
                        Media,
                        Range,
                        IsCropped ? Crop : null,
                        CopiedTracks
                    )
                    .Bytes
                : ClipExporter.CopyBytes(Clip.SizeBytes, Media, Range, CopiedTracks, KeepsVideo)
        ) + (IsBalanced ? (long)(SizeBudget.AudioBitsPerSecond / 8 * Range.Length) : 0);

    private string ExportResolutionText =>
        !KeepsVideo ? "None" : Formatter.FormatResolution(Frame.Width, Frame.Height);

    private string? ProgressText(ExportProgress progress)
    {
        if (Saving is null && Exports.IsWaiting(Clip.Path))
        {
            return null;
        }

        var percent = $"{progress.Fraction * 100:0}%";
        var left = Saving is null
            ? Exports.LeftText
            : ExportRunner.LeftAfter(_savingSince, progress.Fraction);
        return left is null ? percent : $"{percent} · {left}";
    }

    private async Task SetPicksAsync(SoundMix sound, bool video)
    {
        sound = Effective(sound);
        _marks = _marks?.WithPicks(sound, video);
        var path = await Clips.NowAtAsync(Clip.Path);
        _ = Task.Run(() =>
            ClipLibrary.UpdateMetadata(path, metadata => metadata.WithPicks(Sound, VideoPicked))
        );
        await StreamsChanged.InvokeAsync((KeepsVideo, Sound));
    }

    private SoundMix Effective(SoundMix sound)
    {
        return
            Media.Packets is not null
            && ClipExporter.SoundOf(Media, sound) == ClipExporter.SoundOf(Media, s_asRecorded)
            ? s_asRecorded
            : sound;
    }

    private bool VideoLocked => IsExporting || Busy || (KeepsVideo && !WithAudio);

    private bool SoundLocked(string part)
    {
        return IsExporting
            || Busy
            || (!KeepsVideo && ClipExporter.SoundOf(Media, Toggled(part)).Track is null);
    }

    private SoundMix Toggled(string part)
    {
        return WithPart(Sound, part, !Sound.Keeps(part), null);
    }

    private string VolumeText(string part)
    {
        var name = part switch
        {
            AudioTracks.Voice => "Discord and Other Voice Chat",
            AudioTracks.Game
                when Media.Parts.Contains(AudioTracks.Voice) && Clip.Game is { } game => game,
            AudioTracks.Game => "System Audio",
            _ => part,
        };
        return Sound.Keeps(part) ? $"Mute {name}" : $"Unmute {name}";
    }

    private static string? PartIcon(string part, bool on)
    {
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

    private Task TogglePartAsync(string part) => SetPicksAsync(Toggled(part), VideoPicked);

    private Task SetLevelAsync(string part, double level) =>
        SetPicksAsync(WithPart(Sound, part, level > 0, level > 0 ? level : null), VideoPicked);

    private SoundMix WithPart(SoundMix sound, string part, bool kept, double? level)
    {
        if (!Media.HasSeparateTracks)
        {
            return sound with { Game = kept, Voice = kept, Microphone = kept };
        }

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
        return _working is not null ? Task.CompletedTask
            : CopiesNext ? CopyFileAsync()
            : IsDone ? CopyLinkAsync()
            : HasChannel || NeedsUpload ? ShareAsync(NextText, NeedsUpload, HasChannel)
            : SaveCutAsync();
    }

    private Task SaveCutAsync() => SaveAsync(_ => Task.CompletedTask);

    private async Task SaveAsync(Func<string, Task> then)
    {
        _working = "Saving";
        try
        {
            if (await SettledPath() is not { } path)
            {
                return;
            }

            var text = $"Saved the {SaveCutText["Save ".Length..].ToLowerInvariant()}";
            _savingSince = Stopwatch.GetTimestamp();
            var before = IsAsRecorded
                ? await SaveCut(path, Range, IsCropped ? Crop : null)
                : await SaveSelection(RequestOf(path));
            if (before is null)
            {
                return;
            }

            await then(path);
            _ = OfferUndoAsync(new(path, text, before));
        }
        finally
        {
            _working = null;
        }
    }

    private async Task OfferUndoAsync(SavedChange saved)
    {
        await Waiting.WhileAsync(
            () =>
                Exports.IsExporting(saved.Path)
                || System.Windows.Application.Current.MainWindow is not { IsVisible: true },
            TimeSpan.MaxValue
        );
        if (ClipLibrary.DetailsOf(saved.Path) is not { CloudLink: not null, CloudBehind: false })
        {
            await Saved.InvokeAsync(saved);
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
            ReadMarks();
            StateHasChanged();
        });
    }

    protected override void OnParametersSet()
    {
        if (_marks is null || _markedPath != Clip.Path || _markedWrite != Clip.WrittenUtc)
        {
            ReadMarks();
        }

        if (_marks?.Sound is not null && Effective(Sound) == s_asRecorded)
        {
            _ = SetPicksAsync(s_asRecorded, VideoPicked);
        }
    }

    private long _savingSince;

    private string? _markedPath;
    private DateTime _markedWrite;

    private void ReadMarks()
    {
        (_markedPath, _markedWrite) = (Clip.Path, Clip.WrittenUtc);
        _marks = ClipLibrary.DetailsOf(Clip.Path);
    }

    private async Task CopyFileAsync()
    {
        if (NeedsSave)
        {
            await SaveAsync(path => Task.FromResult(DesktopShell.CopyFile(path, Snackbar)));
            return;
        }

        _working = "Copying";
        try
        {
            if (await SettledPath() is not { } path)
            {
                return;
            }

            if (KeepsVideo)
            {
                DesktopShell.CopyFile(path, Snackbar);
            }
            else
            {
                _ = Exports.RunAsync(RequestOf(path));
            }
        }
        finally
        {
            _working = null;
        }
    }

    private ExportRequest RequestOf(string path)
    {
        return new ExportRequest(
            path,
            Range,
            null,
            Track,
            ClipLibrary.ExportsOf(path),
            Crop: IsCropped ? Crop : null,
            Video: KeepsVideo,
            Balance: Picked.Balance
        );
    }

    private async Task DiscordAsync()
    {
        if (IsInCloud && Clip.CloudLink is { } link)
        {
            _working = "Sending";
            try
            {
                await SendLinkToDiscordAsync(Clip.Path, link, Controller.Settings, Snackbar);
            }
            finally
            {
                _working = null;
                ReadMarks();
                StateHasChanged();
            }

            return;
        }

        if (await SettledPath() is { } path)
        {
            var choice = CurrentChoice() with { Clip = Clip with { Path = path } };
            SendToDiscord(Exports, choice, Controller.Settings, Snackbar);
        }
    }

    public static async Task SendLinkToDiscordAsync(
        string path,
        string link,
        UserSettings settings,
        ISnackbar snackbar
    )
    {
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

        var now = await Clips.NowAtAsync(path);
        await Task.Run(() =>
            ClipLibrary.UpdateMetadata(now, stored =>
                stored with
                {
                    Uploaded = ClipExporter.LinkKeyOf(link, webhook),
                }
            )
        );
        snackbar.Add("Sent to Discord", Severity.Success);
    }

    public static void SendToDiscord(
        ExportRunner exports,
        ExportChoice choice,
        UserSettings settings,
        ISnackbar snackbar
    )
    {
        if (exports.Discord(choice, settings) is { } say)
        {
            snackbar.Add(say, Severity.Warning);
        }
    }

    private async Task SoundboardAsync()
    {
        if (
            Controller.Settings is not { SoundboardBot: not null, SoundboardServer: not null }
            && !await SoundboardDialog.ConnectAsync(DialogService)
        )
        {
            return;
        }

        if (Controller.Settings is not { SoundboardBot: { } bot, SoundboardServer: { } server })
        {
            return;
        }

        _working = "Adding";
        try
        {
            if (await SoundSourceAsync() is not { } path)
            {
                return;
            }

            var added = await ExportRunner.AddSoundAsync(RequestOf(path), Clip.Title, bot, server);
            if (added.Problem is { } problem)
            {
                Snackbar.Add(problem, Severity.Warning);
            }
            else if (added.Sound is { } sound)
            {
                Snackbar.AddUndo("Added to the soundboard", async () =>
                {
                    if (await DiscordPost.RemoveSoundAsync(bot, server, sound) is { } failed)
                    {
                        Snackbar.Add(failed, Severity.Warning);
                    }
                });
            }
        }
        finally
        {
            _working = null;
        }
    }

    private async Task<string?> SoundSourceAsync()
    {
        if (Clip is not { IsCloudOnly: true, CloudLink: { } link })
        {
            return await SettledPath();
        }

        if (await StreamCopies.CopyAsync(link) is not { } problem)
        {
            return StreamCopies.PathOf(link);
        }

        Snackbar.Add(problem, Severity.Warning);
        return null;
    }

    private Task CopyLinkAsync()
    {
        DesktopShell.CopyLink(Clip, Snackbar);
        return Task.CompletedTask;
    }

    public static async Task<bool> MayUploadAsync(
        IDialogService dialogService,
        string title,
        ClipInfo clip,
        double seconds,
        UserSettings settings
    )
    {
        var replaces = clip.CloudLink is not null;
        return CloudUpload.QuestionBefore(seconds, replaces, settings) is not { } question
            || await ConfirmDialog.AskAsync(
                dialogService,
                title,
                question,
                removes: replaces,
                enterIsYes: !replaces
            );
    }

    private async Task ShareAsync(string title, bool upload, bool send)
    {
        if (
            upload
            && !await MayUploadAsync(DialogService, title, Clip, Range.Length, Controller.Settings)
        )
        {
            return;
        }

        if (!NeedsSave)
        {
            await PassOnAsync(upload, send);
            return;
        }

        var length = Range.Length;
        await SaveAsync(path => PassOnSavedAsync(path, length, upload, send));
    }

    private async Task PassOnAsync(bool upload, bool send)
    {
        if (!upload)
        {
            await DiscordAsync();
            return;
        }

        var seconds = Clip.Duration;
        if (await SettledPath() is { } path)
        {
            Upload(path, seconds, send);
        }
    }

    private async Task PassOnSavedAsync(string path, double length, bool upload, bool send)
    {
        if (upload)
        {
            Upload(path, length, send);
            return;
        }

        var saved = Clip with
        {
            Path = path,
            SizeBytes = new FileInfo(path).Length,
            WrittenUtc = File.GetLastWriteTimeUtc(path),
        };
        if (await Clips.ChoiceOfAsync(saved, Snackbar) is { } choice)
        {
            SendToDiscord(Exports, choice, Controller.Settings, Snackbar);
        }
    }

    private void Upload(string path, double seconds, bool send)
    {
        var settings = Controller.Settings;
        if (
            Exports.Cloud(path, seconds, settings, send ? settings.DiscordWebhook : null) is { } say
        )
        {
            Snackbar.Add(say, Severity.Warning);
        }
    }

    private async Task CancelAsync()
    {
        if (Saving is not null)
        {
            await CancelSaving.InvokeAsync();
            return;
        }

        Exports.Cancel(Clip.Path);
    }

    public void Dispose()
    {
        Exports.Changed -= OnExportsChanged;
        Exports.Progressed -= OnExportsChanged;
        Exports.Finished -= OnExportFinished;
        GC.SuppressFinalize(this);
    }

    public sealed record SavedChange(string Path, string Text, ClipMetadata Before);
}
