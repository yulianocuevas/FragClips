using System.Runtime.InteropServices;
using System.Text.Json;
using FragClips.Core.Replay;

namespace FragClips.EngineHost.Replay;

internal sealed record RecordingUpdate(string State, double Seconds, string Detail, ReplayClipResult? Clip = null);
internal sealed record RecordingManifest(int Version, int Fps, bool Audio, bool Microphone, string OutputDirectory,
    string? Prefix, ReplaySegment[] Segments);

/// <summary>Archives only closed segments. Hard links retain bytes after ring eviction without another encoder.</summary>
internal sealed class ContinuousRecording
{
    private const long MaximumBytes = 32L * 1024 * 1024 * 1024;
    private readonly ReplayStore archive;
    private readonly string ffmpeg, output, prefix;
    private readonly string? journal;
    private readonly int fps;
    private readonly long startTicks;
    private readonly List<ReplaySegment> segments = [];
    private long bytes, stopTicks = long.MaxValue;
    private int lastIndex = -1;
    public double Seconds => segments.Count == 0 ? 0 : TimeSpan.FromTicks(segments[^1].EndTicks - segments[0].StartTicks).TotalSeconds;
    public bool IsStopping => stopTicks != long.MaxValue;
    public bool EmptyStop => stopTicks <= startTicks;
    public bool IsReady => IsStopping && segments.Count > 0 && segments[^1].EndTicks >= stopTicks;
    public string Root => archive.Root;
    public string StopReason { get; private set; } = "";

    public ContinuousRecording(ReplayStore source, string ffmpeg, int fps, double elapsed,
        string? output, string? prefix, string? journal)
    {
        this.ffmpeg = ffmpeg; this.fps = fps; this.output = output ?? Path.Combine(source.Root, "clips");
        this.prefix = (prefix ?? "FragClips") + "_Grabacion"; this.journal = journal;
        // Recording begins at the next keyframe, never including private footage from before the request.
        startTicks = (long)Math.Ceiling(elapsed / 2) * 2 * TimeSpan.TicksPerSecond;
        archive = new ReplayStore(Path.Combine(source.Root, "recordings", Guid.NewGuid().ToString("N")),
            TimeSpan.FromDays(1), source.Audio, source.Microphone);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newName, string existingName, nint security);

    public void Stop(double elapsed) => stopTicks = (long)Math.Floor(elapsed * fps) * TimeSpan.TicksPerSecond / fps;

    public async Task AppendAsync(ReplayStore source, CancellationToken token)
    {
        foreach (var segment in source.Ring.ClosedAfter(lastIndex))
        {
            if (segment.StartTicks < startTicks - TimeSpan.TicksPerMillisecond) { lastIndex = segment.Index; continue; }
            if (segment.StartTicks >= stopTicks) break;
            if (segments.Count > 0 && Math.Abs(segment.StartTicks - segments[^1].EndTicks) > TimeSpan.TicksPerMillisecond * 50)
                throw new InvalidDataException("La grabación contiene un hueco; se conservan sus segmentos para recuperación.");
            if (bytes + segment.Bytes > MaximumBytes || new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace <
                2L * 1024 * 1024 * 1024 + (long)((bytes + segment.Bytes) * 2.2)) {
                stopTicks = segments.Count > 0 ? segments[^1].EndTicks : startTicks;
                StopReason = "Se alcanzó el límite de 32 GiB o la reserva de espacio. Se finaliza lo ya grabado; no se borran clips.";
                return;
            }
            await RetainAsync(source.VideoPath(segment.Index), archive.VideoPath(segment.Index), token);
            if (source.Audio) await RetainAsync(source.AudioPath(segment.Index), archive.AudioPath(segment.Index), token);
            if (source.Microphone) await RetainAsync(source.AudioPath(segment.Index, true), archive.AudioPath(segment.Index, true), token);
            archive.Ring.Add(segment);
            segments.Add(segment); bytes += segment.Bytes; lastIndex = segment.Index;
            await SaveManifestAsync(token);
        }
    }

    internal static async Task RetainAsync(string source, string target, CancellationToken token)
    {
        if (CreateHardLink(target, source, 0)) return;
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        await input.CopyToAsync(output, token);
        await output.FlushAsync(token);
        output.Flush(true);
    }

    private async Task SaveManifestAsync(CancellationToken token)
    {
        var temporary = Path.Combine(Root, "recording.json.writing");
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new RecordingManifest(1, fps, archive.Audio,
            archive.Microphone, Path.GetFullPath(output), prefix, segments.ToArray())), token);
        File.Move(temporary, Path.Combine(Root, "recording.json"), true);
    }

    public async Task<ReplayClipResult> FinalizeAsync(CancellationToken token)
    {
        if (segments.Count == 0) throw new InvalidOperationException("La grabación no llegó al primer segmento de vídeo.");
        archive.ProducerCompleted = true;
        var end = Math.Min(stopTicks, segments[^1].EndTicks);
        var reservation = archive.Ring.Reserve(TimeSpan.FromTicks(end), TimeSpan.FromTicks(end - segments[0].StartTicks));
        var writer = new ReplayClipWriter(archive, ffmpeg, fps, false, () => 0, () => false, false, output, prefix, journal);
        var result = await writer.SaveAsync(new SaveWork(reservation, 0), token);
        if (result.Status == "Published") {
            await File.WriteAllTextAsync(Path.Combine(Root, "completed.json"), JsonSerializer.Serialize(result), CancellationToken.None);
            try { Directory.Delete(archive.Buffer, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return result;
    }
}
