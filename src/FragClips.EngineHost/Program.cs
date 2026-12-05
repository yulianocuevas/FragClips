using System.Text.Json;
using System.Text.Json.Serialization;
using FragClips.Core.Encoding;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Windows;
using FragClips.EngineHost.Capture;
using FragClips.EngineHost.Replay;
using FragClips.Core.Replay;
using System.Globalization;

var jsonOptions = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
if (args.Length == 0 || args[0] is "--help" or "help")
{
    Console.WriteLine("FragClips — diagnóstico y ensayo de captura de fuente explícita");
    Console.WriteLine("  adapters");
    Console.WriteLine("  windows (lista ventanas visibles; no inicia captura)");
    Console.WriteLine("  probe --ffmpeg <ruta absoluta a ffmpeg.exe>");
    Console.WriteLine("  smoke-test --ffmpeg <ruta absoluta> --output <carpeta de evidencia nueva>");
    Console.WriteLine("  capture-test --native <helper> --ffmpeg <ruta> --output <carpeta nueva> --source fixture|HWND --audio none|process|system --microphone none|default --encoder auto|nvenc|amf|qsv|cpu --seconds 1..30 --fps 15|30|60");
    Console.WriteLine("  replay-test <opciones de captura> --seconds 6..86400 (prolongado experimental) --buffer-seconds 2..60 --max-buffer-mib 4..1024 --save-at instante:duracion,instante:duracion");
    return 0;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
try
{
    if (args[0] is not ("adapters" or "windows" or "probe" or "smoke-test" or "capture-test" or "replay-test"))
        throw new ArgumentException("Comando desconocido. Usa --help.");
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (var i = 1; i < args.Length; i += 2)
    {
        var validOption = args[0] is "capture-test" or "replay-test"
            ? args[i] is "--ffmpeg" or "--output" or "--native" or "--source" or "--audio" or "--microphone" or "--encoder" or "--seconds" or "--fps"
            : args[i] is "--ffmpeg" or "--output";
        if (args[0] == "replay-test" && args[i] is "--buffer-seconds" or "--max-buffer-mib" or "--save-at" or "--output-width" or "--output-height" or "--bitrate-mbps" or "--fixture-width" or "--fixture-height") validOption = true;
        if (i + 1 >= args.Length || !validOption || !options.TryAdd(args[i], args[i + 1]))
            throw new ArgumentException("Argumentos inválidos, incompletos o duplicados.");
    }
    if (args[0] is "adapters" or "windows" && options.Count > 0)
        throw new ArgumentException("adapters/windows no reciben opciones.");
    if (args[0] == "windows")
    {
        Console.WriteLine(JsonSerializer.Serialize(WindowCatalog.Enumerate(), jsonOptions));
        return 0;
    }
    if (args[0] == "probe" && options.ContainsKey("--output"))
        throw new ArgumentException("--output solo se usa con smoke-test.");
    var adapters = DxgiAdapterEnumerator.Enumerate();
    if (args[0] == "adapters")
    {
        Console.WriteLine(JsonSerializer.Serialize(adapters, jsonOptions));
        return 0;
    }
    if (!options.TryGetValue("--ffmpeg", out var ffmpeg) || !Path.IsPathFullyQualified(ffmpeg) || !File.Exists(ffmpeg))
        throw new ArgumentException("Indica --ffmpeg con una ruta absoluta existente; no se busca un binario oculto en PATH.");
    if (!File.Exists(Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe")))
        throw new FileNotFoundException("Falta ffprobe.exe junto a ffmpeg.exe.");
    var encoders = await EncoderProbe.ListEncodersAsync(ffmpeg, cancellation.Token);
    var available = EncodingCapabilities.Discover(adapters, encoders);
    if (args[0] is "capture-test" or "replay-test")
    {
        var request = CaptureSession.ParseRequest(options, replay: args[0] == "replay-test");
        if (!options.TryGetValue("--native", out var native) || !options.TryGetValue("--output", out var output))
            throw new ArgumentException("capture-test requiere --native y --output.");
        if (args[0] == "replay-test")
        {
            string Required(string key) => options.TryGetValue(key, out var value) ? value : throw new ArgumentException("Falta " + key);
            var scheduled = Required("--save-at").Split(',').Select(text =>
            {
                var pair = text.Split(':');
                if (pair.Length != 2) throw new ArgumentException("Usa instante:duracion por solicitud.");
                return new ScheduledReplaySave(double.Parse(pair[0], CultureInfo.InvariantCulture), double.Parse(pair[1], CultureInfo.InvariantCulture));
            }).ToArray();
            var replayRequest = new ReplayRequest(request, int.Parse(Required("--buffer-seconds"), CultureInfo.InvariantCulture),
                checked(long.Parse(Required("--max-buffer-mib"), CultureInfo.InvariantCulture) * 1024 * 1024), scheduled,
                options.TryGetValue("--output-width",out var ow)?int.Parse(ow,CultureInfo.InvariantCulture):0,
                options.TryGetValue("--output-height",out var oh)?int.Parse(oh,CultureInfo.InvariantCulture):0,
                options.TryGetValue("--bitrate-mbps",out var bitrate)?int.Parse(bitrate,CultureInfo.InvariantCulture):12);
            var replayReport = await ReplaySession.RunAsync(replayRequest, native, ffmpeg, output, available, cancellation.Token);
            Console.WriteLine(replayReport);
            using var replayJson = JsonDocument.Parse(replayReport);
            return replayJson.RootElement.GetProperty("clips").EnumerateArray().Any(c => c.GetProperty("Status").GetString() != "Published") ? 2 : 0;
        }
        Console.WriteLine(await CaptureSession.RunAsync(request, native, ffmpeg, output, available, cancellation.Token));
        return 0;
    }
    var version = await ProcessRunner.RunAsync(ffmpeg, ["-version"], TimeSpan.FromSeconds(20), cancellation.Token);
    if (version.ExitCode != 0 || version.TimedOut) throw new InvalidOperationException("No se pudo leer la versión de FFmpeg.");
    if (args[0] == "probe")
    {
        Console.WriteLine(JsonSerializer.Serialize(new { adapters, available, ffmpegVersion = version.Output.Split('\n')[0].Trim() }, jsonOptions));
        return 0;
    }
    if (!options.TryGetValue("--output", out var directory) || !Path.IsPathFullyQualified(directory))
        throw new ArgumentException("smoke-test requiere --output con una carpeta absoluta nueva.");
    if (Directory.Exists(directory) || File.Exists(directory))
        throw new ArgumentException("El destino de evidencia ya existe. Usa una carpeta nueva para no sobrescribir resultados.");
    Directory.CreateDirectory(directory);
    var evidence = new List<ProbeEvidence>();
    foreach (var item in available)
    {
        Console.Error.WriteLine($"Probando {item.Candidate.EncoderName}: {item.Status}");
        evidence.Add(await EncoderProbe.TestAsync(item, ffmpeg, directory, cancellation.Token));
    }
    var report = new
    {
        schemaVersion = 1, createdAtUtc = DateTimeOffset.UtcNow,
        scope = "Sintético 1920x1080, 60 FPS, H.264, 120 frames, sin audio; no prueba captura ni tiempo real.",
        osVersion = Environment.OSVersion.VersionString, framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        ffmpegVersion = version.Output.Split('\n')[0].Trim(), adapters, evidence,
        verifiedHardware = EncodingCapabilities.SelectVerified(evidence.Select(e => e.Availability), allowSoftware: false),
        verifiedIncludingSoftware = EncodingCapabilities.SelectVerified(evidence.Select(e => e.Availability), allowSoftware: true)
    };
    var serialized = JsonSerializer.Serialize(report, jsonOptions);
    await File.WriteAllTextAsync(Path.Combine(directory, "report.json"), serialized, cancellation.Token);
    Console.WriteLine(serialized);
    // NotPresent is not a failure: other vendors may not exist on this particular machine.
    return evidence.Any(e => e.Availability.Status == ProbeStatus.Failed)
        || !evidence.Any(e => e.Availability.Status == ProbeStatus.Passed) ? 2 : 0;
}
catch (OperationCanceledException) { Console.Error.WriteLine("Operación cancelada."); return 130; }
catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
