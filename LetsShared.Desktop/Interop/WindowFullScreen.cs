using System.Windows;

namespace LetsShared.Desktop.Interop;

public sealed class WindowFullScreen(Window window)
{
    private WindowState _windowedState;
    private Size _windowedSize;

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
            window.WindowStyle = WindowStyle.None;
            window.WindowState = WindowState.Normal;
            window.WindowState = WindowState.Maximized;
            return;
        }

        window.WindowStyle = WindowStyle.SingleBorderWindow;
        window.WindowState = _windowedState;
        (window.Width, window.Height) = (_windowedSize.Width, _windowedSize.Height);
    }
}
