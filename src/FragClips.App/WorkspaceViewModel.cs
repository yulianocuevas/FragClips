using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows.Input;
using FragClips.Core.Editing;
using FragClips.Core.Updates;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Replay;
using FragClips.EngineHost.Updates;
using FragClips.Infrastructure;

namespace FragClips.App;

internal sealed record TimelineItem(EditSegment Segment)
{
    public string Name => Path.GetFileName(Segment.Path);
    public string Summary => $"{Segment.In:0.###} → {Segment.Out:0.###} s · {Segment.Duration:0.###} s · vol {(int)Math.Round(Segment.Volume * 100)}%"
        + (Segment.MuteVoice ? " · sin voz" : "");
}

internal sealed partial class MainViewModel
{
    private LibraryStore? library;
    private Task libraryWork = Task.CompletedTask, autosaveWork = Task.CompletedTask;
    private bool libraryLoading, exporting;
    private string libraryStatus = "Cargando biblioteca…", search = "", clipName = "";
    private string editorStatus = "Añade clips desde la biblioteca para comenzar.", trimIn = "0", trimOut = "0", clipVolume = "1", splitAt = "0";
    private double clipVolumeValue = 1.0, musicVolumeValue = 0.5;
    private bool favoritesOnly, muteSegmentVoice;
    private LibraryEntry? selectedLibraryClip;
    private TimelineItem? selectedSegment;
    private readonly EditHistory history = new();
    private CancellationTokenSource? exportCancellation;
    private Task? exportWork;
    private EditProject? recovery;
    private readonly CancellationTokenSource workspaceCancellation = new();
    private CancellationTokenSource? searchDebounce;
    private long searchGeneration;
    private string updateRepository = GitHubReleaseParser.DefaultRepository;
    private bool autoCheckUpdates = true, checkingUpdates, downloadingUpdate;
    private double updateProgress;
    private string updateStatus = "Listo para comprobar actualizaciones desde github.com/yulianocuevas/FragClips.";
    private UpdateRelease? availableUpdate;

    public event Action? ProjectChanged;
    public event Action<UpdateRelease>? UpdateDiscovered;
    public event Func<Task>? ShutdownForUpdateRequested;

    public string CurrentVersionText { get; } = ReadAppVersion();
    public string CurrentVersionBadge => "v" + CurrentVersionText;
    public string UpdateRepository
    {
        get => updateRepository;
        set { if (updateRepository == value) return; updateRepository = value; Changed(); QueueCaptureSettingsSave(); }
    }
    public bool AutoCheckUpdates
    {
        get => autoCheckUpdates;
        set { if (autoCheckUpdates == value) return; autoCheckUpdates = value; Changed(); QueueCaptureSettingsSave(); }
    }
    public bool CheckingUpdates
    {
        get => checkingUpdates;
        private set { if (checkingUpdates == value) return; checkingUpdates = value; Changed(); Changed(nameof(CanCheckUpdates)); Changed(nameof(UpdateBusy)); }
    }
    public bool DownloadingUpdate
    {
        get => downloadingUpdate;
        private set { if (downloadingUpdate == value) return; downloadingUpdate = value; Changed(); Changed(nameof(CanCheckUpdates)); Changed(nameof(CanInstallUpdate)); Changed(nameof(UpdateBusy)); Changed(nameof(CanEdit)); Changed(nameof(CanConfigure)); Changed(nameof(CanOrganizeStorage)); CommandManager.InvalidateRequerySuggested(); }
    }
    public bool UpdateBusy => CheckingUpdates || DownloadingUpdate;
    public bool CanCheckUpdates => !CheckingUpdates && !DownloadingUpdate;
    public bool CanInstallUpdate => !DownloadingUpdate && AvailableUpdate?.InstallerUrl is not null
        && AvailableUpdate.ExpectedSha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit);
    public double UpdateProgress { get => updateProgress; private set { updateProgress = value; Changed(); } }
    public string UpdateStatus { get => updateStatus; private set { updateStatus = value; Changed(); } }
    public UpdateRelease? AvailableUpdate
    {
        get => availableUpdate;
        private set
        {
            availableUpdate = value;
            Changed();
            Changed(nameof(HasAvailableUpdate));
            Changed(nameof(CanInstallUpdate));
            Changed(nameof(AvailableUpdateTitle));
            Changed(nameof(AvailableUpdateSummary));
        }
    }
    public bool HasAvailableUpdate => AvailableUpdate is not null;
    public string AvailableUpdateTitle => AvailableUpdate is null ? "" : $"Versión v{AvailableUpdate.Version} disponible";
    public string AvailableUpdateSummary
    {
        get
        {
            if (AvailableUpdate is null) return "";
            var sizeMb = AvailableUpdate.InstallerBytes > 0
                ? $"{AvailableUpdate.InstallerBytes / (1024.0 * 1024.0):0.#} MB · "
                : "";
            var hashNote = AvailableUpdate.ExpectedSha256 is not null ? "Se verificará SHA-256 al descargar" : "Descarga HTTPS oficial de GitHub";
            return $"{sizeMb}{hashNote}";
        }
    }

    private static string ReadAppVersion()
    {
        var attr = typeof(MainViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(attr)) return "0.1.0-alpha";
        var plus = attr.IndexOf('+');
        return plus > 0 ? attr[..plus] : attr;
    }

    public ObservableCollection<LibraryEntry> LibraryClips { get; } = [];
    public ObservableCollection<TimelineItem> Timeline { get; } = [];

    public Choice[] SortChoices { get; } =
    [
        new("Más recientes", "recent"),
        new("Mayor duración", "duration"),
        new("Mayor tamaño", "size"),
        new("Nombre A–Z", "name")
    ];
    private Choice? selectedSort;
    public Choice SelectedSort
    {
        get => selectedSort ?? SortChoices[0];
        set
        {
            if (Equals(selectedSort, value)) return;
            selectedSort = value;
            Changed();
            _ = SearchLibraryAsync();
        }
    }

    public LibraryEntry? SelectedLibraryClip
    {
        get => selectedLibraryClip;
        set
        {
            selectedLibraryClip = value;
            ClipName = value?.Name ?? "";
            Changed();
            Changed(nameof(HasSelectedLibraryClip));
            Changed(nameof(HasPlayableLibraryClip));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool HasSelectedLibraryClip => SelectedLibraryClip is not null;
    public bool HasPlayableLibraryClip => SelectedLibraryClip is { Missing: false };

    public string ClipName { get => clipName; set { clipName = value; Changed(); } }
    public string Search
    {
        get => search;
        set
        {
            if (search == value) return;
            search = value;
            Changed();
            Changed(nameof(HasSearchText));
            ScheduleDebouncedSearch();
        }
    }
    public bool HasSearchText => !string.IsNullOrEmpty(Search);

    public bool FavoritesOnly { get => favoritesOnly; set { favoritesOnly = value; Changed(); } }
    public string LibraryStatus { get => libraryStatus; private set { libraryStatus = value; Changed(); } }
    public bool LibraryLoading { get => libraryLoading; private set { libraryLoading = value; Changed(); } }
    public string EditorStatus { get => editorStatus; private set { editorStatus = value; Changed(); } }
    public bool Exporting
    {
        get => exporting;
        private set
        {
            exporting = value;
            Changed();
            Changed(nameof(CanEdit));
            Changed(nameof(CanOrganizeStorage));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool CanEdit => !Exporting && !Busy && !DownloadingUpdate && !RecoveringMedia;
    public bool HasRecovery => recovery is not null;
    public bool CanUndo => history.CanUndo;
    public bool CanRedo => history.CanRedo;
    public bool HasSelectedSegment => SelectedSegment is not null;
    public string ProjectSummary =>
        $"{Timeline.Count} {(Timeline.Count == 1 ? "clip" : "clips")} · {history.Current.Duration:0.###} s · {history.Current.Width}×{history.Current.Height} · {history.Current.Fps} FPS";

    public TimelineItem? SelectedSegment
    {
        get => selectedSegment;
        set
        {
            selectedSegment = value;
            TrimIn = value?.Segment.In.ToString("0.###", CultureInfo.CurrentCulture) ?? "0";
            TrimOut = value?.Segment.Out.ToString("0.###", CultureInfo.CurrentCulture) ?? "0";
            clipVolumeValue = value?.Segment.Volume ?? 1.0;
            ClipVolume = clipVolumeValue.ToString("0.##", CultureInfo.CurrentCulture);
            muteSegmentVoice = value?.Segment.MuteVoice ?? false;
            SplitAt = value is null ? "0" : ((value.Segment.In + value.Segment.Out) / 2).ToString("0.###", CultureInfo.CurrentCulture);
            Changed();
            Changed(nameof(HasSelectedSegment));
            Changed(nameof(ClipVolumeValue));
            Changed(nameof(ClipVolumePercent));
            Changed(nameof(MuteSegmentVoice));
        }
    }

    public string TrimIn { get => trimIn; set { trimIn = value; Changed(); } }
    public string TrimOut { get => trimOut; set { trimOut = value; Changed(); } }
    public string ClipVolume
    {
        get => clipVolume;
        set
        {
            clipVolume = value;
            if (TryParseNumber(value, out var parsed) && parsed is >= 0 and <= 2)
            {
                clipVolumeValue = parsed;
                Changed(nameof(ClipVolumeValue));
                Changed(nameof(ClipVolumePercent));
            }
            Changed();
        }
    }
    public double ClipVolumeValue
    {
        get => clipVolumeValue;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0, 2);
            if (Math.Abs(clipVolumeValue - clamped) < 0.001) return;
            clipVolumeValue = clamped;
            clipVolume = clamped.ToString("0.##", CultureInfo.CurrentCulture);
            Changed();
            Changed(nameof(ClipVolume));
            Changed(nameof(ClipVolumePercent));
        }
    }
    public string ClipVolumePercent => $"{(int)Math.Round(clipVolumeValue * 100)}%";
    public bool MuteSegmentVoice
    {
        get => muteSegmentVoice;
        set
        {
            if (muteSegmentVoice == value) return;
            muteSegmentVoice = value;
            Changed();
            if (SelectedSegment is not null && CanEdit) ApplyTrim();
        }
    }

    public string SplitAt { get => splitAt; set { splitAt = value; Changed(); } }
    public string MusicLabel => history.Current.MusicPath is null ? "Sin música adicional" : Path.GetFileName(history.Current.MusicPath);

    private string musicGain = "0.5";
    public string MusicGain
    {
        get => musicGain;
        set
        {
            musicGain = value;
            if (TryParseNumber(value, out var parsed) && parsed is >= 0 and <= 2)
            {
                musicVolumeValue = parsed;
                Changed(nameof(MusicVolumeValue));
                Changed(nameof(MusicVolumePercent));
            }
            Changed();
        }
    }
    public double MusicVolumeValue
    {
        get => musicVolumeValue;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 2), 0, 2);
            if (Math.Abs(musicVolumeValue - clamped) < 0.001) return;
            musicVolumeValue = clamped;
            musicGain = clamped.ToString("0.##", CultureInfo.CurrentCulture);
            Changed();
            Changed(nameof(MusicGain));
            Changed(nameof(MusicVolumePercent));
        }
    }
    public string MusicVolumePercent => $"{(int)Math.Round(musicVolumeValue * 100)}%";

    public Choice[] ExportFormats { get; } =
    [
        new("Horizontal · 1080p", "1920x1080"),
        new("Horizontal · 1440p", "2560x1440"),
        new("Horizontal · 4K (2160p)", "3840x2160"),
        new("Vertical · 1080×1920", "1080x1920"),
        new("Prueba rápida · 720p", "1280x720")
    ];
    private Choice? exportFormat;
    public Choice ExportFormat { get => exportFormat ?? ExportFormats[0]; set { if (Equals(exportFormat, value)) return; exportFormat = value; Changed(); QueueCaptureSettingsSave(); } }

    private int exportFps = 60;
    public int ExportFps { get => exportFps; set { if (exportFps == value) return; exportFps = value; Changed(); QueueCaptureSettingsSave(); } }

    private bool cropToFill;
    public bool CropToFill { get => cropToFill; set { if (cropToFill == value) return; cropToFill = value; Changed(); QueueCaptureSettingsSave(); } }

    private string DataDirectory => paths.DataDirectory;
    public string InternalStoragePath => DataDirectory;
    private Task storageWork = Task.CompletedTask;
    private bool organizingStorage;
    private string storageStatus = "Los clips se organizan en una carpeta por juego dentro del destino. Búfer, miniaturas y diagnósticos se gestionan en los datos internos de FragClips.";
    public string StorageStatus { get => storageStatus; private set { storageStatus = value; Changed(); } }
    public bool CanOrganizeStorage => !Busy && !Exporting && !DownloadingUpdate && !RecoveringMedia && !organizingStorage;

    public Task OrganizeLegacyStorageAsync()
    {
        if (!CanOrganizeStorage) return Task.CompletedTask;
        storageWork = OrganizeAsync();
        return storageWork;
        async Task OrganizeAsync()
        {
            organizingStorage = true; Changed(nameof(CanOrganizeStorage));
            var destination = Destination;
            try
            {
                var result = await Task.Run(() => LegacySessionArchive.ArchiveAsync(destination, DataDirectory, workspaceCancellation.Token));
                StorageStatus = $"{result.MovedFiles} archivos internos archivados. Los clips conservan su ruta."
                    + (result.SkippedSessions > 0 ? " Las sesiones recientes, en uso o no verificables se conservaron." : "");
            }
            catch (OperationCanceledException) { StorageStatus = "Organización detenida; los clips se conservaron."; }
            catch (Exception ex) { StorageStatus = "No se pudo completar la organización: " + ex.Message; }
            finally { organizingStorage = false; Changed(nameof(CanOrganizeStorage)); }
        }
    }

    public void OpenInternalStorage()
    { Directory.CreateDirectory(DataDirectory); SafeOpen(DataDirectory); }
    private string AutosavePath => Path.Combine(DataDirectory, "editor.autosave.fragclips");
    private string FfmpegPath() => paths.Ffmpeg;

    public async Task InitializeCaptureSettingsAsync()
    {
        try
        {
            var hw = await Task.Run(FragClips.EngineHost.Windows.SystemHardwareProbe.Probe);
            HardwareCapabilitySummary = hw.Summary;
            if (hw.Supports120Fps && !FrameRates.Contains(120))
                FrameRates.Add(120);

            var settings = await Task.Run(() => SettingsFiles.LoadResilient(Path.Combine(DataDirectory, "capture.json"), paths.DefaultClips));
            if (settings is not null)
            {
                destination = settings.Destination;
                selectedEncoder = Encoders.FirstOrDefault(e => e.Value == settings.Encoder) ?? Encoders[0];
                selectedAudio = AudioModes.FirstOrDefault(a => a.Value == settings.Audio) ?? AudioModes[0];
                if (settings.Fps == 120 && hw.HasHardwareGpu && !FrameRates.Contains(120))
                    FrameRates.Add(120);
                selectedFps = FrameRates.Contains(settings.Fps) ? settings.Fps : 60;
                clipSeconds = settings.ClipSeconds;
                bufferSeconds = Math.Max(settings.BufferSeconds, Buffers.First(b => b >= clipSeconds));
                selectedCaptureFormat = CaptureFormats.FirstOrDefault(f => f.Value == settings.CaptureFormat) ?? CaptureFormats[0];
                bitrateMbps = settings.BitrateMbps;
                soundFeedback = settings.SoundFeedback;
                minimizeToTray = settings.MinimizeToTray;
                includeMicrophone = settings.IncludeMicrophone;
                updateRepository = string.IsNullOrWhiteSpace(settings.UpdateRepository)
                    ? GitHubReleaseParser.DefaultRepository
                    : settings.UpdateRepository.Trim();
                autoCheckUpdates = settings.AutoCheckUpdates;
                recordingShortcut = settings.RecordingShortcut ?? new FragClips.Core.Input.Shortcut(1, 0x78);
                showCaptureOverlay = settings.ShowCaptureOverlay;
                captureStorageDirectory = settings.CaptureStorageDirectory;
                exportFormat = ExportFormats.FirstOrDefault(f => f.Value == settings.ExportFormat) ?? ExportFormats[0];
                exportFps = FrameRates.Contains(settings.ExportFps) ? settings.ExportFps : 60;
                cropToFill = settings.CropToFill;
                Changed(nameof(CaptureStorageDirectory));
                Changed(nameof(RecordingShortcutLabel));
                Changed(nameof(ShowCaptureOverlay));
                Changed(nameof(Destination));
                Changed(nameof(SelectedEncoder));
                Changed(nameof(SelectedAudio));
                Changed(nameof(SelectedFps));
                Changed(nameof(BufferSeconds));
                Changed(nameof(ClipSeconds));
                Changed(nameof(ClipDurationLabel));
                Changed(nameof(SaveClipButtonLabel));
                Changed(nameof(SelectedCaptureFormat));
                Changed(nameof(BitrateMbps));
                Changed(nameof(SoundFeedback));
                Changed(nameof(MinimizeToTray));
                Changed(nameof(IncludeMicrophone));
                Changed(nameof(UpdateRepository));
                Changed(nameof(AutoCheckUpdates));
                Changed(nameof(ExportFormat));
                Changed(nameof(ExportFps));
                Changed(nameof(CropToFill));
                Changed(nameof(ActiveProfileSummary));
                UpdateStatus = $"Canal oficial: github.com/{updateRepository}";
            }
            await RefreshAudioDevicesAsync(settings?.OutputAudioDevice, settings?.MicrophoneDevice);
        }
        catch (Exception ex) { Detail = "No se cargaron preferencias de captura: " + ex.Message; }
        finally { settingsLoaded = true; }
    }

    private void QueueCaptureSettingsSave()
    {
        if (!settingsLoaded || shuttingDown) return;
        var snapshot = new AppSettings(1, Destination, SelectedEncoder.Value, SelectedAudio.Value,
            SelectedFps, BufferSeconds, ClipSeconds, SelectedCaptureFormat.Value, BitrateMbps,
            SoundFeedback, MinimizeToTray, IncludeMicrophone, UpdateRepository.Trim(), AutoCheckUpdates,
            RecordingShortcut, ShowCaptureOverlay, SelectedOutputDevice.Id, SelectedMicrophoneDevice.Id, captureStorageDirectory,
            ExportFormat.Value, ExportFps, CropToFill);
        var preceding = captureSettingsWork;
        captureSettingsWork = PersistAsync();
        async Task PersistAsync()
        {
            await preceding;
            try { await Task.Run(() => SettingsFiles.Save(Path.Combine(DataDirectory, "capture.json"), snapshot)); }
            catch (Exception ex) { Detail = "No se guardaron preferencias de captura: " + ex.Message; }
        }
    }

    private async Task SaveCaptureSettingsAsync()
    {
        try
        {
            var settings = new AppSettings(1, Destination, SelectedEncoder.Value, SelectedAudio.Value,
                SelectedFps, BufferSeconds, ClipSeconds, SelectedCaptureFormat.Value, BitrateMbps,
                SoundFeedback, MinimizeToTray, IncludeMicrophone, UpdateRepository.Trim(), AutoCheckUpdates,
                RecordingShortcut, ShowCaptureOverlay, SelectedOutputDevice.Id, SelectedMicrophoneDevice.Id, captureStorageDirectory,
                ExportFormat.Value, ExportFps, CropToFill);
            await Task.Run(() => SettingsFiles.Save(Path.Combine(DataDirectory, "capture.json"), settings));
        }
        catch (Exception ex) { Detail = "No se guardaron preferencias de captura: " + ex.Message; }
    }

    public async Task InitializeWorkspaceAsync()
    {
        exportFormat ??= ExportFormats[0];
        selectedSort = SortChoices[0];
        Changed(nameof(SelectedSort));
        try
        {
            // Retain interrupted media until explicitly recovered. Age does not prove a session is abandoned.
            await ScanRecoveryAsync();

            library = await Task.Run(() => new LibraryStore(Path.Combine(DataDirectory, "library.db")));
            recovery = await Task.Run(() => File.Exists(AutosavePath) ? ProjectFiles.Load(AutosavePath) : null);
            Changed(nameof(HasRecovery));
            if (recovery?.Segments.Length > 0)
                EditorStatus = "Hay un proyecto autoguardado. Puedes recuperarlo con Restaurar sesión.";

            await SearchLibraryAsync();

            // Reconcile only our deterministic session/clips directories, never all user videos.
            var legacySaved = await Task.Run(() => Directory.Exists(Destination)
                ? Directory.EnumerateDirectories(Destination, "session-*", SearchOption.TopDirectoryOnly)
                    .Where(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0)
                    .Take(2000)
                    .Where(p => File.Exists(Path.Combine(p, "source.json")))
                    .SelectMany(p => Directory.Exists(Path.Combine(p, "clips"))
                        ? Directory.EnumerateFiles(Path.Combine(p, "clips"), "*.mp4", SearchOption.TopDirectoryOnly)
                        : [])
                    .Where(p => Guid.TryParseExact(Path.GetFileNameWithoutExtension(p), "N", out _))
                    .Take(2000)
                    .ToArray()
                : []);
            var journalSaved = await Task.Run(() => ClipPublicationJournal.ReadCandidates(Path.Combine(DataDirectory, "publications")));
            var saved = legacySaved.Concat(journalSaved).Distinct(StringComparer.OrdinalIgnoreCase);
            var recovered = 0;
            foreach (var path in saved)
            {
                if (shuttingDown) break;
                try
                {
                    if (await Task.Run(() => library.IsIgnored(path) || library.ContainsPath(path))) continue;
                    await ImportOneAsync(path, true);
                    recovered++;
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { LibraryStatus = "Recuperación parcial: " + ex.Message; }
            }
            await SearchLibraryAsync();
            if (recovered > 0) LibraryStatus = $"Se recuperaron {recovered} clips guardados de sesiones anteriores.";
        }
        catch (Exception ex) { LibraryStatus = "Biblioteca no disponible: " + ex.Message; }
    }

    private void ScheduleDebouncedSearch()
    {
        searchDebounce?.Cancel();
        searchDebounce?.Dispose();
        var cts = new CancellationTokenSource();
        searchDebounce = cts;
        _ = RunDebouncedAsync(cts.Token);
        async Task RunDebouncedAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(250, token);
                if (!token.IsCancellationRequested) await SearchLibraryAsync();
            }
            catch (OperationCanceledException) { }
        }
    }

    public void ClearSearch()
    {
        if (string.IsNullOrEmpty(Search)) return;
        Search = "";
    }

    public async Task SearchLibraryAsync()
    {
        if (library is null) return;
        var generation = ++searchGeneration;
        var query = Search;
        var favorites = FavoritesOnly;
        var sort = SelectedSort.Value;
        var selectedId = SelectedLibraryClip?.Id;
        try
        {
            LibraryLoading = true;
            // Missing file check executes in Task.Run (never on the WPF UI thread).
            var entries = await Task.Run(() => library.Search(query, favorites, sort, checkMissing: true));
            if (generation != searchGeneration || shuttingDown) return;
            LibraryClips.Clear();
            foreach (var entry in entries) LibraryClips.Add(entry);
            SelectedLibraryClip = LibraryClips.FirstOrDefault(c => c.Id == selectedId);
            LibraryStatus = $"{entries.Count} clips mostrados"
                + (entries.Count == 1000 ? " · límite de vista: 1000; filtra por nombre" : "");
        }
        catch (Exception ex) { if (generation == searchGeneration) LibraryStatus = ex.Message; }
        finally { if (generation == searchGeneration) LibraryLoading = false; }
    }

    public Task ImportClipsAsync(string[] paths)
    {
        if (paths.Length > 200)
        {
            LibraryStatus = "Importa como máximo 200 archivos por lote.";
            return Task.CompletedTask;
        }
        var preceding = libraryWork;
        libraryWork = ImportBatchAsync();
        return libraryWork;
        async Task ImportBatchAsync()
        {
            await preceding;
            if (library is null) return;
            LibraryLoading = true;
            var imported = 0;
            var failures = new List<string>();
            foreach (var path in paths.Take(200))
            {
                if (shuttingDown) break;
                try { await ImportOneAsync(path, false); imported++; }
                catch (Exception ex) { if (failures.Count < 3) failures.Add(Path.GetFileName(path) + ": " + ex.Message); }
            }
            await SearchLibraryAsync();
            LibraryLoading = false;
            LibraryStatus = $"{imported} medios indexados. " + string.Join(" · ", failures);
        }
    }

    private async Task ImportOneAsync(string path, bool validate)
    {
        if (library is null) return;
        var token = workspaceCancellation.Token;
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var ffmpeg = FfmpegPath();
            var info = await MediaInspector.InspectAsync(ffmpeg, path, token);
            if (validate)
            {
                var check = await ProcessRunner.RunAsync(ffmpeg,
                    ["-v", "error", "-xerror", "-nostdin", "-protocol_whitelist", "file,pipe", "-i", path, "-map", "0", "-f", "null", "NUL"],
                    TimeSpan.FromMinutes(30), token);
                if (check.ExitCode != 0 || check.TimedOut)
                    throw new InvalidDataException("El clip recuperado no se pudo decodificar completamente.");
            }
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).ToLowerInvariant();
            var cache = Path.Combine(DataDirectory, "thumbnails");
            Directory.CreateDirectory(cache);
            var thumbnail = Path.Combine(cache, id + ".png");
            string? image = thumbnail;
            if (!File.Exists(thumbnail))
            {
                var temporary = Path.Combine(cache, id + "-" + Guid.NewGuid().ToString("N") + ".writing.png");
                try
                {
                    await MediaInspector.ThumbnailAsync(ffmpeg, path, temporary, token);
                    File.Move(temporary, thumbnail, false);
                }
                catch (InvalidDataException) { image = null; }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            var filename = Path.GetFileNameWithoutExtension(path);
            var name = Guid.TryParseExact(filename, "N", out _)
                ? "Momento · " + File.GetLastWriteTime(path).ToString("dd MMM HH:mm:ss", CultureInfo.CurrentCulture)
                : filename;
            library.Upsert(new LibraryEntry(id, Path.GetFullPath(path), name, info.Duration, info.Width, info.Height, info.Codec, info.Bytes, false, image));
        });
    }

    private Task IndexPublishedClipAsync(string path) => ImportClipsAsync([path]);

    public async Task RenameClipAsync()
    {
        if (library is null || SelectedLibraryClip is null) return;
        var id = SelectedLibraryClip.Id;
        var name = ClipName;
        try { await Task.Run(() => library.Rename(id, name)); await SearchLibraryAsync(); }
        catch (Exception ex) { LibraryStatus = ex.Message; }
    }

    public async Task FavoriteClipAsync()
    {
        if (library is null || SelectedLibraryClip is null) return;
        var entry = SelectedLibraryClip;
        try { await Task.Run(() => library.SetFavorite(entry.Id, !entry.Favorite)); await SearchLibraryAsync(); }
        catch (Exception ex) { LibraryStatus = ex.Message; }
    }

    public async Task ForgetClipAsync()
    {
        if (library is null || SelectedLibraryClip is null) return;
        var id = SelectedLibraryClip.Id;
        try
        {
            await Task.Run(() => library.Remove(id));
            await SearchLibraryAsync();
            LibraryStatus = "Clip quitado del índice. El archivo original se conserva.";
        }
        catch (Exception ex) { LibraryStatus = ex.Message; }
    }

    public bool PlayLibraryClip()
    {
        if (SelectedLibraryClip is not { Missing: false } clip) return false;
        SelectedClip = new ClipItem(clip.Path, clip.Duration, false);
        Detail = "Medio seleccionado desde la biblioteca.";
        return true;
    }

    public bool AddToProject()
    {
        if (!CanEdit || SelectedLibraryClip is not { Missing: false } entry) return false;
        Edit(() => history.Current with { Segments = [.. history.Current.Segments, new EditSegment(Guid.NewGuid(), entry.Path, 0, Math.Min(entry.Duration, 3600))] });
        return true;
    }

    private void Edit(Func<EditProject> change)
    {
        if (!CanEdit) return;
        try
        {
            history.Apply(change());
            RefreshTimeline();
            QueueAutosave();
            EditorStatus = "Cambio aplicado · originales conservados.";
        }
        catch (Exception ex) { EditorStatus = ex.Message; }
    }

    private void RefreshTimeline()
    {
        var id = SelectedSegment?.Segment.Id;
        Timeline.Clear();
        foreach (var segment in history.Current.Segments) Timeline.Add(new(segment));
        SelectedSegment = Timeline.FirstOrDefault(s => s.Segment.Id == id) ?? Timeline.FirstOrDefault();
        Changed(nameof(ProjectSummary));
        Changed(nameof(MusicLabel));
        Changed(nameof(CanUndo));
        Changed(nameof(CanRedo));
        var project = history.Current;
        ExportFormat = ExportFormats.FirstOrDefault(c => c.Value == $"{project.Width}x{project.Height}") ?? ExportFormats[0];
        ExportFps = project.Fps;
        CropToFill = project.Crop;
        MusicVolumeValue = project.MusicVolume;
        ProjectChanged?.Invoke();
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static double ParseNumber(string text, string fieldName) =>
        TryParseNumber(text, out var value) && double.IsFinite(value)
            ? value
            : throw new ArgumentException($"Valor numérico inválido en {fieldName}. Usa números como 1.5 o 0.8.");

    public void MarkTrimInFromPlayhead(double seconds)
    {
        if (SelectedSegment is null) return;
        TrimIn = Math.Max(0, seconds).ToString("0.###", CultureInfo.CurrentCulture);
        ApplyTrim();
    }

    public void MarkTrimOutFromPlayhead(double seconds)
    {
        if (SelectedSegment is null) return;
        TrimOut = Math.Max(0.05, seconds).ToString("0.###", CultureInfo.CurrentCulture);
        ApplyTrim();
    }

    public void MarkSplitFromPlayhead(double seconds)
    {
        if (SelectedSegment is null) return;
        SplitAt = Math.Max(0.05, seconds).ToString("0.###", CultureInfo.CurrentCulture);
        SplitSegment();
    }

    public void ApplyTrim()
    {
        if (SelectedSegment is not { } selected) return;
        Edit(() => history.Current with
        {
            Segments = history.Current.Segments.Select(s => s.Id == selected.Segment.Id
                ? s with { In = ParseNumber(TrimIn, "Entrada"), Out = ParseNumber(TrimOut, "Salida"), Volume = ParseNumber(ClipVolume, "Volumen del clip"), MuteVoice = MuteSegmentVoice }
                : s).ToArray()
        });
    }

    public void SplitSegment()
    {
        if (SelectedSegment is not { } selected) return;
        Edit(() =>
        {
            var point = ParseNumber(SplitAt, "Punto de división");
            var segment = selected.Segment;
            if (point <= segment.In || point >= segment.Out)
                throw new ArgumentException("Divide dentro del intervalo seleccionado.");
            return history.Current with
            {
                Segments = history.Current.Segments.SelectMany(s => s.Id == segment.Id
                    ? new[] { s with { Out = point }, s with { Id = Guid.NewGuid(), In = point } }
                    : new[] { s }).ToArray()
            };
        });
    }

    public void MoveSegment(int delta)
    {
        if (SelectedSegment is not { } selected) return;
        Edit(() =>
        {
            var list = history.Current.Segments.ToList();
            var index = list.FindIndex(s => s.Id == selected.Segment.Id);
            var next = index + delta;
            if (next < 0 || next >= list.Count) return history.Current;
            var item = list[index];
            list.RemoveAt(index);
            list.Insert(next, item);
            return history.Current with { Segments = list.ToArray() };
        });
    }

    public void RemoveSegment()
    {
        if (SelectedSegment is { } selected)
            Edit(() => history.Current with { Segments = history.Current.Segments.Where(s => s.Id != selected.Segment.Id).ToArray() });
    }

    public void UndoEdit() { if (!CanEdit) return; history.Undo(); RefreshTimeline(); QueueAutosave(); }
    public void RedoEdit() { if (!CanEdit) return; history.Redo(); RefreshTimeline(); QueueAutosave(); }

    public void ApplyExportSettings() => Edit(() =>
    {
        var dimensions = (ExportFormat ?? ExportFormats[0]).Value.Split('x');
        return history.Current with
        {
            Width = int.Parse(dimensions[0], CultureInfo.InvariantCulture),
            Height = int.Parse(dimensions[1], CultureInfo.InvariantCulture),
            Fps = ExportFps,
            Crop = CropToFill,
            MusicVolume = ParseNumber(MusicGain, "Volumen de música")
        };
    });

    public void ChooseMusic(string path) => Edit(() => history.Current with { MusicPath = path });
    public void ClearMusic() => Edit(() => history.Current with { MusicPath = null });

    public async Task SaveProjectAsync(string path)
    {
        var snapshot = history.Current;
        try { await Task.Run(() => ProjectFiles.Save(path, snapshot)); EditorStatus = "Proyecto guardado: " + Path.GetFileName(path); }
        catch (Exception ex) { EditorStatus = ex.Message; }
    }

    public async Task LoadProjectAsync(string path)
    {
        if (!CanEdit) return;
        try
        {
            var project = await Task.Run(() => ProjectFiles.Load(path));
            history.Apply(project);
            RefreshTimeline();
            QueueAutosave();
            EditorStatus = "Proyecto cargado. Los archivos ausentes se informarán al exportar.";
        }
        catch (Exception ex) { EditorStatus = ex.Message; }
    }

    public void RestoreProject()
    {
        if (recovery is null || !CanEdit) return;
        history.Apply(recovery);
        recovery = null;
        Changed(nameof(HasRecovery));
        RefreshTimeline();
        QueueAutosave();
        EditorStatus = "Proyecto autoguardado restaurado.";
    }

    private void QueueAutosave()
    {
        var snapshot = history.Current;
        var preceding = autosaveWork;
        autosaveWork = SaveAsync();
        async Task SaveAsync()
        {
            await preceding;
            try { await Task.Run(() => ProjectFiles.Save(AutosavePath, snapshot)); }
            catch (Exception ex) { EditorStatus = "Autoguardado pendiente: " + ex.Message; }
        }
    }

    public Task<string?> RenderProjectAsync(string? destination)
    {
        if (!CanEdit) return Task.FromResult<string?>(null);
        try
        {
            var dimensions = (ExportFormat ?? ExportFormats[0]).Value.Split('x');
            var project = history.Current with
            {
                Width = int.Parse(dimensions[0], CultureInfo.InvariantCulture),
                Height = int.Parse(dimensions[1], CultureInfo.InvariantCulture),
                Fps = ExportFps,
                Crop = CropToFill,
                MusicVolume = ParseNumber(MusicGain, "Volumen de música")
            };
            project.Validate(true);
            history.Apply(project);
            QueueAutosave();
            Changed(nameof(ProjectSummary));
        }
        catch (Exception ex) { EditorStatus = ex.Message; return Task.FromResult<string?>(null); }

        var task = RenderAsync();
        exportWork = task;
        return task;
        async Task<string?> RenderAsync()
        {
            Exporting = true;
            exportCancellation = new CancellationTokenSource();
            var token = exportCancellation.Token;
            var project = history.Current with { Segments = history.Current.Segments.ToArray() };
            var encoder = SelectedEncoder.Value;
            try
            {
                var target = destination ?? Path.Combine(DataDirectory, "previews", "preview-" + Guid.NewGuid().ToString("N") + ".mp4");
                if (destination is null)
                {
                    await Task.Run(() =>
                    {
                        var directory = Path.GetDirectoryName(target)!;
                        Directory.CreateDirectory(directory);
                        foreach (var old in Directory.EnumerateFiles(directory, "preview-*.mp4", SearchOption.TopDirectoryOnly)
                            .OrderByDescending(File.GetLastWriteTimeUtc).Skip(2))
                        {
                            try { File.Delete(old); if (File.Exists(old + ".export.json")) File.Delete(old + ".export.json"); }
                            catch (IOException) { }
                        }
                    }, token);
                }
                var progress = new Progress<string>(message => EditorStatus = message);
                await Task.Run(async () =>
                {
                    var ffmpeg = FfmpegPath();
                    var (_, available) = await EncoderDiscovery.DiscoverAsync(ffmpeg, token);
                    // Preview skips full post-decode for faster feedback; final MP4 export runs full verification.
                    await ProjectRenderer.ExportAsync(project, ffmpeg, target, encoder, available, token, progress,
                        verifyFullDecode: destination is not null, workingDirectory: Path.Combine(DataDirectory, "exports"));
                }, token);
                EditorStatus = destination is null
                    ? "Vista previa renderizada con el mismo encuadre y mezcla de la exportación."
                    : "MP4 exportado y verificado. Originales conservados.";
                if (destination is not null) await ImportClipsAsync([target]);
                return target;
            }
            catch (OperationCanceledException)
            {
                EditorStatus = "Exportación cancelada. Los originales y archivos publicados se conservaron.";
                return null;
            }
            catch (Exception ex) { EditorStatus = ex.Message; return null; }
            finally
            {
                Exporting = false;
                exportCancellation.Dispose();
                exportCancellation = null;
            }
        }
    }

    public void CancelExport() => exportCancellation?.Cancel();
    public void SetEditorPlaybackError(string error) => EditorStatus = "No se pudo reproducir la vista previa: " + error;
    public void SetEditorMessage(string message) => EditorStatus = message;

    public async Task CheckForUpdatesAsync(bool silent = false)
    {
        if (CheckingUpdates || DownloadingUpdate) return;
        if (string.IsNullOrWhiteSpace(UpdateRepository))
        {
            if (!silent) UpdateStatus = "Escribe tu repositorio de GitHub (por ejemplo: TuUsuario/FragClips).";
            return;
        }
        CheckingUpdates = true;
        UpdateProgress = 0;
        try
        {
            var normalized = GitHubReleaseParser.NormalizeRepositorySlug(UpdateRepository);
            if (!string.Equals(UpdateRepository, normalized, StringComparison.Ordinal))
                UpdateRepository = normalized;
            if (!silent) UpdateStatus = $"Consultando GitHub Releases en {normalized}…";
            var result = await GitHubUpdater.CheckLatestAsync(normalized, CurrentVersionText, workspaceCancellation.Token);
            AvailableUpdate = result.IsUpdateAvailable ? result.Latest : null;
            UpdateStatus = result.Message;
            if (result.IsUpdateAvailable && result.Latest is not null)
                UpdateDiscovered?.Invoke(result.Latest);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!silent) UpdateStatus = "No se pudo comprobar actualizaciones: " + ex.Message;
        }
        finally
        {
            CheckingUpdates = false;
        }
    }

    public async Task DownloadAndInstallUpdateAsync()
    {
        if (AvailableUpdate is not { } release || DownloadingUpdate) return;
        if (Busy || Exporting || RecoveringMedia)
        {
            UpdateStatus = "Detén la captura o espera a que termine la exportación antes de instalar la actualización.";
            return;
        }
        DownloadingUpdate = true;
        UpdateProgress = 0;
        UpdateStatus = $"Descargando {release.InstallerFileName}…";
        try
        {
            var updatesDir = Path.Combine(DataDirectory, "updates");
            var progress = new Progress<double>(pct =>
            {
                UpdateProgress = pct;
                UpdateStatus = pct < 100
                    ? $"Descargando actualización v{release.Version}… {pct:0}%"
                    : "Verificando integridad SHA-256…";
            });
            var msiPath = await GitHubUpdater.DownloadInstallerAsync(release, updatesDir, progress, workspaceCancellation.Token);
            UpdateStatus = "Actualización verificada. Iniciando instalador…";
            GitHubUpdater.LaunchInstaller(msiPath);
            if (ShutdownForUpdateRequested is not null)
                await ShutdownForUpdateRequested.Invoke();
        }
        catch (OperationCanceledException) { UpdateStatus = "Descarga cancelada."; }
        catch (Exception ex) { UpdateStatus = "Error al actualizar: " + ex.Message; }
        finally { DownloadingUpdate = false; }
    }

    public void OpenUpdateReleasePage()
    {
        if (AvailableUpdate is not { } release || !GitHubReleaseParser.IsAllowedHttpsUrl(release.PageUrl)) return;
        try { Process.Start(new ProcessStartInfo(release.PageUrl) { UseShellExecute = true }); }
        catch (Exception ex) { UpdateStatus = "No se pudo abrir el navegador: " + ex.Message; }
    }
}
