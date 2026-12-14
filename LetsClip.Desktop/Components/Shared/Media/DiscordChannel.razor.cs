using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Shared.Common;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class DiscordChannel
{
    // Disconnect Double Clicked Lands Its Second Click On Connect
    private static readonly TimeSpan s_doubleClick = TimeSpan.FromMilliseconds(600);

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private long _disconnectedAt;

    // As It Was Connected, For Undo
    private UserSettings? _before;
    private bool _open;
    private string? _link;

    // Asking Discord, The Button Waits
    private bool Connecting { get; set; }

    // Any Text, A Wrong Link Is Answered, Never Asked Twice
    private bool CanConnect => !Connecting && !string.IsNullOrWhiteSpace(_link);

    protected override async Task OnInitializedAsync()
    {
        // Back While The Browser Is Open, Shown Once Done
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

        // Pressed Again It Reopens, The First Says The Rest
        var again = DiscordPost.SignIn.Running is not null;
        var signIn = DiscordPost.SignIn.StartAsync();
        var signedIn = await signIn;
        if (again)
        {
            return;
        }

        if (signedIn is not var (webhook, channel))
        {
            Snackbar.Add("Connecting did not finish, try again", Severity.Warning);
            return;
        }

        // Its Webhook Is Named LetsClip, No Channel's Name
        Connect(webhook, "Connected", channel);
    }

    private void Open()
    {
        if (Stopwatch.GetElapsedTime(_disconnectedAt) >= s_doubleClick)
        {
            (_link, _open) = (null, true);
        }
    }

    private void Close()
    {
        _open = false;
    }

    private async Task KeyAsync(KeyboardEventArgs key)
    {
        // The Pasted Link Lands Before Enter Reads It
        await Task.Yield();
        if (key.Key == "Enter" && CanConnect)
        {
            await ConnectAsync();
        }
    }

    private async Task ConnectAsync()
    {
        // Discord Names The Webhook, Proving The Link Works
        var webhook = DiscordPost.WebhookOf(_link);
        Connecting = true;
        (string Name, string? Channel)? named = null;
        var reached = true;
        try
        {
            named = webhook is null
                ? null
                : await Task.Run(() => DiscordPost.NameOfAsync(webhook, CancellationToken.None));
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Offline Or Discord Stumbling, Not The Link's Fault
            reached = false;
        }
        finally
        {
            Connecting = false;
        }

        if (named is not var (name, channel))
        {
            Snackbar.Add(
                reached
                    ? "This link did not work, copy it again from Discord"
                    : "Discord could not be reached, try again",
                Severity.Warning
            );
            return;
        }

        _open = false;
        Connect(webhook, name, channel);
    }

    private void Connect(string? webhook, string name, string? channel)
    {
        Controller.UpdateSettings(settings =>
            settings with
            {
                DiscordWebhook = webhook,
                DiscordChannel = name,
                DiscordChannelUrl = channel,
                DiscordLimit = SizeBudget.ServerLimit,
                DiscordRefused = null,
            }
        );
        Snackbar.Add("Connected, clips can be sent there", Severity.Success);
    }

    // Refused By Discord, Never The Person's Own Disconnect
    private bool IsGone =>
        Controller.Settings is { DiscordWebhook: null, DiscordChannel: not null };

    private void Disconnect()
    {
        // Unlinked, So Nothing Waiting Or Running Goes There
        if (Controller.Settings.DiscordWebhook is { } webhook)
        {
            Controller.Exports.CancelSends(webhook, running: true);
        }

        _disconnectedAt = Stopwatch.GetTimestamp();
        _before = Controller.Settings;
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
        Snackbar.AddUndo("Disconnected from Discord", Reconnect);
    }

    private Task Reconnect()
    {
        // A Channel Connected Meanwhile Stays
        if (_before is { } before)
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
        }

        return Task.CompletedTask;
    }
}
