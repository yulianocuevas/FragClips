using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using FragClips.Core.Capture;
using FragClips.Core.Encoding;
using FragClips.EngineHost.Media;

namespace FragClips.EngineHost.Capture;

internal static class CaptureSession
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static CaptureRequest ParseRequest(IReadOnlyDictionary<string, string> options, bool replay = false)
    {
        string Required(string key) => options.TryGetValue(key, out var value) ? value : throw new ArgumentException("Falta " + key);
        var source = Required("--source");
        var isFixture = source == "fixture";
        var handle = isFixture ? 0UL : source.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.Parse(source[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : ulong.Parse(source, CultureInfo.InvariantCulture);
        var audio = Required("--audio") switch
        {
            "none" => CaptureAudioMode.None, "process" => CaptureAudioMode.Process, "system" => CaptureAudioMode.System,
            _ => throw new ArgumentException("Audio inválido: none, process o system.")
        };
        var microphone = Required("--microphone") switch
        {
            "none" => false, "default" => true,
            _ => throw new ArgumentException("Micrófono inválido: none o default. No se activa por omisión.")
        };
        var request = new CaptureRequest(
            isFixture ? CaptureSourceKind.Fixture : CaptureSourceKind.Window,
            handle, audio, microphone, Required("--encoder"),
            int.Parse(Required("--seconds"), CultureInfo.InvariantCulture),
            int.Parse(Required("--fps"), CultureInfo.InvariantCulture), 0,
            options.TryGetValue("--fixture-width", out var fw) ? int.Parse(fw, CultureInfo.InvariantCulture) : 960,
            options.TryGetValue("--fixture-height", out var fh) ? int.Parse(fh, CultureInfo.InvariantCulture) : 540);
        (request with { Seconds = replay ? Math.Min(request.Seconds, 30) : request.Seconds }).Validate();
        return request;
    }

    public static async Task<string> RunAsync(CaptureRequest request, string native, string ffmpeg,
        string directory, IReadOnlyList<EncoderAvailability> available, CancellationToken cancellationToken)
    {
        request.Validate();
        if (!Path.IsPathFullyQualified(native) || !File.Exists(native))
            throw new ArgumentException("Falta --native con ruta absoluta al helper de captura.");
        if (!Path.IsPathFullyQualified(directory) || File.Exists(directory) || Directory.Exists(directory))
            throw new ArgumentException("--output debe ser una carpeta absoluta nueva; no se sobrescriben medios.");

        Directory.CreateDirectory(directory);
        var encoder = await EncoderDiscovery.VerifyEncoderAsync(request.Encoder, available, ffmpeg, directory, cancellationToken);
        var metadataPath = Path.Combine(directory, "source.json");
        var nativeReportPath = Path.Combine(directory, "native-report.json");
        var audioPath = Path.Combine(directory, "process-audio.wav");
        var micPath = Path.Combine(directory, "microphone.wav");
        var videoPath = Path.Combine(directory, "video-only.partial.mp4");
        var provisional = Path.Combine(directory, "clip.partial.mp4");
        var destination = Path.Combine(directory, "clip.mp4");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(request.Seconds + 40));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var nativeArgs = new List<string>
        {
            "--seconds", request.Seconds.ToString(CultureInfo.InvariantCulture),
            "--fps", request.Fps.ToString(CultureInfo.InvariantCulture),
            "--audio", request.Audio.ToString().ToLowerInvariant(),
            "--microphone", request.Microphone ? "true" : "false",
            "--metadata", metadataPath, "--report", nativeReportPath,
            "--audio-file", audioPath, "--mic-file", micPath
        };
        if (request.Source == CaptureSourceKind.Fixture) nativeArgs.Add("--fixture");
        else nativeArgs.AddRange(["--window", $"0x{request.WindowHandle:X}"]);
        if (request.Source == CaptureSourceKind.Fixture)
            nativeArgs.AddRange(["--fixture-width", request.FixtureWidth.ToString(CultureInfo.InvariantCulture),
                "--fixture-height", request.FixtureHeight.ToString(CultureInfo.InvariantCulture)]);
        if (request.ExpectedProcessId != 0)
            nativeArgs.AddRange(["--expected-process", request.ExpectedProcessId.ToString(CultureInfo.InvariantCulture)]);

        using var capture = ProcessRunner.StartProcess(native, nativeArgs);
        var nativeError = ProcessRunner.ReadBoundedAsync(capture.StandardError);
        using var cancelCapture = linked.Token.Register(() => ProcessRunner.KillProcessTree(capture));
        Process? encode = null;
        Task? encodeErrorTask = null;
        Task? encodeOutputTask = null;
        Task? pumpTask = null;
        try
        {
            while (!File.Exists(metadataPath))
            {
                linked.Token.ThrowIfCancellationRequested();
                if (capture.HasExited) throw new InvalidOperationException("No se pudo iniciar captura: " + (await nativeError).Text);
                await Task.Delay(20, linked.Token);
            }
            using var metadata = await NativeMetadata.ReadAsync(metadataPath, linked.Token);
            var width = metadata.RootElement.GetProperty("width").GetInt32();
            var height = metadata.RootElement.GetProperty("height").GetInt32();
            if (width < 2 || width > 3840 || height < 2 || height > 2160)
                throw new InvalidOperationException("Dimensiones de captura fuera del límite del ensayo.");

            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-n" };
            if (encoder.Provider == EncoderProvider.IntelQuickSync)
                args.AddRange(["-init_hw_device", "qsv=capture:hw,child_device_type=d3d11va"]);
            args.AddRange([
                "-f", "rawvideo", "-pixel_format", "bgra", "-video_size", $"{width}x{height}",
                "-framerate", request.Fps.ToString(CultureInfo.InvariantCulture), "-i", "pipe:0", "-an",
                "-vf", $"crop={width / 2 * 2}:{height / 2 * 2}", "-c:v", encoder.EncoderName,
                "-b:v", "12M", "-g", (request.Fps * 2).ToString(CultureInfo.InvariantCulture),
                "-pix_fmt", "yuv420p", "-movflags", "+faststart", videoPath
            ]);
            encode = ProcessRunner.StartProcess(ffmpeg, args);
            var encodeError = ProcessRunner.ReadBoundedAsync(encode.StandardError);
            var encodeOutput = ProcessRunner.ReadBoundedAsync(encode.StandardOutput);
            encodeErrorTask = encodeError;
            encodeOutputTask = encodeOutput;
            using var cancelEncode = linked.Token.Register(() => ProcessRunner.KillProcessTree(encode));
            pumpTask = PumpAsync(capture, encode, linked.Token);
            await capture.StandardInput.WriteLineAsync("start".AsMemory(), linked.Token);
            capture.StandardInput.Close();
            await Task.WhenAll(pumpTask, capture.WaitForExitAsync(linked.Token), encode.WaitForExitAsync(linked.Token));
            var nativeResult = await nativeError;
            var encodeResult = await encodeError;
            await encodeOutput;
            if (capture.ExitCode != 0 || encode.ExitCode != 0)
                throw new InvalidOperationException($"Captura/encode fallidos: {nativeResult.Text} {encodeResult.Text}");
            if (!File.Exists(nativeReportPath))
                throw new InvalidOperationException("La captura terminó sin su informe de cierre.");

            var muxArgs = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-n", "-i", videoPath };
            var audioInputs = 0;
            if (request.Audio != CaptureAudioMode.None) { muxArgs.AddRange(["-i", audioPath]); audioInputs++; }
            if (request.Microphone) { muxArgs.AddRange(["-i", micPath]); audioInputs++; }
            muxArgs.AddRange(["-map", "0:v:0"]);
            for (var i = 1; i <= audioInputs; i++) muxArgs.AddRange(["-map", $"{i}:a:0"]);
            muxArgs.AddRange(["-c:v", "copy"]);
            if (audioInputs > 0) muxArgs.AddRange(["-c:a", "aac", "-b:a", "192k"]);
            if (request.Audio != CaptureAudioMode.None)
                muxArgs.AddRange(["-metadata:s:a:0", request.Audio == CaptureAudioMode.Process
                    ? "title=Audio del proceso seleccionado" : "title=Audio del dispositivo de sistema"]);
            if (request.Microphone)
                muxArgs.AddRange([$"-metadata:s:a:{audioInputs - 1}", "title=Microfono predeterminado de comunicaciones"]);
            muxArgs.AddRange(["-t", request.Seconds.ToString(CultureInfo.InvariantCulture), "-movflags", "+faststart", provisional]);

            var mux = await ProcessRunner.RunAsync(ffmpeg, muxArgs, TimeSpan.FromSeconds(30), cancellationToken);
            if (mux.TimedOut || mux.ExitCode != 0)
                throw new InvalidOperationException("No se pudo finalizar el MP4: " + mux.Error);

            var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            var probe = await ProcessRunner.RunAsync(ffprobe,
                ["-v", "error", "-count_frames", "-show_streams", "-show_format", "-of", "json", provisional],
                TimeSpan.FromSeconds(30), cancellationToken);
            if (probe.ExitCode != 0 || probe.TimedOut || probe.OutputTruncated)
                throw new InvalidOperationException("No se pudo validar el contenedor.");

            using var media = JsonDocument.Parse(probe.Output);
            var streams = media.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
            if (video.GetProperty("codec_name").GetString() != "h264"
                || int.Parse(video.GetProperty("nb_read_frames").GetString()!, CultureInfo.InvariantCulture) != request.Seconds * request.Fps
                || video.GetProperty("width").GetInt32() != width / 2 * 2
                || video.GetProperty("height").GetInt32() != height / 2 * 2
                || video.GetProperty("avg_frame_rate").GetString() != $"{request.Fps}/1"
                || streams.Count(s => s.GetProperty("codec_type").GetString() == "audio") != audioInputs)
                throw new InvalidOperationException("Streams o número de frames inesperados.");
            foreach (var stream in streams.Where(s => s.GetProperty("codec_type").GetString() == "audio"))
                if (stream.GetProperty("codec_name").GetString() != "aac" || stream.GetProperty("sample_rate").GetString() != "48000")
                    throw new InvalidOperationException("Formato de audio inesperado.");

            var decode = await ProcessRunner.RunAsync(ffmpeg,
                ["-hide_banner", "-v", "error", "-xerror", "-nostdin", "-i", provisional, "-map", "0", "-f", "null", "NUL"],
                TimeSpan.FromSeconds(30), cancellationToken);
            if (decode.ExitCode != 0 || decode.TimedOut)
                throw new InvalidOperationException("Decode completo falló: " + decode.Error);

            FixtureAnalysis? analysis = null;
            if (request.Source == CaptureSourceKind.Fixture)
                analysis = await FixtureAnalyzer.AnalyzeAsync(ffmpeg, provisional, directory, audioInputs > 0, cancellationToken);
            using var nativeReport = await NativeMetadata.ReadAsync(nativeReportPath, cancellationToken);
            var qualityWarnings = new List<string>();
            if (nativeReport.RootElement.GetProperty("lateSlots").GetUInt64() > 0)
                qualityWarnings.Add("Se observaron slots de video tardíos; el archivo válido no acredita el presupuesto de rendimiento del producto.");
            if (analysis?.Within50Ms == false)
                qualityWarnings.Add("Los pulsos de la fixture no cumplen la comprobación corta de sincronía/completitud.");
            foreach (var name in new[] { "audio", "microphone" })
                if (nativeReport.RootElement.TryGetProperty(name, out var audioStats)
                    && (audioStats.GetProperty("timestampErrors").GetUInt64() > 0 || audioStats.GetProperty("discontinuities").GetUInt64() > 0))
                    qualityWarnings.Add($"{name}: se detectaron discontinuidades o timestamps no válidos; revisar native-report.json.");

            await using var file = File.OpenRead(provisional);
            var hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(file, cancellationToken)).ToLowerInvariant();
            file.Close();
            File.Move(provisional, destination, overwrite: false);

            var report = JsonSerializer.Serialize(new
            {
                schemaVersion = 1, createdAtUtc = DateTimeOffset.UtcNow,
                request, encoder, source = metadata.RootElement, native = nativeReport.RootElement,
                media = media.RootElement, fixtureAnalysis = analysis, sha256 = hash,
                validation = "MediaDecodedAndSourceChecked", qualityWarnings,
                file = destination, nativeArguments = nativeArgs, encodeArguments = args, muxArguments = muxArgs,
                limitation = "Ensayo de captura WGC con readback CPU, CFR y audio WAV temporal. No es zero-copy ni Instant Replay."
            }, JsonOptions);
            await File.WriteAllTextAsync(Path.Combine(directory, "capture-report.json"), report, cancellationToken);
            foreach (var warning in qualityWarnings) Console.Error.WriteLine("Aviso de calidad: " + warning);
            return report;
        }
        catch (Exception ex)
        {
            Exception failure = cancellationToken.IsCancellationRequested
                ? new OperationCanceledException("Captura cancelada.", ex, cancellationToken)
                : timeout.IsCancellationRequested
                    ? new TimeoutException("Timeout del ensayo de captura. Los parciales no se presentan como clips terminados.", ex) : ex;
            try
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "failure-report.json"),
                    JsonSerializer.Serialize(new
                    {
                        createdAtUtc = DateTimeOffset.UtcNow, request, error = failure.Message,
                        status = "Failed", published = File.Exists(destination)
                    }, JsonOptions), CancellationToken.None);
            }
            catch (IOException) { Console.Error.WriteLine("No se pudo persistir el informe del fallo."); }
            if (!ReferenceEquals(failure, ex)) throw failure;
            throw;
        }
        finally
        {
            ProcessRunner.KillProcessTree(capture);
            ProcessRunner.KillProcessTree(encode);
            if (pumpTask is not null) { try { await pumpTask; } catch (Exception) { } }
            await capture.WaitForExitAsync(CancellationToken.None);
            await ProcessRunner.DrainQuietlyAsync(nativeError);
            if (encode is not null)
            {
                await encode.WaitForExitAsync(CancellationToken.None);
                await ProcessRunner.DrainQuietlyAsync(encodeErrorTask);
                await ProcessRunner.DrainQuietlyAsync(encodeOutputTask);
                encode.Dispose();
            }
        }
    }

    internal static Task<EncoderCandidate> VerifyEncoderAsync(string requested, IReadOnlyList<EncoderAvailability> available,
        string ffmpeg, string directory, CancellationToken token) =>
        EncoderDiscovery.VerifyEncoderAsync(requested, available, ffmpeg, directory, token);

    internal static Process Start(string executable, IEnumerable<string> arguments) =>
        ProcessRunner.StartProcess(executable, arguments);

    internal static async Task PumpAsync(Process capture, Process encode, CancellationToken token)
    {
        try { await capture.StandardOutput.BaseStream.CopyToAsync(encode.StandardInput.BaseStream, 65536, token); }
        catch { ProcessRunner.KillProcessTree(capture); ProcessRunner.KillProcessTree(encode); throw; }
        finally { encode.StandardInput.Close(); }
    }

    internal static void Kill(Process process) => ProcessRunner.KillProcessTree(process);
}
