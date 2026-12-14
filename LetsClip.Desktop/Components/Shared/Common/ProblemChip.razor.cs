using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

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

    // Off While A Click Would Open Nothing, Say While Keys Are Picked
    [Parameter]
    public bool Clickable { get; set; } = true;

    // Underlined And Pressed Only While A Click Opens The Fix
    private bool IsClickable => Clickable && OnClick.HasDelegate;
}
