using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Media;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Games;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public partial class GamesDialog : IDisposable
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    private List<AddedGame> _rows = [];
    private List<AddedGame>? _apps;

    private HashSet<string> _installed = [];
    private Dictionary<string, GameEntry> _listed = [with(StringComparer.OrdinalIgnoreCase)];
    private string? _search;
    private static readonly SegmentedButtonOption<bool>[] s_kinds =
    [
        new(false, "Games"),
        new(true, "Apps"),
    ];

    private bool _showApps;
    private string? _added;
    private bool _scrolls;

    private bool IsLoading => !Controller.GamesScanned || (_showApps && _apps is null);

    public static Task ShowAsync(IDialogService dialogService)
    {
        return dialogService.ShowAsync<GamesDialog>(
            (string?)null,
            new DialogOptions
            {
                MaxWidth = MaxWidth.Small,
                FullWidth = true,
                DefaultFocus = DefaultFocus.None,
            }
        );
    }

    private IReadOnlyList<AddedGame> ShownRows =>
        [.. _rows.Where(row => IsGame(row) != _showApps && Matches(row))];

    private bool Matches(AddedGame row)
    {
        return Formatter.Finds(row.Name, _search);
    }

    private void ShowMatches()
    {
        if (ShownRows.Count == 0 && _rows.Exists(Matches))
        {
            _showApps = !_showApps;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        Controller.Changed += OnChanged;
        GameIcon.Renew();
        _ = Controller.ScanGamesAsync();
        Refresh();
        (_apps, _installed) = await Task.Run(GameWatcher.FindApps);
        _rows = [];
        Refresh();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_scrolls && ShownRows.Any(IsAdded))
        {
            _scrolls = false;
            await JavaScript.CallAsync("letsClip.scrollToRow", ".games-table .added-row");
        }
    }

    private bool IsAdded(AddedGame row)
    {
        return row.Key.Equals(_added, StringComparison.OrdinalIgnoreCase);
    }

    private void OnChanged()
    {
        _ = InvokeAsync(() =>
        {
            Refresh();
            StateHasChanged();
        });
    }

    private void Refresh()
    {
        if (!Controller.GamesScanned)
        {
            return;
        }

        var apps = _apps ?? [];
        _listed = Controller
            .GameList()
            .ToDictionary(game => game.Key, StringComparer.OrdinalIgnoreCase);
        var paths = apps.Where(app => app.Path is not null)
            .DistinctBy(app => app.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => app.Path, StringComparer.OrdinalIgnoreCase);
        var shown = _rows.Select(row => row.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var fresh = _listed
            .Values.Select(game => new AddedGame(
                game.Key,
                game.Name,
                game.Path ?? paths.GetValueOrDefault(game.Key)
            ))
            .Concat(apps.Where(app => !_listed.ContainsKey(app.Key)))
            .Where(row => !shown.Contains(row.Key))
            .ToList();
        _rows =
        [
            .. _rows
                .Concat(fresh)
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    private bool IsRecorded(AddedGame row)
    {
        return _listed.TryGetValue(row.Key, out var game) && !game.IsRemoved;
    }

    private bool IsGame(AddedGame row)
    {
        return _listed.TryGetValue(row.Key, out var game) && game.IsGame;
    }

    private bool IsAddedByHand(AddedGame row)
    {
        return _listed.TryGetValue(row.Key, out var game)
            && !game.IsInstalledGame
            && (game.IsGame || !_installed.Contains(row.Key));
    }

    private void Remove(AddedGame row)
    {
        var wasRecorded = IsRecorded(row);
        bool IsRow(AddedGame other) =>
            other.Key.Equals(row.Key, StringComparison.OrdinalIgnoreCase);

        var added = Controller.Settings.AddedGames?.FirstOrDefault(IsRow) ?? row;

        _apps?.RemoveAll(IsRow);
        _rows.RemoveAll(IsRow);
        Controller.RemoveApp(added);
        Snackbar.AddUndo($"Removed {row.Name}", () =>
        {
            Controller.SetRecorded([added], true);
            if (!wasRecorded)
            {
                Controller.SetRecorded([added], false);
            }

            return Task.CompletedTask;
        });
    }

    private string AllIcon(IReadOnlyList<AddedGame> shown)
    {
        var recorded = shown.Count(IsRecorded);
        return recorded == 0 ? Icons.Material.Rounded.CheckBoxOutlineBlank
            : recorded == shown.Count ? Icons.Material.Rounded.CheckBox
            : Icons.Material.Rounded.IndeterminateCheckBox;
    }

    private void ToggleAll()
    {
        var shown = ShownRows;
        Controller.SetRecorded(shown, !shown.All(IsRecorded));
    }

    private void Browse()
    {
        var asGame = !_showApps;
        if (DesktopShell.PickGame(asGame) is not { } path)
        {
            return;
        }

        if (GameScanner.IsWindowsOwn(path))
        {
            Snackbar.Add("Apps in the Windows folder cannot be added", Severity.Warning);
            return;
        }

        var game = GameScanner.NamedAsIn(_apps ?? [], GameWatcher.GameOf(path)) with
        {
            IsGame = asGame,
        };
        var isGame =
            asGame || (_listed.TryGetValue(game.Key, out var listed) && listed.IsInstalledGame);
        (_showApps, _search, _added, _scrolls) = (!isGame, null, game.Key, true);
        Controller.AddApp(game);
    }

    public void Dispose()
    {
        Controller.Changed -= OnChanged;
        GC.SuppressFinalize(this);
    }
}
