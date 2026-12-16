using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LetsClip.Data.ViewModels;
using LetsShared.Look;
using MudBlazor.Utilities;

namespace LetsClip.Desktop.Interop;

public sealed partial class MonitorOverlay : Window
{
    // Click Through, Never Focused, Never On The Taskbar
    private const int ExtendedStyleIndex = -20;
    private const nint ClickThrough = 0x20;
    private const nint ToolWindow = 0x80;
    private const nint NeverActivates = 0x08000000;
    internal const uint NoActivate = 0x0010;
    internal const nint TopMost = -1;

    // Seen On The Monitor, Never In A Capture
    private const uint ExcludeFromCapture = 0x11;

    // The Edge Traces The Screen, Its Name Without Size Top Centre
    private const double EdgeThickness = 8;
    private const double NameSize = 22;
    private static readonly FontFamily s_font = new("Segoe UI Variable Display, Segoe UI");

    // The Badge's Rounding, The Edge's Inside Corners Match It
    private const double Rounding = 15;

    // The App's 220 Ms Fade, Every Window Outside The Page
    private static readonly Duration s_fade = new(TimeSpan.FromMilliseconds(220));
    private static readonly CubicEase s_easing = new() { EasingMode = EasingMode.EaseOut };

    private readonly MonitorInfo _monitor;

    public MonitorOverlay(MonitorInfo monitor, bool isChosen)
    {
        _monitor = monitor;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;

        // Unseen Until It Fades In
        Opacity = 0;
        Content = Frame(monitor, isChosen);
        SourceInitialized += (_, _) => Place();
    }

    public void FadeIn()
    {
        FadeTo(this, 1);
    }

    public void FadeOut()
    {
        FadeTo(this, 0, Close);
    }

    private void Place()
    {
        var handle = new WindowInteropHelper(this).Handle;
        MakeClickThrough(handle, hideFromCapture: true);

        // Moving There First Settles The DPI, Then The Size
        for (var pass = 0; pass < 2; pass++)
        {
            _ = SetWindowPos(
                handle,
                TopMost,
                _monitor.Left,
                _monitor.Top,
                _monitor.Width,
                _monitor.Height,
                NoActivate
            );
        }
    }

    private static Grid Frame(MonitorInfo monitor, bool isChosen)
    {
        var palette = AppTheme.Custom.PaletteDark;
        var name = new TextBlock
        {
            Text = monitor.FriendlyName,
            Foreground = BrushOf(isChosen ? palette.Black : palette.TextPrimary),
            FontFamily = s_font,
            FontSize = NameSize,
            FontWeight = FontWeights.SemiBold,
        };
        var edge = new System.Windows.Shapes.Path
        {
            Fill = BrushOf(isChosen ? palette.Info : palette.TextDisabled),
        };
        var frame = new Grid
        {
            Children = { edge, Badge(name, isChosen ? palette.Info : palette.AppbarBackground) },
        };

        // Square Where The Screen Ends, Rounded Inside Like The Badge
        frame.SizeChanged += (_, sized) =>
            edge.Data = new CombinedGeometry(
                GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(sized.NewSize)),
                new RectangleGeometry(
                    new Rect(
                        EdgeThickness,
                        EdgeThickness,
                        Math.Max(0, sized.NewSize.Width - (2 * EdgeThickness)),
                        Math.Max(0, sized.NewSize.Height - (2 * EdgeThickness))
                    ),
                    Rounding,
                    Rounding
                )
            );
        return frame;
    }

    private static Border Badge(TextBlock words, MudColor background)
    {
        return new Border
        {
            Child = words,
            Background = BrushOf(background),
            CornerRadius = new CornerRadius(Rounding),
            Padding = new Thickness(20, 10, 20, 10),
            Margin = new Thickness(0, 40, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    internal static void MakeClickThrough(nint handle, bool hideFromCapture)
    {
        _ = SetWindowLongPtrW(
            handle,
            ExtendedStyleIndex,
            GetWindowLongPtrW(handle, ExtendedStyleIndex)
                | ClickThrough
                | ToolWindow
                | NeverActivates
        );
        if (hideFromCapture)
        {
            _ = SetWindowDisplayAffinity(handle, ExcludeFromCapture);
        }
    }

    internal static void FadeTo(
        Window window,
        double opacity,
        Action? done = null,
        TimeSpan wait = default
    )
    {
        // None Without Windows' Animations, Done Either Way
        if (!SystemParameters.ClientAreaAnimation)
        {
            window.BeginAnimation(OpacityProperty, null);
            window.Opacity = opacity;
            done?.Invoke();
            return;
        }

        var fade = new DoubleAnimation(opacity, s_fade)
        {
            EasingFunction = s_easing,
            BeginTime = wait,
        };
        if (done is not null)
        {
            fade.Completed += (_, _) => done();
        }

        window.BeginAnimation(OpacityProperty, fade);
    }

    internal static SolidColorBrush BrushOf(MudColor color)
    {
        var brush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetWindowLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    private static partial nint SetWindowLongPtrW(nint window, int index, nint value);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint window, uint affinity);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetWindowPos(
        nint window,
        nint insertAfter,
        int left,
        int top,
        int width,
        int height,
        uint flags
    );
}
