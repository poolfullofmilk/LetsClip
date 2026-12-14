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

    // How Far And How Long, Waiting Exports Follow
    private string Text =>
        (
            Exports.LeftText is { } left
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
        var unsaid = outcome.Link is null && (outcome.File is null || sending);
        if (outcome.Problem is { } problem && unsaid)
        {
            // Said As What Did Not Happen, Like Clip Not Saved
            Snackbar.Add(problem, Severity.Warning);
            Shell.Announce(
                request.Cloud is not null ? "Not Uploaded to Cloud"
                    : request.Send is not null ? "Not Sent to Discord"
                    : "Copy Not Made",
                problem,
                true
            );
            return;
        }

        // Uploaded, Whichever Page Shows, Named Like Its Card
        if (outcome.SentLimit is not null)
        {
            Snackbar.Add("Sent to Discord", Severity.Success);
            Shell.Announce(
                "Sent to Discord",
                ClipLibrary.TitleOf(request.SourcePath, ClipLibrary.DetailsOf(request.SourcePath)),
                false
            );
            return;
        }

        // Moved To The Cloud, Link Copied, The Editor Follows
        if (outcome.Link is { } moved)
        {
            var then = DesktopShell.TryCopy(moved) ? "link copied" : "Copy Link shares it";
            var done = outcome.LinkSent ? "Sent to Discord" : "Uploaded to the cloud";
            Clips.DeleteLater(request.SourcePath, Snackbar, $"{done} and removed here, {then}");
            if (outcome.Problem is { } unsent)
            {
                // The Cloud Has It, Only Discord Did Not Answer
                Snackbar.Add(unsent, Severity.Warning);
                Shell.Announce("Not Sent to Discord", unsent, true);
                return;
            }

            Shell.Announce(
                outcome.LinkSent ? "Sent to Discord" : "Uploaded to Cloud",
                $"Removed here, {then}",
                false
            );
            return;
        }

        if (outcome.File is not { } file)
        {
            Snackbar.Add(
                request.Cloud is not null ? "Upload cancelled"
                    : request.Send is not null ? "Sending cancelled"
                    : "Copy cancelled",
                Severity.Info
            );
            return;
        }

        // Copies Land On The Clipboard
        var said = DesktopShell.CopyFile(file, Snackbar);
        Shell.Announce("Copy Ready", said, said != DesktopShell.FileCopied);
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
