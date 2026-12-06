using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;
using FragClips.App;
using FragClips.Core.Editing;
using FragClips.Core.Encoding;
using FragClips.Core.Games;
using FragClips.Core.Input;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Replay;
using FragClips.EngineHost.Windows;
using FragClips.Core.Updates;
using FragClips.EngineHost.Updates;
using FragClips.Infrastructure;

internal static class Program
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 4 && args[0] == "ui")
        {
            var uiRoot = Path.GetFullPath(args[1]);
            if (Directory.Exists(uiRoot)) throw new ArgumentException("La revisión UI exige una carpeta nueva.");
            Directory.CreateDirectory(uiRoot);
            var data = Path.Combine(uiRoot, "data"); Directory.CreateDirectory(data);
            SettingsFiles.Save(Path.Combine(data, "capture.json"), new AppSettings(1, Path.Combine(uiRoot, "clips"), "cpu", "none", 30, 15, 5,
                BitrateMbps: 12, SoundFeedback: false, MinimizeToTray: false, AutoCheckUpdates: false,
                RecordingShortcut: new Shortcut(3, 0x78), ShowCaptureOverlay: true));
            AutomationSettingsFile.Save(Path.Combine(data, "automation.json"), AutomationSettings.Default with { SaveShortcut = new Shortcut(3, 0x79) });
            var app = new System.Windows.Application();
            app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("/FragClips.App;component/Themes/Modern.xaml", UriKind.Relative) });
            var window = new MainWindow(false, new AppPaths(uiRoot, Path.GetFullPath(args[2]), Path.GetFullPath(args[3]), data, Path.Combine(uiRoot, "clips"), IsDiagnostic: true))
                { Title = "FragClips · revisión aislada" };
            app.Run(window); return 0;
        }
        if (args.Length == 3 && args[0] == "archive-legacy")
        {
            var result = LegacySessionArchive.ArchiveAsync(args[1], args[2], CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
            return 0;
        }
        if (args.Length == 3 && args[0] == "render")
            return CheckRenderAsync(args[1], args[2]).GetAwaiter().GetResult();

        var headless = args.Length >= 1 && args[0] == "--headless";
        var cleanAfter = args.Contains("--clean");
        var rootArg = headless ? (args.Length >= 2 ? args[1] : "") : (args.Length >= 1 ? args[0] : "");
        if (string.IsNullOrWhiteSpace(rootArg) || !Path.IsPathFullyQualified(rootArg) || Directory.Exists(rootArg))
            throw new ArgumentException("Carpeta nueva absoluta requerida. Uso: [--headless] <carpeta nueva> [--clean]");

        Directory.CreateDirectory(rootArg);
        var root = rootArg;
        try
        {
            RunCoreAppChecks(root);
            if (!headless) RunDesktopHotkeyChecks();
            return 0;
        }
        finally
        {
            if (cleanAfter && Directory.Exists(root))
            {
                try { Directory.Delete(root, recursive: true); } catch (IOException) { }
            }
        }
    }

    private static void RunCoreAppChecks(string root)
    {
        var settings = new AutomationSettings(1, true, new Shortcut(3, 0x79), [new GameProfile("Fixture", Path.Combine(root, "game.exe"))]);
        var settingsPath = Path.Combine(root, "automation.json");
        AutomationSettingsFile.Save(settingsPath, settings);
        var restored = AutomationSettingsFile.Load(settingsPath);
        Require(restored.Enabled && restored.SaveShortcut == settings.SaveShortcut && restored.Games.SequenceEqual(settings.Games),
            "Preferencias de detección, atajo y rutas de juegos sobreviven reapertura");

        File.WriteAllText(settingsPath, "{\"Version\":999}");
        var rejected = false;
        try { AutomationSettingsFile.Load(settingsPath); } catch (InvalidDataException) { rejected = true; }
        Require(rejected, "Versión desconocida no activa detección ni reemplaza configuración silenciosamente");

        // Verify AppSettings roundtrip including relative filename handling and sound/tray preferences.
        var previousCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(root);
            var appSettings = new AppSettings(1, Path.Combine(root, "clips"), "auto", "process", 60, 60, 30, "1920x1080", 35, SoundFeedback: false, MinimizeToTray: true, ExportFormat: "2560x1440", ExportFps: 60, CropToFill: true);
            SettingsFiles.Save("capture-relative.json", appSettings);
            var loadedSettings = SettingsFiles.Load(Path.Combine(root, "capture-relative.json"));
            Require(loadedSettings is not null && loadedSettings.Fps == 60 && !loadedSettings.SoundFeedback && loadedSettings.MinimizeToTray
                && loadedSettings.ExportFormat == "2560x1440" && loadedSettings.CropToFill,
                "SettingsFiles soporta ruta relativa, escritura atómica y preferencias de sonido/bandeja/editor");

            // Verify LoadResilient preserves valid settings if one unrelated field is invalid.
            var mixedPath = Path.Combine(root, "capture-mixed.json");
            File.WriteAllText(mixedPath, """{"Version":1,"Destination":"clips-rel","Encoder":"nvenc","Audio":"system","Fps":60,"BufferSeconds":60,"ClipSeconds":60,"CaptureFormat":"2560x1440","BitrateMbps":999,"SoundFeedback":false,"MinimizeToTray":false}""");
            var resilient = SettingsFiles.LoadResilient(mixedPath, Path.Combine(root, "fallback"));
            Require(resilient is not null && resilient.Encoder == "nvenc" && resilient.Audio == "system"
                && resilient.CaptureFormat == "2560x1440" && resilient.BitrateMbps == 50 && !resilient.SoundFeedback,
                "LoadResilient conserva ajustes válidos aunque un campo esté fuera de rango");
        }
        finally { Directory.SetCurrentDirectory(previousCwd); }

        // Verify MediaInspector blocks UNC paths including forward-slash bypass (//server/share).
        var uncForwardBlocked = false;
        try { MediaInspector.LocalFile("//attacker/share/video.mp4"); } catch (ArgumentException) { uncForwardBlocked = true; }
        var uncBackBlocked = false;
        try { MediaInspector.LocalFile(@"\\attacker\share\video.mp4"); } catch (ArgumentException) { uncBackBlocked = true; }
        Require(uncForwardBlocked && uncBackBlocked, "MediaInspector rechaza rutas UNC con barras inclinadas o invertidas");

        // Verify GlobalShortcut human-friendly key formatting.
        Require(GlobalShortcut.Display(new Shortcut(1, 0x35)) == "Alt+5" && GlobalShortcut.Display(new Shortcut(2, 0xBB)) == "Ctrl++",
            "GlobalShortcut formatea teclas numéricas y símbolos de forma legible");

        var media = Path.Combine(root, "original.mp4");
        File.WriteAllText(media, "immutable check fixture");
        var library = new LibraryStore(Path.Combine(root, "library.db"));
        var entry = new LibraryEntry("a", media, "Prueba_100%", 5, 960, 540, "h264", 10, false, null);
        library.Upsert(entry);
        library.SetFavorite("a", true);
        library.Rename("a", "Mi 100% clip");
        library.Upsert(entry with { Id = "b", Duration = 6 });
        var reopened = new LibraryStore(Path.Combine(root, "library.db")).Search("100%", true);
        Require(reopened.Count == 1 && reopened[0].Id == "a" && reopened[0].Duration == 6 && reopened[0].Name == "Mi 100% clip" && !reopened[0].Missing,
            "SQLite reabre sin duplicar ni perder favoritos/nombres; búsqueda literal de % y estado Missing");

        var missingPath = Path.Combine(root, "deleted-later.mp4");
        library.Upsert(new LibraryEntry("missing-id", missingPath, "Ausente", 12, 1920, 1080, "h264", 500, false, null));
        var sortedByDuration = library.Search(sort: "duration", checkMissing: true);
        Require(sortedByDuration.Count == 2 && sortedByDuration[0].Id == "missing-id" && sortedByDuration[0].Missing,
            "SQLite ordena por duración y calcula Missing fuera del hilo UI");

        library.Remove("a");
        Require(File.ReadAllText(media) == "immutable check fixture" && library.Search("100%").Count == 0 && library.IsIgnored(media),
            "Quitar del índice conserva el original y no se reimporta en recuperación");

        // Verify orphan reconciliation removes stale .partial.mp4 while preserving confirmed .mp4 clips.
        var orphanSession = Path.Combine(root, "sessions", "session-20260101-000000-deadbeef");
        var orphanClips = Path.Combine(orphanSession, "clips");
        Directory.CreateDirectory(orphanClips);
        var stalePartial = Path.Combine(orphanClips, "abc.partial.mp4");
        var confirmedClip = Path.Combine(orphanClips, "0123456789abcdef0123456789abcdef.mp4");
        File.WriteAllText(stalePartial, "partial");
        File.WriteAllText(confirmedClip, "confirmed");
        File.SetLastWriteTimeUtc(stalePartial, DateTime.UtcNow.AddMinutes(-10));
        var cleaned = ReplayStore.ReconcileOrphans(Path.Combine(root, "sessions"));
        Require(cleaned == 0 && File.Exists(stalePartial) && File.Exists(confirmedClip),
            "ReconcileOrphans conserva medios interrumpidos para recuperación y clips confirmados");

        var history = new EditHistory();
        var project = EditProject.Empty with { Segments = [new EditSegment(Guid.NewGuid(), media, 1, 5)] };
        history.Apply(project);
        history.Apply(project with { Segments = [project.Segments[0] with { Out = 3 }] });
        history.Undo();
        Require(history.Current.Duration == 4, "Deshacer restaura el recorte anterior");
        history.Redo();
        var projectPath = Path.Combine(root, "edit.fragclips");
        ProjectFiles.Save(projectPath, history.Current);
        Require(ProjectFiles.Load(projectPath).Duration == 2 && File.ReadAllText(media) == "immutable check fixture",
            "Proyecto guarda/reabre recorte sin modificar medio");

        var model = new MainViewModel(new AppPaths(root, "unused-ffmpeg", "unused-native", Path.Combine(root, "appdata"), Path.Combine(root, "saved")));
        var diagnosticModel = new MainViewModel(new AppPaths(root, "unused-ffmpeg", "unused-native", Path.Combine(root, "diagnostic"), Path.Combine(root, "saved"), IsDiagnostic: true));
        diagnosticModel.RunAtStartup = true;
        Require(diagnosticModel.IsDiagnostic && !diagnosticModel.RunAtStartup,
            "La copia de pruebas se identifica explícitamente y no puede cambiar el inicio de Windows");
        var intervalBox = new ComboBox { SelectedValuePath = "Seconds" };
        BindingOperations.SetBinding(intervalBox, ItemsControl.ItemsSourceProperty, new Binding(nameof(MainViewModel.IntervalChoices)) { Source = model });
        BindingOperations.SetBinding(intervalBox, System.Windows.Controls.Primitives.Selector.SelectedValueProperty,
            new Binding(nameof(MainViewModel.ClipSeconds)) { Source = model, Mode = BindingMode.TwoWay });
        model.BufferSeconds = 600;
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Require(intervalBox.SelectedValue is int selected && selected == 30,
            "Cambiar el historial conserva la duración visible del clip en el binding WPF");
        Require(model.SelectedFps == 60 && model.BitrateMbps == 50 && model.SelectedAudio.Value == "process" && !model.IncludeMicrophone,
            "Valores iniciales priorizan máxima calidad (60 FPS, 50 Mbps, audio del juego y micrófono desactivado por privacidad)");
        model.ClipSeconds = 600;
        model.BufferSeconds = 30;
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
        Require(model.ClipSeconds == 30 && intervalBox.SelectedValue is int lowered && lowered == 30,
            "Reducir el historial ajusta la duración visible sin dejar el selector vacío");
        model.ClipSeconds = 600;
        Require(model.BufferSeconds == 600, "Elegir un clip largo antes de capturar amplía automáticamente su historial");

        // Verify PcGameDiscovery picks real Call of Duty executable over launcher/helper/uninstaller files.
        var fakeGamesRoot = Path.Combine(root, "FakeGames");
        var codRetail = Path.Combine(fakeGamesRoot, "Call of Duty", "_retail_");
        Directory.CreateDirectory(codRetail);
        File.WriteAllBytes(Path.Combine(fakeGamesRoot, "Call of Duty", "Call of Duty Launcher.exe"), new byte[400 * 1024]);
        File.WriteAllBytes(Path.Combine(codRetail, "bootstrapper.exe"), new byte[500 * 1024]);
        File.WriteAllBytes(Path.Combine(codRetail, "cod.exe"), new byte[300 * 1024]);
        var discovered = PcGameDiscovery.DiscoverInFolder(fakeGamesRoot);
        Require(discovered.Count == 1
            && discovered[0].Name == "Call of Duty"
            && Path.GetFileName(discovered[0].Executable).Equals("cod.exe", StringComparison.OrdinalIgnoreCase),
            "PcGameDiscovery detecta cod.exe sobre launchers/bootstrappers al explorar carpetas");

        var dotnetHost = Path.Combine(root, "tools with spaces", "dotnet.exe");
        var appDll = Path.Combine(root, "app with spaces", "FragClips.App.dll");
        var appExe = Path.ChangeExtension(appDll, ".exe");
        Require(WindowsStartup.BuildCommand(dotnetHost, appDll) == $"\"{dotnetHost}\" \"{appDll}\" --background"
            && WindowsStartup.BuildCommand(appExe, appDll) == $"\"{appExe}\" --background",
            "Inicio automático conserva la DLL al usar dotnet y cita rutas con espacios sin escribir en el registro");

        var receiptDirectory = Path.Combine(root, "publications");
        var savedClip = Path.Combine(root, "flat clips", "Mi_juego_2026-12-05_12-30-00.mp4");
        Directory.CreateDirectory(Path.GetDirectoryName(savedClip)!);
        var receipt = new ClipPublicationReceipt(1, Guid.NewGuid(), savedClip, 4, null);
        ClipPublicationJournal.WriteAsync(receiptDirectory, receipt, CancellationToken.None).GetAwaiter().GetResult();
        Require(ClipPublicationJournal.ReadCandidates(receiptDirectory).Count == 0,
            "Un intento interrumpido antes de publicar el MP4 no aparece como clip recuperado");
        File.WriteAllText(savedClip, "clip");
        Require(ClipPublicationJournal.ReadCandidates(receiptDirectory).SequenceEqual([savedClip]),
            "El recibo recupera un MP4 con nombre legible fuera de session/clips, sin recorrer videos ajenos");
        File.WriteAllText(Path.Combine(receiptDirectory, Guid.NewGuid().ToString("N") + ".json"), "{invalid");
        File.WriteAllText(savedClip, "changed length");
        Require(ClipPublicationJournal.ReadCandidates(receiptDirectory).Count == 0,
            "Recibos truncados y archivos de tamaño distinto no se ofrecen para recuperación");
        Require(library.ContainsPath(missingPath) && !library.ContainsPath(Path.Combine(root, "not-indexed.mp4")),
            "La recuperación consulta rutas indexadas directamente, sin depender de la vista de 1000 clips");

        var legacyRoot = Path.Combine(root, "old-videos", "session-20260101-000000-12345678");
        var legacyClip = Path.Combine(legacyRoot, "clips", Guid.NewGuid().ToString("N") + ".mp4");
        var legacySegment = Path.Combine(legacyRoot, "buffer", "segment-000001.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyClip)!);
        Directory.CreateDirectory(Path.GetDirectoryName(legacySegment)!);
        File.WriteAllText(legacyClip, "original saved clip");
        File.WriteAllText(legacySegment, "internal segment");
        var legacySource = Path.Combine(legacyRoot, "source.json");
        File.WriteAllText(legacySource, "{\"protocolVersion\":4,\"backend\":\"WindowsGraphicsCapture\"}");
        File.SetLastWriteTimeUtc(legacySource, DateTime.UtcNow.AddMinutes(-10));
        File.SetLastWriteTimeUtc(legacySegment, DateTime.UtcNow.AddMinutes(-10));
        var legacyData = Path.Combine(root, "internal-data");
        using (var locked = new FileStream(legacySegment, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var blockedArchive = LegacySessionArchive.ArchiveAsync(Path.GetDirectoryName(legacyRoot)!, legacyData, CancellationToken.None).GetAwaiter().GetResult();
            Require(blockedArchive.MovedFiles == 0 && blockedArchive.SkippedSessions == 1 && File.Exists(legacySource),
                "Organizar conserva intacta una sesión con archivos en uso");
        }
        var archived = LegacySessionArchive.ArchiveAsync(Path.GetDirectoryName(legacyRoot)!, legacyData, CancellationToken.None).GetAwaiter().GetResult();
        Require(archived.MovedFiles == 2 && !Directory.Exists(Path.Combine(legacyRoot, "buffer"))
            && File.ReadAllText(legacyClip) == "original saved clip"
            && ClipPublicationJournal.ReadCandidates(Path.Combine(legacyData, "publications")).Contains(legacyClip),
            "Organizar mueve solo archivos internos a AppData y conserva ruta, contenido y recuperación de los clips antiguos");

        var stagingRoot = Path.Combine(Path.GetTempPath(), "FragClips-publisher-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stagingRoot);
        try
        {
            var staged = Path.Combine(stagingRoot, "ready.mp4");
            var published = Path.Combine(root, "published.mp4");
            var content = Enumerable.Range(0, 65536).Select(i => (byte)(i % 251)).ToArray();
            File.WriteAllBytes(staged, content);
            MediaPublisher.PublishAsync(staged, published, CancellationToken.None).GetAwaiter().GetResult();
            Require(File.ReadAllBytes(published).SequenceEqual(content) && !File.Exists(staged)
                && !Directory.EnumerateFiles(root, "*.publishing").Any(),
                "Publicación desde temporales internos a la carpeta de clips conserva bytes y retira la copia provisional");
            File.WriteAllText(staged, "keep source");
            var overwriteBlocked = false;
            try { MediaPublisher.PublishAsync(staged, published, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (IOException) { overwriteBlocked = true; }
            Require(overwriteBlocked && File.ReadAllText(staged) == "keep source" && File.ReadAllBytes(published).SequenceEqual(content),
                "Publicación no sobrescribe clips existentes ni elimina el origen si se rechaza");
        }
        finally { Directory.Delete(stagingRoot, recursive: true); }

        var unverified = new UpdateRelease("v9.0.0", new SemanticVersion(9, 0, 0, null), "Test", "",
            "https://github.com/example/test/releases/tag/v9.0.0", "https://github.com/example/test/releases/download/v9.0.0/test.msi",
            "test.msi", 1, null, null);
        var rejectedUpdate = false;
        try { GitHubUpdater.DownloadInstallerAsync(unverified, Path.Combine(root, "updates"), null, CancellationToken.None).GetAwaiter().GetResult(); }
        catch (InvalidDataException) { rejectedUpdate = true; }
        Require(rejectedUpdate && !Directory.Exists(Path.Combine(root, "updates")),
            "No se descarga ni ejecuta una actualización sin hash SHA-256 válido");

        // Instantiate the actual views with the shipped theme, without opening the capture window or loading user settings.
        var application = System.Windows.Application.Current ?? new System.Windows.Application();
        application.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/FragClips.App;component/Themes/Modern.xaml", UriKind.Absolute)
        });
        var editorView = new FragClips.App.Views.EditorView { DataContext = model };
        editorView.ResetPreview();
        Require(!((StackPanel)editorView.FindName("PreviewMarkActions")).IsEnabled
            && !((Slider)editorView.FindName("PreviewSeekSlider")).IsEnabled,
            "La vista real del editor carga sus recursos y deshabilita marcas y cursor sin una vista previa válida");
        _ = new FragClips.App.Views.SettingsView { DataContext = model };
        var contrastButton = new Button { Style = (System.Windows.Style)application.Resources["PrimaryButton"] };
        var contrastHost = new System.Windows.Window { Content = contrastButton };
        var ordinaryForeground = contrastButton.Foreground;
        AccessibilityTheme.Apply(application.Resources, true);
        Require(contrastButton.Foreground is System.Windows.Media.SolidColorBrush foregroundBrush && foregroundBrush.Color == System.Windows.SystemColors.HighlightTextColor &&
            contrastButton.Background is System.Windows.Media.SolidColorBrush backgroundBrush && backgroundBrush.Color == System.Windows.SystemColors.HighlightColor &&
            application.Resources["Canvas"] == System.Windows.SystemColors.WindowBrush &&
            application.Resources["SelectionSurface"] == System.Windows.SystemColors.WindowBrush &&
            application.Resources["Accent"] == System.Windows.SystemColors.HighlightBrush,
            "El contraste de Windows actualiza recursos dinámicos y texto de botones sin cambiar ajustes del sistema");
        AccessibilityTheme.Apply(application.Resources, false);
        Require(contrastButton.Foreground == ordinaryForeground, "Salir del contraste restaura la identidad visual anterior");
        contrastHost.Content = null;
        Require(model.CanOrganizeStorage && model.InternalStoragePath == Path.Combine(root, "appdata"),
            "Ajustes carga el panel de almacenamiento interno sin cambiar el destino de los clips");
        var lockedMetadata = Path.Combine(root, "native-source.json");
        File.WriteAllText(lockedMetadata, "{\"protocolVersion\":4}");
        var metadataWriter = new FileStream(lockedMetadata, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var releaseMetadata = Task.Run(async () => { await Task.Delay(100); metadataWriter.Dispose(); });
        using (var metadata = NativeMetadata.ReadAsync(lockedMetadata, CancellationToken.None).GetAwaiter().GetResult())
            Require(metadata.RootElement.GetProperty("protocolVersion").GetInt32() == 4,
                "El arranque espera un bloqueo transitorio de metadatos sin fallar la sesión");
        releaseMetadata.GetAwaiter().GetResult();
    }

    private static void RunDesktopHotkeyChecks()
    {
        using var target = new HwndSource(new HwndSourceParameters("FragClips shortcut test") { WindowStyle = 0 });
        using var blocker = new HwndSource(new HwndSourceParameters("FragClips shortcut blocker") { WindowStyle = 0 });
        var first = new Shortcut(7, 0x75);
        var occupied = new Shortcut(7, 0x76);
        var replacement = new Shortcut(7, 0x77);
        using (var shortcut = new GlobalShortcut(target.Handle, () => throw new Exception("No se debe inyectar entrada en este check.")))
        {
            Require(shortcut.TryAssign(first, out var firstMessage), "Windows registra atajo global de prueba: " + firstMessage);
            if (!RegisterHotKey(blocker.Handle, 1, occupied.Modifiers | 0x4000, occupied.Key))
                throw new Exception("Atajo de prueba ocupado por software externo; no se pudo preparar colisión.");
            try
            {
                Require(!shortcut.TryAssign(occupied, out _), "Colisión de Windows se rechaza sin reemplazar el atajo anterior");
                var stole = RegisterHotKey(blocker.Handle, 2, first.Modifiers | 0x4000, first.Key);
                if (stole) UnregisterHotKey(blocker.Handle, 2);
                Require(!stole, "Atajo anterior sigue registrado después del rechazo");
                Require(shortcut.TryAssign(replacement, out _), "Se puede reasignar a una combinación libre");
                var released = RegisterHotKey(blocker.Handle, 3, first.Modifiers | 0x4000, first.Key);
                if (released) UnregisterHotKey(blocker.Handle, 3);
                Require(released, "Reasignar libera la combinación anterior");
            }
            finally { UnregisterHotKey(blocker.Handle, 1); }
        }
        var disposed = RegisterHotKey(blocker.Handle, 4, replacement.Modifiers | 0x4000, replacement.Key);
        if (disposed) UnregisterHotKey(blocker.Handle, 4);
        Require(disposed, "Cerrar el controlador libera el atajo global");
    }

    private static async Task<int> CheckRenderAsync(string ffmpeg, string root)
    {
        if (!Path.IsPathFullyQualified(root) || Directory.Exists(root))
            throw new ArgumentException("Carpeta de render nueva requerida.");
        Directory.CreateDirectory(root);
        var a = Path.Combine(root, "silent.mp4");
        var b = Path.Combine(root, "sound.mp4");
        var music = Path.Combine(root, "music.wav");
        async Task Create(string[] arguments)
        {
            var result = await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-v", "error", "-nostdin", "-n", .. arguments], TimeSpan.FromSeconds(60), CancellationToken.None);
            Require(result.ExitCode == 0 && !result.TimedOut, "Fuente sintética creada: " + result.Error);
        }
        await Create(["-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30:duration=2", "-an", "-c:v", "libopenh264", "-b:v", "1M", a]);
        await Create(["-f", "lavfi", "-i", "testsrc2=size=640x360:rate=60:duration=3", "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=48000:duration=3", "-c:v", "libopenh264", "-b:v", "2M", "-c:a", "aac", "-shortest", b]);
        await Create(["-f", "lavfi", "-i", "sine=frequency=220:sample_rate=48000:duration=1", music]);
        var hashes = new[] { a, b, music }.Select(p => System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))).ToArray();
        var compiled = await EncoderProbe.ListEncodersAsync(ffmpeg, CancellationToken.None);
        var available = EncodingCapabilities.Discover([], compiled);
        var project = new EditProject(1, 640, 360, 30, [new(Guid.NewGuid(), a, 0.5, 1.5), new(Guid.NewGuid(), b, 0.2, 1.7, 0.8)], music, 0.25);
        var result = await ProjectRenderer.ExportAsync(project, ffmpeg, Path.Combine(root, "horizontal.mp4"), "cpu", available, CancellationToken.None);
        Require(result.Frames == 75 && Math.Abs(result.Duration - 2.5) < 0.001, "Concatena medios con tamaños/FPS/audio distintos, recortes y música en bucle");
        var vertical = await ProjectRenderer.ExportAsync(project with { Width = 360, Height = 640, Fps = 60, Crop = true, MusicPath = null }, ffmpeg, Path.Combine(root, "vertical.mp4"), "cpu", available, CancellationToken.None);
        Require(vertical.Frames == 150, "Exportación vertical con recorte centrado y 60 FPS normalizados");
        var recoveryData = Path.Combine(root, "recovery-data");
        await ClipPublicationJournal.WriteAsync(Path.Combine(recoveryData, "publications"),
            new ClipPublicationReceipt(1, Guid.NewGuid(), result.Path, new FileInfo(result.Path).Length, result.Sha256), CancellationToken.None);
        var recoveryModel = new MainViewModel(new AppPaths(root, ffmpeg, "unused-native", recoveryData, Path.Combine(root, "different-destination")));
        await recoveryModel.InitializeWorkspaceAsync();
        Require(recoveryModel.LibraryClips.Count == 1 && recoveryModel.LibraryClips[0].Path == result.Path,
            "Reabrir la app recupera e indexa el clip publicado aunque el destino actual haya cambiado");
        await recoveryModel.InitializeWorkspaceAsync();
        Require(recoveryModel.LibraryClips.Count == 1, "Reconciliar otra vez no duplica el clip ni repite su publicación");
        new LibraryStore(Path.Combine(recoveryData, "library.db")).Remove(recoveryModel.LibraryClips[0].Id);
        await recoveryModel.InitializeWorkspaceAsync();
        Require(recoveryModel.LibraryClips.Count == 0 && File.Exists(result.Path),
            "La recuperación respeta quitar del índice y conserva el MP4 original");
        await recoveryModel.ShutdownAsync();
        var bytes = File.ReadAllBytes(result.Path);
        var refused = false;
        try { await ProjectRenderer.ExportAsync(project, ffmpeg, result.Path, "cpu", available, CancellationToken.None); } catch (ArgumentException) { refused = true; }
        Require(refused && bytes.SequenceEqual(File.ReadAllBytes(result.Path)), "Exportar rechaza sobrescritura y conserva el MP4 existente");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var cancelled = false;
        var cancelledPath = Path.Combine(root, "cancelled.mp4");
        try { await ProjectRenderer.ExportAsync(project, ffmpeg, cancelledPath, "cpu", available, cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
        Require(cancelled && !File.Exists(cancelledPath), "Cancelación no publica un archivo incompleto");
        Require(new[] { a, b, music }.Select((p, i) => hashes[i].SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)))).All(s => s),
            "Originales de video y audio permanecen idénticos tras recortar, mezclar, exportar y cancelar");
        Require(!Directory.EnumerateDirectories(root, ".fragclips-export-*").Any(), "Trabajos provisionales de exportación liberados");
        return 0;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception("FAIL: " + message);
        Console.WriteLine("PASS: " + message);
    }
}
