using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class Tooltip
{
    [Parameter]
    public string? Text { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public Placement Placement { get; set; } = Placement.Top;

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public string RootClass { get; set; } = "d-flex";

    [Parameter]
    public RenderFragment? Content { get; set; }

    [Parameter]
    public EventCallback<bool> VisibleChanged { get; set; }
}
