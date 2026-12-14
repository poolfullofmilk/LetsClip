using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using LetsClip.Data.Helpers;
using LetsClip.Data.ViewModels;
using LetsShared.Desktop;
using Microsoft.Win32;

namespace LetsClip.Services.Games;

public static partial class GameScanner
{
    // Executable Name Tokens That Never Compete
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

    // Executable Name Tokens Earning Three Points Each
    private static readonly string[] s_executableBonusTokens = ["win64", "shipping"];

    // Games Whose Folder Name Reads Badly
    private static readonly Dictionary<string, string> s_displayNameAliases = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["assettocorsa"] = "Assetto Corsa",
        ["valorant"] = "Valorant",
        ["rocketleague"] = "Rocket League",
        ["robloxplayerbeta"] = "Roblox",
        ["repo"] = "R.E.P.O.",
        ["cod"] = "Call of Duty",
        ["ridewin64shipping"] = "RV There Yet",
    };

    // Subdirectories Games Commonly Hide Their Executable In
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

    // Launchers Sit In Game Folders, Never Recorded As The Game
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

    // Runtimes That Run Many Programs Under One Name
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

    // Folders Some Programs Wrongly Give As Their Own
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

    // Exes That Filled A Monitor, Matched To Library Folders
    private static readonly ConcurrentBag<string> s_seenInFront = [];

    static GameScanner()
    {
        Debug.Assert(SelfTestPasses(), "GameScanner SelfTest Failed");
    }

    #region Scan
    public static IReadOnlyDictionary<string, AddedGame> Scan(string? frontExecutable)
    {
        // Reads Many Folders, Its One Caller Keeps The Result
        Dictionary<string, AddedGame> installedGames = [with(StringComparer.OrdinalIgnoreCase)];
        var played = PlayedGames();

        // Ponytail: Seen Exes Are Forgotten At Exit
        if (frontExecutable is not null)
        {
            s_seenInFront.Add(frontExecutable);
        }

        List<string> ran = [.. played, .. s_seenInFront];

        var gameRoots = DiscoverSteamGameRoots()
            .Concat(DiscoverEpicGameRoots())
            .Concat(DiscoverRiotGameRoots())
            .Concat(DiscoverRockstarGameRoots())
            .Concat(DiscoverRobloxGameRoots())
            .Concat(DiscoverXboxGameRoots())
            .Concat(s_commonGameRoots.SelectMany(EnumerateDirectoriesSafely));

        foreach (var rootDirectory in gameRoots)
        {
            var folderName = new DirectoryInfo(rootDirectory).Name;

            // The Exe Windows Saw Run Beats A Guess From Names
            var executablePath = ran.Where(path => Paths.IsInside(path, rootDirectory))
                .MaxBy(path => ScoreExecutable(Path.GetFileNameWithoutExtension(path), folderName))
                ?? ResolveMainExecutable(rootDirectory, folderName);
            if (executablePath is null)
            {
                continue;
            }

            var processName = NormalizeProcessKey(Path.GetFileNameWithoutExtension(executablePath));

            // The First Folder Claiming A Key Keeps It
            if (processName.Length >= 2 && !s_launcherKeys.Contains(processName))
            {
                installedGames.TryAdd(
                    processName,
                    new AddedGame(
                        processName,
                        BuildDisplayName(folderName, processName),
                        executablePath
                    )
                );
            }
        }

        // Played Games From Launchers Without A Library Here
        foreach (var game in GamesOfPrograms(played))
        {
            installedGames.TryAdd(game.Key, game);
        }

        return installedGames;
    }

    private static string BuildDisplayName(string folderName, string processName)
    {
        if (s_displayNameAliases.TryGetValue(processName, out var alias))
        {
            return alias;
        }

        // A Folder With Spaces Or Capitals Reads Fine
        return folderName.Any(char.IsUpper) || folderName.Contains(' ')
            ? folderName
            : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(folderName);
    }

    private static string? ResolveMainExecutable(string rootDirectory, string folderName)
    {
        // Vetoed Names Never Compete, The First Best Score Wins
        return s_executableSubdirectories
            .SelectMany(subdirectory =>
                EnumerateFilesSafely(Path.Combine(rootDirectory, subdirectory), "*.exe")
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

        // Reward A Name Matching Its Folder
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

        // Games Shipping Under Many Executable Names
        if (cleaned is "acs" or "acsx86" || cleaned.Contains("assettocorsa"))
        {
            return "assettocorsa";
        }

        return cleaned.Contains("valorant") ? "valorant" : cleaned;
    }

    // Windows' Own Exes Are Never Games Or Apps To Add
    public static bool IsWindowsOwn(string? path)
    {
        return Paths.IsInside(path, s_windows);
    }
    #endregion

    #region Start Menu
    public static List<AddedGame> ScanStartMenu()
    {
        // Start Menu Shortcuts To Installed Exes, Windows' Own Left Out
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
                    // An Unreadable Shortcut Costs Only Itself
                    continue;
                }

                // Web Apps Run Inside The Browser's Own Process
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
        {
            // An Unreadable Start Menu Only Means Fewer Apps To Pick
        }

        return MergeLaunchers(apps);
    }

    private static List<AddedGame> MergeLaunchers(List<AddedGame> shortcuts)
    {
        // A Launcher One Folder Down Names An Exe Named App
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
    #endregion

    #region Libraries
    private static List<string> RootsFrom(Action<List<string>> discover)
    {
        List<string> roots = [];
        try
        {
            discover(roots);
        }
        catch
        {
            // An Unreadable Library Only Means Fewer Known Games
        }

        return roots;
    }

    private static List<string> DiscoverSteamGameRoots()
    {
        return RootsFrom(roots =>
        {
            // Steam Says Where It Lives, Program Files Only By Default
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
                    // One Bad Manifest Costs Only Its Own Game
                    roots.AddRange(
                        RootsFrom(game =>
                        {
                            var installMatch = InstallDirectoryRegex()
                                .Match(File.ReadAllText(manifestPath));
                            var gameRoot = Path.Combine(
                                steamAppsDirectory,
                                "common",
                                installMatch.Groups["installDirectory"].Value
                            );
                            if (installMatch.Success && Directory.Exists(gameRoot))
                            {
                                game.Add(gameRoot);
                            }
                        })
                    );
                }
            }
        });
    }

    private static List<string> DiscoverEpicGameRoots()
    {
        return RootsFrom(roots =>
        {
            foreach (
                var itemFilePath in EnumerateFilesSafely(
                    Path.Combine(s_programData, @"Epic\EpicGamesLauncher\Data\Manifests"),
                    "*.item"
                )
            )
            {
                // One Bad Manifest Costs Only Its Own Game
                roots.AddRange(
                    RootsFrom(game =>
                    {
                        using var jsonDocument = JsonDocument.Parse(File.ReadAllText(itemFilePath));
                        var installLocation = jsonDocument
                            .RootElement.GetProperty("InstallLocation")
                            .GetString();
                        if (Directory.Exists(installLocation))
                        {
                            game.Add(installLocation);
                        }
                    })
                );
            }
        });
    }

    private static List<string> DiscoverRiotGameRoots()
    {
        return RootsFrom(roots =>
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

                // Two Levels Up Sits The Riot Root
                var riotRoot = Path.GetDirectoryName(
                    Path.GetDirectoryName(property.Value.GetString()?.TrimEnd('\\', '/'))
                );

                roots.AddRange(EnumerateDirectoriesSafely(riotRoot));
            }
        });
    }

    private static List<string> DiscoverRockstarGameRoots()
    {
        var found = RootsFrom(roots =>
        {
            // The Launcher Is 32 Bit, Its Keys Sit There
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
        // The Xbox App Installs Each Game In A Content Folder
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
        // Exes Game Bar Saw Run As Games, Still On Disk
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
            )
        {
            // An Unreadable Registry Only Means Fewer Known Games
        }

        return played;
    }

    private static List<AddedGame> GamesOfPrograms(List<string> played)
    {
        // A Leftover Exe Nothing Installed Is Never A Game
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
        // Settings, Apps: Each Program's Name And Its Folder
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
                    )
                {
                    // An Unreadable List Only Means Fewer Known Games
                }
            }
        }

        return programs;
    }

    private static string? ProgramFolderOf(string? folder)
    {
        // A Drive Or Shared Folder Would Claim Every Exe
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
        // A Tray Launcher Folds Into The App It Opens
        List<AddedGame> shortcuts =
        [
            new("lghub", "LGHUB", @"C:\Program Files\LGHUB\lghub.exe"),
            new("lghubsystemtray", "Logitech G HUB", @"C:\Program Files\LGHUB\tray\lghub_tray.exe"),
            new("lghubsystemtray", "Logitech G HUB", @"C:\Program Files\LGHUB\tray\lghub_tray.exe"),
            new("winword", "Word", @"C:\Program Files\Office\WINWORD.EXE"),
            new("gitgui", "Git GUI", @"C:\Program Files\Office\cmd\git-gui.exe"),
        ];
        return NormalizeProcessKey("acs") == "assettocorsa"
            && NormalizeProcessKey("ACShadows") == "acshadows"
            && NormalizeProcessKey("VALORANT-Win64-Shipping") == "valorant"
            // The Game Must Outrank Its Launcher
            && ScoreExecutable("FortniteClient-Win64-Shipping", "Fortnite")
                > ScoreExecutable("FortniteLauncher", "Fortnite")
            // A Written Folder Name Beats The Executable Name
            && BuildDisplayName("assettocorsa", "assettocorsa") == "Assetto Corsa"
            && BuildDisplayName("Sons Of The Forest", "sonsoftheforest") == "Sons Of The Forest"
            && BuildDisplayName("cuphead", "cuphead") == "Cuphead"
            && BuildDisplayName("inside", "inside") == "Inside"
            && MergeLaunchers(shortcuts) is [var first, _, _]
            && first == new AddedGame("lghub", "Logitech G HUB", shortcuts[0].Path)
            // Vetoed Names Must Be Dropped Before Scoring
            && s_vetoedSamples.All(IsRejectedExecutable)
            && !IsRejectedExecutable("Rust")
            && !IsRejectedExecutable("CrashBandicootNSaneTrilogy")
            // Windows' Own Folder, Never A Sibling Named Like It
            && IsWindowsOwn(Path.Combine(s_windows, "System32", "mstsc.exe"))
            && !IsWindowsOwn(s_windows + @"Apps\Game.exe")
            // A Drive Or Shared Folder Never Owns A Played Exe
            && ProgramFolderOf(@"D:\") is null
            && ProgramFolderOf(s_sharedFolders[0] + @"\") is null
            && ProgramFolderOf(@"D:\Games\Overwatch") == @"D:\Games\Overwatch";
    }
    #endregion

    #region Regexes
    [GeneratedRegex("\"installdir\"\\s*\"(?<installDirectory>[^\"]+)\"")]
    private static partial Regex InstallDirectoryRegex();

    [GeneratedRegex("\"path\"\\s*\"(?<libraryPath>[^\"]+)\"")]
    private static partial Regex LibraryPathRegex();
    #endregion
}
