using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsShared.Desktop.Interop;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Dialogs;

public partial class SoundboardDialog : IDisposable
{
    private readonly CancellationTokenSource _closed = new();
    private string? _invite;
    private bool _connecting;

    [CascadingParameter]
    public required IMudDialogInstance MudDialog { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private string? Token { get; set; }

    private string? Bot =>
        Controller.Settings.SoundboardBot
        ?? (string.IsNullOrWhiteSpace(Token) ? null : Token.Trim());

    public static async Task<bool> ConnectAsync(IDialogService dialogService)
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
        return await dialog.Result is { Canceled: false };
    }

    private async Task ConnectAsync()
    {
        if (_invite is not null)
        {
            Explorer.Open(_invite);
            return;
        }

        if (
            _connecting
            || Bot is not { } bot
            || Controller.Settings is not { DiscordWebhook: { } webhook } settings
        )
        {
            return;
        }

        _connecting = true;
        try
        {
            var (server, invite, problem) = await DiscordPost.InviteAsync(
                bot,
                settings.DiscordChannelUrl,
                webhook,
                _closed.Token
            );
            if (server is null)
            {
                Snackbar.Add(problem ?? DiscordPost.Unreachable, Severity.Warning);
                return;
            }

            Controller.UpdateSettings(stored => stored with { SoundboardBot = bot });
            if (invite is not null)
            {
                _invite = invite;
                StateHasChanged();
                Explorer.Open(invite);
                if (!await DiscordPost.JoinedAsync(bot, server, _closed.Token))
                {
                    Snackbar.Add(NetworkTrouble.UnfinishedSignIn, Severity.Warning);
                    return;
                }
            }

            Controller.UpdateSettings(stored => stored with { SoundboardServer = server });
            MudDialog.Close();
        }
        catch (OperationCanceledException) { }
        finally
        {
            (_connecting, _invite) = (false, null);
        }
    }

    private async Task OnKeyDownAsync(KeyboardEventArgs key)
    {
        if (key.Key == "Enter")
        {
            await ConnectAsync();
        }
    }

    public void Dispose()
    {
        _closed.Cancel();
        _closed.Dispose();
        GC.SuppressFinalize(this);
    }
}
