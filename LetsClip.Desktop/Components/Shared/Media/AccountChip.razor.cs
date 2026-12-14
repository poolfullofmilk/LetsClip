using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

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

    // Only A Link Makes The Chip Clickable And Underlined
    private EventCallback<MouseEventArgs> OpenLink =>
        Link is { } link
            ? EventCallback.Factory.Create<MouseEventArgs>(this, () => Explorer.Open(link))
            : default;
}
