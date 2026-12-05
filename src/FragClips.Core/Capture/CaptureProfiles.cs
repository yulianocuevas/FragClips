namespace FragClips.Core.Capture;

/// <summary>Single source of truth for supported capture and replay profile options.</summary>
public static class CaptureProfiles
{
    public static IReadOnlyList<string> Encoders { get; } = ["auto", "nvenc", "amf", "qsv", "cpu"];
    public static IReadOnlyList<string> AudioModes { get; } = ["none", "process", "system"];
    public static IReadOnlyList<int> FpsOptions { get; } = [30, 60, 120];
    public static IReadOnlyList<string> CaptureFormats { get; } = ["0x0", "1920x1080", "2560x1440", "3840x2160"];
    public static IReadOnlyList<int> BitrateOptions { get; } = [8, 12, 20, 35, 50, 65, 80];
    public static IReadOnlyList<int> BufferSecondsOptions { get; } = [15, 30, 60, 180, 300, 600];
    public static IReadOnlyList<int> ClipSecondsOptions { get; } = [5, 10, 15, 30, 60, 120, 180, 300, 600];

    public static bool IsValidEncoder(string value) => Encoders.Contains(value);
    public static bool IsValidAudio(string value) => AudioModes.Contains(value);
    public static bool IsValidFps(int value) => FpsOptions.Contains(value);
    public static bool IsValidFormat(string value) => CaptureFormats.Contains(value);
    public static bool IsValidBitrate(int value) => BitrateOptions.Contains(value);
    public static bool IsValidBufferSeconds(int value) => BufferSecondsOptions.Contains(value);
    public static bool IsValidClipSeconds(int value) => ClipSecondsOptions.Contains(value);
}
