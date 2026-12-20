using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LetsShared.Desktop.Interop;

public static partial class WindowCaptionTheme
{
    private const int UseImmersiveDarkMode = 20;
    private const int CaptionColor = 35;

    private const int ChromeSurface = 0x141414;

    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var enabled = 1;
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));

        var color = ChromeSurface;
        _ = DwmSetWindowAttribute(handle, CaptionColor, ref color, sizeof(int));
        WindowIcon.Apply(handle);
    }

    [LibraryImport("dwmapi.dll")]
    internal static partial int DwmSetWindowAttribute(
        nint window,
        int attribute,
        ref int value,
        int size
    );
}
