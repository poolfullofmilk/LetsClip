using LetsClip.Data.Helpers;
using LetsClip.Desktop.Interop;
using MudBlazor.Utilities;
using Drawing = System.Drawing;

namespace LetsClip.Desktop;

public sealed partial class Tray
{
    private void ShowMenu()
    {
        var picked = TrayMenu.Show(_shell.Messages.Handle, $"Open {AppInfo.DisplayName}", "Exit");
        if (picked == 0)
        {
            _window.ShowFromTray();
        }
        else if (picked == 1)
        {
            _ = ExitAsync("Tray Menu");
        }
    }

    private void UpdateIcon()
    {
        _lastRecorded = _controller.Recorder.Options ?? _lastRecorded;

        _icon.Icon =
            _controller.ShowsError ? _problemIcon
            : _controller.RecordingSince is not null ? _untilStoppedIcon
            : _shell.HotkeyProblem is not null ? _problemIcon
            : _controller.IsRecording ? _recordingIcon
            : _plainIcon;
        UpdateText();
        AnnounceGame();

        _voice.Follow(
            _controller is { IsRecording: true, Settings: { SaveByVoice: true } settings }
                ? settings.MicrophoneDeviceId
                : null
        );
    }

    private void UpdateText()
    {
        var text =
            _controller.ShowsError
                ? $"{AppInfo.DisplayName}, Error, {_controller.Recorder.Status.Message}"
            : _controller.RecordingSince is { } since
                ? $"{AppInfo.DisplayName}, Recording Until Stopped, {Formatter.FormatDuration(Math.Floor((DateTimeOffset.Now - since).TotalSeconds))}"
            : _shell.HotkeyProblem is not null
                ? $"{AppInfo.DisplayName}, {_shell.HotkeyText} is Taken"
            : $"{AppInfo.DisplayName}, {_controller.StatusText}";
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    private static Drawing.Icon WithDot(Drawing.Icon baseIcon, Drawing.Color color)
    {
        using var bitmap = baseIcon.ToBitmap();
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var size = bitmap.Width / 2;
            var bounds = new Drawing.Rectangle(
                bitmap.Width - size - 1,
                bitmap.Height - size - 1,
                size,
                size
            );
            using var brush = new Drawing.SolidBrush(color);
            using var ring = new Drawing.Pen(Drawing.Color.FromArgb(0x14, 0x14, 0x14), size / 6f);
            graphics.FillEllipse(brush, bounds);
            graphics.DrawEllipse(ring, bounds);
        }

        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    private static Drawing.Icon Tinted(Drawing.Icon baseIcon, Drawing.Color color)
    {
        using var bitmap = baseIcon.ToBitmap();

        for (var column = 0; column < bitmap.Width; column++)
        {
            for (var row = 0; row < bitmap.Height; row++)
            {
                var pixel = bitmap.GetPixel(column, row);
                var light = Math.Clamp((pixel.R - TileGrey) / (double)(GlyphGrey - TileGrey), 0, 1);
                bitmap.SetPixel(
                    column,
                    row,
                    Drawing.Color.FromArgb(
                        pixel.A,
                        Blend(color.R, pixel.R, light),
                        Blend(color.G, pixel.G, light),
                        Blend(color.B, pixel.B, light)
                    )
                );
            }
        }

        return Drawing.Icon.FromHandle(bitmap.GetHicon());
    }

    private static int Blend(int from, int to, double share)
    {
        return (int)Math.Round(from + ((to - from) * share));
    }

    private static Drawing.Color ToDrawingColor(MudColor color)
    {
        return Drawing.Color.FromArgb(color.A, color.R, color.G, color.B);
    }
}
