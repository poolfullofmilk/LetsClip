using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class CloudAccount
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private bool _signingIn;

    private async Task SignInAsync()
    {
        // LetsWatch's Own Sign In, In The Browser
        _signingIn = true;
        try
        {
            if (
                await CloudUpload.SignInAsync(Explorer.Open, CancellationToken.None)
                is not var (token, name)
            )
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
            Snackbar.Add("Signed in, clips up to 30s can go to the cloud", Severity.Success);
        }
        finally
        {
            _signingIn = false;
        }
    }

    private void SignOut()
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                CloudToken = null,
                CloudUser = null,
            }
        );
    }
}
