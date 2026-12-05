using System.IO;
using System.Windows.Input;
using FragClips.Core.Input;
using FragClips.EngineHost.Replay;

namespace FragClips.App;

internal sealed partial class MainViewModel
{
    public bool IsDiagnostic => paths.IsDiagnostic;
    public void OpenThirdPartyNotices()
    {
        var installed = Path.Combine(paths.Root, "THIRD-PARTY-NOTICES.txt");
        var development = Path.Combine(paths.Root, "third-party", "README.md");
        var file = File.Exists(installed) ? installed : development;
        if (File.Exists(file)) SafeOpen(file); else Detail = "Los avisos de componentes se incluyen en el instalador publicado.";
    }
    private Shortcut recordingShortcut = new(1, 0x78); // Alt+F9
    private bool recording, finalizingRecording, showCaptureOverlay, recoveringMedia;
    private string recordingStatus = "Grabación continua lista. Inicia el búfer para grabar.", recoveryStatus = "Sin sesiones pendientes de recuperación.";
    private int recoverableSessions;
    private string captureStorageDirectory = "";
    public string CaptureStorageDirectory => string.IsNullOrWhiteSpace(captureStorageDirectory) ? DataDirectory : captureStorageDirectory;
    private string SessionStorageRoot => Path.Combine(CaptureStorageDirectory, "sessions");
    private string[] RecoveryRoots => new[] { Path.Combine(DataDirectory, "sessions"), SessionStorageRoot }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    public void ChooseCaptureStorage(string parent)
    {
        if (Busy || Exporting || RecoveringMedia) return;
        if (recoverableSessions > 0) { Detail = "Recupera las sesiones interrumpidas antes de cambiar su carpeta de trabajo."; return; }
        captureStorageDirectory = Path.Combine(Path.GetFullPath(parent), "FragClips-Cache");
        Changed(nameof(CaptureStorageDirectory));
        QueueCaptureSettingsSave();
        Detail = "El próximo búfer y sus grabaciones temporales usarán la nueva carpeta privada. No se mueven clips existentes.";
    }
    public Shortcut RecordingShortcut => recordingShortcut;
    public string RecordingShortcutLabel => GlobalShortcut.Display(recordingShortcut);
    public bool IsRecording { get => recording; private set { recording = value; Changed(); Changed(nameof(RecordingButtonLabel)); } }
    public bool FinalizingRecording { get => finalizingRecording; private set { finalizingRecording = value; Changed(); } }
    public string RecordingButtonLabel => IsRecording ? "Finalizar grabación" : "Grabar sesión";
    public string RecordingStatus { get => recordingStatus; private set { recordingStatus = value; Changed(); } }
    public bool ShowCaptureOverlay { get => showCaptureOverlay; set { showCaptureOverlay = value; Changed(); QueueCaptureSettingsSave(); } }
    public ulong CapturedWindowHandle { get; private set; }
    public bool RecoveringMedia { get => recoveringMedia; private set { recoveringMedia = value; Changed(); Changed(nameof(CanEdit)); Changed(nameof(CanConfigure)); CommandManager.InvalidateRequerySuggested(); } }
    public string RecoveryStatus { get => recoveryStatus; private set { recoveryStatus = value; Changed(); } }
    public ICommand ToggleRecordingCommand { get; private set; } = null!;
    public ICommand RecoverMediaCommand { get; private set; } = null!;

    private void InitializeCaptureFeatures()
    {
        ToggleRecordingCommand = new Command(ToggleRecording, () => Busy && !stopping && control?.IsActive == true && !FinalizingRecording);
        RecoverMediaCommand = new Command(() => _ = RecoverMediaAsync(), () => !Busy && !Exporting && !DownloadingUpdate && !RecoveringMedia && recoverableSessions > 0);
    }
    public void AssignRecordingShortcut(Shortcut shortcut, string message)
    {
        recordingShortcut = shortcut;
        Changed(nameof(RecordingShortcutLabel));
        ShortcutStatus = message;
        QueueCaptureSettingsSave();
    }
    public void ToggleRecording()
    {
        var accepted = IsRecording ? control?.TryStopRecording() : control?.TryStartRecording();
        if (accepted == true)
            RecordingStatus = IsRecording ? "Cerrando el segmento y preparando el MP4…" : "Preparando grabación continua…";
        else { RecordingStatus = "Inicia el búfer y espera a que termine cualquier grabación anterior."; ClipSaveRejected?.Invoke(RecordingStatus); }
    }
    private void UpdateRecording(RecordingUpdate update)
    {
        IsRecording = update.State == "Recording";
        FinalizingRecording = update.State == "Finalizing";
        RecordingStatus = update.State == "Recording"
            ? $"Grabando {TimeSpan.FromSeconds(update.Seconds):hh\\:mm\\:ss} · {RecordingShortcutLabel} para finalizar"
            : update.State == "Published" ? "Grabación verificada y guardada en la carpeta del juego." : update.Detail;
        if (update.Clip is { Status: "Published", File: not null } clip)
        {
            var item = new ClipItem(clip.File, (clip.ActualEndSeconds ?? 0) - (clip.ActualStartSeconds ?? 0), false);
            Clips.Insert(0, item); SelectedClip = item;
            _ = IndexPublishedClipAsync(clip.File);
            ClipSaved?.Invoke(item);
        }
        if (update.State == "RecoveryRequired") ClipSaveRejected?.Invoke(update.Detail);
        CommandManager.InvalidateRequerySuggested();
    }
    private async Task ScanRecoveryAsync()
    {
        var roots = RecoveryRoots;
        var sessions = await Task.Run(() => roots.SelectMany(ReplayRecovery.Scan).ToArray());
        recoverableSessions = sessions.Length;
        RecoveryStatus = sessions.Length == 0 ? "Sin sesiones pendientes de recuperación."
            : $"Hay {sessions.Length} elementos recuperables. Se conservan originales. Un fragmento final abierto se recupera como vídeo sin audio, con ese nombre.";
        CommandManager.InvalidateRequerySuggested();
    }
    private async Task RecoverMediaAsync()
    {
        if (Busy || Exporting || RecoveringMedia || DownloadingUpdate) return;
        RecoveringMedia = true;
        RecoveryStatus = "Validando y recuperando vídeo… Los archivos originales se conservan.";
        try
        {
            var published = 0; var failed = 0;
            foreach (var root in RecoveryRoots) {
                var result = await Task.Run(() => ReplayRecovery.RecoverAsync(root,
                    Path.Combine(CaptureStorageDirectory, "recovery"), Destination, paths.Ffmpeg, Path.Combine(DataDirectory, "publications"), workspaceCancellation.Token));
                foreach (var clip in result.Clips) if (clip.File is not null) await IndexPublishedClipAsync(clip.File);
                published += result.Published; failed += result.Failed;
            }
            await ScanRecoveryAsync();
            RecoveryStatus = $"Recuperados: {published}. Sin finalizar: {failed}. Los segmentos originales se conservan.";
        }
        catch (OperationCanceledException) { RecoveryStatus = "Recuperación cancelada; los originales se conservan."; }
        catch (Exception ex) { RecoveryStatus = "No se pudo recuperar: " + ex.Message; }
        finally { RecoveringMedia = false; }
    }
}
