using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public partial class FilterRow
{
    [Parameter]
    public required string Text { get; set; }

    // Greyed On The Right, Such As How Many Clips
    [Parameter]
    public int? Count { get; set; }

    [Parameter]
    public bool Value { get; set; }

    [Parameter]
    public EventCallback<bool> ValueChanged { get; set; }

    [Parameter]
    public bool Disabled { get; set; }
}
