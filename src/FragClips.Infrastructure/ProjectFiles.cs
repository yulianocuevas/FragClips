using System.Text.Json;
using FragClips.Core.Capture;
using FragClips.Core.Editing;
using FragClips.Core.Input;

namespace FragClips.Infrastructure;

public static class ProjectFiles
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static void Save(string path, EditProject project)
    {
        project.Validate();
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(project, Indented));
    }

    public static EditProject Load(string path)
    {
        if (new FileInfo(path).Length > 2 * 1024 * 1024)
            throw new InvalidDataException("Proyecto mayor de 2 MiB.");
        var p = JsonSerializer.Deserialize<EditProject>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Proyecto vacío.");
        p.Validate();
        return p;
    }
}

public sealed record AppSettings(
    int Version, string Destination, string Encoder, string Audio, int Fps,
    int BufferSeconds, int ClipSeconds, string CaptureFormat = "0x0", int BitrateMbps = 50,
    bool SoundFeedback = true, bool MinimizeToTray = true, bool IncludeMicrophone = false,
    string UpdateRepository = "yulianocuevas/FragClips", bool AutoCheckUpdates = true,
    Shortcut? RecordingShortcut = null, bool ShowCaptureOverlay = false,
    string OutputAudioDevice = "", string MicrophoneDevice = "", string CaptureStorageDirectory = "");

public static class SettingsFiles
{
    public static AppSettings? Load(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Configuración demasiado grande.");
        var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
        if (s is null) throw new InvalidDataException("Configuración vacía.");
        Validate(s);
        return s;
    }

    private static void Validate(AppSettings s)
    {
        s.RecordingShortcut?.Validate();
        if (s.CaptureStorageDirectory is null || (s.CaptureStorageDirectory.Length > 0 &&
            (!Path.IsPathFullyQualified(s.CaptureStorageDirectory) || s.CaptureStorageDirectory.Length > 2048 ||
             s.CaptureStorageDirectory.Any(char.IsControl) || s.CaptureStorageDirectory.StartsWith(@"\\", StringComparison.Ordinal) ||
             s.CaptureStorageDirectory.StartsWith("//", StringComparison.Ordinal))))
            throw new InvalidDataException("Carpeta de trabajo inválida.");
        if (s.OutputAudioDevice is null || s.MicrophoneDevice is null || s.OutputAudioDevice.Length > 1024 || s.MicrophoneDevice.Length > 1024 ||
            s.OutputAudioDevice.Any(char.IsControl) || s.MicrophoneDevice.Any(char.IsControl))
            throw new InvalidDataException("Dispositivo de audio inválido.");
        if (s.Version != 1
            || !Path.IsPathFullyQualified(s.Destination)
            || !CaptureProfiles.IsValidFps(s.Fps)
            || !CaptureProfiles.IsValidBufferSeconds(s.BufferSeconds)
            || !CaptureProfiles.IsValidClipSeconds(s.ClipSeconds)
            || !CaptureProfiles.IsValidEncoder(s.Encoder)
            || !CaptureProfiles.IsValidAudio(s.Audio)
            || !CaptureProfiles.IsValidFormat(s.CaptureFormat)
            || !CaptureProfiles.IsValidBitrate(s.BitrateMbps))
            throw new InvalidDataException("Configuración inválida.");
    }

    public static void Save(string path, AppSettings settings)
    {
        Validate(settings);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(settings));
    }
}
