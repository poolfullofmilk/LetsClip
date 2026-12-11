using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using NLog;

namespace LetsShared.Desktop.Components;

public sealed class SelfHealingBoundary : ErrorBoundary
{
    // A Page Failing Again This Soon Shows Its Panel
    private static readonly TimeSpan s_quietGap = TimeSpan.FromSeconds(10);
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private DateTime _lastHealed;

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    // The Home Page, Relative To The Base
    [Parameter]
    public string Home { get; set; } = "";

    protected override Task OnErrorAsync(Exception exception)
    {
        s_logger.Error(exception, "Failed In A Page");
        if (DateTime.UtcNow - _lastHealed < s_quietGap)
        {
            return Task.CompletedTask;
        }

        // Back Home, Once The Boundary Holds The Error
        _lastHealed = DateTime.UtcNow;
        _ = InvokeAsync(async () =>
        {
            await Task.Yield();
            BackHome();
        });
        return Task.CompletedTask;
    }

    public void BackHome()
    {
        if (NavigationManager.ToBaseRelativePath(NavigationManager.Uri) == Home)
        {
            Recover();
            return;
        }

        NavigationManager.LocationChanged += OnArrived;
        NavigationManager.NavigateTo(Home);
    }

    private void OnArrived(object? sender, LocationChangedEventArgs eventArgs)
    {
        // Only Now, The Failed Page Would Throw Again
        NavigationManager.LocationChanged -= OnArrived;
        _ = InvokeAsync(Recover);
    }
}
