using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class Notice
{
    [Parameter]
    public required string Text { get; set; }

    [Parameter]
    public Severity Severity { get; set; } = Severity.Warning;

    [Parameter]
    public string? Class { get; set; }

    private string Icon =>
        Severity switch
        {
            Severity.Error => Icons.Material.Rounded.Error,
            Severity.Success => Icons.Material.Rounded.CheckCircle,
            Severity.Info or Severity.Normal => AppTheme.InfoIcon,
            _ => Icons.Material.Rounded.Warning,
        };
}
