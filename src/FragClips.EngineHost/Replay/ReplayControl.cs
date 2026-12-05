using System.Threading.Channels;

namespace FragClips.EngineHost.Replay;

internal sealed record ReplayUpdate(string Stage, double ElapsedSeconds, int Frames, int Pending, ReplayClipResult? Clip = null,int DuplicatedSlots=0,int LateSlots=0)
{
    public RecordingUpdate? Recording { get; init; }
    public bool AudioDegraded { get; init; }
    public ulong SourceWindowHandle { get; init; }
}

/// <summary>Bounded command boundary for a live session. No Windows/UI dependencies.</summary>
internal sealed class ReplayControl
{
    public int MaximumRequests { get; }
    public ReplayControl(int maximumRequests=20)
    {if(maximumRequests is <1 or >1000)throw new ArgumentOutOfRangeException(nameof(maximumRequests));MaximumRequests=maximumRequests;}
    private readonly Channel<double> requests = Channel.CreateBounded<double>(new BoundedChannelOptions(4)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private int active;
    private int accepted;
    private int unfinished;
    private int recordingState, stopRequested;
    private readonly Channel<bool> recordingCommands = Channel.CreateBounded<bool>(2);
    public bool RecordingBusy => Volatile.Read(ref recordingState) != 0;
    public bool IsStopRequested => Volatile.Read(ref stopRequested) != 0;
    public bool TryStartRecording() => ChangeRecording(0, 1, true);
    public bool TryStopRecording() => ChangeRecording(1, 2, false);
    private bool ChangeRecording(int before, int after, bool start)
    {
        if (!IsActive || IsStopRequested || Interlocked.CompareExchange(ref recordingState, after, before) != before) return false;
        if (recordingCommands.Writer.TryWrite(start)) return true;
        Interlocked.CompareExchange(ref recordingState, before, after);
        return false;
    }
    internal bool ReadRecording(out bool start) => recordingCommands.Reader.TryRead(out start);
    internal void RecordingCompleted() => Volatile.Write(ref recordingState, 0);
    public void RequestStop() => Volatile.Write(ref stopRequested, 1);
    public bool IsActive => Volatile.Read(ref active) == 1;
    public int QueuedRequests => requests.Reader.Count;
    public int Outstanding => Volatile.Read(ref unfinished);
    internal void Complete() => Interlocked.Decrement(ref unfinished);
    public bool TrySave(double seconds)
    {
        if(!IsActive || IsStopRequested || !double.IsFinite(seconds) || seconds is <= 0 or > 600)return false;
        if(Interlocked.Increment(ref accepted)>MaximumRequests){Interlocked.Decrement(ref accepted);return false;}
        Interlocked.Increment(ref unfinished);
        if(requests.Writer.TryWrite(seconds))return true;
        Interlocked.Decrement(ref unfinished);
        Interlocked.Decrement(ref accepted);return false;
    }
    internal bool TryRead(out double seconds) => requests.Reader.TryRead(out seconds);
    internal void Activate() => Volatile.Write(ref active, 1);
    internal void Deactivate() { Volatile.Write(ref active, 0); requests.Writer.TryComplete(); }
}
