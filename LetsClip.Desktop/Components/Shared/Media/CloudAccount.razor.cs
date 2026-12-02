using System.Diagnostics;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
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
            }
        );
        Snackbar.Add("Connected, clips up to 30s can go to the cloud", Severity.Success);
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
