using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ClipMenu
{
    public enum Place
    {
        Send,
        Upload,
        OverLimit,
        CopyFile,
        CopyLink,

        Save,
        Rename,
        Duplicate,
        Download,
        Restore,

        RemoveCloud,
        Delete,
    }

    public sealed record Step(Place Place, string Text, EventCallback Press, bool Disabled = false);

    [Parameter]
    public required IEnumerable<Step> Steps { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public bool Working { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback<bool> OpenChanged { get; set; }

    private MudMenu? _menu;
    private bool _built;
    private MouseEventArgs? _opening;

    private IEnumerable<IGrouping<Place, Step>> Parts =>
        Steps
            .OrderBy(step => step.Place)
            .GroupBy(step =>
                step.Place >= Place.RemoveCloud ? Place.RemoveCloud
                : step.Place >= Place.Save ? Place.Save
                : Place.Send
            );

    public static string IconOf(Place place)
    {
        return place switch
        {
            Place.Send => Icons.Material.Rounded.Send,
            Place.Upload => Icons.Material.Rounded.CloudUpload,
            Place.OverLimit => Icons.Material.Rounded.Warning,
            Place.CopyFile => Icons.Material.Rounded.ContentCopy,
            Place.CopyLink => Icons.Material.Rounded.Link,
            Place.Save => Icons.Material.Rounded.Save,
            Place.Rename => Icons.Material.Rounded.DriveFileRenameOutline,
            Place.Duplicate => Icons.Material.Rounded.FileCopy,
            Place.Download => Icons.Material.Rounded.Download,
            Place.Restore => Icons.Material.Rounded.Restore,
            Place.RemoveCloud => Icons.Material.Rounded.CloudOff,
            _ => Icons.Material.Rounded.Delete,
        };
    }

    private static Color ColorOf(Place place)
    {
        return place >= Place.RemoveCloud ? Color.Error
            : place == Place.OverLimit ? Color.Warning
            : Color.Inherit;
    }

    private async Task PressAsync(Step step)
    {
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);
        await step.Press.InvokeAsync();
    }

    public Task OpenAsync()
    {
        if (Working)
        {
            return Task.CompletedTask;
        }

        if (_menu is not null)
        {
            return _menu.OpenMenuAsync(EventArgs.Empty);
        }

        Build(new MouseEventArgs());
        StateHasChanged();
        return Task.CompletedTask;
    }

    private void Build(MouseEventArgs click)
    {
        (_built, _opening) = (true, click);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_opening is { } click && _menu is not null)
        {
            _opening = null;
            await _menu.OpenMenuAsync(click);
        }
    }
}
