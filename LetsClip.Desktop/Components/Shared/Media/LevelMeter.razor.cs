using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class LevelMeter : IDisposable
{
    [Parameter]
    public required Func<double> Read { get; set; }

    private readonly PeriodicTimer _timer = new(TimeSpan.FromMilliseconds(50));
    private double _level;

    protected override void OnInitialized()
    {
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        while (await _timer.WaitForNextTickAsync())
        {
            _level = Read();
            StateHasChanged();
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        GC.SuppressFinalize(this);
    }
}
