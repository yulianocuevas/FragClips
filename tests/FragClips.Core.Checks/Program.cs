using FragClips.Core.Encoding;
using FragClips.Core.Capture;
using FragClips.Core.Editing;
using FragClips.Core.Replay;
using FragClips.Core.Games;
using FragClips.Core.Input;
using FragClips.Core.Updates;

// Dependency-free executable checks of selection/privacy policy, not hardware certification.
var count = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
    count++;
}
GraphicsAdapter Adapter(uint vendor, bool software = false) => new(0, "Fixture", vendor, 1, 0, software);
var compiled = EncodingCapabilities.Candidates.Select(c => c.EncoderName).ToHashSet(StringComparer.Ordinal);
var mixed = EncodingCapabilities.Discover([Adapter(0x10DE), Adapter(0x1002), Adapter(0x8086)], compiled);
Check(mixed.All(e => e.Status == ProbeStatus.NotTested), "Tres fabricantes presentes siguen sin verificarse hasta encode real");
Check(EncodingCapabilities.SelectVerified(mixed, true) is null, "La enumeración no autoriza seleccionar un encoder");
var withoutGpu = EncodingCapabilities.Discover([], compiled);
Check(withoutGpu.Count(e => e.Status == ProbeStatus.NotPresent) == 3, "Sin GPU no se afirma soporte hardware");
Check(withoutGpu.Single(e => !e.Candidate.IsHardware).Status == ProbeStatus.NotTested, "CPU se ofrece como candidato explícito");
var softwareAdapter = EncodingCapabilities.Discover([Adapter(0x10DE, software: true)], compiled);
Check(softwareAdapter[0].Status == ProbeStatus.NotPresent, "Un adaptador software no habilita NVENC");
var noBuild = EncodingCapabilities.Discover([Adapter(0x8086)], new HashSet<string>());
Check(noBuild[2].Status == ProbeStatus.NotCompiled, "Driver/fabricante sin encoder compilado no habilita QSV");
var passedCpu = withoutGpu.Select(e => !e.Candidate.IsHardware ? e with { Status = ProbeStatus.Passed } : e).ToArray();
Check(EncodingCapabilities.SelectVerified(passedCpu, false) is null, "Nunca activar CPU sin política que lo permita");
Check(EncodingCapabilities.SelectVerified(passedCpu, true)?.Provider == EncoderProvider.Software, "CPU verificada se permite al solicitarlo");
var failures = mixed.Select(e => e with { Status = ProbeStatus.Failed }).ToArray();
Check(EncodingCapabilities.SelectVerified(failures, true) is null, "Fallo de driver o sesión no se transforma en compatibilidad");
var verified = mixed.Select(e => e with { Status = ProbeStatus.Passed }).Reverse().ToArray();
Check(EncodingCapabilities.SelectVerified(verified, true)?.IsHardware == true, "Preferir hardware verificado sobre CPU");
Check(Adapter(0xFFFF).Vendor == GpuVendor.Unknown, "Fabricante desconocido se conserva sin prometer backend");
Check(EncodingCapabilities.Discover([Adapter(0xFFFF)], compiled).Take(3).All(e => e.Status == ProbeStatus.NotPresent), "GPU desconocida no se asocia a un fabricante distinto");
void Rejects(CaptureRequest request, string name)
{
    try { request.Validate(); }
    catch (ArgumentException) { Check(true, name); return; }
    throw new InvalidOperationException("FAIL: " + name);
}
var fixture = new CaptureRequest(CaptureSourceKind.Fixture, 0, CaptureAudioMode.Process, false, "auto", 5, 60);
fixture.Validate();
Check(true, "Fixture permite solo su propia ventana/audio sin activar micrófono");
Rejects(fixture with { Audio = CaptureAudioMode.System }, "Fixture no amplía audio a todo el sistema");
Rejects(fixture with { Microphone = true }, "Fixture no activa micrófono del usuario");
Rejects(fixture with { Source = CaptureSourceKind.Window }, "Ventana sin HWND no hace fallback a monitor");
Rejects(fixture with { WindowHandle = 123 }, "Fuente fixture no acepta ventana ajena implícita");
Rejects(fixture with { Seconds = 31 }, "Duración del ensayo acotada para memoria/audio");
Rejects(fixture with { Fps = 120 }, "No prometer FPS que el ensayo todavía no contempla");
Rejects(fixture with { Encoder = "desconocido" }, "Backend desconocido se rechaza");
(fixture with { Source = CaptureSourceKind.Window, WindowHandle = 123, Microphone = true, Audio = CaptureAudioMode.System, Fps = 120 }).Validate();
Check(true, "Fuente elegida permite sistema/micrófono y 120 FPS cuando se solicitan explícitamente");
long T(double value) => TimeSpan.FromSeconds(value).Ticks;
ReplaySegment Segment(int index, double start, double end) => new(index,T(start),T(end),100);
var ring=new SegmentRing(TimeSpan.FromSeconds(4));
ring.Add(Segment(0,0,2));
var pin=ring.Reserve(TimeSpan.FromSeconds(3),TimeSpan.FromSeconds(3));
Check(ring.GetReady(pin.Id) is null,"Guardar espera al cierre del segmento actual");
ring.Add(Segment(1,2,4));
Check(ring.GetReady(pin.Id)?.Count==2,"Reserva incorpora segmentos futuros hasta el instante solicitado");
ring.Add(Segment(2,4,6)); ring.Add(Segment(3,6,8));
Check(ring.EvictExpired().Count==0,"Un guardado protege segmentos aunque expiren en el anillo");
ring.Release(pin.Id);
Check(ring.EvictExpired().Select(s=>s.Index).SequenceEqual(new[]{0,1}),"Liberar reserva permite limpiar solo temporales expirados");
var shortHistory=ring.Reserve(TimeSpan.FromSeconds(7),TimeSpan.FromSeconds(10));
Check(shortHistory.LimitedHistory && shortHistory.AvailableStartTicks==T(4),"Informar historial insuficiente tras rotación del búfer");
Check(ring.GetReady(shortHistory.Id)?[0].StartTicks==T(4),"Inicio rápido conserva el keyframe del primer segmento retenido");
ring.Release(shortHistory.Id); ring.Release(shortHistory.Id);
Check(ring.State.Reservations==0,"Liberación idempotente no deja referencias activas");
var gapRing=new SegmentRing(TimeSpan.FromSeconds(10)); gapRing.Add(Segment(0,0,2)); gapRing.Add(Segment(2,4,6));
var gap=gapRing.Reserve(TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(5));
Check(gapRing.GetReady(gap.Id) is null,"No concatenar silenciosamente un hueco de captura");
gapRing.Add(Segment(1,2,4));
Check(gapRing.GetReady(gap.Id)?.Count==3,"Intervalo se habilita cuando se cierra el segmento faltante");
gapRing.Release(gap.Id);
var warmRing=new SegmentRing(TimeSpan.FromSeconds(6));
var warm=warmRing.Reserve(TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(5)); warmRing.Add(Segment(0,0,2));
Check(warm.LimitedHistory && warmRing.GetReady(warm.Id)?.Count==1,"Primer guardado usa historial real y puede incluir segmento aún abierto al pedirlo");
warmRing.Release(warm.Id);
var replayRequest=new ReplayRequest(fixture with{Seconds=75},60,256L*1024*1024,[new ScheduledReplaySave(65,60)]);
replayRequest.Validate();
Check(true,"Sesión de replay admite 30/60 segundos sin ampliar la memoria de audio por duración");
var profiles=new[]{new GameProfile("Mi juego",@"C:\Games\Example\play.exe")};
Check(GameCatalog.Recognize(@"C:\Games\Counter Strike\CS2.exe",[])=="Counter-Strike 2","Catálogo reconoce juego por ejecutable sin depender de GPU o título de ventana");
Check(GameCatalog.Recognize(@"C:\Program Files (x86)\Call of Duty\_retail_\cod.exe",[])=="Call of Duty","Catálogo reconoce Call of Duty HQ (cod.exe)");
Check(GameCatalog.Recognize(@"D:\XboxGames\Call of Duty\Content\cod24-cod.exe",[])=="Call of Duty: Black Ops 6","Catálogo reconoce Call of Duty: Black Ops 6");
Check(GameCatalog.Recognize(@"C:\Program Files (x86)\Battle.net\Battle.net.exe",[]) is null,"Battle.net launcher no se considera un juego");
Check(GameCatalog.Recognize(@"C:\Games\Example\PLAY.exe",profiles)=="Mi juego","Perfil personalizado reconoce ruta completa sin distinguir mayúsculas");
Check(GameCatalog.Recognize(@"C:\Other\play.exe",profiles) is null,"Un perfil no autoriza otro ejecutable del mismo nombre en otra carpeta");
Check(GameCatalog.Recognize(@"C:\Steam\steam.exe",[]) is null && GameCatalog.Recognize(@"C:\Windows\explorer.exe",[]) is null,"Launcher y escritorio no se consideran juegos");
Check(GameCatalog.Recognize("cs2.exe",[]) is null,"Rutas relativas no disparan captura automática");
var gate=new GameActivationGate();var game=new GameIdentity(123,42,@"C:\Games\Example\play.exe");
Check(!gate.Observe(game) && gate.Observe(game),"Detección requiere dos observaciones estables del juego en primer plano");
Check(!gate.Observe(game with{ProcessId=43}),"Reutilizar HWND con otro proceso reinicia detección");
gate.Observe(null);Check(!gate.Observe(game),"Salir del juego antes de armar reinicia estabilización");
gate.Reset();Check(!gate.Observe(game),"Desactivar detección reinicia el candidato");
Shortcut.SaveDefault.Validate();new Shortcut(3,0x79).Validate();
Check(true,"Atajos Alt+F10 y Ctrl+Alt+F10 son válidos");
foreach(var invalidShortcut in new[]{new Shortcut(0,0x41),new Shortcut(1,0x12),new Shortcut(1,0x7B),new Shortcut(16,0x79)})
{
    var refused=false;try{invalidShortcut.Validate();}catch(ArgumentException){refused=true;}
    Check(refused,"Atajo inválido/reservado rechazado: "+invalidShortcut);
}
new ReplayRequest(fixture with{Seconds=86400},60,256L*1024*1024,[]).Validate();
Check(true,"Replay permite una sesión extendida sin ampliar duración de audio en RAM");
var tooLong=false;try{new ReplayRequest(fixture with{Seconds=86401},60,256L*1024*1024,[]).Validate();}catch(ArgumentException){tooLong=true;}
Check(tooLong,"Replay mantiene un límite de seguridad de sesión");
new ReplayRequest(fixture with{Seconds=640},600,4096L*1024*1024,[new(305,300),new(610,600)],2560,1440,20).Validate();
Check(true,"Perfil 1440p y guardados de cinco/diez minutos mantienen cuota explícita");
var longRing=new SegmentRing(TimeSpan.FromSeconds(600));
for(var i=0;i<305;i++){longRing.Add(Segment(i,i*2,(i+1)*2));longRing.EvictExpired();}
var longPin=longRing.Reserve(TimeSpan.FromSeconds(610),TimeSpan.FromSeconds(600));
for(var i=305;i<340;i++){longRing.Add(Segment(i,i*2,(i+1)*2));longRing.EvictExpired();}
Check(!longPin.LimitedHistory && longRing.GetReady(longPin.Id)?.Count==300,"Guardado de diez minutos fija los 300 segmentos cerrados mientras el anillo avanza");
longRing.Release(longPin.Id);longRing.EvictExpired();
Check(longRing.State.Segments==300,"Liberar guardado prolongado devuelve retención a diez minutos");
var quotaRing=new SegmentRing(TimeSpan.FromSeconds(60));
for(var i=0;i<5;i++)quotaRing.Add(new ReplaySegment(i,T(i*2),T((i+1)*2),1000));
var quotaPin=quotaRing.Reserve(TimeSpan.FromSeconds(3),TimeSpan.FromSeconds(3));
var evictedForQuota=quotaRing.EvictForQuota(2500);
Check(evictedForQuota.Count==3 && quotaRing.State.Segments==2 && quotaRing.GetReady(quotaPin.Id)?.Count==2,"Evicción proactiva por cuota libera segmentos no reservados y protege los reservados");
quotaRing.Release(quotaPin.Id);
var uncBackslashRejected=false;try{new EditSegment(Guid.NewGuid(),@"\\server\share\clip.mp4",0,2).Validate();}catch(ArgumentException){uncBackslashRejected=true;}
var uncForwardRejected=false;try{new EditSegment(Guid.NewGuid(),"//server/share/clip.mp4",0,2).Validate();}catch(ArgumentException){uncForwardRejected=true;}
Check(uncBackslashRejected && uncForwardRejected,"EditSegment rechaza rutas UNC con barras invertidas o inclinadas");
Check(CaptureProfiles.IsValidEncoder("auto") && CaptureProfiles.IsValidFormat("2560x1440") && CaptureProfiles.IsValidFormat("3840x2160") && CaptureProfiles.IsValidBitrate(80) && CaptureProfiles.IsValidAudio("system") && !CaptureProfiles.IsValidBitrate(999),"CaptureProfiles centraliza perfiles válidos de captura hasta 4K y 80 Mbps");

// GitHub Releases updater parser & security invariants
Check(SemanticVersion.TryParse("0.1.0-alpha", out var v010a)
    && SemanticVersion.TryParse("v0.2.0-alpha", out var v020a)
    && SemanticVersion.TryParse("v0.2.0", out var v020)
    && v020.CompareTo(v020a) > 0 && v020a.CompareTo(v010a) > 0,
    "SemanticVersion compara versiones estables y prereleases correctamente");
Check(GitHubReleaseParser.NormalizeRepositorySlug("https://github.com/Yuliano/FragClips.git") == "Yuliano/FragClips"
    && !GitHubReleaseParser.IsValidRepositorySlug("http://evil.com/a/b")
    && GitHubReleaseParser.IsAllowedHttpsUrl("https://github.com/Yuliano/FragClips/releases/download/v0.2.0/FragClips.msi")
    && !GitHubReleaseParser.IsAllowedHttpsUrl("http://github.com/Yuliano/FragClips/releases/download/v0.2.0/FragClips.msi")
    && !GitHubReleaseParser.IsAllowedHttpsUrl("https://evil.example/FragClips.msi"),
    "GitHubReleaseParser restringe repositorios y URLs HTTPS exclusivamente a dominios de GitHub");
var sampleReleaseJson = """
{
  "tag_name": "v0.2.0",
  "name": "FragClips 0.2.0",
  "html_url": "https://github.com/Yuliano/FragClips/releases/tag/v0.2.0",
  "body": "Mejoras de captura.\nSHA256: 0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "assets": [
    {
      "name": "FragClips-0.2.0.msi",
      "size": 135000000,
      "browser_download_url": "https://github.com/Yuliano/FragClips/releases/download/v0.2.0/FragClips-0.2.0.msi"
    }
  ]
}
""";
var parsedRelease = GitHubReleaseParser.ParseLatestReleaseJson(sampleReleaseJson);
var checksumRelease = System.Text.Json.JsonSerializer.Serialize(new {
    tag_name = "v0.2.0", html_url = "https://github.com/example/test/releases/tag/v0.2.0", assets = new[] {
        new { name = "sources.zip.sha256", browser_download_url = "https://github.com/example/test/releases/download/v0.2.0/sources.zip.sha256" },
        new { name = "FragClips.msi", browser_download_url = "https://github.com/example/test/releases/download/v0.2.0/FragClips.msi" },
        new { name = "FragClips.msi.sha256", browser_download_url = "https://github.com/example/test/releases/download/v0.2.0/FragClips.msi.sha256" }
    }
});
Check(GitHubReleaseParser.ParseLatestReleaseJson(checksumRelease)?.Sha256AssetUrl?.EndsWith("/FragClips.msi.sha256", StringComparison.Ordinal) == true,
    "El actualizador distingue el checksum del MSI del archivo de fuentes");
Check(parsedRelease is not null
    && parsedRelease.Version.ToString() == "0.2.0"
    && parsedRelease.InstallerFileName == "FragClips-0.2.0.msi"
    && parsedRelease.ExpectedSha256 == "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
    "GitHubReleaseParser extrae versión, activo .msi y hash SHA-256 de GitHub Releases");
var firstEdit = new FragClips.Core.Editing.EditSegment(Guid.NewGuid(), "first.mp4", 0, 10.019);
var secondEdit = new FragClips.Core.Editing.EditSegment(Guid.NewGuid(), "second.mp4", 20, 40);
Check(FragClips.Core.Editing.EditTimeline.TryMapSourceTime([firstEdit, secondEdit], 60, secondEdit.Id, 12, out var mapped)
    && Math.Abs(mapped - (22 - 1.0 / 60)) < 0.000001,
    "El cursor descuenta clips anteriores y sus frames cuantizados antes de recortar el segundo original");
Check(!FragClips.Core.Editing.EditTimeline.TryMapSourceTime([firstEdit, secondEdit], 60, secondEdit.Id, 2, out _)
    && !FragClips.Core.Editing.EditTimeline.TryMapSourceTime([firstEdit], 60, firstEdit.Id, double.NaN, out _),
    "Marcar fuera del clip seleccionado o sin tiempo válido no altera el recorte");
Check(FragClips.Core.Editing.EditTimeline.TryMapSourceTime([secondEdit], 60, secondEdit.Id, 20, out var endMapped)
    && endMapped == 40, "La marca de salida puede coincidir con el último frame del clip");
SemanticVersion.TryParse("0.2.0-alpha.10", out var alpha10);
SemanticVersion.TryParse("0.2.0-alpha.2", out var alpha2);
SemanticVersion.TryParse("0.2.0-alpha.2.a", out var alpha2a);
Check(alpha10.CompareTo(alpha2) > 0 && alpha2a.CompareTo(alpha2) > 0,
    "Las actualizaciones ordenan numéricamente alpha.10 después de alpha.2");
Check(GameClipFolders.DirectoryFor(Path.GetFullPath("saved"), "Call of Duty") == Path.Combine(Path.GetFullPath("saved"), "Call of Duty"),
    "Los clips de Call of Duty se agrupan bajo el destino elegido con el nombre del juego");
Check(!GameClipFolders.FolderName("../CON: juego?").Contains('/') && !GameClipFolders.FolderName("..\\escape").Contains('\\')
    && GameClipFolders.FolderName("CON") == "_CON" && GameClipFolders.FolderName("...") == "Capturas manuales",
    "Nombres de juegos inválidos o reservados no escapan de la carpeta de clips");
Check(GameClipFolders.FolderName(new string('a', 100)).Length <= 80
    && GameClipFolders.FolderName(new string('a', 99) + 'b') != GameClipFolders.FolderName(new string('a', 100)),
    "Nombres largos conservan una carpeta estable y evitan mezclar juegos al truncar");
Console.WriteLine($"{count} comprobaciones correctas.");
