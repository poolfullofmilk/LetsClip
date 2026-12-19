using Microsoft.AspNetCore.Components;

namespace LetsShared.Desktop.Components;

public partial class ServerOffline
{
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public required string ButtonText { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }
}
