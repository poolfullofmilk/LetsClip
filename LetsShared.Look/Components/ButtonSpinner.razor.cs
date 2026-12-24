using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class ButtonSpinner
{
    [Parameter]
    public Size Size { get; set; } = Size.Medium;

    private string IconClass =>
        $"mud-button-icon-start mud-button-icon-size-{Size.ToString().ToLowerInvariant()}";
}
