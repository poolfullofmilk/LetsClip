using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class GameSettingsButton
{
    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Parameter]
    public required AddedGame Game { get; set; }

    private bool _open;

    private GameCapture Saved => Controller.GameSettingsOf(Game.Key) ?? new GameCapture(Game.Key);

    private string Summary =>
        string.Join(
            ", ",
            new[]
            {
                Saved.Seconds is { } seconds ? Formatter.FormatDuration(seconds) : null,
                Saved.Resolution is { } lines ? Formatter.FormatLines(lines) : null,
                Saved.FrameRate is { } rate ? Formatter.FormatFrameRate(rate) : null,
            }.OfType<string>()
        );

    private (int Seconds, int Lines, int Rate) Applied(GameCapture game)
    {
        return (
            game.Seconds ?? Controller.Settings.ReplaySeconds,
            game.Resolution ?? Controller.Resolution,
            game.FrameRate ?? Controller.FrameRate
        );
    }

    private void Save(GameCapture game)
    {
        CaptureSettings.WarnOnRaise(Controller, Snackbar, Applied(Saved), Applied(game));
        Controller.SetGameSettings(game);
    }
}
