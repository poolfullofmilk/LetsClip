using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public partial class ProblemChip
{
    [Parameter]
    public required string Text { get; set; }

    // Names The Fix A Click Opens
    [Parameter]
    public string? Tip { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    // Below In The App Bar, Above Everywhere Else
    [Parameter]
    public Placement Placement { get; set; } = Placement.Top;

    // Underlined Only While A Click Opens The Fix
    [Parameter]
    public bool Clickable { get; set; } = true;
}
