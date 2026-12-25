namespace LetsShared.Look.Components;

public sealed partial class PageBoundary
{
    protected override void OnParametersSet()
    {
        Recover();
    }
}
