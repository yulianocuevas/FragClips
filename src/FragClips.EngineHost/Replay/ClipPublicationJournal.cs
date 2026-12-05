using System.Text.Json;

namespace FragClips.EngineHost.Replay;

internal sealed record ClipPublicationReceipt(int Version, Guid Id, string File, long Bytes, string? Sha256);

/// <summary>Durable publication intents survive session-buffer cleanup and interrupted library indexing.</summary>
internal static class ClipPublicationJournal
{
    public static async Task WriteAsync(string directory, ClipPublicationReceipt receipt, CancellationToken token)
    {
        if (!Valid(receipt)) throw new InvalidDataException("Recibo de publicación inválido.");
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, $"{receipt.Id:N}.json");
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".writing";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, receipt, cancellationToken: token);
                await stream.FlushAsync(token);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static IReadOnlyList<string> ReadCandidates(string directory, int maximum = 2000)
    {
        if (!Directory.Exists(directory)) return [];
        var paths = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc).Take(Math.Clamp(maximum, 1, 10000)))
        {
            try
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) continue;
                var info = new FileInfo(file);
                if (info.Length > 16384 || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                var receipt = JsonSerializer.Deserialize<ClipPublicationReceipt>(File.ReadAllText(file));
                if (receipt is null || receipt.Id != id || !Valid(receipt)) continue;
                var clip = new FileInfo(receipt.File);
                if (clip.Exists && clip.Length == receipt.Bytes && (clip.Attributes & FileAttributes.ReparsePoint) == 0)
                    paths.Add(clip.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool Valid(ClipPublicationReceipt receipt) =>
        receipt.Version == 1 && receipt.Id != Guid.Empty && receipt.Bytes > 0
        && !string.IsNullOrWhiteSpace(receipt.File) && Path.IsPathFullyQualified(receipt.File)
        && !receipt.File.StartsWith(@"\\", StringComparison.Ordinal) && !receipt.File.StartsWith("//", StringComparison.Ordinal)
        && receipt.File.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
        && (receipt.Sha256 is null || (receipt.Sha256.Length == 64 && receipt.Sha256.All(Uri.IsHexDigit)));
}
