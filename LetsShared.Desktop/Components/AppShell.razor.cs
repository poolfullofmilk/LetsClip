using Microsoft.AspNetCore.Components;

namespace LetsShared.Desktop.Components;

public sealed partial class AppShell
{
    [Parameter]
    public required string Name { get; set; }

    [Parameter]
    public string Home { get; set; } = "";

    [Parameter]
    public required string HomeText { get; set; }

    [Parameter]
    public RenderFragment? BarStart { get; set; }

    [Parameter]
    public RenderFragment? BarCenter { get; set; }

    [Parameter]
    public RenderFragment? BarEnd { get; set; }

    [Parameter]
    public RenderFragment? Navigation { get; set; }

    [Parameter]
    public bool ShowsNavigation { get; set; } = true;

    [Parameter]
    public RenderFragment? ChildContent { get; set; }
}
