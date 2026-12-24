using System.Runtime.InteropServices;
using System.Windows;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public sealed partial class MoreMenu
{
    private MudMenu? _menu;
    private bool _checking;

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Parameter]
    public bool Dot { get; set; }

    [Parameter]
    public EventCallback<ReleaseInfo> UpdateFound { get; set; }

    [Parameter]
    public required string LogsFolder { get; set; }

    [Parameter]
    public required string PrivacyNote { get; set; }

    [Parameter]
    public string? PrivateLogger { get; set; }

    [Parameter]
    public required string Description { get; set; }

    [Parameter]
    public Func<string?>? Detail { get; set; }

    private Task ToggleAsync()
    {
        return _menu?.ToggleMenuAsync(EventArgs.Empty) ?? Task.CompletedTask;
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);
        var latest = await Updater.CheckAsync();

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
            await UpdateFound.InvokeAsync(latest);
        }
    }

    private async Task ReportProblemAsync()
    {
        var log = await Task.Run(() =>
            ProblemReport.RecentLog(LogsFolder, PrivacyNote, PrivateLogger)
        );
        try
        {
            Clipboard.SetText(log);
        }
        catch (ExternalException)
        {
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
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);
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
