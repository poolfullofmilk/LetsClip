using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

public partial class VolumeButton
{
    // Volume Moves In Tenths Everywhere
    private const double Step = 0.1;

    // The Button's Tooltip, Hovering It Raises The Slider
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    // Zero Reads As Muted
    [Parameter]
    public double Value { get; set; }

    [Parameter]
    public EventCallback<double> ValueChanged { get; set; }

    // Microphone Or Voice Chat Show Themselves, Never A Speaker
    [Parameter]
    public string? OnIcon { get; set; }

    [Parameter]
    public string? OffIcon { get; set; }

    // Without It The Button Only Mutes, No Slider Rises
    [Parameter]
    public bool Slides { get; set; } = true;

    // A Recorded Level May Reach Twice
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

    private async Task SlideAsync(double value)
    {
        // Every Caller Gets Whole Tenths
        await ValueChanged.InvokeAsync(Math.Round(value, 1));
    }
}
