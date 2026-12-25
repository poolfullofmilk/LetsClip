using System.ComponentModel;
using System.Windows;
using LetsShared.Desktop.Interop;

namespace LetsShared.Desktop.Updates;

public static partial class Updater
{
    private static readonly List<EventWaitHandle> s_signals = [];

    private static bool StartsInTray => Environment.GetCommandLineArgs().Contains(TrayArgument);

    public static bool IsFirstInstance()
    {
        try
        {
            var show = new EventWaitHandle(
                false,
                EventResetMode.AutoReset,
                App.ShowSignalName,
                out var isFirst
            );
            s_signals.Add(show);
            if (!isFirst)
            {
                WindowFocus.HandOver();
                show.Set();
                EndSetup();
            }

            return isFirst;
        }
        catch (UnauthorizedAccessException)
        {
            s_logger.Warn("Left The Start To A Copy Run As Administrator");
            if (StartsInTray)
            {
                EndSetup();
            }
            else
            {
                Tell(
                    App.RunsInTray
                        ? $"{App.Name} already runs as administrator so open it from the tray"
                        : $"{App.Name} already runs as administrator",
                    MessageBoxImage.Information
                );
            }

            return false;
        }
    }

    public static void Answer(string signalName, Action act, bool once = false)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, signalName);
        s_signals.Add(signal);
        ThreadPool.RegisterWaitForSingleObject(
            signal,
            (_, _) => Application.Current?.Dispatcher.InvokeAsync(act),
            null,
            Timeout.Infinite,
            once
        );
    }

    public static void Tell(string text, MessageBoxImage icon)
    {
        EndSetup();
        MessageBox.Show(text, App.Name, MessageBoxButton.OK, icon);
    }

    public static void EndFailedStart(
        Exception exception,
        string? previousVersion,
        string logsFolder
    )
    {
        s_logger.Fatal(exception, "Failed To Start");
        if (previousVersion is not null)
        {
            EndSetup();
            try
            {
                Launch(previousVersion, StartsInTray);
                return;
            }
            catch (Win32Exception refused)
            {
                s_logger.Warn($"Failed To Go Back: Error={refused.GetType().Name}");
            }
        }

        Tell(
            $"{App.Name} could not start, see the log in {Paths.Shown(logsFolder)}",
            MessageBoxImage.Error
        );
    }
}
