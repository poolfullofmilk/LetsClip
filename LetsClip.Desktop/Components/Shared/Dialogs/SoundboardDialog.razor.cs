using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public partial class SoundboardDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    private string? _token;

    public static async Task<string?> AskAsync(IDialogService dialogService)
    {
        var dialog = await dialogService.ShowAsync<SoundboardDialog>(
            "Connect Soundboard",
            new DialogOptions
            {
                MaxWidth = MaxWidth.ExtraSmall,
                FullWidth = true,
                DefaultFocus = DefaultFocus.None,
            }
        );
        return await dialog.Result is { Canceled: false, Data: string token } ? token : null;
    }

    private void Connect()
    {
        if (!string.IsNullOrWhiteSpace(_token))
        {
            MudDialog.Close(DialogResult.Ok(_token.Trim()));
        }
    }

    private void Key(KeyboardEventArgs pressed)
    {
        if (pressed.Key == "Enter")
        {
            Connect();
        }
    }
}
