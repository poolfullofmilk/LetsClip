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

namespace LetsShared.Desktop.Updates;

// One Window From The First Press Until The App's Own Shows: A New
// Copy Shows Its Twin On The Same Spot, Then This One Steps Aside
public partial class SetupWindow : Window
{
    // A New Copy Shows Its Twin Within This, Else The Window Closes
    private static readonly TimeSpan s_handOverWait = TimeSpan.FromMinutes(2);

    // The Twin A New Copy Shows, Closed Once The App's Window Shows
    private static readonly Lock s_twin = new();
    private static SetupWindow? s_handedOver;
    private static bool s_twinEnded;

    // The Starter's Event, Set Once The Twin Drew Or Was Not Needed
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

        // Never The App's Main Window, Its Close Ends Nothing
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

            // No Fade In Or Out, So Twins Swap Without A Flicker
            var disabled = 1;
            _ = DwmSetWindowAttribute(handle, TransitionsForceDisabled, ref disabled, sizeof(int));
            if (_place is var (left, top))
            {
                _ = SetWindowPos(handle, 0, left, top, 0, 0, NoSize | NoZOrder);
            }
        };
    }

    public static void Ask(string[] arguments)
    {
        // What Is Installed Decides The Question, The Download Waits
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
        Subheading.Text = $"Version {Shown(App.Version)}";
        Detail.Text = App.RunsInTray
            ? $"{App.Name} starts with Windows, this download is removed once it runs from its folder"
            : $"This download is removed once {App.Name} runs from its folder";
        FolderText.Text = Shown(App.InstallDirectory);
        MainButton.Content = "Install";
        _main = () => _ = InstallAsync(update: false);
        Question(folder: true, uninstall: false, cancel: true);
    }

    private void AskOpen()
    {
        Heading.Text = $"{App.Name} is Installed";
        Subheading.Text = $"Version {Shown(_installed!)}";
        Detail.Text = $"In {Shown(App.InstallDirectory)}, open it from Start from now on";
        MainButton.Content = $"Open {App.Name}";
        _main = () => _ = OpenAsync();
        Question(folder: false, uninstall: true, cancel: false);
    }

    private void AskUpdate()
    {
        Heading.Text = $"Update {App.Name}";
        Subheading.Text = $"From {Shown(_installed!)} to {Shown(App.Version)}";
        Detail.Text =
            $"In {Shown(App.InstallDirectory)}, this download is removed once the update runs";
        MainButton.Content = "Update";
        _main = () => _ = InstallAsync(update: true);
        Question(folder: false, uninstall: true, cancel: true);
    }

    private void Question(bool folder, bool uninstall, bool cancel)
    {
        // A Question Shows Its Buttons, Never The Bar
        FolderRow.Visibility = Shown(folder);
        DesktopBox.Visibility = Shown(folder);
        UninstallButton.Visibility = Shown(uninstall);
        CancelButton.Visibility = Shown(cancel);
        Detail.Visibility = Visibility.Visible;
        Buttons.Visibility = Visibility.Visible;
        Problem.Visibility = Shown(Problem.Text.Length > 0);
        Track.Visibility = Visibility.Collapsed;
    }

    private void Work(string heading, string subheading)
    {
        // Working, Only What Happens And The Sliding Bar
        Heading.Text = heading;
        Subheading.Text = subheading;
        foreach (var part in new UIElement[] { Detail, FolderRow, DesktopBox, Problem, Buttons })
        {
            part.Visibility = Visibility.Collapsed;
        }

        Track.Visibility = Visibility.Visible;
    }

    private async Task OpenAsync()
    {
        // Refused, The Question Comes Back With Why
        if (
            !await HandOverAsync($"Starting {App.Name}", Subheading.Text, extra =>
                Updater.StartProcess(App.InstallPath, [.. _arguments, .. extra])
            )
        )
        {
            Problem.Text = $"Windows refused to start {App.Name}, try again";
            AskOpen();
        }
    }

    private async Task InstallAsync(bool update)
    {
        // A Fresh Install Checks Its Folder First
        Problem.Text = update ? "" : FolderProblem(App.InstallDirectory) ?? "";
        if (Problem.Text.Length > 0)
        {
            Problem.Visibility = Visibility.Visible;
            return;
        }

        var desktop = !update && DesktopBox.IsChecked == true;
        var done = await HandOverAsync(
            update ? $"Updating {App.Name}" : $"Installing {App.Name}",
            update ? $"To version {Shown(App.Version)}" : $"Into {Shown(App.InstallDirectory)}",
            extra =>
                Updater.Install(
                    _running,
                    _arguments,
                    desktop ? [Updater.DesktopArgument, .. extra] : extra
                )
        );

        // Refused, The Question Comes Back With Why
        if (!done)
        {
            Problem.Text = update
                ? $"Windows refused the update, close {App.Name} and try again"
                : "Windows refused the install, pick another folder";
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

    private async Task<bool> HandOverAsync(
        string heading,
        string subheading,
        Func<string[], Process> start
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
            return false;
        }

        using (child)
        {
            await WaitForTwinAsync(child);
        }

        // Closed By Its X Meanwhile, Nothing Is Left To Close
        if (IsLoaded)
        {
            Close();
        }

        return true;
    }

    private string[] HandOverArguments()
    {
        // Where This Window Stands, So The Twin Covers It Exactly
        var name = $"{App.Name}.Setup.{Guid.NewGuid():N}";
        _shown = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        _ = GetWindowRect(new WindowInteropHelper(this).Handle, out var bounds);
        var place = string.Create(CultureInfo.InvariantCulture, $"{bounds.Left}|{bounds.Top}");
        return [Updater.SetupArgument, $"{name}|{place}|{Heading.Text}|{Subheading.Text}"];
    }

    private async Task WaitForTwinAsync(Process child)
    {
        // The New Copy May Show Its Window In Front
        _ = AllowSetForegroundWindow(child.Id);
        var shown = _shown!;
        await Task.WhenAny(Task.Run(() => shown.WaitOne(s_handOverWait)), child.WaitForExitAsync());
        shown.Dispose();
    }

    internal static void Launching(string heading, string subheading, Func<string[], Process> start)
    {
        // The Running App Shows It Until The New Version's Twin Shows
        var window = new SetupWindow();
        window.Work(heading, subheading);
        window.Show();
        window.UpdateLayout();
        try
        {
            using var child = start(window.HandOverArguments());
            PumpUntil(window.WaitForTwinAsync(child));
        }
        finally
        {
            if (window.IsLoaded)
            {
                window.Close();
            }
        }
    }

    internal static void ShowHandedOver(string[] arguments)
    {
        // Started By A Window, Its Twin Shows Where It Stood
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

        // Its Own Thread, So It Draws And Moves While The App Starts
        s_starter = name;
        var thread = new Thread(() =>
        {
            var window = new SetupWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                _place = (x, y),
            };
            window.Work(heading, subheading);

            // Drawn, The Starter's Window Steps Aside
            window.ContentRendered += (_, _) => ReleaseStarter();
            window.Closed += (_, _) => window.Dispatcher.InvokeShutdown();
            lock (s_twin)
            {
                // Ended Before It Showed, It Never Shows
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

        // Queued On Its Thread, So Even One Not Yet Shown Closes
        _ = window?.Dispatcher.InvokeAsync(window.Close);

        // The App's Window Shows, So The Starter's Goes Even Undrawn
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

    private static void PumpUntil(Task task)
    {
        var frame = new DispatcherFrame();
        _ = task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
    }

    private void OnMain(object sender, RoutedEventArgs eventArgs)
    {
        _main?.Invoke();
    }

    private void OnUninstall(object sender, RoutedEventArgs eventArgs)
    {
        // The Installed Copy Uninstalls, Showing The Twin Meanwhile
        Work($"Uninstalling {App.Name}", $"From {Shown(App.InstallDirectory)}");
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
            // Gone Meanwhile, Nothing Left To Uninstall
        }

        // Never Waited On, The Uninstall Waits For Every Copy To Exit
        _shown?.Dispose();
        Close();
    }

    private void OnChange(object sender, RoutedEventArgs eventArgs)
    {
        // Always Its Own Folder Inside, So Uninstall Removes Only That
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
            // Only Its Own Exes May Wait There, Nothing Of Anyone Else's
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
                return "This folder holds other files, pick another";
            }

            // Written Once Now, Or The Copy Would Fail Midway
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $"{App.Name}.{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"{App.Name} cannot write to this folder, pick another";
        }
    }

    private static Visibility Shown(bool visible)
    {
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Shown(Version version)
    {
        return version.ToString(version.Build > 0 ? 3 : 2);
    }

    private static string Shown(string folder)
    {
        // Relative To The Profile, Like Every Folder The Apps Show
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Paths.IsInside(folder, profile) ? Path.GetRelativePath(profile, folder) : folder;
    }

    private static BitmapSource? IconOf(string executable)
    {
        // The Exe's Own Icon, Large Enough For 48 Px At 200%
        var icons = new nint[1];
        if (PrivateExtractIcons(executable, 0, 96, 96, icons, 0, 1, 0) != 1 || icons[0] == 0)
        {
            return null;
        }

        try
        {
            return Imaging.CreateBitmapSourceFromHIcon(
                icons[0],
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions()
            );
        }
        finally
        {
            _ = DestroyIcon(icons[0]);
        }
    }

    private const int TransitionsForceDisabled = 3;
    private const uint NoSize = 0x0001;
    private const uint NoZOrder = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(
        nint window,
        int attribute,
        ref int value,
        int size
    );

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
    private static partial bool GetWindowRect(nint window, out Bounds bounds);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport(
        "user32.dll",
        EntryPoint = "PrivateExtractIconsW",
        StringMarshalling = StringMarshalling.Utf16
    )]
    private static partial uint PrivateExtractIcons(
        string file,
        int index,
        int width,
        int height,
        [Out] nint[] icons,
        nint ids,
        uint count,
        uint flags
    );

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}
