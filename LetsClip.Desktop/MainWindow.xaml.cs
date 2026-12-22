using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsShared.Desktop;
using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Web.WebView2.Core;
using NLog;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LetsClip.Desktop;

public partial class MainWindow : Window
{
    private const double PageWidth = 1280;
    private const double PageHeight = 540;

    private static readonly TimeSpan s_suspendDelay = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan s_releaseDelay = TimeSpan.FromMinutes(10);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private readonly IServiceProvider _services;
    private readonly CaptureController _controller;
    private readonly DesktopShell _shell;

    private BlazorWebView? _page;
    private CoreWebView2? _browser;

    private int _visibility;
    private string? _mappedClipsFolder;
    private bool _reloads;
    private WindowState _windowedState;
    private Size _windowedSize;
    private double _pageZoom = 1;
    private bool _placing;

    private long? _hiddenSince = Stopwatch.GetTimestamp();

    public MainWindow(IServiceProvider services, CaptureController controller, DesktopShell shell)
    {
        InitializeComponent();
        _services = services;
        _controller = controller;
        _shell = shell;
        SourceInitialized += (_, _) =>
        {
            WindowCaptionTheme.Apply(this);

            if (_controller.Settings.Window is { } bounds)
            {
                _placing = true;
                WindowPlacement.Apply(this, bounds);
                _placing = false;
                FitToScreen();
            }
            else if (FitToScreen() is { } area)
            {
                Left = area.Left + ((area.Width - Width) / 2);
                Top = area.Top + ((area.Height - Height) / 2);
            }
        };
        DpiChanged += (_, _) => FitToScreen();
        LocationChanged += (_, _) => FitToScreen();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                Hide();
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                RememberPlacement();

                _shell.HideMonitors();
            }
            else
            {
                _ = controller.SyncCloudAsync();
            }

            _ = RestPageAsync();
        };
        controller.Changed += () => Dispatcher.InvokeAsync(MapClipsFolder);
        controller.Library.Changed += () => Dispatcher.InvokeAsync(MapClipsFolder);
        shell.CloudLeft += () =>
            _browser?.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
    }

    public bool IsExiting { get; set; }

    public TimeSpan? HiddenFor =>
        _hiddenSince is { } hidden ? Stopwatch.GetElapsedTime(hidden) : null;

    public bool IsPageWorking =>
        _controller.Exports.IsBusy
        || CloudUpload.IsDownloading
        || ShrinkDialog.IsRunning
        || ClipEditor.IsReplacing
        || _controller.Library.IsMoving;

    public void RememberPlacement()
    {
        if (
            WindowStyle != WindowStyle.None
            && WindowPlacement.Read(this) is { } bounds
            && bounds != _controller.Settings.Window
        )
        {
            _controller.UpdateSettings(settings => settings with { Window = bounds });
        }
    }

    public void ShowFromTray()
    {
        if (IsExiting)
        {
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            ShowActivated = true;
        }

        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    private void EnsurePage()
    {
        if (_page is not null)
        {
            return;
        }

        var page = new BlazorWebView
        {
            HostPage = @"wwwroot\index.html",
            StartPath = "/clips",
            Services = _services,

            Template = new ControlTemplate
            {
                VisualTree = new FrameworkElementFactory(typeof(PageWebView), "WebView"),
            },
        };
        page.RootComponents.Add(
            new RootComponent { Selector = "#app", ComponentType = typeof(Routes) }
        );
        page.BlazorWebViewInitialized += (_, eventArgs) =>
        {
            if (page == _page)
            {
                SetUpBrowser(page, eventArgs.WebView.CoreWebView2);
            }
        };
        _page = page;
        Content = page;
    }

    private async Task ReleasePageAsync(bool browserGone = false)
    {
        if (_page is not { } page)
        {
            return;
        }

        if (WindowStyle == WindowStyle.None)
        {
            ShowFullScreen(false);
        }

        if (!browserGone && _browser is { IsSuspended: true } browser)
        {
            browser.Resume();
        }

        _page = null;
        _browser = null;
        (_mappedClipsFolder, _reloads) = (null, false);
        Clips.ForgetScroll();
        if (!browserGone)
        {
            Clips.ForgetFilter();
        }

        var released = Stopwatch.StartNew();
        try
        {
            await page.DisposeAsync()
                .AsTask()
                .WaitAsync(browserGone ? TimeSpan.Zero : TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            page.WebView?.Dispose();
            s_logger.Debug("Disposed WebView2 Directly: Reason=Host Was Still Waiting");
        }
        catch (Exception exception) when (browserGone)
        {
            s_logger.Debug($"Disposed A Dead Page: Error={exception.GetType().Name}");
        }

        if (Content == page)
        {
            Content = null;
        }

        if (!browserGone)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        }

        s_logger.Info(
            $"Released The Page: Reason={(browserGone ? "Browser Exited" : "10 Minutes In The Tray")}, Took={released.ElapsedMilliseconds} ms"
        );
    }

    private async Task RebuildPageAsync(BlazorWebView page)
    {
        if (page != _page)
        {
            return;
        }

        await ReleasePageAsync(browserGone: true);
        if (IsVisible)
        {
            EnsurePage();
        }
    }

    private Rect? FitToScreen()
    {
        if (_placing)
        {
            return null;
        }

        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var area = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).WorkingArea;
        var (width, height) = (area.Width / scale, area.Height / scale);
        (MinWidth, MinHeight) = (Math.Min(PageWidth, width), Math.Min(PageHeight, height));
        (Width, Height) = (Math.Min(Width, width), Math.Min(Height, height));

        var zoom = Math.Min(1, width / PageWidth);
        if (zoom != _pageZoom)
        {
            _pageZoom = zoom;
            if (_page?.WebView is { CoreWebView2: not null } control)
            {
                control.ZoomFactor = _pageZoom;
            }
        }

        return new Rect(area.Left / scale, area.Top / scale, width, height);
    }

    private void SetUpBrowser(BlazorWebView page, CoreWebView2 browser)
    {
        _browser = browser;

        page.WebView.DefaultBackgroundColor = Drawing.Color.FromArgb(0x20, 0x20, 0x20);
        page.WebView.ZoomFactor = _pageZoom;

        browser.ProcessFailed += (_, eventArgs) =>
        {
            s_logger.Warn($"Browser Failed: Kind={eventArgs.ProcessFailedKind}");
            if (
                eventArgs.ProcessFailedKind
                is CoreWebView2ProcessFailedKind.RenderProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive
            )
            {
                browser.Reload();
            }
            else if (
                eventArgs.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited
            )
            {
                _ = RebuildPageAsync(page);
            }
        };

        browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
        browser.Settings.IsZoomControlEnabled = false;
        browser.Settings.IsPinchZoomEnabled = false;
        browser.NewWindowRequested += (_, eventArgs) => eventArgs.Handled = true;
        browser.ContainsFullScreenElementChanged += (_, _) =>
            ShowFullScreen(browser.ContainsFullScreenElement);
        browser.SourceChanged += (_, _) =>
        {
            if (_reloads)
            {
                _reloads = false;
                browser.Reload();
            }
        };

        Directory.CreateDirectory(AppInfo.ThumbnailsDirectory);
        browser.SetVirtualHostNameToFolderMapping(
            DesktopShell.ThumbnailsHost,
            AppInfo.ThumbnailsDirectory,
            CoreWebView2HostResourceAccessKind.DenyCors
        );
        MapClipsFolder();

        if (!IsVisible)
        {
            _ = RestPageAsync();
        }
    }

    private void ShowFullScreen(bool isFullScreen)
    {
        if (isFullScreen)
        {
            _windowedState = WindowState;
            _windowedSize = new Size(Width, Height);
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
            return;
        }

        WindowStyle = WindowStyle.SingleBorderWindow;
        WindowState = _windowedState;
        (Width, Height) = (_windowedSize.Width, _windowedSize.Height);
    }

    private void MapClipsFolder()
    {
        var folder = _controller.Library.ShownFolder;
        if (_browser is null || Paths.AreSame(folder, _mappedClipsFolder))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
            if (_mappedClipsFolder is not null)
            {
                _browser.ClearVirtualHostNameToFolderMapping(DesktopShell.ClipsHost);
                _reloads = true;
            }

            _browser.SetVirtualHostNameToFolderMapping(
                DesktopShell.ClipsHost,
                folder,
                CoreWebView2HostResourceAccessKind.DenyCors
            );
            _mappedClipsFolder = folder;
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            s_logger.Warn($"Failed To Map The Clips Folder: Error={exception.GetType().Name}");
        }
    }

    private async Task RestPageAsync()
    {
        var visibility = ++_visibility;
        _hiddenSince = IsVisible ? null : Stopwatch.GetTimestamp();
        if (IsVisible)
        {
            EnsurePage();
        }

        if (_page?.WebView is not UIElement { } control || _browser is not { } browser)
        {
            return;
        }

        if (IsVisible)
        {
            control.Visibility = Visibility.Visible;
            ResumePage(browser);
            return;
        }

        control.Visibility = Visibility.Hidden;
        await Task.Delay(s_suspendDelay);

        while (visibility == _visibility && IsPageWorking)
        {
            await Task.Delay(s_suspendDelay);
        }

        if (visibility != _visibility || IsVisible)
        {
            return;
        }

        await browser.TrySuspendAsync();
        if (IsVisible)
        {
            ResumePage(browser);
            return;
        }

        await Task.Delay(s_releaseDelay);
        while (visibility == _visibility && IsPageWorking)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
        }

        if (visibility == _visibility)
        {
            await ReleasePageAsync();
        }
    }

    private static void ResumePage(CoreWebView2 browser)
    {
        if (browser.IsSuspended)
        {
            browser.Resume();
        }
    }

    protected override void OnClosing(CancelEventArgs eventArgs)
    {
        if (!IsExiting)
        {
            eventArgs.Cancel = true;
            Hide();
            _shell.ReportClosed();
        }

        base.OnClosing(eventArgs);
    }
}
