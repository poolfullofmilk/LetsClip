using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Common;

// Drawn Again On Every Capture Or Settings Change
public abstract class LiveComponent : ComponentBase, IDisposable
{
    [Inject]
    public required CaptureController Controller { get; set; }

    protected override void OnInitialized()
    {
        Controller.Changed += Redraw;
        Controller.Recorder.StatusChanged += Redraw;
    }

    protected void Redraw()
    {
        _ = InvokeAsync(StateHasChanged);
    }

    public void Dispose()
    {
        OnDispose();
        Controller.Changed -= Redraw;
        Controller.Recorder.StatusChanged -= Redraw;
        GC.SuppressFinalize(this);
    }

    // What A Component Itself Listens To Ends Here
    protected virtual void OnDispose() { }
}
