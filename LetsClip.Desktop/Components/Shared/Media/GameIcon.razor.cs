using System.Collections.Concurrent;
using LetsClip.Desktop.Interop;
using Microsoft.AspNetCore.Components;

namespace LetsClip.Desktop.Components.Shared.Media;

public partial class GameIcon : IDisposable
{
    private static readonly ConcurrentDictionary<
        (string? Path, string? Name),
        Task<string>
    > s_urls = [];

    private static event Action? Renewed;

    [Parameter]
    public string? Path { get; set; }

    [Parameter]
    public string? Name { get; set; }

    [Parameter]
    public required string Fallback { get; set; }

    [Parameter]
    public int Size { get; set; } = 24;

    [Parameter]
    public string? Class { get; set; }

    private string _url = "";

    public static void Renew()
    {
        s_urls.Clear();
        Renewed?.Invoke();
    }

    protected override void OnInitialized()
    {
        Renewed += Redraw;
    }

    protected override Task OnParametersSetAsync()
    {
        _url = "";
        return ReadAsync();
    }

    private async Task ReadAsync()
    {
        var game = (Path, Name);
        var url = await s_urls.GetOrAdd(game, _ =>
            Task.Run(async () =>
                DesktopShell.ThumbnailUrl(await GameTile.FileAsync(game.Path, game.Name))
            )
        );
        if (game == (Path, Name))
        {
            _url = url;
        }
    }

    private void Redraw()
    {
        _ = InvokeAsync(async () =>
        {
            await ReadAsync();
            StateHasChanged();
        });
    }

    public void Dispose()
    {
        Renewed -= Redraw;
        GC.SuppressFinalize(this);
    }
}
