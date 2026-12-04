using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class AccountChip
{
    [Parameter]
    public required string Icon { get; set; }

    // Who Or Where A Settings Row Is Connected To
    [Parameter]
    public required string Text { get; set; }

    // Null Shows The Chip Without A Click
    [Parameter]
    public string? Link { get; set; }

    [Parameter]
    public string Tip { get; set; } = "";
}
