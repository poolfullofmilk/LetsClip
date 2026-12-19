using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public partial class Header
{
    [Parameter]
    public required string Title { get; set; }

    [Parameter]
    public RenderFragment? TitleContent { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public bool Fills { get; set; }
}
