using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class LevelMeter : IDisposable
{
    [Parameter]
    public required Func<double> Read { get; set; }

    private readonly CancellationTokenSource _stop = new();
    private double _level;

    protected override void OnInitialized()
    {
        _ = RunAsync();
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var token = _stop.Token;
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                _level = Read();
                StateHasChanged();
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        GC.SuppressFinalize(this);
    }
}
