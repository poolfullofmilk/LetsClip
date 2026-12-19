using System.Windows;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsShared.Desktop;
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

    private const string LogLayout =
        "[${date:format=yyyy-MM-dd HH\\:mm\\:ss.fff}] [${level:uppercase=true}] ${logger:shortName=true}${newline}    ${message}"
        + "${onexception:inner=${newline}        ${when:when=level>=LogLevel.Error:inner=${exception:format=ToString}:else=${exception:format=Type}}}";

    private static readonly string s_runningMark = Path.Combine(AppInfo.LocalDirectory, "running");

    private EventWaitHandle? _showSignal;
    private EventWaitHandle? _exitSignal;

    public Tray? Tray { get; private set; }

    protected override void OnStartup(StartupEventArgs eventArgs)
    {
        base.OnStartup(eventArgs);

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
        Updater.ShowSetup(eventArgs.Args);
        if (eventArgs.Args.Contains(Updater.UninstallArgument))
        {
            Uninstall();
            return;
        }

        var previousVersion = Updater.WaitForPreviousVersion(eventArgs.Args);
        if (Updater.MoveToInstallFolder(eventArgs.Args))
        {
            Shutdown();
            return;
        }

        LogManager
            .Setup()
            .LoadConfiguration(configuration =>
                configuration
                    .ForLogger()
                    .FilterMinLevel(NLog.LogLevel.Debug)
                    .WriteToFile(
                        Path.Combine(AppInfo.LogsDirectory, "log-${shortdate}.txt"),
                        LogLayout,
                        maxArchiveFiles: 30
                    )
                    .WithAsync(NLog.Targets.Wrappers.AsyncTargetWrapperOverflowAction.Grow)
            );

        AppDomain.CurrentDomain.UnhandledException += (_, exceptionArgs) =>
        {
            s_logger.Fatal(exceptionArgs.ExceptionObject as Exception, "Crashed");
            LogManager.Shutdown();
        };

        bool isFirstInstance;
        try
        {
            _showSignal = new EventWaitHandle(
                false,
                EventResetMode.AutoReset,
                AppInfo.SignalName(Updater.ShowSignal),
                out isFirstInstance
            );
        }
        catch (UnauthorizedAccessException)
        {
            s_logger.Warn("Left The Start To A Copy Run As Administrator");
            Shutdown();
            return;
        }

        if (!isFirstInstance)
        {
            _showSignal.Set();
            Shutdown();
            return;
        }

        try
        {
            Start(
                eventArgs.Args.Contains(Updater.TrayArgument),
                previousVersion,
                Updater.DownloadOf(eventArgs.Args)
            );
        }
        catch (Exception exception)
        {
            s_logger.Fatal(exception, "Failed To Start");
            Updater.EndSetup();

            if (previousVersion is not null)
            {
                Updater.Launch(previousVersion, eventArgs.Args.Contains(Updater.TrayArgument));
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

    private void Start(bool startsInTray, string? previousVersion, string? download)
    {
        if (!HasWebView())
        {
            Updater.EndSetup();
            if (
                MessageBox.Show(
                    "LetsClip needs the Microsoft Edge WebView2 Runtime and OK opens its download",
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

        Environment.SetEnvironmentVariable(
            "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            $"{Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")} --autoplay-policy=no-user-gesture-required".Trim()
        );

        _ = Task.Run(CacheFolders.DeleteLeftovers);
        LetsClip.Services.Media.FFmpeg.HoldFiles();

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

        s_logger.Info(
            $"Started {AppInfo.DisplayName}: Version={AppInfo.VersionText}, Windows={AppInfo.WindowsText}, DotNet={Environment.Version}, Threads={Environment.ProcessorCount}, InTray={startsInTray}, Sandboxed={AppInfo.SandboxRoot is not null}, LastExit={MarkRunning()}"
        );
        var controller = new CaptureController();
        LetsClip.Services.Media.ClipLibrary.IconOf = source =>
            DesktopShell.IconFile(controller.GameNamed(source)?.Path);
        s_logger.Info(
            $"Read Settings: {System.Text.Json.JsonSerializer.Serialize(controller.Settings.ForLog())}"
        );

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
        {
            AppTheme.SetSnackbars(configuration.SnackbarConfiguration);

            (
                configuration.PopoverOptions.FlipMargin,
                configuration.PopoverOptions.OverflowPadding
            ) = (8, 8);
        });

        services.AddSingleton(controller);
        services.AddSingleton(shell);

        var window = new MainWindow(services.BuildServiceProvider(), controller, shell);
        MainWindow = window;
        Tray = new Tray(window, controller, shell);
        WatchSystem(controller);
        SessionEnding += (_, ending) => ending.Cancel = Tray.EndSession();
        ThreadPool.RegisterWaitForSingleObject(
            _showSignal!,
            (_, _) => Dispatcher.InvokeAsync(window.ShowFromTray),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false
        );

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

        if (startsInTray)
        {
            Updater.EndSetup();
        }
        else
        {
            window.ContentRendered += (_, _) => Updater.EndSetup();

            window.ShowActivated = AppInfo.SandboxRoot is null;
            window.Show();
        }

        _ = controller.StartAutomaticallyAsync();
        Updater.DeleteOtherVersions();

        if (
            Version.TryParse(controller.Settings.AttemptedUpdate?.TrimStart('v'), out var attempted)
            && attempted <= AppInfo.Version
        )
        {
            controller.UpdateSettings(settings => settings with { AttemptedUpdate = null });
        }

        _ = Task.Run(Updater.DeleteOldUnpackedVersions);

        using var self = System.Diagnostics.Process.GetCurrentProcess();
        s_logger.Info(
            $"Finished Starting: Took={(DateTime.Now - self.StartTime).TotalMilliseconds:0} ms"
        );
    }

    private static string MarkRunning()
    {
        var lastExit = File.Exists(s_runningMark) ? "Unexpected" : "Clean";
        try
        {
            Directory.CreateDirectory(AppInfo.LocalDirectory);
            File.WriteAllText(s_runningMark, "");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }

        return lastExit;
    }

    public static void MarkExited()
    {
        try
        {
            File.Delete(s_runningMark);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }
    }

    private void Uninstall()
    {
        var clips = Services.Storage.UserSettings.Load().ClipsDirectory;

        var uninstalled = Updater.Uninstall([AppInfo.LocalDirectory], clips);
        Updater.EndSetup();
        if (!uninstalled)
        {
            MessageBox.Show(
                $"Close {AppInfo.DisplayName} before you uninstall it",
                AppInfo.DisplayName,
                MessageBoxButton.OK,
                MessageBoxImage.Warning
            );
            Shutdown(1);
            return;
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
        SystemEvents.SessionSwitch += (_, eventArgs) =>
        {
            _ = eventArgs.Reason switch
            {
                SessionSwitchReason.SessionLock
                or SessionSwitchReason.ConsoleDisconnect
                or SessionSwitchReason.RemoteConnect
                or SessionSwitchReason.SessionLogoff => controller.HoldAsync(
                    CaptureHolds.Locked,
                    "Stopped and cleared because Windows was locked"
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
                    "Stopped and cleared because the PC went to sleep"
                ),
                PowerModes.Resume => controller.ReleaseAsync(CaptureHolds.Asleep),
                _ => Task.CompletedTask,
            };
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => _ = controller.DisplaysChangedAsync();
    }
}
