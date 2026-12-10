using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public partial class Header
{
    [Parameter]
    public required string Title { get; set; }

    [Parameter]
    public RenderFragment? Detail { get; set; }

    [Parameter]
    public RenderFragment? TitleContent { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // Content Taking All The Room Left, Never Scrolled
    [Parameter]
    public bool Fills { get; set; }
}
