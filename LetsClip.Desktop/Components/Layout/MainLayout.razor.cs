using System.ComponentModel;
using System.Net.Http;
using System.Windows;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsShared.Desktop.Components;
using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Layout;

public partial class MainLayout : IDisposable
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private bool _checking;
    private Task _changesClosed = Task.CompletedTask;

    protected override void OnInitialized()
    {
        Shell.UpdatesChanged += OnUpdatesChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Found While Hidden, Offered Once The Page Is Up
        if (firstRender)
        {
            await OfferUpdatesAsync();
        }
    }

    private void OnUpdatesChanged()
    {
        _ = InvokeAsync(async () =>
        {
            StateHasChanged();
            await OfferUpdatesAsync();
        });
    }

    private async Task OfferUpdatesAsync()
    {
        // The Last Update's Changes, Then Any Newer One Once Closed
        if (Shell.TakeChanges() is { } changes)
        {
            _changesClosed = ShowChangesAsync(changes);
        }

        await _changesClosed;
        if (Shell.TakeUnofferedUpdate() is { } release)
        {
            await ShowUpdateAsync(release);
        }
    }

    private async Task ShowChangesAsync(IReadOnlyList<string> changes)
    {
        var shown = await DialogService.ShowAsync<ChangesDialog>(
            null,
            new DialogParameters<ChangesDialog> { { dialog => dialog.Changes, changes } },
            new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true }
        );
        await shown.Result;
    }

    private async Task CheckForUpdatesAsync()
    {
        // Offline It Waits Ten Seconds, More Spins Meanwhile
        if (_checking)
        {
            return;
        }

        _checking = true;
        ReleaseInfo? latest;
        try
        {
            latest = await Updater.CheckAsync();
        }
        finally
        {
            _checking = false;
        }

        if (latest is null)
        {
            Snackbar.Add("Could not check for updates right now", Severity.Warning);
            return;
        }

        if (latest.Version <= AppInfo.Version)
        {
            Snackbar.Add($"LetsClip {AppInfo.VersionText} is the latest version", Severity.Success);
            return;
        }

        // Asked By Hand, The Dialog Opens Even If Offered Before
        Shell.ReportUpdate(latest, offered: true);
        await ShowUpdateAsync(latest);
    }

    private async Task ShowUpdateAsync(ReleaseInfo release)
    {
        IDialogReference? dialog = null;
        dialog = await DialogService.ShowAsync<UpdateDialog>(
            null,
            new DialogParameters<UpdateDialog>
            {
                { update => update.Title, $"LetsClip {release.Tag} is Out" },
                {
                    update => update.Text,
                    $"You have {AppInfo.VersionText}, updating restarts LetsClip and recording starts again by itself"
                },
                { update => update.Install, progress => InstallAsync(release, progress, dialog) },
            },
            new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true }
        );
    }

    private async Task<bool> InstallAsync(
        ReleaseInfo release,
        IProgress<(long Received, long Total)> progress,
        IDialogReference? dialog
    )
    {
        // Debug Or Renamed Builds Have No Release Exe To Replace
        if (!Updater.CanInstall)
        {
            OpenReleasePage(dialog);
            return true;
        }

        try
        {
            // The Tray Downloads, Starts The New Exe And Exits
            if (Application.Current is App { Tray: { } tray })
            {
                await tray.InstallUpdateAsync(release, progress);
            }

            return true;
        }
        catch (InvalidDataException exception)
        {
            // An Unverified Download Never Runs, By Hand Neither
            s_logger.Error(exception, "Failed To Verify An Update");
            Snackbar.Add(
                "The update could not be verified and was not installed",
                Severity.Warning
            );
        }
        catch (UnauthorizedAccessException exception)
        {
            // A Protected Folder Takes A Manual Download
            s_logger.Error(exception, "Failed To Update: Reason=App Folder Is Protected");
            Snackbar.Add("LetsClip cannot write to its own folder", Severity.Warning);
            OpenReleasePage(dialog);
            return true;
        }
        catch (Exception exception)
            when (exception
                    is HttpRequestException
                        or IOException
                        or OperationCanceledException
                        or Win32Exception
            )
        {
            s_logger.Error(exception, "Failed To Update");
            Snackbar.Add("The update failed, try again later", Severity.Warning);
        }

        return false;
    }

    private static void OpenReleasePage(IDialogReference? dialog)
    {
        Explorer.Open(AppInfo.LatestReleaseUrl);
        dialog?.Close();
    }

    private async Task ReportProblemAsync()
    {
        // Log To The Clipboard, Then The Issue In The Browser
        var log = await Task.Run(ProblemReport.RecentLog);
        DesktopShell.Copy(log, "The log is copied, paste it into the issue", Snackbar);
        Explorer.Open(ProblemReport.IssueUrl());
    }

    // What Records Now Or Last, Graphics Card Or CPU
    private string? EncoderText() =>
        Controller.Recorder.Encoder is { } encoder
            ? $"Records with {encoder.Name}{(encoder.GpuFrames ? " on the GPU" : "")}"
            : null;

    public void Dispose()
    {
        Shell.UpdatesChanged -= OnUpdatesChanged;
        GC.SuppressFinalize(this);
    }
}
