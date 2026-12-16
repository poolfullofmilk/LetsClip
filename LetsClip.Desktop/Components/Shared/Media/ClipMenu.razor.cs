using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ClipMenu
{
    public enum Place
    {
        // Sharing, The Most Done First Like The Editor's Button
        Send,
        Upload,
        OverLimit,
        CopyFile,
        CopyLink,

        // The Clip's File
        Save,
        Rename,
        Duplicate,
        Download,
        Restore,

        // Removals, In Red
        RemoveCloud,
        Delete,
    }

    public sealed record Step(Place Place, string Text, EventCallback Press, bool Disabled = false);

    // In Any Order, The Menu Puts Each In Its Place
    [Parameter]
    public required IEnumerable<Step> Steps { get; set; }

    // A Card's Details, Last Of The File's Own Steps
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    // One Of Them Runs, A Spinner Holds The Menu's Place
    [Parameter]
    public bool Working { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public EventCallback<bool> OpenChanged { get; set; }

    // Built On First Use, Most Cards Never Open Theirs
    private MudMenu? _menu;
    private bool _built;
    private MouseEventArgs? _opening;

    // Shared, Kept, Removed, A Line Between Them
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
        // What Follows Opens Over The Page, Not Over This Menu
        await (_menu?.CloseMenuAsync() ?? Task.CompletedTask);
        await step.Press.InvokeAsync();
    }

    public Task OpenAsync()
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
        // The Click That Built The Menu Opens It
        if (_opening is { } click && _menu is not null)
        {
            _opening = null;
            await _menu.OpenMenuAsync(click);
        }
    }
}
