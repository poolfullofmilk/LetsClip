using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Common;

// An Int Setting, Or A Game's Own Pick Where Null Is Default
public partial class CostSelect<T>
{
    // Named To Screen Readers, On The Field Too Without A Row
    [Parameter]
    public required string Label { get; set; }

    [Parameter]
    public T? Value { get; set; }

    [Parameter]
    public EventCallback<T?> ValueChanged { get; set; }

    [Parameter]
    public required IEnumerable<int> Choices { get; set; }

    [Parameter]
    public required Func<int, string> Format { get; set; }

    // Green To Red By What A Choice Costs, Plain Without
    [Parameter]
    public Func<int, Color>? ColorOf { get; set; }

    [Parameter]
    public int? Recommended { get; set; }

    // Set For One Game, Its Default Follows The Setting
    [Parameter]
    public int? Default { get; set; }

    private int Shown => Value is int picked ? picked : Default ?? 0;

    private string? Detail =>
        Default is { } fallback ? (Value is null ? Format(fallback) : null)
        : Shown == Recommended ? "Recommended"
        : null;

    private Color ColorFor(int choice)
    {
        return ColorOf?.Invoke(choice) ?? Color.Default;
    }

    private string? LabelOf(T? value)
    {
        return value is int picked ? Format(picked) : "Default";
    }
}
