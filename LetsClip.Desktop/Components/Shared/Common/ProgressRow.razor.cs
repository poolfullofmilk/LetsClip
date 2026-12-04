using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Common;

public partial class ProgressRow
{
    [Parameter]
    public string? Text { get; set; }

    [Parameter]
    public string? Detail { get; set; }

    // Percent Done
    [Parameter]
    public double Value { get; set; }

    [Parameter]
    public bool Indeterminate { get; set; }
}
