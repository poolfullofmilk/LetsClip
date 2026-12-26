using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class AccountChip
{
    [Parameter]
    public required string Icon { get; set; }

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public string? Link { get; set; }

    [Parameter]
    public required string Tip { get; set; }

    private EventCallback<MouseEventArgs> OpenLink =>
        Link is { } link
            ? EventCallback.Factory.Create<MouseEventArgs>(this, () => Explorer.Open(link))
            : default;
}
