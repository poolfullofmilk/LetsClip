using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class DiscordChannel
{
    [Inject]
    public required ISnackbar Snackbar { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (DiscordPost.SignIn.Running is { } running)
        {
            await running;
        }
    }

    private async Task SignInAsync()
    {
        var again = DiscordPost.SignIn.Running is not null;
        var signIn = DiscordPost.SignIn.StartAsync();
        var signedIn = await signIn;
        if (again)
        {
            return;
        }

        if (signedIn is not var (webhook, server, channel))
        {
            Snackbar.Add(NetworkTrouble.UnfinishedSignIn, Severity.Warning);
            return;
        }

        Controller.UpdateSettings(settings =>
            settings with
            {
                DiscordWebhook = webhook,
                DiscordChannel = server ?? "Connected",
                DiscordChannelUrl = channel,
                DiscordLimit = SizeBudget.ServerLimit,
                DiscordRefused = null,
                SoundboardServer =
                    settings.SoundboardServer == DiscordPost.ServerOf(channel)
                        ? settings.SoundboardServer
                        : null,
            }
        );
        Snackbar.Add("Clips can be sent to Discord now", Severity.Success);
    }

    private bool IsGone =>
        Controller.Settings is { DiscordWebhook: null, DiscordChannel: not null };

    private void Disconnect()
    {
        var webhook = Controller.Settings.DiscordWebhook;
        if (webhook is not null)
        {
            Controller.Exports.CancelSends(webhook, running: true);
        }

        var before = Controller.Settings;
        Controller.UpdateSettings(settings =>
            settings with
            {
                DiscordWebhook = null,
                DiscordChannel = null,
                DiscordChannelUrl = null,
                DiscordLimit = SizeBudget.ServerLimit,
                DiscordRefused = null,
                SoundboardBot = null,
                SoundboardServer = null,
            }
        );
        var undo = Snackbar.AddUndo("Disconnected from Discord", () => Reconnect(before));
        if (webhook is null)
        {
            return;
        }

        if (undo is null)
        {
            _ = DiscordPost.RemoveAsync(webhook);
            return;
        }

        undo.OnClose += closed =>
        {
            if (Controller.Settings.DiscordWebhook != webhook)
            {
                _ = DiscordPost.RemoveAsync(webhook);
            }
        };
    }

    private Task Reconnect(UserSettings before)
    {
        Controller.UpdateSettings(settings =>
            settings.DiscordWebhook is not null
                ? settings
                : settings with
                {
                    DiscordWebhook = before.DiscordWebhook,
                    DiscordChannel = before.DiscordChannel,
                    DiscordChannelUrl = before.DiscordChannelUrl,
                    DiscordLimit = before.DiscordLimit,
                    DiscordRefused = before.DiscordRefused,
                    SoundboardBot = before.SoundboardBot,
                    SoundboardServer = before.SoundboardServer,
                }
        );
        return Task.CompletedTask;
    }
}
