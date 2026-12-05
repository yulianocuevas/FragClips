using System.Runtime.InteropServices;
using FragClips.Core.Encoding;

namespace FragClips.EngineHost.Windows;

internal sealed record HardwareCaptureProfile(
    int MaxDisplayHz,
    int LogicalCores,
    int TotalRamGb,
    bool HasHardwareGpu,
    string PrimaryGpuName,
    bool Supports120Fps,
    string Summary);

/// <summary>
/// Passive hardware capability probe (display refresh rate, DXGI GPU, CPU threads, RAM)
/// used to unlock high-framerate capture (120 FPS) only on PCs capable of sustaining it.
/// </summary>
internal static class SystemHardwareProbe
{
    private const int EnumCurrentSettings = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDeviceW
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevModeW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DisplayDeviceW lpDisplayDevice, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DevModeW lpDevMode);

    public static HardwareCaptureProfile Probe()
    {
        var maxHz = QueryMaxDisplayRefreshHz();
        var cores = Environment.ProcessorCount;
        var ramGb = (int)Math.Round(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024.0 * 1024.0));

        var adapters = Array.Empty<GraphicsAdapter>();
        try { adapters = DxgiAdapterEnumerator.Enumerate().ToArray(); } catch { }
        var gpu = adapters.FirstOrDefault(a => !a.IsSoftware && a.Vendor is GpuVendor.Nvidia or GpuVendor.Amd or GpuVendor.Intel);
        var hasHwGpu = gpu is not null;
        var gpuName = gpu?.Name ?? "GPU básica / software";

        // Require hardware GPU + 120Hz+ monitor + >= 8 CPU threads + >= 15 GB RAM for 120 FPS capture.
        var supports120 = hasHwGpu && maxHz >= 120 && cores >= 8 && ramGb >= 15;
        var summary = supports120
            ? $"PC apto para 120 FPS · Monitor {maxHz} Hz · {gpuName} · {cores} hilos · {ramGb} GB RAM (1080p120 recomendado)"
            : $"60 FPS recomendado · Monitor {maxHz} Hz · {gpuName} · {cores} hilos · {ramGb} GB RAM (120 FPS requiere monitor ≥120 Hz, GPU HW, ≥8 hilos y ≥16 GB RAM)";

        return new HardwareCaptureProfile(maxHz, cores, ramGb, hasHwGpu, gpuName, supports120, summary);
    }

    private static int QueryMaxDisplayRefreshHz()
    {
        var maxHz = 60;
        try
        {
            for (uint i = 0; i < 16; i++)
            {
                var device = new DisplayDeviceW { cb = (uint)Marshal.SizeOf<DisplayDeviceW>() };
                if (!EnumDisplayDevicesW(null, i, ref device, 0)) break;
                if ((device.StateFlags & 0x1) == 0) continue; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
                var mode = new DevModeW { dmSize = (ushort)Marshal.SizeOf<DevModeW>() };
                if (EnumDisplaySettingsW(device.DeviceName, EnumCurrentSettings, ref mode)
                    && mode.dmDisplayFrequency is >= 30 and <= 1000)
                {
                    if ((int)mode.dmDisplayFrequency > maxHz) maxHz = (int)mode.dmDisplayFrequency;
                }
            }
        }
        catch { }
        return maxHz;
    }
}
