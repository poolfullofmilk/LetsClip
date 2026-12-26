using LetsClip.Data.ViewModels;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class SourceChip
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    [Parameter]
    public bool OnPicture { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }
}
