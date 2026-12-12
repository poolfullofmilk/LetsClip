using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public partial class IconButton
{
    [Parameter]
    public required string Icon { get; set; }

    // The Tooltip And The Name Screen Readers Hear
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public Placement Placement { get; set; } = Placement.Top;

    [Parameter]
    public Color Color { get; set; } = Color.Default;

    // A Solid Circle, Only Over Pictures
    [Parameter]
    public bool Filled { get; set; }

    // Placed Or Shown On Hover By Its Card
    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    // A Colour No Palette Colour Covers
    [Parameter]
    public string? Style { get; set; }

    // A Spinner In The Icon's Place While Its Work Runs
    [Parameter]
    public bool Busy { get; set; }

    // A Link Instead Of A Press, Target Opens A Tab
    [Parameter]
    public string? Href { get; set; }

    [Parameter]
    public string? Target { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    private static readonly RenderFragment s_spinner = builder =>
    {
        builder.OpenComponent<MudProgressCircular>(0);
        builder.AddComponentParameter(1, nameof(MudProgressCircular.Indeterminate), true);
        builder.AddComponentParameter(2, nameof(MudProgressCircular.Class), "button-spinner");
        builder.CloseComponent();
    };

    private Task PressAsync()
    {
        // A Press While It Works Does Nothing
        return Busy ? Task.CompletedTask : OnClick.InvokeAsync();
    }
}
