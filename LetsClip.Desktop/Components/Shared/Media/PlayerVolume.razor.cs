using LetsClip.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class PlayerVolume
{
    [Parameter]
    public bool Disabled { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    protected override Task OnAfterRenderAsync(bool firstRender)
    {
        return firstRender ? ApplyAsync() : Task.CompletedTask;
    }

    private Task ApplyAsync()
    {
        return JavaScript.CallAsync(
            "letsClip.setVolume",
            Controller.Settings.PlayerVolume,
            Controller.Settings.PlayerMuted
        );
    }

    private Task ToggleAsync()
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                PlayerMuted = !settings.PlayerMuted,
            }
        );
        return ApplyAsync();
    }

    private Task SetAsync(double level)
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                PlayerMuted = level <= 0,
                PlayerVolume = level > 0 ? level : settings.PlayerVolume,
            }
        );
        return ApplyAsync();
    }
}
