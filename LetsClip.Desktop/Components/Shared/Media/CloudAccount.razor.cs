using System.Collections.Concurrent;
using System.Diagnostics;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Common;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using LetsClip.Services.Storage;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class CloudAccount
{
    private static readonly TimeSpan s_doubleClick = TimeSpan.FromMilliseconds(600);

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    private long _disconnectedAt;

    private bool _asking;

    private static readonly Dictionary<string, Task<bool>> s_downloads =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    private static readonly ConcurrentDictionary<string, bool> s_downloading = new(
        StringComparer.OrdinalIgnoreCase
    );

    private static readonly ConcurrentDictionary<string, bool> s_removing = new(
        StringComparer.OrdinalIgnoreCase
    );

    public static event Action? DownloadsChanged;

    protected override async Task OnInitializedAsync()
    {
        if (CloudUpload.SignIn.Running is { } running)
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

        var again = CloudUpload.SignIn.Running is not null;
        var signIn = CloudUpload.SignIn.StartAsync();
        var signedIn = await signIn;
        if (again)
        {
            return;
        }

        if (signedIn is not var (token, name))
        {
            Snackbar.Add("Connecting did not finish this time", Severity.Warning);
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
        Snackbar.Add(
            $"Clips up to {Formatter.FormatDuration(Controller.Settings.CloudSeconds)} can be uploaded now",
            Severity.Success
        );

        _ = Controller.SyncCloudAsync();
    }

    public static bool IsDownloading(string path)
    {
        return s_downloading.ContainsKey(path);
    }

    public static bool IsRemoving(string path)
    {
        return s_removing.ContainsKey(path);
    }

    public static Task<bool> DownloadAsync(ISnackbar snackbar, ClipInfo clip, bool quiet = false)
    {
        if (File.Exists(clip.Path) && Clips.KeepHere(clip.Path))
        {
            return Task.FromResult(true);
        }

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
        if (clip.CloudLink is not { } link)
        {
            return false;
        }

        var path = clip.Path;
        Mark(s_downloading, path);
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
                snackbar.Add("The clip is on this PC again", Severity.Success);
            }

            return true;
        }
        finally
        {
            lock (s_downloads)
            {
                s_downloads.Remove(path);
            }

            s_downloading.TryRemove(path, out _);
            DownloadsChanged?.Invoke();
        }
    }

    private static void Mark(ConcurrentDictionary<string, bool> marks, string path)
    {
        marks[path] = true;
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

        if (
            !await ConfirmDialog.AskAsync(
                dialogs,
                "Remove From Cloud",
                clip.IsCloudOnly
                    ? "The only copy is gone for good and shared links stop working"
                    : "Shared links stop working but the clip stays on this PC",
                removes: true
            )
        )
        {
            return false;
        }

        string? problem;
        Mark(s_removing, clip.Path);
        try
        {
            problem = await CloudUpload.RemoveAsync(token, link);
        }
        finally
        {
            s_removing.TryRemove(clip.Path, out _);
            DownloadsChanged?.Invoke();
        }

        if (problem is not null)
        {
            snackbar.Add(problem, Severity.Warning);
            return false;
        }

        await Task.Run(() => ClipLibrary.LeaveCloud(clip.Path, link));
        snackbar.Add(
            clip.IsCloudOnly
                ? "Removed from the cloud"
                : "Removed from the cloud but kept on this PC",
            Severity.Success
        );
        return true;
    }

    public static bool IsSignedOut(UserSettings settings)
    {
        return settings is { CloudToken: null, CloudUser: not null };
    }

    private async Task DisconnectAsync()
    {
        _asking = true;
        try
        {
            if (await MayDisconnectAsync())
            {
                await LeaveAsync();
            }
        }
        finally
        {
            _asking = false;
        }
    }

    private async Task<bool> MayDisconnectAsync()
    {
        var listed = await Task.Run(() => Controller.Library.ListAsync(CancellationToken.None));
        var clips = listed
            .Where(clip =>
                clip.IsCloudOnly || (clip.CloudLink is not null && Clips.IsDeleting(clip.Path))
            )
            .ToList();
        var size = Formatter.FormatSize(clips.Sum(clip => clip.SizeBytes));
        return clips.Count == 0
            || await ConfirmDialog.AskAsync(
                DialogService,
                "Disconnect Cloud",
                clips.Count == 1
                    ? $"1 clip ({size}) stays only in the cloud until you connect again"
                    : $"{clips.Count} clips ({size}) stay only in the cloud until you connect again",
                removes: true,
                yesText: "Disconnect",
                noText: "Cancel"
            );
    }

    private async Task LeaveAsync()
    {
        foreach (
            var upload in Controller
                .Exports.Waiting.Append(Controller.Exports.Running)
                .Where(request => request?.Cloud is not null)
                .ToList()
        )
        {
            Controller.Exports.Cancel(upload!.SourcePath);
        }

        while (CloudUpload.IsDownloading || Controller.Exports.Running?.Cloud is not null)
        {
            await Task.Delay(100);
        }

        var before = await Controller.DisconnectCloudAsync();
        _disconnectedAt = Stopwatch.GetTimestamp();
        StreamCopies.Clear();
        Shell.ReportCloudLeft();
        Clips.ForgetList();
        Snackbar.AddUndo("Disconnected from the cloud where your clips stay", () =>
            Reconnect(before)
        );
    }

    private Task Reconnect(UserSettings before)
    {
        Controller.UpdateSettings(settings =>
            settings.CloudToken is not null
                ? settings
                : settings with
                {
                    CloudToken = before.CloudToken,
                    CloudUser = before.CloudUser,
                }
        );
        _ = Controller.SyncCloudAsync();
        return Task.CompletedTask;
    }
}
