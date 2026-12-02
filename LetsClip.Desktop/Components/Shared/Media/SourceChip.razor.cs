using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class SourceChip
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    // Filled Dark Over A Thumbnail, Plain Beside A Title
    [Parameter]
    public bool OnPicture { get; set; }

    // Set, It Reads As A Link, Underlined
    [Parameter]
    public EventCallback OnClick { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    // A Monitor, An App Listed Under Apps, Else A Game
    private string Icon =>
        Clip.Game is not { } source ? Icons.Material.Rounded.Monitor
        : Controller.IsApp(source) ? Icons.Material.Rounded.Apps
        : Icons.Material.Rounded.SportsEsports;
}
