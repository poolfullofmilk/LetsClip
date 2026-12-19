using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

public partial class CostSelect
{
    [Parameter]
    public required string Label { get; set; }

    [Parameter]
    public int Value { get; set; }

    [Parameter]
    public EventCallback<int> ValueChanged { get; set; }

    [Parameter]
    public required IEnumerable<int> Choices { get; set; }

    [Parameter]
    public required Func<int, string> Format { get; set; }

    [Parameter]
    public Func<int, Color>? ColorOf { get; set; }

    [Parameter]
    public int? Recommended { get; set; }

    [Parameter]
    public int? Default { get; set; }

    private string? DetailOf(int choice)
    {
        return choice == Default ? "Default"
            : choice == Recommended ? "Recommended"
            : null;
    }

    private Color ColorFor(int choice)
    {
        return ColorOf?.Invoke(choice) ?? Color.Default;
    }
}
