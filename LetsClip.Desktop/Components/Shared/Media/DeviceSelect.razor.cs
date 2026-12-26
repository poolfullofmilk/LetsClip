using LetsClip.Data.ViewModels;
using LetsClip.Services.Capture;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public sealed partial class DeviceSelect
{
    [Parameter]
    public required IReadOnlyList<AudioDeviceInfo>? Devices { get; set; }

    [Parameter]
    public required string SavedId { get; set; }

    [Parameter]
    public EventCallback<string?> ValueChanged { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    private IReadOnlyList<AudioDeviceInfo> Listed => Devices ?? [];

    private string Shown =>
        Listed.Any(device => device.Id == SavedId) ? SavedId : AudioDevices.AutomaticId;

    private string? Detail =>
        Disabled && Devices is not [] ? "Not Used"
        : Listed.FirstOrDefault(device => device.Id == SavedId) is { } picked ? picked.Adapter
        : Listed.FirstOrDefault(device => device.IsDefault) is { } followed
            ? followed.Adapter ?? followed.Name
        : null;

    private string LabelOf(string? id)
    {
        return Devices is []
            ? "No Microphone Detected"
            : Listed.FirstOrDefault(device => device.Id == id)?.Name ?? "Automatic";
    }

    private bool IsChecked(string id)
    {
        return id == Shown
            || (
                Shown == AudioDevices.AutomaticId
                && Listed.Any(device => device.Id == id && device.IsDefault)
            );
    }
}
