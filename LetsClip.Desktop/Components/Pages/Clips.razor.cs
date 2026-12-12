using System.Collections.Concurrent;
using System.ComponentModel;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsShared.Desktop.Interop;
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

    // Cards Render In Batches, More As The Last One Nears
    private const int BatchSize = 60;

    // Past This Many Cards A Change Only Fades
    private const int NamedCards = 2 * BatchSize;

    private readonly CancellationTokenSource _closing = new();
    private DotNetObjectReference<Clips>? _reference;
    private Action? _nextChange;
    private int _loads;

    // The List Last Drawn, Read Again Until The Next Render
    private IReadOnlyList<ClipInfo> _shown = [];
    private (int Count, int Cards, string? Last) _armed;

    // Pictures Made Meanwhile, Swapped In One Pass
    private readonly ConcurrentDictionary<string, string> _madePictures = new();
    private int _swapQueued;

    // Cards Read For Discord Show Working Meanwhile
    private readonly HashSet<string> _preparing = [];

    // The Last List, So Coming Back Never Shows A Spinner
    private static IReadOnlyList<ClipInfo>? s_clips;

    // Pictures Made Before The First List Showed
    private static readonly Dictionary<string, string> s_earlyPictures = [];

    // Cards Drawn Before, So Coming Back Lands In Place
    private static int s_cards = BatchSize;

    // The Games Shown, Null For All, Kept While LetsClip Runs
    private static HashSet<string>? s_shownGames;

    // Only Unedited Clips, Kept Like The Games
    private static bool s_uneditedOnly;

    // Names Or Games Containing This, Kept Like The Filter
    private static string? s_query;

    // A Game Picked Elsewhere Starts At The Top
    private static bool s_fromTop;

    // Deleted Clips Stay Hidden Until The Bin Has Them
    private static readonly HashSet<string> s_deleting = [with(StringComparer.OrdinalIgnoreCase)];

    // Recycles Running Off The Window's Thread, One A Clip
    private static readonly Dictionary<string, Task<bool>> s_recycling =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    // Renamed Clips Waiting On Their Cloud Link
    private static readonly HashSet<string> s_renaming = [with(StringComparer.OrdinalIgnoreCase)];

    private HashSet<string> _draft = [];
    private bool _draftUnedited;

    private DotNetObjectReference<Clips> Reference =>
        _reference ??= DotNetObjectReference.Create(this);

    private static bool IsFiltered => s_shownGames is not null || s_uneditedOnly;

    // Each Picked Source And Only Unedited Count, None Picked Too
    private static int FilterCount =>
        (s_shownGames is { } shown ? Math.Max(1, shown.Count) : 0) + (s_uneditedOnly ? 1 : 0);

    private static bool IsSearched => !string.IsNullOrWhiteSpace(s_query);

    private static int UneditedCount => s_clips?.Count(clip => !clip.IsEdited) ?? 0;

    // A Tick Must Change The Cards, Unticking Always Can
    private bool UneditedDisabled =>
        !_draftUnedited && UneditedCount is var count && (count == 0 || count == s_clips?.Count);

    // A Lone Source Has Nothing To Pick Between
    private static bool OneSource => Games.Count < 2;

    // Sorted By Time, Clips Sit Under Day, Week Or Month
    private bool IsGrouped => Controller.Settings.ClipSort is ClipSort.Newest or ClipSort.Oldest;

    // What The Cards Show, Filtered Then Ordered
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

    private static IReadOnlyList<string> Games =>
        [
            .. (s_clips ?? [])
                .Select(clip => clip.Source)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.CurrentCultureIgnoreCase),
        ];

    // Hidden For Deleting Or Back, The Editor Follows
    public static event Action? ClipsChanged;

    protected override async Task OnInitializedAsync()
    {
        // A Clip Deleted In The Editor Never Flashes Back
        if (s_clips is not null)
        {
            s_clips = Kept(s_clips);
        }

        ClipsChanged += OnLibraryChanged;
        CloudAccount.DownloadsChanged += OnExportsChanged;

        // Saves List At Once, The Watcher Covers Explorer
        Controller.Library.Changed += OnLibraryChanged;
        Controller.Library.PicturesDone += OnPicturesDone;
        Controller.Library.PictureMade += OnPictureMade;
        Controller.Exports.Changed += OnExportsChanged;
        Controller.Exports.Finished += OnExportFinished;
        Controller.Recorder.ClipSaved += OnClipSaved;
        await LoadAsync();
    }

    private void OnPicturesDone()
    {
        // A Pass That Made Nothing Still Stops The Tiles' Spinners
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
        // Every Picture Made Since, Only Those Cards Change
        Interlocked.Exchange(ref _swapQueued, 0);
        var made = new Dictionary<string, string>();
        foreach (var path in _madePictures.Keys)
        {
            if (_madePictures.TryRemove(path, out var picture))
            {
                made[path] = picture;
            }
        }

        if (s_clips is not { } clips)
        {
            foreach (var (path, picture) in made)
            {
                s_earlyPictures[path] = picture;
            }

            return;
        }

        s_clips =
        [
            .. clips.Select(clip =>
                made.TryGetValue(clip.Path, out var picture)
                    ? clip with
                    {
                        ThumbnailPath = picture,
                    }
                    : clip
            ),
        ];
        StateHasChanged();
    }

    private static IReadOnlyList<ClipInfo> WithEarlyPictures(IReadOnlyList<ClipInfo> clips)
    {
        // The First Start Paints Before Its List Lands
        if (s_earlyPictures.Count == 0)
        {
            return clips;
        }

        IReadOnlyList<ClipInfo> pictured =
        [
            .. clips.Select(clip =>
                clip.ThumbnailPath is null
                && s_earlyPictures.TryGetValue(clip.Path, out var picture)
                    ? clip with
                    {
                        ThumbnailPath = picture,
                    }
                    : clip
            ),
        ];
        s_earlyPictures.Clear();
        return pictured;
    }

    private void OnExportsChanged()
    {
        // An Exporting Clip Cannot Be Deleted Meanwhile
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnExportFinished(ExportOutcome outcome)
    {
        // A Cut Or Cloud Link Shows On Its Card
        _ = InvokeAsync(LoadAsync);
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
        // A Newer Load Wins, A Closed Page Loads Nothing
        if (_closing.IsCancellationRequested)
        {
            return;
        }

        var load = ++_loads;
        var token = _closing.Token;
        try
        {
            var clips = await Task.Run(() => Controller.Library.ListAsync(token), token);
            if (load == _loads && !token.IsCancellationRequested)
            {
                await ShowAsync(clips);
            }
        }
        catch (OperationCanceledException)
        {
            // Left The Page Mid Load
        }
    }

    private async Task ShowAsync(IReadOnlyList<ClipInfo> listed)
    {
        // The Same Cards Just Update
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

        await ChangeAsync(() => s_clips = WithEarlyPictures(clips));
    }

    private async Task ChangeAsync(Action change, bool fromTop = false)
    {
        // Cards Slide To New Places, Others Fade In Or Out
        _nextChange += change;
        if (fromTop)
        {
            // A New Order Or Filter Starts At Its First Batch
            _nextChange += () => s_cards = BatchSize;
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
        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // A Card Dragged Out Asks This Page For Its File
        if (firstRender)
        {
            await JavaScript.CallAsync("letsClip.dragClips", Reference);
        }

        // Back Where It Was Left, Once Cached Cards Are Drawn
        if (firstRender && s_clips is not null && !s_fromTop)
        {
            await JavaScript.CallAsync("letsClip.restoreScroll");
        }

        s_fromTop = false;

        // The Cards Drawn Get Their Pictures Before The Rest
        Controller.Library.ShowFirst(_shown.Take(s_cards).Select(clip => clip.Path));

        // Ponytail: Each Batch Diffs Every Shown Card, Fine To Thousands
        var armed = (_shown.Count, s_cards, _shown.Take(s_cards).LastOrDefault()?.Path);
        if (_shown.Count <= s_cards)
        {
            // Nothing Watched, A Long List Again Arms Anew
            _armed = default;
        }
        else if (armed != _armed)
        {
            _armed = armed;
            await JavaScript.CallAsync("letsClip.watchEnd", Reference, nameof(ShowMoreCards));
        }
    }

    [JSInvokable]
    public void DragFile(string path)
    {
        // Only A Shown Card's Clip, No Other File Is Named
        if (_shown.Any(clip => clip.Path == path && !clip.IsCloudOnly))
        {
            DesktopShell.DragFile(path);
        }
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
        // The Name, File, Game, Header Or Date
        var query = s_query?.Trim();
        return string.IsNullOrEmpty(query)
            || clip.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || clip.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || clip.Source.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || GroupOf(clip).Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || Formatter
                .FormatDateTime(clip.RecordedAt)
                .Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private Task SearchAsync(string? query)
    {
        return ChangeAsync(() => s_query = query, fromTop: true);
    }

    private static string? CardStyle(ClipInfo clip)
    {
        // Its Own Name, So The Card Moves Rather Than Fades
        return s_cards > NamedCards
            ? null
            : $"view-transition-name:clip-{(uint)clip.Path.GetHashCode(StringComparison.OrdinalIgnoreCase)}";
    }

    private static string GroupOf(ClipInfo clip)
    {
        return Formatter.FormatGroup(clip.RecordedAt, DateTime.Today);
    }

    private IEnumerable<IGrouping<string, ClipInfo>> GroupsOf(IReadOnlyList<ClipInfo> shown)
    {
        // Sorted By Time The Groups Follow In Order, Else One
        return shown.Take(s_cards).GroupBy(clip => IsGrouped ? GroupOf(clip) : "");
    }

    private Dictionary<string, int> GroupCounts(IReadOnlyList<ClipInfo> shown)
    {
        // Each Header Counts Its Shown Clips, Drawn Or Not
        return IsGrouped ? shown.CountBy(GroupOf).ToDictionary() : [];
    }

    private string TimeOf(ClipInfo clip)
    {
        // Today Or Yesterday Shows The Time, Elsewhere The Date Too
        return IsGrouped && clip.RecordedAt.LocalDateTime.Date >= DateTime.Today.AddDays(-1)
            ? $"at {Formatter.FormatTime(clip.RecordedAt)}"
            : Formatter.FormatDateTime(clip.RecordedAt);
    }

    private async Task<ExportChoice?> ChoiceOfAsync(ClipInfo clip)
    {
        // The Kept Selection, Crop And Sound, As The Editor Exports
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
            Snackbar.Add("The clip could not be read, it may be in use", Severity.Warning);
            return null;
        }

        var metadata = ClipLibrary.MetadataOf(clip.Path);
        var range = metadata is { TrimStart: { } start, TrimEnd: { } end }
            ? TrimRange.Fit(start, end, media.Duration)
            : TrimRange.Whole(media.Duration);
        return new ExportChoice(
            clip,
            media,
            range,
            metadata?.Mix ?? new(),
            metadata?.NoVideo != true,
            metadata?.Box,
            Controller.Settings.ExportsDirectory
        );
    }

    private async Task DiscordAsync(ClipInfo clip)
    {
        // The Cloud's Link, Else Its Kept Selection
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
            else if (await ChoiceOfAsync(clip) is { } choice)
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

    private async Task ToCloudAsync(ClipInfo clip)
    {
        // A Kept Trim Or Crop Saves First, The Editor Asks
        if (HasKeptEdit(clip))
        {
            Open(clip);
            return;
        }

        // A Changed Clip Replaces Its Cloud Copy, Asked First
        if (
            clip.CloudLink is not null
            && !await ConfirmDialog.AskAsync(
                DialogService,
                "Upload to Cloud",
                CloudUpload.ReplacesText,
                removes: true
            )
        )
        {
            return;
        }

        if (
            Controller.Settings.CloudToken is { } token
            && Controller.Exports.Cloud(clip.Path, clip.Duration, token) is { } say
        )
        {
            Snackbar.Add(say, Severity.Warning);
        }
    }

    private static bool HasKeptEdit(ClipInfo clip)
    {
        return ClipLibrary.MetadataOf(clip.Path) is { } metadata
            && (
                metadata.Box is not null
                || metadata.Sound is not null
                || metadata.NoVideo
                || metadata is { TrimStart: { } start, TrimEnd: { } end }
                    && TrimRange.Fit(start, end, clip.Duration).CutsShort(clip.Duration)
            );
    }

    private async Task RemoveCloudAsync(ClipInfo clip)
    {
        if (await CloudAccount.RemoveClipAsync(DialogService, Snackbar, Controller, clip))
        {
            await LoadAsync();
        }
    }

    private async Task DownloadAsync(ClipInfo clip)
    {
        // Back On The PC, Its Card Redrawn At Once
        if (await CloudAccount.DownloadAsync(Snackbar, clip))
        {
            await LoadAsync();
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
        // Checks Answer At Once, The Cards Follow Through Their Fade
        _draft = new HashSet<string>(s_shownGames ?? [.. Games], StringComparer.OrdinalIgnoreCase);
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
        _draft = new HashSet<string>(Games, StringComparer.OrdinalIgnoreCase);
        _draftUnedited = false;
        await ApplyFilterAsync();
    }

    private async Task ApplyFilterAsync()
    {
        // Every Game Checked Means No Filter, New Games Show Too
        var shown = Games.All(_draft.Contains)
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
        // A Game Chip Lists That Game Alone, From The Top
        s_shownGames =
            Games is [var only] && only.Equals(source, StringComparison.OrdinalIgnoreCase)
                ? null
                : new HashSet<string>([source], StringComparer.OrdinalIgnoreCase);
        s_uneditedOnly = false;
        s_query = null;
        s_cards = BatchSize;
        s_fromTop = true;
    }
    #endregion

    public static void Replaced(string path)
    {
        // Its Old Picture Is Gone Until The Next List
        s_clips = s_clips
            ?.Select(clip => clip.Path == path ? clip with { ThumbnailPath = null } : clip)
            .ToList();
    }

    public static string EditorOf(string path)
    {
        return $"{Route}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    private void Open(ClipInfo clip)
    {
        // Coming Back Draws To This Clip And One Batch More
        var index = _shown.ToList().FindIndex(shown => shown.Path == clip.Path);
        s_cards = Math.Min(s_cards, ((Math.Max(index, 0) / BatchSize) + 2) * BatchSize);
        NavigationManager.NavigateTo(EditorOf(clip.Path));
    }

    private async Task RenameAsync(ClipInfo clip)
    {
        // The File Takes The Name, The Watcher Redraws Its Card
        if (
            await RenameDialog.AskAsync(DialogService, clip) is not { } name
            || clip.CustomTitleFrom(name) is var title && title == clip.CustomTitle
        )
        {
            return;
        }

        await RenameClipAsync(clip, title, Controller, Snackbar);
    }

    public static async Task<string?> RenameClipAsync(
        ClipInfo clip,
        string? title,
        CaptureController controller,
        ISnackbar snackbar
    )
    {
        // Renamed Here At Once, The Cloud Link Behind A Ring
        string renamed;
        try
        {
            renamed = await Task.Run(() => ClipLibrary.RenameAsync(clip.Path, title));
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            snackbar.Add("The clip could not be renamed, it may be in use", Severity.Warning);
            return null;
        }

        if (clip.CloudLink is not null && controller.Settings.CloudToken is { } token)
        {
            s_renaming.Add(renamed);
            _ = RetitleAsync(token, renamed, snackbar);
        }

        ClipsChanged?.Invoke();
        return renamed;
    }

    private static async Task RetitleAsync(string token, string path, ISnackbar snackbar)
    {
        // Its Cloud Link Shows The New Name Too
        try
        {
            if (!await Task.Run(() => ClipLibrary.RewriteCloudPageAsync(token, path)))
            {
                snackbar.Add(
                    "The cloud link keeps its old name, the cloud could not be reached",
                    Severity.Warning
                );
            }
        }
        finally
        {
            s_renaming.Remove(path);
            ClipsChanged?.Invoke();
        }
    }

    public static bool IsRenaming(string path)
    {
        return s_renaming.Contains(path);
    }

    public static async Task<bool> DuplicateAsync(string path, ISnackbar snackbar)
    {
        // A Copy Beside It, The Watcher Draws Its Card
        try
        {
            await Task.Run(() => ClipLibrary.Duplicate(path));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            snackbar.Add(
                "The clip could not be duplicated, the disk may be full",
                Severity.Warning
            );
            return false;
        }
    }

    private async Task DeleteAsync(ClipInfo clip)
    {
        // The Card Goes At Once, Undo Brings It Back
        DeleteLater(clip.Path, Snackbar);
        ++_loads;
        await ShowAsync(s_clips ?? []);
    }

    #region Deletes
    public static void DeleteLater(string path, ISnackbar snackbar, string? said = null)
    {
        // Hidden At Once, Recycled After Undo, Cloud Copies Stay
        s_deleting.Add(path);
        s_logger.Info($"Deleted A Clip: Clip={Path.GetFileName(path)}");
        ClipsChanged?.Invoke();
        var undone = false;
        var shown = snackbar.Add(
            said
                ?? (
                    ClipLibrary.MetadataOf(path)?.CloudLink is null
                        ? "Deleted the clip"
                        : "Removed from this PC, the cloud keeps it"
                ),
            Severity.Success,
            options =>
            {
                // A Button Alone Would Keep It Open Until Pressed
                options.RequireInteraction = false;
                options.Action = "Undo";
                options.ActionVariant = Variant.Text;
                options.OnClick = _ =>
                {
                    undone = true;
                    if (StopDeleting(path))
                    {
                        s_logger.Info($"Undid A Delete: Clip={Path.GetFileName(path)}");
                        ClipsChanged?.Invoke();
                    }

                    return Task.CompletedTask;
                };
            },
            path
        );
        if (shown is null)
        {
            _ = RecycleAsync(path, snackbar);
            return;
        }

        // Closed On A Timer Thread, Recycled On The Window's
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

    public static bool KeepHere(string path)
    {
        // Like Undo, Its Closing Snackbar Then Recycles Nothing
        if (StopDeleting(path))
        {
            ClipsChanged?.Invoke();
        }

        // Already Leaving For The Bin, So Fetched Again
        return !s_recycling.ContainsKey(path);
    }

    private static bool StopDeleting(string path)
    {
        // A Recycle Already Running Is Never Taken Back
        return !s_recycling.ContainsKey(path) && s_deleting.Remove(path);
    }

    private static Task RecycleAsync(string path, ISnackbar? snackbar)
    {
        // Claimed Once, A Second Ask Waits For The Same Recycle
        if (s_recycling.TryGetValue(path, out var running))
        {
            return running;
        }

        if (!s_deleting.Contains(path))
        {
            return Task.CompletedTask;
        }

        var recycling = Task.Run(() => !File.Exists(path) || ClipLibrary.RecycleClip(path));
        s_recycling[path] = recycling;
        return EndRecycleAsync(path, recycling, snackbar);
    }

    private static async Task EndRecycleAsync(
        string path,
        Task<bool> recycling,
        ISnackbar? snackbar
    )
    {
        // Its Card Stays Hidden Until The Bin Has Its Files
        var recycled = await recycling;
        s_recycling.Remove(path);
        s_deleting.Remove(path);
        if (!recycled)
        {
            snackbar?.Add("The clip could not be deleted, it may be in use", Severity.Warning);
        }

        ClipsChanged?.Invoke();
    }

    public static async Task FinishDeletesAsync()
    {
        // Exiting Or Opening The Bin Waits For Every Recycle
        await Task.WhenAll([.. s_deleting.ToList().Select(path => RecycleAsync(path, null))]);
    }

    public static void FinishDeletes()
    {
        // Running Recycles Finish, The Rest Get One Try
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
        // A Clip In The Cloud Stays As Its Cloud Card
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

    private void OpenFolder()
    {
        Explorer.OpenFolder(Controller.Settings.ClipsDirectory);
    }

    public void Dispose()
    {
        ClipsChanged -= OnLibraryChanged;
        CloudAccount.DownloadsChanged -= OnExportsChanged;
        Controller.Library.Changed -= OnLibraryChanged;
        Controller.Library.PicturesDone -= OnPicturesDone;
        Controller.Library.PictureMade -= OnPictureMade;
        Controller.Exports.Changed -= OnExportsChanged;
        Controller.Exports.Finished -= OnExportFinished;
        Controller.Recorder.ClipSaved -= OnClipSaved;
        _closing.Cancel();
        _closing.Dispose();
        _reference?.Dispose();
        GC.SuppressFinalize(this);
    }
}
