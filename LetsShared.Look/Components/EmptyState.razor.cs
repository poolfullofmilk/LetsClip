using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public partial class EmptyState
{
    [Parameter]
    public string? Icon { get; set; }

    [Parameter]
    public Color Color { get; set; } = Color.Default;

    [Parameter]
    public string? Text { get; set; }

    // Actions Or Prompts Below The Text
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // A Panel On A Page, Flat Inside A Dialog
    [CascadingParameter]
    public IMudDialogInstance? Dialog { get; set; }

    private int Elevation => Dialog is null ? 4 : 0;
}
