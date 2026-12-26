using LetsClip.Data.Helpers;
using LetsClip.Desktop.Components.Shared.Dialogs;
using LetsClip.Services.Integration;
using LetsClip.Services.Storage;
using LetsShared.Desktop.Interop;
using LetsShared.Look.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class DiscordAccount
{
    private static string? s_invite;

    private IReadOnlyList<(string Id, string Name)> _channels = [];
    private string? _listed;
    private bool _connecting;

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    private string? Link =>
        Controller.Settings.DiscordServer is { } server
            ? $"https://discord.com/channels/{server}/{Controller.Settings.DiscordChannel}"
            : null;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_listed == Controller.Settings.DiscordServer)
        {
            return;
        }

        _listed = Controller.Settings.DiscordServer;
        if (
            Controller.Settings is { DiscordBot: { } bot, DiscordServer: { } server }
            && await DiscordPost.ChannelsAsync(bot, server) is { } channels
        )
        {
            _channels = channels;
            PickChannel(Controller.Settings.DiscordChannel);
            StateHasChanged();
        }
    }

    private void PickChannel(string? picked)
    {
        var (id, name) = _channels.FirstOrDefault(channel => channel.Id == picked);
        Controller.UpdateSettings(settings =>
            settings with
            {
                DiscordChannel = id,
                DiscordChannelName = name,
            }
        );
    }

    private string? NameOf(string? id)
    {
        return id is null ? null : $"#{Controller.Settings.DiscordChannelName}";
    }

    private async Task ConnectAsync()
    {
        if (s_invite is { } invite)
        {
            Explorer.Open(invite);
            return;
        }

        if (_connecting)
        {
            return;
        }

        _connecting = true;
        try
        {
            var bot = Controller.Settings.DiscordBot
                ?? await DiscordDialog.AskTokenAsync(DialogService);
            if (bot is not null)
            {
                await ConnectAsync(bot);
            }
        }
        finally
        {
            (_connecting, s_invite) = (false, null);
        }
    }

    private async Task ConnectAsync(string bot)
    {
        var (server, name, problem) = await DiscordPost.ConnectAsync(bot, invite =>
        {
            s_invite = invite;
            StateHasChanged();
            Controller.UpdateSettings(settings => settings with { DiscordBot = bot });
            Explorer.Open(invite);
        });
        if (problem is not null)
        {
            Snackbar.Add(problem, Severity.Warning);
            return;
        }

        Controller.UpdateSettings(settings =>
            settings with
            {
                DiscordBot = bot,
                DiscordServer = server,
                DiscordServerName = name,
                DiscordLimit = SizeBudget.ServerLimit,
                DiscordRefused = null,
            }
        );
        Snackbar.Add("Connected to Discord", Severity.Success);
    }

    private void Disconnect()
    {
        var before = Controller.Settings;
        Controller.Exports.CancelAll(request => request?.Send is not null);
        Controller.UpdateSettings(settings => settings.WithDiscordOf(new()));
        Snackbar.AddUndo("Disconnected from Discord", () => ReconnectAsync(before));
    }

    private Task ReconnectAsync(UserSettings before)
    {
        Controller.UpdateSettings(settings =>
            settings.DiscordBot is null ? settings.WithDiscordOf(before) : settings
        );
        return Task.CompletedTask;
    }
}
