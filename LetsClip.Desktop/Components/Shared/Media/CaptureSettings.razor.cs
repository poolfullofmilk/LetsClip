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

    // Games Pick Their Monitor, A Lone Monitor Offers No Choice
    private bool MonitorDisabled => Controller.Settings.GamesOnly || Controller.Monitors.Count < 2;

    // What Records Now, Each Setting Applied To The Monitor
    private (int Seconds, int Lines, int Rate) Current =>
        (Controller.Settings.ReplaySeconds, Controller.Resolution, Controller.FrameRate);

    private static string MonitorLabel(MonitorInfo? monitor)
    {
        return monitor?.FriendlyName ?? "";
    }

    private string? MonitorDetail(MonitorInfo? monitor)
    {
        // Its Item's Detail, Or Why Nothing Uses It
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

    // Raised Past The Recommended Pick, For All Or For One Game
    public static void WarnOnRaise(
        CaptureController controller,
        ISnackbar snackbar,
        (int Seconds, int Lines, int Rate) from,
        (int Seconds, int Lines, int Rate) to
    )
    {
        if (to.Seconds > from.Seconds && to.Seconds > 120)
        {
            // Memory, Then Disk Past The Budget, Grow With The Length
            var bytes = controller.ReplayBytes(to.Seconds);
            var held =
                bytes > SegmentMemory.Budget
                    ? $"{Formatter.FormatSize(SegmentMemory.Budget)} of it in memory and the rest on disk"
                    : "all of it in memory";
            snackbar.Add(
                $"A {Formatter.FormatDuration(to.Seconds)} replay holds about {Formatter.FormatSize(bytes)} while recording, {held}, and each clip is about as big",
                Severity.Warning
            );
        }

        var lines = controller.RecommendedResolution;
        if (to.Lines > from.Lines && to.Lines > lines)
        {
            WarnOnCost(
                controller,
                snackbar,
                $"Above {Formatter.FormatLines(lines)} looks a little sharper, costs more CPU and disk, and a clip fitted for Discord is 1080p anyway"
            );
        }

        var rate = controller.RecommendedFrameRate;
        if (to.Rate > from.Rate && to.Rate > rate)
        {
            WarnOnCost(
                controller,
                snackbar,
                $"Above {Formatter.FormatFrameRate(rate)} costs two to four times the CPU, and a clip fitted for Discord is 60 FPS anyway"
            );
        }
    }

    private static void WarnOnCost(CaptureController controller, ISnackbar snackbar, string cost)
    {
        // Without A Card Encoder The CPU Pays, Which Matters Most
        snackbar.Add(
            controller.HasHardwareEncoder
                ? cost
                : "Without a graphics card encoder this records on the CPU and can slow games down",
            Severity.Warning
        );
    }

    public override void Dispose()
    {
        Shell.HideMonitors();
        base.Dispose();
    }
}
