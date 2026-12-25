using MudBlazor;

namespace LetsShared.Look.Components;

public sealed class ChoiceSelect<T> : MudSelect<T>
{
    public ChoiceSelect()
    {
        OpenIcon = Icons.Material.Rounded.ArrowDropDown;
        CloseIcon = Icons.Material.Rounded.ArrowDropUp;
        ClearIcon = Icons.Material.Rounded.Clear;
        CheckedIcon = Icons.Material.Rounded.CheckBox;
        UncheckedIcon = Icons.Material.Rounded.CheckBoxOutlineBlank;
        Variant = Variant.Outlined;
        Margin = Margin.Dense;
        Dense = true;
    }
}
