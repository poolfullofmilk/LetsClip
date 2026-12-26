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

    public const string Route = "Clips";

    private const int BatchSize = 60;

    private const int NamedCards = 2 * BatchSize;

    private const int NamedFiles = 5;

    private readonly CancellationTokenSource _closing = new();
    private DotNetObjectReference<Clips>? _reference;
    private Action? _nextChange;
    private int _loads;

    private IReadOnlyList<ClipInfo> _shown = [];
    private (int Count, int Cards, string? Last) _armed;

    private DateTimeOffset? _newestBefore;

    private static DateTimeOffset? s_newest;

    private readonly HashSet<string> _preparing = [];

    private static IReadOnlyList<ClipInfo>? s_clips;

    private static int s_cards = BatchSize;

    private static HashSet<string> s_hiddenGames = [with(StringComparer.OrdinalIgnoreCase)];

    private static bool s_uneditedOnly;

    private static string? s_query;

    private static bool s_fromTop;

    private static readonly HashSet<string> s_deleting = [with(StringComparer.OrdinalIgnoreCase)];

    private static readonly Dictionary<string, Task<bool>> s_recycling =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly HashSet<string> s_renaming = [with(StringComparer.OrdinalIgnoreCase)];

    private static Task s_retitling = Task.CompletedTask;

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

    private HashSet<string> _draft = [];
    private bool _draftUnedited;

    private DotNetObjectReference<Clips> Reference =>
        _reference ??= DotNetObjectReference.Create(this);

    private static bool HidesGames => Sources.Any(clip => s_hiddenGames.Contains(clip.Source));

    private static bool IsFiltered => HidesGames || s_uneditedOnly;

    private static int FilterCount =>
        (HidesGames ? Math.Max(1, Sources.Count(clip => !s_hiddenGames.Contains(clip.Source))) : 0)
        + (s_uneditedOnly ? 1 : 0);

    private static bool IsSearched => !string.IsNullOrWhiteSpace(s_query);

    private static int UneditedCount => s_clips?.Count(clip => !clip.IsEdited) ?? 0;

    private bool UneditedDisabled =>
        !_draftUnedited && UneditedCount is var count && (count == 0 || count == s_clips?.Count);

    private static bool OneSource => Sources.Count < 2;

    private bool FilterDisabled => !IsFiltered && OneSource && UneditedDisabled;

    private static bool SearchDisabled => s_clips is not { Count: > 0 } && !IsSearched;

    private bool SortDisabled =>
        _shown.Count < 2 && Controller.Settings.ClipSort == ClipSort.Newest;

    public static IReadOnlyList<string> PendingDeletes => [.. s_deleting];

    private bool IsGrouped => Controller.Settings.ClipSort is ClipSort.Newest or ClipSort.Oldest;

    private IReadOnlyList<ClipInfo> ShownClips
    {
        get
        {
            var shown = (s_clips ?? []).Where(clip =>
                !s_hiddenGames.Contains(clip.Source)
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
        Controller.Exports.Changed += OnChanged;
        Controller.Recorder.ClipSaved += OnClipSaved;
        await LoadAsync();
    }

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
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
            s_clips = clips;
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
    public void DragClip(string path)
    {
        if (_shown.FirstOrDefault(clip => clip.Path == path) is { } clip)
        {
            DesktopShell.DragClip(clip);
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

    private static string UnreadableTip(IReadOnlyList<string> unreadable)
    {
        var named = string.Join(", ", unreadable.Take(NamedFiles));
        var more = unreadable.Count - NamedFiles;
        return $"Open Clips Folder, Not Listed: {named}{(more > 0 ? $" and {more} More" : "")}";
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
            snackbar.Add(ClipExporter.InUseMessage, Severity.Warning);
            return null;
        }

        return new ExportChoice(clip, media, TrimRange.Whole(media.Duration), new(), true);
    }

    private async Task DiscordAsync(ClipInfo clip)
    {
        if (CloudUpload.Takes(clip, Controller.Settings))
        {
            await ToCloudAsync(clip, Controller.Settings.DiscordTarget);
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

    private async Task ToCloudAsync(ClipInfo clip, DiscordTarget? target = null)
    {
        if (
            !await ExportPanel.MayUploadAsync(
                DialogService,
                target is null ? "Upload to Cloud" : "Upload and Send",
                clip
            )
        )
        {
            return;
        }

        await RenamedAsync(clip.Path);
        Snackbar.RemoveByKey(clip.Path);
        if (
            Controller.Exports.Cloud(clip.Path, clip.Duration, Controller.Settings, target) is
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
        _draft = [with(StringComparer.OrdinalIgnoreCase), .. s_hiddenGames];
        _draftUnedited = s_uneditedOnly;
    }

    private async Task SetGameAsync(string game, bool shown)
    {
        _ = shown ? _draft.Remove(game) : _draft.Add(game);
        await ApplyFilterAsync();
    }

    private async Task SetUneditedAsync(bool unedited)
    {
        _draftUnedited = unedited;
        await ApplyFilterAsync();
    }

    private async Task ResetFilterAsync()
    {
        _draft.Clear();
        _draftUnedited = false;
        await ApplyFilterAsync();
    }

    private async Task ApplyFilterAsync()
    {
        HashSet<string> hidden = [with(StringComparer.OrdinalIgnoreCase), .. _draft];
        var unedited = _draftUnedited;
        await ChangeAsync(
            () => (s_hiddenGames, s_uneditedOnly) = (hidden, unedited),
            fromTop: true
        );
    }

    public static void ShowOnly(string source)
    {
        ForgetFilter();
        ForgetScroll();
        s_hiddenGames.UnionWith(Sources.Select(clip => clip.Source));
        s_hiddenGames.Remove(source);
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
        (s_hiddenGames, s_uneditedOnly, s_query) = (
            [with(StringComparer.OrdinalIgnoreCase)],
            false,
            null
        );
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
        clip = clip with { Path = await NowAtAsync(clip.Path) };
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
            s_moves.Remove(renamed);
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
            s_retitling = RetitleAsync(s_retitling, token, renamed);
        }

        if (
            (
                await controller.Library.GetAsync(renamed, CancellationToken.None)
                ?? ClipLibrary.CloudCardAt(renamed)
            )
                is { } fresh
            && Matches(fresh)
        )
        {
            s_clips = s_clips?.Select(shown => shown.Path == clip.Path ? fresh : shown).ToList();
            if (s_keys.Remove(clip.Path, out var key))
            {
                s_keys[renamed] = key;
            }
        }

        ClipsChanged?.Invoke();
        snackbar.RemoveByKey(nameof(RenameClipAsync));
        snackbar.Add("Updated the name", Severity.Success, key: nameof(RenameClipAsync));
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

    private static async Task RetitleAsync(Task before, string token, string path)
    {
        try
        {
            await before;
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

    public static Task RenamedAsync(string path)
    {
        return Waiting.WhileAsync(() => IsRenaming(path), TimeSpan.FromSeconds(30));
    }

    private bool IsWorking(string path)
    {
        return CloudAccount.IsDownloading(path)
            || CloudAccount.IsRemoving(path)
            || IsSaving(path)
            || Controller.Exports.IsExporting(path)
            || _preparing.Contains(path);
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
        return clip.SharesLink ? "Removed from this PC but kept in the cloud"
            : clip.CloudLink is null ? "Deleted the clip"
            : "Deleted the changes but the cloud keeps the clip before them";
    }

    private static bool StartDeleting(string path, ISnackbar? snackbar)
    {
        if (!s_deleting.Add(path))
        {
            return false;
        }

        s_logger.Info($"Deleted A Clip: Clip={Path.GetFileName(path)}");
        ClipsChanged?.Invoke();
        snackbar?.RemoveByKey(path);
        return true;
    }

    public static void DeleteNow(string path, ISnackbar? snackbar)
    {
        if (StartDeleting(path, snackbar))
        {
            _ = RecycleAsync(path, snackbar);
        }
    }

    public static void DeleteLater(string path, ISnackbar snackbar, string said)
    {
        if (!StartDeleting(path, snackbar))
        {
            return;
        }

        var undone = false;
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

        await Task.WhenAll([.. s_deleting.ToList().Select(path => RecycleAsync(path, snackbar))]);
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
                    .Where(clip => clip.SharesLink || !s_deleting.Contains(clip.Path))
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
        Controller.Exports.Changed -= OnChanged;
        Controller.Recorder.ClipSaved -= OnClipSaved;
        _closing.Cancel();
        _closing.Dispose();

        _ = JavaScript.CallAsync("letsClip.stopEnd");
        _reference?.Dispose();
        GC.SuppressFinalize(this);
    }
}
