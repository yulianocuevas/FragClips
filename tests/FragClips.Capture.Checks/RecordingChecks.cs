using System.Diagnostics;
using FragClips.Core.Capture;
using FragClips.Core.Encoding;
using FragClips.EngineHost.Capture;
using FragClips.EngineHost.Media;
using FragClips.EngineHost.Windows;
using FragClips.EngineHost.Replay;
using FragClips.Core.Replay;

internal static class RecordingChecks {
    public static async Task<int> RunAsync(string[] args)
{
    var ffmpeg=args[1];var native=args[2];var folder=Path.GetFullPath(args[3]);
    var available=EncodingCapabilities.Discover([],await EncoderProbe.ListEncodersAsync(ffmpeg,CancellationToken.None));
    var control=new ReplayControl();ReplayClipResult? recording=null;var requested=false;var stopped=false;var saved=false;
    var updates=new DirectProgress<ReplayUpdate>(update=>{
        if(update.ElapsedSeconds>=0.5 && !requested){requested=control.TryStartRecording();}
        if(update.ElapsedSeconds>=9 && !stopped){stopped=control.TryStopRecording();}
        if(update.ElapsedSeconds>=7 && !saved){saved=control.TrySave(3);}
        if(update.Recording?.Clip is { Status:"Published" } clip)recording=clip;
        if(update.ElapsedSeconds>=12 && recording is not null)control.RequestStop();
    });
    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
    var report=await ReplaySession.RunAsync(new ReplayRequest(new(CaptureSourceKind.Fixture,0,CaptureAudioMode.None,false,"cpu",30,30,FixtureWidth:640,FixtureHeight:360),4,256L*1024*1024,[]),
        native,ffmpeg,folder,available,timeout.Token,control,updates,clipOutputDirectory:folder+"-saved",clipNamePrefix:"Prueba",publicationDirectory:folder+"-journal");
    using var json=System.Text.Json.JsonDocument.Parse(report);
    if(recording?.File is null || recording.Status!="Published" || recording.ActualEndSeconds-recording.ActualStartSeconds<6 ||
        json.RootElement.GetProperty("evictedSegments").GetInt32()<1 || !json.RootElement.GetProperty("native").GetProperty("stoppedEarly").GetBoolean() ||
        !json.RootElement.GetProperty("clips").EnumerateArray().Any(c=>c.GetProperty("Status").GetString()=="Published") || !File.Exists(Path.Combine(folder,"completed.json")))
        throw new Exception("Grabación/replay concurrentes, rotación o cierre ordenado no verificados.");
    var decode=await ProcessRunner.RunAsync(ffmpeg,["-v","error","-xerror","-nostdin","-i",recording.File,"-map","0","-f","null","NUL"],TimeSpan.FromSeconds(30),CancellationToken.None);
    if(decode.ExitCode!=0 || decode.TimedOut)throw new Exception("Decode de grabación: "+decode.Error);
    Console.WriteLine("PASS: grabación mayor al búfer conserva segmentos rotados, publica con replay concurrente y cierra ordenadamente; decode correcto.");

    var failedFolder=folder+"-interrupted";var interruptedControl=new ReplayControl();var started=false;
    using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(60));
    var interruptUpdates=new DirectProgress<ReplayUpdate>(u=>{
        if(u.ElapsedSeconds>=0.5&&!started)started=interruptedControl.TryStartRecording();
        if(u.ElapsedSeconds>=7.2)cancellation.Cancel();
    });
    try {
        await ReplaySession.RunAsync(new ReplayRequest(new(CaptureSourceKind.Fixture,0,CaptureAudioMode.None,false,"cpu",30,30,FixtureWidth:640,FixtureHeight:360),4,256L*1024*1024,[]),
            native,ffmpeg,failedFolder,available,cancellation.Token,interruptedControl,interruptUpdates,clipOutputDirectory:folder+"-saved");
        throw new Exception("No se interrumpió la prueba.");
    }catch(OperationCanceledException){}
    // Put the own session under a root matching the application's discovery policy.
    var recoveryRoot=folder+"-sessions";Directory.CreateDirectory(recoveryRoot);
    var abandoned=Path.Combine(recoveryRoot,"session-own-interrupted");Directory.Move(failedFolder,abandoned);
    var candidates=ReplayRecovery.Scan(recoveryRoot);
    if(candidates.Count<2)throw new Exception("No se ofrecieron el búfer y la grabación interrumpida.");
    using(var held=new FileStream(Path.Combine(abandoned,"session.lock"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        if(ReplayRecovery.Scan(recoveryRoot).Count!=0)throw new Exception("Se ofreció una sesión bloqueada/en uso.");
    var sourceHashes=Directory.EnumerateFiles(abandoned,"*.mkv",SearchOption.AllDirectories).ToDictionary(p=>p,p=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))));
    var recovered=await ReplayRecovery.RecoverAsync(recoveryRoot,folder+"-recovery-work",folder+"-recovered",ffmpeg,folder+"-journal",CancellationToken.None);
    if(recovered.Published<2 || recovered.Failed!=0)throw new Exception("Recuperación incompleta.");
    foreach(var entry in sourceHashes)if(!File.Exists(entry.Key)||Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(entry.Key)))!=entry.Value)throw new Exception("La recuperación alteró originales.");
    if(ReplayRecovery.Scan(recoveryRoot).Count!=0)throw new Exception("La recuperación no es idempotente.");
    Console.WriteLine("PASS: interrupción real recupera búfer y grabación, omite sesión bloqueada y conserva hashes de todos los segmentos originales.");

    var tailRoot=Path.Combine(recoveryRoot,"session-own-tail");var tailBuffer=Path.Combine(tailRoot,"buffer");Directory.CreateDirectory(tailBuffer);
    var original=sourceHashes.Keys.First();var originalBytes=File.ReadAllBytes(original);
    await File.WriteAllBytesAsync(Path.Combine(tailBuffer,"segment-000000.mkv"),originalBytes[..^64]);
    await File.WriteAllTextAsync(Path.Combine(tailBuffer,"segments.csv"),"");
    await File.WriteAllTextAsync(Path.Combine(tailRoot,"session-info.json"),System.Text.Json.JsonSerializer.Serialize(new ReplaySessionInfo(1,30,false,false,folder+"-saved","Prueba")));
    var tailRecovery=await ReplayRecovery.RecoverAsync(recoveryRoot,folder+"-recovery-work",folder+"-recovered",ffmpeg,folder+"-journal",CancellationToken.None);
    if(tailRecovery.Published!=1 || tailRecovery.Failed!=0 || tailRecovery.Clips[0].File is not {} tailFile || !Path.GetFileName(tailFile).Contains("Fragmento_sin_audio",StringComparison.Ordinal))
        throw new Exception("El segmento Matroska sin cierre no se recuperó como fragmento de vídeo explícito.");
    Console.WriteLine("PASS: segmento Matroska truncado se recupera y decodifica como fragmento sin audio; originales conservados e idempotencia verificada.");
    return 0;
}

}
