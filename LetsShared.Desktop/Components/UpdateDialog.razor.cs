using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public partial class UpdateDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Parameter]
    public required string Title { get; set; }

    [Parameter]
    public required string Text { get; set; }

    // Downloads And Starts The New Version, False When It Failed
    [Parameter]
    public required Func<IProgress<(long Received, long Total)>, Task<bool>> Install { get; set; }

    private bool _isInstalling;
    private int _percent;
    private string _progressText = "";

    // A Question The App Asks First Shows No Empty Download
    private bool IsDownloading => _progressText.Length > 0;

    private async Task InstallAsync()
    {
        _isInstalling = true;
        _percent = 0;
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
            _progressText = text;
            StateHasChanged();
        });
        if (!await Install(progress))
        {
            _isInstalling = false;
            _progressText = "";
            await SetEscapeAsync(true);
        }
    }

    private Task SetEscapeAsync(bool closable)
    {
        return MudDialog.SetOptionsAsync(MudDialog.Options with { CloseOnEscapeKey = closable });
    }

    public static string FormatProgress(long received, long total)
    {
        // Whole Megabytes Only, Then Starting Once Downloaded
        const long Megabyte = 1_048_576;
        if (total > 0 && received >= total)
        {
            return "Starting…";
        }

        return total > 0
            ? $"{received / Megabyte} MB of {total / Megabyte} MB"
            : $"{received / Megabyte} MB";
    }
}
