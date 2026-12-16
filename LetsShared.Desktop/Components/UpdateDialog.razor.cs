using System.ComponentModel;
using System.Net.Http;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NLog;

namespace LetsShared.Desktop.Components;

public partial class UpdateDialog
{
    private const string Starting = "Starting";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // One Offer At A Time, A Reloaded Page Offers Again
    private static IDialogService? s_offeringIn;

    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Parameter]
    public required ReleaseInfo Release { get; set; }

    // Starts The New Version, False When It Did Not
    [Parameter]
    public required Func<
        ReleaseInfo,
        IProgress<(long Received, long Total)>,
        Task<bool>
    > Install { get; set; }

    // What Else The Restart Brings, After The Shared Sentence
    [Parameter]
    public string? RestartNote { get; set; }

    private MudButton? _updateButton;
    private bool _isInstalling;
    private bool _refocus;
    private int _percent;
    private long _total;
    private string _progressText = "";

    // A Question The App Asks First Shows No Empty Download
    private bool IsDownloading => _progressText.Length > 0;

    // The New Version Unpacks, So The Bar Slides
    private bool IsStarting => _progressText == Starting;

    // The Button Reads What The Row Says, Starting Once Downloaded
    private string ButtonText =>
        IsStarting ? Starting
        : IsDownloading ? "Downloading"
        : "Update Now";

    private string Text =>
        $"Updating from {Updater.App.VersionText} restarts {Updater.App.Name}{(RestartNote is null ? "" : " " + RestartNote)}";

    public static async Task OfferAsync(
        IDialogService dialogs,
        ReleaseInfo release,
        Func<ReleaseInfo, IProgress<(long Received, long Total)>, Task<bool>> install,
        string? restartNote = null
    )
    {
        if (s_offeringIn == dialogs)
        {
            return;
        }

        s_offeringIn = dialogs;
        try
        {
            var parameters = new DialogParameters<UpdateDialog>
            {
                { dialog => dialog.Release, release },
                { dialog => dialog.Install, install },
                { dialog => dialog.RestartNote, restartNote },
            };
            var shown = await dialogs.ShowAsync<UpdateDialog>(
                null,
                parameters,
                new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true }
            );
            await shown.Result;
        }
        finally
        {
            // A Stale Page's Offer Never Frees A Newer One
            if (s_offeringIn == dialogs)
            {
                s_offeringIn = null;
            }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // A Failed Try Hands Focus Back To Update Now
        if (_refocus && _updateButton is not null)
        {
            _refocus = false;
            await _updateButton.FocusAsync();
        }
    }

    private async Task InstallAsync()
    {
        _isInstalling = true;
        _percent = 0;
        _total = 0;
        _progressText = "";
        await SetEscapeAsync(false);
        var progress = new Progress<(long Received, long Total)>(report =>
        {
            var text = FormatProgress(report.Received, report.Total);
            var percent =
                report.Total > 0 ? (int)Math.Min(100, report.Received * 100 / report.Total) : 0;

            // Redrawn Once Per Percent, Never After A Failure
            if (!_isInstalling || (percent == _percent && text == _progressText))
            {
                return;
            }

            _percent = percent;
            _total = report.Total;
            _progressText = text;
            StateHasChanged();
        });
        var started = false;
        try
        {
            started = await TryInstallAsync(progress);
        }
        finally
        {
            // Whatever Stopped It, The Dialog Answers Again
            if (!started)
            {
                _isInstalling = false;
                _progressText = "";
                _refocus = true;
                await SetEscapeAsync(true);
            }
        }
    }

    private async Task<bool> TryInstallAsync(IProgress<(long Received, long Total)> progress)
    {
        // Debug Or Renamed Builds Have No Release Exe To Replace
        if (!Updater.CanInstall)
        {
            OpenReleasePage();
            return true;
        }

        try
        {
            return await Install(Release, progress);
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
            Snackbar.Add(
                $"{Updater.App.Name} cannot write to its own folder so download the update from the page that opened",
                Severity.Warning
            );
            OpenReleasePage();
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
            // Passing Trouble, The Next Try May Work
            s_logger.Warn($"Failed To Update: Error={exception.GetType().Name}");
            Snackbar.Add("The update did not work this time", Severity.Warning);
        }

        return false;
    }

    private void OpenReleasePage()
    {
        Explorer.Open(Updater.App.ReleasePage);
        MudDialog.Close();
    }

    private Task SetEscapeAsync(bool closable)
    {
        return MudDialog.SetOptionsAsync(MudDialog.Options with { CloseOnEscapeKey = closable });
    }

    private static string FormatProgress(long received, long total)
    {
        // Megabytes Of A Million Bytes, Then Starting Once Downloaded
        const long Megabyte = 1_000_000;
        if (total > 0 && received >= total)
        {
            return Starting;
        }

        return total > 0
            ? $"{received / Megabyte} MB of {total / Megabyte} MB"
            : $"{received / Megabyte} MB";
    }
}
