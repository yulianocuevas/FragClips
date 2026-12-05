using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using FragClips.Core.Encoding;
using FragClips.EngineHost.Windows;

namespace FragClips.EngineHost.Media;

/// <summary>
/// Unified encoder discovery, cached verification and lightweight capture/export arbitration.
/// </summary>
internal static class EncoderDiscovery
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly ConcurrentDictionary<string, EncoderCandidate> VerifiedCache = new(StringComparer.Ordinal);
    private static int activeCaptures;

    public static bool IsLiveCaptureActive => Volatile.Read(ref activeCaptures) > 0;
    public static void BeginLiveCapture() => Interlocked.Increment(ref activeCaptures);
    public static void EndLiveCapture() => Interlocked.Decrement(ref activeCaptures);

    public static async Task<(IReadOnlyList<GraphicsAdapter> Adapters, IReadOnlyList<EncoderAvailability> Available)> DiscoverAsync(
        string ffmpeg, CancellationToken token)
    {
        var adapters = DxgiAdapterEnumerator.Enumerate();
        var compiled = await EncoderProbe.ListEncodersAsync(ffmpeg, token);
        return (adapters, EncodingCapabilities.Discover(adapters, compiled));
    }

    public static ulong PickPreferredAdapterLuid(IReadOnlyList<GraphicsAdapter> adapters, EncoderProvider provider)
    {
        var targetVendor = provider switch
        {
            EncoderProvider.NvidiaNvenc => GpuVendor.Nvidia,
            EncoderProvider.AmdAmf => GpuVendor.Amd,
            EncoderProvider.IntelQuickSync => GpuVendor.Intel,
            _ => GpuVendor.Unknown
        };
        if (targetVendor == GpuVendor.Unknown) return 0;
        return adapters
            .Where(a => !a.IsSoftware && a.Vendor == targetVendor && a.AdapterLuid != 0)
            .OrderByDescending(a => a.DedicatedVideoMemoryBytes)
            .Select(a => a.AdapterLuid)
            .FirstOrDefault();
    }

    public static async Task<EncoderCandidate> VerifyEncoderAsync(
        string requested, IReadOnlyList<EncoderAvailability> available,
        string ffmpeg, string directory, CancellationToken token, bool useCache = true)
    {
        var cacheKey = BuildCacheKey(requested, available, ffmpeg);
        if (useCache && VerifiedCache.TryGetValue(cacheKey, out var cached))
            return cached;

        var encoderName = requested switch
        {
            "nvenc" => "h264_nvenc",
            "amf" => "h264_amf",
            "qsv" => "h264_qsv",
            "cpu" => "libopenh264",
            _ => null
        };
        var candidates = available
            .Where(a => encoderName is not null ? a.Candidate.EncoderName == encoderName : a.Candidate.IsHardware)
            .ToArray();
        var checkDirectory = Path.Combine(directory, "encoder-check");
        Directory.CreateDirectory(checkDirectory);
        var results = new List<ProbeEvidence>();
        try
        {
            foreach (var candidate in candidates)
            {
                var result = await EncoderProbe.TestAsync(candidate, ffmpeg, checkDirectory, token);
                results.Add(result);
                if (result.File is not null && File.Exists(result.File))
                {
                    try { File.Delete(result.File); } catch (IOException) { }
                }
                if (result.Availability.Status == ProbeStatus.Passed)
                {
                    await File.WriteAllTextAsync(Path.Combine(checkDirectory, "results.json"),
                        JsonSerializer.Serialize(results, JsonOptions), token);
                    VerifiedCache[cacheKey] = result.Availability.Candidate;
                    return result.Availability.Candidate;
                }
            }
            await File.WriteAllTextAsync(Path.Combine(checkDirectory, "results.json"),
                JsonSerializer.Serialize(results, JsonOptions), token);
            throw new InvalidOperationException(
                "No se verificó el encoder solicitado. CPU solo se usa con --encoder cpu explícito; no hay fallback oculto.");
        }
        finally
        {
            // Clean up any leftover synthetic MP4s in encoder-check to avoid disk bloat.
            foreach (var mp4 in Directory.EnumerateFiles(checkDirectory, "*.mp4"))
            {
                try { File.Delete(mp4); } catch (IOException) { }
            }
        }
    }

    public static void InvalidateCache() => VerifiedCache.Clear();

    private static string BuildCacheKey(string requested, IReadOnlyList<EncoderAvailability> available, string ffmpeg)
    {
        var full = Path.GetFullPath(ffmpeg);
        var info = File.Exists(full) ? new FileInfo(full) : null;
        var availSig = string.Join('|', available.Select(a => $"{a.Candidate.EncoderName}:{(int)a.Status}"));
        return $"{requested}|{full}|{info?.Length ?? 0}|{info?.LastWriteTimeUtc.Ticks ?? 0}|{availSig}";
    }
}
