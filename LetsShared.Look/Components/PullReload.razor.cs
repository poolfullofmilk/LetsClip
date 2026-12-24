using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class PullReload
{
    [Parameter]
    public string? Never { get; set; }
}
