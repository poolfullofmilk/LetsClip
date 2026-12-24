using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class FilterRow
{
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public int? Count { get; set; }

    [Parameter]
    public bool Value { get; set; }

    [Parameter]
    public EventCallback<bool> ValueChanged { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }
}
