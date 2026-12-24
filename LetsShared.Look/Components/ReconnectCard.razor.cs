using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class ReconnectCard
{
    [Parameter]
    public string? HealthAddress { get; set; }

    [Parameter]
    public string? Build { get; set; }

    [Parameter]
    public string RetryingText { get; set; } = "Reconnecting";

    [Parameter]
    public string UpdatingText { get; set; } = "Updating";

    [Parameter]
    public string LostText { get; set; } = "Connection Lost";

    [Parameter]
    public string UpdatedText { get; set; } = "New Version";

    [Parameter]
    public string ReloadText { get; set; } = "Reload";
}
