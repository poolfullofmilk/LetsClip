using Microsoft.AspNetCore.Components;

namespace LetsShared.Look.Components;

public sealed partial class SegmentedButtonGroup<TValue>
{
    [Parameter]
    public required IReadOnlyList<SegmentedButtonOption<TValue>> Options { get; set; }

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public TValue? Value { get; set; }

    [Parameter]
    public EventCallback<TValue> ValueChanged { get; set; }

    private bool IsSelected(TValue optionValue) =>
        EqualityComparer<TValue>.Default.Equals(optionValue, Value);

    private async Task OnOptionSelectedAsync(TValue optionValue)
    {
        if (IsSelected(optionValue))
        {
            return;
        }

        Value = optionValue;
        await ValueChanged.InvokeAsync(optionValue);
    }
}

public sealed record SegmentedButtonOption<TValue>(
    TValue Value,
    string Label,
    string? Icon = null,
    string? Unavailable = null
);
