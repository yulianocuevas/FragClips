using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using FragClips.EngineHost.Windows;

namespace FragClips.EngineHost.Media;

internal sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut, bool OutputTruncated);

internal static class ProcessRunner
{
    private const int MaximumOutputCharacters = 65_536;

    public static Process StartProcess(string executable, IEnumerable<string> arguments, bool redirectInput = true)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        var process = new Process { StartInfo = info };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException("No se pudo iniciar " + Path.GetFileName(executable));
            ChildProcessJob.Attach(process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
        return process;
    }

    public static void KillProcessTree(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or ObjectDisposedException)
        {
            // Process exited or access was denied during teardown race.
        }
    }

    public static async Task DrainQuietlyAsync(Task? task)
    {
        if (task is null) return;
        try { await task; }
        catch (Exception) { /* Primary process error is already reported upstream. */ }
    }

    public static async Task<ProcessResult> RunAsync(
        string executable, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = StartProcess(executable, arguments, redirectInput: false);
        var stdout = ReadBoundedAsync(process.StandardOutput);
        var stderr = ReadBoundedAsync(process.StandardError);
        using var limit = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            await process.WaitForExitAsync(CancellationToken.None);
            timedOut = limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
        }
        var output = await stdout;
        var error = await stderr;
        cancellationToken.ThrowIfCancellationRequested();
        return new ProcessResult(process.ExitCode, output.Text, error.Text, timedOut, output.Truncated || error.Truncated);
    }

    internal static async Task<(string Text, bool Truncated)> ReadBoundedAsync(StreamReader reader)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer)) > 0)
        {
            var remaining = MaximumOutputCharacters - result.Length;
            if (remaining > 0) result.Append(buffer, 0, Math.Min(read, remaining));
            if (read > remaining) truncated = true;
            // Continue draining even when full: otherwise child processes can deadlock.
        }
        return (result.ToString(), truncated);
    }
}
