using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class HomeScreen
{
    [Parameter, EditorRequired]
    public required string Name { get; set; }

    [Parameter]
    public bool HasBar { get; set; } = true;
}
