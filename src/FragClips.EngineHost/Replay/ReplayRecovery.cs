using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FragClips.Core.Games;
using FragClips.Core.Replay;
using FragClips.EngineHost.Media;

namespace FragClips.EngineHost.Replay;

internal sealed record ReplaySessionInfo(int Version, int Fps, bool Audio, bool Microphone, string OutputDirectory, string? Prefix);
internal sealed record RecoveryCandidate(string SessionRoot, string Root, ReplaySessionInfo Info, ReplaySegment[] Segments, bool Recording, int? OpenIndex = null);
internal sealed record RecoveryResult(int Published, int Failed, IReadOnlyList<ReplayClipResult> Clips);

/// <summary>Explicit recovery of our closed segments. Never deletes source media or reads another active session.</summary>
internal static class ReplayRecovery
{
    private static bool Regular(string path) => File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    private static bool DirectorySafe(string path) => Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    private static FileStream Lock(string root) => new(Path.Combine(root, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    public static IReadOnlyList<RecoveryCandidate> Scan(string sessionsRoot)
    {
        var result = new List<RecoveryCandidate>();
        if (!DirectorySafe(sessionsRoot)) return result;
        foreach (var session in Directory.EnumerateDirectories(sessionsRoot, "session-*", SearchOption.TopDirectoryOnly).Take(200))
        {
            try
            {
                if (!DirectorySafe(session) || Regular(Path.Combine(session, "completed.json"))) continue;
                var infoPath = Path.Combine(session, "session-info.json");
                if (!Regular(infoPath) || new FileInfo(infoPath).Length > 65536) continue;
                using var held = Lock(session);
                var info = JsonSerializer.Deserialize<ReplaySessionInfo>(File.ReadAllText(infoPath));
                if (info is null || info.Version != 1 || info.Fps is not (15 or 30 or 60 or 120)) continue;
                var buffer = Path.Combine(session, "buffer");
                var manifest = Path.Combine(buffer, "segments.csv");
                if (DirectorySafe(buffer) && Regular(manifest) && new FileInfo(manifest).Length <= 8 * 1024 * 1024)
                {
                    var segments = new List<ReplaySegment>();
                    foreach (var line in File.ReadLines(manifest).Take(43201))
                    {
                        var columns = line.Split(',');
                        if (columns.Length != 3) continue;
                        var match = Regex.Match(Path.GetFileName(columns[0].Trim('"')), @"^segment-(\d{6})\.mkv$");
                        if (!match.Success || !double.TryParse(columns[1], CultureInfo.InvariantCulture, out var start) ||
                            !double.TryParse(columns[2], CultureInfo.InvariantCulture, out var end) ||
                            !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start || end > 86401) continue;
                        var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                        segments.Add(new(index, TimeSpan.FromSeconds(start).Ticks, TimeSpan.FromSeconds(end).Ticks, 0));
                    }
                    var valid = ValidateSegments(session, info, segments.ToArray());
                    if (valid.Length > 0 && !Regular(Path.Combine(session, "recovered.json"))) result.Add(new(session, session, info, valid, false));
                    var lastClosed = segments.Count == 0 ? -1 : segments.Max(s => s.Index);
                    var openIndex = lastClosed + 1;
                    var openPath = Path.Combine(buffer, $"segment-{openIndex:D6}.mkv");
                    if (Regular(openPath) && new FileInfo(openPath).Length is > 1024 and < 256L * 1024 * 1024 &&
                        !Regular(Path.Combine(session, "recovered-tail.json")))
                        result.Add(new(session, session, info with { Audio = false, Microphone = false }, [], false, openIndex));
                }
                var recordings = Path.Combine(session, "recordings");
                if (!DirectorySafe(recordings)) continue;
                foreach (var root in Directory.EnumerateDirectories(recordings).Take(100))
                {
                    if (!DirectorySafe(root) || !Guid.TryParseExact(Path.GetFileName(root), "N", out _) || Regular(Path.Combine(root, "completed.json"))) continue;
                    var path = Path.Combine(root, "recording.json");
                    if (!Regular(path) || new FileInfo(path).Length > 8 * 1024 * 1024) continue;
                    var recording = JsonSerializer.Deserialize<RecordingManifest>(File.ReadAllText(path));
                    if (recording is null || recording.Version != 1 || recording.Segments is null || recording.Segments.Length > 43201 || recording.Fps != info.Fps) continue;
                    var recordingInfo = info with { Audio = recording.Audio, Microphone = recording.Microphone };
                    var valid = ValidateSegments(root, recordingInfo, recording.Segments);
                    if (valid.Length > 0) result.Add(new(session, root, recordingInfo, valid, true));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        }
        return result;
    }

    private static ReplaySegment[] ValidateSegments(string root, ReplaySessionInfo info, ReplaySegment[] source)
    {
        if (source.Any(s => s is null)) return [];
        var buffer = Path.Combine(root, "buffer");
        if (!DirectorySafe(buffer) || (info.Audio && !DirectorySafe(Path.Combine(buffer, "audio"))) ||
            (info.Microphone && !DirectorySafe(Path.Combine(buffer, "microphone")))) return [];
        var result = new List<ReplaySegment>();
        foreach (var segment in source.OrderBy(s => s.StartTicks))
        {
            if (segment.Index is < 0 or > 999999 || segment.StartTicks < 0 || segment.EndTicks <= segment.StartTicks || segment.EndTicks > TimeSpan.FromSeconds(86401).Ticks) continue;
            var video = Path.Combine(buffer, $"segment-{segment.Index:D6}.mkv");
            var audio = Path.Combine(buffer, "audio", $"audio-{segment.Index:D6}.wav");
            var mic = Path.Combine(buffer, "microphone", $"audio-{segment.Index:D6}.wav");
            if (!Regular(video) || (info.Audio && !Regular(audio)) || (info.Microphone && !Regular(mic))) continue;
            if (result.Count > 0 && (segment.Index <= result[^1].Index || Math.Abs(segment.StartTicks - result[^1].EndTicks) > TimeSpan.TicksPerMillisecond * 50))
                result.Clear(); // Only recover the final continuous run; never concatenate across a gap.
            var bytes = new FileInfo(video).Length + (info.Audio ? new FileInfo(audio).Length : 0) + (info.Microphone ? new FileInfo(mic).Length : 0);
            result.Add(segment with { Bytes = bytes });
        }
        return result.ToArray();
    }

    public static async Task<RecoveryResult> RecoverAsync(string sessionsRoot, string workRoot, string destination,
        string ffmpeg, string journal, CancellationToken token)
    {
        var clips = new List<ReplayClipResult>(); var failed = 0;
        foreach (var candidate in Scan(sessionsRoot))
        {
            token.ThrowIfCancellationRequested();
            string? ownedWork = null;
            try
            {
                using var held = Lock(candidate.SessionRoot);
                var marker = candidate.OpenIndex is not null ? "recovered-tail.json" : candidate.Recording ? "completed.json" : "recovered.json";
                if (Regular(Path.Combine(candidate.Root, marker))) continue;
                var info = candidate.Info;
                var archive = new ReplayStore(Path.Combine(workRoot, Guid.NewGuid().ToString("N")), TimeSpan.FromDays(1), info.Audio, info.Microphone);
                ownedWork = archive.Root;
                var selected = candidate.Segments;
                if (candidate.OpenIndex is { } openIndex)
                {
                    var source = Path.Combine(candidate.Root, "buffer", $"segment-{openIndex:D6}.mkv");
                    var remux = await ProcessRunner.RunAsync(ffmpeg,
                        ["-v", "error", "-nostdin", "-n", "-fflags", "+discardcorrupt", "-i", source, "-map", "0:v:0", "-c:v", "copy", "-an", "-avoid_negative_ts", "make_zero", archive.VideoPath(0)],
                        TimeSpan.FromSeconds(60), token);
                    if (remux.ExitCode != 0 || remux.TimedOut) { failed++; continue; }
                    var probe = await ProcessRunner.RunAsync(Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe"),
                        ["-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames", "-of", "json", archive.VideoPath(0)], TimeSpan.FromSeconds(60), token);
                    if (probe.ExitCode != 0 || probe.TimedOut || probe.OutputTruncated) { failed++; continue; }
                    using var json = JsonDocument.Parse(probe.Output);
                    var frames = int.Parse(json.RootElement.GetProperty("streams")[0].GetProperty("nb_read_frames").GetString()!, CultureInfo.InvariantCulture);
                    if (frames <= 0 || frames > info.Fps * 10) { failed++; continue; }
                    selected = [new ReplaySegment(0, 0, (long)frames * TimeSpan.TicksPerSecond / info.Fps, new FileInfo(archive.VideoPath(0)).Length)];
                    archive.Ring.Add(selected[0]);
                }
                foreach (var segment in candidate.Segments)
                {
                    var buffer = Path.Combine(candidate.Root, "buffer");
                    await ContinuousRecording.RetainAsync(Path.Combine(buffer, $"segment-{segment.Index:D6}.mkv"), archive.VideoPath(segment.Index), token);
                    if (info.Audio) await ContinuousRecording.RetainAsync(Path.Combine(buffer, "audio", $"audio-{segment.Index:D6}.wav"), archive.AudioPath(segment.Index), token);
                    if (info.Microphone) await ContinuousRecording.RetainAsync(Path.Combine(buffer, "microphone", $"audio-{segment.Index:D6}.wav"), archive.AudioPath(segment.Index, true), token);
                    archive.Ring.Add(segment);
                }
                archive.ProducerCompleted = true;
                var first = selected[0]; var last = selected[^1];
                var reservation = archive.Ring.Reserve(TimeSpan.FromTicks(last.EndTicks), TimeSpan.FromTicks(last.EndTicks - first.StartTicks));
                var output = GameClipFolders.DirectoryFor(destination, info.Prefix ?? "Capturas recuperadas");
                var writer = new ReplayClipWriter(archive, ffmpeg, info.Fps, false, () => 0, () => false, true,
                    output, (info.Prefix ?? "FragClips") + (candidate.OpenIndex is not null ? "_Fragmento_sin_audio" : candidate.Recording ? "_Grabacion_recuperada" : "_Recuperado"), journal);
                var result = await writer.SaveAsync(new SaveWork(reservation, 0), token);
                if (result.Status != "Published") { failed++; continue; }
                clips.Add(result);
                await File.WriteAllTextAsync(Path.Combine(candidate.Root, marker), JsonSerializer.Serialize(result), token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or FormatException or KeyNotFoundException) { failed++; }
            finally
            {
                // This new GUID directory contains only links/copies of sources, never the sources themselves.
                if (ownedWork is not null) try { Directory.Delete(ownedWork, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        return new(clips.Count, failed, clips);
    }
}
