using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public partial class HeaderAction
{
    [Parameter]
    public required string Icon { get; set; }

    // The Short Word Under The Icon
    [Parameter]
    public required string Label { get; set; }

    // The Tooltip And The Name Screen Readers Hear
    [Parameter]
    public string? Text { get; set; }

    // A Toggle's Option, Null For A Plain Action
    [Parameter]
    public bool? Pressed { get; set; }

    [Parameter]
    public Color Color { get; set; } = Color.Default;

    [Parameter]
    public Color IconColor { get; set; } = Color.Inherit;

    [Parameter]
    public bool Disabled { get; set; }

    // A Spinner In The Icon's Place While Its Work Runs
    [Parameter]
    public bool Busy { get; set; }

    // A Link Instead Of A Press, Target Opens A Tab
    [Parameter]
    public string? Href { get; set; }

    [Parameter]
    public string? Target { get; set; }

    [Parameter]
    public EventCallback OnClick { get; set; }

    private string? PressedText =>
        Pressed switch
        {
            true => "true",
            false => "false",
            null => null,
        };

    private Task PressAsync()
    {
        // A Press While It Works Does Nothing
        return Busy ? Task.CompletedTask : OnClick.InvokeAsync();
    }
}
