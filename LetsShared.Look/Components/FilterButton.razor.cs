using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class FilterButton
{
    private bool _open;

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public int Count { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback Opening { get; set; }

    [Parameter]
    public EventCallback Reset { get; set; }

    [Parameter]
    public string ResetText { get; set; } = "Reset";

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    private async Task OpenAsync()
    {
        await Opening.InvokeAsync();
        _open = true;
    }

    private void Close()
    {
        _open = false;
    }
}
