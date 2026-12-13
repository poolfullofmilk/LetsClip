using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsClip.Desktop.Components.Pages;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Integration;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ClipCard
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    [Parameter]
    public string? Query { get; set; }

    // Today And Yesterday Read At A Time, Else The Date
    [Parameter]
    public required string Time { get; set; }

    [Parameter]
    public string? CardStyle { get; set; }

    [Parameter]
    public bool Exporting { get; set; }

    [Parameter]
    public bool MakingPicture { get; set; }

    [Parameter]
    public EventCallback Open { get; set; }

    [Parameter]
    public EventCallback<string?> Rename { get; set; }

    [Parameter]
    public EventCallback Duplicate { get; set; }

    [Parameter]
    public EventCallback Delete { get; set; }

    // A Discord Channel Is Connected
    [Parameter]
    public bool HasChannel { get; set; }

    [Parameter]
    public EventCallback Discord { get; set; }

    // Signed In To The Cloud
    [Parameter]
    public bool CanCloud { get; set; }

    // The Cloud Takes It, Discord Then Gets Its Link
    [Parameter]
    public bool Uploads { get; set; }

    // The Cloud's Limit, Only When It Keeps The Clip Here
    [Parameter]
    public string? OverLimit { get; set; }

    [Parameter]
    public EventCallback Cloud { get; set; }

    [Parameter]
    public EventCallback RemoveCloud { get; set; }

    [Parameter]
    public EventCallback Download { get; set; }

    // Downloading Or Renaming, Its Menu Waits
    [Parameter]
    public bool Working { get; set; }

    [Inject]
    public required ISnackbar Snackbar { get; set; }

    [Inject]
    public required NavigationManager Navigation { get; set; }

    private object? _drawn;

    // Built On First Use, Most Cards Never Open Their Menu
    private MudMenu? _menu;
    private ClipName? _title;
    private bool _menuBuilt;
    private MouseEventArgs? _opening;

    private IEnumerable<(string Label, string Value)> Facts
    {
        get
        {
            // The Editor's Order, Old Metadata May Lack Some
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

    // Screen Readers Hear The Facts
    private string Description =>
        string.Join(", ", Facts.Select(fact => $"{fact.Label} {fact.Value}"));

    private object Shown =>
        (
            Clip,
            Query,
            Time,
            CardStyle,
            Exporting,
            MakingPicture,
            HasChannel,
            CanCloud,
            Uploads,
            OverLimit,
            Working,
            _menuBuilt
        );

    private void CopyLink()
    {
        if (Clip.CloudLink is { } link)
        {
            DesktopShell.Copy(link, CloudUpload.CopiedText, Snackbar);
        }
    }

    private void OpenCloudSettings()
    {
        Navigation.NavigateTo(Settings.SavingRoute);
    }

    private async Task CloseMenuAsync()
    {
        // What Follows Opens Over The Page, Not Over This Menu
        if (_menu is not null)
        {
            await _menu.CloseMenuAsync();
        }
    }

    private async Task CloseMenuThenAsync(EventCallback action)
    {
        await CloseMenuAsync();
        await action.InvokeAsync();
    }

    private async Task RenameAsync()
    {
        await CloseMenuAsync();
        _title?.Start();
    }

    private void BuildMenu(MouseEventArgs click)
    {
        (_menuBuilt, _opening) = (true, click);
    }

    private Task OpenMenuAsync()
    {
        if (Working)
        {
            return Task.CompletedTask;
        }

        // A Right Click Opens What The More Button Opens
        if (_menu is not null)
        {
            return _menu.OpenMenuAsync(EventArgs.Empty);
        }

        BuildMenu(new MouseEventArgs());
        return Task.CompletedTask;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _drawn = Shown;
        }

        // The Click That Built The Menu Opens It
        if (_opening is { } click && _menu is not null)
        {
            _opening = null;
            await _menu.OpenMenuAsync(click);
        }
    }

    protected override bool ShouldRender()
    {
        // Only A Card Whose Own Values Changed Draws Again
        var shown = Shown;
        if (Equals(shown, _drawn))
        {
            return false;
        }

        _drawn = shown;
        return true;
    }
}
