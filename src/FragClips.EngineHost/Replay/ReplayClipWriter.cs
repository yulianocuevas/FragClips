using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using FragClips.Core.Replay;
using FragClips.EngineHost.Capture;
using FragClips.EngineHost.Media;

namespace FragClips.EngineHost.Replay;

internal sealed record ReplayClipResult(Guid Id, string Status, string? File, string? Sha256,
    double RequestedSeconds, double RequestEndSeconds, double? ActualStartSeconds, double? ActualEndSeconds,
    bool LimitedHistory, int FramesAtRequest, int FramesAtPublication, bool CaptureActiveAtPublication,
    string Detail)
{
    public FixtureAnalysis? FixtureAnalysis { get; init; }
}

internal sealed record SaveWork(ReplayReservation Reservation, int FramesAtRequest, bool IsLive = false);

internal sealed class ReplayClipWriter(ReplayStore store, string ffmpeg, int fps, bool fixture,
    Func<int> progress, Func<bool> captureActive, bool verifyFullDecode = true,
    string? clipOutputDirectory = null, string? clipNamePrefix = null, string? publicationDirectory = null)
{
    private static string Seconds(long ticks) => TimeSpan.FromTicks(ticks).TotalSeconds.ToString("0.0000000", CultureInfo.InvariantCulture);

    private static string SanitizeFilePrefix(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "FragClips";
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray());
        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"[\s_]+", "_").Trim('_', '.');
        if (string.IsNullOrWhiteSpace(cleaned)) return "FragClips";
        return cleaned.Length > 48 ? cleaned[..48].TrimEnd('_', '.') : cleaned;
    }

    private static string BuildFinalPath(string outputDir, string? prefix, Guid id)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return Path.Combine(outputDir, $"{id:N}.mp4");
        var safePrefix = SanitizeFilePrefix(prefix);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var baseName = $"{safePrefix}_{stamp}";
        var candidate = Path.Combine(outputDir, baseName + ".mp4");
        for (var suffix = 2; File.Exists(candidate) && suffix < 1000; suffix++)
            candidate = Path.Combine(outputDir, $"{baseName}_{suffix}.mp4");
        return candidate;
    }

    public async Task<ReplayClipResult> SaveAsync(SaveWork work, CancellationToken token)
    {
        var reservation = work.Reservation;
        var id = reservation.Id;
        var publishDir = string.IsNullOrWhiteSpace(clipOutputDirectory)
            ? Path.Combine(store.Root, "clips")
            : Path.GetFullPath(clipOutputDirectory);
        Directory.CreateDirectory(publishDir);
        var final = BuildFinalPath(publishDir, clipNamePrefix, id);
        var provisional = Path.Combine(store.Root, "clips", $"{id:N}.partial.mp4");
        var temporaryLists = new List<string>();
        var published = false;

        ReplayClipResult Result(string status, string? file, string? hash, double? start, double? end, string detail) => new(
            id, status, file, hash, TimeSpan.FromTicks(reservation.RequestedDurationTicks).TotalSeconds,
            TimeSpan.FromTicks(reservation.RequestedEndTicks).TotalSeconds, start, end,
            reservation.LimitedHistory, work.FramesAtRequest, progress(), captureActive(), detail);
        try
        {
            await store.WriteOperationAsync(id, new { state = "WaitingForSegments", reservation }, token);
            var wait = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<ReplaySegment>? segments;
            while ((segments = store.Ring.GetReady(id)) is null)
            {
                if (store.ProducerCompleted || wait.Elapsed > TimeSpan.FromSeconds(15))
                    throw new InvalidOperationException("No se cerraron los segmentos necesarios o existe un hueco temporal.");
                await Task.Delay(25, token);
            }
            var first = segments[0];
            var durationTicks = reservation.RequestedEndTicks - first.StartTicks;
            if (durationTicks <= 0) throw new InvalidOperationException("Intervalo de clip vacío.");

            // Ensure adequate free space on both staging and final publish volumes (+faststart peak ~2.2x segment bytes).
            var requiredSpace = Math.Max(512L * 1024 * 1024, (long)(segments.Sum(s => s.Bytes) * 2.2));
            if (new DriveInfo(Path.GetPathRoot(store.Root)!).AvailableFreeSpace < requiredSpace
                || new DriveInfo(Path.GetPathRoot(publishDir)!).AvailableFreeSpace < requiredSpace)
                throw new IOException("Espacio libre insuficiente para finalizar el clip de replay (+faststart).");

            var mediaTimeout = TimeSpan.FromSeconds(Math.Max(60, TimeSpan.FromTicks(durationTicks).TotalSeconds * 0.75 + 30));
            async Task<string> ListAsync(string kind, Func<int, string> filename)
            {
                var list = store.OwnedPath($"save-{id:N}-{kind}.ffconcat");
                temporaryLists.Add(list);
                var lines = new List<string> { "ffconcat version 1.0" };
                foreach (var segment in segments)
                {
                    var relative = Path.GetRelativePath(store.Buffer, filename(segment.Index)).Replace('\\', '/');
                    if (relative.Contains('\'') || relative.StartsWith("..", StringComparison.Ordinal))
                        throw new InvalidDataException("Ruta de concatenación inválida.");
                    lines.Add($"file '{relative}'");
                    lines.Add("duration " + Seconds(segment.EndTicks - segment.StartTicks));
                }
                await File.WriteAllLinesAsync(list, lines, new System.Text.UTF8Encoding(false), token);
                return list;
            }

            var videoList = await ListAsync("video", store.VideoPath);
            var args = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-n", "-f", "concat", "-safe", "1", "-i", videoList };
            var audioInputs = 0;
            if (store.Audio) { args.AddRange(["-f", "concat", "-safe", "1", "-i", await ListAsync("audio", i => store.AudioPath(i))]); audioInputs++; }
            if (store.Microphone) { args.AddRange(["-f", "concat", "-safe", "1", "-i", await ListAsync("mic", i => store.AudioPath(i, true))]); audioInputs++; }
            var expectedAudioStreams = audioInputs;
            if (store.Audio && store.Microphone)
            {
                // Track 1 (default): balanced Game/PC + Microphone mix ready for Windows/Discord/TikTok.
                // Track 2: clean Game/PC audio only (so the Editor can strip microphone voice in 1 click).
                // Track 3: isolated Microphone track for external NLEs (Premiere/DaVinci/CapCut).
                args.AddRange([
                    "-filter_complex", "[1:a:0][2:a:0]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,alimiter=limit=0.95:latency=1[mix]",
                    "-map", "0:v:0", "-map", "[mix]", "-map", "1:a:0", "-map", "2:a:0",
                    "-c:v", "copy",
                    "-c:a", "aac", "-b:a", "256k", "-ar", "48000",
                    "-disposition:a:0", "default", "-disposition:a:1", "0", "-disposition:a:2", "0",
                    "-metadata:s:a:0", "handler_name=Mezcla (Juego + Voz)",
                    "-metadata:s:a:1", "handler_name=Juego / PC",
                    "-metadata:s:a:2", "handler_name=Micrófono"
                ]);
                expectedAudioStreams = 3;
            }
            else
            {
                args.AddRange(["-map", "0:v:0"]);
                for (var i = 1; i <= audioInputs; i++) args.AddRange(["-map", $"{i}:a:0"]);
                args.AddRange(["-c:v", "copy"]);
                if (audioInputs > 0) args.AddRange(["-c:a", "aac", "-b:a", "256k", "-ar", "48000"]);
            }
            args.AddRange(["-t", Seconds(durationTicks), "-movflags", "+faststart", provisional]);

            await store.WriteOperationAsync(id, new { state = "Writing", reservation, segmentIndices = segments.Select(s => s.Index), arguments = args }, token);
            var mux = await ProcessRunner.RunAsync(ffmpeg, args, mediaTimeout, token);
            if (mux.ExitCode != 0 || mux.TimedOut) throw new InvalidOperationException("Falló mux del replay: " + mux.Error);

            var probe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            // Single fast header/stream probe (skip expensive -count_frames in live gaming hot path).
            var probeArgs = verifyFullDecode
                ? new[] { "-v", "error", "-count_frames", "-show_entries", "stream=codec_type,codec_name,duration,nb_read_frames:format=duration", "-of", "json", provisional }
                : new[] { "-v", "error", "-show_entries", "stream=codec_type,codec_name,duration:format=duration", "-of", "json", provisional };
            var inspect = await ProcessRunner.RunAsync(probe, probeArgs, mediaTimeout, token);
            if (inspect.ExitCode != 0 || inspect.TimedOut || inspect.OutputTruncated)
                throw new InvalidDataException("No se pudo inspeccionar el replay.");

            using var json = JsonDocument.Parse(inspect.Output);
            var streams = json.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
            var duration = double.Parse(video.GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
            if (video.GetProperty("codec_name").GetString() != "h264" || duration <= 0
                || Math.Abs(duration - TimeSpan.FromTicks(durationTicks).TotalSeconds) > 1.1 / fps
                || streams.Count(s => s.GetProperty("codec_type").GetString() == "audio") != expectedAudioStreams)
                throw new InvalidDataException("Duración o streams inesperados en el replay.");

            var firstPacket = await ProcessRunner.RunAsync(probe,
                ["-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1", "-show_entries", "packet=flags", "-of", "csv=p=0", provisional],
                TimeSpan.FromSeconds(15), token);
            if (firstPacket.ExitCode != 0 || firstPacket.TimedOut || !firstPacket.Output.Contains('K'))
                throw new InvalidDataException("El clip no comienza en un fotograma clave.");

            if (verifyFullDecode)
            {
                var times = await PacketTiming.ReadAsync(probe, provisional, mediaTimeout, token);
                if (times.Count == 0 || times.Minimum < -0.001 || times.Maximum >= TimeSpan.FromTicks(durationTicks).TotalSeconds + 0.001)
                    throw new InvalidDataException("El replay contiene frames posteriores al instante solicitado.");

                var decode = await ProcessRunner.RunAsync(ffmpeg,
                    ["-v", "error", "-xerror", "-nostdin", "-i", provisional, "-map", "0", "-f", "null", "NUL"], mediaTimeout, token);
                if (decode.ExitCode != 0 || decode.TimedOut)
                    throw new InvalidDataException("Decode completo del replay falló: " + decode.Error);
            }

            FixtureAnalysis? analysis = null;
            if (fixture && duration >= 1)
            {
                var analysisDirectory = Path.Combine(store.Root, "analysis", id.ToString("N"));
                Directory.CreateDirectory(analysisDirectory);
                analysis = await FixtureAnalyzer.AnalyzeAsync(ffmpeg, provisional, analysisDirectory, audioInputs > 0, token);
            }

            string? hash = null;
            if (verifyFullDecode || new FileInfo(provisional).Length <= 256L * 1024 * 1024)
            {
                await using var file = File.OpenRead(provisional);
                hash = Convert.ToHexString(await SHA256.HashDataAsync(file, token)).ToLowerInvariant();
                file.Close();
            }

            await store.WriteOperationAsync(id, new { state = "Validated", reservation, sha256 = hash, final }, token);
            if (publicationDirectory is not null)
                await ClipPublicationJournal.WriteAsync(publicationDirectory,
                    new ClipPublicationReceipt(1, id, final, new FileInfo(provisional).Length, hash), token);
            token.ThrowIfCancellationRequested();
            await MediaPublisher.PublishAsync(provisional, final, token);
            published = true;

            var detail = verifyFullDecode
                ? "Inicio alineado a keyframe; el preroll puede ampliar el intervalo hasta un GOP. Final sin PTS posteriores a la solicitud; decode completo correcto."
                : "Inicio alineado a keyframe; guardado rápido validado por cabecera y primer fotograma clave sin bloquear el juego.";
            var result = Result("Published", final, hash, TimeSpan.FromTicks(first.StartTicks).TotalSeconds,
                TimeSpan.FromTicks(first.StartTicks).TotalSeconds + duration, detail)
                with { FixtureAnalysis = analysis };
            await store.WriteOperationAsync(id, new { state = "Published", result }, CancellationToken.None);
            return result;
        }
        catch (Exception error)
        {
            // A published clip is never removed if its metadata write failed afterwards.
            var result = Result(published ? "PublishedMetadataError" : "Failed", published ? final : null,
                null, null, null, error.Message);
            try { await store.WriteOperationAsync(id, new { state = result.Status, result }, CancellationToken.None); }
            catch (IOException) { Console.Error.WriteLine("No se pudo persistir el estado de guardado."); }
            return result;
        }
        finally
        {
            store.Ring.Release(id);
            if (!published && File.Exists(provisional))
            {
                try { File.Delete(provisional); }
                catch (IOException) { Console.Error.WriteLine("No se pudo limpiar un archivo parcial de guardado."); }
                catch (UnauthorizedAccessException) { }
            }
            foreach (var list in temporaryLists)
            {
                try { File.Delete(list); }
                catch (IOException) { Console.Error.WriteLine("No se pudo limpiar una lista temporal de guardado."); }
            }
        }
    }
}
