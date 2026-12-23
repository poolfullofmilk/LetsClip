using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class CaptureSettings
{
    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private bool MonitorDisabled => Controller.Settings.GamesOnly || Controller.Monitors.Count < 2;

    private (int Seconds, int Lines, int Rate) Current =>
        (Controller.Settings.ReplaySeconds, Controller.Resolution, Controller.FrameRate);

    private static string MonitorLabel(MonitorInfo? monitor)
    {
        return monitor?.FriendlyName ?? "";
    }

    private string? MonitorDetail(MonitorInfo? monitor)
    {
        return Controller.Settings.GamesOnly ? "Not Used"
            : monitor is null ? null
            : $"{Formatter.FormatResolution(monitor.Width, monitor.Height)} · {monitor.RefreshRate} Hz";
    }

    private void OutlineMonitors(bool isOpen)
    {
        if (isOpen)
        {
            Shell.ShowMonitors(Controller.Monitors, Controller.SelectedMonitor);
        }
        else
        {
            Shell.HideMonitors();
        }
    }

    private void SelectMonitor(MonitorInfo monitor)
    {
        Shell.FlashMonitor(monitor);
        Controller.UpdateSettings(settings =>
            settings with
            {
                MonitorDevicePath = monitor.DevicePath,
            }
        );
    }

    private void SetReplay(int seconds)
    {
        WarnOnRaise(Controller, Snackbar, Current, Current with { Seconds = seconds });
        Controller.UpdateSettings(settings => settings with { ReplaySeconds = seconds });
    }

    private void SetResolution(int lines)
    {
        WarnOnRaise(Controller, Snackbar, Current, Current with { Lines = lines });
        Controller.UpdateSettings(settings => settings with { Resolution = lines });
    }

    private void SetFrameRate(int rate)
    {
        WarnOnRaise(Controller, Snackbar, Current, Current with { Rate = rate });
        Controller.UpdateSettings(settings => settings with { FrameRate = rate });
    }

    public static void WarnOnRaise(
        CaptureController controller,
        ISnackbar snackbar,
        (int Seconds, int Lines, int Rate) from,
        (int Seconds, int Lines, int Rate) to
    )
    {
        if (to.Seconds > from.Seconds && to.Seconds > 120)
        {
            var game = new GameCapture("", to.Rate, to.Lines);
            var held =
                controller.ReplayBytes(to.Seconds, game) > SegmentMemory.Budget
                    ? $" with {Formatter.FormatSize(SegmentMemory.Budget)} in memory and the rest on disk"
                    : " in memory";
            snackbar.Add(
                $"A {Formatter.FormatDuration(to.Seconds)} replay holds about {controller.ReplaySizeText(to.Seconds, game)}{held}",
                Severity.Warning
            );
        }

        var lines = controller.RecommendedResolution;
        if (to.Lines > from.Lines && to.Lines > lines)
        {
            WarnOnCost(
                controller,
                snackbar,
                $"Above {Formatter.FormatLines(lines)} looks a little sharper but costs more CPU and disk"
            );
        }

        var rate = controller.RecommendedFrameRate;
        if (to.Rate > from.Rate && to.Rate > rate)
        {
            WarnOnCost(
                controller,
                snackbar,
                $"Above {Formatter.FormatFrameRate(rate)} costs two to four times the CPU"
            );
        }
    }

    private static void WarnOnCost(CaptureController controller, ISnackbar snackbar, string cost)
    {
        snackbar.Add(
            controller.HasHardwareEncoder
                ? cost
                : "Without a graphics card encoder this records on the CPU and can slow games down",
            Severity.Warning
        );
    }

    protected override void OnDispose()
    {
        Shell.HideMonitors();
    }
}
