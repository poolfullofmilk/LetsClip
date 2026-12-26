using LetsClip.Data.Helpers;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class TrimField
{
    [Parameter]
    public required string Edge { get; set; }

    private string Label => $"Cut {Edge}";

    [Parameter]
    public required string Icon { get; set; }

    [Parameter]
    public double Value { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback<double> OnCommit { get; set; }

    [Parameter]
    public EventCallback OnSet { get; set; }

    [Parameter]
    public EventCallback<int> OnStep { get; set; }

    [Parameter]
    public required bool CanEarlier { get; set; }

    [Parameter]
    public required bool CanLater { get; set; }

    private async Task CommitAsync(string text)
    {
        await OnCommit.InvokeAsync(Formatter.ParseDuration(text) ?? Value);
    }
}
