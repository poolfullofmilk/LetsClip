using System.Windows;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using LetsShared.Look;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using MudBlazor.Services;
using NLog;

namespace LetsClip.Desktop;

public partial class App : Application
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    // Time, Level And Class, Then The Indented Message
    private const string LogLayout =
        "[${date:format=yyyy-MM-dd HH\\:mm\\:ss.fff}] [${level:uppercase=true}] ${logger:shortName=true}${newline}    ${message}"
        + "${onexception:inner=${newline}        ${when:when=level>=LogLevel.Error:inner=${exception:format=ToString}:else=${exception:format=Type}}}";

    // Present While LetsClip Runs, Left Behind By A Crash
    private static readonly string s_runningMark = Path.Combine(AppInfo.LocalDirectory, "running");

    private EventWaitHandle? _showSignal;
    private EventWaitHandle? _exitSignal;
    private MainWindow? _window;

    public Tray? Tray { get; private set; }

    protected override void OnStartup(StartupEventArgs eventArgs)
    {
        base.OnStartup(eventArgs);

        // Every Updater Call Reads These, So They Come First
        Updater.Use(
            new ReleasedApp
            {
                Name = AppInfo.DisplayName,
                Author = AppInfo.Author,
                Repository = "poolfullofmilk/LetsClip",
                SigningKey =
                    "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEXVuVWirBvHy4LvU4Tw+CV1+JO9hQWAiLIGOvP2QIWFAgmXclQKJ7laFwF8gttv+X7cZDkXiowsEkOxeWck30VQ==",
                Version = AppInfo.Version,
                Commit = AppInfo.Commit,
                ExitSignalName = AppInfo.SignalName(Updater.ExitSignal),
                IsSandboxed = AppInfo.SandboxRoot is not null,
                RunsInTray = true,
                PreviousExitWait = TimeSpan.FromMinutes(3),
                UninstallWait = TimeSpan.FromMinutes(3),
            }
        );
        if (eventArgs.Args.Contains(Updater.UninstallArgument))
        {
            Uninstall();
            return;
        }

        // The Version Being Replaced Exits Before Its Exe Is Touched
        var previousVersion = Updater.WaitForPreviousVersion(eventArgs.Args);
        if (Updater.MoveToInstallFolder(eventArgs.Args))
        {
            if (!eventArgs.Args.Contains("--tray"))
            {
                ShowInstalling();
            }

            Shutdown();
            return;
        }

        MoveOldLogs();
        LogManager
            .Setup()
            .LoadConfiguration(configuration =>
                configuration
                    .ForLogger()
                    .FilterMinLevel(NLog.LogLevel.Debug)
                    // A Month Of Daily Logs, Two Lines An Entry
                    .WriteToFile(
                        Path.Combine(AppInfo.LogsDirectory, "log-${shortdate}.txt"),
                        LogLayout,
                        maxArchiveFiles: 30
                    )
                    // Written On Its Own Thread, Callers Never Wait On Disk
                    .WithAsync(NLog.Targets.Wrappers.AsyncTargetWrapperOverflowAction.Grow)
            );

        // A Crash Off The Window's Thread Ends LetsClip, Logged First
        AppDomain.CurrentDomain.UnhandledException += (_, exceptionArgs) =>
        {
            s_logger.Fatal(exceptionArgs.ExceptionObject as Exception, "Crashed");
            LogManager.Shutdown();
        };

        // A Second Launch Shows The First Window, Two Recorders Fight
        _showSignal = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            AppInfo.SignalName(Updater.ShowSignal),
            out var isFirstInstance
        );
        if (!isFirstInstance)
        {
            _showSignal.Set();
            Shutdown();
            return;
        }

        try
        {
            Start(
                eventArgs.Args.Contains("--tray"),
                previousVersion,
                Updater.DownloadOf(eventArgs.Args)
            );
        }
        catch (Exception exception)
        {
            // Without A Window The Process Would Linger Unseen
            s_logger.Fatal(exception, "Failed To Start");

            // A Failed Update Hands Back To The Version It Replaced
            if (
                File.Exists(previousVersion)
                && !FilePaths.AreSame(previousVersion, Environment.ProcessPath)
            )
            {
                Updater.Launch(previousVersion, eventArgs.Args.Contains("--tray"));
                Shutdown(1);
                return;
            }

            MessageBox.Show(
                $"{AppInfo.DisplayName} could not start, see the log in {FilePaths.ShownPath(AppInfo.LogsDirectory)}",
                AppInfo.DisplayName,
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
            Shutdown(1);
        }
    }

    private static void ShowInstalling()
    {
        // The Copy Unpacks And Is Scanned For Seconds, Unseen Otherwise
        var started = AppInfo.SignalName(Updater.ShowSignal);
        if (EventWaitHandle.TryOpenExisting(started, out var running))
        {
            // An Install Taken Over Still Runs, Nothing To Wait For
            running.Dispose();
            return;
        }

        var window = new Window
        {
            Title = AppInfo.DisplayName,
            Width = 320,
            Height = 140,
            ResizeMode = System.Windows.ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20)
            ),
            Content = new System.Windows.Controls.TextBlock
            {
                Text = "Installing LetsClip",
                FontSize = 16,
                Foreground = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)
                ),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        window.SourceInitialized += (_, _) => WindowCaptionTheme.Apply(window);

        // Closed Once The Copy Runs, Or After Half A Minute
        var waited = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        timer.Tick += (_, _) =>
        {
            if (EventWaitHandle.TryOpenExisting(started, out var signal))
            {
                signal.Dispose();
            }
            else if (waited.Elapsed < TimeSpan.FromSeconds(30))
            {
                return;
            }

            timer.Stop();
            window.Close();
        };
        timer.Start();
        window.ShowDialog();
    }

    private static void MoveOldLogs()
    {
        try
        {
            // Logs Sat In Documents Before, Moved Here Once
            if (
                Directory.Exists(AppInfo.OldLogsDirectory)
                && !Directory.Exists(AppInfo.LogsDirectory)
            )
            {
                Directory.CreateDirectory(AppInfo.LocalDirectory);
                Directory.Move(AppInfo.OldLogsDirectory, AppInfo.LogsDirectory);
                Directory.Delete(Path.GetDirectoryName(AppInfo.OldLogsDirectory)!);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another Drive Or A Held Folder, Old Logs Stay
        }
    }

    private void Start(bool startsInTray, string? previousVersion, string? download)
    {
        // Part Of Windows 11, Only A Stripped Windows Lacks It
        if (!HasWebView())
        {
            if (
                MessageBox.Show(
                    "LetsClip needs the Microsoft Edge WebView2 Runtime: OK opens Microsoft's download, install it and start LetsClip again",
                    AppInfo.DisplayName,
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Error
                ) == MessageBoxResult.OK
            )
            {
                Explorer.Open("https://go.microsoft.com/fwlink/p/?LinkId=2124703");
            }

            Shutdown(1);
            return;
        }

        Directory.CreateDirectory(AppInfo.DataDirectory);
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_USER_DATA_FOLDER",
            Path.Combine(AppInfo.DataDirectory, "WebView2")
        );

        // Kept Unchanged, An Update Starts WebView2 With The Same Flags
        Environment.SetEnvironmentVariable(
            "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            $"{Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")} --autoplay-policy=no-user-gesture-required".Trim()
        );

        // A Crash Leaves Cache Behind, Cleared Off The Startup Path
        _ = Task.Run(CacheFolders.DeleteLeftovers);
        LetsClip.Services.Media.FFmpeg.HoldFiles();

        // A Failure In The Page Is Logged, Never Fatal
        DispatcherUnhandledException += (_, exceptionArgs) =>
        {
            exceptionArgs.Handled = true;
            s_logger.Error(exceptionArgs.Exception, "Failed In The Page");
        };
        TaskScheduler.UnobservedTaskException += (_, exceptionArgs) =>
        {
            s_logger.Error(exceptionArgs.Exception, "Failed In A Background Task");
            exceptionArgs.SetObserved();
        };

        // Every Log Starts With What Ran Where And Its Settings
        s_logger.Info(
            $"Started {AppInfo.DisplayName}: Version={AppInfo.VersionText}, Windows={AppInfo.WindowsText}, DotNet={Environment.Version}, Threads={Environment.ProcessorCount}, InTray={startsInTray}, Sandboxed={AppInfo.SandboxRoot is not null}, LastExit={MarkRunning()}"
        );
        var controller = new CaptureController();
        s_logger.Info(
            $"Read Settings: {System.Text.Json.JsonSerializer.Serialize(controller.Settings.ForLog())}"
        );

        // A Fresh Download Adds The Desktop Shortcut, Never An Update
        controller.RegisterWithWindows(isInstall: download is not null && previousVersion is null);
        if (download is not null)
        {
            _ = Task.Run(() => Updater.DeleteDownload(download));
        }

        var shell = new DesktopShell();
        var services = new ServiceCollection();
        services.AddWpfBlazorWebView();
#if DEBUG
        services.AddBlazorWebViewDeveloperTools();
#endif
        services.AddMudServices(configuration =>
            AppTheme.SetSnackbars(configuration.SnackbarConfiguration)
        );

        services.AddSingleton(controller);
        services.AddSingleton(shell);

        _window = new MainWindow(services.BuildServiceProvider(), controller, shell);
        MainWindow = _window;
        Tray = new Tray(_window, controller, shell);
        WatchSystem(controller);
        SessionEnding += (_, ending) => ending.Cancel = Tray.EndSession();
        ThreadPool.RegisterWaitForSingleObject(
            _showSignal!,
            (_, _) => Dispatcher.InvokeAsync(_window.ShowFromTray),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false
        );

        // A Newer Install Or The Uninstall Asks It To Exit
        _exitSignal = new EventWaitHandle(
            false,
            EventResetMode.AutoReset,
            AppInfo.SignalName(Updater.ExitSignal)
        );
        ThreadPool.RegisterWaitForSingleObject(
            _exitSignal,
            (_, _) => Dispatcher.InvokeAsync(() => Tray.ExitAsync("Asked By Another Copy")),
            null,
            Timeout.Infinite,
            executeOnlyOnce: true
        );

        // Signing In Starts LetsClip In The Tray, Already Recording
        if (!startsInTray)
        {
            // A Sandboxed Test Run Never Takes Focus From A Game
            _window.ShowActivated = AppInfo.SandboxRoot is null;
            _window.Show();
        }

        _ = controller.StartAutomaticallyAsync();
        Updater.DeleteOtherVersions();

        // Started Well, The Update That Brought It Is Forgotten
        if (
            Version.TryParse(controller.Settings.AttemptedUpdate?.TrimStart('v'), out var attempted)
            && attempted <= AppInfo.Version
        )
        {
            controller.UpdateSettings(settings => settings with { AttemptedUpdate = null });
        }

        _ = Task.Run(Updater.DeleteOldUnpackedVersions);

        // How Long Windows And This Start Took
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        s_logger.Info(
            $"Finished Starting: Took={(DateTime.Now - self.StartTime).TotalMilliseconds:0} ms"
        );
    }

    private static string MarkRunning()
    {
        // A Leftover Mark Means The Last Run Never Exited
        var lastExit = File.Exists(s_runningMark) ? "Unexpected" : "Clean";
        try
        {
            Directory.CreateDirectory(AppInfo.LocalDirectory);
            File.WriteAllText(s_runningMark, "");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Only The Next Start's Log Line Reads Less
        }

        return lastExit;
    }

    public static void MarkExited()
    {
        try
        {
            File.Delete(s_runningMark);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The Next Start Reads Unexpected, Nothing Else Changes
        }
    }

    private void Uninstall()
    {
        // Windows Asked Already, So It Just Goes, Clips Stay
        var clips = Services.Storage.UserSettings.Load().ClipsDirectory;

        // A Copy Still Running Keeps Every File And Entry
        if (!Updater.Uninstall([AppInfo.LocalDirectory, AppInfo.OldLogsDirectory], clips))
        {
            MessageBox.Show(
                $"Close {AppInfo.DisplayName} first, then uninstall it",
                AppInfo.DisplayName,
                MessageBoxButton.OK,
                MessageBoxImage.Warning
            );
            Shutdown(1);
            return;
        }

        // The Old Documents Folder Goes Only Once Empty
        var oldFolder = Path.GetDirectoryName(AppInfo.OldLogsDirectory)!;
        if (!FilePaths.IsInside(clips, oldFolder))
        {
            try
            {
                Directory.Delete(oldFolder);
            }
            catch (Exception exception)
                when (exception is IOException or UnauthorizedAccessException)
            {
                // Missing, Holding Files Or Locked, It Stays
            }
        }

        MessageBox.Show(
            $"{AppInfo.DisplayName} is uninstalled, your clips stay in {FilePaths.ShownPath(clips)}",
            AppInfo.DisplayName,
            MessageBoxButton.OK,
            MessageBoxImage.Information
        );
        Updater.DeleteInstallAfterExit([Path.Combine(AppInfo.DataDirectory, "WebView2")], clips);
        Shutdown();
    }

    private static bool HasWebView()
    {
        try
        {
            return !string.IsNullOrEmpty(
                CoreWebView2Environment.GetAvailableBrowserVersionString()
            );
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return false;
        }
    }

    private static void WatchSystem(CaptureController controller)
    {
        // Lock And Sleep Clear The History, Unlock And Wake Restart
        SystemEvents.SessionSwitch += (_, eventArgs) =>
        {
            _ = eventArgs.Reason switch
            {
                SessionSwitchReason.SessionLock
                or SessionSwitchReason.ConsoleDisconnect
                or SessionSwitchReason.RemoteConnect
                or SessionSwitchReason.SessionLogoff => controller.HoldAsync(
                    CaptureHolds.Locked,
                    "Stopped because Windows was locked, history was cleared"
                ),
                SessionSwitchReason.SessionUnlock
                or SessionSwitchReason.ConsoleConnect
                or SessionSwitchReason.RemoteDisconnect => controller.ReleaseAsync(
                    CaptureHolds.Locked
                ),
                _ => Task.CompletedTask,
            };
        };
        SystemEvents.PowerModeChanged += (_, eventArgs) =>
        {
            _ = eventArgs.Mode switch
            {
                PowerModes.Suspend => controller.HoldAsync(
                    CaptureHolds.Asleep,
                    "Stopped because the PC went to sleep, history was cleared"
                ),
                PowerModes.Resume => controller.ReleaseAsync(CaptureHolds.Asleep),
                _ => Task.CompletedTask,
            };
        };
        // Any Change To The Recorded Monitor Restarts The Capture
        SystemEvents.DisplaySettingsChanged += (_, _) => _ = controller.DisplaysChangedAsync();
    }
}
