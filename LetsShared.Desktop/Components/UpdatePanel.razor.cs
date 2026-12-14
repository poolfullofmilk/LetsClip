using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;

namespace LetsShared.Desktop.Components;

public partial class UpdatePanel
{
    private bool _checking;

    [Parameter]
    public required string Text { get; set; }

    // A Newer Release For The App To Offer
    [Parameter]
    public EventCallback<ReleaseInfo> UpdateFound { get; set; }

    private async Task UpdateAsync()
    {
        // A Press While It Checks Does Nothing
        if (_checking)
        {
            return;
        }

        _checking = true;
        var latest = await Updater.CheckAsync();

        // The Spinner Stops Before An Offer Opens
        _checking = false;
        StateHasChanged();

        // A Newer Release Opens The Dialog, Otherwise The Release Page
        if (latest is not null && latest.Version > Updater.App.Version)
        {
            await UpdateFound.InvokeAsync(latest);
        }
        else
        {
            Explorer.Open(Updater.App.ReleasePage);
        }
    }
}
