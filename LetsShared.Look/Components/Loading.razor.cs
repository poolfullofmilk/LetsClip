using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class Loading
{
    [Parameter]
    public string? Class { get; set; }
}
