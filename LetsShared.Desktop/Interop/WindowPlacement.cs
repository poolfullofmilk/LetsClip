using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace LetsShared.Desktop.Interop;

public static partial class WindowPlacement
{
    private const int ShowNormal = 1;
    private const int ShowWithoutFocus = 4;
    private const int ShowMaximized = 3;
    private const int ShowMinimizedWithoutFocus = 7;
    private const int RestoreToMaximized = 2;

    private const int MinimumSide = 200;
    private const int TitleBar = 50;

    public static WindowBounds? Read(Window window)
    {
        var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (
            window.WindowStyle == WindowStyle.None
            || !GetWindowPlacement(new WindowInteropHelper(window).Handle, ref placement)
        )
        {
            return null;
        }

        var isMaximized =
            window.WindowState == WindowState.Maximized
            || (
                window.WindowState == WindowState.Minimized
                && (placement.Flags & RestoreToMaximized) != 0
            );
        return new WindowBounds(
            placement.Left,
            placement.Top,
            placement.Right,
            placement.Bottom,
            isMaximized
        );
    }

    public static void Apply(Window window, WindowBounds bounds)
    {
        var titleBar = new Rectangle
        {
            Left = bounds.Left + TitleBar,
            Top = bounds.Top,
            Right = bounds.Right - TitleBar,
            Bottom = bounds.Top + TitleBar,
        };
        if (
            bounds.Right - bounds.Left < MinimumSide
            || bounds.Bottom - bounds.Top < MinimumSide
            || MonitorFromRect(in titleBar, 0) == 0
        )
        {
            return;
        }

        var placement = PlacementOf(
            bounds,
            bounds.IsMaximized ? ShowMaximized
                : window.ShowActivated ? ShowNormal
                : ShowWithoutFocus
        );
        var handle = new WindowInteropHelper(window).Handle;
        if (!SetWindowPlacement(handle, ref placement) || bounds.IsMaximized)
        {
            return;
        }

        if (GetWindowRect(handle, out var placed))
        {
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            window.Left = placed.Left / scale;
            window.Top = placed.Top / scale;
            window.Width = (placed.Right - placed.Left) / scale;
            window.Height = (placed.Bottom - placed.Top) / scale;
        }
    }

    public static void ApplyMinimized(Window window, WindowBounds bounds)
    {
        var placement = PlacementOf(bounds, ShowMinimizedWithoutFocus);
        placement.Flags = bounds.IsMaximized ? RestoreToMaximized : 0;
        _ = SetWindowPlacement(new WindowInteropHelper(window).Handle, ref placement);
    }

    private static Placement PlacementOf(WindowBounds bounds, int showCommand)
    {
        return new Placement
        {
            Length = Marshal.SizeOf<Placement>(),
            ShowCommand = showCommand,
            Left = bounds.Left,
            Top = bounds.Top,
            Right = bounds.Right,
            Bottom = bounds.Bottom,
            MinimizedX = -1,
            MinimizedY = -1,
            MaximizedX = -1,
            MaximizedY = -1,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Placement
    {
        public int Length;
        public int Flags;
        public int ShowCommand;
        public int MinimizedX;
        public int MinimizedY;
        public int MaximizedX;
        public int MaximizedY;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowRect(nint window, out Rectangle rectangle);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromRect(in Rectangle rectangle, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowPlacement(nint window, ref Placement placement);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPlacement(nint window, ref Placement placement);
}
