using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ExportChip : IDisposable
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private ExportRunner Exports => Controller.Exports;

    // A Cut Or Crop Shows No Percent Here, Waiting Exports Follow
    private string Text =>
        (
            Exports.Progress.Phase is ExportRunner.CutPhase or ExportRunner.CropPhase
                ? Exports.Progress.Phase
            : Exports.LeftText is { } left
                ? $"{Exports.Progress.Phase} {Exports.Progress.Fraction * 100:0}% · {left}"
            : $"{Exports.Progress.Phase} {Exports.Progress.Fraction * 100:0}%"
        ) + (Exports.Waiting.Count > 0 ? $", {Exports.Waiting.Count} Waiting" : "");

    protected override void OnInitialized()
    {
        Exports.Changed += OnChanged;
        Exports.Progressed += OnChanged;
        Exports.Finished += OnFinished;
    }

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnFinished(ExportOutcome outcome)
    {
        _ = InvokeAsync(() => Announce(outcome));
    }

    private void Announce(ExportOutcome outcome)
    {
        if (outcome.Problem is { } problem)
        {
            Snackbar.Add(problem, Severity.Warning);
            return;
        }

        // Uploaded, Whichever Page Shows
        if (outcome.SentLimit is not null)
        {
            Snackbar.Add("Uploaded to Discord", Severity.Success);
            return;
        }

        // Its Link On The Clipboard, Any Page
        if (outcome.Link is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
            return;
        }

        if (outcome.File is not { } file)
        {
            Snackbar.Add(
                outcome.Request.Send is null && outcome.Request.Cloud is null
                    ? "Export cancelled"
                    : "Upload cancelled",
                Severity.Info
            );
            return;
        }

        // Every Export Ends On The Clipboard, Any Page
        DesktopShell.CopyFile(
            file,
            Snackbar,
            outcome.Request.Limit is null
                ? "Copied, paste it anywhere with Ctrl+V"
                : "Fitted for Discord and copied, paste it anywhere"
        );
    }

    private void Show()
    {
        if (Exports.Running is { } running)
        {
            Navigation.NavigateTo(Clips.EditorOf(running.SourcePath));
        }
    }

    public void Dispose()
    {
        Exports.Changed -= OnChanged;
        Exports.Progressed -= OnChanged;
        Exports.Finished -= OnFinished;
        GC.SuppressFinalize(this);
    }
}
