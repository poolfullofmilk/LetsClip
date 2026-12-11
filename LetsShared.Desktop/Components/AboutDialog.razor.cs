using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public partial class AboutDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Parameter]
    public required string Name { get; set; }

    [Parameter]
    public required string Version { get; set; }

    [Parameter]
    public required string Description { get; set; }

    [Parameter]
    public string? Detail { get; set; }

    private static void OpenNotices()
    {
        // The Single File Unpacks Notices Beside The App
        Explorer.Open(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt"));
    }
}
