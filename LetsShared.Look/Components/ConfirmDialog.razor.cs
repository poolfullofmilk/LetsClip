using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsShared.Look.Components;

public sealed partial class ConfirmDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Parameter]
    public required string Question { get; set; }

    [Parameter]
    public string? Name { get; set; }

    [Parameter]
    public bool Removes { get; set; }

    [Parameter]
    public required string YesText { get; set; }

    [Parameter]
    public required string NoText { get; set; }

    [Parameter]
    public bool NeedsPermission { get; set; }

    private string[] Parts => Question.Split("{0}");

    public static async Task<bool> AskAsync(
        IDialogService dialogService,
        string title,
        string question,
        bool removes = false,
        string yesText = "Yes",
        string noText = "No",
        string? name = null,
        bool enterIsYes = false,
        bool needsPermission = false
    )
    {
        return await ChooseAsync(
            dialogService,
            title,
            question,
            removes,
            yesText,
            noText,
            name,
            enterIsYes,
            needsPermission
        )
            is true;
    }

    public static async Task<bool?> ChooseAsync(
        IDialogService dialogService,
        string title,
        string question,
        bool removes = false,
        string yesText = "Yes",
        string noText = "No",
        string? name = null,
        bool enterIsYes = false,
        bool needsPermission = false
    )
    {
        var parameters = new DialogParameters<ConfirmDialog>
        {
            { dialog => dialog.Question, question },
            { dialog => dialog.Removes, removes },
            { dialog => dialog.YesText, yesText },
            { dialog => dialog.NoText, noText },
            { dialog => dialog.Name, name },
            { dialog => dialog.NeedsPermission, needsPermission },
        };
        var options = new DialogOptions
        {
            MaxWidth = MaxWidth.ExtraSmall,
            FullWidth = true,
            DefaultFocus = enterIsYes ? DefaultFocus.LastChild : DefaultFocus.FirstChild,
        };
        var dialog = await dialogService.ShowAsync<ConfirmDialog>(title, parameters, options);
        var result = await dialog.Result;
        return result is { Canceled: false, Data: bool isYes } ? isYes : null;
    }
}
