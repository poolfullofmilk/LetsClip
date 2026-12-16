using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsShared.Desktop.Updates;
using Microsoft.Win32;
using MudBlazor;
using NLog;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace LetsClip.Desktop.Interop;

public sealed class DesktopShell
{
    // Virtual Hosts For Local Media, .example Never Reaches The Web
    public const string ClipsHost = "clips.letsclip.example";
    public const string ThumbnailsHost = "thumbs.letsclip.example";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    public const string FileCopied = "Copied and ready to paste anywhere";

    // What A Copy Says When It Could Not Happen
    private const string Moved = "The clip could not be copied and may have moved";
    private const string Busy = "The clipboard is busy right now";

    // A Picked Monitor Stays Outlined This Long
    private static readonly TimeSpan s_flashTime = TimeSpan.FromSeconds(1.5);

    private readonly List<MonitorOverlay> _overlays = [];
    private MonitorOverlay? _flash;
    private DispatcherTimer? _flashTimer;
    private bool _updateOffered;

    public event Action? HotkeyChanged;

    // Tray Tells How A Hidden Copy Or Upload Ended
    public event Action<string, string?, bool>? Announced;

    public event Action? UpdatesChanged;

    // Closed To The Tray, The Editor Is Left
    public event Action? WindowClosed;

    // Disconnected, The Page's Cache Drops What It Streamed
    public event Action? CloudLeft;

    public string? HotkeyProblem { get; private set; }

    public string HotkeyText { get; private set; } = Hotkey.Default.ToString();

    // Newest Release Found, Its Red Dot Stays Until Restart
    public ReleaseInfo? AvailableUpdate { get; private set; }

    // Its Own Plain Window For The Hotkey, A Tray Start Builds None
    public WindowMessages Messages { get; } = new();

    // What The Last Update Brought, Shown Once The Window Opens
    private IReadOnlyList<string>? _changes;

    #region Updates
    public void ReportUpdate(ReleaseInfo release, bool offered = false)
    {
        // A Newer Release Replaces The Known One, Offered Again
        if (AvailableUpdate is null || release.Version > AvailableUpdate.Version)
        {
            (AvailableUpdate, _updateOffered) = (release, false);
        }

        _updateOffered |= offered;
        UpdatesChanged?.Invoke();
    }

    public void ReportChanges(IReadOnlyList<string> changes)
    {
        _changes = changes;
        UpdatesChanged?.Invoke();
    }

    public IReadOnlyList<string>? TakeChanges()
    {
        // Once, However Often The Page Rebuilds
        return Interlocked.Exchange(ref _changes, null);
    }

    public ReleaseInfo? TakeUnofferedUpdate()
    {
        // One Dialog Per Release, However Often The Page Rebuilds
        if (AvailableUpdate is not { } release || _updateOffered)
        {
            return null;
        }

        _updateOffered = true;
        return release;
    }
    #endregion

    public void ReportClosed()
    {
        WindowClosed?.Invoke();
    }

    public void ReportCloudLeft()
    {
        CloudLeft?.Invoke();
    }

    public void Announce(string title, string? detail, bool isProblem)
    {
        Announced?.Invoke(title, detail, isProblem);
    }

    #region Hotkey
    public bool ApplyHotkey(Hotkey hotkey)
    {
        HotkeyText = hotkey.ToString();
        var registered = Messages.RegisterHotkey(hotkey);

        // Another App Holding The Keys Is Said Plainly
        HotkeyProblem = registered
            ? null
            : $"{HotkeyText} is taken by another app so pick other keys";
        if (!registered)
        {
            s_logger.Warn($"Failed To Register A Hotkey: Hotkey={HotkeyText}, Reason=Taken");
        }

        HotkeyChanged?.Invoke();
        return registered;
    }

    public void PauseHotkey()
    {
        // New Keys Pressed In Settings Must Reach The Page
        Messages.UnregisterHotkey();
    }
    #endregion

    #region Monitors
    public void ShowMonitors(IEnumerable<MonitorInfo> monitors, MonitorInfo? chosen)
    {
        // While The List Is Open, Every Monitor Shows Its Name
        HideMonitors();
        CloseFlash();
        foreach (var monitor in monitors)
        {
            // Drawn Unseen, So No Monitor Lights Up Before Another
            var overlay = new MonitorOverlay(monitor, monitor.DevicePath == chosen?.DevicePath);
            overlay.Show();
            _overlays.Add(overlay);
        }

        List<MonitorOverlay> drawn = [.. _overlays];
        _ = Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            foreach (var overlay in drawn.Where(_overlays.Contains))
            {
                overlay.FadeIn();
            }
        });
    }

    public void HideMonitors()
    {
        foreach (var overlay in _overlays)
        {
            overlay.FadeOut();
        }

        _overlays.Clear();
    }

    public void FlashMonitor(MonitorInfo monitor)
    {
        // The Pick Stays Outlined A Moment After The List Closes
        HideMonitors();
        CloseFlash();
        _flash = new MonitorOverlay(monitor, true);
        _flash.Show();
        _flash.FadeIn();
        if (_flashTimer is null)
        {
            _flashTimer = new DispatcherTimer { Interval = s_flashTime };
            _flashTimer.Tick += (_, _) => CloseFlash();
        }

        _flashTimer.Start();
    }

    private void CloseFlash()
    {
        _flashTimer?.Stop();
        _flash?.FadeOut();
        _flash = null;
    }
    #endregion

    #region Files
    public static string ClipUrl(ClipInfo clip)
    {
        // Stamped Against Cache, A Cloud Card From Its Copy Or Streamed
        return clip is { IsCloudOnly: true, CloudLink: { } link }
            ? StreamCopies.UrlOf(link) ?? $"{link}.mp4"
            : $"{UrlOf(ClipsHost, clip.Path)}?v={clip.WrittenUtc.Ticks}";
    }

    public static string ThumbnailUrl(string? path)
    {
        // Named By Their Clip's Generation, Pictures Never Change In Place
        return path is null ? "" : UrlOf(ThumbnailsHost, path);
    }

    private static string UrlOf(string host, string path)
    {
        return $"https://{host}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    public static string IconUrl(string? executablePath)
    {
        if (executablePath is null || !File.Exists(executablePath))
        {
            return "";
        }

        var name = $"icon-{FilePaths.KeyOf(executablePath)}.png";
        var file = Path.Combine(AppInfo.ThumbnailsDirectory, name);
        try
        {
            if (!File.Exists(file))
            {
                // 48 Px Stays Sharp At 24 Px Up To 200%
                using var icon = Drawing.Icon.ExtractIcon(executablePath, 0, 48);
                if (icon is null)
                {
                    return "";
                }

                using var bitmap = icon.ToBitmap();
                bitmap.Save(file, Drawing.Imaging.ImageFormat.Png);
            }
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or ExternalException
                        or ArgumentException
            )
        {
            // An Exe Without A Readable Icon Shows The Plain One
            return "";
        }

        return $"https://{ThumbnailsHost}/{name}";
    }

    public static string CopyFile(string path, ISnackbar snackbar)
    {
        if (!File.Exists(path))
        {
            s_logger.Warn(
                $"Failed To Copy A File: File={Path.GetFileName(path)}, Reason=Moved Or Deleted"
            );
            snackbar.Add(Moved, Severity.Warning);
            return Moved;
        }

        // The File Itself Like Explorer's Copy, Pasting Copies It
        var data = new Forms.DataObject();
        data.SetFileDropList([path]);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        var answer = Copy(data, FileCopied, snackbar);
        if (answer == FileCopied)
        {
            s_logger.Info($"Copied A File: File={Path.GetFileName(path)}");
        }
        else
        {
            s_logger.Warn(
                $"Failed To Copy A File: File={Path.GetFileName(path)}, Reason=Clipboard Busy"
            );
        }

        return answer;
    }

    public static string Copy(object data, string copied, ISnackbar snackbar)
    {
        // Said In A Snackbar, Its Words Returned For A Pill
        if (TryCopy(data))
        {
            snackbar.Add(copied, Severity.Success);
            return copied;
        }

        snackbar.Add(Busy, Severity.Warning);
        return Busy;
    }

    public static bool TryCopy(object data)
    {
        try
        {
            // Five Tries 50 ms Apart, Another App May Hold It
            Forms.Clipboard.SetDataObject(data, true, 5, 50);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    public static void DragFile(string path)
    {
        // After The Page's Call Returns, WebView2 Never Waits
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            // A Released Button Would Drop It Wherever The Pointer Rests
            if (!Forms.Control.MouseButtons.HasFlag(Forms.MouseButtons.Left))
            {
                s_logger.Debug(
                    $"Skipped Dragging A Clip: Clip={Path.GetFileName(path)}, Reason=Button Was Up"
                );
                return;
            }

            // Copied, A Drop On A Folder Never Moves It
            var effect = DragDrop.DoDragDrop(
                Application.Current.MainWindow,
                new DataObject(DataFormats.FileDrop, new[] { path }),
                DragDropEffects.Copy
            );
            s_logger.Debug($"Dragged A Clip Out: Clip={Path.GetFileName(path)}, Effect={effect}");
        });
    }

    public static string? PickFolder(string current)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose Where LetsClip Saves Clips",
            InitialDirectory = Directory.Exists(current) ? current : null,
        };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FolderName : null;
    }

    public static string? PickGame(bool asGame)
    {
        var dialog = new OpenFileDialog
        {
            Title = asGame ? "Choose a Game to Record" : "Choose an App to Record",
            Filter = "Apps|*.exe",
        };
        return dialog.ShowDialog(Application.Current.MainWindow) == true ? dialog.FileName : null;
    }
    #endregion
}
