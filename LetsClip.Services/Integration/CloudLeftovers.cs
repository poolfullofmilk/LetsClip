using LetsClip.Data.Helpers;

namespace LetsClip.Services.Integration;

public static class CloudLeftovers
{
    private static readonly string s_filePath = Path.Combine(
        AppInfo.DataDirectory,
        "cloud-leftovers.txt"
    );

    private static readonly Lock s_gate = new();

    private static readonly HashSet<string> s_links = Load();

    private static readonly HashSet<string> s_uploading = [];

    public static HashSet<string> Links
    {
        get
        {
            lock (s_gate)
            {
                return [.. s_links];
            }
        }
    }

    public static string[] Abandoned
    {
        get
        {
            lock (s_gate)
            {
                return [.. s_links.Except(s_uploading)];
            }
        }
    }

    public static void Begin(string link)
    {
        lock (s_gate)
        {
            s_uploading.Add(link);
            s_links.Add(link);
            Save();
        }
    }

    public static void Leave(string link)
    {
        lock (s_gate)
        {
            s_uploading.Remove(link);
            s_links.Add(link);
            Save();
        }
    }

    public static void Clear(string link)
    {
        lock (s_gate)
        {
            s_uploading.Remove(link);
            if (s_links.Remove(link))
            {
                Save();
            }
        }
    }

    private static HashSet<string> Load()
    {
        try
        {
            return File.Exists(s_filePath) ? [.. File.ReadAllLines(s_filePath)] : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Save()
    {
        try
        {
            if (s_links.Count == 0)
            {
                File.Delete(s_filePath);
                return;
            }

            Directory.CreateDirectory(AppInfo.DataDirectory);
            File.WriteAllLines(s_filePath + ".tmp", s_links);
            File.Move(s_filePath + ".tmp", s_filePath, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { }
    }
}
