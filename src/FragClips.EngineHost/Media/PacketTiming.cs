using System.Globalization;

namespace FragClips.EngineHost.Media;

internal sealed record PacketTiming(long Count, double Minimum, double Maximum)
{
    public static async Task<PacketTiming> ReadAsync(string ffprobe, string media, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = ProcessRunner.StartProcess(ffprobe,
            ["-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time", "-of", "csv=p=0", media],
            redirectInput: false);
        var error = ProcessRunner.ReadBoundedAsync(process.StandardError);
        using var limit = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, limit.Token);
        using var kill = linked.Token.Register(() => ProcessRunner.KillProcessTree(process));
        long count = 0;
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        try
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(linked.Token)) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.Length > 64 || !double.TryParse(line.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var time) || !double.IsFinite(time))
                    throw new InvalidDataException("PTS de video inválido.");
                count++;
                min = Math.Min(min, time);
                max = Math.Max(max, time);
            }
            await process.WaitForExitAsync(linked.Token);
            if (process.ExitCode != 0) throw new InvalidDataException("Falló validación de PTS: " + (await error).Text);
            return new(count, min, max);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && limit.IsCancellationRequested)
        {
            throw new TimeoutException("Timeout validando los timestamps del clip.");
        }
        finally
        {
            ProcessRunner.KillProcessTree(process);
            await process.WaitForExitAsync(CancellationToken.None);
            await ProcessRunner.DrainQuietlyAsync(error);
        }
    }
}
