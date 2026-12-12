using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Desktop.Components;

public partial class ChangesDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    // Commit Titles, Newest First
    [Parameter]
    public required IReadOnlyList<string> Changes { get; set; }

    public static async Task ShowAsync(IDialogService dialogs, IReadOnlyList<string> changes)
    {
        var shown = await dialogs.ShowAsync<ChangesDialog>(
            null,
            new DialogParameters<ChangesDialog> { { dialog => dialog.Changes, changes } },
            new DialogOptions { MaxWidth = MaxWidth.ExtraSmall, FullWidth = true }
        );
        await shown.Result;
    }
}
