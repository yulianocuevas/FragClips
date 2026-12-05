namespace FragClips.Core.Encoding;

public enum GpuVendor { Unknown, Nvidia, Amd, Intel, Microsoft }
public enum EncoderProvider { NvidiaNvenc, AmdAmf, IntelQuickSync, Software }
public enum ProbeStatus { NotPresent, NotCompiled, NotTested, Passed, Failed }

public sealed record GraphicsAdapter(
    int Index, string Name, uint VendorId, uint DeviceId,
    ulong DedicatedVideoMemoryBytes, bool IsSoftware, ulong AdapterLuid = 0)
{
    public GpuVendor Vendor => VendorId switch
    {
        0x10DE => GpuVendor.Nvidia,
        0x1002 or 0x1022 => GpuVendor.Amd,
        0x8086 => GpuVendor.Intel,
        0x1414 => GpuVendor.Microsoft,
        _ => GpuVendor.Unknown
    };
}

public sealed record EncoderCandidate(
    EncoderProvider Provider, string EncoderName, string Codec, bool IsHardware);

public sealed record EncoderAvailability(
    EncoderCandidate Candidate, ProbeStatus Status, string Detail);

/// <summary>Provider discovery is a hint. Only an actual encode can verify a configuration.</summary>
public static class EncodingCapabilities
{
    public static IReadOnlyList<EncoderCandidate> Candidates { get; } = Array.AsReadOnly(new[]
    {
        new EncoderCandidate(EncoderProvider.NvidiaNvenc, "h264_nvenc", "h264", true),
        new EncoderCandidate(EncoderProvider.AmdAmf, "h264_amf", "h264", true),
        new EncoderCandidate(EncoderProvider.IntelQuickSync, "h264_qsv", "h264", true),
        new EncoderCandidate(EncoderProvider.Software, "libopenh264", "h264", false)
    });

    public static IReadOnlyList<EncoderAvailability> Discover(
        IEnumerable<GraphicsAdapter> adapters, IReadOnlySet<string> compiledEncoders)
    {
        var hardwareVendors = adapters.Where(a => !a.IsSoftware).Select(a => a.Vendor).ToHashSet();
        return Candidates.Select(candidate =>
        {
            var present = candidate.Provider switch
            {
                EncoderProvider.NvidiaNvenc => hardwareVendors.Contains(GpuVendor.Nvidia),
                EncoderProvider.AmdAmf => hardwareVendors.Contains(GpuVendor.Amd),
                EncoderProvider.IntelQuickSync => hardwareVendors.Contains(GpuVendor.Intel),
                EncoderProvider.Software => true,
                _ => false
            };
            if (!present)
                return new EncoderAvailability(candidate, ProbeStatus.NotPresent,
                    "No se detectó un adaptador de este fabricante. No se ha probado el backend.");
            if (!compiledEncoders.Contains(candidate.EncoderName))
                return new EncoderAvailability(candidate, ProbeStatus.NotCompiled,
                    "El binario multimedia no incluye este encoder.");
            return new EncoderAvailability(candidate, ProbeStatus.NotTested,
                "Encoder y fabricante disponibles; falta abrir una sesión real. La selección de GPU es automática en este ensayo.");
        }).ToArray();
    }

    public static EncoderCandidate? SelectVerified(
        IEnumerable<EncoderAvailability> results, bool allowSoftware)
    {
        // Discovery or a failed encode must never silently count as hardware support.
        return results.Where(r => r.Status == ProbeStatus.Passed)
            .Where(r => allowSoftware || r.Candidate.IsHardware)
            .OrderByDescending(r => r.Candidate.IsHardware)
            .Select(r => r.Candidate).FirstOrDefault();
    }
}
