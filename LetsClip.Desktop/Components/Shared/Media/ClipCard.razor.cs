using System.ComponentModel;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsClip.Services.Integration;
using LetsClip.Services.Media;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using NLog;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class ClipCard
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly SemaphoreSlim s_painting = new(4, 4);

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
    public EventCallback Open { get; set; }

    [Parameter]
    public EventCallback<string?> Rename { get; set; }

    [Parameter]
    public EventCallback Copy { get; set; }

    [Parameter]
    public EventCallback Delete { get; set; }

    [Parameter]
    public EventCallback Discord { get; set; }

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

    private (string Path, DateTime Written) _asked;

    private bool _making;

    private string? Picture
    {
        get => Clip.ThumbnailPath ?? field;
        set;
    }

    private bool HasChannel => Controller.Settings.DiscordTarget is not null;

    private bool CanCloud => Controller.Settings.CloudToken is not null;

    private bool Uploads => CloudUpload.Takes(Clip, Controller.Settings);

    private bool FillsCard =>
        Clip.Height > 0 && Math.Abs((Clip.Width * 9.0 / (Clip.Height * 16)) - 1) < 0.12;

    private object? _drawn;

    private ClipMenu? _menu;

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

    private IEnumerable<(string Icon, Color Color, string Text)> Marks
    {
        get
        {
            if (!Clip.IsEdited)
            {
                yield return (Icons.Material.Rounded.EditOff, Color.Info, "Unedited");
            }

            if (Clip.SavedByVoice)
            {
                yield return (Icons.Material.Rounded.Mic, Color.Info, "Saved by Voice");
            }

            if (Clip.CloudLink is null)
            {
                yield break;
            }

            yield return Clip.IsCloudBehind
                ? (Icons.Material.Rounded.Cloud, Color.Warning, "Older Version in the Cloud")
                : (Icons.Material.Rounded.Cloud, Color.Info, "In the Cloud");
            if (!Clip.IsCloudOnly)
            {
                yield return (Icons.Material.Rounded.SaveAlt, Color.Info, "On This PC");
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
            Picture,
            _making,
            HasChannel,
            CanCloud,
            Uploads,
            Working,
            _sent,
            _hovered,
            Controller.GameNamed(Clip.Source)
        );

    private string DiscordText =>
        Uploads ? "Upload and Send"
        : _sent ? "Send to Discord Again"
        : "Send to Discord";

    private IEnumerable<ClipMenu.Step> Steps()
    {
        if (HasChannel)
        {
            yield return new(ClipMenu.Place.Send, DiscordText, Discord);
        }

        if (Uploads)
        {
            yield return new(ClipMenu.Place.Upload, "Upload to Cloud", Cloud);
        }

        yield return new(ClipMenu.Place.CopyFile, "Copy File", Copy);
        if (Clip.SharesLink)
        {
            yield return new(
                ClipMenu.Place.CopyLink,
                "Copy Link",
                EventCallback.Factory.Create(this, () => DesktopShell.CopyLink(Clip, Snackbar))
            );
        }

        if (Clip.IsCloudOnly)
        {
            yield return new(ClipMenu.Place.Download, "Download to PC", Download);
        }

        yield return new(ClipMenu.Place.Details, "Details", default);
        if (Clip.CloudLink is not null && CanCloud)
        {
            yield return new(ClipMenu.Place.RemoveCloud, "Remove From Cloud", RemoveCloud);
        }

        if (!Clip.IsCloudOnly)
        {
            yield return new(ClipMenu.Place.Delete, Clip.DeleteText, Delete);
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
            Controller.Settings.DiscordTarget is not { } target
            || ClipLibrary.DetailsOf(Clip.Path)?.Uploaded is not { } uploaded
        )
        {
            return false;
        }

        if (Clip.SharesLink && Clip.CloudLink is { } link)
        {
            return uploaded == ClipExporter.LinkKeyOf(link, target.Channel);
        }

        try
        {
            return await MediaProbe.ProbeAsync(Clip.Path, CancellationToken.None) is { } media
                && uploaded
                    == ClipExporter.KeyOf(
                        new ExportChoice(Clip, media, TrimRange.Whole(media.Duration), new(), true),
                        target.Channel
                    );
        }
        catch (Exception exception) when (exception is TimeoutException or Win32Exception)
        {
            return false;
        }
    }

    protected override void OnParametersSet()
    {
        if (Clip.ThumbnailPath is null && _asked != (Clip.Path, Clip.WrittenUtc))
        {
            _ = MakePictureAsync();
        }

        _drawn ??= Shown;
    }

    private async Task MakePictureAsync()
    {
        var (path, duration) = (Clip.Path, Clip.Duration);
        var asked = _asked = (path, Clip.WrittenUtc);
        (Picture, _making) = (null, true);
        string? made = null;
        await s_painting.WaitAsync();
        try
        {
            made = await Task.Run(() => ClipLibrary.ThumbnailAsync(path, duration));
        }
        catch (Exception exception)
        {
            s_logger.Warn($"Failed To Make A Picture: Error={exception.GetType().Name}");
        }
        finally
        {
            s_painting.Release();
        }

        if (asked == _asked)
        {
            (Picture, _making) = (made, false);
            StateHasChanged();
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
