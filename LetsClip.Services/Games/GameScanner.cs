using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsShared.Desktop;
using Microsoft.Win32;

namespace LetsClip.Services.Games;

public static partial class GameScanner
{
    private static readonly string[] s_executableRejectTokens =
    [
        "helper",
        "handler",
        "video",
        "service",
        "report",
        "uninstall",
        "setup",
    ];

    private static readonly string[] s_executableBonusTokens = ["win64", "shipping"];

    private static readonly Dictionary<string, string> s_displayNameAliases = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["valorant"] = "Valorant",
        ["robloxplayerbeta"] = "Roblox",
        ["ridewin64shipping"] = "RV There Yet",
    };

    private static readonly string[] s_executableSubdirectories =
    [
        "",
        "Binaries",
        @"Binaries\Win64",
        @"bin\win64",
        @"game\bin\win64",
        @"live\ShooterGame\Binaries\Win64",
        "Content",
    ];

    private static readonly string s_programData = Environment.GetFolderPath(
        Environment.SpecialFolder.CommonApplicationData
    );

    private static readonly string[] s_steamRoots =
    [
        @"C:\Program Files (x86)\Steam",
        @"C:\Program Files\Steam",
    ];

    private static readonly string[] s_rockstarRoots =
    [
        @"C:\Program Files\Rockstar Games",
        @"C:\Program Files (x86)\Rockstar Games",
    ];

    private static readonly string[] s_commonGameRoots = [@"C:\Games", @"D:\Games", @"E:\Games"];

    private static readonly HashSet<string> s_launcherKeys =
    [
        "launcher",
        "battle.net",
        "steam",
        "galaxyclient",
        "origin",
        "eadesktop",
        "upc",
    ];

    private static readonly HashSet<string> s_runtimeNames =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "java",
        "javaw",
        "python",
        "pythonw",
        "node",
        "electron",
    ];

    private static readonly string s_windows = Environment.GetFolderPath(
        Environment.SpecialFolder.Windows
    );

    private static readonly string[] s_sharedFolders =
    [
        .. new[]
        {
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.UserProfile,
        }.Select(Environment.GetFolderPath),
        s_windows,
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs"
        ),
    ];

    private static readonly ConcurrentBag<string> s_seenInFront = [];

    static GameScanner()
    {
        Debug.Assert(SelfTestPasses(), "GameScanner SelfTest Failed");
    }

    #region Scan
    public static IReadOnlyDictionary<string, AddedGame> Scan(string? frontExecutable)
    {
        Dictionary<string, AddedGame> installedGames = [with(StringComparer.OrdinalIgnoreCase)];
        var played = PlayedGames();

        if (frontExecutable is not null)
        {
            s_seenInFront.Add(frontExecutable);
        }

        List<string> ran = [.. played, .. s_seenInFront];

        var gameRoots = DiscoverSteamGameRoots()
            .Concat(DiscoverEpicGameRoots())
            .Concat(
                DiscoverRiotGameRoots()
                    .Concat(DiscoverRockstarGameRoots())
                    .Concat(DiscoverRobloxGameRoots())
                    .Concat(DiscoverXboxGameRoots())
                    .Concat(s_commonGameRoots.SelectMany(EnumerateDirectoriesSafely))
                    .Select(folder => new GameRoot(folder))
            );

        foreach (var (rootDirectory, name) in gameRoots)
        {
            var folderName = new DirectoryInfo(rootDirectory).Name;
            var executables = ProgramsIn(rootDirectory, folderName, ran);
            if (executables is [] && ResolveMainExecutable(rootDirectory, folderName) is { } guess)
            {
                executables = [guess];
            }

            foreach (var executablePath in executables)
            {
                var processName = NormalizeProcessKey(
                    Path.GetFileNameWithoutExtension(executablePath)
                );

                if (processName.Length >= 2 && !s_launcherKeys.Contains(processName))
                {
                    installedGames.TryAdd(
                        processName,
                        new AddedGame(
                            processName,
                            BuildDisplayName(name, folderName, processName),
                            executablePath
                        )
                    );
                }
            }
        }

        foreach (var game in GamesOfPrograms(played))
        {
            installedGames.TryAdd(game.Key, game);
        }

        return installedGames;
    }

    private static List<string> ProgramsIn(
        string rootDirectory,
        string folderName,
        List<string> ran
    )
    {
        var programs = ran.Where(path => Paths.IsInside(path, rootDirectory))
            .OrderByDescending(path =>
                ScoreExecutable(Path.GetFileNameWithoutExtension(path), folderName)
            )
            .ToList();
        var games = programs.FindAll(path =>
            !Path.GetFileName(path).Contains("launcher", StringComparison.OrdinalIgnoreCase)
        );
        return games is [] ? programs : games;
    }

    private static string BuildDisplayName(string? name, string folderName, string processName)
    {
        if (s_displayNameAliases.TryGetValue(processName, out var alias))
        {
            return alias;
        }

        return Formatter.CleanName(name)
            ?? (
                folderName.Any(char.IsUpper) || folderName.Contains(' ')
                    ? folderName
                    : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(folderName)
            );
    }

    private static string? ResolveMainExecutable(string rootDirectory, string folderName)
    {
        return s_executableSubdirectories
            .SelectMany(subdirectory =>
                EnumerateFilesSafely(Path.Combine(rootDirectory, subdirectory), "*.exe")
            )
            .Concat(
                EnumerateDirectoriesSafely(rootDirectory)
                    .SelectMany(directory =>
                        EnumerateFilesSafely(
                            Path.Combine(directory, @"Binaries\Win64"),
                            "*-Shipping.exe"
                        )
                    )
            )
            .Where(path => !IsRejectedExecutable(Path.GetFileNameWithoutExtension(path)))
            .MaxBy(path => ScoreExecutable(Path.GetFileNameWithoutExtension(path), folderName));
    }

    private static bool IsRejectedExecutable(string executableName) =>
        s_executableRejectTokens.Any(token =>
            executableName.Contains(token, StringComparison.OrdinalIgnoreCase)
        );

    private static int ScoreExecutable(string executableName, string folderName)
    {
        var score =
            (
                s_executableBonusTokens.Count(token =>
                    executableName.Contains(token, StringComparison.OrdinalIgnoreCase)
                ) * 3
            ) - (executableName.Contains("launcher", StringComparison.OrdinalIgnoreCase) ? 5 : 0);

        if (executableName.Equals(folderName, StringComparison.OrdinalIgnoreCase))
        {
            score += 4;
        }
        else if (folderName.Contains(executableName, StringComparison.OrdinalIgnoreCase))
        {
            score += 2;
        }

        return score;
    }

    public static string NormalizeProcessKey(string name)
    {
        var cleaned = name.Replace("_", "").Replace("-", "").ToLowerInvariant();

        if (
            cleaned is "acs" or "acsx86"
            || (cleaned.Contains("assettocorsa") && !cleaned.Contains("evo"))
        )
        {
            return "assettocorsa";
        }

        return cleaned.Contains("valorant") ? "valorant" : cleaned;
    }

    public static bool IsWindowsOwn(string? path)
    {
        return Paths.IsInside(path, s_windows);
    }
    #endregion

    #region Start Menu
    public static List<AddedGame> ScanStartMenu()
    {
        List<AddedGame> apps = [];
        try
        {
            dynamic shell = Activator.CreateInstance(
                Type.GetTypeFromProgID("WScript.Shell")
                    ?? throw new InvalidOperationException("No WScript Shell")
            )!;
            var shortcuts = new[]
            {
                Environment.SpecialFolder.CommonPrograms,
                Environment.SpecialFolder.Programs,
            }.SelectMany(folder =>
                EnumerateFilesSafely(Environment.GetFolderPath(folder), "*.lnk", recurse: true)
            );
            foreach (var shortcut in shortcuts)
            {
                string target;
                try
                {
                    target = shell.CreateShortcut(shortcut).TargetPath;
                }
                catch (Exception exception)
                    when (exception is COMException or InvalidOperationException)
                {
                    continue;
                }

                if (
                    target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    && !IsWindowsOwn(target)
                    && !target.EndsWith("_proxy.exe", StringComparison.OrdinalIgnoreCase)
                    && !IsRejectedExecutable(Path.GetFileNameWithoutExtension(target))
                    && !IsRejectedExecutable(Path.GetFileNameWithoutExtension(shortcut))
                    && Formatter.CleanName(Path.GetFileNameWithoutExtension(shortcut)) is { } name
                    && File.Exists(target)
                )
                {
                    apps.Add(
                        new AddedGame(
                            NormalizeProcessKey(Path.GetFileNameWithoutExtension(target)),
                            name,
                            target
                        )
                    );
                }
            }
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        { }

        return MergeLaunchers(apps);
    }

    private static List<AddedGame> MergeLaunchers(List<AddedGame> shortcuts)
    {
        var apps = shortcuts.DistinctBy(app => app.Key, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var launcher in apps.ToList())
        {
            var folder = Path.GetDirectoryName(Path.GetDirectoryName(launcher.Path));
            var index = apps.FindIndex(app =>
                string.Equals(
                    Path.GetDirectoryName(app.Path),
                    folder,
                    StringComparison.OrdinalIgnoreCase
                )
                && app.Name.Equals(
                    Path.GetFileNameWithoutExtension(app.Path),
                    StringComparison.OrdinalIgnoreCase
                )
            );
            if (index >= 0)
            {
                apps[index] = apps[index] with { Name = launcher.Name };
                apps.Remove(launcher);
            }
        }

        return apps;
    }

    public static AddedGame NamedAsIn(IEnumerable<AddedGame> apps, AddedGame app)
    {
        return apps.FirstOrDefault(known => Paths.AreSame(known.Path, app.Path)) is { } known
            ? app with
            {
                Name = known.Name,
            }
            : app;
    }
    #endregion

    #region Libraries
    private sealed record GameRoot(string Folder, string? Name = null);

    private static List<TRoot> RootsFrom<TRoot>(Action<List<TRoot>> discover)
    {
        List<TRoot> roots = [];
        try
        {
            discover(roots);
        }
        catch { }

        return roots;
    }

    private static List<GameRoot> DiscoverSteamGameRoots()
    {
        return RootsFrom<GameRoot>(roots =>
        {
            string?[] steamRoots =
            [
                Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)
                    as string,
                Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
                    "InstallPath",
                    null
                ) as string,
                .. s_steamRoots,
            ];
            var libraryFolders = File.ReadAllText(
                Path.Combine(steamRoots.First(Directory.Exists)!, "steamapps", "libraryfolders.vdf")
            );

            foreach (Match libraryMatch in LibraryPathRegex().Matches(libraryFolders))
            {
                var steamAppsDirectory = Path.Combine(
                    libraryMatch.Groups["libraryPath"].Value.Replace(@"\\", @"\"),
                    "steamapps"
                );

                foreach (
                    var manifestPath in EnumerateFilesSafely(
                        steamAppsDirectory,
                        "appmanifest_*.acf"
                    )
                )
                {
                    roots.AddRange(
                        RootsFrom<GameRoot>(game =>
                        {
                            var manifest = File.ReadAllText(manifestPath);
                            var installMatch = InstallDirectoryRegex().Match(manifest);
                            var gameRoot = Path.Combine(
                                steamAppsDirectory,
                                "common",
                                installMatch.Groups["installDirectory"].Value
                            );
                            if (installMatch.Success && Directory.Exists(gameRoot))
                            {
                                game.Add(
                                    new(gameRoot, NameRegex().Match(manifest).Groups["name"].Value)
                                );
                            }
                        })
                    );
                }
            }
        });
    }

    private static List<GameRoot> DiscoverEpicGameRoots()
    {
        return RootsFrom<GameRoot>(roots =>
        {
            foreach (
                var itemFilePath in EnumerateFilesSafely(
                    Path.Combine(s_programData, @"Epic\EpicGamesLauncher\Data\Manifests"),
                    "*.item"
                )
            )
            {
                roots.AddRange(
                    RootsFrom<GameRoot>(game =>
                    {
                        var manifest = JsonNode.Parse(File.ReadAllText(itemFilePath))!;
                        var installLocation = (string?)manifest["InstallLocation"];
                        if (Directory.Exists(installLocation) && !IsAddOn(manifest))
                        {
                            game.Add(new(installLocation, (string?)manifest["DisplayName"]));
                        }
                    })
                );
            }
        });
    }

    private static bool IsAddOn(JsonNode manifest)
    {
        return (string?)manifest["MainGameAppName"] is { Length: > 0 } game
            && game != (string?)manifest["AppName"];
    }

    private static List<string> DiscoverRiotGameRoots()
    {
        return RootsFrom<string>(roots =>
        {
            using var jsonDocument = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(s_programData, @"Riot Games\RiotClientInstalls.json"))
            );

            foreach (var property in jsonDocument.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var riotRoot = Path.GetDirectoryName(
                    Path.GetDirectoryName(property.Value.GetString()?.TrimEnd('\\', '/'))
                );

                roots.AddRange(EnumerateDirectoriesSafely(riotRoot));
            }
        });
    }

    private static List<string> DiscoverRockstarGameRoots()
    {
        var found = RootsFrom<string>(roots =>
        {
            using var machine = RegistryKey.OpenBaseKey(
                RegistryHive.LocalMachine,
                RegistryView.Registry32
            );
            using var baseKey = machine.OpenSubKey(@"SOFTWARE\Rockstar Games");

            foreach (var subKeyName in baseKey?.GetSubKeyNames() ?? [])
            {
                using var subKey = baseKey!.OpenSubKey(subKeyName);
                var installLocation = (
                    (subKey?.GetValue("InstallFolder") as string)
                    ?? (subKey?.GetValue("InstallLocation") as string)
                )?.TrimEnd('\\', '/');

                if (Directory.Exists(installLocation))
                {
                    roots.Add(installLocation);
                }
            }
        });
        found.AddRange(s_rockstarRoots.SelectMany(EnumerateDirectoriesSafely));
        return found;
    }

    private static IEnumerable<string> DiscoverRobloxGameRoots() =>
        EnumerateDirectoriesSafely(
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Roblox",
                    "Versions"
                )
            )
            .Where(directory => File.Exists(Path.Combine(directory, "RobloxPlayerBeta.exe")))
            .Take(1);

    private static IEnumerable<string> DiscoverXboxGameRoots()
    {
        return DriveInfo
            .GetDrives()
            .Where(drive => drive.DriveType == DriveType.Fixed)
            .SelectMany(drive => EnumerateDirectoriesSafely(Path.Combine(drive.Name, "XboxGames")))
            .Where(directory =>
                !directory.EndsWith("Launcher", StringComparison.OrdinalIgnoreCase)
            );
    }
    #endregion

    #region Windows Games
    private static List<string> PlayedGames()
    {
        List<string> played = [];
        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(
                @"System\GameConfigStore\Children"
            );
            foreach (var child in children?.GetSubKeyNames() ?? [])
            {
                using var entry = children!.OpenSubKey(child);
                if (
                    entry?.GetValue("MatchedExeFullPath") is string path
                    && File.Exists(path)
                    && !IsWindowsOwn(path)
                    && !IsRejectedExecutable(Path.GetFileNameWithoutExtension(path))
                    && !s_runtimeNames.Contains(Path.GetFileNameWithoutExtension(path))
                )
                {
                    played.Add(path);
                }
            }
        }
        catch (Exception exception)
            when (exception
                    is IOException
                        or UnauthorizedAccessException
                        or System.Security.SecurityException
            ) { }

        return played;
    }

    private static List<AddedGame> GamesOfPrograms(List<string> played)
    {
        var installs = InstalledPrograms();
        List<AddedGame> games = [];
        foreach (var path in played)
        {
            var owner = installs
                .Where(install => Paths.IsInside(path, install.Folder))
                .OrderByDescending(install => install.Folder.Length)
                .Select(install => install.Name)
                .FirstOrDefault();
            if (owner is { Length: > 0 } name)
            {
                games.Add(
                    new AddedGame(
                        NormalizeProcessKey(Path.GetFileNameWithoutExtension(path)),
                        name,
                        path
                    )
                );
            }
        }

        return games;
    }

    private static List<(string Name, string Folder)> InstalledPrograms()
    {
        List<(string Name, string Folder)> programs = [];
        var hives = new[]
        {
            RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
            RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32),
            RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default),
        };
        foreach (var hive in hives)
        {
            using (hive)
            {
                try
                {
                    using var uninstall = hive.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Uninstall"
                    );
                    foreach (var program in uninstall?.GetSubKeyNames() ?? [])
                    {
                        using var entry = uninstall!.OpenSubKey(program);
                        if (
                            Formatter.CleanName(entry?.GetValue("DisplayName") as string)
                                is { } name
                            && ProgramFolderOf(entry?.GetValue("InstallLocation") as string)
                                is { } folder
                        )
                        {
                            programs.Add((name, folder));
                        }
                    }
                }
                catch (Exception exception)
                    when (exception
                            is IOException
                                or UnauthorizedAccessException
                                or System.Security.SecurityException
                    ) { }
            }
        }

        return programs;
    }

    private static string? ProgramFolderOf(string? folder)
    {
        return
            string.IsNullOrWhiteSpace(folder)
            || Paths.AreSame(folder, Path.GetPathRoot(folder))
            || s_sharedFolders.Any(shared => Paths.AreSame(folder, shared))
            ? null
            : folder;
    }
    #endregion

    #region File System
    private static IEnumerable<string> EnumerateFilesSafely(
        string directoryPath,
        string pattern,
        bool recurse = false
    ) =>
        Directory.Exists(directoryPath)
            ? Directory.EnumerateFiles(
                directoryPath,
                pattern,
                new EnumerationOptions { RecurseSubdirectories = recurse }
            )
            : [];

    private static IEnumerable<string> EnumerateDirectoriesSafely(string? directoryPath) =>
        Directory.Exists(directoryPath)
            ? Directory.EnumerateDirectories(directoryPath, "*", new EnumerationOptions())
            : [];
    #endregion

    #region Self Test
    private static readonly string[] s_vetoedSamples =
    [
        "RustCrashHandler",
        "CrsVideo",
        "Uninstall",
        "EasyAntiCheat_Setup",
        "SomeService",
    ];

    private static bool SelfTestPasses()
    {
        List<AddedGame> shortcuts =
        [
            new("lghub", "LGHUB", @"C:\Program Files\LGHUB\lghub.exe"),
            new("lghubsystemtray", "Logitech G HUB", @"C:\Program Files\LGHUB\tray\lghub_tray.exe"),
            new("lghubsystemtray", "Logitech G HUB", @"C:\Program Files\LGHUB\tray\lghub_tray.exe"),
            new("winword", "Word", @"C:\Program Files\Office\WINWORD.EXE"),
            new("gitgui", "Git GUI", @"C:\Program Files\Office\cmd\git-gui.exe"),
        ];
        List<string> ran =
        [
            @"D:\Games\Duty\DutyLauncher.exe",
            @"D:\Games\Alone\AloneLauncher.exe",
            @"D:\Games\Duty\bin\duty24-duty.exe",
            @"D:\Games\Duty\duty.exe",
        ];
        return NormalizeProcessKey("acs") == "assettocorsa"
            && NormalizeProcessKey("AssettoCorsaEVO") == "assettocorsaevo"
            && NormalizeProcessKey("ACShadows") == "acshadows"
            && NormalizeProcessKey("VALORANT-Win64-Shipping") == "valorant"
            && ScoreExecutable("FortniteClient-Win64-Shipping", "Fortnite")
                > ScoreExecutable("FortniteLauncher", "Fortnite")
            && BuildDisplayName("Rocket League®", "rocketleague", "rocketleague") == "Rocket League"
            && BuildDisplayName("RV There Yet?", "Ride", "ridewin64shipping") == "RV There Yet"
            && BuildDisplayName("", "Sons Of The Forest", "sonsoftheforest") == "Sons Of The Forest"
            && BuildDisplayName(null, "cuphead", "cuphead") == "Cuphead"
            && ProgramsIn(@"D:\Games\Duty", "Duty", ran).SequenceEqual([ran[3], ran[2]])
            && ProgramsIn(@"D:\Games\Alone", "Alone", ran).SequenceEqual([ran[1]])
            && MergeLaunchers(shortcuts) is [var first, _, _]
            && first == new AddedGame("lghub", "Logitech G HUB", shortcuts[0].Path)
            && NamedAsIn(shortcuts, new("winword", "Office", shortcuts[3].Path!.ToLowerInvariant()))
                == new AddedGame("winword", "Word", shortcuts[3].Path!.ToLowerInvariant())
            && NamedAsIn(shortcuts, new("winword", "Other", @"D:\winword.exe")).Name == "Other"
            && s_vetoedSamples.All(IsRejectedExecutable)
            && !IsRejectedExecutable("Rust")
            && !IsRejectedExecutable("CrashBandicootNSaneTrilogy")
            && IsWindowsOwn(Path.Combine(s_windows, "System32", "mstsc.exe"))
            && !IsWindowsOwn(s_windows + @"Apps\Game.exe")
            && ProgramFolderOf(@"D:\") is null
            && ProgramFolderOf(s_sharedFolders[0] + @"\") is null
            && ProgramFolderOf(@"D:\Games\Overwatch") == @"D:\Games\Overwatch";
    }
    #endregion

    #region Regexes
    [GeneratedRegex("\"installdir\"\\s*\"(?<installDirectory>[^\"]+)\"")]
    private static partial Regex InstallDirectoryRegex();

    [GeneratedRegex("\"name\"\\s*\"(?<name>[^\"]+)\"")]
    private static partial Regex NameRegex();

    [GeneratedRegex("\"path\"\\s*\"(?<libraryPath>[^\"]+)\"")]
    private static partial Regex LibraryPathRegex();
    #endregion
}
