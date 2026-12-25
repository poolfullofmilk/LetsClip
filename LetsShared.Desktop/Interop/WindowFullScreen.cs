using System.Windows;

namespace LetsShared.Desktop.Interop;

public sealed class WindowFullScreen(Window window)
{
    private WindowState _windowedState;
    private Size _windowedSize;
    private WindowBounds? _windowedBounds;

    public void Follow(bool isFullScreen)
    {
        if (!window.IsVisible || isFullScreen == (window.WindowStyle == WindowStyle.None))
        {
            return;
        }

        if (isFullScreen)
        {
            _windowedState = window.WindowState;
            _windowedSize = new Size(window.Width, window.Height);
            _windowedBounds = WindowPlacement.Read(window);
            window.WindowStyle = WindowStyle.None;
            window.WindowState = WindowState.Normal;
            window.WindowState = WindowState.Maximized;
            return;
        }

        window.WindowStyle = WindowStyle.SingleBorderWindow;
        if (window.WindowState == WindowState.Minimized && _windowedBounds is { } bounds)
        {
            WindowPlacement.ApplyMinimized(window, bounds);
            return;
        }

        window.WindowState = _windowedState;
        (window.Width, window.Height) = (_windowedSize.Width, _windowedSize.Height);
    }
}
