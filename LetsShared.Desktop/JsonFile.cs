using System.Text.Json;
using NLog;

namespace LetsShared.Desktop;

public static class JsonFile
{
    private const int MostTries = 20;

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();
    private static readonly Lock s_gate = new();
    private static readonly TimeSpan s_retry = TimeSpan.FromMilliseconds(50);
    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = true };

    public static T Load<T>(string path, T missing)
        where T : class
    {
        lock (s_gate)
        {
            return Read(path, missing) ?? missing;
        }
    }

    public static void Update<T>(string path, T missing, Func<T, T> change)
        where T : class
    {
        lock (s_gate)
        {
            if (Read(path, missing) is not { } stored)
            {
                return;
            }

            var changed = change(stored);
            if (!changed.Equals(stored))
            {
                Write(path, changed);
            }
        }
    }

    private static T? Read<T>(string path, T missing)
        where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var text = File.ReadAllText(path);
                return JsonSerializer.Deserialize<T>(text) ?? missing;
            }
            catch (Exception exception)
                when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return missing;
            }
            catch (Exception exception)
                when (exception is IOException or JsonException && attempt < MostTries)
            {
                Thread.Sleep(s_retry);
            }
            catch (JsonException)
            {
                return SetAside(path) ? missing : null;
            }
            catch (Exception exception) when (IsDiskFailure(exception))
            {
                Log("Read", path, exception);
                return null;
            }
        }
    }

    private static void Write<T>(string path, T value)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temporary = path + ".tmp";
                using (var stream = File.Create(temporary))
                {
                    JsonSerializer.Serialize(stream, value, s_json);
                    stream.Flush(flushToDisk: true);
                }

                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception exception) when (IsDiskFailure(exception) && attempt < MostTries)
            {
                Thread.Sleep(s_retry);
            }
            catch (Exception exception) when (IsDiskFailure(exception))
            {
                Log("Save", path, exception);
                return;
            }
        }
    }

    private static bool SetAside(string path)
    {
        try
        {
            File.Move(path, path + ".damaged", overwrite: true);
            s_logger.Warn($"Set A Damaged File Aside: File={Path.GetFileName(path)}");
            return true;
        }
        catch (Exception exception) when (IsDiskFailure(exception))
        {
            Log("Set Aside", path, exception);
            return false;
        }
    }

    private static bool IsDiskFailure(Exception exception)
    {
        return exception is IOException or UnauthorizedAccessException;
    }

    private static void Log(string what, string path, Exception exception)
    {
        s_logger.Warn(
            $"Failed To {what} A File: File={Path.GetFileName(path)}, Error={exception.GetType().Name}"
        );
    }
}
