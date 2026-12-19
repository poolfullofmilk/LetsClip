using LetsClip.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class PlayerVolume
{
    [Parameter]
    public bool Disabled { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    private (double Volume, bool Muted)? _applied;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var sound = (Controller.Settings.PlayerVolume, Controller.Settings.PlayerMuted);
        if (sound == _applied)
        {
            return;
        }

        _applied = sound;
        await JavaScript.CallAsync("letsClip.setVolume", sound.PlayerVolume, sound.PlayerMuted);
    }

    private void Toggle()
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                PlayerMuted = !settings.PlayerMuted,
            }
        );
    }

    private void Set(double level)
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                PlayerMuted = level <= 0,
                PlayerVolume = level > 0 ? level : settings.PlayerVolume,
            }
        );
    }
}
