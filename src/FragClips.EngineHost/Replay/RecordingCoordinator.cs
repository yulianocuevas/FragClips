namespace FragClips.EngineHost.Replay;

/// <summary>One recording at a time; replay remains available while its MP4 is finalized.</summary>
internal sealed class RecordingCoordinator(ReplayStore source, string ffmpeg, int fps,
    string? output, string? prefix, string? journal, Action<RecordingUpdate> notify, ReplayControl? control)
{
    private ContinuousRecording? current;
    private Task<ReplayClipResult>? finalizing;
    private bool hadFailures;
    private double lastNotifiedSeconds = -1;
    public bool HasUnfinished { get; private set; }
    public async Task TickAsync(double elapsed, bool producerEnded, CancellationToken token)
    {
        try
        {
            while (control is not null && control.ReadRecording(out var start))
            {
                if (start && current is null && finalizing is null)
                {
                    current = new ContinuousRecording(source, ffmpeg, fps, elapsed, output, prefix, journal);
                    HasUnfinished = true;
                    notify(new("Recording", 0, "Grabación continua activa; comienza en el siguiente fotograma clave."));
                }
                else if (!start && current is not null) current.Stop(elapsed);
            }
            if (current is not null && finalizing is null)
            {
                if ((producerEnded || control?.IsStopRequested == true) && !current.IsStopping) current.Stop(elapsed);
                if (current.EmptyStop) {
                    notify(new("Idle", 0, current.StopReason.Length > 0 ? current.StopReason : "Intervalo demasiado corto: no se alcanzó el primer fotograma clave. Instant Replay continúa."));
                    current = null; HasUnfinished = hadFailures; control?.RecordingCompleted(); return;
                }
                await current.AppendAsync(source, token);
                if (current.IsReady || producerEnded)
                {
                    notify(new("Finalizing", current.Seconds, current.StopReason.Length > 0 ? current.StopReason : "Finalizando MP4. Instant Replay sigue disponible."));
                    finalizing = current.FinalizeAsync(token);
                }
                else if (current.Seconds != lastNotifiedSeconds) {
                    lastNotifiedSeconds = current.Seconds;
                    notify(new("Recording", current.Seconds, "Grabación continua activa · límite de trabajo 32 GiB y reserva de disco."));
                }
            }
            if (finalizing is not null && (finalizing.IsCompleted || producerEnded))
            {
                var result = await finalizing;
                hadFailures |= result.Status != "Published";
                HasUnfinished = hadFailures;
                notify(new(result.Status == "Published" ? "Published" : "RecoveryRequired", current?.Seconds ?? 0, result.Detail, result));
                finalizing = null; current = null; control?.RecordingCompleted();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            HasUnfinished = true;
            hadFailures = true;
            notify(new("RecoveryRequired", current?.Seconds ?? 0, "Grabación conservada para recuperar: " + ex.Message));
            finalizing = null; current = null; control?.RecordingCompleted();
        }
    }
    public async Task DrainAsync()
    {
        if (finalizing is null) return;
        try { await finalizing; } catch (Exception) { }
    }
}
