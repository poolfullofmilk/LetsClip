using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

public partial class VolumeButton
{
    private const double Step = 0.1;

    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    [Parameter]
    public double Value { get; set; }

    [Parameter]
    public EventCallback<double> ValueChanged { get; set; }

    [Parameter]
    public string? OnIcon { get; set; }

    [Parameter]
    public string? OffIcon { get; set; }

    [Parameter]
    public bool Slides { get; set; } = true;

    [Parameter]
    public double Max { get; set; } = 1;

    private string Icon =>
        Value <= 0
            ? OffIcon ?? Icons.Material.Rounded.VolumeOff
            : OnIcon
                ?? (
                    Value < 0.5
                        ? Icons.Material.Rounded.VolumeDown
                        : Icons.Material.Rounded.VolumeUp
                );

    private string LevelText => Value <= 0 ? "Muted" : $"{Value * 100:0}%";

    private double _from;

    private async Task SlideAsync(double value)
    {
        if (value > 0 || Value <= 0)
        {
            await ValueChanged.InvokeAsync(Math.Round(value, 1));
            return;
        }

        await Task.WhenAll(ValueChanged.InvokeAsync(Math.Max(_from, Value)), OnClick.InvokeAsync());
    }
}
