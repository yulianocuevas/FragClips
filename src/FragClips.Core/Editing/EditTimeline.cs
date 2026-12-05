namespace FragClips.Core.Editing;

/// <summary>Maps the rendered project clock to a selected original, using the renderer's frame quantization.</summary>
public static class EditTimeline
{
    public static bool TryMapSourceTime(IReadOnlyList<EditSegment> segments, int fps,
        Guid selectedId, double projectSeconds, out double sourceSeconds)
    {
        sourceSeconds = 0;
        if (fps is not (30 or 60 or 120) || !double.IsFinite(projectSeconds) || projectSeconds < 0)
            return false;
        long precedingFrames = 0;
        foreach (var segment in segments)
        {
            var frames = (long)Math.Floor(segment.Duration * fps + 0.000001);
            if (frames <= 0) return false;
            if (segment.Id == selectedId)
            {
                var start = precedingFrames / (double)fps;
                var duration = frames / (double)fps;
                var relative = projectSeconds - start;
                if (relative < -0.000001 || relative > duration + 0.000001) return false;
                sourceSeconds = segment.In + Math.Clamp(relative, 0, duration);
                return true;
            }
            precedingFrames += frames;
        }
        return false;
    }
}
