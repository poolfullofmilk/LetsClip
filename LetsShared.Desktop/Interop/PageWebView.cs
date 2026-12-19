using Microsoft.Web.WebView2.Wpf;

namespace LetsShared.Desktop.Interop;

public sealed class PageWebView : WebView2
{
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Dispatcher.CheckAccess())
        {
            _ = Dispatcher.InvokeAsync(Dispose);
            return;
        }

        base.Dispose(disposing);
    }
}
