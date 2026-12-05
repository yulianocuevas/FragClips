using System.Globalization;
using System.Text.RegularExpressions;
using FragClips.EngineHost.Media;

namespace FragClips.EngineHost.Capture;

internal sealed record FixtureAnalysis(
    IReadOnlyList<double> VisualPulseSeconds, IReadOnlyList<double> AudioPulseSeconds,
    IReadOnlyList<double> AudioMinusVideoMs, double? MaximumAbsoluteOffsetMs, bool? Within50Ms,
    string Scope);

internal static class FixtureAnalyzer
{
    public static async Task<FixtureAnalysis> AnalyzeAsync(string ffmpeg, string media, string directory, bool audio, CancellationToken token)
    {
        var luma = await ProcessRunner.RunAsync(ffmpeg,
            ["-v", "error", "-nostdin", "-i", media, "-t", "5", "-an", "-vf",
             "signalstats,metadata=print:key=lavfi.signalstats.YAVG:file=-", "-f", "null", "NUL"],
            TimeSpan.FromSeconds(30), token);
        if (luma.ExitCode != 0 || luma.TimedOut || luma.OutputTruncated)
            throw new InvalidOperationException("No se pudo comprobar la imagen capturada: " + luma.Error);
        var visual = new List<double>();
        var pts = 0.0;
        var bright = false;
        foreach (var line in luma.Output.Split('\n'))
        {
            var timestamp = Regex.Match(line, @"pts_time:([\d.]+)");
            if (timestamp.Success) pts = double.Parse(timestamp.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!line.StartsWith("lavfi.signalstats.YAVG=", StringComparison.Ordinal)) continue;
            var value = double.Parse(line.Split('=')[1], CultureInfo.InvariantCulture);
            var currentBright = value > 150;
            if (currentBright && !bright) visual.Add(pts);
            bright = currentBright;
        }
        if (visual.Count == 0) throw new InvalidOperationException("La ventana de prueba no contiene los pulsos visuales esperados; no se acepta captura negra/estática.");
        var audible = new List<double>();
        if (audio)
        {
            var pcmPath = Path.Combine(directory, "analysis-audio.pcm");
            var pcm = await ProcessRunner.RunAsync(ffmpeg,
                ["-v", "error", "-nostdin", "-n", "-i", media, "-t", "5", "-map", "0:a:0",
                 "-f", "s16le", "-ac", "2", "-ar", "48000", pcmPath], TimeSpan.FromSeconds(30), token);
            if (pcm.ExitCode != 0 || pcm.TimedOut) throw new InvalidOperationException("No se pudo analizar el audio de prueba: " + pcm.Error);
            var bytes = await File.ReadAllBytesAsync(pcmPath, token);
            var lastPulseFrame = -48000;
            for (var frame = 0; frame < bytes.Length / 4; frame++)
            {
                if (Math.Abs((int)System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(frame * 4, 2))) > 32
                    && frame - lastPulseFrame > 12000)
                {
                    audible.Add(frame / 48000.0);
                    lastPulseFrame = frame;
                }
            }
            if (audible.Count == 0) throw new InvalidOperationException("No se capturaron los pulsos de audio del proceso de prueba.");
        }
        var offsets = visual.Select(v => audible.Where(a => Math.Abs(a - v) < 0.25)
            .OrderBy(a => Math.Abs(a - v)).Select(a => (double?)((a - v) * 1000)).FirstOrDefault())
            .Where(value => value.HasValue).Select(value => value!.Value).ToArray();
        double? maximum = offsets.Length > 0 ? offsets.Max(Math.Abs) : null;
        return new FixtureAnalysis(visual, audible, offsets, maximum,
            audio ? offsets.Length == visual.Count && maximum <= 50 : null,
            "Pulsos de los primeros 5 s como máximo; incluye latencia de generación/salida y cuantización de video. No acredita deriva a 2 h.");
    }
}
