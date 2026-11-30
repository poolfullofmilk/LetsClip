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
    public required NavigationManager Navigation { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private ExportRunner Exports => Controller.Exports;

    // The Cut Has No Percent, Waiting Exports Follow
    private string Text =>
        (
            Exports.Progress.Phase == ExportRunner.CutPhase ? ExportRunner.CutPhase
            : Exports.Running?.Send is not null ? $"Uploading {Exports.Progress.Fraction * 100:0}%"
            : $"Exporting {Exports.Progress.Fraction * 100:0}%"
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

        if (outcome.File is not { } file)
        {
            Snackbar.Add(
                outcome.Request.Send is null
                    ? "Export cancelled, nothing was kept"
                    : "Upload cancelled, nothing was uploaded",
                Severity.Info
            );
            return;
        }

        // Copy For Discord Ends On The Clipboard, Any Page
        if (outcome.Request.CopyWhenDone)
        {
            DesktopShell.CopyFile(file, Snackbar);
            return;
        }

        // Its Own Editor Shows The Export, Elsewhere A Snackbar Does
        if (IsShowing(outcome.Request.SourcePath))
        {
            return;
        }

        Snackbar.Add(
            outcome.SavedCut ? "Exported and saved the cut" : "Exported",
            Severity.Success,
            options =>
            {
                // A Button Alone Would Keep It Open Until Pressed
                options.RequireInteraction = false;
                options.Action = "Copy File";
                options.OnClick = _ =>
                {
                    DesktopShell.CopyFile(file, Snackbar);
                    return Task.CompletedTask;
                };
            }
        );
    }

    private bool IsShowing(string path)
    {
        // Compared Unescaped, Brackets In A Name Escape Either Way
        return string.Equals(
            Uri.UnescapeDataString(Navigation.ToBaseRelativePath(Navigation.Uri)),
            Uri.UnescapeDataString(Clips.EditorOf(path)),
            StringComparison.OrdinalIgnoreCase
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
