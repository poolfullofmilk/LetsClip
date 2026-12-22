using System.Collections.Concurrent;
using System.ComponentModel;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Pages;

public partial class Clips : IDisposable
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    public const string Route = "clips";

    private const int BatchSize = 60;

    private const int NamedCards = 2 * BatchSize;

    private const int NamedFiles = 5;

    private readonly CancellationTokenSource _closing = new();
    private DotNetObjectReference<Clips>? _reference;
    private Action? _nextChange;
    private int _loads;

    private IReadOnlyList<ClipInfo> _shown = [];
    private (int Count, int Cards, string? Last) _armed;

    private readonly ConcurrentDictionary<string, string> _madePictures = new();
    private int _swapQueued;

    private DateTimeOffset? _newestBefore;

    private static DateTimeOffset? s_newest;

    private readonly HashSet<string> _preparing = [];

    private static IReadOnlyList<ClipInfo>? s_clips;

    private static readonly Dictionary<string, string> s_earlyPictures = [];

    private static int s_cards = BatchSize;

    private static HashSet<string>? s_shownGames;

    private static bool s_uneditedOnly;

    private static string? s_query;

    private static bool s_fromTop;

    private static readonly HashSet<string> s_deleting = [with(StringComparer.OrdinalIgnoreCase)];

    private static readonly Dictionary<string, Task<bool>> s_recycling =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly HashSet<string> s_renaming = [with(StringComparer.OrdinalIgnoreCase)];

    private static readonly HashSet<string> s_saving = [with(StringComparer.OrdinalIgnoreCase)];

    private static readonly Dictionary<string, Task<string>> s_moves =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly Dictionary<string, int> s_keys =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static int s_lastKey;

    private static readonly HashSet<string> s_duplicating =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private HashSet<string> _draft = [];
    private bool _draftUnedited;

    private DotNetObjectReference<Clips> Reference =>
        _reference ??= DotNetObjectReference.Create(this);

    private static bool IsFiltered => s_shownGames is not null || s_uneditedOnly;

    private static int FilterCount =>
        (s_shownGames is { } shown ? Math.Max(1, shown.Count) : 0) + (s_uneditedOnly ? 1 : 0);

    private static bool IsSearched => !string.IsNullOrWhiteSpace(s_query);

    private static int UneditedCount => s_clips?.Count(clip => !clip.IsEdited) ?? 0;

    private bool UneditedDisabled =>
        !_draftUnedited && UneditedCount is var count && (count == 0 || count == s_clips?.Count);

    private static bool OneSource => Sources.Count < 2;

    private bool IsGrouped => Controller.Settings.ClipSort is ClipSort.Newest or ClipSort.Oldest;

    private IReadOnlyList<ClipInfo> ShownClips
    {
        get
        {
            var shown = (s_clips ?? []).Where(clip =>
                s_shownGames?.Contains(clip.Source) != false
                && !(s_uneditedOnly && clip.IsEdited)
                && Matches(clip)
            );
            var ordered = Controller.Settings.ClipSort switch
            {
                ClipSort.Oldest => shown.OrderBy(clip => clip.RecordedAt),
                ClipSort.Largest => shown.OrderByDescending(clip => clip.SizeBytes),
                ClipSort.Longest => shown.OrderByDescending(clip => clip.Duration),
                _ => shown.OrderByDescending(clip => clip.RecordedAt),
            };
            return [.. ordered];
        }
    }

    private static IReadOnlyList<ClipInfo> Sources =>
        [
            .. (s_clips ?? [])
                .DistinctBy(clip => clip.Source, StringComparer.OrdinalIgnoreCase)
                .OrderBy(clip => clip.Source, StringComparer.CurrentCultureIgnoreCase),
        ];

    private static HashSet<string> SourceNames() =>
        new(Sources.Select(clip => clip.Source), StringComparer.OrdinalIgnoreCase);

    public static event Action? ClipsChanged;

    protected override async Task OnInitializedAsync()
    {
        if (s_clips is not null)
        {
            s_clips = Kept(s_clips);
        }

        ClipsChanged += OnLibraryChanged;
        CloudAccount.DownloadsChanged += OnChanged;
        Controller.Changed += OnChanged;

        Controller.Library.Changed += OnLibraryChanged;
        Controller.Library.PicturesDone += OnChanged;
        Controller.Library.PictureMade += OnPictureMade;
        Controller.Exports.Changed += OnChanged;
        Controller.Recorder.ClipSaved += OnClipSaved;
        await LoadAsync();
    }

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnPictureMade(string path, string picture)
    {
        _madePictures[path] = picture;
        if (Interlocked.Exchange(ref _swapQueued, 1) == 0)
        {
            _ = InvokeAsync(SwapPictures);
        }
    }

    private void SwapPictures()
    {
        Interlocked.Exchange(ref _swapQueued, 0);
        var made = new Dictionary<string, string>();
        foreach (var path in _madePictures.Keys)
        {
            if (_madePictures.TryRemove(path, out var picture))
            {
                made[path] = picture;
            }
        }

        var clips = s_clips ?? [];
        foreach (var path in made.Keys.Except(clips.Select(clip => clip.Path)))
        {
            s_earlyPictures[path] = made[path];
        }

        if (s_clips is null)
        {
            return;
        }

        s_clips = WithPictures(clips, made, onlyMissing: false);
        StateHasChanged();
    }

    private static IReadOnlyList<ClipInfo> WithEarlyPictures(IReadOnlyList<ClipInfo> clips)
    {
        if (s_earlyPictures.Count == 0)
        {
            return clips;
        }

        var pictured = WithPictures(clips, s_earlyPictures, onlyMissing: true);
        s_earlyPictures.Clear();
        return pictured;
    }

    private static List<ClipInfo> WithPictures(
        IEnumerable<ClipInfo> clips,
        Dictionary<string, string> pictures,
        bool onlyMissing
    )
    {
        return
        [
            .. clips.Select(clip =>
                (!onlyMissing || clip.ThumbnailPath is null)
                && pictures.TryGetValue(clip.Path, out var picture)
                    ? clip with
                    {
                        ThumbnailPath = picture,
                    }
                    : clip
            ),
        ];
    }

    private void OnLibraryChanged()
    {
        _ = InvokeAsync(LoadAsync);
    }

    private void OnClipSaved(ClipInfo clip)
    {
        _ = InvokeAsync(LoadAsync);
    }

    private async Task LoadAsync()
    {
        if (_closing.IsCancellationRequested)
        {
            return;
        }

        var load = ++_loads;
        await Task.Yield();
        if (load != _loads || _closing.IsCancellationRequested)
        {
            return;
        }

        var token = _closing.Token;
        try
        {
            var clips = await Task.Run(() => Controller.Library.ListAsync(token), token);
            if (load == _loads && !token.IsCancellationRequested)
            {
                await ShowAsync(clips);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task ShowAsync(IReadOnlyList<ClipInfo> listed)
    {
        var clips = Kept(listed);
        if (
            s_clips is not null
            && s_clips.Select(clip => clip.Path).SequenceEqual(clips.Select(clip => clip.Path))
        )
        {
            s_clips = clips;
            StateHasChanged();
            return;
        }

        await ChangeAsync(() =>
        {
            _newestBefore = s_newest;
            s_clips = WithEarlyPictures(clips);
        });
    }

    private async Task ChangeAsync(Action change, bool fromTop = false)
    {
        _nextChange += change;
        if (fromTop)
        {
            _nextChange += () => (s_cards, _newestBefore) = (BatchSize, null);
        }

        await JavaScript.CallAsync(
            "letsClip.transition",
            Reference,
            nameof(ShowNextChange),
            fromTop
        );
    }

    [JSInvokable]
    public void ShowNextChange()
    {
        Interlocked.Exchange(ref _nextChange, null)?.Invoke();
        s_newest = s_clips?.Select(clip => clip.RecordedAt).Append(s_newest ?? default).Max();
        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await JavaScript.CallAsync("letsClip.dragClips", Reference);
            await JavaScript.CallAsync("letsClip.restoreScroll", s_fromTop || s_clips is null);
            _ = JavaScript.CallAsync("letsClip.land");
        }

        s_fromTop = false;

        Controller.Library.ShowFirst(_shown.Take(s_cards).Select(clip => clip.Path));

        var armed = (_shown.Count, s_cards, _shown.Take(s_cards).LastOrDefault()?.Path);
        if (_shown.Count <= s_cards)
        {
            _armed = default;
        }
        else if (armed != _armed)
        {
            _armed = armed;
            await JavaScript.CallAsync("letsClip.watchEnd", Reference);
        }
    }

    [JSInvokable]
    public void DragFile(string path)
    {
        if (_shown.Any(clip => clip.Path == path && !clip.IsCloudOnly))
        {
            DesktopShell.DragFile(path);
        }
    }

    [JSInvokable]
    public void PrepareClip(string path)
    {
        if (_shown.Any(clip => clip.Path == path && !clip.IsCloudOnly))
        {
            _ = Task.Run(() => ClipLibrary.PrepareAsync(path));
        }
    }

    [JSInvokable]
    public Task<string?> CopyCloudClip(string link)
    {
        return StreamCopies.IsFetching || !_shown.Any(clip => clip.CloudLink == link)
            ? Task.FromResult<string?>(null)
            : StreamCopies.FetchAsync(link, stalled: true);
    }

    [JSInvokable]
    public void ShowMoreCards()
    {
        if (_shown.Count > s_cards)
        {
            s_cards += BatchSize;
            StateHasChanged();
        }
    }

    private async Task SetSortAsync(ClipSort sort)
    {
        await ChangeAsync(
            () => Controller.UpdateSettings(settings => settings with { ClipSort = sort }),
            fromTop: true
        );
    }

    private static string CountText(int shown)
    {
        return s_clips is not { Count: > 0 } clips ? ""
            : IsFiltered || IsSearched ? $"{shown} of {clips.Count}"
            : $"{clips.Count}";
    }

    private static bool Matches(ClipInfo clip)
    {
        return Formatter.Finds(clip.Title, s_query)
            || Formatter.Finds(clip.Name, s_query)
            || Formatter.Finds(clip.Source, s_query)
            || Formatter.Finds(GroupOf(clip), s_query)
            || Formatter.Finds(Formatter.FormatDateTime(clip.RecordedAt), s_query);
    }

    private static string? CardStyle(ClipInfo clip)
    {
        return s_cards > NamedCards ? null : $"view-transition-name:clip-{KeyOf(clip.Path)}";
    }

    private static int KeyOf(string path)
    {
        return s_keys.TryGetValue(path, out var key) ? key : s_keys[path] = ++s_lastKey;
    }

    private static string GroupOf(ClipInfo clip)
    {
        return Formatter.FormatGroup(clip.RecordedAt, DateTime.Today);
    }

    private string TimeOf(ClipInfo clip)
    {
        return IsGrouped && GroupOf(clip) is "Today" or "Yesterday"
            ? Formatter.FormatTime(clip.RecordedAt)
            : Formatter.FormatDateTime(clip.RecordedAt);
    }

    private IEnumerable<IGrouping<string, ClipInfo>> GroupsOf(IReadOnlyList<ClipInfo> shown)
    {
        return shown.Take(s_cards).GroupBy(clip => IsGrouped ? GroupOf(clip) : "");
    }

    private Dictionary<string, int> GroupCounts(IReadOnlyList<ClipInfo> shown)
    {
        return IsGrouped ? shown.CountBy(GroupOf).ToDictionary() : [];
    }

    public static async Task<ExportChoice?> ChoiceOfAsync(ClipInfo clip, ISnackbar snackbar)
    {
        MediaInfo? media;
        try
        {
            media = await Task.Run(() =>
                MediaProbe.ProbeAsync(clip.Path, CancellationToken.None, withPackets: true)
            );
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            media = null;
        }

        if (media is not { HasVideo: true, Duration: > 0 })
        {
            snackbar.Add("The clip could not be read and may be in use", Severity.Warning);
            return null;
        }

        return new ExportChoice(clip, media, TrimRange.Whole(media.Duration), new(), true, null);
    }

    private async Task DiscordAsync(ClipInfo clip)
    {
        if (CloudUpload.Takes(clip, Controller.Settings))
        {
            await ToCloudAsync(clip, Controller.Settings.DiscordWebhook);
            return;
        }

        _preparing.Add(clip.Path);
        try
        {
            if (clip.SharesLink && clip.CloudLink is { } link)
            {
                await ExportPanel.SendLinkToDiscordAsync(
                    clip.Path,
                    link,
                    Controller.Settings,
                    Snackbar
                );
            }
            else if (await ChoiceOfAsync(clip, Snackbar) is { } choice)
            {
                ExportPanel.SendToDiscord(
                    Controller.Exports,
                    choice,
                    Controller.Settings,
                    Snackbar
                );
            }
        }
        finally
        {
            _preparing.Remove(clip.Path);
        }
    }

    private async Task ToCloudAsync(ClipInfo clip, string? webhook = null)
    {
        if (
            !await ExportPanel.MayUploadAsync(
                DialogService,
                webhook is null ? "Upload to Cloud" : "Upload and Send",
                clip,
                clip.Duration,
                Controller.Settings
            )
        )
        {
            return;
        }

        Snackbar.RemoveByKey(clip.Path);
        if (
            Controller.Exports.Cloud(clip.Path, clip.Duration, Controller.Settings, webhook) is
            { } say
        )
        {
            Snackbar.Add(say, Severity.Warning);
        }
    }

    private async Task RemoveCloudAsync(ClipInfo clip)
    {
        if (await CloudAccount.RemoveClipAsync(DialogService, Snackbar, Controller, clip))
        {
            await LoadAsync();
        }
    }

    private async Task<bool> DownloadAsync(ClipInfo clip, bool quiet = false)
    {
        if (!await CloudAccount.DownloadAsync(Snackbar, clip, quiet))
        {
            return false;
        }

        await LoadAsync();
        return true;
    }

    private async Task CopyAsync(ClipInfo clip)
    {
        if (!clip.IsCloudOnly || await DownloadAsync(clip, quiet: true))
        {
            DesktopShell.CopyFile(clip.Path, Snackbar);
        }
    }

    private static int CountOf(string source)
    {
        return s_clips?.Count(clip =>
            clip.Source.Equals(source, StringComparison.OrdinalIgnoreCase)
        )
            ?? 0;
    }

    #region Filter
    private void OpenFilter()
    {
        _draft = new HashSet<string>(
            s_shownGames ?? SourceNames(),
            StringComparer.OrdinalIgnoreCase
        );
        _draftUnedited = s_uneditedOnly;
    }

    private async Task SetGameAsync(string game, bool shown)
    {
        _ = shown ? _draft.Add(game) : _draft.Remove(game);
        await ApplyFilterAsync();
    }

    private async Task SetUneditedAsync(bool unedited)
    {
        _draftUnedited = unedited;
        await ApplyFilterAsync();
    }

    private async Task ResetFilterAsync()
    {
        _draft = SourceNames();
        _draftUnedited = false;
        await ApplyFilterAsync();
    }

    private async Task ApplyFilterAsync()
    {
        var shown = SourceNames().All(_draft.Contains)
            ? null
            : new HashSet<string>(_draft, StringComparer.OrdinalIgnoreCase);
        var unedited = _draftUnedited;
        await ChangeAsync(() => (s_shownGames, s_uneditedOnly) = (shown, unedited), fromTop: true);
    }

    private async Task ShowAllAsync()
    {
        await ChangeAsync(
            () => (s_shownGames, s_uneditedOnly, s_query) = (null, false, null),
            fromTop: true
        );
    }

    public static void ShowOnly(string source)
    {
        ForgetFilter();
        ForgetScroll();
        if (!SourceNames().SetEquals([source]))
        {
            s_shownGames = new HashSet<string>([source], StringComparer.OrdinalIgnoreCase);
        }
    }
    #endregion

    public static void Replaced(string path)
    {
        s_clips = s_clips
            ?.Select(clip => clip.Path == path ? clip with { ThumbnailPath = null } : clip)
            .ToList();
    }

    public static void ForgetList()
    {
        (s_clips, s_newest) = (null, null);
    }

    public static void ForgetFilter()
    {
        (s_shownGames, s_uneditedOnly, s_query) = (null, false, null);
    }

    public static void ForgetScroll()
    {
        (s_cards, s_fromTop) = (BatchSize, true);
    }

    public static string EditorOf(string path)
    {
        return $"{Route}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    public static ClipInfo? ListedAs(string? fileName)
    {
        return s_clips?.FirstOrDefault(clip => Path.GetFileName(clip.Path) == fileName);
    }

    private void Open(ClipInfo clip)
    {
        var index = _shown.ToList().FindIndex(shown => shown.Path == clip.Path);
        s_cards = Math.Min(s_cards, ((Math.Max(index, 0) / BatchSize) + 2) * BatchSize);
        _ = JavaScript.CallAsync("letsClip.lift", clip.Path);
        NavigationManager.NavigateTo(EditorOf(clip.Path));
    }

    public static async Task<string?> RenameClipAsync(
        ClipInfo clip,
        string? title,
        CaptureController controller,
        ISnackbar snackbar
    )
    {
        snackbar.RemoveByKey(clip.Path);
        if (s_deleting.Contains(clip.Path))
        {
            await RecycleAsync(clip.Path, snackbar);
        }

        string renamed;
        try
        {
            var move = Task.Run(() => ClipLibrary.RenameAsync(clip.Path, title));
            s_moves[clip.Path] = move;
            renamed = await move;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            snackbar.Add("The clip could not be renamed and may be in use", Severity.Warning);
            return null;
        }

        if (clip.CloudLink is not null && controller.Settings.CloudToken is { } token)
        {
            s_renaming.Add(renamed);
            _ = RetitleAsync(token, renamed);
        }

        if (
            !IsSearched
            && (
                await controller.Library.GetAsync(renamed, CancellationToken.None)
                ?? ClipLibrary.CloudCardAt(renamed)
            )
                is { } fresh
        )
        {
            s_clips = s_clips?.Select(shown => shown.Path == clip.Path ? fresh : shown).ToList();
            if (s_keys.Remove(clip.Path, out var key))
            {
                s_keys[renamed] = key;
            }
        }

        ClipsChanged?.Invoke();
        return renamed;
    }

    public static async Task<string> NowAtAsync(string path)
    {
        if (!s_moves.TryGetValue(path, out var move))
        {
            return path;
        }

        try
        {
            var moved = await move;
            return File.Exists(path) || ClipLibrary.CloudCardAt(path) is not null ? path : moved;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return path;
        }
    }

    private static async Task RetitleAsync(string token, string path)
    {
        try
        {
            await Task.Run(() => ClipLibrary.RewriteCloudPageAsync(token, path));
        }
        catch (Exception exception)
        {
            s_logger.Warn($"Failed To Rename A Cloud Page: Error={exception.GetType().Name}");
        }
        finally
        {
            s_renaming.Remove(path);
            ClipsChanged?.Invoke();
        }
    }

    public static bool IsSavingAny => s_saving.Count > 0;

    public static bool IsSaving(string path)
    {
        return s_saving.Contains(path);
    }

    public static bool StartSaving(string path)
    {
        return s_saving.Add(path);
    }

    public static void EndSaving(string path)
    {
        s_saving.Remove(path);
        ClipsChanged?.Invoke();
    }

    public static bool IsRenaming(string path)
    {
        return s_renaming.Contains(path);
    }

    public static bool IsDuplicating(string path)
    {
        return s_duplicating.Contains(path);
    }

    private bool IsWorking(string path)
    {
        return CloudAccount.IsDownloading(path)
            || CloudAccount.IsRemoving(path)
            || IsRenaming(path)
            || IsDuplicating(path)
            || IsSaving(path)
            || _preparing.Contains(path);
    }

    public static async Task<bool> DuplicateAsync(string path, ISnackbar snackbar)
    {
        if (!s_duplicating.Add(path))
        {
            return false;
        }

        try
        {
            await Task.Run(() => ClipLibrary.Duplicate(path));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            snackbar.Add("The disk may be too full to duplicate the clip", Severity.Warning);
            return false;
        }
        finally
        {
            s_duplicating.Remove(path);
        }
    }

    private async Task DeleteAsync(ClipInfo clip)
    {
        DeleteLater(clip.Path, Snackbar, DeletedText(clip));
        ++_loads;
        await ShowAsync(s_clips ?? []);
    }

    #region Deletes
    public static string DeletedText(ClipInfo clip)
    {
        return clip.CloudLink is null
            ? "Deleted the clip"
            : "Removed from this PC but kept in the cloud";
    }

    public static void DeleteLater(string path, ISnackbar snackbar, string said)
    {
        if (!s_deleting.Add(path))
        {
            return;
        }

        s_logger.Info($"Deleted A Clip: Clip={Path.GetFileName(path)}");
        ClipsChanged?.Invoke();
        var undone = false;
        snackbar.RemoveByKey(path);
        var shown = snackbar.AddUndo(
            said,
            () =>
            {
                undone = true;
                if (StopDeleting(path))
                {
                    s_logger.Info($"Undid A Delete: Clip={Path.GetFileName(path)}");
                    ClipsChanged?.Invoke();
                }

                return Task.CompletedTask;
            },
            path
        );
        if (shown is null)
        {
            _ = RecycleAsync(path, snackbar);
            return;
        }

        var dispatcher = System.Windows.Application.Current.Dispatcher;
        shown.OnClose += _ =>
            dispatcher.InvokeAsync(() =>
                undone ? Task.CompletedTask : RecycleAsync(path, snackbar)
            );
    }

    public static bool IsDeleting(string path)
    {
        return s_deleting.Contains(path);
    }

    public static IReadOnlyList<string> PendingDeletes => [.. s_deleting];

    public static bool KeepHere(string path)
    {
        if (StopDeleting(path))
        {
            ClipsChanged?.Invoke();
        }

        return !s_recycling.ContainsKey(path);
    }

    private static bool StopDeleting(string path)
    {
        return !s_recycling.ContainsKey(path) && s_deleting.Remove(path);
    }

    private static async Task RecycleAsync(string path, ISnackbar? snackbar)
    {
        if (s_recycling.TryGetValue(path, out var running))
        {
            await running;
            return;
        }

        if (!s_deleting.Contains(path))
        {
            return;
        }

        var recycling = Task.Run(() => !File.Exists(path) || ClipLibrary.RecycleClip(path));
        s_recycling[path] = recycling;
        var recycled = await recycling;
        s_recycling.Remove(path);
        s_deleting.Remove(path);
        if (!recycled)
        {
            snackbar?.Add("The clip could not be deleted and may be in use", Severity.Warning);
        }

        ClipsChanged?.Invoke();
    }

    public static async Task FinishDeletesAsync(ISnackbar? snackbar = null)
    {
        foreach (var path in PendingDeletes)
        {
            snackbar?.RemoveByKey(path);
        }

        await Task.WhenAll([.. s_deleting.ToList().Select(path => RecycleAsync(path, null))]);
    }

    public static void FinishDeletes()
    {
        var running = s_recycling.Values.ToList();
        foreach (var path in s_deleting.Where(path => !s_recycling.ContainsKey(path)).ToList())
        {
            s_deleting.Remove(path);
            _ = ClipLibrary.RecycleClip(path, waitWhileBusy: false);
        }

        Task.WaitAll(running);
    }

    private static IReadOnlyList<ClipInfo> Kept(IReadOnlyList<ClipInfo> clips)
    {
        return s_deleting.Count == 0
            ? clips
            :
            [
                .. clips
                    .Where(clip => clip.CloudLink is not null || !s_deleting.Contains(clip.Path))
                    .Select(clip =>
                        s_deleting.Contains(clip.Path) ? clip with { IsCloudOnly = true } : clip
                    ),
            ];
    }
    #endregion

    public void Dispose()
    {
        ClipsChanged -= OnLibraryChanged;
        CloudAccount.DownloadsChanged -= OnChanged;
        Controller.Changed -= OnChanged;
        Controller.Library.Changed -= OnLibraryChanged;
        Controller.Library.PicturesDone -= OnChanged;
        Controller.Library.PictureMade -= OnPictureMade;
        Controller.Exports.Changed -= OnChanged;
        Controller.Recorder.ClipSaved -= OnClipSaved;
        _closing.Cancel();
        _closing.Dispose();

        _ = JavaScript.CallAsync("letsClip.stopEnd");
        _reference?.Dispose();
        GC.SuppressFinalize(this);
    }
}
