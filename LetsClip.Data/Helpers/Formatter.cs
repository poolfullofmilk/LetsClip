using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LetsClip.Data.Helpers;

public static partial class Formatter
{
    private static readonly CultureInfo s_invariant = CultureInfo.InvariantCulture;

    static Formatter()
    {
        Debug.Assert(SelfTestPasses());
    }

    // Shown Numbers Follow The Windows Format
    private static CultureInfo Shown => CultureInfo.CurrentCulture;

    private static string Point => Shown.NumberFormat.NumberDecimalSeparator;

    public static string FormatSize(long bytes)
    {
        // Decimal Units Like The Size Target, Never A ,0
        return bytes switch
        {
            // Just Under A Unit Rounds Up Into It, Never 1000
            >= 999_950_000 => (bytes / 1e9).ToString("0.##", Shown) + " GB",
            >= 999_500 => (bytes / 1e6).ToString("0.#", Shown) + " MB",
            // Empty Reads 0 KB, Anything Else At Least 1
            _ => (bytes > 0 ? Math.Max(1, (long)Math.Round(bytes / 1e3)) : 0).ToString(Shown)
                + " KB",
        };
    }

    public static string FormatDuration(double seconds)
    {
        // Zero Parts Left Out, 8m30,5s Or 1h2m
        var tenths = (long)TenthsOf(seconds);
        var hours = tenths / 36000;
        var minutes = tenths / 600 % 60;
        var rest = tenths % 600 / 10.0;
        var text = (hours > 0 ? $"{hours}h" : "") + (minutes > 0 ? $"{minutes}m" : "");
        return rest > 0 || text.Length == 0 ? text + rest.ToString("0.#", Shown) + "s" : text;
    }

    public static string FormatSeconds(double seconds)
    {
        // Plain Seconds To A Tenth, 90,5 For 1m30,5s
        return (TenthsOf(seconds) / 10).ToString("0.#", Shown);
    }

    private static double TenthsOf(double seconds)
    {
        // Float Noise Absorbed, Then Halves Go Up Like The Page
        return Math.Round(Math.Round(Math.Max(0, seconds) * 10, 6), MidpointRounding.AwayFromZero);
    }

    public static double? ParseDuration(string? text)
    {
        // The Shown Form Or Plain Seconds Read Back
        var match = DurationText()
            .Match((text ?? "").Replace(Point, ".").Replace(" ", "").ToLowerInvariant());
        if (!match.Success || match.Length == 0)
        {
            return null;
        }

        double Part(string name) =>
            match.Groups[name].Success
                ? double.Parse(match.Groups[name].Value.Replace(',', '.'), s_invariant)
                : 0;
        return TenthsOf((Part("hours") * 3600) + (Part("minutes") * 60) + Part("seconds")) / 10;
    }

    [GeneratedRegex(
        @"^(?:(?:(?<hours>[0-9]+):)?(?<minutes>[0-9]+):|(?:(?<hours>[0-9]+)h)?(?:(?<minutes>[0-9]+)m)?)(?:(?<seconds>[0-9]+(?:[.,][0-9]*)?)s?)?$"
    )]
    private static partial Regex DurationText();

    public static bool Finds(string text, string? query)
    {
        // Capitals And Accents Never Hide A Match
        return CultureInfo.CurrentCulture.CompareInfo.IndexOf(
                text,
                query?.Trim() ?? "",
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace
            ) >= 0;
    }

    public static string? CleanName(string? name)
    {
        // Trademark Marks Go, Their Spaces With Them
        var cleaned = Spaces().Replace(Trademarks().Replace(name ?? "", ""), " ").Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }

    [GeneratedRegex(@"\((R|TM)\)|®|™", RegexOptions.IgnoreCase)]
    private static partial Regex Trademarks();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string FormatDay(DateTimeOffset time, DateTime? today)
    {
        // The Day And Month, Other Years Named
        var day = time.ToLocalTime().Date;
        var ordinal = day.Day % 100 is 11 or 12 or 13
            ? "th"
            : (day.Day % 10) switch
            {
                1 => "st",
                2 => "nd",
                3 => "rd",
                _ => "th",
            };
        return $"{day.Day}{ordinal} of {MonthOf(day, today ?? DateTime.Today)}";
    }

    private static string MonthOf(DateTime day, DateTime today)
    {
        return day.ToString(day.Year == today.Year ? "MMMM" : "MMMM yyyy", s_invariant);
    }

    public static string FormatGroup(DateTimeOffset time, DateTime today)
    {
        // Today, Yesterday, This Week, Last Week, Then Each Month
        var day = time.ToLocalTime().Date;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return day >= today ? "Today"
            : day == today.AddDays(-1) ? "Yesterday"
            : day >= monday ? "This Week"
            : day >= monday.AddDays(-7) ? "Last Week"
            : MonthOf(day, today);
    }

    // The Time Alone, Where The Day Is Said Already
    public static string FormatTime(DateTimeOffset time)
    {
        return $"at {time.ToLocalTime().ToString("H'h'mm", s_invariant)}";
    }

    public static string FormatDateTime(DateTimeOffset time, DateTime? today = null)
    {
        return $"{FormatDay(time, today)} {FormatTime(time)}";
    }

    public static string FormatResolution(int width, int height)
    {
        return $"{width} × {height}";
    }

    public static string FormatFrameRate(double rate)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{rate:0} FPS");
    }

    public static string FormatLines(int lines)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{lines}p");
    }

    private static bool SelfTestPasses()
    {
        var evening = new DateTimeOffset(new DateTime(2026, 11, 4, 22, 43, 5, DateTimeKind.Local));
        var morning = new DateTimeOffset(new DateTime(2026, 11, 6, 8, 5, 0, DateTimeKind.Local));
        var today = new DateTime(2026, 11, 6);
        return FormatDateTime(morning, today) == "6th of November at 8h05"
            && FormatDateTime(morning.AddHours(-9), today) == "5th of November at 23h05"
            && FormatDateTime(evening, today) == "4th of November at 22h43"
            && FormatDateTime(morning.AddDays(1), today) == "7th of November at 8h05"
            && FormatTime(morning) == "at 8h05"
            && FormatTime(evening) == "at 22h43"
            && FormatDay(morning.AddDays(-5), today) == "1st of November"
            && FormatDay(morning.AddDays(-4), today) == "2nd of November"
            && FormatDay(morning.AddDays(-3), today) == "3rd of November"
            && FormatDay(morning.AddDays(5), today) == "11th of November"
            && FormatDay(morning.AddDays(6), today) == "12th of November"
            && FormatDay(morning.AddDays(7), today) == "13th of November"
            && FormatDay(morning.AddDays(15), today) == "21st of November"
            && FormatDay(morning.AddDays(16), today) == "22nd of November"
            && FormatDay(morning.AddDays(17), today) == "23rd of November"
            && FormatDay(morning.AddDays(-6), today) == "31st of October"
            && FormatDateTime(morning.AddYears(-1), today) == "6th of November 2025 at 8h05"
            && FormatDateTime(morning, DateTime.MinValue) == "6th of November 2026 at 8h05"
            && FormatGroup(morning, today) == "Today"
            && FormatGroup(morning.AddDays(-1), today) == "Yesterday"
            && FormatGroup(evening, today) == "This Week"
            && FormatGroup(morning.AddDays(-4), today) == "This Week"
            && FormatGroup(morning.AddDays(-5), today) == "Last Week"
            && FormatGroup(morning.AddDays(-11), today) == "Last Week"
            && FormatGroup(morning.AddDays(-12), today) == "October"
            && FormatGroup(morning.AddMonths(-11), today) == "December 2025"
            && FormatDuration(11.45 - 10.4) == $"1{Point}1s"
            && FormatSeconds(2.3 - 1.25) == $"1{Point}1"
            && FormatSize(20_000_000) == "20 MB"
            && FormatSize(20_540_000) == $"20{Point}5 MB"
            && FormatSize(2_000_000_000) == "2 GB"
            && FormatSize(999_499) == "999 KB"
            && FormatSize(999_700) == "1 MB"
            && FormatSize(999_949_999) == $"999{Point}9 MB"
            && FormatSize(999_960_000) == "1 GB"
            && FormatSize(0) == "0 KB"
            && FormatSize(200) == "1 KB"
            && FormatSize(1_250_000_000) == $"1{Point}25 GB"
            && FormatResolution(1920, 1080) == "1920 × 1080"
            && FormatFrameRate(59.94) == "60 FPS"
            && FormatDuration(0) == "0s"
            && FormatDuration(0.25) == $"0{Point}3s"
            && FormatSeconds(0.25) == $"0{Point}3"
            && ParseDuration("0.25") == 0.3
            && FormatDuration(30.3) == $"30{Point}3s"
            && FormatDuration(510.54) == $"8m30{Point}5s"
            && FormatDuration(59.96) == "1m"
            && FormatDuration(3725) == "1h2m5s"
            && FormatDuration(7500) == "2h5m"
            && ParseDuration("23,5") == 23.5
            && ParseDuration("23.54s") == 23.5
            && ParseDuration(" 1m 30,5s") == 90.5
            && ParseDuration("1m") == 60
            && ParseDuration("1h2m5s") == 3725
            && ParseDuration("1:30") == 90
            && ParseDuration("0:02,5") == 2.5
            && ParseDuration("1:02:05") == 3725
            && ParseDuration("1:2:3:4") is null
            && Finds("Café Überwatch", " cafe ")
            && Finds("Überwatch", "uber")
            && Finds("Clip", " ")
            && !Finds("Clip", "x")
            && ParseDuration(FormatDuration(510.54)) == 510.5
            && FormatSeconds(90.54) == $"90{Point}5"
            && ParseDuration(FormatSeconds(90.54)) == 90.5
            && ParseDuration("") is null
            && ParseDuration("abc") is null
            && ParseDuration("-3") is null
            && ParseDuration("۱:۳۰") is null
            && CleanName("Microsoft® Windows® Operating System")
                == "Microsoft Windows Operating System"
            && CleanName(" Battlefield™ 2042 ") == "Battlefield 2042"
            && CleanName("Realtek(R) Audio") == "Realtek Audio"
            && CleanName("(TM)") is null;
    }
}
