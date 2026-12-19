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
    public const string ClipsHost = "clips.letsclip.example";
    public const string ThumbnailsHost = "thumbs.letsclip.example";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    public const string FileCopied = "Copied and ready to paste anywhere";

    private const string Moved = "The clip could not be copied and may have moved";
    private const string Busy = "The clipboard is busy right now";

    private static readonly TimeSpan s_flashTime = TimeSpan.FromSeconds(1.5);

    private readonly List<MonitorOverlay> _overlays = [];
    private MonitorOverlay? _flash;
    private DispatcherTimer? _flashTimer;
    private bool _updateOffered;

    public event Action? HotkeyChanged;

    public event Action<string, string?, bool>? Announced;

    public event Action? UpdatesChanged;

    public event Action? WindowClosed;

    public event Action? CloudLeft;

    public string? HotkeyProblem { get; private set; }

    public string HotkeyText { get; private set; } = Hotkey.Default.ToString();

    public ReleaseInfo? AvailableUpdate { get; private set; }

    public WindowMessages Messages { get; } = new();

    private IReadOnlyList<string>? _changes;

    #region Updates
    public void ReportUpdate(ReleaseInfo release, bool offered = false)
    {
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
        return Interlocked.Exchange(ref _changes, null);
    }

    public ReleaseInfo? TakeUnofferedUpdate()
    {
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
        Messages.UnregisterHotkey();
    }
    #endregion

    #region Monitors
    public void ShowMonitors(IEnumerable<MonitorInfo> monitors, MonitorInfo? chosen)
    {
        HideMonitors();
        CloseFlash();
        foreach (var monitor in monitors)
        {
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
        return clip is { IsCloudOnly: true, CloudLink: { } link }
            ? StreamCopies.UrlOf(link) ?? $"{link}.mp4"
            : $"{UrlOf(ClipsHost, clip.Path)}?v={clip.WrittenUtc.Ticks}";
    }

    public static string ThumbnailUrl(string? path)
    {
        return path is null ? "" : UrlOf(ThumbnailsHost, path);
    }

    private static string UrlOf(string host, string path)
    {
        return $"https://{host}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    }

    public static string? IconFile(string? executablePath)
    {
        if (executablePath is null || !File.Exists(executablePath))
        {
            return null;
        }

        var file = Path.Combine(
            AppInfo.ThumbnailsDirectory,
            $"icon-{FilePaths.KeyOf(executablePath)}.png"
        );
        try
        {
            if (!File.Exists(file))
            {
                using var icon = Drawing.Icon.ExtractIcon(executablePath, 0, 48);
                if (icon is null)
                {
                    return null;
                }

                using var bitmap = icon.ToBitmap();
                var temporary = $"{file}.{Guid.NewGuid():N}.tmp";
                bitmap.Save(temporary, Drawing.Imaging.ImageFormat.Png);
                File.Move(temporary, file, overwrite: true);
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
            return null;
        }

        return file;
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
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (!Forms.Control.MouseButtons.HasFlag(Forms.MouseButtons.Left))
            {
                s_logger.Debug(
                    $"Skipped Dragging A Clip: Clip={Path.GetFileName(path)}, Reason=Button Was Up"
                );
                return;
            }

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
