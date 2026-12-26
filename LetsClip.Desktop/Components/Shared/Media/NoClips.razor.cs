using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class NoClips
{
    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    private string? RecordingText
    {
        get
        {
            if (Controller.ShowsError)
            {
                return null;
            }

            if (Controller.IsRecording)
            {
                var microphone = Controller.Settings.Microphone ? " and your microphone" : "";
                return Controller.Games.GameName is { } game
                    ? $"Recording {game}{microphone} in the background"
                    : $"Recording Monitor {MonitorNumber}{microphone} in the background";
            }

            var count = Controller.GameList().Count(game => !game.IsRemoved);
            return !Controller.Settings.GamesOnly ? null
                : !Controller.GamesScanned || count == 1
                    ? "Records in the background once a game or app starts"
                : count == 0 ? "Add a game or app to record it in the background"
                : $"Records in the background once one of your {count} games and apps starts";
        }
    }

    private int MonitorNumber =>
        Math.Max(1, Controller.Monitors.ToList().IndexOf(Controller.SelectedMonitor!) + 1);

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Shell.HotkeyChanged += Redraw;
    }

    protected override void OnDispose()
    {
        Shell.HotkeyChanged -= Redraw;
    }
}
