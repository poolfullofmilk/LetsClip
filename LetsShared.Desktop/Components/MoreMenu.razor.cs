using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public partial class MoreMenu
{
    private MudMenu? _menu;

    [Inject]
    public required IDialogService DialogService { get; set; }

    // The App's Own Items, Above Logs And About
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // News Waits, Or A Check Runs
    [Parameter]
    public bool Dot { get; set; }

    [Parameter]
    public bool Busy { get; set; }

    [Parameter]
    public required string LogsFolder { get; set; }

    [Parameter]
    public required string Name { get; set; }

    // Version And Author, Under The Name
    [Parameter]
    public required string Version { get; set; }

    [Parameter]
    public required string Description { get; set; }

    // Read When About Opens, Like What Records Now
    [Parameter]
    public Func<string?>? Detail { get; set; }

    private Task ToggleAsync()
    {
        // A MudBlazor Button Keeps Its Press From The Activator
        return _menu?.ToggleMenuAsync(EventArgs.Empty) ?? Task.CompletedTask;
    }

    private void OpenLogs()
    {
        Explorer.OpenFolder(LogsFolder);
    }

    private async Task ShowAboutAsync()
    {
        var parameters = new DialogParameters<AboutDialog>
        {
            { dialog => dialog.Name, Name },
            { dialog => dialog.Version, Version },
            { dialog => dialog.Description, Description },
            { dialog => dialog.Detail, Detail?.Invoke() },
        };
        await DialogService.ShowAsync<AboutDialog>(
            null,
            parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true }
        );
    }
}
