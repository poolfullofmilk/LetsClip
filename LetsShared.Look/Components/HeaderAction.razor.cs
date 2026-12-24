using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class HeaderAction
{
    [Parameter]
    public required string Icon { get; set; }

    [Parameter]
    public required string Label { get; set; }

    [Parameter]
    public string? Text { get; set; }

    [Parameter]
    public bool? Pressed { get; set; }

    [Parameter]
    public bool Current { get; set; }

    [Parameter]
    public Color Color { get; set; } = Color.Default;

    [Parameter]
    public Color IconColor { get; set; } = Color.Inherit;

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public bool Busy { get; set; }

    [Parameter]
    public bool Opens { get; set; }

    [Parameter]
    public string? Href { get; set; }

    [Parameter]
    public string? Target { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    private string? PressedText => Pressed?.ToString().ToLowerInvariant();

    private Task PressAsync()
    {
        return Busy && !Opens ? Task.CompletedTask : OnClick.InvokeAsync();
    }
}
