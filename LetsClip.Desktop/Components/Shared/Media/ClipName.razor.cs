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
    public string? Query { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public bool AsField { get; set; }

    [Parameter]
    public EventCallback<string?> Renamed { get; set; }

    private MudTextField<string>? _field;
    private bool _editing;
    private bool _focus;
    private string _name = "";
    private string? _saved;

    protected override void OnParametersSet()
    {
        if (AsField && !_editing)
        {
            _name = Clip.Title;
        }
    }

    private void Start()
    {
        if (!Disabled)
        {
            (_name, _editing, _focus) = (Clip.Title, true, true);
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focus && _field is { } field)
        {
            _focus = false;
            await field.FocusAsync();
        }
    }

    private void Type(string? name)
    {
        (_name, _editing) = (name ?? "", true);
    }

    private async Task OnKeyDownAsync(KeyboardEventArgs key)
    {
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
        if (AsField && _field is { } field)
        {
            await field.BlurAsync();
        }
    }

    private async Task SaveAsync()
    {
        if (!_editing)
        {
            return;
        }

        _editing = false;
        var title = Clip.CustomTitleFrom(_name);
        if (title != Clip.CustomTitle)
        {
            var saved = _saved = title ?? Clip.DefaultTitle;
            await Renamed.InvokeAsync(title);
            if (_saved == saved)
            {
                _saved = null;
            }

            return;
        }

        _name = Clip.Title;
    }
}
