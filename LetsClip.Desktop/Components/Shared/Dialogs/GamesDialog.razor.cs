using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Common;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Games;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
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

    // By Name Alone, A Switch Never Moves One
    private List<AddedGame> _rows = [];
    private List<AddedGame>? _apps;

    // On The Start Menu, Listed Without Being Added
    private HashSet<string> _installed = [];
    private Dictionary<string, GameEntry> _listed = [with(StringComparer.OrdinalIgnoreCase)];
    private readonly Dictionary<string, string> _icons = [with(StringComparer.OrdinalIgnoreCase)];
    private string? _search;
    private static readonly SegmentedButtonOption<bool>[] s_kinds =
    [
        new(false, "Games"),
        new(true, "Apps"),
    ];

    private bool _showApps;
    private MudMenu? _browseMenu;

    private bool IsLoading => _apps is null || !Controller.GamesScanned;

    public static Task ShowAsync(IDialogService dialogService)
    {
        return dialogService.ShowAsync<GamesDialog>(
            (string?)null,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true }
        );
    }

    // Library Games And Exes Added As Games Under Games, Others Apps
    private IReadOnlyList<AddedGame> ShownRows =>
        [.. _rows.Where(row => IsGame(row) != _showApps && Matches(row))];

    private bool Matches(AddedGame row)
    {
        return Formatter.Finds(row.Name, _search);
    }

    private void ShowMatches()
    {
        // Found Only On The Other Side, That Side Shows
        if (ShownRows.Count == 0 && _rows.Exists(Matches))
        {
            _showApps = !_showApps;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        // A Game Installed Since Launch Joins The List When Found
        Controller.Changed += OnChanged;
        _ = Controller.ScanGamesAsync();
        (_apps, _installed) = await Task.Run(GameWatcher.FindApps);
        await RefreshAsync();
    }

    private void OnChanged()
    {
        _ = InvokeAsync(async () =>
        {
            await RefreshAsync();
            StateHasChanged();
        });
    }

    private async Task RefreshAsync()
    {
        // Rows Wait For The Library Scan And The Apps
        if (_apps is not { } apps || !Controller.GamesScanned)
        {
            return;
        }

        _listed = Controller
            .GameList()
            .ToDictionary(game => game.Key, StringComparer.OrdinalIgnoreCase);
        var paths = apps.Where(app => app.Path is not null)
            .DistinctBy(app => app.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(app => app.Key, app => app.Path, StringComparer.OrdinalIgnoreCase);
        var shown = _rows.Select(row => row.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // New Rows Join The Others By Name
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
        if (fresh.Count == 0)
        {
            return;
        }

        // Icons Are Read Once, Then Kept Beside The Thumbnails
        var icons = await Task.Run(() =>
            fresh.Select(row => (row.Key, Url: DesktopShell.IconUrl(row.Path))).ToList()
        );
        foreach (var (key, url) in icons)
        {
            _icons[key] = url;
        }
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
        // Never A Library Game, Nor A Start Menu App That Stays Listed
        return _listed.TryGetValue(row.Key, out var game)
            && !game.IsInstalledGame
            && (game.IsGame || !_installed.Contains(row.Key));
    }

    private void Remove(AddedGame row)
    {
        var wasRecorded = IsRecorded(row);
        bool IsRow(AddedGame other) =>
            other.Key.Equals(row.Key, StringComparison.OrdinalIgnoreCase);

        // Undo Brings Back The Entry Itself, Added As A Game Or App
        var added = Controller.Settings.AddedGames?.FirstOrDefault(IsRow) ?? row;

        // Open Right Now, It Would Come Straight Back
        _apps?.RemoveAll(IsRow);
        _rows.RemoveAll(IsRow);
        Controller.RemoveApp(added);
        Snackbar.AddUndo($"Removed {row.Name}", () =>
        {
            // Back As It Was, Switched Off Included
            Controller.SetRecorded([added], true);
            if (!wasRecorded)
            {
                Controller.SetRecorded([added], false);
            }

            return Task.CompletedTask;
        });
    }

    private void SetRecorded(AddedGame row, bool on)
    {
        Controller.SetRecorded([row], on);
    }

    private string AllIcon(IReadOnlyList<AddedGame> shown)
    {
        // All, Some Or None Of The Shown Rows
        var recorded = shown.Count(IsRecorded);
        return recorded == 0 ? Icons.Material.Rounded.CheckBoxOutlineBlank
            : recorded == shown.Count ? Icons.Material.Rounded.CheckBox
            : Icons.Material.Rounded.IndeterminateCheckBox;
    }

    private void ToggleAll()
    {
        // Every Shown Row At Once, None Once All Are On
        var shown = ShownRows;
        Controller.SetRecorded(shown, !shown.All(IsRecorded));
    }

    private async Task BrowseAsync(bool asGame)
    {
        // The Menu Closes Before The Picker Opens Over It
        await (_browseMenu?.CloseMenuAsync() ?? Task.CompletedTask);
        if (DesktopShell.PickGame(asGame) is not { } path)
        {
            return;
        }

        // Windows' Own Exes Never Join, Picked Or Found
        if (GameScanner.IsWindowsOwn(path))
        {
            Snackbar.Add("Apps in the Windows folder cannot be added", Severity.Warning);
            return;
        }

        // Searched For, The Added Exe Shows Among Many, A Library Game As One
        var game = GameWatcher.GameOf(path) with { IsGame = asGame };
        var isGame =
            asGame || (_listed.TryGetValue(game.Key, out var listed) && listed.IsInstalledGame);
        (_showApps, _search) = (!isGame, game.Name);
        Controller.AddApp(game);
    }

    public void Dispose()
    {
        Controller.Changed -= OnChanged;
        GC.SuppressFinalize(this);
    }
}
