using System.ComponentModel;
using System.Net.Http;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NLog;

namespace LetsShared.Desktop.Components;

public sealed partial class UpdateDialog
{
    private const string Starting = "Starting";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static IDialogService? s_offeringIn;

    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Parameter]
    public required ReleaseInfo Release { get; set; }

    [Parameter]
    public required Func<
        ReleaseInfo,
        IProgress<(long Received, long Total)>,
        Task<bool>
    > Install { get; set; }

    [Parameter]
    public string? RestartNote { get; set; }

    private MudButton? _updateButton;
    private bool _isInstalling;
    private bool _refocus;
    private int _percent;
    private long _total;
    private string _progressText = "";

    private bool IsDownloading => _progressText.Length > 0;

    private bool IsStarting => _progressText == Starting;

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
            if (s_offeringIn == dialogs)
            {
                s_offeringIn = null;
            }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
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
            s_logger.Error($"Failed To Verify An Update: Reason={exception.Message}");
            Snackbar.Add(
                "The update could not be verified and was not installed",
                Severity.Warning
            );
        }
        catch (UnauthorizedAccessException exception)
        {
            s_logger.Error(
                $"Failed To Update: Reason=App Folder Is Protected, Error={exception.GetType().Name}"
            );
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
