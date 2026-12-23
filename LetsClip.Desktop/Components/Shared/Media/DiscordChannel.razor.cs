using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using LetsShared.Desktop.Interop;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class DiscordChannel
{
    private static Task s_joining = Task.CompletedTask;
    private static string? s_invite;

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    protected override async Task OnInitializedAsync()
    {
        if (DiscordPost.SignIn.Running is { } running)
        {
            await running;
        }

        if (IsJoining)
        {
            await s_joining;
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
        {
            var joined =
                settings.SoundboardServer is { } known && known == DiscordPost.ServerOf(channel);
            return settings with
            {
                DiscordWebhook = webhook,
                DiscordChannel = server ?? "Connected",
                DiscordChannelUrl = channel,
                DiscordLimit = SizeBudget.ServerLimit,
                DiscordRefused = null,
                SoundboardBot = joined ? settings.SoundboardBot : null,
                SoundboardServer = joined ? settings.SoundboardServer : null,
            };
        });
        Snackbar.Add("Clips can be sent to Discord now", Severity.Success);
    }

    private bool IsGone =>
        Controller.Settings is { DiscordWebhook: null, DiscordChannel: not null };

    private bool HasSoundboard =>
        Controller.Settings is { SoundboardBot: not null, SoundboardServer: not null };

    private bool IsSoundboardGone =>
        Controller.Settings is { SoundboardBot: null, SoundboardServer: not null };

    private static bool IsJoining => !s_joining.IsCompleted;

    private static bool IsWaiting => s_invite is not null;

    private async Task ConnectSoundboardAsync()
    {
        if (IsJoining)
        {
            if (s_invite is { } invite)
            {
                Explorer.Open(invite);
            }

            return;
        }

        var settings = Controller.Settings;
        if (
            settings.DiscordWebhook is { } webhook
            && (settings.SoundboardBot ?? await SoundboardDialog.AskAsync(DialogService)) is { } bot
        )
        {
            s_joining = JoinAsync(bot, settings.DiscordChannelUrl, webhook);
            await s_joining;
        }
    }

    private async Task JoinAsync(string bot, string? channel, string webhook)
    {
        var (server, invite, problem) = await DiscordPost.InviteAsync(bot, channel, webhook);
        if (problem is not null)
        {
            Snackbar.Add(problem, Severity.Warning);
        }

        if (server is null || invite is null)
        {
            return;
        }

        Controller.UpdateSettings(settings =>
            settings with
            {
                SoundboardBot = bot,
                SoundboardServer = null,
            }
        );
        s_invite = invite;
        StateHasChanged();
        try
        {
            Explorer.Open(invite);
            if (!await DiscordPost.JoinedAsync(bot, server))
            {
                return;
            }
        }
        finally
        {
            s_invite = null;
        }

        Controller.UpdateSettings(settings =>
            settings.SoundboardBot == bot ? settings with { SoundboardServer = server } : settings
        );
        if (HasSoundboard)
        {
            Snackbar.Add("Sounds can be added to the soundboard now", Severity.Success);
        }
    }

    private void DisconnectSoundboard()
    {
        var before = Controller.Settings;
        Controller.UpdateSettings(settings =>
            settings with
            {
                SoundboardBot = null,
                SoundboardServer = null,
            }
        );
        Snackbar.AddUndo("Disconnected from the soundboard", () =>
        {
            Controller.UpdateSettings(settings =>
                settings.SoundboardBot is not null
                || settings.DiscordWebhook != before.DiscordWebhook
                    ? settings
                    : settings with
                    {
                        SoundboardBot = before.SoundboardBot,
                        SoundboardServer = before.SoundboardServer,
                    }
            );
            return Task.CompletedTask;
        });
    }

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
