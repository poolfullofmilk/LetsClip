using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public partial class FilterButton
{
    private bool _open;

    // The Tooltip And The Name Screen Readers Hear
    [Parameter]
    public required string Text { get; set; }

    // How Much The Filter Narrows, Zero When It Shows All
    [Parameter]
    public int Count { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    // Before It Opens, So A Draft Can Start
    [Parameter]
    public EventCallback Opening { get; set; }

    [Parameter]
    public EventCallback Reset { get; set; }

    [Parameter]
    public string ResetText { get; set; } = "Reset";

    // Its Checkbox Rows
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
