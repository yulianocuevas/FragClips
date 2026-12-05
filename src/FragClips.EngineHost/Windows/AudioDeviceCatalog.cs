using System.Text.Json;
using FragClips.EngineHost.Media;

namespace FragClips.EngineHost.Windows;

internal sealed record AudioDeviceChoice(string Id, string Name)
{
    public override string ToString() => Name;
}
internal static class AudioDeviceCatalog
{
    public static async Task<(AudioDeviceChoice[] Outputs, AudioDeviceChoice[] Inputs)> ReadAsync(string native, CancellationToken token)
    {
        var result = await ProcessRunner.RunAsync(native, ["--list-audio-devices"], TimeSpan.FromSeconds(10), token);
        if (result.ExitCode != 0 || result.TimedOut || result.OutputTruncated) throw new IOException("No se pudo enumerar el audio. " + result.Error);
        using var json = JsonDocument.Parse(result.Output);
        var outputs = new List<AudioDeviceChoice>(); var inputs = new List<AudioDeviceChoice>();
        foreach (var item in json.RootElement.EnumerateArray().Take(512))
        {
            var id = item.GetProperty("id").GetString(); var name = item.GetProperty("name").GetString();
            if (string.IsNullOrWhiteSpace(id) || id.Length > 1024 || id.Any(char.IsControl)) continue;
            var device = new AudioDeviceChoice(id, name ?? "Dispositivo de audio");
            if (item.GetProperty("kind").GetString() == "input") inputs.Add(device); else outputs.Add(device);
        }
        return (outputs.ToArray(), inputs.ToArray());
    }
}
