using System.Diagnostics;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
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

    protected override async Task OnInitializedAsync()
    {
        // Back On The Page While The Browser Signs In, It Shows Once Done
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

        // One Sign In At A Time, Pressed Again Its Page Opens Again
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
        Snackbar.Add("Connected, clips up to 30s can go to the cloud", Severity.Success);

        // The Clips Already There List At Once
        _ = Controller.SyncCloudAsync();
    }

    public static async Task<bool> DownloadAsync(ISnackbar snackbar, ClipInfo clip)
    {
        // Beside Its Details Again, Said Either Way
        if (clip.CloudLink is not { } link)
        {
            return false;
        }

        if (await CloudUpload.DownloadAsync(link, clip.Path, clip.WrittenUtc) is { } problem)
        {
            snackbar.Add(problem, Severity.Warning);
            return false;
        }

        snackbar.Add("Downloaded, the clip is on this PC again", Severity.Success);
        return true;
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
            !await YesNoDialog.ConfirmAsync(
                dialogs,
                "Remove From Cloud",
                clip.IsCloudOnly
                    ? "The clip is only in the cloud, so it is gone for good and shared links stop working"
                    : "Links already shared stop working, the clip stays on this PC"
            )
        )
        {
            return false;
        }

        if (await CloudUpload.RemoveAsync(token, link) is { } problem)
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
