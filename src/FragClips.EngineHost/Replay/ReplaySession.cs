using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using FragClips.Core.Capture;
using FragClips.Core.Encoding;
using FragClips.Core.Replay;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Windows;

namespace FragClips.EngineHost.Replay;

internal static class ReplaySession
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
    private static long Clock100ns() => (long)((decimal)Stopwatch.GetTimestamp() * TimeSpan.TicksPerSecond / Stopwatch.Frequency);

    private static long ReadInt64Flexible(JsonElement element) =>
        element.ValueKind == JsonValueKind.String
            ? long.Parse(element.GetString()!, CultureInfo.InvariantCulture)
            : element.GetInt64();

    public static async Task<string> RunAsync(
        ReplayRequest request, string native, string ffmpeg, string directory,
        IReadOnlyList<EncoderAvailability> available, CancellationToken cancellationToken,
        ReplayControl? control = null, IProgress<ReplayUpdate>? updates = null,
        int diagnosticExitDelayMs = 0, bool verifyFullDecode = true,
        string? clipOutputDirectory = null, string? clipNamePrefix = null, string? publicationDirectory = null)
    {
        request.Validate();
        if (diagnosticExitDelayMs is < 0 or > 2000 || (diagnosticExitDelayMs > 0 && request.Capture.Source != CaptureSourceKind.Fixture))
            throw new ArgumentException("Retardo de cierre exclusivo de pruebas propias.");
        if (!Path.IsPathFullyQualified(native) || !File.Exists(native))
            throw new ArgumentException("Helper de captura inexistente.");
        if (!Path.IsPathFullyQualified(directory) || Directory.Exists(directory) || File.Exists(directory))
            throw new ArgumentException("Carpeta absoluta nueva requerida.");

        Directory.CreateDirectory(directory);
        using var sessionLock = new FileStream(Path.Combine(directory, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var stopEventName = @"Local\FragClips.Stop." + Guid.NewGuid().ToString("N");
        using var stopSignal = new EventWaitHandle(false, EventResetMode.ManualReset, stopEventName);
        await File.WriteAllTextAsync(Path.Combine(directory, "session-info.json"), JsonSerializer.Serialize(new ReplaySessionInfo(
            1, request.Capture.Fps, request.Capture.Audio != CaptureAudioMode.None, request.Capture.Microphone,
            Path.GetFullPath(clipOutputDirectory ?? Path.Combine(directory, "clips")), clipNamePrefix)), cancellationToken);
        var store = new ReplayStore(directory, TimeSpan.FromSeconds(request.BufferSeconds),
            request.Capture.Audio != CaptureAudioMode.None, request.Capture.Microphone);
        store.CheckBudget(request.MaximumBufferBytes);
        var encoder = await EncoderDiscovery.VerifyEncoderAsync(request.Capture.Encoder, available, ffmpeg, directory, cancellationToken);
        var adapterLuid = EncoderDiscovery.PickPreferredAdapterLuid(DxgiAdapterEnumerator.Enumerate(), encoder.Provider);

        var source = Path.Combine(directory, "source.json");
        var started = Path.Combine(directory, "session-start.json");
        var progressFile = Path.Combine(directory, "progress.csv");
        var nativeReport = Path.Combine(directory, "native-report.json");
        var captureRequest = request.Capture;
        var videoPipe = @"\\.\pipe\FragClips.Video." + Guid.NewGuid().ToString("N");
        var nativeArgs = new List<string>
        {
            "--replay", "true", "--seconds", Number(captureRequest.Seconds), "--fps", Number(captureRequest.Fps),
            "--audio", captureRequest.Audio.ToString().ToLowerInvariant(), "--microphone", captureRequest.Microphone ? "true" : "false",
            "--metadata", source, "--report", nativeReport, "--session-start", started, "--progress-file", progressFile,
            "--audio-file", Path.Combine(store.Buffer, "audio"), "--mic-file", Path.Combine(store.Buffer, "microphone"),
            "--video-pipe", videoPipe, "--pixel-format", "nv12", "--stop-event", stopEventName
        };
        if (adapterLuid != 0) nativeArgs.AddRange(["--adapter-luid", $"0x{adapterLuid:X}"]);
        if (captureRequest.Audio == CaptureAudioMode.System && captureRequest.OutputAudioDevice.Length > 0)
            nativeArgs.AddRange(["--output-device", captureRequest.OutputAudioDevice]);
        if (captureRequest.Microphone && captureRequest.MicrophoneDevice.Length > 0)
            nativeArgs.AddRange(["--microphone-device", captureRequest.MicrophoneDevice]);
        if (diagnosticExitDelayMs > 0) nativeArgs.AddRange(["--exit-delay-ms", Number(diagnosticExitDelayMs)]);
        if (captureRequest.Source == CaptureSourceKind.Fixture) nativeArgs.Add("--fixture");
        else nativeArgs.AddRange(["--window", $"0x{captureRequest.WindowHandle:X}"]);
        if (captureRequest.Source == CaptureSourceKind.Fixture)
            nativeArgs.AddRange(["--fixture-width", Number(captureRequest.FixtureWidth), "--fixture-height", Number(captureRequest.FixtureHeight)]);
        if (captureRequest.ExpectedProcessId != 0)
            nativeArgs.AddRange(["--expected-process", captureRequest.ExpectedProcessId.ToString(CultureInfo.InvariantCulture)]);

        EncoderDiscovery.BeginLiveCapture();
        using var capture = ProcessRunner.StartProcess(native, nativeArgs);
        var captureError = ProcessRunner.ReadBoundedAsync(capture.StandardError);
        var captureOutput = ProcessRunner.ReadBoundedAsync(capture.StandardOutput);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(captureRequest.Seconds + 65));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var token = linked.Token;
        using var killCapture = token.Register(() => ProcessRunner.KillProcessTree(capture));
        Process? encode = null;
        Task? encodeErrorTask = null;
        Task? encodeOutputTask = null;
        Task? worker = null;
        var results = new ConcurrentQueue<ReplayClipResult>();
        var saves = Channel.CreateBounded<SaveWork>(new BoundedChannelOptions(3)
        {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        var pending = 0;
        var nativeFrames = 0;
        var duplicatedSlots = 0;
        var lateSlots = 0;
        double currentElapsed = 0;
        var audioDegraded = false;
        var recording = new RecordingCoordinator(store, ffmpeg, captureRequest.Fps, clipOutputDirectory, clipNamePrefix,
            publicationDirectory, r => updates?.Report(new ReplayUpdate("Grabación", currentElapsed, nativeFrames, pending) { Recording = r }), control);

        try
        {
            var startup = Stopwatch.StartNew();
            while (!File.Exists(source))
            {
                token.ThrowIfCancellationRequested();
                if (capture.HasExited) throw new InvalidOperationException("No arrancó WGC: " + (await captureError).Text);
                if (startup.Elapsed > TimeSpan.FromSeconds(20))
                    throw new TimeoutException("La fuente no confirmó preparación en 20 segundos.");
                await Task.Delay(20, token);
            }
            using var metadata = await NativeMetadata.ReadAsync(source, token);
            if (!metadata.RootElement.TryGetProperty("protocolVersion", out var protocol) || protocol.GetInt32() < 5
                || metadata.RootElement.GetProperty("videoTransport").GetString() != "PrivateNamedPipe"
                || metadata.RootElement.GetProperty("pixelFormat").GetString() != "nv12")
                throw new InvalidOperationException("Helper nativo antiguo. Ejecuta Build-Native.ps1 antes de probar replay.");

            var width = metadata.RootElement.GetProperty("width").GetInt32();
            var height = metadata.RootElement.GetProperty("height").GetInt32();
            if (width < 2 || height < 2 || width > 3840 || height > 2160)
                throw new InvalidOperationException("Dimensiones fuera del ensayo.");

            var args = new List<string> { "-hide_banner", "-v", "error", "-nostdin", "-n" };
            var needsScale = request.OutputWidth != 0 && (request.OutputWidth != width || request.OutputHeight != height);
            var needsCrop = width % 2 != 0 || height % 2 != 0;
            var videoFilter = "";
            if (needsCrop) videoFilter = $"crop={width / 2 * 2}:{height / 2 * 2}";
            if (needsScale)
            {
                var scalePart = $"scale={request.OutputWidth}:{request.OutputHeight}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={request.OutputWidth}:{request.OutputHeight}:(ow-iw)/2:(oh-ih)/2,setsar=1";
                videoFilter = string.IsNullOrEmpty(videoFilter) ? scalePart : videoFilter + "," + scalePart;
            }
            if (encoder.Provider == EncoderProvider.IntelQuickSync)
                args.AddRange(["-init_hw_device", "qsv=replay:hw,child_device_type=d3d11va"]);

            // Keep NV12 end-to-end on hardware encoders to eliminate CPU NV12->YUV420P swscale conversion.
            var targetPixFmt = encoder.Provider == EncoderProvider.Software ? "yuv420p" : "nv12";
            args.AddRange([
                "-probesize", "32", "-analyzeduration", "0", "-fpsprobesize", "0",
                "-f", "rawvideo", "-pixel_format", "nv12", "-video_size", $"{width}x{height}", "-framerate", Number(captureRequest.Fps),
                "-i", videoPipe, "-an"
            ]);
            if (!string.IsNullOrEmpty(videoFilter)) args.AddRange(["-vf", videoFilter]);
            args.AddRange([
                "-c:v", encoder.EncoderName,
                "-b:v", $"{request.BitrateMbps}M", "-g", Number(captureRequest.Fps * 2), "-bf", "0",
                "-pix_fmt", targetPixFmt, "-colorspace", "bt709", "-color_range", "tv",
                "-force_key_frames", "expr:gte(t,n_forced*2)", "-f", "segment", "-segment_time", "2",
                "-segment_time_delta", (0.5 / captureRequest.Fps).ToString(CultureInfo.InvariantCulture),
                "-reset_timestamps", "1", "-segment_format", "matroska",
                "-segment_list", Path.Combine(store.Buffer, "segments.csv"), "-segment_list_type", "csv",
                store.OwnedPath("segment-%06d.mkv")
            ]);
            var encoderOptionIndex = args.IndexOf("-b:v");
            var maxRateMbps = (int)Math.Ceiling(request.BitrateMbps * 1.25);
            var bufSizeMbps = request.BitrateMbps * 2;
            if (encoder.Provider == EncoderProvider.NvidiaNvenc)
                args.InsertRange(encoderOptionIndex, ["-preset", "p5", "-tune", "hq", "-rc", "vbr", "-profile:v", "high", "-maxrate", $"{maxRateMbps}M", "-bufsize", $"{bufSizeMbps}M", "-forced-idr", "1"]);
            else if (encoder.Provider == EncoderProvider.AmdAmf)
                args.InsertRange(encoderOptionIndex, ["-quality", "quality", "-rc", "hqvbr", "-profile:v", "high", "-maxrate", $"{maxRateMbps}M", "-bufsize", $"{bufSizeMbps}M", "-forced_idr", "1"]);
            else if (encoder.Provider == EncoderProvider.IntelQuickSync)
                args.InsertRange(encoderOptionIndex, ["-preset", "slower", "-profile:v", "high", "-maxrate", $"{maxRateMbps}M", "-bufsize", $"{bufSizeMbps}M", "-forced_idr", "1"]);

            encode = ProcessRunner.StartProcess(ffmpeg, args);
            var encoderPid = encode.Id;
            var encodeError = ProcessRunner.ReadBoundedAsync(encode.StandardError);
            var encodeOutput = ProcessRunner.ReadBoundedAsync(encode.StandardOutput);
            encodeErrorTask = encodeError;
            encodeOutputTask = encodeOutput;
            using var killEncode = token.Register(() => ProcessRunner.KillProcessTree(encode));

            // Native helper writes directly to the encoder's private named pipe and verifies encoderPid.
            encode.StandardInput.Close();
            await capture.StandardInput.WriteLineAsync($"start {encoderPid}".AsMemory(), token);
            capture.StandardInput.Close();

            startup.Restart();
            while (!File.Exists(started))
            {
                if (capture.HasExited) throw new InvalidOperationException("La captura no confirmó inicio: " + (await captureError).Text);
                if (encode.HasExited) throw new InvalidOperationException("El encoder rechazó la conexión de video: " + (await encodeError).Text);
                if (startup.Elapsed > TimeSpan.FromSeconds(20))
                    throw new TimeoutException("El encoder no confirmó conexión en 20 segundos.");
                await Task.Delay(10, token);
            }

            using var start = await NativeMetadata.ReadAsync(started, token);
            var origin = ReadInt64Flexible(start.RootElement.GetProperty("originQpc100ns"));
            control?.Activate();
            var confirmedWindow = metadata.RootElement.TryGetProperty("windowHandle", out var confirmed)
                ? Convert.ToUInt64(confirmed.GetString()![2..], 16) : captureRequest.WindowHandle;
            updates?.Report(new ReplayUpdate("Capturando", 0, 0, 0) { SourceWindowHandle = confirmedWindow });

            var writer = new ReplayClipWriter(store, ffmpeg, captureRequest.Fps,
                captureRequest.Source == CaptureSourceKind.Fixture,
                () => Volatile.Read(ref nativeFrames), () => !capture.HasExited, verifyFullDecode,
                clipOutputDirectory, clipNamePrefix, publicationDirectory);
            worker = Task.Run(async () =>
            {
                await foreach (var work in saves.Reader.ReadAllAsync(token))
                {
                    try
                    {
                        var clip = await writer.SaveAsync(work, token);
                        results.Enqueue(clip);
                        var afterPending = Math.Max(0, Volatile.Read(ref pending) - 1);
                        updates?.Report(new ReplayUpdate("Guardado procesado", Volatile.Read(ref currentElapsed),
                            Volatile.Read(ref nativeFrames), afterPending, clip));
                    }
                    finally
                    {
                        Interlocked.Decrement(ref pending);
                        if (work.IsLive) control?.Complete();
                    }
                }
            }, CancellationToken.None);

            var scheduled = request.Saves.OrderBy(s => s.AtSeconds).ToArray();
            var next = 0;
            var lastUpdate = -1.0;
            var liveRequests = 0;
            var progressLines = new AppendingLines();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (control?.IsStopRequested == true) stopSignal.Set();
                store.Ingest();
                foreach (var last in progressLines.Read(progressFile))
                {
                    var fields = last.Split(',');
                    Volatile.Write(ref nativeFrames, int.Parse(fields[0], CultureInfo.InvariantCulture));
                    if (fields.Length >= 4)
                    {
                        duplicatedSlots = int.Parse(fields[2], CultureInfo.InvariantCulture);
                        lateSlots = int.Parse(fields[3], CultureInfo.InvariantCulture);
                    }
                    if (fields.Length >= 6) audioDegraded = fields[4] == "0" || fields[5] == "0";
                }
                var elapsed = Math.Max(0, (Clock100ns() - origin) / (double)TimeSpan.TicksPerSecond);
                Volatile.Write(ref currentElapsed, elapsed);
                await recording.TickAsync(elapsed, false, token);

                var dueSaves = new List<(ScheduledReplaySave Save, bool IsLive)>();
                while (next < scheduled.Length && elapsed >= scheduled[next].AtSeconds)
                    dueSaves.Add((scheduled[next++], false));
                while (control is not null && control.TryRead(out var requestedDuration))
                {
                    if (++liveRequests > control.MaximumRequests)
                    {
                        // Reject gracefully instead of killing an active replay session.
                        var limitResult = new ReplayClipResult(Guid.NewGuid(), "RejectedSessionLimit", null, null,
                            requestedDuration, elapsed, null, null, false, Volatile.Read(ref nativeFrames),
                            Volatile.Read(ref nativeFrames), !capture.HasExited,
                            "Límite de guardados por sesión alcanzado; reinicia la captura para continuar guardando.");
                        results.Enqueue(limitResult);
                        updates?.Report(new ReplayUpdate("Guardado rechazado", elapsed, Volatile.Read(ref nativeFrames),
                            Volatile.Read(ref pending), limitResult));
                        control.Complete();
                        continue;
                    }
                    dueSaves.Add((new ScheduledReplaySave(elapsed, requestedDuration), true));
                }

                foreach (var entry in dueSaves)
                {
                    var save = entry.Save;
                    var endFrame = Math.Min(captureRequest.Seconds * captureRequest.Fps, (int)Math.Floor(elapsed * captureRequest.Fps));
                    if (endFrame == 0) { if (entry.IsLive) control?.Complete(); continue; }
                    var end = TimeSpan.FromTicks((long)endFrame * TimeSpan.TicksPerSecond / captureRequest.Fps);
                    var reservation = store.Ring.Reserve(end, TimeSpan.FromSeconds(save.DurationSeconds));
                    var accepted = false;
                    var framesNow = Volatile.Read(ref nativeFrames);
                    try
                    {
                        await store.WriteOperationAsync(reservation.Id, new { state = "Requested", reservation }, token);
                        if (Interlocked.Increment(ref pending) > 4 || !saves.Writer.TryWrite(new SaveWork(reservation, framesNow, entry.IsLive)))
                        {
                            Interlocked.Decrement(ref pending);
                            var rejected = new ReplayClipResult(reservation.Id, "RejectedQueueFull", null, null, save.DurationSeconds,
                                end.TotalSeconds, null, null, reservation.LimitedHistory, framesNow, framesNow, !capture.HasExited,
                                "Cola de guardados llena; la captura continúa.");
                            results.Enqueue(rejected);
                            updates?.Report(new ReplayUpdate("Guardado rechazado", elapsed, framesNow, Math.Max(0, Volatile.Read(ref pending)), rejected));
                            await store.WriteOperationAsync(reservation.Id, new { state = "RejectedQueueFull", result = rejected }, token);
                        }
                        else
                        {
                            accepted = true;
                            Console.Error.WriteLine($"Replay: solicitado {save.DurationSeconds:0.##} s a t={end.TotalSeconds:0.###}; captura activa={!capture.HasExited}.");
                        }
                    }
                    finally
                    {
                        if (!accepted)
                        {
                            store.Ring.Release(reservation.Id);
                            if (entry.IsLive) control?.Complete();
                        }
                    }
                }

                store.EvictExpired();
                store.CheckBudgetLive(request.MaximumBufferBytes);
                if (elapsed - lastUpdate >= 0.5)
                {
                    updates?.Report(new ReplayUpdate("Capturando", elapsed, Volatile.Read(ref nativeFrames),
                        Volatile.Read(ref pending), null, duplicatedSlots, lateSlots) { AudioDegraded = audioDegraded });
                    lastUpdate = elapsed;
                }
                if (capture.HasExited && encode.HasExited) break;
                if (encode.HasExited && !capture.HasExited)
                {
                    if (encode.ExitCode != 0)
                        throw new InvalidOperationException("El encoder terminó antes que la captura: " + (await encodeError).Text);
                    // The writer closes its pipe before WinRT/window teardown finishes.
                    try { await capture.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(3), token); }
                    catch (TimeoutException) { throw new InvalidOperationException("El productor no terminó después del cierre del encoder."); }
                    break;
                }
                await Task.Delay(25, token);
            }

            await encodeOutput;
            if (capture.ExitCode != 0 || encode.ExitCode != 0)
                throw new InvalidOperationException("Falló la sesión: " + (await captureError).Text + (await encodeError).Text);

            store.Ingest();
            store.ProducerCompleted = true;
            await recording.TickAsync(Volatile.Read(ref nativeFrames) / (double)captureRequest.Fps, true, token);
            saves.Writer.TryComplete();
            await worker;
            store.EvictExpired();
            store.CheckBudget(request.MaximumBufferBytes);

            using var nativeJson = await NativeMetadata.ReadAsync(nativeReport, token);
            var state = store.Ring.State;
            var report = JsonSerializer.Serialize(new
            {
                schemaVersion = 1, createdAtUtc = DateTimeOffset.UtcNow, request, encoder, source = metadata.RootElement,
                captureProcessId = capture.Id, encoderProcessId = encoderPid, native = nativeJson.RootElement,
                clips = results.ToArray(), retainedSegments = state.Segments, pendingReservations = state.Reservations,
                evictedSegments = store.EvictedSegments, maximumBufferBytesObserved = store.MaximumBytesObserved,
                nativeArguments = nativeArgs, encodeArguments = args,
                limitation = "WGC/readback CPU con NV12 extremo a extremo; duraciones prolongadas experimentales. Clips rápidos alineados a GOP de 2 s."
            }, JsonOptions);
            await File.WriteAllTextAsync(Path.Combine(directory, "replay-report.json"), report, token);
            if (!recording.HasUnfinished && results.All(c => c.Status is "Published" or "RejectedQueueFull" or "RejectedSessionLimit"))
                await File.WriteAllTextAsync(Path.Combine(directory, "completed.json"), "{}", token);
            return report;
        }
        catch (Exception error)
        {
            Exception failure = cancellationToken.IsCancellationRequested
                ? new OperationCanceledException("Replay cancelado.", error, cancellationToken)
                : limit.IsCancellationRequested
                    ? new TimeoutException("Timeout del ensayo de replay.", error)
                    : error;
            try
            {
                await File.WriteAllTextAsync(Path.Combine(directory, "replay-failure.json"), JsonSerializer.Serialize(new
                {
                    status = "Failed", error = failure.Message, completedClips = results.ToArray(), retained = store.Ring.State.Segments
                }, JsonOptions), CancellationToken.None);
            }
            catch (IOException) { Console.Error.WriteLine("No se pudo persistir replay-failure.json."); }
            if (!ReferenceEquals(failure, error)) throw failure;
            throw;
        }
        finally
        {
            EncoderDiscovery.EndLiveCapture();
            control?.Deactivate();
            linked.Cancel();
            await recording.DrainAsync();
            saves.Writer.TryComplete();
            ProcessRunner.KillProcessTree(capture);
            ProcessRunner.KillProcessTree(encode);
            if (worker is not null) { try { await worker; } catch (Exception) { } }
            while (saves.Reader.TryRead(out var abandoned))
            {
                store.Ring.Release(abandoned.Reservation.Id);
                if (abandoned.IsLive) control?.Complete();
            }
            while (control is not null && control.TryRead(out _)) control.Complete();
            await capture.WaitForExitAsync(CancellationToken.None);
            await ProcessRunner.DrainQuietlyAsync(captureError);
            await ProcessRunner.DrainQuietlyAsync(captureOutput);
            if (encode is not null)
            {
                await encode.WaitForExitAsync(CancellationToken.None);
                await ProcessRunner.DrainQuietlyAsync(encodeErrorTask);
                await ProcessRunner.DrainQuietlyAsync(encodeOutputTask);
                encode.Dispose();
            }
        }
    }
}
