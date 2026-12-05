using System.Text.RegularExpressions;
using FragClips.Core.Games;

namespace FragClips.EngineHost.Windows;

/// <summary>
/// Passive, strictly read-only discovery of installed Steam games via local manifest files
/// (libraryfolders.vdf and appmanifest_*.acf). Never injects hooks or modifies game files.
/// </summary>
internal static partial class SteamGameDiscovery
{
    private static readonly string[] IgnoredExeFragments =
    [
        "unins", "crash", "report", "redist", "setup", "updater", "launcher",
        "easyanticheat", "battleye", "vcredist", "dxsetup", "dotnet", "unitycrashhandler",
        "cefprocess", "webhelper", "benchmark"
    ];

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPathRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AppNameRegex();

    [GeneratedRegex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex InstallDirRegex();

    public static IReadOnlyList<GameProfile> DiscoverInstalled(int maxProfiles = 64)
    {
        var results = new List<GameProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var defaultSteam = Path.Combine(programFilesX86, "Steam");
        if (Directory.Exists(defaultSteam)) roots.Add(defaultSteam);

        var vdfPath = Path.Combine(defaultSteam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            try
            {
                var text = File.ReadAllText(vdfPath);
                foreach (Match match in LibraryPathRegex().Matches(text))
                {
                    var raw = match.Groups[1].Value.Replace(@"\\", @"\");
                    if (Path.IsPathFullyQualified(raw) && Directory.Exists(raw)) roots.Add(raw);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        foreach (var root in roots)
        {
            var steamApps = Path.Combine(root, "steamapps");
            if (!Directory.Exists(steamApps)) continue;
            IEnumerable<string> manifests;
            try { manifests = Directory.EnumerateFiles(steamApps, "appmanifest_*.acf", SearchOption.TopDirectoryOnly); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var manifest in manifests)
            {
                if (results.Count >= maxProfiles) return results;
                try
                {
                    var text = File.ReadAllText(manifest);
                    var nameMatch = AppNameRegex().Match(text);
                    var dirMatch = InstallDirRegex().Match(text);
                    if (!nameMatch.Success || !dirMatch.Success) continue;
                    var name = nameMatch.Groups[1].Value.Trim();
                    var installDir = dirMatch.Groups[1].Value.Trim();
                    if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var gameFolder = Path.Combine(steamApps, "common", installDir);
                    if (!Directory.Exists(gameFolder)) continue;

                    var candidateExe = FindPrimaryExecutable(gameFolder);
                    if (candidateExe is null || !seen.Add(candidateExe)) continue;
                    results.Add(new GameProfile(name, candidateExe));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return results;
    }

    private static string? FindPrimaryExecutable(string folder)
    {
        try
        {
            // Look up to 3 levels deep (covers Unreal Win64-Shipping binaries) and pick the largest non-utility .exe.
            var candidates = new List<FileInfo>();
            ScanExecutables(folder, 0, 3, candidates);
            return candidates
                .Where(f => !IgnoredExeFragments.Any(bad => f.Name.Contains(bad, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(f => f.Name.Contains("Shipping", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(f => f.Length)
                .Select(f => f.FullName)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void ScanExecutables(string directory, int depth, int maxDepth, List<FileInfo> results)
    {
        if (depth > maxDepth || results.Count > 64) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly))
        {
            try { results.Add(new FileInfo(file)); } catch (IOException) { }
        }
        if (depth == maxDepth) return;
        foreach (var sub in Directory.EnumerateDirectories(directory))
        {
            var name = Path.GetFileName(sub);
            if (name.StartsWith('.') || name.Equals("_CommonRedist", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Redist", StringComparison.OrdinalIgnoreCase))
                continue;
            try { ScanExecutables(sub, depth + 1, maxDepth, results); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
