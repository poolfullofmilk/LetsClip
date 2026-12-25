using System.Drawing;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using NLog;

namespace LetsShared.Desktop.Interop;

public sealed class PageWebView : WebView2
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(2);
    private static bool s_isFailing;

    public PageWebView()
    {
        CoreWebView2InitializationCompleted += (_, completed) =>
        {
            if (completed.IsSuccess)
            {
                s_isFailing = false;
                LockDown(CoreWebView2);
            }
            else
            {
                _ = TryAgainAsync(completed.InitializationException);
            }
        };
    }

    public event Action? BrowserLost;

    public static string? RuntimeVersion()
    {
        try
        {
            return
                CoreWebView2Environment.GetAvailableBrowserVersionString()
                    is { Length: > 0 } version
                ? version
                : null;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(Dispose);
            return;
        }

        base.Dispose(disposing);
    }

    private async Task TryAgainAsync(Exception failure)
    {
        if (!s_isFailing)
        {
            s_logger.Warn($"Failed To Start The Page: Error={failure.GetType().Name}");
        }

        s_isFailing = true;
        await Task.Delay(s_retryDelay);
        BrowserLost?.Invoke();
    }

    private void LockDown(CoreWebView2 browser)
    {
        DefaultBackgroundColor = Color.FromArgb(0x20, 0x20, 0x20);
        AllowExternalDrop = false;
        browser.Settings.AreBrowserAcceleratorKeysEnabled = false;
        browser.Settings.IsZoomControlEnabled = false;
        browser.Settings.IsPinchZoomEnabled = false;
        browser.Settings.IsGeneralAutofillEnabled = false;
        browser.Settings.IsPasswordAutosaveEnabled = false;
        browser.Settings.AreHostObjectsAllowed = false;
        browser.NewWindowRequested += (_, requested) => requested.Handled = true;
        browser.DownloadStarting += (_, starting) =>
        {
            starting.Cancel = true;
            s_logger.Warn("Refused A Download");
        };
        browser.PermissionRequested += (_, requested) =>
        {
            if (requested.PermissionKind != CoreWebView2PermissionKind.Autoplay)
            {
                requested.State = CoreWebView2PermissionState.Deny;
                s_logger.Info($"Refused A Permission: Kind={requested.PermissionKind}");
            }
        };
        browser.ScreenCaptureStarting += (_, starting) =>
        {
            starting.Cancel = true;
            s_logger.Warn("Refused A Screen Capture");
        };
        browser.ProcessFailed += (_, failed) =>
        {
            s_logger.Warn($"Failed In The Browser: Kind={failed.ProcessFailedKind}");
            switch (failed.ProcessFailedKind)
            {
                case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                    BrowserLost?.Invoke();
                    break;
                case CoreWebView2ProcessFailedKind.RenderProcessExited:
                case CoreWebView2ProcessFailedKind.RenderProcessUnresponsive:
                    browser.Reload();
                    break;
            }
        };
    }
}
