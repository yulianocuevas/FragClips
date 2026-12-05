namespace FragClips.Core.Replay;

public sealed record ReplaySegment(int Index, long StartTicks, long EndTicks, long Bytes);
public sealed record ReplayReservation(Guid Id, long RequestedEndTicks, long RequestedDurationTicks,
    long AvailableStartTicks, bool LimitedHistory);

/// <summary>Thread-safe retention and pinning policy. Owns no files or media APIs.</summary>
public sealed class SegmentRing
{
    private readonly object gate = new();
    private readonly SortedDictionary<int, ReplaySegment> segments = new();
    private readonly Dictionary<Guid, ReplayReservation> reservations = new();
    private readonly long retentionTicks;
    private long historyFloor;

    public SegmentRing(TimeSpan retention)
    {
        if (retention <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retention));
        retentionTicks = retention.Ticks;
    }

    public void Add(ReplaySegment segment)
    {
        if (segment.Index < 0 || segment.StartTicks < 0 || segment.EndTicks <= segment.StartTicks || segment.Bytes < 0)
            throw new ArgumentException("Segmento inválido.");
        lock (gate)
        {
            if (segments.TryGetValue(segment.Index, out var previous))
            {
                if (previous != segment) throw new InvalidOperationException("El segmento cambió después de cerrarse.");
                return;
            }
            if (segment.StartTicks < historyFloor) throw new InvalidOperationException("No se reintroduce un segmento ya retirado.");
            segments.Add(segment.Index, segment);
        }
    }

    public ReplayReservation Reserve(TimeSpan end, TimeSpan duration)
    {
        if (end <= TimeSpan.Zero || duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
        lock (gate)
        {
            var desired = Math.Max(0, end.Ticks - duration.Ticks);
            var earliest = segments.Count == 0 ? historyFloor : Math.Max(historyFloor, segments.Values.First().StartTicks);
            var start = Math.Max(desired, earliest);
            if (start >= end.Ticks) throw new InvalidOperationException("No hay historial para ese intervalo.");
            var result = new ReplayReservation(Guid.NewGuid(), end.Ticks, duration.Ticks, start,
                end.Ticks < duration.Ticks || start > desired);
            reservations.Add(result.Id, result);
            return result;
        }
    }

    public IReadOnlyList<ReplaySegment>? GetReady(Guid reservationId)
    {
        lock (gate)
        {
            if (!reservations.TryGetValue(reservationId, out var reservation)) throw new InvalidOperationException("Reserva liberada o inexistente.");
            var selected = segments.Values.Where(s => Overlaps(s, reservation)).OrderBy(s => s.StartTicks).ToArray();
            if (selected.Length == 0 || selected[0].StartTicks > reservation.AvailableStartTicks
                || selected[^1].EndTicks < reservation.RequestedEndTicks) return null;
            for (var i = 1; i < selected.Length; i++)
                if (Math.Abs(selected[i].StartTicks - selected[i - 1].EndTicks) > TimeSpan.TicksPerMillisecond * 50) return null;
            return selected;
        }
    }

    public void Release(Guid reservationId) { lock (gate) reservations.Remove(reservationId); }

    public IReadOnlyList<ReplaySegment> ClosedAfter(int index)
    {
        lock (gate) return segments.Values.Where(s => s.Index > index).ToArray();
    }

    public IReadOnlyList<ReplaySegment> EvictExpired()
    {
        lock (gate)
        {
            if (segments.Count == 0) return [];
            var cutoff = segments.Values.Max(s => s.EndTicks) - retentionTicks;
            var expired = segments.Values.Where(s => s.EndTicks <= cutoff
                && !reservations.Values.Any(r => Overlaps(s, r))).ToArray();
            foreach (var item in expired) { segments.Remove(item.Index); historyFloor = Math.Max(historyFloor, item.EndTicks); }
            return expired;
        }
    }

    /// <summary>Proactively evicts oldest unreserved segments to keep ring bytes within quota before aborting.</summary>
    public IReadOnlyList<ReplaySegment> EvictForQuota(long targetMaxBytes)
    {
        if (targetMaxBytes < 0) throw new ArgumentOutOfRangeException(nameof(targetMaxBytes));
        lock (gate)
        {
            var total = segments.Values.Sum(s => s.Bytes);
            if (total <= targetMaxBytes || segments.Count <= 1) return [];
            var evicted = new List<ReplaySegment>();
            foreach (var item in segments.Values.OrderBy(s => s.StartTicks).ToArray())
            {
                if (total <= targetMaxBytes || segments.Count <= 1) break;
                if (reservations.Values.Any(r => Overlaps(item, r))) continue;
                segments.Remove(item.Index);
                historyFloor = Math.Max(historyFloor, item.EndTicks);
                total -= item.Bytes;
                evicted.Add(item);
            }
            return evicted;
        }
    }

    public (int Segments, int Reservations, long Bytes) State
    {
        get { lock (gate) return (segments.Count, reservations.Count, segments.Values.Sum(s => s.Bytes)); }
    }

    private static bool Overlaps(ReplaySegment segment, ReplayReservation reservation) =>
        segment.StartTicks < reservation.RequestedEndTicks && segment.EndTicks > reservation.AvailableStartTicks;
}
