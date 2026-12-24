using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public sealed partial class AboutDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Parameter]
    public required string Description { get; set; }

    [Parameter]
    public string? Detail { get; set; }

    private static void OpenNotices()
    {
        Explorer.Open(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt"));
    }
}
