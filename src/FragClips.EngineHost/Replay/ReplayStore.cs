using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FragClips.Core.Replay;

namespace FragClips.EngineHost.Replay;

internal sealed class ReplayStore
{
    private readonly AppendingLines manifest = new();
    private readonly SortedDictionary<int, (long Start, long End)> waiting = new();
    private readonly Stopwatch diskAuditTimer = Stopwatch.StartNew();
    private int lastIndex = -1;

    public SegmentRing Ring { get; }
    public string Root { get; }
    public string Buffer { get; }
    public bool Audio { get; }
    public bool Microphone { get; }
    public long MaximumBytesObserved { get; private set; }
    public int EvictedSegments { get; private set; }
    private int producerCompleted;
    public bool ProducerCompleted
    {
        get => Volatile.Read(ref producerCompleted) != 0;
        set => Volatile.Write(ref producerCompleted, value ? 1 : 0);
    }

    public ReplayStore(string root, TimeSpan retention, bool audio, bool microphone)
    {
        Root = Path.GetFullPath(root);
        Buffer = Path.Combine(Root, "buffer");
        Audio = audio;
        Microphone = microphone;
        Ring = new SegmentRing(retention);
        Directory.CreateDirectory(Buffer);
        Directory.CreateDirectory(Path.Combine(Buffer, "audio"));
        Directory.CreateDirectory(Path.Combine(Buffer, "microphone"));
        Directory.CreateDirectory(Path.Combine(Root, "clips"));
        Directory.CreateDirectory(Path.Combine(Root, "operations"));
    }

    public string VideoPath(int index) => OwnedPath($"segment-{index:D6}.mkv");
    public string AudioPath(int index, bool microphone = false) =>
        OwnedPath($"{(microphone ? "microphone" : "audio")}/audio-{index:D6}.wav");

    public string OwnedPath(string relative)
    {
        var path = Path.GetFullPath(Path.Combine(Buffer, relative));
        if (!path.StartsWith(Buffer + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La ruta temporal sale del directorio del búfer.");
        return path;
    }

    public void Ingest()
    {
        var list = Path.Combine(Buffer, "segments.csv");
        foreach (var line in manifest.Read(list))
        {
            var fields = line.Trim().Split(',');
            if (fields.Length != 3) throw new InvalidDataException("Manifest de segmentos inválido.");
            var filename = fields[0].Trim('"');
            var match = Regex.Match(Path.GetFileName(filename), @"^segment-(\d{6})\.mkv$");
            if (!match.Success) throw new InvalidDataException("Nombre de segmento no reconocido.");
            var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            var expected = VideoPath(index);
            if (Path.IsPathFullyQualified(filename) && !string.Equals(Path.GetFullPath(filename), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El manifest referencia un archivo ajeno.");
            if (!Path.IsPathFullyQualified(filename) && filename != Path.GetFileName(filename))
                throw new InvalidDataException("El manifest incluye una ruta relativa no permitida.");
            if (index <= lastIndex || waiting.ContainsKey(index))
                throw new InvalidDataException("Manifest con índices repetidos o fuera de orden.");
            var start = TimeSpan.FromSeconds(double.Parse(fields[1], CultureInfo.InvariantCulture)).Ticks;
            var end = TimeSpan.FromSeconds(double.Parse(fields[2], CultureInfo.InvariantCulture)).Ticks;
            waiting.Add(index, (start, end));
            if (waiting.Count > 32)
                throw new InvalidDataException("Audio o video sin cerrar: demasiados segmentos pendientes.");
        }
        foreach (var entry in waiting.ToArray())
        {
            var index = entry.Key;
            var expected = VideoPath(index);
            if (!File.Exists(expected) || (Audio && !File.Exists(AudioPath(index))) || (Microphone && !File.Exists(AudioPath(index, true))))
                break;
            var bytes = new FileInfo(expected).Length;
            if (Audio) bytes += new FileInfo(AudioPath(index)).Length;
            if (Microphone) bytes += new FileInfo(AudioPath(index, true)).Length;
            Ring.Add(new ReplaySegment(index, entry.Value.Start, entry.Value.End, bytes));
            lastIndex = index;
            waiting.Remove(index);
        }
    }

    public void EvictExpired() => DeleteSegments(Ring.EvictExpired());

    /// <summary>Proactively evicts oldest unreserved segments if ring approaches the byte quota.</summary>
    public void EvictForQuota(long targetMaxBytes) => DeleteSegments(Ring.EvictForQuota(targetMaxBytes));

    private void DeleteSegments(IReadOnlyList<ReplaySegment> evicted)
    {
        foreach (var segment in evicted)
        {
            // Only deterministic files created inside this session. Never recurse/delete a clip or external path.
            SafeDelete(VideoPath(segment.Index));
            if (Audio) SafeDelete(AudioPath(segment.Index));
            if (Microphone) SafeDelete(AudioPath(segment.Index, true));
            EvictedSegments++;
        }
    }

    private static void SafeDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Fast budget check for the 40 Hz replay loop: tracks ring bytes in memory, proactively trims
    /// oldest unreserved segments near quota, and runs full NTFS directory + DriveInfo audit every 3 s.
    /// </summary>
    public void CheckBudgetLive(long maximumBytes)
    {
        var ringBytes = Ring.State.Bytes;
        MaximumBytesObserved = Math.Max(MaximumBytesObserved, ringBytes);
        if (ringBytes > (long)(maximumBytes * 0.90))
        {
            EvictForQuota((long)(maximumBytes * 0.80));
        }
        if (diskAuditTimer.Elapsed >= TimeSpan.FromSeconds(3))
        {
            diskAuditTimer.Restart();
            CheckBudget(maximumBytes);
        }
    }

    public void CheckBudget(long maximumBytes)
    {
        var bytes = ScanBufferBytes();
        if (bytes > maximumBytes)
        {
            // Try proactive eviction of oldest unreserved segments before aborting the session.
            EvictForQuota((long)(maximumBytes * 0.80));
            bytes = ScanBufferBytes();
        }
        MaximumBytesObserved = Math.Max(MaximumBytesObserved, bytes);
        if (bytes > maximumBytes)
            throw new IOException("Cuota del búfer superada; se detiene captura sin borrar clips guardados.");
        if (new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace < 2L * 1024 * 1024 * 1024)
            throw new IOException("Reserva de disco insuficiente; no se borran medios del usuario.");
    }

    private long ScanBufferBytes() =>
        Directory.EnumerateFiles(Buffer, "*", SearchOption.AllDirectories).Sum(path =>
        {
            try { return new FileInfo(path).Length; } catch (FileNotFoundException) { return 0; }
        });

    public async Task WriteOperationAsync(Guid id, object operation, CancellationToken token)
    {
        var destination = Path.Combine(Root, "operations", $"{id:N}.operation.json");
        var temporary = $"{destination}.{Guid.NewGuid():N}.writing";
        try
        {
            await File.WriteAllTextAsync(temporary,
                JsonSerializer.Serialize(operation, new JsonSerializerOptions { WriteIndented = true }), token);
            File.Move(temporary, destination, overwrite: true);
        }
        catch
        {
            SafeDelete(temporary);
            throw;
        }
    }

    /// <summary>
    /// Startup reconciliation: cleans up orphaned .partial.mp4, .writing, .ffconcat and stale
    /// dead-session temporary buffer files without ever deleting confirmed .mp4 clips.
    /// </summary>
    public static int ReconcileOrphans(string sessionsRoot)
    {
        if (string.IsNullOrWhiteSpace(sessionsRoot) || !Directory.Exists(sessionsRoot)) return 0;
        var cleaned = 0;
        var cutoffUtc = DateTime.UtcNow - TimeSpan.FromMinutes(2);
        try
        {
            foreach (var sessionDir in Directory.EnumerateDirectories(sessionsRoot, "session-*", SearchOption.TopDirectoryOnly))
            {
                var clipsDir = Path.Combine(sessionDir, "clips");
                if (Directory.Exists(clipsDir))
                {
                    foreach (var orphan in Directory.EnumerateFiles(clipsDir, "*.partial.mp4")
                        .Concat(Directory.EnumerateFiles(clipsDir, "*.writing")))
                    {
                        try
                        {
                            if (File.GetLastWriteTimeUtc(orphan) < cutoffUtc) { File.Delete(orphan); cleaned++; }
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                var bufferDir = Path.Combine(sessionDir, "buffer");
                if (Directory.Exists(bufferDir) && Directory.GetLastWriteTimeUtc(bufferDir) < cutoffUtc)
                {
                    foreach (var temp in Directory.EnumerateFiles(bufferDir, "*.mkv", SearchOption.AllDirectories)
                        .Concat(Directory.EnumerateFiles(bufferDir, "*.wav", SearchOption.AllDirectories))
                        .Concat(Directory.EnumerateFiles(bufferDir, "*.ffconcat", SearchOption.AllDirectories))
                        .Concat(Directory.EnumerateFiles(bufferDir, "*.writing", SearchOption.AllDirectories)))
                    {
                        try
                        {
                            if (File.GetLastWriteTimeUtc(temp) < cutoffUtc) { File.Delete(temp); cleaned++; }
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return cleaned;
    }
}
