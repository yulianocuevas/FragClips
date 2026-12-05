using System.Diagnostics;
using FragClips.Core.Capture;
using FragClips.Core.Encoding;
using FragClips.EngineHost.Capture;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Windows;
using FragClips.EngineHost.Replay;
using FragClips.Core.Replay;

if(args.Length==4 && args[0]=="recording") return await RecordingChecks.RunAsync(args);

if(args.Length==4 && args[0]=="publication")
{
    var publicationFfmpeg=args[1];var publicationNative=args[2];var folder=args[3];
    var publicationCompiled=await EncoderProbe.ListEncodersAsync(publicationFfmpeg,CancellationToken.None);
    var publicationAvailable=EncodingCapabilities.Discover([],publicationCompiled);
    var captureRequest=new CaptureRequest(CaptureSourceKind.Fixture,0,CaptureAudioMode.None,false,"cpu",8,30);
    var output=FragClips.Core.Games.GameClipFolders.DirectoryFor(folder+"-saved", "Call of Duty");var journal=folder+"-publications";
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var report=await ReplaySession.RunAsync(new ReplayRequest(captureRequest,6,128L*1024*1024,[new(3,3)]),
        publicationNative,publicationFfmpeg,folder,publicationAvailable,timeout.Token,clipOutputDirectory:output,clipNamePrefix:"Call of Duty",publicationDirectory:journal);
    using var json=System.Text.Json.JsonDocument.Parse(report);
    var clip=json.RootElement.GetProperty("clips").EnumerateArray().Single(c=>c.GetProperty("Status").GetString()=="Published");
    var path=clip.GetProperty("File").GetString()!;
    if(!Path.GetFullPath(path).StartsWith(Path.GetFullPath(output)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
        || !Path.GetFileName(path).StartsWith("Call_of_Duty_",StringComparison.Ordinal)
        || !ClipPublicationJournal.ReadCandidates(journal).Contains(path)
        || Directory.EnumerateFiles(output,"*.partial.mp4").Any())
        throw new Exception("La publicación externa no dejó un recibo recuperable o conservó un parcial.");
    Console.WriteLine("PASS: captura propia silenciosa publica fuera de la sesión con recibo persistente, decode validado y sin parciales.");
    return 0;
}

if(args.Length==1 && args[0]=="control")
{
    var live=new ReplayControl();
    if(live.TrySave(5))throw new Exception("No debe aceptar antes de iniciar.");
    live.Activate();
    for(var i=0;i<4;i++)if(!live.TrySave(5))throw new Exception("No aceptó capacidad válida.");
    if(live.TrySave(5)||live.Outstanding!=4)throw new Exception("Cola sin límite o contador inválido.");
    if(!live.TryRead(out _))throw new Exception("No pudo consumir.");
    if(live.Outstanding!=4)throw new Exception("El guardado debe permanecer pendiente durante el procesamiento.");
    live.Complete();
    while(live.TryRead(out _))live.Complete();
    if(live.Outstanding!=0)throw new Exception("Pendientes sin liberar.");
    for(var i=4;i<20;i++){if(!live.TrySave(5)||!live.TryRead(out _))throw new Exception("Control inválido.");live.Complete();}
    if(live.TrySave(5))throw new Exception("Superó límite de sesión.");
    live.Deactivate();
    if(live.TrySave(5))throw new Exception("Aceptó al detener.");
    var extended=new ReplayControl(1000);extended.Activate();
    for(var i=0;i<1000;i++){if(!extended.TrySave(5)||!extended.TryRead(out _))throw new Exception("Sesión extendida truncada a 20 guardados.");extended.Complete();}
    if(extended.TrySave(5)||extended.Outstanding!=0)throw new Exception("Sesión extendida sin límite.");extended.Deactivate();
    var recordingControl = new ReplayControl(); recordingControl.Activate();
    if(!recordingControl.TryStartRecording() || recordingControl.TryStartRecording() || !recordingControl.ReadRecording(out var recordingStarted) || !recordingStarted)
        throw new Exception("Inicio duplicado de grabación.");
    if(!recordingControl.TryStopRecording() || recordingControl.TryStopRecording() || !recordingControl.ReadRecording(out var recordingStopped) || recordingStopped)
        throw new Exception("Cierre duplicado de grabación.");
    recordingControl.RecordingCompleted(); recordingControl.RequestStop();
    if(recordingControl.TrySave(5) || recordingControl.TryStartRecording())throw new Exception("Se aceptaron órdenes tras solicitar el cierre.");
    recordingControl.Deactivate();
    Console.WriteLine("PASS: control en vivo acotado, pendientes hasta completar y límites de sesión.");
    return 0;
}

if(args.Length==2 && args[0]=="manifests")
{
    var path=Path.GetFullPath(args[1]);Directory.CreateDirectory(path);
    var progress=Path.Combine(path,"progress.csv");
    var reader=new AppendingLines();
    await File.WriteAllTextAsync(progress,"30,100\n60,");
    if(!reader.Read(progress).SequenceEqual(new[]{"30,100"}) || reader.Read(progress).Count!=0)throw new Exception("No ignoró línea parcial o releyó líneas.");
    await File.AppendAllTextAsync(progress,"200\n");
    if(!reader.Read(progress).SequenceEqual(new[]{"60,200"}))throw new Exception("Perdió la continuación de la línea.");
    var store=new ReplayStore(Path.Combine(path,"session"),TimeSpan.FromSeconds(4),true,false);
    await File.WriteAllTextAsync(store.VideoPath(0),"closed video");
    await File.WriteAllTextAsync(Path.Combine(store.Buffer,"segments.csv"),"segment-000000.mkv,0,2\n");
    store.Ingest();if(store.Ring.State.Segments!=0)throw new Exception("Publicó antes del audio.");
    await File.WriteAllTextAsync(store.AudioPath(0),"closed audio");store.Ingest();
    if(store.Ring.State.Segments!=1)throw new Exception("No reintentó el segmento esperando audio.");
    store.Ingest();if(store.Ring.State.Segments!=1)throw new Exception("Duplicó segmentos.");
    Console.WriteLine("PASS: lectura incremental, líneas parciales y espera de audio sin relectura de todo el historial.");return 0;
}

if(args.Length==4 && args[0]=="rejections")
{
    var compiledRejected=await EncoderProbe.ListEncodersAsync(args[1],CancellationToken.None);
    var availableRejected=EncodingCapabilities.Discover(DxgiAdapterEnumerator.Enumerate(),compiledRejected);
    var notices=new System.Collections.Concurrent.ConcurrentQueue<ReplayClipResult>();
    var callbacks=new DirectProgress<ReplayUpdate>(u=>{if(u.Clip?.Status=="RejectedQueueFull")notices.Enqueue(u.Clip);});
    var captureRejected=new CaptureRequest(CaptureSourceKind.Fixture,0,CaptureAudioMode.None,false,"cpu",8,30);
    using var stopRejected=new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var reportRejected=await ReplaySession.RunAsync(new ReplayRequest(captureRejected,6,128L*1024*1024,Enumerable.Range(0,20).Select(i=>new ScheduledReplaySave(3+i*0.0001,3)).ToArray()),args[2],args[1],args[3],availableRejected,stopRejected.Token,updates:callbacks);
    using var jsonRejected=System.Text.Json.JsonDocument.Parse(reportRejected);
    var rejectedCount=jsonRejected.RootElement.GetProperty("clips").EnumerateArray().Count(c=>c.GetProperty("Status").GetString()=="RejectedQueueFull");
    if(rejectedCount==0 || notices.Count!=rejectedCount)throw new Exception("Un rechazo de cola no llegó a la interfaz.");
    Console.WriteLine($"PASS: {rejectedCount} rechazos de cola notificados explícitamente mientras la captura continúa.");return 0;
}

if(args.Length is 4 or 5 && args[0]=="shutdown")
{
    var ffmpegShutdown=args[1];var nativeShutdown=args[2];var folder=args[3];
    var compiledShutdown=await EncoderProbe.ListEncodersAsync(ffmpegShutdown,CancellationToken.None);
    var availableShutdown=EncodingCapabilities.Discover(DxgiAdapterEnumerator.Enumerate(),compiledShutdown);
    var requestedEncoder=args.Length==5?args[4]:(availableShutdown.Any(a=>a.Candidate.IsHardware && a.Status==ProbeStatus.NotTested)?"auto":"cpu");
    var captureShutdown=new CaptureRequest(CaptureSourceKind.Fixture,0,CaptureAudioMode.None,false,requestedEncoder,8,30);
    using var timeoutShutdown=new CancellationTokenSource(TimeSpan.FromSeconds(50));
    var report=await ReplaySession.RunAsync(new ReplayRequest(captureShutdown,6,64L*1024*1024,[new(3,3)]),nativeShutdown,ffmpegShutdown,folder,availableShutdown,timeoutShutdown.Token,diagnosticExitDelayMs:750);
    using var jsonShutdown=System.Text.Json.JsonDocument.Parse(report);
    if(jsonShutdown.RootElement.GetProperty("native").GetProperty("writtenFrames").GetInt32()!=240 || jsonShutdown.RootElement.GetProperty("clips")[0].GetProperty("Status").GetString()!="Published")throw new Exception("Cierre normal con retardo perdió frames o clip.");
    Console.WriteLine($"PASS: encoder ({requestedEncoder}) EOF seguido por 750 ms de teardown nativo finaliza sin falso error y conserva clip validado.");return 0;
}

if(args.Length==4 && args[0]=="live")
{
    var ffmpegLive=args[1];var nativeLive=args[2];var outputLive=args[3];
    var compiledLive=await EncoderProbe.ListEncodersAsync(ffmpegLive,CancellationToken.None);
    var availableLive=EncodingCapabilities.Discover(DxgiAdapterEnumerator.Enumerate(),compiledLive);
    var live=new ReplayControl();
    var completed=new TaskCompletionSource<ReplayClipResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    var updates=new Progress<ReplayUpdate>(update=>{if(update.Clip is not null)completed.TrySetResult(update.Clip);});
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(25));
    var captureLive=new CaptureRequest(CaptureSourceKind.Fixture,0,CaptureAudioMode.None,false,"cpu",30,30);
    var sessionLive=ReplaySession.RunAsync(new ReplayRequest(captureLive,15,64L*1024*1024,[]),nativeLive,ffmpegLive,outputLive,availableLive,stop.Token,live,updates);
    try
    {
        while(!live.IsActive&&!sessionLive.IsCompleted)await Task.Delay(20,stop.Token);
        await Task.Delay(2200,stop.Token);
        if(!live.TrySave(5))throw new Exception("No aceptó guardado manual.");
        var clip=await completed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        if(clip.Status!="Published"||!clip.CaptureActiveAtPublication||clip.File is null||!File.Exists(clip.File))throw new Exception("No se publicó clip manual durante captura.");
        stop.Cancel();try{await sessionLive;}catch(OperationCanceledException){}
        if(live.Outstanding!=0||!File.Exists(clip.File))throw new Exception("Estado pendiente o clip perdido al detener.");
        Console.WriteLine("PASS: sesión sin programación, guardado manual, callback de publicación y detención conservando clip.");
    }
    finally{stop.Cancel();try{await sessionLive;}catch(OperationCanceledException){}}
    return 0;
}

if (args.Length != 3)
{
    Console.Error.WriteLine("Uso optativo: <ffmpeg absoluto> <helper absoluto> <carpeta nueva de evidencia>. Abre solo una fixture propia sin audio/micrófono.");
    return 1;
}
var ffmpeg = args[0];
var native = args[1];
var directory = args[2];
if (!Path.IsPathFullyQualified(directory) || Directory.Exists(directory)) throw new ArgumentException("Carpeta de evidencia nueva y absoluta requerida.");
Directory.CreateDirectory(directory);
var compiled = await EncoderProbe.ListEncodersAsync(ffmpeg, CancellationToken.None);
var available = EncodingCapabilities.Discover(DxgiAdapterEnumerator.Enumerate(), compiled);
var invalidDirectory = Path.Combine(directory, "invalid-window");
var invalid = new CaptureRequest(CaptureSourceKind.Window, ulong.MaxValue, CaptureAudioMode.None, false, "cpu", 2, 30);
var rejected = false;
try { await CaptureSession.RunAsync(invalid, native, ffmpeg, invalidDirectory, available, CancellationToken.None); }
catch (InvalidOperationException ex) when (ex.Message.Contains("No se pudo iniciar captura", StringComparison.Ordinal)) { rejected = true; }
if (!rejected || File.Exists(Path.Combine(invalidDirectory, "clip.mp4")) || !File.Exists(Path.Combine(invalidDirectory, "failure-report.json")))
    throw new InvalidOperationException("Ventana inválida no se rechazó de forma segura.");
Console.WriteLine("PASS: ventana inválida sin fallback, sin clip publicado y con diagnóstico de fallo.");

int[] ActiveNativeIds() => Process.GetProcessesByName("FragClips.CaptureNative").Select(p =>
{
    using(p) { try { return p.HasExited ? -1 : p.Id; } catch(InvalidOperationException) { return -1; } }
}).Where(id=>id>=0).ToArray();
async Task<int[]> NewActiveIdsAsync(IReadOnlySet<int> baseline)
{
    var settle=Stopwatch.StartNew();
    int[] ids;
    while((ids=ActiveNativeIds().Except(baseline).ToArray()).Length>0 && settle.Elapsed<TimeSpan.FromSeconds(2)) await Task.Delay(20);
    return ids;
}
var before = ActiveNativeIds().ToHashSet();
using var cancel = new CancellationTokenSource();
var cancelDirectory = Path.Combine(directory, "cancel");
var fixture = new CaptureRequest(CaptureSourceKind.Fixture, 0, CaptureAudioMode.None, false, "cpu", 30, 30);
var running = CaptureSession.RunAsync(fixture, native, ffmpeg, cancelDirectory, available, cancel.Token);
var limit = Stopwatch.StartNew();
while (!File.Exists(Path.Combine(cancelDirectory, "source.json")) && !running.IsCompleted && limit.Elapsed < TimeSpan.FromSeconds(15))
    await Task.Delay(25);
if (running.IsCompleted || limit.Elapsed >= TimeSpan.FromSeconds(15))
{
    cancel.Cancel();
    try { await running; } catch (OperationCanceledException) { }
    throw new InvalidOperationException("No se llegó a preparar la captura para probar cancelación.");
}
await Task.Delay(500);
cancel.Cancel();
var cancelled = false;
try { await running; }
catch (OperationCanceledException) { cancelled = true; }
var leaked = await NewActiveIdsAsync(before);
if (!cancelled || leaked.Length > 0 || File.Exists(Path.Combine(cancelDirectory, "clip.mp4")))
    throw new InvalidOperationException($"Cancelación: cancelled={cancelled}, published={File.Exists(Path.Combine(cancelDirectory,"clip.mp4"))}, activeNativeIds={string.Join(',',leaked)}.");
Console.WriteLine("PASS: cancelación durante captura sin proceso nativo huérfano ni clip incompleto publicado.");
var ioStore = new ReplayStore(Path.Combine(directory,"quota-check"),TimeSpan.FromSeconds(2),false,false);
var guarded=false;
try { ioStore.OwnedPath("../ajeno.mp4"); } catch(InvalidOperationException) { guarded=true; }
if(!guarded) throw new InvalidOperationException("No se impidió salida del búfer.");
var saved=Path.Combine(ioStore.Root,"clips","protected.mp4");
await File.WriteAllTextAsync(saved,"fixture de prueba; no es un video de producción");
await using(var oversized=new FileStream(ioStore.VideoPath(0),FileMode.CreateNew,FileAccess.Write)) oversized.SetLength(5*1024*1024);
var quotaRejected=false;
try { ioStore.CheckBudget(4*1024*1024); } catch(IOException) { quotaRejected=true; }
if(!quotaRejected || !File.Exists(saved)) throw new InvalidOperationException("La cuota no protege clips publicados.");
Console.WriteLine("PASS: cuota y límites de rutas sin llenar el disco ni borrar medios guardados.");

var replayDirectory=Path.Combine(directory,"replay-cancel");
using var replayCancel=new CancellationTokenSource();
var replayRequest=new ReplayRequest(fixture with{Seconds=20},4,64L*1024*1024,[new ScheduledReplaySave(1,5),new ScheduledReplaySave(10,3)]);
var replayRunning=ReplaySession.RunAsync(replayRequest,native,ffmpeg,replayDirectory,available,replayCancel.Token);
var wait=Stopwatch.StartNew();
string? published=null;
while(!replayRunning.IsCompleted && wait.Elapsed<TimeSpan.FromSeconds(15))
{
    var clipsDirectory=Path.Combine(replayDirectory,"clips");
    if(Directory.Exists(clipsDirectory)) published=Directory.EnumerateFiles(clipsDirectory,"*.mp4").FirstOrDefault(p=>!p.EndsWith(".partial.mp4",StringComparison.Ordinal));
    if(published is not null) break;
    await Task.Delay(25);
}
if(published is null){replayCancel.Cancel();try{await replayRunning;}catch(OperationCanceledException){}throw new InvalidOperationException("No se publicó clip antes de probar cancelación de replay.");}
var publishedHash=System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(published));
await Task.Delay(200);
replayCancel.Cancel();
var replayCancelled=false;
try {await replayRunning;} catch(OperationCanceledException){replayCancelled=true;}
var after=System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(published));
var remaining=await NewActiveIdsAsync(before);
if(!replayCancelled || !publishedHash.SequenceEqual(after) || remaining.Length>0) throw new InvalidOperationException("Cancelar replay alteró un clip confirmado o dejó procesos.");
Console.WriteLine("PASS: detener replay conserva el clip ya publicado y termina sus procesos propios.");
return 0;

internal sealed class DirectProgress<T>(Action<T> callback):IProgress<T>{public void Report(T value)=>callback(value);}
