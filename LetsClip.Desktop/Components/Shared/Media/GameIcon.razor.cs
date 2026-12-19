using System.Collections.Concurrent;
using LetsClip.Desktop.Interop;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class GameIcon
{
    private static readonly ConcurrentDictionary<string, Task<string>> s_urls =
    [
        with(StringComparer.OrdinalIgnoreCase),
    ];

    [Parameter]
    public string? Path { get; set; }

    [Parameter]
    public required string Fallback { get; set; }

    [Parameter]
    public int Size { get; set; } = 24;

    [Parameter]
    public string? Class { get; set; }

    private string _url = "";

    protected override async Task OnParametersSetAsync()
    {
        var path = Path;
        var reading = s_urls.GetOrAdd(path ?? "", _ =>
            Task.Run(() => DesktopShell.ThumbnailUrl(DesktopShell.IconFile(path)))
        );
        if (!reading.IsCompleted)
        {
            _url = "";
        }

        var url = await reading;
        if (path == Path)
        {
            _url = url;
        }
    }
}
