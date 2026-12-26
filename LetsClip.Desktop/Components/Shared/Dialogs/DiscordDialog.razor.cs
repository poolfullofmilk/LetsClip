using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public sealed partial class DiscordDialog
{
    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    private string? Token { get; set; }

    public static async Task<string?> AskTokenAsync(IDialogService dialogService)
    {
        var dialog = await dialogService.ShowAsync<DiscordDialog>(
            "Connect Discord",
            new DialogOptions
            {
                MaxWidth = MaxWidth.ExtraSmall,
                FullWidth = true,
                DefaultFocus = DefaultFocus.None,
            }
        );
        return (await dialog.Result)?.Data as string;
    }

    private void Connect()
    {
        if (!string.IsNullOrWhiteSpace(Token))
        {
            MudDialog.Close(Token.Trim());
        }
    }

    private void OnKeyDown(KeyboardEventArgs key)
    {
        if (key.Key == "Enter")
        {
            Connect();
        }
    }
}
