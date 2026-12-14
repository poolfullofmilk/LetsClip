using System.Windows;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsShared.Desktop.Components;
using LetsShared.Desktop.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using MudBlazor;

namespace LetsClip.Desktop.Components.Layout;

public partial class MainLayout : IDisposable
{
    private static readonly TimeSpan s_turnWait = TimeSpan.FromMilliseconds(150);

    [Inject]
    public required DesktopShell Shell { get; set; }

    [Inject]
    public required IDialogService DialogService { get; set; }

    [Inject]
    public required CaptureController Controller { get; set; }

    [Inject]
    public required NavigationManager NavigationManager { get; set; }

    [Inject]
    public required IJSRuntime JavaScript { get; set; }

    private Task _changesClosed = Task.CompletedTask;
    private IDisposable? _leaving;

    protected override void OnInitialized()
    {
        Shell.UpdatesChanged += OnUpdatesChanged;
        _leaving = NavigationManager.RegisterLocationChangingHandler(TurnPageAsync);
    }

    private async ValueTask TurnPageAsync(LocationChangingContext context)
    {
        if (
            NavigationManager.ToAbsoluteUri(context.TargetLocation).ToString()
            == NavigationManager.Uri
        )
        {
            return;
        }

        try
        {
            await JavaScript.CallAsync("letsClip.turn").WaitAsync(s_turnWait);
        }
        catch (TimeoutException)
        {
            // A Resting Page Never Answers, The Way Stays Free
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Found While Hidden, Offered Once The Page Is Up
        if (firstRender)
        {
            await OfferUpdatesAsync();
        }
    }

    private void OnUpdatesChanged()
    {
        _ = InvokeAsync(async () =>
        {
            StateHasChanged();
            await OfferUpdatesAsync();
        });
    }

    private async Task OfferUpdatesAsync()
    {
        // The Last Update's Changes, Then Any Newer One Once Closed
        if (Shell.TakeChanges() is { } changes)
        {
            _changesClosed = ChangesDialog.ShowAsync(DialogService, changes);
        }

        await _changesClosed;
        if (Shell.TakeUnofferedUpdate() is { } release)
        {
            await OfferAsync(release);
        }
    }

    private Task OfferAsync(ReleaseInfo release)
    {
        return UpdateDialog.OfferAsync(
            DialogService,
            release,
            InstallAsync,
            "and recording starts again by itself"
        );
    }

    private async Task OfferByHandAsync(ReleaseInfo release)
    {
        // Asked By Hand, The Dialog Opens Even If Offered Before
        Shell.ReportUpdate(release, offered: true);
        await OfferAsync(release);
    }

    private static async Task<bool> InstallAsync(
        ReleaseInfo release,
        IProgress<(long Received, long Total)> progress
    )
    {
        // The Tray Downloads, Starts The New Exe And Exits
        if (Application.Current is App { Tray: { } tray })
        {
            await tray.InstallUpdateAsync(release, progress);
        }

        return true;
    }

    private string? EncoderText()
    {
        // What Records Now Or Last, Graphics Card Or CPU
        return Controller.Recorder.Encoder is { } encoder
            ? $"Records with {encoder.Name}{(encoder.GpuFrames ? " on the GPU" : "")}"
            : null;
    }

    public void Dispose()
    {
        _leaving?.Dispose();
        Shell.UpdatesChanged -= OnUpdatesChanged;
        GC.SuppressFinalize(this);
    }
}
