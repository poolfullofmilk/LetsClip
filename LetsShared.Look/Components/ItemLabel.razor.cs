using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class ItemLabel
{
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public Color Color { get; set; } = Color.Default;

    [Parameter]
    public string? Detail { get; set; }

    [Parameter]
    public bool? Checked { get; set; }
}
