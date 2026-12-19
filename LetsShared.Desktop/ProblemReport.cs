using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using LetsShared.Desktop.Updates;

namespace LetsShared.Desktop;

internal static partial class ProblemReport
{
    private const int LogLines = 400;
    private const int MostCharacters = 60_000;

    static ProblemReport()
    {
        Debug.Assert(SelfTestPasses(), "ProblemReport SelfTest Failed");
    }

    public static string IssueUrl()
    {
        var app = Updater.App;
        var body =
            $"{app.Name} {app.VersionText} on Windows 11 Build {Environment.OSVersion.Version.Build}\n\nWhat happened:\n\n\nPaste the log from your clipboard here:\n";
        return $"{app.RepositoryUrl}/issues/new?body={Uri.EscapeDataString(body)}";
    }

    public static string RecentLog(string logsFolder, string privacyNote, string? privateLogger)
    {
        try
        {
            var files = new DirectoryInfo(logsFolder)
                .EnumerateFiles("*.txt")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(2)
                .ToArray();
            if (files.Length == 0)
            {
                return "No log yet";
            }

            var entries = WithoutLogger(LinesOf(files[0]), privateLogger).ToList();

            if (entries.Count < LogLines && files.Length > 1)
            {
                entries.InsertRange(0, WithoutLogger(LinesOf(files[1]), privateLogger));
            }

            var text = string.Join('\n', entries);

            var lines = Scrub(text[Math.Max(0, text.Length - MostCharacters)..]).Split('\n');
            var kept = lines[Math.Max(0, lines.Length - LogLines)..]
                .SkipWhile(line => !EntryStart().IsMatch(line));
            return $"{privacyNote}\n\n{string.Join('\n', kept)}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"The log could not be read, {exception.GetType().Name}";
        }
    }

    private static string[] LinesOf(FileInfo file)
    {
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n');
    }

    private static IEnumerable<string> WithoutLogger(IEnumerable<string> lines, string? logger)
    {
        var dropping = false;
        foreach (var line in lines)
        {
            if (EntryStart().Match(line) is { Success: true } start)
            {
                dropping = start.Groups["logger"].Value == logger;
            }

            if (!dropping)
            {
                yield return line;
            }
        }
    }

    private static string Scrub(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var written in new[] { profile, JsonEncodedText.Encode(profile).ToString() })
        {
            text = text.Replace(written, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }

        text = Address().Replace(text, "[Address]");

        foreach (var name in new[] { Environment.MachineName, Environment.UserName })
        {
            if (name.Length > 2)
            {
                text = Regex.Replace(
                    text,
                    $@"\b{Regex.Escape(name)}\b",
                    "[Name]",
                    RegexOptions.IgnoreCase
                );
            }
        }

        return text;
    }

    [GeneratedRegex(
        @"(?<![\w:.])(?:(?:[0-9a-f]{1,4}:){7}[0-9a-f]{1,4}|(?:[0-9a-f]{1,4}:){1,6}:(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,5})?|::[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,6})(?![\w:])|(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?!\.?\d)",
        RegexOptions.IgnoreCase
    )]
    private static partial Regex Address();

    [GeneratedRegex(
        @"^(?:\[\d{4}-\d\d-\d\d [\d:.]+\] \[\w+\] (?<logger>\S+)|\d{4}-\d\d-\d\d [\d:.]+\|\w+\|(?<logger>[^|]+)\|)"
    )]
    private static partial Regex EntryStart();

    private static bool SelfTestPasses()
    {
        string[] log =
        [
            "2026-12-12 10:22:33.4444|INFO|App.Page|Gave Ben A Seat",
            "[Ben] Joined",
            "[2026-12-12 10:22:34.000] [INFO] App",
            "    Started",
            "2026-12-12 10:22:35.0000|INFO|App.Page|Turned Away Ben",
        ];
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Scrub($"{profile}\\A {JsonEncodedText.Encode(profile)}\\\\B")
                == @"%USERPROFILE%\A %USERPROFILE%\\B"
            && WithoutLogger(log, "App.Page").SequenceEqual(log[2..4])
            && WithoutLogger(log, "App").SequenceEqual([log[0], log[1], log[4]])
            && WithoutLogger(log, null).SequenceEqual(log)
            && Address()
                .Replace(
                    "From 192.168.1.20:3478 Via [fe80::1c2d:3e4f]:9 Or 2001:db8:0:0:0:0:2:1, At 10:22:33.444",
                    "[Address]"
                ) == "From [Address]:3478 Via [[Address]]:9 Or [Address], At 10:22:33.444"
            && Address().Replace("Version=11.0.4370.26 Of 1.2.3.4.5 And v2.1.20", "-")
                == "Version=11.0.4370.26 Of 1.2.3.4.5 And v2.1.20"
            && Address().Replace("Ended At ::1.", "-") == "Ended At -."
            && EntryStart().IsMatch("[2026-12-12 10:22:33.444] [INFO] App")
            && EntryStart().IsMatch("2026-12-12 10:22:33.4444|INFO|App|Started")
            && !EntryStart().IsMatch("    Started The App")
            && !EntryStart().IsMatch("[Address] Joined");
    }
}
