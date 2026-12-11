using Microsoft.AspNetCore.Components;

namespace LetsShared.Desktop.Components;

public partial class UpdatePanel
{
    [Parameter]
    public required string Name { get; set; }

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public required string ButtonText { get; set; }

    [Parameter]
    public required string Icon { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    [Parameter]
    public string? Class { get; set; }
}
