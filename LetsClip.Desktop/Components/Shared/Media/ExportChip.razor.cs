using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ExportChip : IDisposable
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private ExportRunner Exports => Controller.Exports;

    // A Cut Or Crop Shows No Percent, Waiting Exports Follow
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
        var request = outcome.Request;
        var sending = request.Send is not null || request.Cloud is not null;
        if (outcome.Problem is { } problem && (outcome.File is null || sending))
        {
            Snackbar.Add(problem, Severity.Warning);
            Shell.Announce(sending ? "Upload Failed" : "Copy Failed", problem, true);
            return;
        }

        // Uploaded, Whichever Page Shows
        if (outcome.SentLimit is not null)
        {
            Snackbar.Add("Uploaded to Discord", Severity.Success);
            Shell.Announce(
                "Uploaded to Discord",
                Path.GetFileNameWithoutExtension(request.SourcePath),
                false
            );
            return;
        }

        // Moved To The Cloud, Link Copied, The Editor Follows
        if (outcome.Link is { } moved)
        {
            var copied = DesktopShell.TryCopy(moved);
            Clips.DeleteLater(
                request.SourcePath,
                Snackbar,
                copied
                    ? "Uploaded to the cloud and removed here, link copied"
                    : "Uploaded to the cloud and removed here, Copy Cloud Link shares it"
            );
            Shell.Announce(
                "Uploaded to Cloud",
                copied ? "Removed here, link copied" : "Removed here, Copy Cloud Link shares it",
                false
            );
            return;
        }

        if (outcome.File is not { } file)
        {
            Snackbar.Add(sending ? "Upload cancelled" : "Copy cancelled", Severity.Info);
            return;
        }

        // Copies Land On The Clipboard, Failed Cuts Say So
        var said = DesktopShell.CopyFile(file, Snackbar);
        if (outcome.Problem is { } cutProblem)
        {
            Snackbar.Add(cutProblem, Severity.Warning);
        }

        Shell.Announce(
            "Copy Ready",
            outcome.Problem ?? said,
            outcome.Problem is not null || said != DesktopShell.FileCopied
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
