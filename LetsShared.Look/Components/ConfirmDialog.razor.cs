using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public partial class ConfirmDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    // Asked Under The Action's Title
    [Parameter]
    public required string Question { get; set; }

    // Shown In Bold Where The Question Says {0}
    [Parameter]
    public string? Name { get; set; }

    // A Removal Answers Yes In Red
    [Parameter]
    public bool Removes { get; set; }

    [Parameter]
    public string YesText { get; set; } = "Yes";

    [Parameter]
    public string NoText { get; set; } = "No";

    private string[] Parts => Question.Split("{0}");

    public static async Task<bool> AskAsync(
        IDialogService dialogService,
        string title,
        string question,
        bool removes = false,
        string yesText = "Yes",
        string noText = "No",
        string? name = null
    )
    {
        var parameters = new DialogParameters<ConfirmDialog>
        {
            { dialog => dialog.Question, question },
            { dialog => dialog.Removes, removes },
            { dialog => dialog.YesText, yesText },
            { dialog => dialog.NoText, noText },
            { dialog => dialog.Name, name },
        };
        var options = new DialogOptions
        {
            MaxWidth = MaxWidth.ExtraSmall,
            FullWidth = true,
            CloseButton = false,
        };
        var dialog = await dialogService.ShowAsync<ConfirmDialog>(title, parameters, options);
        var result = await dialog.Result;
        return result is { Canceled: false };
    }
}
