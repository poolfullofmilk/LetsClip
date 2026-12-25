using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class PageHead
{
    [Parameter, EditorRequired]
    public required string Name { get; set; }

    [Parameter]
    public bool HasBar { get; set; } = true;

    [Parameter]
    public bool CoversScreen { get; set; }

    [Parameter]
    public bool IsPublic { get; set; }
}
