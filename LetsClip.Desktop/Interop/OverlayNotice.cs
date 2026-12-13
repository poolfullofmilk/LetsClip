using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using LetsClip.Data.ViewModels;
using LetsShared.Look;
using MudBlazor.Utilities;
using Drawing = System.Drawing;

namespace LetsClip.Desktop.Interop;

public sealed partial class OverlayNotice : Window
{
    // Moves That Keep Its Size, Or Its Place Too
    private const uint NoSize = 0x1;
    private const uint StayInPlace = 0x13;

    // LetsControl's Pill, The Window A Little See Through
    private const double Shown = 0.8;
    private const double ShadowRoom = 40;
    private const double EdgeGap = 12;
    private const double IconSize = 18;
    private static readonly TimeSpan s_plainTime = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan s_longTime = TimeSpan.FromSeconds(5);
    private static readonly Duration s_fade = new(TimeSpan.FromMilliseconds(150));
    private static readonly CubicEase s_easing = new() { EasingMode = EasingMode.EaseOut };

    // A Game Raising Itself Never Covers It For Long
    private static readonly TimeSpan s_raiseAgain = TimeSpan.FromMilliseconds(250);

    // The App Icon Drawn At Each Screen's Own Pixel Size
    private static readonly Dictionary<int, ImageSource> s_icons = [];

    // One At A Time, A New One Replaces It
    private static OverlayNotice? s_showing;

    private readonly MonitorInfo _monitor;
    private readonly bool _hideFromCapture;
    private readonly Image _icon = new()
    {
        Width = IconSize,
        Height = IconSize,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly DispatcherTimer _raiser = new() { Interval = s_raiseAgain };

    private OverlayNotice(
        MonitorInfo monitor,
        string title,
        string? detail,
        bool isProblem,
        bool hideFromCapture
    )
    {
        _monitor = monitor;
        _hideFromCapture = hideFromCapture;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        Opacity = 0;
        Content = Pill(title, detail, isProblem);
        SourceInitialized += (_, _) => Prepare();
        SizeChanged += (_, _) => Centre();
        DpiChanged += (_, _) => Centre();
    }

    public static void Show(
        MonitorInfo monitor,
        string title,
        string? detail,
        bool isProblem,
        bool isLong,
        bool hideFromCapture
    )
    {
        // Takes Over At The Last One's Opacity, Without A Blink
        var last = s_showing;
        var notice = new OverlayNotice(monitor, title, detail, isProblem, hideFromCapture)
        {
            Opacity = last?.Opacity ?? 0,
        };
        s_showing = notice;
        notice.Show();
        notice.FadeTo(Shown);
        last?.CloseNow();

        // On Top Again Each Quarter Second, Then It Fades
        var shownFor = isLong ? s_longTime : s_plainTime;
        var raised = 0;
        notice._raiser.Tick += (_, _) =>
        {
            _ = MonitorOverlay.SetWindowPos(
                notice.Handle,
                MonitorOverlay.TopMost,
                0,
                0,
                0,
                0,
                StayInPlace
            );
            if (++raised * s_raiseAgain < shownFor)
            {
                return;
            }

            notice._raiser.Stop();
            notice.FadeTo(0, notice.CloseNow);
        };
        notice._raiser.Start();
    }

    private nint Handle => new WindowInteropHelper(this).Handle;

    private Border Pill(string title, string? detail, bool isProblem)
    {
        var palette = AppTheme.Custom.PaletteDark;
        var words = new TextBlock
        {
            Margin = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        words.Inlines.Add(
            new Run(title)
            {
                Foreground = MonitorOverlay.BrushOf(
                    isProblem ? palette.Warning : palette.TextPrimary
                ),
            }
        );
        if (detail is not null)
        {
            words.Inlines.Add(
                new Run($"   {detail}")
                {
                    Foreground = MonitorOverlay.BrushOf(palette.TextSecondary),
                }
            );
        }

        return new Border
        {
            Margin = new Thickness(ShadowRoom, EdgeGap, ShadowRoom, ShadowRoom),
            Padding = new Thickness(12),
            Background = MonitorOverlay.BrushOf(palette.Surface),
            CornerRadius = new CornerRadius(20),
            Effect = new DropShadowEffect
            {
                BlurRadius = 40,
                ShadowDepth = 12,
                Direction = 270,
                Opacity = 0.5,
                Color = Colors.Black,
            },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { _icon, words },
            },
        };
    }

    private void Prepare()
    {
        // Only A Monitor Recording Could Ever Capture It
        var handle = Handle;
        MonitorOverlay.MakeClickThrough(handle, _hideFromCapture);

        // Moving There First Settles The Monitor's Own Scale
        _ = MonitorOverlay.SetWindowPos(
            handle,
            MonitorOverlay.TopMost,
            _monitor.Left,
            _monitor.Top,
            0,
            0,
            NoSize | MonitorOverlay.NoActivate
        );
        Centre();
    }

    private void Centre()
    {
        var handle = Handle;
        if (handle == 0)
        {
            return;
        }

        // Top Middle, In The Monitor's Own Pixels
        var scale = GetDpiForWindow(handle) / 96.0;
        _icon.Source = IconAt((int)Math.Round(IconSize * scale));
        var width = (int)Math.Round(ActualWidth * scale);
        _ = MonitorOverlay.SetWindowPos(
            handle,
            MonitorOverlay.TopMost,
            _monitor.Left + ((_monitor.Width - width) / 2),
            _monitor.Top,
            0,
            0,
            NoSize | MonitorOverlay.NoActivate
        );
    }

    private void FadeTo(double opacity, Action? done = null)
    {
        // The App's 150 Ms Ease Out, None Without Windows' Animations
        if (!SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = opacity;
            done?.Invoke();
            return;
        }

        var fade = new DoubleAnimation(opacity, s_fade) { EasingFunction = s_easing };
        if (done is not null)
        {
            fade.Completed += (_, _) => done();
        }

        BeginAnimation(OpacityProperty, fade);
    }

    private void CloseNow()
    {
        _raiser.Stop();
        if (s_showing == this)
        {
            s_showing = null;
        }

        Close();
    }

    private static ImageSource IconAt(int pixels)
    {
        if (!s_icons.TryGetValue(pixels, out var source))
        {
            // Windows Picks The Nearest Frame, Never A Blurry Downscale
            using var icon = Drawing.Icon.ExtractIcon(Environment.ProcessPath!, 0, pixels)!;
            source = Imaging.CreateBitmapSourceFromHIcon(
                icon.Handle,
                Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()
            );
            source.Freeze();
            s_icons[pixels] = source;
        }

        return source;
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);
}
