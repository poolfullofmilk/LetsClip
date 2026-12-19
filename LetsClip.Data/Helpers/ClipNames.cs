using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LetsClip.Data.Helpers;

public static partial class ClipNames
{
    private const string DateFormat = "yyyy-MM-dd HH-mm-ss";

    private const int MaximumNameLength = 120;

    private static readonly char[] s_refused = Path.GetInvalidFileNameChars();

    static ClipNames()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static string SourceOf(string? game, int? monitor)
    {
        return game ?? (monitor is { } number ? $"Monitor {number}" : "Monitor");
    }

    public static string For(string source, DateTimeOffset recordedAt)
    {
        return $"{FileSafe(source) ?? AppInfo.DisplayName} {recordedAt.ToLocalTime().ToString(DateFormat, CultureInfo.InvariantCulture)}";
    }

    public static DateTimeOffset? DateOf(string name)
    {
        var match = GeneratedName().Match(name);
        return
            match.Success
            && DateTime.TryParseExact(
                match.Groups["stamp"].Value,
                DateFormat,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,
                out var stamp
            )
            ? new DateTimeOffset(stamp)
            : null;
    }

    public static (string? Game, int? Monitor) SourceFrom(string name)
    {
        if (DateOf(name) is null)
        {
            return (null, null);
        }

        var source = GeneratedName().Match(name).Groups["source"].Value;
        if (source is AppInfo.DisplayName or "Monitor")
        {
            return (null, null);
        }

        return MonitorName().Match(source) is { Success: true } monitor
            ? (null, int.Parse(monitor.Groups["number"].Value, CultureInfo.InvariantCulture))
            : (source, null);
    }

    public static string? FileSafe(string? title)
    {
        var cleaned = string.Concat(
                (title ?? "").Where(character => !s_refused.Contains(character))
            )
            .Trim()
            .TrimEnd('.');
        if (cleaned.Length > MaximumNameLength)
        {
            var cut = char.IsHighSurrogate(cleaned[MaximumNameLength - 1]) ? 1 : 0;
            cleaned = cleaned[..(MaximumNameLength - cut)].TrimEnd(' ', '.');
        }

        return cleaned.Length == 0 ? null
            : ReservedName().IsMatch(cleaned) ? $"Clip {cleaned}"
            : cleaned;
    }

    [GeneratedRegex(@"^(?<source>\S.*) (?<stamp>\d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2})( \(\d+\))?$")]
    private static partial Regex GeneratedName();

    [GeneratedRegex(@"^Monitor (?<number>\d{1,2})$")]
    private static partial Regex MonitorName();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedName();

    private static bool SelfTestPasses()
    {
        var evening = new DateTimeOffset(new DateTime(2026, 11, 4, 22, 43, 5, DateTimeKind.Local));
        return For("Overwatch", evening) == "Overwatch 2026-11-04 22-43-05"
            && For("Monitor 2", evening) == "Monitor 2 2026-11-04 22-43-05"
            && For("Tom Clancy's Rainbow Six: Siege", evening)
                == "Tom Clancy's Rainbow Six Siege 2026-11-04 22-43-05"
            && For("<>", evening) == "LetsClip 2026-11-04 22-43-05"
            && SourceOf("Overwatch", 1) == "Overwatch"
            && SourceOf(null, 2) == "Monitor 2"
            && SourceOf(null, null) == "Monitor"
            && DateOf(For("Overwatch", evening)) == evening
            && DateOf("LetsClip 2026-11-04 22-43-05") == evening
            && DateOf("LetsClip 2026-11-04 22-43-05 (2)") == evening
            && DateOf("Monitor 2 2026-11-04 22-43-05") == evening
            && DateOf("LetsClip 2026-11-04 22-43-05 Ace") is null
            && DateOf("2026-11-04 22-43-05") is null
            && DateOf("Ace Clutch") is null
            && DateOf("LetsClip 2026-13-04 22-43-05") is null
            && SourceFrom("Overwatch 2026-11-04 22-43-05") == ("Overwatch", null)
            && SourceFrom("Tom Clancy's Rainbow Six Siege 2026-11-04 22-43-05 (2)")
                == ("Tom Clancy's Rainbow Six Siege", null)
            && SourceFrom("Monitor 2 2026-11-04 22-43-05") == (null, 2)
            && SourceFrom("Monitor 2026-11-04 22-43-05") == (null, null)
            && SourceFrom("LetsClip 2026-11-04 22-43-05") == (null, null)
            && SourceFrom("Ace Clutch") == (null, null)
            && SourceFrom("Overwatch 2026-13-04 22-43-05") == (null, null)
            && FileSafe(" Ace: 1v5? ") == "Ace 1v5"
            && FileSafe("Clutch...") == "Clutch"
            && FileSafe("<>|") is null
            && FileSafe(null) is null
            && FileSafe("CON") == "Clip CON"
            && FileSafe("nul.txt") == "Clip nul.txt"
            && FileSafe("lpt9") == "Clip lpt9"
            && FileSafe("Console") == "Console"
            && FileSafe(new string('x', 400))?.Length == MaximumNameLength;
    }
}
