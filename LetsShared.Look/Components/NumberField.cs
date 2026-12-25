using System.Globalization;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed class NumberField<T> : MudNumericField<T>
{
    public NumberField()
    {
        Variant = Variant.Outlined;
        Margin = Margin.Dense;
        Culture = CultureInfo.InvariantCulture;
        if (InputMode is InputMode.numeric)
            Pattern = @"[0-9\-]";
    }

    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        UserAttributes = new Dictionary<string, object?>(UserAttributes)
        {
            [nameof(MudInput<>.NumericUpIcon)] = Icons.Material.Rounded.KeyboardArrowUp,
            [nameof(MudInput<>.NumericDownIcon)] = Icons.Material.Rounded.KeyboardArrowDown,
        };
    }

    protected override Task SetTextAndUpdateValueAsync(string? text, bool updateValue = true)
    {
        return base.SetTextAndUpdateValueAsync(
            InputMode is InputMode.@decimal ? text?.Replace(',', '.') : text,
            updateValue
        );
    }
}
