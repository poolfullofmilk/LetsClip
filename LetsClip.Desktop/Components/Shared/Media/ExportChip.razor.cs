using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ExportChip : IDisposable
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private ExportRunner Exports => Controller.Exports;

    private string Text =>
        $"{Exports.Progress.Phase} {Exports.Progress.Fraction * 100:0}%"
        + (Exports.LeftText is { } left ? $" · {left}" : "")
        + (Exports.Waiting.Count > 0 ? $", {Exports.Waiting.Count} Waiting" : "");

    protected override void OnInitialized()
    {
        Exports.Changed += OnChanged;
        Exports.Progressed += OnChanged;
        Exports.Finished += OnFinished;
        NavigationManager.LocationChanged += OnLocationChanged;
    }

    private bool IsOpen(string path)
    {
        return Uri.UnescapeDataString(NavigationManager.ToBaseRelativePath(NavigationManager.Uri))
            == $"{Clips.Route}/{Path.GetFileName(path)}";
    }

    private void OnChanged()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    private void OnLocationChanged(object? sender, LocationChangedEventArgs location)
    {
        OnChanged();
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

        if (outcome.Link is { } moved)
        {
            var then = DesktopShell.TryCopy(moved) ? " and its link is copied" : "";
            var done = outcome.LinkSent ? "Sent to Discord" : "Uploaded to the cloud";
            Snackbar.Add($"{done}{then}", Severity.Success);
            Clips.DeleteNow(request.SourcePath, Snackbar);
            if (outcome.Problem is { } unsent)
            {
                Snackbar.Add(unsent, Severity.Warning);
                Shell.Announce("Not Sent to Discord", unsent, true);
                return;
            }

            Shell.Announce(
                outcome.LinkSent ? "Sent to Discord" : "Uploaded to Cloud",
                $"Removed from this PC{then}",
                false
            );
            return;
        }

        if (outcome.File is { } file)
        {
            var said = DesktopShell.CopyFile(file, Snackbar);
            Shell.Announce("Copy Ready", said, said != DesktopShell.FileCopied);
        }
    }

    private void Show()
    {
        if (Exports.Running is { } running)
        {
            NavigationManager.NavigateTo(Clips.EditorOf(running.SourcePath));
        }
    }

    public void Dispose()
    {
        Exports.Changed -= OnChanged;
        Exports.Progressed -= OnChanged;
        Exports.Finished -= OnFinished;
        NavigationManager.LocationChanged -= OnLocationChanged;
        GC.SuppressFinalize(this);
    }
}
