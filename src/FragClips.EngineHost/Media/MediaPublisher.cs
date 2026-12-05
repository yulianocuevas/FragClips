using System.Runtime.InteropServices;
using System.Text;

namespace FragClips.EngineHost.Media;

/// <summary>Publishes a completed internal file by rename; cross-volume copies stay hidden until complete.</summary>
internal static class MediaPublisher
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathNameW(string path, StringBuilder volumePath, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string volumePath, StringBuilder volumeName, int length);

    private static string? Volume(string path)
    {
        var mount = new StringBuilder(32768);
        var volume = new StringBuilder(80);
        return GetVolumePathNameW(path, mount, mount.Capacity)
            && GetVolumeNameForVolumeMountPointW(mount.ToString(), volume, volume.Capacity) ? volume.ToString() : null;
    }

    public static async Task PublishAsync(string source, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(destination)) throw new IOException("Ya existe el archivo de destino.");
        var sourceVolume = Volume(source);
        var targetVolume = Volume(Path.GetDirectoryName(destination)!);
        if (sourceVolume is not null && string.Equals(sourceVolume, targetVolume, StringComparison.OrdinalIgnoreCase))
        {
            // File.Move itself can copy across volumes; only use it directly after verifying volume identity.
            File.Move(source, destination, overwrite: false);
            return;
        }

        var staging = Path.Combine(Path.GetDirectoryName(destination)!, ".fragclips-" + Guid.NewGuid().ToString("N") + ".publishing");
        try
        {
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                File.SetAttributes(staging, FileAttributes.Hidden | FileAttributes.Temporary);
                await using var input = File.OpenRead(source);
                await input.CopyToAsync(output, token);
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.SetAttributes(staging, FileAttributes.Normal);
            File.Move(staging, destination, overwrite: false);
            // A failed cleanup must not turn a confirmed publication into a failed save.
            try { File.Delete(source); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        finally
        {
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
