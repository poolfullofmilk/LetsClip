using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;

namespace LetsShared.Desktop.Components;

public sealed partial class UpdatePanel
{
    private bool _checking;

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public EventCallback<ReleaseInfo> UpdateFound { get; set; }

    private async Task UpdateAsync()
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        var latest = await Updater.CheckAsync();

        _checking = false;
        StateHasChanged();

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
