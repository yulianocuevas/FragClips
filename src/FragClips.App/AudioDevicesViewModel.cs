using System.Collections.ObjectModel;
using FragClips.EngineHost.Windows;

namespace FragClips.App;

internal sealed partial class MainViewModel
{
    private static AudioDeviceChoice DefaultAudioDevice => new("", "Predeterminado al iniciar (fijo durante la sesión)");
    public ObservableCollection<AudioDeviceChoice> OutputAudioDevices { get; } = [DefaultAudioDevice];
    public ObservableCollection<AudioDeviceChoice> MicrophoneDevices { get; } = [DefaultAudioDevice];
    private AudioDeviceChoice selectedOutputDevice = DefaultAudioDevice, selectedMicrophoneDevice = DefaultAudioDevice;
    public AudioDeviceChoice SelectedOutputDevice { get => selectedOutputDevice; set { if (value is null) return; selectedOutputDevice = value; Changed(); QueueCaptureSettingsSave(); } }
    public AudioDeviceChoice SelectedMicrophoneDevice { get => selectedMicrophoneDevice; set { if (value is null) return; selectedMicrophoneDevice = value; Changed(); QueueCaptureSettingsSave(); } }
    private string audioDeviceStatus = "El audio de proceso sigue al juego; el audio del sistema y el micrófono usan el dispositivo elegido.";
    public string AudioDeviceStatus { get => audioDeviceStatus; private set { audioDeviceStatus = value; Changed(); } }
    public async Task RefreshAudioDevicesAsync(string? outputId = null, string? inputId = null)
    {
        if (Busy) return;
        outputId ??= SelectedOutputDevice.Id; inputId ??= SelectedMicrophoneDevice.Id;
        try
        {
            var devices = await AudioDeviceCatalog.ReadAsync(paths.Native, workspaceCancellation.Token);
            OutputAudioDevices.Clear(); MicrophoneDevices.Clear();
            OutputAudioDevices.Add(DefaultAudioDevice); MicrophoneDevices.Add(DefaultAudioDevice);
            foreach (var device in devices.Outputs) OutputAudioDevices.Add(device);
            foreach (var device in devices.Inputs) MicrophoneDevices.Add(device);
            AudioDeviceChoice Keep(ObservableCollection<AudioDeviceChoice> list, string id)
            {
                var found = list.FirstOrDefault(d => d.Id == id);
                if (found is not null) return found;
                var missing = new AudioDeviceChoice(id, "Dispositivo guardado no disponible (no se sustituye)");
                list.Add(missing); return missing;
            }
            selectedOutputDevice = Keep(OutputAudioDevices, outputId);
            selectedMicrophoneDevice = Keep(MicrophoneDevices, inputId);
            Changed(nameof(SelectedOutputDevice)); Changed(nameof(SelectedMicrophoneDevice));
            AudioDeviceStatus = "Dispositivos actualizados. Durante una sesión se reconecta el mismo dispositivo; una desconexión se indica y deja silencio temporal.";
        }
        catch (Exception ex) { AudioDeviceStatus = "No se pudo actualizar la lista: " + ex.Message; }
    }
}
