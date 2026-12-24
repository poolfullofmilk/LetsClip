using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LetsClip.Data.Enums;
using LetsClip.Data.Helpers;
using LetsClip.Desktop.Interop;
using LetsClip.Services.Capture;
using LetsShared.Desktop.Interop;
using LetsShared.Desktop.Updates;
using LetsShared.Look;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using MudBlazor.Services;
using NLog;

namespace LetsClip.Desktop;

public sealed partial class App : Application
{
    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private const string LogLayout =
        "[${date:format=yyyy-MM-dd HH\\:mm\\:ss.fff}] [${level:uppercase=true}] ${logger:shortName=true}${newline}    ${message}"
        + "${onexception:inner=${newline}        ${when:when=level>=LogLevel.Error:inner=${exception:format=ToString}:else=${exception:format=Type}}}";

    private EventWaitHandle? _showSignal;
    private EventWaitHandle? _exitSignal;
    private EventWaitHandle? _checkSignal;

    public Tray? Tray { get; private set; }

    protected override void OnStartup(StartupEventArgs eventArgs)
    {
        base.OnStartup(eventArgs);
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        LogManager
            .Setup()
            .LoadConfiguration(configuration =>
            {
                configuration
                    .ForLogger("LetsShared.Desktop.Updates.*")
                    .WriteToNil(NLog.LogLevel.Info);
                configuration
                    .ForLogger()
                    .FilterMinLevel(NLog.LogLevel.Debug)
                    .WriteToFile(
                        Path.Combine(AppInfo.LogsDirectory, "log-${shortdate}.txt"),
                        LogLayout,
                        keepFileOpen: false,
                        maxArchiveFiles: 30
                    )
                    .WithAsync(NLog.Targets.Wrappers.AsyncTargetWrapperOverflowAction.Grow);
            });
        AppDomain.CurrentDomain.UnhandledException += (_, exceptionArgs) =>
        {
            s_logger.Fatal(exceptionArgs.ExceptionObject as Exception, "Crashed");
            LogManager.Shutdown();
        };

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
            Updater.EndSetup();
            if (!eventArgs.Args.Contains(Updater.TrayArgument))
            {
                MessageBox.Show(
                    $"{AppInfo.DisplayName} already runs as administrator so open it from the tray",
                    AppInfo.DisplayName,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );
            }

            Shutdown();
            return;
        }

        if (!isFirstInstance)
        {
            WindowFocus.HandOver();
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
        Directory.CreateDirectory(AppInfo.DataDirectory);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", AppInfo.WebViewDirectory);

        Environment.SetEnvironmentVariable(
            "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            $"{Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")} --autoplay-policy=no-user-gesture-required".Trim()
        );

        _ = Task.Run(CacheFolders.DeleteLeftovers);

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
            $"Started {AppInfo.DisplayName}: Version={AppInfo.VersionText}, Windows={AppInfo.WindowsText}, DotNet={Environment.Version}, Threads={Environment.ProcessorCount}, InTray={startsInTray}, Sandboxed={AppInfo.SandboxRoot is not null}"
        );
        var controller = new CaptureController();
        LetsClip.Services.Media.ClipLibrary.IconOf = source =>
        {
            var game = controller.GameNamed(source);
            return GameTile.FileAsync(game?.Path, game is { IsGame: false } ? null : source);
        };
        s_logger.Info($"Read Settings: {controller.Settings.ToLog()}");

        if (controller.Settings.StartWithWindows && Updater.IsStartupTurnedOff())
        {
            controller.UpdateSettings(settings => settings with { StartWithWindows = false });
        }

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
                configuration.PopoverOptions.OverflowPadding,
                configuration.PopoverOptions.ModalOverlay
            ) = (8, 8, true);
        });

        services.AddSingleton(controller);
        services.AddSingleton(shell);

        var window = new MainWindow(services.BuildServiceProvider(), controller, shell);
        MainWindow = window;
        Tray = new Tray(window, controller, shell);
        WatchSystem(controller);
        SessionEnding += (_, ending) => ending.Cancel = Tray.EndSession();
        Answer(_showSignal!, window.ShowFromTray);
        _exitSignal = SignalFor(Updater.ExitSignal);
        Answer(_exitSignal, () => _ = Tray.ExitAsync("Asked By Another Copy"));
        _checkSignal = SignalFor(Tray.CheckSignal);
        Answer(_checkSignal, Tray.CheckNow);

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

        if (
            Version.TryParse(controller.Settings.AttemptedUpdate?.TrimStart('v'), out var attempted)
            && attempted <= AppInfo.Version
        )
        {
            controller.UpdateSettings(settings => settings with { AttemptedUpdate = null });
        }

        _ = Task.Run(() =>
        {
            Updater.HoldUnpackedFiles();
            Updater.DeleteOldUnpackedVersions();
        });

        using var self = System.Diagnostics.Process.GetCurrentProcess();
        s_logger.Info(
            $"Finished Starting: Took={(DateTime.Now - self.StartTime).TotalMilliseconds:0} ms"
        );
        Updater.DeleteOtherVersions();
    }

    private static EventWaitHandle SignalFor(string signal)
    {
        return new EventWaitHandle(false, EventResetMode.AutoReset, AppInfo.SignalName(signal));
    }

    private void Answer(EventWaitHandle signal, Action act)
    {
        ThreadPool.RegisterWaitForSingleObject(
            signal,
            (_, _) => Dispatcher.InvokeAsync(act),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false
        );
    }

    private void Uninstall()
    {
        var clips = Services.Storage.UserSettings.Load().ClipsDirectory;

        var uninstalled = Updater.Uninstall();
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
        Updater.DeleteInstallAfterExit([AppInfo.WebViewDirectory, AppInfo.LocalDirectory], clips);
        Shutdown();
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
                or SessionSwitchReason.SessionLogoff => controller.HoldAsync(CaptureHolds.Locked),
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
                PowerModes.Suspend => controller.HoldAsync(CaptureHolds.Asleep),
                PowerModes.Resume => controller.ReleaseAsync(CaptureHolds.Asleep),
                _ => Task.CompletedTask,
            };
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => _ = controller.DisplaysChangedAsync();
    }
}
