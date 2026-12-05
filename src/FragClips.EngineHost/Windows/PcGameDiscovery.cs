using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FragClips.Core.Games;
using Microsoft.Win32;

namespace FragClips.EngineHost.Windows;

internal sealed record GameDiscoveryReport(IReadOnlyList<GameProfile> Games, IReadOnlyList<string> SourcesScanned);

/// <summary>
/// Passive, strictly read-only PC game discovery across Steam, Battle.net, Xbox / Game Pass,
/// Epic Games, Riot Games, Ubisoft, GOG, Windows Uninstall registry, and user-selected folders.
/// Never injects hooks, never modifies game files, and never launches external tools.
/// </summary>
internal static partial class PcGameDiscovery
{
    private static readonly string[] IgnoredExeFragments =
    [
        "unins", "crash", "report", "redist", "setup", "updater", "launcher",
        "bootstrapper", "gamelaunchhelper", "easyanticheat", "battleye", "ricochet",
        "vanguard", "anticheat", "vcredist", "dxsetup", "dotnet", "unitycrashhandler",
        "cefprocess", "webhelper", "benchmark", "install", "helper", "codlauncher",
        "battle.net", "steam", "epicwebhelper", "riotclient", "eadesktop", "ubisoftconnect"
    ];

    private static readonly string[] IgnoredFolders =
    [
        "_CommonRedist", "Redist", "DirectX", "Support", "Installers", "EasyAntiCheat",
        "BattlEye", "CrashReportClient", "Engine", "Prerequisites", "Logs", "Shaders",
        "x86", "VC_Redist"
    ];

    private static readonly string[] KnownGamePublishers =
    [
        "Activision", "Blizzard", "Electronic Arts", "Ubisoft", "Rockstar Games",
        "Riot Games", "Valve", "Epic Games", "CD PROJEKT", "Larian", "FromSoftware",
        "Bethesda", "Bungie", "Respawn", "Krafton", "NetEase", "Embark", "Gaijin",
        "Wargaming", "Bandai Namco", "Capcom", "SEGA", "Square Enix", "2K", "Take-Two",
        "Mojang", "HoYoverse", "miHoYo", "Behaviour Interactive", "Arrowhead", "Facepunch",
        "Digital Extremes", "Grinding Gear Games", "Battlestate Games"
    ];

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPathRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AppNameRegex();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDirRegex();

    [GeneratedRegex("product_install_full_path:\\s*\"?([^\"\\r\\n]+)\"?", RegexOptions.IgnoreCase)]
    private static partial Regex RiotInstallPathRegex();

    public static GameDiscoveryReport DiscoverAll(int maxProfiles = 128)
    {
        var results = new List<GameProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<string>();

        void RunSource(string label, Action<Action<string, string>> scanner)
        {
            var before = results.Count;
            try
            {
                scanner((name, exe) => TryAdd(results, seen, maxProfiles, name, exe));
            }
            catch { }
            if (results.Count > before) sources.Add(label);
        }

        RunSource("Steam", ScanSteam);
        RunSource("Battle.net / Registro", ScanRegistryAndBattleNet);
        RunSource("Xbox / Game Pass", ScanXboxGamePass);
        RunSource("Epic Games", ScanEpicGames);
        RunSource("Riot Games", ScanRiotGames);
        RunSource("Ubisoft / GOG", ScanUbisoftAndGog);
        RunSource("Carpetas comunes", ScanCommonFolders);

        return new GameDiscoveryReport(results, sources);
    }

    public static IReadOnlyList<GameProfile> DiscoverInFolder(string rootFolder, int maxProfiles = 64)
    {
        var results = new List<GameProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder)) return results;

        // First check if the selected folder itself is a single game folder (e.g. D:\Call of Duty).
        var direct = FindPrimaryExecutable(rootFolder, maxDepth: 3);
        if (direct is not null && GameCatalog.IsKnownExecutableName(Path.GetFileName(direct)))
        {
            var friendly = GameCatalog.KnownNameForFileName(Path.GetFileName(direct))
                           ?? Path.GetFileName(rootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            TryAdd(results, seen, maxProfiles, friendly, direct);
        }

        // Then scan each immediate child folder as a potential installed game directory (e.g. D:\Games\Call of Duty).
        IEnumerable<string> subDirs;
        try { subDirs = Directory.EnumerateDirectories(rootFolder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return results; }

        foreach (var sub in subDirs)
        {
            if (results.Count >= maxProfiles) break;
            var folderName = Path.GetFileName(sub);
            if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.') || IsIgnoredFolder(folderName))
                continue;
            var exe = FindPrimaryExecutable(sub, maxDepth: 3);
            if (exe is null) continue;
            var displayName = GameCatalog.KnownNameForFileName(Path.GetFileName(exe)) ?? folderName;
            TryAdd(results, seen, maxProfiles, displayName, exe);
        }

        // If nothing found in child folders, fall back to the direct primary executable of the chosen folder.
        if (results.Count == 0 && direct is not null)
        {
            var folderName = Path.GetFileName(rootFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            TryAdd(results, seen, maxProfiles, string.IsNullOrWhiteSpace(folderName) ? Path.GetFileNameWithoutExtension(direct) : folderName, direct);
        }

        return results;
    }

    private static void TryAdd(List<GameProfile> results, HashSet<string> seen, int maxProfiles, string rawName, string exePath)
    {
        if (results.Count >= maxProfiles || string.IsNullOrWhiteSpace(exePath)) return;
        try
        {
            var full = Path.GetFullPath(exePath);
            if (!File.Exists(full) || !string.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase))
                return;
            var fileName = Path.GetFileName(full);
            if (!GameCatalog.IsKnownExecutableName(fileName) && IsIgnoredExecutable(fileName))
                return;

            var name = CleanDisplayName(rawName, fileName);
            if (string.IsNullOrWhiteSpace(name) || name.Length > 100) return;

            var profile = new GameProfile(name, full);
            GameCatalog.Validate(profile);
            if (seen.Add(full)) results.Add(profile);
        }
        catch { }
    }

    private static string CleanDisplayName(string rawName, string fileName)
    {
        var known = GameCatalog.KnownNameForFileName(fileName);
        if (known is not null && (string.IsNullOrWhiteSpace(rawName)
            || rawName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
            || rawName.Contains("Shipping", StringComparison.OrdinalIgnoreCase)
            || rawName.Equals(Path.GetFileNameWithoutExtension(fileName), StringComparison.OrdinalIgnoreCase)))
        {
            return known;
        }
        var cleaned = rawName.Trim().Trim('"');
        if (cleaned.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(cleaned))
            cleaned = known ?? Path.GetFileNameWithoutExtension(fileName);
        return cleaned.Length > 100 ? cleaned[..100].Trim() : cleaned;
    }

    private static void ScanSteam(Action<string, string> add)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var regPath = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(regPath))
            {
                var normalized = regPath.Replace('/', '\\');
                if (Path.IsPathFullyQualified(normalized) && Directory.Exists(normalized))
                    roots.Add(normalized);
            }
        }
        catch { }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var defaultSteam = Path.Combine(programFilesX86, "Steam");
        if (Directory.Exists(defaultSteam)) roots.Add(defaultSteam);

        foreach (var seed in roots.ToArray())
        {
            var vdfPath = Path.Combine(seed, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdfPath)) continue;
            try
            {
                var text = File.ReadAllText(vdfPath);
                foreach (Match match in LibraryPathRegex().Matches(text))
                {
                    var raw = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (Path.IsPathFullyQualified(raw) && Directory.Exists(raw)) roots.Add(raw);
                }
            }
            catch { }
        }

        foreach (var root in roots)
        {
            var steamApps = Path.Combine(root, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf", SearchOption.TopDirectoryOnly); }
            catch { continue; }

            foreach (var manifest in manifests)
            {
                try
                {
                    var text = File.ReadAllText(manifest);
                    var nameMatch = AppNameRegex().Match(text);
                    var dirMatch = InstallDirRegex().Match(text);
                    if (!nameMatch.Success || !dirMatch.Success) continue;
                    var name = nameMatch.Groups[1].Value.Trim();
                    var installDir = dirMatch.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(name)
                        || name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Proton", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var gameFolder = Path.Combine(steamApps, "common", installDir);
                    if (!Directory.Exists(gameFolder)) continue;

                    var exe = FindPrimaryExecutable(gameFolder, maxDepth: 4);
                    if (exe is not null) add(name, exe);
                }
                catch { }
            }
        }
    }

    private static void ScanRegistryAndBattleNet(Action<string, string> add)
    {
        // 1. Windows Uninstall Registry (captures Battle.net Call of Duty, Overwatch, EA, Ubisoft, Riot, Rockstar, etc.)
        (RegistryKey Hive, string SubPath)[] uninstallKeys =
        [
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        ];

        foreach (var (hive, subPath) in uninstallKeys)
        {
            try
            {
                using var root = hive.OpenSubKey(subPath);
                if (root is null) continue;
                foreach (var name in root.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = root.OpenSubKey(name);
                        if (entry is null) continue;
                        var displayName = entry.GetValue("DisplayName") as string;
                        var installLocation = entry.GetValue("InstallLocation") as string;
                        var publisher = entry.GetValue("Publisher") as string ?? "";
                        var uninstallString = entry.GetValue("UninstallString") as string ?? "";
                        var displayIcon = entry.GetValue("DisplayIcon") as string ?? "";

                        if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(installLocation))
                            continue;
                        installLocation = installLocation.Trim().Trim('"');
                        if (!Path.IsPathFullyQualified(installLocation) || !Directory.Exists(installLocation))
                            continue;

                        var isBattleNet = uninstallString.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)
                                          || publisher.Contains("Blizzard", StringComparison.OrdinalIgnoreCase)
                                          || publisher.Contains("Activision", StringComparison.OrdinalIgnoreCase)
                                          || displayName.Contains("Call of Duty", StringComparison.OrdinalIgnoreCase);

                        var isKnownPublisher = isBattleNet || KnownGamePublishers.Any(p =>
                            publisher.Contains(p, StringComparison.OrdinalIgnoreCase));

                        // Also recognize if DisplayIcon points directly to a known game executable.
                        var iconExe = ExtractExeFromIcon(displayIcon);
                        var iconKnown = iconExe is not null && GameCatalog.IsKnownExecutableName(Path.GetFileName(iconExe));
                        if (!isKnownPublisher && !iconKnown) continue;

                        if (displayName.Contains("Battle.net", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Launcher", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Anti-Cheat", StringComparison.OrdinalIgnoreCase)
                            || displayName.Contains("Vanguard", StringComparison.OrdinalIgnoreCase) && !displayName.Contains("Call of Duty", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var exe = FindPrimaryExecutable(installLocation, maxDepth: 4) ?? iconExe;
                        if (exe is not null) add(displayName, exe);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // 2. Battle.net.config DefaultInstallPath fallback (e.g. C:\Program Files (x86)\Call of Duty or D:\Games\Call of Duty)
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var configPath = Path.Combine(appData, "Battle.net", "Battle.net.config");
            if (File.Exists(configPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.TryGetProperty("Client", out var client)
                    && client.TryGetProperty("Install", out var install)
                    && install.TryGetProperty("DefaultInstallPath", out var defaultPathEl))
                {
                    var defaultInstall = defaultPathEl.GetString();
                    if (!string.IsNullOrWhiteSpace(defaultInstall) && Directory.Exists(defaultInstall))
                    {
                        foreach (var sub in Directory.EnumerateDirectories(defaultInstall))
                        {
                            var exe = FindPrimaryExecutable(sub, maxDepth: 4);
                            if (exe is not null && GameCatalog.IsKnownExecutableName(Path.GetFileName(exe)))
                                add(Path.GetFileName(sub), exe);
                        }
                    }
                }
            }
        }
        catch { }
    }

    private static void ScanXboxGamePass(Action<string, string> add)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var root = drive.RootDirectory.FullName;
                var defaultXbox = Path.Combine(root, "XboxGames");
                if (Directory.Exists(defaultXbox)) roots.Add(defaultXbox);

                // Parse .GamingRoot to find custom Xbox App install folders on any drive.
                var gamingRoot = Path.Combine(root, ".GamingRoot");
                if (File.Exists(gamingRoot))
                {
                    var bytes = File.ReadAllBytes(gamingRoot);
                    if (bytes.Length > 8)
                    {
                        var folder = System.Text.Encoding.Unicode.GetString(bytes, 8, bytes.Length - 8).Trim('\0', ' ', '\\');
                        if (!string.IsNullOrWhiteSpace(folder))
                        {
                            var full = Path.Combine(root, folder);
                            if (Directory.Exists(full)) roots.Add(full);
                        }
                    }
                }
            }
            catch { }
        }

        foreach (var xboxRoot in roots)
        {
            IEnumerable<string> gameDirs;
            try { gameDirs = Directory.EnumerateDirectories(xboxRoot); }
            catch { continue; }

            foreach (var dir in gameDirs)
            {
                try
                {
                    var contentDir = Path.Combine(dir, "Content");
                    var scanDir = Directory.Exists(contentDir) ? contentDir : dir;
                    var configPath = Path.Combine(scanDir, "MicrosoftGame.config");
                    var displayName = Path.GetFileName(dir);
                    string? configuredExe = null;

                    if (File.Exists(configPath))
                    {
                        var xml = XDocument.Load(configPath);
                        var shellName = xml.Descendants("ShellVisuals").FirstOrDefault()?.Attribute("DefaultDisplayName")?.Value;
                        if (!string.IsNullOrWhiteSpace(shellName) && !shellName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                            displayName = shellName.Trim();

                        foreach (var exeNode in xml.Descendants("Executable"))
                        {
                            var exeRel = exeNode.Attribute("Name")?.Value;
                            if (string.IsNullOrWhiteSpace(exeRel)) continue;
                            var candidate = Path.Combine(scanDir, exeRel);
                            if (File.Exists(candidate) && !IsIgnoredExecutable(Path.GetFileName(candidate)))
                            {
                                configuredExe = candidate;
                                break;
                            }
                        }
                    }

                    // Prefer a known real game exe (e.g. cod.exe inside Content\) over gamelaunchhelper.exe!
                    var bestExe = FindPrimaryExecutable(scanDir, maxDepth: 4) ?? configuredExe;
                    if (bestExe is not null) add(displayName, bestExe);
                }
                catch { }
            }
        }
    }

    private static void ScanEpicGames(Action<string, string> add)
    {
        var manifestDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifestDir)) return;

        IEnumerable<string> items;
        try { items = Directory.EnumerateFiles(manifestDir, "*.item", SearchOption.TopDirectoryOnly); }
        catch { return; }

        foreach (var item in items)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(item));
                var root = doc.RootElement;
                var displayName = root.TryGetProperty("DisplayName", out var dn) ? dn.GetString() : null;
                var installLoc = root.TryGetProperty("InstallLocation", out var loc) ? loc.GetString() : null;
                var launchExe = root.TryGetProperty("LaunchExecutable", out var le) ? le.GetString() : null;
                if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(installLoc) || !Directory.Exists(installLoc))
                    continue;

                string? exe = null;
                if (!string.IsNullOrWhiteSpace(launchExe))
                {
                    var candidate = Path.Combine(installLoc, launchExe.Replace('/', '\\'));
                    if (File.Exists(candidate) && !IsIgnoredExecutable(Path.GetFileName(candidate)))
                        exe = candidate;
                }
                exe ??= FindPrimaryExecutable(installLoc, maxDepth: 4);
                if (exe is not null) add(displayName, exe);
            }
            catch { }
        }
    }

    private static void ScanRiotGames(Action<string, string> add)
    {
        var metadataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Riot Games", "Metadata");
        if (!Directory.Exists(metadataDir)) return;

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(metadataDir))
            {
                foreach (var yaml in Directory.EnumerateFiles(dir, "*.product_settings.yaml", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var text = File.ReadAllText(yaml);
                        var match = RiotInstallPathRegex().Match(text);
                        if (!match.Success) continue;
                        var installPath = match.Groups[1].Value.Trim().Replace('/', '\\');
                        if (!Directory.Exists(installPath)) continue;
                        var exe = FindPrimaryExecutable(installPath, maxDepth: 4);
                        if (exe is not null) add(Path.GetFileName(installPath), exe);
                    }
                    catch { }
                }
            }
        }
        catch { }
    }

    private static void ScanUbisoftAndGog(Action<string, string> add)
    {
        try
        {
            using var ubi = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
            if (ubi is not null)
            {
                foreach (var sub in ubi.GetSubKeyNames())
                {
                    using var game = ubi.OpenSubKey(sub);
                    var dir = game?.GetValue("InstallDir") as string;
                    if (string.IsNullOrWhiteSpace(dir)) continue;
                    dir = dir.Replace('/', '\\').TrimEnd('\\');
                    if (!Directory.Exists(dir)) continue;
                    var exe = FindPrimaryExecutable(dir, maxDepth: 3);
                    if (exe is not null) add(Path.GetFileName(dir), exe);
                }
            }
        }
        catch { }

        try
        {
            using var gog = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
            if (gog is not null)
            {
                foreach (var sub in gog.GetSubKeyNames())
                {
                    using var game = gog.OpenSubKey(sub);
                    var name = game?.GetValue("gameName") as string;
                    var exe = game?.GetValue("exe") as string;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                        add(name, exe);
                }
            }
        }
        catch { }
    }

    private static void ScanCommonFolders(Action<string, string> add)
    {
        var candidateRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var root = drive.RootDirectory.FullName;
                foreach (var folder in new[] { "Games", "Juegos", "Call of Duty", @"Program Files\Call of Duty", @"Program Files (x86)\Call of Duty", "Riot Games", "EA Games" })
                {
                    var path = Path.Combine(root, folder);
                    if (Directory.Exists(path)) candidateRoots.Add(path);
                }
            }
            catch { }
        }

        foreach (var root in candidateRoots)
        {
            try
            {
                // If the folder itself is a known game (e.g. C:\Program Files (x86)\Call of Duty)
                var directExe = FindPrimaryExecutable(root, maxDepth: 3);
                if (directExe is not null && GameCatalog.IsKnownExecutableName(Path.GetFileName(directExe)))
                {
                    add(GameCatalog.KnownNameForFileName(Path.GetFileName(directExe)) ?? Path.GetFileName(root), directExe);
                }

                // Check one level of subfolders inside common roots like D:\Games\* or C:\Riot Games\*
                foreach (var sub in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(sub);
                    if (IsIgnoredFolder(name)) continue;
                    var exe = FindPrimaryExecutable(sub, maxDepth: 3);
                    if (exe is not null && GameCatalog.IsKnownExecutableName(Path.GetFileName(exe)))
                        add(GameCatalog.KnownNameForFileName(Path.GetFileName(exe)) ?? name, exe);
                }
            }
            catch { }
        }
    }

    private static string? ExtractExeFromIcon(string displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon)) return null;
        var clean = displayIcon.Trim();
        var comma = clean.IndexOf(',');
        if (comma > 0) clean = clean[..comma];
        clean = clean.Trim().Trim('"');
        return Path.IsPathFullyQualified(clean)
               && string.Equals(Path.GetExtension(clean), ".exe", StringComparison.OrdinalIgnoreCase)
               && File.Exists(clean)
            ? clean
            : null;
    }

    internal static string? FindPrimaryExecutable(string folder, int maxDepth = 3)
    {
        try
        {
            var candidates = new List<FileInfo>();
            ScanExecutables(folder, 0, maxDepth, candidates);
            return candidates
                .Where(f => GameCatalog.IsKnownExecutableName(f.Name) || (!IsIgnoredExecutable(f.Name) && f.Length >= 256 * 1024))
                .OrderByDescending(f => GameCatalog.IsKnownExecutableName(f.Name))
                .ThenByDescending(f => f.Name.Contains("Shipping", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Length)
                .Select(f => f.FullName)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsIgnoredExecutable(string fileName) =>
        IgnoredExeFragments.Any(bad => fileName.Contains(bad, StringComparison.OrdinalIgnoreCase));

    private static bool IsIgnoredFolder(string folderName) =>
        IgnoredFolders.Any(bad => folderName.Equals(bad, StringComparison.OrdinalIgnoreCase));

    private static void ScanExecutables(string directory, int depth, int maxDepth, List<FileInfo> results)
    {
        if (depth > maxDepth || results.Count > 128) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly))
        {
            try { results.Add(new FileInfo(file)); } catch (IOException) { }
        }
        if (depth == maxDepth) return;
        foreach (var sub in Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith('.') || IsIgnoredFolder(name)) continue;
            try { ScanExecutables(sub, depth + 1, maxDepth, results); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
