using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class SourceIcon
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    [Parameter]
    public int Size { get; set; } = 20;

    [Parameter]
    public string? Class { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    private GameEntry? Game => Clip.Game is { } source ? Controller.GameNamed(source) : null;

    private string Fallback =>
        Clip.Game is null ? Icons.Material.Rounded.Monitor
        : Game is { IsGame: false } ? Icons.Material.Rounded.Apps
        : Icons.Material.Rounded.SportsEsports;
}
