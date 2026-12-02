using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

// Who Or Where A Settings Row Is Connected To, Opened From Here
public partial class AccountChip
{
    [Parameter]
    public required string Icon { get; set; }

    [Parameter]
    public required string Text { get; set; }

    // Null Shows The Chip Without A Click
    [Parameter]
    public string? Link { get; set; }

    [Parameter]
    public string Tip { get; set; } = "";
}
