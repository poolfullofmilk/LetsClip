using System.Diagnostics;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class DiscordChannel
{
    private static readonly TimeSpan s_doubleClick = TimeSpan.FromMilliseconds(600);

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private long _disconnectedAt;

    protected override async Task OnInitializedAsync()
    {
        if (DiscordPost.SignIn.Running is { } running)
        {
            await running;
        }
    }

    private async Task SignInAsync()
    {
        if (Stopwatch.GetElapsedTime(_disconnectedAt) < s_doubleClick)
        {
            return;
        }

        var again = DiscordPost.SignIn.Running is not null;
        var signIn = DiscordPost.SignIn.StartAsync();
        var signedIn = await signIn;
        if (again)
        {
            return;
        }

        if (signedIn is not var (webhook, server, channel))
        {
            Snackbar.Add("Connecting did not finish this time", Severity.Warning);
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

        _disconnectedAt = Stopwatch.GetTimestamp();
        var before = Controller.Settings;
        Controller.UpdateSettings(settings =>
            settings with
            {
                DiscordWebhook = null,
                DiscordChannel = null,
                DiscordChannelUrl = null,
                DiscordLimit = SizeBudget.ServerLimit,
                DiscordRefused = null,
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
                }
        );
        return Task.CompletedTask;
    }
}
