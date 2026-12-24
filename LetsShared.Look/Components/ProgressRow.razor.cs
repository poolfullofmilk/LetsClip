using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class ProgressRow
{
    [Parameter]
    public string? Text { get; set; }

    [Parameter]
    public string? Detail { get; set; }

    [Parameter]
    public double Value { get; set; }

    [Parameter]
    public bool Indeterminate { get; set; }
}
