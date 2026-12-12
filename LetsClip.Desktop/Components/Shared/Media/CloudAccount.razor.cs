using System.Collections.Concurrent;
using System.Diagnostics;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsShared.Desktop.Interop;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class CloudAccount
{
    // Disconnect Double Clicked Lands Its Second Click On Connect
    private static readonly TimeSpan s_doubleClick = TimeSpan.FromMilliseconds(600);

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private long _disconnectedAt;

    // Clips Coming Back From The Cloud, How Far Each Is
    private static readonly Dictionary<string, Task<bool>> s_downloads =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly ConcurrentDictionary<string, bool> s_received = new(
        StringComparer.OrdinalIgnoreCase
    );

    public static event Action? DownloadsChanged;

    protected override async Task OnInitializedAsync()
    {
        // Back While The Browser Signs In, Shown Once Done
        if (CloudUpload.SigningIn is { } running)
        {
            await running;
        }
    }

    private async Task ConnectAsync()
    {
        if (Stopwatch.GetElapsedTime(_disconnectedAt) < s_doubleClick)
        {
            return;
        }

        // One Sign In At A Time, Pressed Again It Reopens
        if (CloudUpload.SigningIn is { } running)
        {
            CloudUpload.OpenSignInAgain(Explorer.Open);
            await running;
            return;
        }

        // Microsoft's Own Sign In, In The Browser
        var signIn = CloudUpload.SignInAsync(Explorer.Open);
        StateHasChanged();
        if (await signIn is not var (token, name))
        {
            Snackbar.Add("Signing in did not finish, try again", Severity.Warning);
            return;
        }

        Controller.UpdateSettings(settings =>
            settings with
            {
                CloudToken = token,
                CloudUser = name,
                CloudOffered = true,
            }
        );
        Snackbar.Add("Connected, clips up to 30s can be uploaded", Severity.Success);

        // The Clips Already There List At Once
        _ = Controller.SyncCloudAsync();
    }

    public static bool IsDownloading(string path)
    {
        return s_received.ContainsKey(path);
    }

    public static Task<bool> DownloadAsync(ISnackbar snackbar, ClipInfo clip, bool quiet = false)
    {
        // Still Here While Its Undo Shows, Kept Rather Than Fetched
        if (File.Exists(clip.Path) && Clips.KeepHere(clip.Path))
        {
            return Task.FromResult(true);
        }

        // One Download A Clip, A Second Ask Joins It
        lock (s_downloads)
        {
            if (!s_downloads.TryGetValue(clip.Path, out var running))
            {
                running = FetchAsync(snackbar, clip, quiet);
                if (!running.IsCompleted)
                {
                    s_downloads[clip.Path] = running;
                }
            }

            return running;
        }
    }

    private static async Task<bool> FetchAsync(ISnackbar snackbar, ClipInfo clip, bool quiet)
    {
        // Beside Its Details Again, A Save Fetches Without A Word
        if (clip.CloudLink is not { } link)
        {
            return false;
        }

        var path = clip.Path;
        Receive(path);
        try
        {
            var problem = await Task.Run(() =>
                CloudUpload.DownloadAsync(link, path, clip.WrittenUtc)
            );
            if (problem is not null)
            {
                snackbar.Add(problem, Severity.Warning);
                return false;
            }

            if (!quiet)
            {
                snackbar.Add("Downloaded, the clip is on this PC again", Severity.Success);
            }

            return true;
        }
        finally
        {
            lock (s_downloads)
            {
                s_downloads.Remove(path);
            }

            s_received.TryRemove(path, out _);
            DownloadsChanged?.Invoke();
        }
    }

    private static void Receive(string path)
    {
        s_received[path] = true;
        DownloadsChanged?.Invoke();
    }

    public static async Task<bool> RemoveClipAsync(
        IDialogService dialogs,
        ISnackbar snackbar,
        CaptureController controller,
        ClipInfo clip
    )
    {
        if (clip.CloudLink is not { } link)
        {
            return false;
        }

        if (controller.Settings.CloudToken is not { } token)
        {
            snackbar.Add("Sign in to the cloud in Settings first", Severity.Warning);
            return false;
        }

        // Asked First, Shared Links Stop Working, A Clip Here Stays
        if (
            !await ConfirmDialog.AskAsync(
                dialogs,
                "Remove From Cloud",
                clip.IsCloudOnly
                    ? "The clip is only in the cloud, so it is gone for good and shared links stop working"
                    : "Links already shared stop working, the clip stays on this PC",
                removes: true
            )
        )
        {
            return false;
        }

        // Its Card And The Editor Show It Working Meanwhile
        string? problem;
        Receive(clip.Path);
        try
        {
            problem = await CloudUpload.RemoveAsync(token, link);
        }
        finally
        {
            s_received.TryRemove(clip.Path, out _);
            DownloadsChanged?.Invoke();
        }

        if (problem is not null)
        {
            snackbar.Add(problem, Severity.Warning);
            return false;
        }

        if (clip.IsCloudOnly)
        {
            ClipLibrary.Forget(clip.Path);
            snackbar.Add("Removed from the cloud", Severity.Success);
            return true;
        }

        ClipLibrary.UpdateMetadata(clip.Path, metadata => metadata with { CloudLink = null });
        snackbar.Add("Removed from the cloud, the clip stays here", Severity.Success);
        return true;
    }

    private void Disconnect()
    {
        _disconnectedAt = Stopwatch.GetTimestamp();
        Controller.UpdateSettings(settings =>
            settings with
            {
                CloudToken = null,
                CloudUser = null,
            }
        );
    }
}
