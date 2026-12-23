using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LetsShared.Desktop.Interop;
using Microsoft.Win32;
using NLog;

namespace LetsShared.Desktop.Updates;

public partial class SetupWindow : Window
{
    private const int HandleDiskFull = 39;
    private const int DiskFull = 112;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly TimeSpan s_handOverWait = TimeSpan.FromMinutes(2);

    private static readonly Lock s_twin = new();
    private static SetupWindow? s_handedOver;
    private static bool s_twinEnded;

    private static string? s_starter;

    private readonly string _running = Environment.ProcessPath!;
    private string[] _arguments = [];
    private Version? _installed;
    private Action? _main;
    private EventWaitHandle? _shown;
    private (int Left, int Top)? _place;

    private static ReleasedApp App => Updater.App;

    public SetupWindow()
    {
        InitializeComponent();
        Title = App.Name;
        Picture.Source = IconOf(_running);

        if (
            Application.Current?.Dispatcher.CheckAccess() == true
            && Application.Current.MainWindow == this
        )
        {
            Application.Current.MainWindow = null;
        }

        SourceInitialized += (_, _) =>
        {
            WindowCaptionTheme.Apply(this);
            var handle = new WindowInteropHelper(this).Handle;

            var disabled = 1;
            _ = WindowCaptionTheme.DwmSetWindowAttribute(
                handle,
                TransitionsForceDisabled,
                ref disabled,
                sizeof(int)
            );
            if (_place is var (left, top))
            {
                _ = SetWindowPos(handle, 0, left, top, 0, 0, NoSize | NoZOrder);
            }
        };
    }

    public static void Ask(string[] arguments)
    {
        var window = new SetupWindow
        {
            _arguments = arguments,
            _installed = File.Exists(App.InstallPath) ? Updater.VersionOf(App.InstallPath) : null,
        };
        if (window._installed is null)
        {
            window.AskInstall();
        }
        else if (window._installed >= App.Version)
        {
            window.AskOpen();
        }
        else
        {
            window.AskUpdate();
        }

        window.ShowDialog();
    }

    private void AskInstall()
    {
        Heading.Text = $"Install {App.Name}";
        Subheading.Text = $"Version {ReleasedApp.TextOf(App.Version)}";
        Detail.Text = $"You open {App.Name} from Start";
        FolderText.Text = Shown(App.InstallDirectory);
        MainButton.Content = "Install";
        _main = () => _ = InstallAsync(update: false);
        Question(folder: true, uninstall: false, leave: "Cancel");
    }

    private void AskOpen()
    {
        Heading.Text = $"{App.Name} is Installed";
        Subheading.Text = $"Version {ReleasedApp.TextOf(_installed!)}";
        Detail.Text = $"You find it in Start and in {Shown(App.InstallDirectory)}";
        MainButton.Content = $"Open {App.Name}";
        _main = () => _ = OpenAsync();
        Question(folder: false, uninstall: true, leave: "Close");
    }

    private void AskUpdate()
    {
        Heading.Text = $"Update {App.Name}";
        Subheading.Text =
            $"From {ReleasedApp.TextOf(_installed!)} to {ReleasedApp.TextOf(App.Version)}";
        Detail.Text = $"It stays in {Shown(App.InstallDirectory)} and this download goes away";
        MainButton.Content = "Update";
        _main = () => _ = InstallAsync(update: true);
        Question(folder: false, uninstall: true, leave: "Cancel");
    }

    private void Question(bool folder, bool uninstall, string leave)
    {
        FolderRow.Visibility = Shown(folder);
        DesktopBox.Visibility = Shown(folder);
        UninstallButton.Visibility = Shown(uninstall);
        LeaveButton.Content = leave;
        Detail.Visibility = Visibility.Visible;
        Buttons.Visibility = Visibility.Visible;
        Problem.Visibility = Shown(Problem.Text.Length > 0);
        Track.Visibility = Visibility.Collapsed;
    }

    private void Work(string heading, string subheading, bool opens = true)
    {
        Heading.Text = heading;
        Subheading.Text = subheading;
        Detail.Text = $"{App.Name} opens by itself in a moment";
        Detail.Visibility = Shown(opens);
        foreach (var part in new UIElement[] { FolderRow, DesktopBox, Problem, Buttons })
        {
            part.Visibility = Visibility.Collapsed;
        }

        Track.Visibility = Visibility.Visible;
    }

    private async Task OpenAsync()
    {
        var problem = await HandOverAsync(
            $"Starting {App.Name}",
            Subheading.Text,
            extra => Updater.StartProcess(App.InstallPath, [.. _arguments, .. extra]),
            NotStarted
        );
        if (problem is not null)
        {
            Problem.Text = problem;
            AskOpen();
        }
    }

    private async Task InstallAsync(bool update)
    {
        Problem.Text = update ? "" : FolderProblem(App.InstallDirectory) ?? "";
        if (Problem.Text.Length > 0)
        {
            Problem.Visibility = Visibility.Visible;
            return;
        }

        var desktop = !update && DesktopBox.IsChecked == true;
        var problem = await HandOverAsync(
            update ? $"Updating {App.Name}" : $"Installing {App.Name}",
            update
                ? $"To version {ReleasedApp.TextOf(App.Version)}"
                : $"Into {Shown(App.InstallDirectory)}",
            extra =>
                Updater.Install(
                    _running,
                    _arguments,
                    desktop ? [Updater.DesktopArgument, .. extra] : extra
                ),
            update
                ? $"Close {App.Name} and try the update again"
                : "Windows needs another folder for the install"
        );

        if (problem is not null)
        {
            Problem.Text = problem;
            if (update)
            {
                AskUpdate();
            }
            else
            {
                AskInstall();
            }
        }
    }

    private static string NotStarted => $"Windows did not start {App.Name} this time";

    private async Task<string?> HandOverAsync(
        string heading,
        string subheading,
        Func<string[], Process> start,
        string refused
    )
    {
        Work(heading, subheading);
        UpdateLayout();
        var extra = HandOverArguments();
        Process child;
        try
        {
            child = await Task.Run(() => start(extra));
        }
        catch (Exception exception)
            when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            _shown?.Dispose();
            var code = (exception as Win32Exception)?.NativeErrorCode ?? exception.HResult & 0xFFFF;
            s_logger.Warn($"Failed To Set Up: Error={exception.GetType().Name}, Code={code}");
            return code is DiskFull or HandleDiskFull ? "The disk is full and needs some free space"
                : exception is Win32Exception ? NotStarted
                : refused;
        }

        using (child)
        {
            await WaitForTwinAsync(child);
        }

        if (IsLoaded)
        {
            Close();
        }

        return null;
    }

    private string[] HandOverArguments()
    {
        var name = $"{App.Name}.Setup.{Guid.NewGuid():N}";
        _shown = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        _ = WindowPlacement.GetWindowRect(new WindowInteropHelper(this).Handle, out var bounds);
        var place = string.Create(CultureInfo.InvariantCulture, $"{bounds.Left}|{bounds.Top}");
        return [Updater.SetupArgument, $"{name}|{place}|{Heading.Text}|{Subheading.Text}"];
    }

    private async Task WaitForTwinAsync(Process child)
    {
        WindowFocus.HandOver((uint)child.Id);
        var shown = _shown!;
        await Task.WhenAny(Task.Run(() => shown.WaitOne(s_handOverWait)), child.WaitForExitAsync());
        shown.Dispose();
    }

    internal static void ShowHandedOver(string[] arguments)
    {
        var index = Array.IndexOf(arguments, Updater.SetupArgument);
        if (
            index < 0
            || index + 1 >= arguments.Length
            || arguments[index + 1].Split('|')
                is not [var name, var left, var top, var heading, var subheading]
            || !int.TryParse(left, CultureInfo.InvariantCulture, out var x)
            || !int.TryParse(top, CultureInfo.InvariantCulture, out var y)
        )
        {
            return;
        }

        s_starter = name;
        var thread = new Thread(() =>
        {
            var window = new SetupWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                _place = (x, y),
            };
            window.Work(heading, subheading, opens: !arguments.Contains(Updater.UninstallArgument));

            window.ContentRendered += (_, _) => ReleaseStarter();
            window.Closed += (_, _) => window.Dispatcher.InvokeShutdown();
            lock (s_twin)
            {
                if (s_twinEnded)
                {
                    return;
                }

                s_handedOver = window;
            }

            window.Show();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    internal static void CloseHandedOver()
    {
        SetupWindow? window;
        lock (s_twin)
        {
            (s_twinEnded, window, s_handedOver) = (true, s_handedOver, null);
        }

        _ = window?.Dispatcher.InvokeAsync(window.Close);

        ReleaseStarter();
    }

    private static void ReleaseStarter()
    {
        if (s_starter is { } name && EventWaitHandle.TryOpenExisting(name, out var shown))
        {
            using (shown)
            {
                shown.Set();
            }
        }
    }

    private void OnMain(object sender, RoutedEventArgs eventArgs)
    {
        _main?.Invoke();
    }

    private void OnUninstall(object sender, RoutedEventArgs eventArgs)
    {
        Work($"Uninstalling {App.Name}", $"From {Shown(App.InstallDirectory)}", opens: false);
        UpdateLayout();
        try
        {
            using var child = Updater.StartProcess(
                App.InstallPath,
                [Updater.UninstallArgument, .. HandOverArguments()]
            );
        }
        catch (Win32Exception)
        {
            _shown?.Dispose();
            Problem.Text = $"Windows did not uninstall {App.Name} this time";
            if (_installed >= App.Version)
            {
                AskOpen();
            }
            else
            {
                AskUpdate();
            }

            return;
        }

        _shown?.Dispose();
        Close();
    }

    private void OnChange(object sender, RoutedEventArgs eventArgs)
    {
        var dialog = new OpenFolderDialog
        {
            Title = $"Pick Where {App.Name} Goes",
            InitialDirectory = Path.GetDirectoryName(App.InstallDirectory),
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        App.InstallDirectory = Path.Combine(dialog.FolderName, App.Name);
        FolderText.Text = Shown(App.InstallDirectory);
        Problem.Text = "";
        Problem.Visibility = Visibility.Collapsed;
    }

    private static string? FolderProblem(string folder)
    {
        try
        {
            if (
                Directory.Exists(folder)
                && Directory
                    .EnumerateFileSystemEntries(folder)
                    .Any(entry =>
                        !Path.GetFileName(entry)
                            .StartsWith(App.Name, StringComparison.OrdinalIgnoreCase)
                    )
            )
            {
                return "Pick an empty folder because this one holds other files";
            }

            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $"{App.Name}.{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"{App.Name} cannot write to this folder so pick another";
        }
    }

    private static Visibility Shown(bool visible)
    {
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Shown(string folder)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Paths.IsInside(folder, profile) ? Path.GetRelativePath(profile, folder) : folder;
    }

    private static BitmapSource? IconOf(string executable)
    {
        var icon = WindowIcon.Extract(executable, 96);
        if (icon == 0)
        {
            return null;
        }

        try
        {
            return Imaging.CreateBitmapSourceFromHIcon(
                icon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions()
            );
        }
        finally
        {
            _ = DestroyIcon(icon);
        }
    }

    private const int TransitionsForceDisabled = 3;
    private const uint NoSize = 0x0001;
    private const uint NoZOrder = 0x0004;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(
        nint window,
        nint after,
        int x,
        int y,
        int width,
        int height,
        uint flags
    );

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
