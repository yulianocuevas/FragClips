using System.Globalization;
using System.Security.Cryptography;
using FragClips.Core.Editing;
using FragClips.Core.Encoding;

namespace FragClips.EngineHost.Media;

internal sealed record ExportResult(string Path, double Duration, int Frames, string Sha256, string Encoder);

internal static class ProjectRenderer
{
    private static string N(double number) => number.ToString("0.########", CultureInfo.InvariantCulture);

    public static async Task<ExportResult> ExportAsync(
        EditProject project, string ffmpeg, string destination, string requestedEncoder,
        IReadOnlyList<EncoderAvailability> available, CancellationToken token,
        IProgress<string>? progress = null, bool verifyFullDecode = true, string? workingDirectory = null)
    {
        project.Validate(true);
        project = project with { Segments = project.Segments.ToArray() };
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(destination)
            || !string.Equals(Path.GetExtension(destination), ".mp4", StringComparison.OrdinalIgnoreCase)
            || File.Exists(destination))
            throw new ArgumentException("La exportación requiere una ruta MP4 nueva; no sobrescribe archivos existentes.");

        if (EncoderDiscovery.IsLiveCaptureActive && requestedEncoder is not "cpu")
            progress?.Report("Aviso: hay una captura activa; el encoder hardware se compartirá con la exportación…");

        var fullDestination = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
        // Reserve ~2.2x expected output size for muxing + movflags faststart rewrite + safety margin.
        var estimatedBytes = checked((long)(project.Duration * 1_600_000 * 2.2) + 512L * 1024 * 1024);
        if (new DriveInfo(Path.GetPathRoot(fullDestination)!).AvailableFreeSpace < estimatedBytes)
            throw new IOException("Espacio libre insuficiente para la exportación y su margen temporal (+faststart).");

        var workRoot = workingDirectory is null ? Path.GetDirectoryName(fullDestination)! : Path.GetFullPath(workingDirectory);
        var work = Path.Combine(workRoot, ".fragclips-export-" + Guid.NewGuid().ToString("N"));
        if (new DriveInfo(Path.GetPathRoot(work)!).AvailableFreeSpace < estimatedBytes)
            throw new IOException("Espacio libre insuficiente en los datos internos para exportar.");
        Directory.CreateDirectory(work);
        var provisional = Path.Combine(work, "render.partial.mp4");
        try
        {
            progress?.Report("Analizando fuentes…");
            var media = new List<MediaInfo>();
            foreach (var segment in project.Segments)
            {
                var info = await MediaInspector.InspectAsync(ffmpeg, segment.Path, token);
                if (segment.Out > info.Duration + 0.05 || segment.Duration < 1.0 / project.Fps)
                    throw new ArgumentException("Recorte fuera del medio o menor de un frame.");
                media.Add(info);
            }
            if (project.MusicPath is not null)
                await MediaInspector.InspectAsync(ffmpeg, project.MusicPath, token, false);

            var encoder = await EncoderDiscovery.VerifyEncoderAsync(requestedEncoder, available, ffmpeg, work, token);
            var arguments = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-n" };
            if (encoder.Provider == EncoderProvider.IntelQuickSync)
                arguments.AddRange(["-init_hw_device", "qsv=export:hw,child_device_type=d3d11va"]);

            var filters = new List<string>();
            var concat = new System.Text.StringBuilder();
            var totalFrames = 0;
            for (var i = 0; i < project.Segments.Length; i++)
            {
                var segment = project.Segments[i];
                var frames = (int)Math.Floor(segment.Duration * project.Fps + 0.000001);
                var seconds = frames / (double)project.Fps;
                totalFrames += frames;
                arguments.AddRange(["-ss", N(segment.In), "-t", N(segment.Duration), "-protocol_whitelist", "file,pipe", "-i", Path.GetFullPath(segment.Path)]);
                var framing = project.Crop
                    ? $"scale={project.Width}:{project.Height}:force_original_aspect_ratio=increase:force_divisible_by=2,crop={project.Width}:{project.Height}:trunc((iw-ow)*{N(project.CropX)}/2)*2:trunc((ih-oh)*{N(project.CropY)}/2)*2"
                    : $"scale={project.Width}:{project.Height}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={project.Width}:{project.Height}:(ow-iw)/2:(oh-ih)/2";
                filters.Add($"[{i}:v:0]setpts=PTS-STARTPTS,{framing},setsar=1,fps={project.Fps},trim=end_frame={frames},setpts=N/({project.Fps}*TB),format=yuv420p[v{i}]");
                // Track a:0 = full mix (Game + Voice); Track a:1 = clean Game/PC-only track when recorded with mic.
                var audioTrackIndex = segment.MuteVoice && media[i].AudioStreams >= 2 ? 1 : 0;
                var audio = media[i].HasAudio
                    ? $"[{i}:a:{audioTrackIndex}]asetpts=PTS-STARTPTS,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,apad,atrim=duration={N(seconds)},volume={N(segment.Volume)}"
                    : $"anullsrc=r=48000:cl=stereo,atrim=duration={N(seconds)},asetpts=PTS-STARTPTS";
                filters.Add(audio + $"[a{i}]");
                concat.Append($"[v{i}][a{i}]");
            }
            var duration = totalFrames / (double)project.Fps;
            filters.Add(concat + $"concat=n={project.Segments.Length}:v=1:a=1[video][baseaudio]");
            if (project.MusicPath is not null)
            {
                arguments.AddRange(["-stream_loop", "-1", "-protocol_whitelist", "file,pipe", "-i", Path.GetFullPath(project.MusicPath)]);
                filters.Add($"[{project.Segments.Length}:a:0]asetpts=PTS-STARTPTS,aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,atrim=duration={N(duration)},volume={N(project.MusicVolume)}[music]");
                filters.Add("[baseaudio][music]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,alimiter=limit=0.95:latency=1[audio]");
            }
            else
            {
                filters.Add("[baseaudio]alimiter=limit=0.95:latency=1[audio]");
            }

            var filterPath = Path.Combine(work, "filters.txt");
            await File.WriteAllTextAsync(filterPath, string.Join(';', filters), token);
            var pixels = (long)project.Width * project.Height;
            var exportBitrateMbps = pixels >= 3840L * 2160 ? (project.Fps >= 60 ? 55 : 40)
                : pixels >= 2560L * 1440 ? (project.Fps >= 60 ? 35 : 25)
                : pixels >= 1920L * 1080 ? (project.Fps >= 60 ? 24 : 18)
                : 12;
            arguments.AddRange([
                "-filter_complex_threads", "2", "-filter_complex_script", filterPath,
                "-map", "[video]", "-map", "[audio]",
                "-c:v", encoder.EncoderName,
            ]);
            if (encoder.Provider == EncoderProvider.NvidiaNvenc)
                arguments.AddRange(["-preset", "p5", "-tune", "hq", "-rc", "vbr", "-profile:v", "high"]);
            else if (encoder.Provider == EncoderProvider.AmdAmf)
                arguments.AddRange(["-quality", "quality", "-rc", "hqvbr", "-profile:v", "high"]);
            else if (encoder.Provider == EncoderProvider.IntelQuickSync)
                arguments.AddRange(["-preset", "slower", "-profile:v", "high"]);
            arguments.AddRange([
                "-b:v", $"{exportBitrateMbps}M", "-maxrate", $"{(int)Math.Ceiling(exportBitrateMbps * 1.25)}M", "-bufsize", $"{exportBitrateMbps * 2}M",
                "-g", (project.Fps * 2).ToString(CultureInfo.InvariantCulture),
                "-pix_fmt", "yuv420p", "-colorspace", "bt709", "-color_range", "tv",
                "-c:a", "aac", "-b:a", "256k", "-ar", "48000",
                "-frames:v", totalFrames.ToString(CultureInfo.InvariantCulture), "-t", N(duration),
                "-movflags", "+faststart", provisional
            ]);
            if (arguments.Sum(a => a.Length + 3) > 28000)
                throw new ArgumentException("Demasiadas rutas largas para Windows. Reduce clips o acorta las rutas de origen.");

            progress?.Report("Renderizando video y mezcla de audio…");
            var encoded = await ProcessRunner.RunAsync(ffmpeg, arguments, TimeSpan.FromHours(4), token);
            if (encoded.ExitCode != 0 || encoded.TimedOut)
                throw new InvalidOperationException("Exportación fallida: " + encoded.Error);

            progress?.Report("Validando el archivo exportado…");
            var output = await MediaInspector.InspectAsync(ffmpeg, provisional, token);
            if (output.Width != project.Width || output.Height != project.Height || output.Codec != "h264"
                || !output.HasAudio || Math.Abs(output.Duration - duration) > 0.15)
                throw new InvalidDataException("El archivo exportado no coincide con el proyecto.");

            if (verifyFullDecode)
            {
                var decoded = await ProcessRunner.RunAsync(ffmpeg,
                    ["-hide_banner", "-v", "error", "-xerror", "-nostdin", "-i", provisional, "-map", "0", "-f", "null", "NUL"],
                    TimeSpan.FromHours(4), token);
                if (decoded.ExitCode != 0 || decoded.TimedOut)
                    throw new InvalidDataException("La validación de video/audio completos falló: " + decoded.Error);
            }

            await using var file = File.OpenRead(provisional);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token)).ToLowerInvariant();
            file.Close();
            token.ThrowIfCancellationRequested();
            await MediaPublisher.PublishAsync(provisional, fullDestination, token);

            var result = new ExportResult(fullDestination, duration, totalFrames, hash, encoder.EncoderName);
            progress?.Report("Exportación verificada y guardada.");
            return result;
        }
        finally
        {
            // Protect cleanup so transient AV locks never mask the original export exception.
            try
            {
                if (Directory.Exists(work))
                {
                    foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories))
                    {
                        try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                    foreach (var folder in Directory.EnumerateDirectories(work, "*", SearchOption.AllDirectories).OrderByDescending(p => p.Length))
                    {
                        try { Directory.Delete(folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                    Directory.Delete(work);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
