using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class DialogTitle
{
    [Parameter]
    public required IMudDialogInstance Dialog { get; set; }

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public bool Closable { get; set; } = true;

    [Parameter]
    public string CloseText { get; set; } = "Close";
}
