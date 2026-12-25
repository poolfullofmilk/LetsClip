using MudBlazor;

namespace LetsShared.Look.Components;

public sealed class SearchField : MudTextField<string>
{
    public SearchField()
    {
        Immediate = true;
        Placeholder = "Search";
        Adornment = Adornment.Start;
        AdornmentIcon = Icons.Material.Rounded.Search;
        Clearable = true;
        ClearIcon = Icons.Material.Rounded.Clear;
        Variant = Variant.Outlined;
        Margin = Margin.Dense;
    }
}
