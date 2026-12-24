using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class FormPopover
{
    private const int PageLayer = 5;

    private static readonly ZIndex s_layers = new();

    [CascadingParameter]
    public IMudDialogInstance? Dialog { get; set; }

    private int OverlayLayer => Dialog is null ? PageLayer : s_layers.Dialog + 2;

    [Parameter]
    public bool Open { get; set; }

    [Parameter]
    public bool Centered { get; set; }

    [Parameter]
    public EventCallback Closed { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public RenderFragment? Footer { get; set; }
}
