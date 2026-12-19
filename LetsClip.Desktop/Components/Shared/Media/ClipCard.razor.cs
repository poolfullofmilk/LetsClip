using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ClipCard
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    [Parameter]
    public string? Query { get; set; }

    [Parameter]
    public required string Time { get; set; }

    [Parameter]
    public string? CardStyle { get; set; }

    [Parameter]
    public bool Arriving { get; set; }

    [Parameter]
    public bool Exporting { get; set; }

    [Parameter]
    public bool MakingPicture { get; set; }

    [Parameter]
    public EventCallback Open { get; set; }

    [Parameter]
    public EventCallback<string?> Rename { get; set; }

    [Parameter]
    public EventCallback Copy { get; set; }

    [Parameter]
    public EventCallback Duplicate { get; set; }

    [Parameter]
    public EventCallback Delete { get; set; }

    [Parameter]
    public bool HasChannel { get; set; }

    [Parameter]
    public EventCallback Discord { get; set; }

    [Parameter]
    public bool CanCloud { get; set; }

    [Parameter]
    public bool Uploads { get; set; }

    [Parameter]
    public string? OverLimit { get; set; }

    [Parameter]
    public EventCallback Cloud { get; set; }

    [Parameter]
    public EventCallback RemoveCloud { get; set; }

    [Parameter]
    public EventCallback Download { get; set; }

    [Parameter]
    public bool Working { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    private bool FillsCard =>
        Clip.Height > 0 && Math.Abs((Clip.Width * 9.0 / (Clip.Height * 16)) - 1) < 0.12;

    private object? _drawn;

    private ClipMenu? _menu;
    private ClipName? _title;

    private bool _sent;
    private bool _hovered;

    private IEnumerable<(string Label, string Value)> Facts
    {
        get
        {
            yield return ("Size", Formatter.FormatSize(Clip.SizeBytes));
            if (Clip.Width > 0)
            {
                yield return ("Resolution", Formatter.FormatResolution(Clip.Width, Clip.Height));
            }

            if (Clip.FrameRate > 0)
            {
                yield return ("Frame Rate", Formatter.FormatFrameRate(Clip.FrameRate));
            }
        }
    }

    private string Description =>
        string.Join(", ", Facts.Select(fact => $"{fact.Label} {fact.Value}"));

    private object Shown =>
        (
            Clip,
            Query,
            Time,
            CardStyle,
            Arriving,
            Exporting,
            MakingPicture,
            HasChannel,
            CanCloud,
            Uploads,
            OverLimit,
            Working,
            _sent,
            _hovered,
            Controller.GameNamed(Clip.Source)
        );

    private string DiscordText =>
        Uploads ? "Upload and Send"
        : _sent ? "Send to Discord Again"
        : "Send to Discord";

    private void CopyLink()
    {
        if (Clip.CloudLink is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
        }
    }

    private IEnumerable<ClipMenu.Step> Steps()
    {
        if (HasChannel)
        {
            yield return new(ClipMenu.Place.Send, DiscordText, Discord, Exporting);
        }

        if (Uploads)
        {
            yield return new(ClipMenu.Place.Upload, "Upload to Cloud", Cloud, Exporting);
        }

        if (OverLimit is { } limit)
        {
            yield return new(
                ClipMenu.Place.OverLimit,
                $"Over {limit} Cloud Limit",
                EventCallback.Factory.Create(this, () =>
                    Navigation.NavigateTo(Settings.SharingRoute)
                )
            );
        }

        yield return new(ClipMenu.Place.CopyFile, "Copy File", Copy);
        if (Clip.SharesLink)
        {
            yield return new(
                ClipMenu.Place.CopyLink,
                "Copy Link",
                EventCallback.Factory.Create(this, CopyLink)
            );
        }

        yield return new(
            ClipMenu.Place.Rename,
            "Rename",
            EventCallback.Factory.Create(this, () => _title?.Start()),
            Exporting
        );
        yield return Clip.IsCloudOnly
            ? new(ClipMenu.Place.Download, "Download to PC", Download)
            : new(ClipMenu.Place.Duplicate, "Duplicate", Duplicate, Exporting);
        if (Clip.CloudLink is not null && CanCloud)
        {
            yield return new(
                ClipMenu.Place.RemoveCloud,
                "Remove From Cloud",
                RemoveCloud,
                Exporting
            );
        }

        if (!Clip.IsCloudOnly)
        {
            yield return new(ClipMenu.Place.Delete, Clip.DeleteText, Delete, Exporting);
        }
    }

    private async Task ReadSentAsync(bool open)
    {
        if (open && HasChannel && !Uploads)
        {
            _sent = await Task.Run(IsSentAsync);
        }
    }

    private async Task<bool> IsSentAsync()
    {
        if (
            Controller.Settings.DiscordWebhook is not { } webhook
            || ClipLibrary.DetailsOf(Clip.Path)?.Uploaded is not { } uploaded
        )
        {
            return false;
        }

        if (Clip.SharesLink && Clip.CloudLink is { } link)
        {
            return uploaded == ClipExporter.LinkKeyOf(link, webhook);
        }

        try
        {
            return await MediaProbe.ProbeAsync(Clip.Path, CancellationToken.None) is { } media
                && uploaded
                    == ClipExporter.KeyOf(
                        new ExportChoice(
                            Clip,
                            media,
                            TrimRange.Whole(media.Duration),
                            new(),
                            true,
                            null
                        ),
                        webhook
                    );
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            return false;
        }
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
        {
            _drawn = Shown;
        }
    }

    protected override bool ShouldRender()
    {
        var shown = Shown;
        if (Equals(shown, _drawn))
        {
            return false;
        }

        _drawn = shown;
        return true;
    }
}
