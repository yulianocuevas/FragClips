using System.Diagnostics;
using System.Text.Json;

namespace FragClips.EngineHost.Media;

internal static class NativeMetadata
{
    public static async Task<JsonDocument> ReadAsync(string path, CancellationToken token, TimeSpan? maximumWait = null)
    {
        var timeout = maximumWait ?? TimeSpan.FromSeconds(3);
        var clock = Stopwatch.StartNew();
        Exception? last = null;
        do
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
                if (stream.Length > 1024 * 1024) throw new InvalidDataException("Metadatos nativos demasiado grandes.");
                return await JsonDocument.ParseAsync(stream, cancellationToken: token);
            }
            catch (IOException ex) when (ex is FileNotFoundException || (ex.HResult & 0xFFFF) is 32 or 33) { last = ex; }
            catch (JsonException ex) { last = ex; }
            if (clock.Elapsed >= timeout) break;
            await Task.Delay(20, token);
        } while (true);
        throw new InvalidDataException("No se pudieron leer metadatos nativos completos: " + Path.GetFileName(path), last);
    }
}
