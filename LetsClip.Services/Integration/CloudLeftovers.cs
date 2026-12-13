using LetsClip.Data.Helpers;

namespace LetsClip.Services.Integration;

public static class CloudLeftovers
{
    private static readonly string s_filePath = Path.Combine(
        AppInfo.DataDirectory,
        "cloud-leftovers.txt"
    );

    private static readonly Lock s_gate = new();

    // Stored Links No Clip Holds, Until The Cloud Lets Go
    private static readonly HashSet<string> s_links = Load();

    // An Upload Still Running Is Not Left Over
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
        // Noted First, So A Crash Leaves A Trace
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
        // A Clip Holds It, Or The Cloud Let Go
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
            // Only Space Is Lost, Never A Clip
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
            File.WriteAllLines(s_filePath, s_links);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Still Known Until LetsClip Exits
        }
    }
}
