using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public partial class SettingRow
{
    [Parameter]
    public required string Title { get; set; }

    // What A Harder Setting Does, In One Short Line
    [Parameter]
    public string? Description { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // A Switch At The Row's End, Named By Its Title
    [Parameter]
    public bool? Switch { get; set; }

    [Parameter]
    public EventCallback<bool> SwitchChanged { get; set; }

    [Parameter]
    public bool SwitchDisabled { get; set; }
}
