namespace FragClips.Core.Capture;

public enum CaptureSourceKind { Fixture, Window }
public enum CaptureAudioMode { None, Process, System }

/// <summary>Limits of the bounded capture experiment, not product limits.</summary>
public sealed record CaptureRequest(
    CaptureSourceKind Source, ulong WindowHandle, CaptureAudioMode Audio,
    bool Microphone, string Encoder, int Seconds, int Fps, uint ExpectedProcessId=0, int FixtureWidth=960,int FixtureHeight=540,
    string OutputAudioDevice="", string MicrophoneDevice="")
{
    public void Validate()
    {
        if (OutputAudioDevice is null || MicrophoneDevice is null || OutputAudioDevice.Length > 1024 || MicrophoneDevice.Length > 1024 ||
            OutputAudioDevice.Any(char.IsControl) || MicrophoneDevice.Any(char.IsControl)) throw new ArgumentException("Identificador de audio inválido.");
        if (!Enum.IsDefined(Source) || !Enum.IsDefined(Audio))
            throw new ArgumentException("Fuente o modo de audio desconocidos.");
        if (Seconds is < 1 or > 30 || Fps is not (15 or 30 or 60 or 120) || (Source == CaptureSourceKind.Fixture && Fps == 120))
            throw new ArgumentException("Este ensayo permite 1–30 segundos y 15, 30 o 60 FPS (120 FPS solo en ventanas reales).");
        if (Encoder is not ("auto" or "nvenc" or "amf" or "qsv" or "cpu"))
            throw new ArgumentException("Encoder inválido: auto, nvenc, amf, qsv o cpu.");
        if (Source == CaptureSourceKind.Window && WindowHandle == 0)
            throw new ArgumentException("Selecciona un HWND válido; no se sustituye por el monitor.");
        if (Source == CaptureSourceKind.Fixture && (WindowHandle != 0 || Audio == CaptureAudioMode.System || Microphone))
            throw new ArgumentException("La prueba de FragClips solo admite su propia ventana y audio de proceso o ninguno, sin micrófono.");
        if(FixtureWidth is <64 or >3840 || FixtureHeight is <64 or >2160 || FixtureWidth%2!=0 || FixtureHeight%2!=0
            || (Source==CaptureSourceKind.Window && (FixtureWidth!=960 || FixtureHeight!=540)))
            throw new ArgumentException("Dimensiones de fixture inválidas. No alteran la ventana de un juego.");
    }
}
