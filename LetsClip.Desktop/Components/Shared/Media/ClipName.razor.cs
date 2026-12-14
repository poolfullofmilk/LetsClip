using LetsClip.Data.ViewModels;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class ClipName
{
    [Parameter]
    public required ClipInfo Clip { get; set; }

    [Parameter]
    public Typo Typo { get; set; }

    [Parameter]
    public string? Class { get; set; }

    // Marked In The Name While Searching
    [Parameter]
    public string? Query { get; set; }

    // Exporting Or Busy, The Name Waits
    [Parameter]
    public bool Disabled { get; set; }

    // The Editor's Name Is A Field Throughout, A Card's While Typed
    [Parameter]
    public bool AsField { get; set; }

    // The New Name, Null For The Default
    [Parameter]
    public EventCallback<string?> Renamed { get; set; }

    private MudTextField<string>? _field;
    private bool _editing;
    private bool _focus;
    private string _name = "";

    protected override void OnParametersSet()
    {
        // Untouched, The Field Shows The Name As It Is Now
        if (AsField && !_editing)
        {
            _name = Clip.Title;
        }
    }

    public void Start()
    {
        // The Name It Shows, Selected To Type Over
        if (!Disabled)
        {
            (_name, _editing, _focus) = (Clip.Title, true, true);
            _ = InvokeAsync(StateHasChanged);
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focus && _field is { } field)
        {
            _focus = false;
            await field.FocusAsync();
            await field.SelectAsync();
        }
    }

    private void Type(string? name)
    {
        (_name, _editing) = (name ?? "", true);
    }

    private async Task KeyAsync(KeyboardEventArgs key)
    {
        // Enter Saves Once The Last Letter Landed, Escape Cancels
        if (key.Key == "Enter")
        {
            await Task.Yield();
            await SaveAsync();
            await LeaveAsync();
        }
        else if (key.Key == "Escape")
        {
            (_name, _editing) = (Clip.Title, false);
            await LeaveAsync();
        }
    }

    private async Task LeaveAsync()
    {
        // A Field Kept On Screen Lets Go, Saved Or Not
        if (AsField && _field is { } field)
        {
            await field.BlurAsync();
        }
    }

    private async Task SaveAsync()
    {
        // Leaving The Field Saves Too, Only Once
        if (!_editing)
        {
            return;
        }

        _editing = false;
        var title = Clip.CustomTitleFrom(_name);
        if (title != Clip.CustomTitle)
        {
            await Renamed.InvokeAsync(title);
            return;
        }

        // Unchanged, Spaces Typed Around It Go
        _name = Clip.Title;
    }
}
