using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

public sealed partial class ProblemChip
{
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public string? Tip { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    [Parameter]
    public Placement Placement { get; set; } = Placement.Top;

    [Parameter]
    public bool Clickable { get; set; } = true;

    private bool IsClickable => Clickable && OnClick.HasDelegate;
}
