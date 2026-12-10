using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public partial class Panel
{
    [Parameter]
    public required string Title { get; set; }

    // A Count Greyed Beside The Title
    [Parameter]
    public string? Count { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }
}
