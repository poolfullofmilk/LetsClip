using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class IconButton
{
    [Parameter]
    public required string Icon { get; set; }

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public bool? Pressed { get; set; }

    [Parameter]
    public Placement Placement { get; set; } = Placement.Top;

    [Parameter]
    public Color Color { get; set; } = Color.Default;

    [Parameter]
    public bool Filled { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public bool Busy { get; set; }

    [Parameter]
    public string? Href { get; set; }

    [Parameter]
    public string? Target { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    private string? PressedText => Pressed?.ToString().ToLowerInvariant();

    private Task PressAsync()
    {
        return Busy ? Task.CompletedTask : OnClick.InvokeAsync();
    }
}
