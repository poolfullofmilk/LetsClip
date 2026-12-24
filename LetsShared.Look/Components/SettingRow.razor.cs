using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class SettingRow
{
    [Parameter]
    public required string Title { get; set; }

    [Parameter]
    public string? Description { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public bool? Switch { get; set; }

    [Parameter]
    public EventCallback<bool> SwitchChanged { get; set; }

    [Parameter]
    public bool SwitchDisabled { get; set; }
}
