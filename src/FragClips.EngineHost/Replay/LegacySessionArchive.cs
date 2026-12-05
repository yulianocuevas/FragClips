using System.Text.Json;

namespace FragClips.EngineHost.Replay;

internal sealed record LegacyArchiveResult(int MovedFiles, int SkippedSessions);

/// <summary>Moves only recognized session internals. Clip directories and user media keep their original paths.</summary>
internal static class LegacySessionArchive
{
    private static readonly string[] InternalFiles =
        ["progress.csv", "session-start.json", "native-report.json", "replay-report.json", "replay-failure.json", "capture-report.json", "source.json"];
    private static readonly string[] InternalFolders = ["buffer", "encoder-check", "operations", "analysis"];

    public static async Task<LegacyArchiveResult> ArchiveAsync(string clipsDirectory, string dataDirectory, CancellationToken token)
    {
        var root = Path.GetFullPath(clipsDirectory);
        var archiveRoot = Path.Combine(Path.GetFullPath(dataDirectory), "legacy-sessions");
        var receipts = Path.Combine(Path.GetFullPath(dataDirectory), "publications");
        if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return new(0, 0);
        var sessions = Directory.EnumerateDirectories(root, "session-*", SearchOption.TopDirectoryOnly).Take(2000).ToList();
        if (File.Exists(Path.Combine(root, "source.json"))) sessions.Insert(0, root);
        var moved = 0;
        var skipped = 0;
        foreach (var session in sessions)
        {
            token.ThrowIfCancellationRequested();
            var source = Path.Combine(session, "source.json");
            try
            {
                if (!File.Exists(source) || new FileInfo(source).Length > 65536
                    || (File.GetAttributes(session) & FileAttributes.ReparsePoint) != 0) continue;
                using var json = JsonDocument.Parse(await File.ReadAllTextAsync(source, token));
                if (!json.RootElement.TryGetProperty("protocolVersion", out var protocol) || protocol.GetInt32() != 4
                    || !json.RootElement.TryGetProperty("backend", out var backend) || backend.GetString() != "WindowsGraphicsCapture") continue;
                var boundary = Path.GetFullPath(session).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (archiveRoot.StartsWith(boundary, StringComparison.OrdinalIgnoreCase)) continue;
                var files = new List<string>();
                foreach (var name in InternalFiles)
                    if (File.Exists(Path.Combine(session, name))) files.Add(Path.Combine(session, name));
                var folders = new List<string>();
                foreach (var name in InternalFolders)
                {
                    var folder = Path.Combine(session, name);
                    if (!Directory.Exists(folder)) continue;
                    var pending = new Stack<string>(); pending.Push(folder);
                    while (pending.TryPop(out var current))
                    {
                        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Enlace en los temporales; se conserva la sesión.");
                        folders.Add(current);
                        files.AddRange(Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly));
                        foreach (var child in Directory.EnumerateDirectories(current)) pending.Push(child);
                        if (files.Count > 8192 || folders.Count > 512) throw new IOException("Sesión demasiado grande para reorganizar automáticamente.");
                    }
                }
                if (files.Any(f => (File.GetAttributes(f) & FileAttributes.ReparsePoint) != 0)) { skipped++; continue; }
                if (files.Any(f => File.GetLastWriteTimeUtc(f) > DateTime.UtcNow.AddMinutes(-5))) { skipped++; continue; }
                // An active writer must never have its session moved.
                foreach (var file in files) { using var probe = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None); }

                var clips = Path.Combine(session, "clips");
                if (Directory.Exists(clips) && (File.GetAttributes(clips) & FileAttributes.ReparsePoint) == 0)
                    foreach (var clip in Directory.EnumerateFiles(clips, "*.mp4").Take(2000))
                        if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(clip), "N", out var id))
                            await ClipPublicationJournal.WriteAsync(receipts,
                                new ClipPublicationReceipt(1, id, Path.GetFullPath(clip), new FileInfo(clip).Length, null), token);

                var archive = Path.Combine(archiveRoot, Path.GetFileName(session) + "-" + Guid.NewGuid().ToString("N")[..8]);
                foreach (var file in files.OrderBy(f => f.Equals(source, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                {
                    token.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(session, file);
                    if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative)) throw new IOException("Ruta fuera de la sesión.");
                    var target = Path.Combine(archive, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(file, target, overwrite: false);
                    moved++;
                }
                foreach (var folder in folders.OrderByDescending(p => p.Length))
                    if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException) { skipped++; }
        }
        return new(moved, skipped);
    }
}
