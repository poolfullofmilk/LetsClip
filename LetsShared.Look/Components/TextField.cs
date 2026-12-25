using MudBlazor;

namespace LetsShared.Look.Components;

public sealed class TextField : MudTextField<string>
{
    public TextField()
    {
        Variant = Variant.Outlined;
        Margin = Margin.Dense;
    }
}
