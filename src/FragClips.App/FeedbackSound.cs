using System.Runtime.InteropServices;

namespace FragClips.App;

/// <summary>
/// Generates a subtle, crisp two-tone in-memory WAV chime played asynchronously via Win32 PlaySound
/// when an Instant Replay clip is saved in-game, requiring no external audio files.
/// </summary>
internal static class FeedbackSound
{
    private const uint SndAsync = 0x0001;
    private const uint SndNoDefault = 0x0002;
    private const uint SndMemory = 0x0004;

    private static readonly byte[] SaveChimeWav = BuildChimeWav(783.99, 1046.50, 0.14); // G5 -> C6
    private static readonly byte[] ReadyChimeWav = BuildChimeWav(523.25, 659.25, 0.12); // C5 -> E5
    private static readonly byte[] ErrorChimeWav = BuildChimeWav(330.0, 246.94, 0.16);  // E4 -> B3

    [DllImport("winmm.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(byte[] pszSound, nint hmod, uint fdwSound);

    public static void PlaySaved()
    {
        try { _ = PlaySound(SaveChimeWav, 0, SndMemory | SndAsync | SndNoDefault); }
        catch { /* Audio feedback is strictly best-effort. */ }
    }

    public static void PlayReady()
    {
        try { _ = PlaySound(ReadyChimeWav, 0, SndMemory | SndAsync | SndNoDefault); }
        catch { }
    }

    public static void PlayRejected()
    {
        try { _ = PlaySound(ErrorChimeWav, 0, SndMemory | SndAsync | SndNoDefault); }
        catch { }
    }

    private static byte[] BuildChimeWav(double freq1, double freq2, double durationSeconds)
    {
        const int sampleRate = 44100;
        var totalSamples = (int)(sampleRate * durationSeconds);
        var half = totalSamples / 2;
        var dataBytes = totalSamples * 2;
        var buffer = new byte[44 + dataBytes];

        void WriteInt32(int offset, int value) => BitConverter.TryWriteBytes(buffer.AsSpan(offset, 4), value);
        void WriteInt16(int offset, short value) => BitConverter.TryWriteBytes(buffer.AsSpan(offset, 2), value);

        buffer[0] = (byte)'R'; buffer[1] = (byte)'I'; buffer[2] = (byte)'F'; buffer[3] = (byte)'F';
        WriteInt32(4, 36 + dataBytes);
        buffer[8] = (byte)'W'; buffer[9] = (byte)'A'; buffer[10] = (byte)'V'; buffer[11] = (byte)'E';
        buffer[12] = (byte)'f'; buffer[13] = (byte)'m'; buffer[14] = (byte)'t'; buffer[15] = (byte)' ';
        WriteInt32(16, 16);
        WriteInt16(20, 1); // PCM
        WriteInt16(22, 1); // Mono
        WriteInt32(24, sampleRate);
        WriteInt32(28, sampleRate * 2);
        WriteInt16(32, 2);
        WriteInt16(34, 16);
        buffer[36] = (byte)'d'; buffer[37] = (byte)'a'; buffer[38] = (byte)'t'; buffer[39] = (byte)'a';
        WriteInt32(40, dataBytes);

        for (var i = 0; i < totalSamples; i++)
        {
            var freq = i < half ? freq1 : freq2;
            var localIndex = i < half ? i : i - half;
            var localLen = i < half ? half : totalSamples - half;
            var env = Math.Sin(Math.PI * localIndex / localLen);
            var t = i / (double)sampleRate;
            var sample = (short)(Math.Sin(2.0 * Math.PI * freq * t) * env * 5200.0);
            WriteInt16(44 + i * 2, sample);
        }
        return buffer;
    }
}
