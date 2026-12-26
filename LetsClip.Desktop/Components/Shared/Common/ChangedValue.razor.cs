using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Common;

public sealed partial class ChangedValue
{
    [Parameter]
    public required string Value { get; set; }

    [Parameter]
    public required string Was { get; set; }

    [Parameter]
    public string? Prefix { get; set; }

    private bool IsChanged => Was != Value;
}
