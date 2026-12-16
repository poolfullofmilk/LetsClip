using System.Runtime.InteropServices;
using System.Windows;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public partial class MoreMenu
{
    private MudMenu? _menu;
    private bool _checking;

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    // A Newer Release Waits
    [Parameter]
    public bool Dot { get; set; }

    // A Newer Release For The App To Offer
    [Parameter]
    public EventCallback<ReleaseInfo> UpdateFound { get; set; }

    [Parameter]
    public required string LogsFolder { get; set; }

    // Heads The Copied Log, What It Names Besides Errors
    [Parameter]
    public required string PrivacyNote { get; set; }

    // A Logger Whose Entries Never Reach A Report
    [Parameter]
    public string? PrivateLogger { get; set; }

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

    private async Task CheckForUpdatesAsync()
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        var latest = await Updater.CheckAsync();

        // The Spinner Stops Before An Offer Opens
        _checking = false;
        StateHasChanged();
        if (latest is null)
        {
            Snackbar.Add("Could not check for updates right now", Severity.Warning);
        }
        else if (latest.Version <= Updater.App.Version)
        {
            Snackbar.Add(
                $"{Updater.App.Name} {Updater.App.VersionText} is the latest version",
                Severity.Success
            );
        }
        else
        {
            // The Offer Opens Over The Page, Not Over This Menu
            if (_menu is not null)
            {
                await _menu.CloseMenuAsync();
            }

            await UpdateFound.InvokeAsync(latest);
        }
    }

    private async Task ReportProblemAsync()
    {
        // Log To The Clipboard, Then The Issue In The Browser
        var log = await Task.Run(() =>
            ProblemReport.RecentLog(LogsFolder, PrivacyNote, PrivateLogger)
        );
        try
        {
            Clipboard.SetText(log);
        }
        catch (ExternalException)
        {
            // Another App Holds The Clipboard, No Issue Opens Without It
            Snackbar.Add("The clipboard is busy right now", Severity.Warning);
            return;
        }

        Snackbar.Add("The log is copied and ready to paste into the issue", Severity.Success);
        Explorer.Open(ProblemReport.IssueUrl());
    }

    private void OpenLogs()
    {
        Explorer.OpenFolder(LogsFolder);
    }

    private async Task ShowAboutAsync()
    {
        var parameters = new DialogParameters<AboutDialog>
        {
            { dialog => dialog.Description, Description },
            { dialog => dialog.Detail, Detail?.Invoke() },
        };
        await DialogService.ShowAsync<AboutDialog>(
            null,
            parameters,
            new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true }
        );
    }
}
