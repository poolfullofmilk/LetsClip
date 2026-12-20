using System.Diagnostics;
using System.Net;
using System.Text.Json;
using LetsClip.Data.Helpers;
using LetsClip.Services.Integration;
using NLog;

namespace LetsClip.Services.Games;

public static class GameIcons
{
    private sealed record ListedExecutable(
        string? Name,
        string? Os,
        bool IsLauncher,
        string? Arguments
    );

    private sealed record ListedGame(
        string? Id,
        string? Name,
        string? IconHash,
        string[]? Aliases,
        ListedExecutable[]? Executables
    );

    private sealed record ListedIcon(string? Icon);

    private const string Applications = "https://discord.com/api/v10/applications";
    private const string Pictures = "https://cdn.discordapp.com/app-icons";

    private static readonly Logger s_logger = LogManager.GetCurrentClassLogger();

    private static readonly HttpClient s_client = new(
        new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }
    )
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static readonly JsonSerializerOptions s_naming = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly string s_list = Path.Combine(
        AppInfo.ThumbnailsDirectory,
        "game-icons.tsv"
    );

    private static int s_renewing;

    static GameIcons()
    {
        Debug.Assert(SelfTestPasses());
    }

    public static long ListedAt => File.Exists(s_list) ? File.GetLastWriteTimeUtc(s_list).Ticks : 0;

    public static async Task<bool> RenewAsync()
    {
        if (
            DateTime.UtcNow - File.GetLastWriteTimeUtc(s_list) < TimeSpan.FromDays(7)
            || Interlocked.Exchange(ref s_renewing, 1) == 1
        )
        {
            return false;
        }

        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            using var answer = await s_client.GetAsync(
                $"{Applications}/detectable",
                HttpCompletionOption.ResponseHeadersRead,
                limit.Token
            );
            answer.EnsureSuccessStatusCode();
            await using var body = await answer.Content.ReadAsStreamAsync(limit.Token);

            List<string> lines = [];
            List<string> aliases = [];
            await foreach (
                var game in JsonSerializer.DeserializeAsyncEnumerable<ListedGame>(
                    body,
                    s_naming,
                    limit.Token
                )
            )
            {
                if (game is not { Id: { } id, Name: { } name })
                {
                    continue;
                }

                var icon = $"\t{id}\t{game.IconHash}";
                lines.AddRange(ExecutablesOf(game).Select(executable => executable + icon));
                lines.Add(PlainName(name) + icon);
                aliases.AddRange((game.Aliases ?? []).Select(alias => PlainName(alias) + icon));
            }

            if (lines.Count == 0)
            {
                throw new InvalidDataException("No Games Listed");
            }

            var temporary = $"{s_list}.tmp";
            await File.WriteAllLinesAsync(temporary, [.. lines, .. aliases], limit.Token);
            File.Move(temporary, s_list, overwrite: true);
            s_logger.Info($"Renewed The List Of Game Icons: Names={lines.Count + aliases.Count}");
            return true;
        }
        catch (Exception exception)
            when (NetworkTrouble.IsPassing(exception, CancellationToken.None)
                || exception is UnauthorizedAccessException
            )
        {
            s_logger.Warn(
                $"Failed To Renew The List Of Game Icons: Error={exception.GetType().Name}"
            );
            return false;
        }
        finally
        {
            s_renewing = 0;
        }
    }

    public static async Task<byte[]?> PictureAsync(string? path, string? name)
    {
        if (
            !File.Exists(s_list)
            || Find(File.ReadLines(s_list), path, name) is not [_, var id, var icon]
        )
        {
            return null;
        }

        if (icon.Length == 0)
        {
            var about = await s_client.GetStringAsync($"{Applications}/{id}/rpc");
            icon = JsonSerializer.Deserialize<ListedIcon>(about, s_naming)?.Icon;
        }

        return icon is null
            ? null
            : await s_client.GetByteArrayAsync($"{Pictures}/{id}/{icon}.png?size=128");
    }

    public static string PlainName(string name)
    {
        return string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }

    private static IEnumerable<string> ExecutablesOf(ListedGame game)
    {
        return (game.Executables ?? [])
            .Where(executable =>
                executable is { Name: not null, Os: "win32", IsLauncher: false }
                && (executable.Arguments is null || executable.Name.Contains('/'))
            )
            .Select(executable => executable.Name!.ToLowerInvariant());
    }

    private static string[]? Find(IEnumerable<string> lines, string? path, string? name)
    {
        var folders = path?.ToLowerInvariant().Split('\\') ?? [];
        List<string> keys =
        [
            .. folders.Select((_, index) => string.Join('/', folders[index..])),
            PlainName(name ?? ""),
        ];
        return lines
            .Select(line => line.Split('\t'))
            .Where(entry => entry[0].Length > 0 && keys.Contains(entry[0]))
            .MinBy(entry => keys.IndexOf(entry[0]));
    }

    private static bool SelfTestPasses()
    {
        string[] lines =
        [
            "game.exe\t1\ta",
            "peak/peak.exe\t2\tb",
            "peak\t3\tc",
            "\t4\td",
            "rainbowsixsiege\t5\t",
        ];
        return Find(lines, @"D:\Steam\PEAK\PEAK.exe", null) is [_, "2", "b"]
            && Find(lines, @"D:\Other\Peak.exe", "P.E.A.K.") is [_, "3", "c"]
            && Find(lines, @"D:\Other\Game.exe", "Peak") is [_, "1", "a"]
            && Find(lines, null, "Rainbow Six: Siege") is [_, "5", ""]
            && Find(lines, @"D:\Other\Tool.exe", "???") is null;
    }
}
