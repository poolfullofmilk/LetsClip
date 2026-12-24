using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class Header
{
    [Parameter]
    public required string Title { get; set; }

    [Parameter]
    public RenderFragment? TitleContent { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }
}
