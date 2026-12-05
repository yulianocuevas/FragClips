using FragClips.Core.Capture;

namespace FragClips.Core.Replay;

public sealed record ScheduledReplaySave(double AtSeconds, double DurationSeconds);
public sealed record ReplayRequest(CaptureRequest Capture, int BufferSeconds, long MaximumBufferBytes,
    IReadOnlyList<ScheduledReplaySave> Saves,int OutputWidth=0,int OutputHeight=0,int BitrateMbps=12)
{
    public void Validate()
    {
        // The replay experiment has a longer bound but preserves all source/privacy rules.
        (Capture with { Seconds = Math.Min(Capture.Seconds, 30) }).Validate();
        if (Capture.Seconds is < 6 or > 86400 || BufferSeconds is < 2 or > 600)
            throw new ArgumentException("Replay: sesión de 6 s–24 h y búfer de 2–600 s. Duraciones prolongadas aún experimentales.");
        if (MaximumBufferBytes is < 4 * 1024 * 1024 or > 16384L * 1024 * 1024)
            throw new ArgumentException("Cuota de búfer: 4–16384 MiB.");
        if((OutputWidth,OutputHeight) is not ((0,0) or (1280,720) or (1920,1080) or (2560,1440) or (3840,2160)) || BitrateMbps is <8 or >80)
            throw new ArgumentException("Formato de captura inválido o bitrate fuera de 8–80 Mbps.");
        if (Saves.Count > 20) throw new ArgumentException("Máximo 20 solicitudes programadas.");
        foreach (var save in Saves)
            if (!double.IsFinite(save.AtSeconds) || !double.IsFinite(save.DurationSeconds)
                || save.AtSeconds < 0.1 || save.AtSeconds >= Capture.Seconds - 0.25
                || save.DurationSeconds <= 0 || save.DurationSeconds > 600)
                throw new ArgumentException("Intervalo de guardado fuera de límites.");
    }
}
