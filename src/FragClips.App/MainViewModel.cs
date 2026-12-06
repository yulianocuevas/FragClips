using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using FragClips.Core.Capture;
using FragClips.Core.Games;
using FragClips.Core.Input;
using FragClips.Core.Replay;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Replay;
using FragClips.EngineHost.Windows;
using FragClips.Infrastructure;

namespace FragClips.App;

internal sealed record SourceChoice(string Name, ulong Handle = 0, uint ProcessId = 0) { public override string ToString() => Name; }
internal sealed record Choice(string Name, string Value) { public override string ToString() => Name; }
internal sealed record TimeChoice(int Seconds) { public override string ToString() => Seconds >= 60 ? $"{Seconds / 60.0:0.#} min" : $"{Seconds} s"; }
internal sealed record ClipItem(string Path, double Seconds, bool LimitedHistory)
{
    public string Title => System.IO.Path.GetFileNameWithoutExtension(Path) + " · " + Seconds.ToString("0.#", CultureInfo.CurrentCulture) + " s";
    public string Detail => LimitedHistory ? "Guardado · historial parcial" : "Guardado · MP4 verificado";
}

internal sealed partial class MainViewModel : INotifyPropertyChanged
{
    private readonly AppPaths paths;
    private CancellationTokenSource? sessionCancellation;
    private ReplayControl? control;
    private Task? running;
    private Task? stoppingTask;
    private bool stopping;
    private bool busy;
    private bool autoDetect, runAtStartup, scanningGames, watching, shuttingDown, settingsLoaded;
    private readonly GameActivationGate activation = new();
    private readonly HashSet<GameIdentity> blockedGames = [];
    private readonly Dictionary<GameIdentity, int> resizeRetries = [];
    private GameIdentity? automaticSource;
    private Shortcut saveShortcut = Shortcut.SaveDefault;
    private bool shortcutReady;
    private string detectionStatus = "Detección automática desactivada", shortcutStatus = "Registrando atajo…";
    private Task persistence = Task.CompletedTask;
    private Task captureSettingsWork = Task.CompletedTask;

    public event Action<ClipItem>? ClipSaved;
    public event Action<string>? ClipSaveRejected;
    public event Action<string>? GameArmed;

    public ObservableCollection<GameProfile> Games { get; } = [];
    private GameProfile? selectedGame;
    public GameProfile? SelectedGame
    {
        get => selectedGame;
        set { selectedGame = value; Changed(); Changed(nameof(HasSelectedGame)); }
    }
    public bool HasSelectedGame => SelectedGame is not null;

    public bool AutoDetect
    {
        get => autoDetect;
        set
        {
            if (autoDetect == value) return;
            autoDetect = value;
            activation.Reset();
            blockedGames.Clear();
            resizeRetries.Clear();
            Changed();
            Changed(nameof(TrayWatcherTooltip));
            DetectionStatus = value ? "Esperando un juego reconocido en primer plano…" : "Detección automática desactivada";
            PersistAutomation();
            if (!value && automaticSource is not null && Busy) _ = StopAsync();
        }
    }

    public bool RunAtStartup
    {
        get => runAtStartup;
        set
        {
            if (runAtStartup == value) return;
            if (paths.IsDiagnostic) { DetectionStatus = "La copia de pruebas no modifica el inicio de Windows."; Changed(); return; }
            var (ok, message) = WindowsStartup.SetEnabled(value);
            if (ok) runAtStartup = value;
            Changed();
            DetectionStatus = message;
        }
    }

    public bool ScanningGames
    {
        get => scanningGames;
        private set { if (scanningGames == value) return; scanningGames = value; Changed(); Changed(nameof(CanScanGames)); }
    }
    public bool CanScanGames => !ScanningGames;

    public string TrayWatcherTooltip =>
        Busy ? $"FragClips · {Status} ({ShortcutLabel})"
        : AutoDetect ? $"FragClips · Vigilando juegos ({ShortcutLabel})"
        : $"FragClips · {Status}";

    public string DetectionStatus { get => detectionStatus; private set { detectionStatus = value; Changed(); } }
    public string ShortcutStatus { get => shortcutStatus; private set { shortcutStatus = value; Changed(); } }
    public string ShortcutLabel => GlobalShortcut.Display(saveShortcut);
    public string ShortcutSummary => ShortcutLabel + (shortcutReady ? " · guardar clip" : " · sin registrar");
    public Shortcut SaveShortcut => saveShortcut;

    private string status = "Listo para capturar";
    private string detail = "Selecciona una ventana o usa la prueba propia. Nada se graba al abrir la aplicación.";
    private string elapsed = "00:00", frameText = "0", destination;
    private string? clipOutputFolder;
    public string ClipOutputFolder => clipOutputFolder ?? Destination;
    private int pending;
    private ClipItem? selectedClip;
    private int selectedWorkspaceIndex;

    public int SelectedWorkspaceIndex
    {
        get => selectedWorkspaceIndex;
        set
        {
            if (selectedWorkspaceIndex == value) return;
            selectedWorkspaceIndex = value;
            Changed();
            Changed(nameof(SelectedWorkspaceTitle));
            Changed(nameof(SelectedWorkspaceSubtitle));
            Changed(nameof(IsCaptureTab));
            Changed(nameof(IsLibraryTab));
            Changed(nameof(IsEditorTab));
            Changed(nameof(IsSettingsTab));
        }
    }
    public bool IsCaptureTab { get => SelectedWorkspaceIndex == 0; set { if (value) SelectedWorkspaceIndex = 0; } }
    public bool IsLibraryTab { get => SelectedWorkspaceIndex == 1; set { if (value) SelectedWorkspaceIndex = 1; } }
    public bool IsEditorTab { get => SelectedWorkspaceIndex == 2; set { if (value) SelectedWorkspaceIndex = 2; } }
    public bool IsSettingsTab { get => SelectedWorkspaceIndex == 3; set { if (value) SelectedWorkspaceIndex = 3; } }
    public string SelectedWorkspaceTitle => SelectedWorkspaceIndex switch
    {
        1 => "Biblioteca",
        2 => "Editor",
        3 => "Ajustes",
        _ => "Captura"
    };
    public string SelectedWorkspaceSubtitle => SelectedWorkspaceIndex switch
    {
        1 => "Organiza, filtra y abre tus mejores jugadas locales.",
        2 => "Recorta, divide, mezcla música y exporta MP4 sin alterar originales.",
        3 => "Calidad, detección automática de juegos y atajo global.",
        _ => "Instant Replay local de baja fricción. Juega. Guarda. Crea."
    };

    public ObservableCollection<SourceChoice> Sources { get; } = [new("Ventana de prueba de FragClips")];
    private SourceChoice selectedSource;
    public SourceChoice SelectedSource
    {
        get => selectedSource;
        set { selectedSource = value; Changed(); }
    }

    public Choice[] Encoders { get; } =
    [
        new("Automático · hardware verificado", "auto"),
        new("NVIDIA NVENC", "nvenc"),
        new("AMD AMF", "amf"),
        new("Intel Quick Sync", "qsv"),
        new("CPU · mayor consumo", "cpu")
    ];
    private Choice selectedEncoder;
    public Choice SelectedEncoder
    {
        get => selectedEncoder;
        set { selectedEncoder = value; Changed(); Changed(nameof(ActiveProfileSummary)); QueueCaptureSettingsSave(); }
    }

    public Choice[] AudioModes { get; } =
    [
        new("Audio del juego (solo proceso)", "process"),
        new("Todo el audio del PC (juego + Discord)", "system"),
        new("Sin audio", "none")
    ];
    private Choice selectedAudio;
    public Choice SelectedAudio
    {
        get => selectedAudio;
        set { selectedAudio = value; Changed(); Changed(nameof(ActiveProfileSummary)); QueueCaptureSettingsSave(); }
    }

    private bool includeMicrophone;
    public bool IncludeMicrophone
    {
        get => includeMicrophone;
        set { if (includeMicrophone == value) return; includeMicrophone = value; Changed(); Changed(nameof(ActiveProfileSummary)); QueueCaptureSettingsSave(); }
    }

    public ObservableCollection<int> FrameRates { get; } = [30, 60];
    private int selectedFps = 60;
    private string hardwareCapabilitySummary = "Detectando monitor y GPU…";
    public string HardwareCapabilitySummary
    {
        get => hardwareCapabilitySummary;
        private set { hardwareCapabilitySummary = value; Changed(); }
    }
    public int SelectedFps
    {
        get => selectedFps;
        set
        {
            if (!FrameRates.Contains(value)) return;
            selectedFps = value;
            Changed();
            Changed(nameof(ActiveProfileSummary));
            QueueCaptureSettingsSave();
        }
    }

    public int[] Intervals { get; } = [.. CaptureProfiles.ClipSecondsOptions];
    private int clipSeconds = 30, bufferSeconds = 60;
    public int ClipSeconds
    {
        get => clipSeconds;
        set
        {
            if (!Intervals.Contains(value)) return;
            clipSeconds = value;
            if (!Busy)
            {
                var matchingBuffer = Buffers.First(b => b >= value);
                if (bufferSeconds != matchingBuffer)
                {
                    bufferSeconds = matchingBuffer;
                    Changed(nameof(BufferSeconds));
                    Changed(nameof(ActiveProfileSummary));
                }
            }
            if (Busy && value > bufferSeconds) Detail = "La sesión actual retiene " + bufferSeconds + " s. Detén la captura y amplía el historial antes de guardar ese intervalo.";
            Changed();
            Changed(nameof(ClipDurationLabel));
            Changed(nameof(SaveClipButtonLabel));
            QueueCaptureSettingsSave();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public string ClipDurationLabel => clipSeconds >= 60
        ? $"{clipSeconds / 60} min"
        : $"{clipSeconds} s";

    public string SaveClipButtonLabel => $"Guardar últimos {ClipDurationLabel}";

    public int[] Buffers { get; } = [.. CaptureProfiles.BufferSecondsOptions];
    public Choice[] CaptureFormats { get; } =
    [
        new("Nativa de la ventana", "0x0"),
        new("1920×1080 · 1080p", "1920x1080"),
        new("2560×1440 · 1440p", "2560x1440"),
        new("3840×2160 · 4K", "3840x2160")
    ];
    private Choice selectedCaptureFormat;
    public Choice SelectedCaptureFormat
    {
        get => selectedCaptureFormat;
        set { selectedCaptureFormat = value; Changed(); Changed(nameof(ActiveProfileSummary)); QueueCaptureSettingsSave(); }
    }

    public int[] Bitrates { get; } = [.. CaptureProfiles.BitrateOptions];
    private int bitrateMbps = 50;
    public int BitrateMbps
    {
        get => bitrateMbps;
        set { bitrateMbps = value; Changed(); Changed(nameof(ActiveProfileSummary)); QueueCaptureSettingsSave(); }
    }

    private bool soundFeedback = true;
    public bool SoundFeedback
    {
        get => soundFeedback;
        set { if (soundFeedback == value) return; soundFeedback = value; Changed(); QueueCaptureSettingsSave(); }
    }

    private bool minimizeToTray = true;
    public bool MinimizeToTray
    {
        get => minimizeToTray;
        set { if (minimizeToTray == value) return; minimizeToTray = value; Changed(); QueueCaptureSettingsSave(); }
    }

    public TimeChoice[] BufferChoices { get; } = [.. CaptureProfiles.BufferSecondsOptions.Select(s => new TimeChoice(s))];
    public TimeChoice[] IntervalChoices { get; } = [.. CaptureProfiles.ClipSecondsOptions.Select(s => new TimeChoice(s))];

    public int BufferSeconds
    {
        get => bufferSeconds;
        set
        {
            if (!Buffers.Contains(value)) return;
            bufferSeconds = value;
            if (ClipSeconds > value) ClipSeconds = value;
            Changed();
            Changed(nameof(ActiveProfileSummary));
            QueueCaptureSettingsSave();
        }
    }

    public string ActiveProfileSummary
    {
        get
        {
            var res = SelectedCaptureFormat.Value switch
            {
                "1920x1080" => "1080p",
                "2560x1440" => "1440p",
                "3840x2160" => "4K",
                _ => "Nativa"
            };
            var enc = SelectedEncoder.Value.ToUpperInvariant();
            var aud = SelectedAudio.Value switch
            {
                "process" => IncludeMicrophone ? "Audio juego + mic" : "Audio del juego",
                "system" => IncludeMicrophone ? "Audio PC + mic" : "Audio PC (juego + Discord)",
                _ => "Sin audio"
            };
            var buf = ClipDurationLabel;
            return $"{res} · {SelectedFps} FPS · {enc} HQ · {BitrateMbps} Mbps · Clip {buf} · {aud}";
        }
    }

    private string captureHealth = "Sin captura activa";
    public string CaptureHealth { get => captureHealth; private set { captureHealth = value; Changed(); } }
    public ObservableCollection<ClipItem> Clips { get; } = [];
    public ClipItem? SelectedClip
    {
        get => selectedClip;
        set { selectedClip = value; Changed(); Changed(nameof(HasClip)); CommandManager.InvalidateRequerySuggested(); }
    }
    public bool HasClip => SelectedClip is not null;
    public string Destination
    {
        get => destination;
        set { destination = value; if (!Busy) clipOutputFolder = null; Changed(); Changed(nameof(ClipOutputFolder)); QueueCaptureSettingsSave(); }
    }
    public bool Busy
    {
        get => busy;
        private set
        {
            busy = value;
            Changed();
            Changed(nameof(CanConfigure));
            Changed(nameof(CanEdit));
            Changed(nameof(CanOrganizeStorage));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool CanConfigure => !Busy && !RecoveringMedia && !DownloadingUpdate;
    public string Status { get => status; private set { status = value; Changed(); } }
    public string Detail { get => detail; private set { detail = value; Changed(); } }
    public string Elapsed { get => elapsed; private set { elapsed = value; Changed(); } }
    public string FrameText { get => frameText; private set { frameText = value; Changed(); } }
    public int Pending { get => pending; private set { pending = value; Changed(); } }

    public ICommand RefreshCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand FolderCommand { get; }
    public ICommand OpenClipCommand { get; }

    public MainViewModel() : this(AppPaths.Resolve()) { }

    internal MainViewModel(AppPaths appPaths)
    {
        InitializeCaptureFeatures();
        paths = appPaths;
        destination = paths.DefaultClips;
        selectedSource = Sources[0];
        selectedEncoder = Encoders[0];
        selectedAudio = AudioModes[0];
        selectedCaptureFormat = CaptureFormats[0];
        RefreshCommand = new Command(() => _ = RefreshSourcesAsync(), () => !Busy);
        StartCommand = new Command(() => { running = StartAsync(); }, () => !Busy && !Exporting && !DownloadingUpdate && !RecoveringMedia);
        StopCommand = new Command(() =>
        {
            if (AutoDetect)
            {
                AutoDetect = false;
                DetectionStatus = "Detección pausada manualmente al detener la sesión.";
            }
            _ = StopAsync();
        }, () => Busy);
        SaveCommand = new Command(Save, () => Busy && !stopping && control?.IsActive == true && ClipSeconds <= BufferSeconds);
        FolderCommand = new Command(() => SafeOpen(ClipOutputFolder));
        OpenClipCommand = new Command(() => { if (SelectedClip is not null) SafeOpen(SelectedClip.Path); }, () => SelectedClip is not null);
    }

    public async Task InitializeAutomationAsync()
    {
        try
        {
            var settings = await Task.Run(() => AutomationSettingsFile.Load(AutomationPath));
            saveShortcut = settings.SaveShortcut;
            foreach (var profile in settings.Games) Games.Add(profile);
            autoDetect = settings.Enabled;
            if (!paths.IsDiagnostic) WindowsStartup.RepairLegacyRegistration();
            runAtStartup = !paths.IsDiagnostic && WindowsStartup.IsEnabled();
            Changed(nameof(AutoDetect));
            Changed(nameof(RunAtStartup));
            Changed(nameof(TrayWatcherTooltip));
            Changed(nameof(ShortcutLabel));
            Changed(nameof(ShortcutSummary));
            DetectionStatus = autoDetect ? "Esperando un juego reconocido en primer plano…" : "Detección automática desactivada";
        }
        catch (Exception ex)
        {
            autoDetect = false;
            ShortcutStatus = "Configuración no cargada: " + ex.Message;
        }
    }

    private string AutomationPath => System.IO.Path.Combine(paths.DataDirectory, "automation.json");

    private void PersistAutomation()
    {
        var snapshot = new AutomationSettings(1, autoDetect, saveShortcut, Games.ToArray());
        var preceding = persistence;
        persistence = PersistAsync();
        async Task PersistAsync()
        {
            await preceding;
            try { await Task.Run(() => AutomationSettingsFile.Save(AutomationPath, snapshot)); }
            catch (Exception ex) { ShortcutStatus = "No se guardó la configuración: " + ex.Message; }
        }
    }

    public void SetShortcutStatus(string message) => ShortcutStatus = message;
    public void SetShortcutRegistration(bool ready, string message) { shortcutReady = ready; ShortcutStatus = message; Changed(nameof(ShortcutSummary)); }
    public void AssignShortcut(Shortcut shortcut, string message)
    {
        saveShortcut = shortcut;
        shortcutReady = true;
        ShortcutStatus = message;
        Changed(nameof(ShortcutLabel));
        Changed(nameof(ShortcutSummary));
        PersistAutomation();
    }

    public void AddGame(string executable)
    {
        try
        {
            var path = System.IO.Path.GetFullPath(executable);
            var profile = new GameProfile(System.IO.Path.GetFileNameWithoutExtension(path), path);
            GameCatalog.Validate(profile);
            if (Games.Any(g => string.Equals(g.Executable, path, StringComparison.OrdinalIgnoreCase)))
            {
                DetectionStatus = "Este ejecutable ya está registrado.";
                return;
            }
            if (Games.Count >= 200) throw new InvalidOperationException("Máximo 200 perfiles personalizados.");
            Games.Add(profile);
            PersistAutomation();
            DetectionStatus = "Juego registrado. Activa la detección y abre su ventana para comenzar.";
        }
        catch (Exception ex) { DetectionStatus = ex.Message; }
    }

    public Task DiscoverSteamGamesAsync() => DiscoverAllPcGamesAsync();

    public async Task DiscoverAllPcGamesAsync()
    {
        if (ScanningGames) return;
        ScanningGames = true;
        try
        {
            DetectionStatus = "Explorando Steam, Battle.net, Xbox/Game Pass, Epic, Riot y Registro…";
            var report = await Task.Run(() => PcGameDiscovery.DiscoverAll(128));
            var added = MergeDiscoveredGames(report.Games);
            var hint = AutoDetect ? "" : " Activa «Detectar juegos» para iniciar el búfer al abrirlos.";
            if (added > 0)
            {
                var from = report.SourcesScanned.Count > 0 ? $" ({string.Join(", ", report.SourcesScanned)})" : "";
                DetectionStatus = $"Se agregaron {added} juegos del PC{from}.{hint}";
            }
            else if (report.Games.Count > 0)
            {
                DetectionStatus = $"Escaneo completado: los {report.Games.Count} juegos detectados ya estaban en tu lista.{hint}";
            }
            else
            {
                DetectionStatus = "No se encontraron juegos en launchers estándar. Usa «Explorar carpeta…» o «Añadir .exe…»." + hint;
            }
        }
        catch (Exception ex) { DetectionStatus = "No se pudo explorar el PC: " + ex.Message; }
        finally { ScanningGames = false; }
    }

    public async Task DiscoverFolderGamesAsync(string folder)
    {
        if (ScanningGames || string.IsNullOrWhiteSpace(folder)) return;
        ScanningGames = true;
        try
        {
            DetectionStatus = $"Explorando {folder} en busca de juegos…";
            var discovered = await Task.Run(() => PcGameDiscovery.DiscoverInFolder(folder, 64));
            var added = MergeDiscoveredGames(discovered);
            DetectionStatus = added > 0
                ? $"Se agregaron {added} juegos desde la carpeta seleccionada."
                : discovered.Count > 0
                    ? "Los juegos de esa carpeta ya estaban registrados."
                    : "No se encontró ningún ejecutable de juego en esa carpeta. Puedes elegir el .exe exacto con «Añadir .exe…».";
        }
        catch (Exception ex) { DetectionStatus = "No se pudo explorar la carpeta: " + ex.Message; }
        finally { ScanningGames = false; }
    }

    private int MergeDiscoveredGames(IReadOnlyList<GameProfile> discovered)
    {
        var added = 0;
        foreach (var profile in discovered)
        {
            if (Games.Count >= 200) break;
            if (Games.Any(g => string.Equals(g.Executable, profile.Executable, StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                GameCatalog.Validate(profile);
                Games.Add(profile);
                added++;
            }
            catch (ArgumentException) { }
        }
        if (added > 0) PersistAutomation();
        return added;
    }

    public void RemoveGame()
    {
        if (SelectedGame is not null)
        {
            Games.Remove(SelectedGame);
            SelectedGame = null;
            PersistAutomation();
            DetectionStatus = "Perfil eliminado. Una captura en curso conserva su fuente hasta detenerse.";
        }
    }

    public void SaveFromShortcut()
    {
        if (Busy && control?.IsActive == true) Save();
        else
        {
            Detail = "El atajo está activo, pero todavía no hay un búfer capturando. Activa la detección y entra al juego o inicia una captura manual.";
            ClipSaveRejected?.Invoke("No hay ningún búfer activo en este momento.");
        }
    }

    public async Task PollGamesAsync()
    {
        if (watching || shuttingDown || !autoDetect || DownloadingUpdate || RecoveringMedia) return;
        watching = true;
        try
        {
            var active = automaticSource;
            var blockedSnapshot = blockedGames.ToArray();
            var retrySnapshot = resizeRetries.Keys.ToArray();
            var snapshot = await Task.Run(() => (
                Foreground: GameWindowProbe.Foreground(),
                ActiveExists: active is not null && GameWindowProbe.StillExists(active),
                DeadBlocked: blockedSnapshot.Where(g => !GameWindowProbe.StillExists(g)).ToArray(),
                DeadRetries: retrySnapshot.Where(g => !GameWindowProbe.StillExists(g)).ToArray()
            ));
            if (shuttingDown || !autoDetect) return;
            if (active is not null && Busy)
            {
                if (!snapshot.ActiveExists)
                {
                    DetectionStatus = "El juego cerró su ventana. Deteniendo su captura…";
                    await StopAsync();
                }
                return;
            }
            if (Busy || Exporting) return;
            foreach (var dead in snapshot.DeadBlocked) blockedGames.Remove(dead);
            foreach (var ended in snapshot.DeadRetries) resizeRetries.Remove(ended);

            var candidate = snapshot.Foreground;
            var name = candidate is null ? null : GameCatalog.Recognize(candidate.Executable, Games.ToArray());
            if (name is null)
            {
                activation.Observe(null);
                DetectionStatus = "Esperando un juego reconocido en primer plano…";
                return;
            }
            if (blockedGames.Contains(candidate!))
            {
                DetectionStatus = name + " · captura detenida. Desactiva y reactiva la detección para reintentar.";
                return;
            }
            DetectionStatus = "Detectado: " + name;
            if (!activation.Observe(candidate)) return;
            var choice = new SourceChoice(name, candidate!.Window, candidate.ProcessId);
            var existing = Sources.FirstOrDefault(s => s.Handle == choice.Handle && s.ProcessId == choice.ProcessId);
            if (existing is null) Sources.Add(choice);
            SelectedSource = existing ?? choice;
            automaticSource = candidate;
            running = StartAsync(candidate, name);
        }
        catch (Exception ex) { DetectionStatus = "No se pudo comprobar el juego: " + ex.Message; }
        finally { watching = false; }
    }

    public async Task RefreshSourcesAsync(bool silent = false)
    {
        try
        {
            var previous = SelectedSource;
            var windows = await Task.Run(() => WindowCatalog.Enumerate()
                .Where(w => w.ProcessId != Environment.ProcessId)
                .Select(w => new SourceChoice(w.Title, ulong.Parse(w.Handle[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture), w.ProcessId))
                .ToArray());
            Sources.Clear();
            Sources.Add(new("Ventana de prueba de FragClips"));
            foreach (var choice in windows) Sources.Add(choice);
            SelectedSource = Sources.FirstOrDefault(s => s.Handle == previous.Handle && s.ProcessId == previous.ProcessId) ?? Sources[0];
            if (!silent)
            {
                Detail = previous.Handle != 0 && SelectedSource.Handle == 0
                    ? "La fuente anterior ya no está disponible. Elige otra ventana; no se reutiliza su handle para capturar un proceso diferente."
                    : $"Lista actualizada ({windows.Length} ventanas visibles). Solo se capturará la fuente que selecciones.";
            }
        }
        catch (Exception ex)
        {
            if (!silent) { Status = "No se pudieron listar ventanas"; Detail = ex.Message; }
        }
    }

    private async Task StartAsync(GameIdentity? detected = null, string? detectedName = null)
    {
        if (DownloadingUpdate || Exporting || RecoveringMedia || shuttingDown) return;
        Busy = true;
        CapturedWindowHandle = SelectedSource.Handle;
        Status = detectedName is not null ? $"Preparando {detectedName}" : "Preparando captura";
        Detail = "Verificando hardware y herramientas…";
        Elapsed = "00:00";
        FrameText = "0";
        CaptureHealth = "Preparando fuente y codificador…";
        var retryResize = false;
        var notifiedArmed = false;
        string? internalSessionDirectory = null;
        stopping = false;
        stoppingTask = null;
        sessionCancellation = new CancellationTokenSource();
        var token = sessionCancellation.Token;
        var extended = SelectedSource.Handle != 0;
        var live = new ReplayControl(extended ? 1000 : 20);
        control = live;
        try
        {
            if (!System.IO.Path.IsPathFullyQualified(Destination))
                throw new ArgumentException("Elige una carpeta de destino absoluta.");
            System.IO.Directory.CreateDirectory(Destination);
            // Keep all internal buffer segments, CSVs, and JSON diagnostics in %LOCALAPPDATA%\FragClips\sessions
            // so the user's Videos\FragClips folder contains ONLY clean .mp4 clips.
            var sessionsRoot = SessionStorageRoot;
            System.IO.Directory.CreateDirectory(sessionsRoot);
            internalSessionDirectory = System.IO.Path.Combine(sessionsRoot, "session-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
            var clipPrefix = detectedName;
            if (clipPrefix is null && SelectedSource.Handle != 0)
            {
                var processId = SelectedSource.ProcessId;
                var profiles = Games.ToArray();
                clipPrefix = await Task.Run(() =>
                {
                    var executable = GameWindowProbe.ExecutableForProcess(processId);
                    return executable is null ? "Capturas manuales"
                        : GameCatalog.Recognize(executable, profiles) ?? System.IO.Path.GetFileNameWithoutExtension(executable);
                }, token);
            }
            clipPrefix ??= "Pruebas de FragClips";
            var outputDirectory = GameClipFolders.DirectoryFor(Destination, clipPrefix);
            System.IO.Directory.CreateDirectory(outputDirectory);
            clipOutputFolder = outputDirectory;
            Changed(nameof(ClipOutputFolder));
            var requestedAudio = SelectedAudio.Value switch
            {
                "process" => CaptureAudioMode.Process,
                "system" => SelectedSource.Handle == 0 ? CaptureAudioMode.Process : CaptureAudioMode.System,
                _ => CaptureAudioMode.None
            };
            var effectiveFps = SelectedSource.Handle == 0 && SelectedFps > 60 ? 60 : SelectedFps;
            if (effectiveFps == 120 && SelectedEncoder.Value == "cpu")
                throw new InvalidOperationException("120 FPS requiere un codificador por hardware (Automático, NVENC, AMF o Quick Sync).");
            var capture = new CaptureRequest(
                SelectedSource.Handle == 0 ? CaptureSourceKind.Fixture : CaptureSourceKind.Window,
                SelectedSource.Handle,
                requestedAudio,
                SelectedSource.Handle != 0 && IncludeMicrophone,
                SelectedEncoder.Value,
                extended ? 86400 : 120,
                effectiveFps,
                detected?.ProcessId ?? SelectedSource.ProcessId,
                OutputAudioDevice: SelectedOutputDevice.Id, MicrophoneDevice: SelectedMicrophoneDevice.Id);
            var dimensions = SelectedCaptureFormat.Value.Split('x');
            var bytesPerSecond = Math.Max(12L * 1024 * 1024, (long)Math.Ceiling(BitrateMbps * 1.6 / 8.0 * 1024 * 1024));
            var budget = Math.Clamp(BufferSeconds * bytesPerSecond, 512L * 1024 * 1024, 16384L * 1024 * 1024);
            var request = new ReplayRequest(capture, BufferSeconds, budget, [],
                int.Parse(dimensions[0], CultureInfo.InvariantCulture),
                int.Parse(dimensions[1], CultureInfo.InvariantCulture), BitrateMbps);

            var updates = new Progress<ReplayUpdate>(update =>
            {
                if (!Busy || !ReferenceEquals(control, live)) return;
                Elapsed = TimeSpan.FromSeconds(update.ElapsedSeconds).ToString(@"hh\:mm\:ss");
                FrameText = update.Frames.ToString(CultureInfo.CurrentCulture);
                Pending = update.Pending;
                if (update.SourceWindowHandle != 0) CapturedWindowHandle = update.SourceWindowHandle;
                if (update.Recording is not null) UpdateRecording(update.Recording);
                if (update.Stage == "Capturando" && update.Frames > 0)
                    CaptureHealth = $"{(update.Frames - update.DuplicatedSlots) / Math.Max(0.1, update.ElapsedSeconds):0.#} imágenes/s actualizadas · {100.0 * update.DuplicatedSlots / update.Frames:0.#}% repetidos · {update.LateSlots} tardíos"
                        + (update.LateSlots > update.Frames * 0.05 ? " · prueba menos FPS o resolución" : "")
                        + (update.AudioDegraded ? " · audio desconectado: silencio hasta recuperar el mismo dispositivo" : "");
                if (Status.StartsWith("Preparando", StringComparison.Ordinal))
                {
                    Detail = detectedName is not null
                        ? $"Capturando {detectedName}. Pulsa {ShortcutLabel} cuando quieras guardar un clip."
                        : "Capturando únicamente la fuente seleccionada. Guarda un intervalo cuando quieras.";
                    if (detectedName is not null && !notifiedArmed)
                    {
                        notifiedArmed = true;
                        DetectionStatus = $"Instant Replay listo para {detectedName} · {ShortcutLabel} guarda {ClipSeconds} s.";
                        GameArmed?.Invoke(detectedName);
                    }
                }
                if (!stopping) Status = detectedName is not null ? $"Instant Replay · {detectedName}" : "Instant Replay activo";
                if (update.Clip is { } clip)
                {
                    if (clip.Status == "Published" && clip.File is not null)
                    {
                        var item = new ClipItem(clip.File, (clip.ActualEndSeconds ?? 0) - (clip.ActualStartSeconds ?? 0), clip.LimitedHistory);
                        Clips.Insert(0, item);
                        SelectedClip = item;
                        _ = IndexPublishedClipAsync(clip.File);
                        Detail = clip.LimitedHistory
                            ? "Clip guardado con el historial disponible. La captura continúa."
                            : "Clip verificado y guardado. La captura continúa.";
                        ClipSaved?.Invoke(item);
                    }
                    else
                    {
                        Detail = "Guardado: " + clip.Status + ". " + clip.Detail;
                        ClipSaveRejected?.Invoke(clip.Detail);
                    }
                }
                CommandManager.InvalidateRequerySuggested();
            });

            await Task.Run(async () =>
            {
                var ffmpeg = paths.Ffmpeg;
                var native = paths.Native;
                var (_, available) = await EncoderDiscovery.DiscoverAsync(ffmpeg, token);
                // Fast validation in interactive gameplay avoids CPU decode spike while playing.
                await ReplaySession.RunAsync(request, native, ffmpeg, internalSessionDirectory, available, token, live, updates,
                    verifyFullDecode: false, clipOutputDirectory: outputDirectory, clipNamePrefix: clipPrefix,
                    publicationDirectory: System.IO.Path.Combine(paths.DataDirectory, "publications"));
            }, token);

            Status = stopping ? "Captura detenida" : "Sesión finalizada";
            Detail = "Cierre ordenado del motor. Los clips y grabaciones publicados se conservan.";
        }
        catch (OperationCanceledException)
        {
            Status = "Captura detenida";
            Detail = "Los clips ya publicados se conservaron. El segmento abierto no se publica como clip.";
        }
        catch (Exception ex)
        {
            var closed = detected is not null && !await Task.Run(() => GameWindowProbe.StillExists(detected));
            retryResize = detected is not null && !closed && ex.Message.Contains("resized", StringComparison.OrdinalIgnoreCase) && resizeRetries.GetValueOrDefault(detected) < 3;
            if (retryResize)
            {
                resizeRetries[detected!] = resizeRetries.GetValueOrDefault(detected!) + 1;
                Status = "La ventana cambió de tamaño";
                Detail = "Se abrirá un búfer nuevo cuando el juego se estabilice. Los clips publicados se conservan.";
            }
            else
            {
                Status = closed ? "Juego cerrado" : "No se pudo completar la sesión";
                Detail = closed
                    ? "La ventana del juego se cerró. Los clips publicados se conservaron; no se capturará otra aplicación."
                    : ex.Message;
            }
        }
        finally
        {
            live.Deactivate();
            Busy = false;
            IsRecording = false;
            FinalizingRecording = false;
            CapturedWindowHandle = 0;
            Pending = 0;
            sessionCancellation.Dispose();
            sessionCancellation = null;
            if (detected is not null)
            {
                if (!retryResize) blockedGames.Add(detected);
                automaticSource = null;
                activation.Reset();
            }
            if (internalSessionDirectory is not null)
            {
                var cleanupPath = internalSessionDirectory;
                _ = Task.Run(() =>
                {
                    try { if (System.IO.File.Exists(System.IO.Path.Combine(cleanupPath, "completed.json"))) System.IO.Directory.Delete(cleanupPath, recursive: true); }
                    catch { }
                });
            }
            _ = ScanRecoveryAsync();
        }
    }

    private void Save()
    {
        if (ClipSeconds > BufferSeconds)
        {
            Detail = "Amplía el historial del búfer antes de iniciar una sesión para guardar ese intervalo.";
            ClipSaveRejected?.Invoke(Detail);
            return;
        }
        if (control?.TrySave(ClipSeconds) == true)
        {
            Detail = $"Solicitud enviada: últimos {ClipSeconds} segundos. Se esperará el cierre del segmento actual.";
        }
        else
        {
            Detail = "No se pudo aceptar el guardado. Espera a que la captura esté lista o termine un trabajo pendiente.";
            ClipSaveRejected?.Invoke(Detail);
        }
    }

    public Task StopAsync() => stoppingTask ??= StopCoreAsync();

    public async Task ShutdownAsync()
    {
        shuttingDown = true;
        workspaceCancellation.Cancel();
        exportCancellation?.Cancel();
        await StopAsync();
        await persistence;
        await libraryWork;
        await autosaveWork;
        if (exportWork is not null) await exportWork;
        await captureSettingsWork;
        await storageWork;
        await SaveCaptureSettingsAsync();
    }

    private async Task StopCoreAsync()
    {
        if (!Busy) return;
        stopping = true;
        control?.RequestStop();
        Status = "Deteniendo captura";
        Detail = "Finalizando los guardados aceptados antes de detener el motor…";
        CommandManager.InvalidateRequerySuggested();
        var wait = Stopwatch.StartNew();
        var maximumDrain = TimeSpan.FromSeconds(Math.Clamp(ClipSeconds * 0.25 + 5, 10, 120));
        if (control?.RecordingBusy == true) maximumDrain = TimeSpan.FromMinutes(10);
        while (Busy && wait.Elapsed < maximumDrain)
            await Task.Delay(100);
        sessionCancellation?.Cancel();
        if (running is not null) await running;
    }

    public void SetPlaybackError(string message) =>
        Detail = "El reproductor de Windows no pudo abrir este clip: " + message + ". Puedes abrirlo con el reproductor externo.";

    public void ChooseFolder(string folder) => Destination = folder;

    public void ApplyQualityPreset(string preset)
    {
        if (Busy) return;
        switch (preset)
        {
            case "ultra":
                SelectedEncoder = Encoders[0]; // auto hardware
                SelectedAudio = AudioModes.Single(a => a.Value == "system");
                SelectedCaptureFormat = CaptureFormats.Single(f => f.Value == "0x0");
                SelectedFps = 60;
                BitrateMbps = 65;
                BufferSeconds = 60;
                ClipSeconds = 30;
                Detail = "Perfil Ultra aplicado: Nativa · 60 FPS · 65 Mbps · Auto HW · Todo el audio del PC (256 kbps).";
                break;
            case "balanced":
                SelectedEncoder = Encoders[0];
                SelectedAudio = AudioModes.Single(a => a.Value == "process");
                SelectedCaptureFormat = CaptureFormats.Single(f => f.Value == "1920x1080");
                SelectedFps = 60;
                BitrateMbps = 20;
                BufferSeconds = 60;
                ClipSeconds = 30;
                Detail = "Perfil Equilibrado aplicado: 1080p · 60 FPS · 20 Mbps · Auto HW · Audio del juego.";
                break;
            default: // "max"
                SelectedEncoder = Encoders[0];
                SelectedAudio = AudioModes.Single(a => a.Value == "process");
                SelectedCaptureFormat = CaptureFormats.Single(f => f.Value == "0x0");
                SelectedFps = 60;
                BitrateMbps = 50;
                BufferSeconds = 60;
                ClipSeconds = 30;
                Detail = "Perfil Máxima calidad aplicado: Nativa · 60 FPS · 50 Mbps · Auto HW · Audio del juego (256 kbps).";
                break;
        }
    }

    public void RevealInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        _ = Task.Run(() =>
        {
            try
            {
                if (System.IO.File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{System.IO.Path.GetFullPath(path)}\"") { UseShellExecute = true });
                else if (System.IO.Directory.Exists(path))
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch { }
        });
    }

    private void SafeOpen(string path)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (!System.IO.File.Exists(path) && !System.IO.Directory.Exists(path))
                    throw new System.IO.FileNotFoundException("La ubicación todavía no existe.");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { Detail = ex.Message; }
        });
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
