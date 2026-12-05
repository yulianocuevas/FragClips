using System.Diagnostics;
using System.Text.Json;
using FragClips.Core.Encoding;

namespace FragClips.EngineHost.Media;

internal sealed record ProbeEvidence(
    EncoderAvailability Availability, double ElapsedSeconds, string? File,
    int? Width, int? Height, string? Codec, string? PixelFormat, int? DecodedFrames,
    string? Sha256, string Detail)
{
    public IReadOnlyList<string>? EncodeArguments { get; init; }
}

internal static class EncoderProbe
{
    public static async Task<IReadOnlySet<string>> ListEncodersAsync(string ffmpeg, CancellationToken token)
    {
        var result = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-encoders"], TimeSpan.FromSeconds(20), token);
        if (result.TimedOut || result.ExitCode != 0 || result.OutputTruncated)
            throw new InvalidOperationException("No se pudo obtener una lista completa de encoders: " + result.Error);
        return result.Output.Split('\n').Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && parts[0].Length == 6 && parts[0][0] == 'V')
            .Select(parts => parts[1]).ToHashSet(StringComparer.Ordinal);
    }

    public static async Task<ProbeEvidence> TestAsync(
        EncoderAvailability availability, string ffmpeg, string outputDirectory, CancellationToken token)
    {
        if (availability.Status != ProbeStatus.NotTested)
            return new ProbeEvidence(availability, 0, null, null, null, null, null, null, null, availability.Detail);

        var candidate = availability.Candidate;
        var id = Guid.NewGuid().ToString("N");
        var provisional = Path.Combine(outputDirectory, $"{candidate.EncoderName}-{id}.partial.mp4");
        var destination = Path.Combine(outputDirectory, $"{candidate.EncoderName}-{id}.mp4");
        var timer = Stopwatch.StartNew();
        var succeeded = false;
        var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-n" };
        if (candidate.Provider == EncoderProvider.IntelQuickSync)
            arguments.AddRange(["-init_hw_device", "qsv=probe:hw,child_device_type=d3d11va"]);
        // Force a hardware QSV implementation; AUTO_ANY could select a software runtime.
        arguments.AddRange(["-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=60:duration=2",
            "-an", "-c:v", candidate.EncoderName, "-b:v", "12M", "-g", "120",
            "-pix_fmt", "yuv420p", "-frames:v", "120", "-movflags", "+faststart", provisional]);
        ProbeEvidence Failed(string detail) => new(
            availability with { Status = ProbeStatus.Failed, Detail = detail }, timer.Elapsed.TotalSeconds,
            null, null, null, null, null, null, null, detail) { EncodeArguments = arguments };
        try
        {
            // Synthetic source only. No desktop, game, microphone or device audio is accessed.
            var encode = await ProcessRunner.RunAsync(ffmpeg, arguments, TimeSpan.FromSeconds(60), token);
            if (encode.TimedOut || encode.ExitCode != 0)
                return Failed(encode.TimedOut ? "Timeout al abrir o ejecutar el encoder." : "Encode falló: " + encode.Error.Trim());

            var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            var inspect = await ProcessRunner.RunAsync(ffprobe,
                ["-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries",
                 "stream=codec_name,width,height,pix_fmt,nb_read_frames", "-of", "json", provisional],
                TimeSpan.FromSeconds(60), token);
            if (inspect.TimedOut || inspect.ExitCode != 0 || inspect.OutputTruncated)
                return Failed("No se pudo inspeccionar/decodificar el archivo: " + inspect.Error.Trim());
            using var json = JsonDocument.Parse(inspect.Output);
            var streams = json.RootElement.GetProperty("streams");
            if (streams.GetArrayLength() != 1) return Failed("El archivo no tiene exactamente un stream de video seleccionado.");
            var stream = streams[0];
            var codec = stream.GetProperty("codec_name").GetString();
            var width = stream.GetProperty("width").GetInt32();
            var height = stream.GetProperty("height").GetInt32();
            var pixelFormat = stream.GetProperty("pix_fmt").GetString();
            var frameCount = int.Parse(stream.GetProperty("nb_read_frames").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
            if (codec != "h264" || width != 1920 || height != 1080 || frameCount != 120)
                return Failed($"Salida inesperada: {codec}, {width}x{height}, {frameCount} frames.");

            var decode = await ProcessRunner.RunAsync(ffmpeg,
                ["-hide_banner", "-v", "error", "-xerror", "-nostdin", "-i", provisional, "-map", "0:v:0", "-f", "null", "-"],
                TimeSpan.FromSeconds(60), token);
            if (decode.TimedOut || decode.ExitCode != 0)
                return Failed("La decodificación completa falló: " + decode.Error.Trim());
            await using var file = File.OpenRead(provisional);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, token)).ToLowerInvariant();
            file.Close();
            File.Move(provisional, destination, overwrite: false);
            succeeded = true;
            var detail = candidate.IsHardware
                ? "Encode sintético y decode completo correctos; backend con selección automática de dispositivo. No acredita captura, rendimiento sostenido ni todos los adaptadores."
                : "Encode por CPU y decode completo correctos. La prueba no autoriza activar fallback de CPU durante una captura.";
            return new ProbeEvidence(availability with { Status = ProbeStatus.Passed, Detail = detail },
                timer.Elapsed.TotalSeconds, destination, width, height, codec, pixelFormat, frameCount, hash, detail)
                { EncodeArguments = arguments };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failed(ex.Message);
        }
        finally
        {
            if (!succeeded && File.Exists(provisional)) File.Delete(provisional);
        }
    }
}
