using System.Globalization;
using System.Text.Json;

namespace FragClips.EngineHost.Media;

internal sealed record MediaInfo(string Path, double Duration, int Width, int Height, string Codec, long Bytes, bool HasAudio, int AudioStreams = 0);

internal static class MediaInspector
{
    public static void LocalFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Selecciona un archivo local existente con ruta absoluta.");

        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal)
            || (Uri.TryCreate(full, UriKind.Absolute, out var uri) && uri.IsUnc)
            || !File.Exists(full))
            throw new ArgumentException("Selecciona un archivo local existente con ruta absoluta.");
    }

    public static async Task<MediaInfo> InspectAsync(string ffmpeg, string path, CancellationToken token, bool requireVideo = true)
    {
        LocalFile(path);
        var full = Path.GetFullPath(path);
        var probe = await ProcessRunner.RunAsync(Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe"),
            ["-v", "error", "-protocol_whitelist", "file,pipe", "-show_entries", "stream=codec_type,codec_name,width,height:format=duration", "-of", "json", full],
            TimeSpan.FromSeconds(30), token);
        if (probe.ExitCode != 0 || probe.TimedOut || probe.OutputTruncated)
            throw new InvalidDataException("No se pudo analizar el medio: " + probe.Error);
        using var json = JsonDocument.Parse(probe.Output);
        var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => s.GetProperty("codec_type").GetString() == "video");
        var audioStreams = streams.Count(s => s.GetProperty("codec_type").GetString() == "audio");
        var audio = audioStreams > 0;
        var duration = double.Parse(json.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
        if (!double.IsFinite(duration) || duration <= 0 || duration > 24 * 3600
            || (requireVideo && video.ValueKind == JsonValueKind.Undefined)
            || (!requireVideo && !audio))
            throw new InvalidDataException("El medio no contiene las pistas o duración requeridas (máx. 24 h).");
        return new(full, duration,
            video.ValueKind == JsonValueKind.Undefined ? 0 : video.GetProperty("width").GetInt32(),
            video.ValueKind == JsonValueKind.Undefined ? 0 : video.GetProperty("height").GetInt32(),
            video.ValueKind == JsonValueKind.Undefined ? "audio" : video.GetProperty("codec_name").GetString()!,
            new FileInfo(full).Length, audio, audioStreams);
    }

    public static async Task ThumbnailAsync(string ffmpeg, string source, string destination, CancellationToken token)
    {
        LocalFile(source);
        var result = await ProcessRunner.RunAsync(ffmpeg,
            ["-hide_banner", "-v", "error", "-nostdin", "-n", "-protocol_whitelist", "file,pipe", "-i", Path.GetFullPath(source),
             "-map", "0:v:0", "-frames:v", "1", "-vf", "scale=320:180:force_original_aspect_ratio=decrease,pad=320:180:(ow-iw)/2:(oh-ih)/2", "-update", "1", destination],
            TimeSpan.FromSeconds(30), token);
        if (result.ExitCode != 0 || result.TimedOut)
            throw new InvalidDataException("No se pudo generar miniatura: " + result.Error);
    }
}
