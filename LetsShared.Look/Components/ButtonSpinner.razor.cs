using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public partial class ButtonSpinner
{
    // The Button's Own Size, So It Takes The Icon's Place
    [Parameter]
    public Size Size { get; set; } = Size.Medium;

    private string IconClass =>
        $"mud-button-icon-start mud-button-icon-size-{Size.ToString().ToLowerInvariant()}";
}
