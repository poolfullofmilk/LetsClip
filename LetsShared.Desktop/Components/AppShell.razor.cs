using Microsoft.AspNetCore.Components;

namespace LetsShared.Desktop.Components;

public partial class AppShell
{
    private SelfHealingBoundary? _errorBoundary;

    [Parameter]
    public required string Name { get; set; }

    // Where A Failed Page Goes Back To, And Its Button
    [Parameter]
    public string Home { get; set; } = "";

    [Parameter]
    public required string HomeText { get; set; }

    // The App Bar's Left After The Name, Centre And Right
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
