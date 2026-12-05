namespace FragClips.Infrastructure;

public static class AtomicFile
{
    private static readonly int[] RetryDelaysMs = [10, 30, 80, 150];

    public static void WriteAllText(string path, string content)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = $"{full}.{Guid.NewGuid():N}.writing";
        try
        {
            File.WriteAllText(temporary, content);
            MoveWithRetry(temporary, full, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
            throw;
        }
    }

    public static async Task WriteAllTextAsync(string path, string content, CancellationToken token)
    {
        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = $"{full}.{Guid.NewGuid():N}.writing";
        try
        {
            await File.WriteAllTextAsync(temporary, content, token);
            MoveWithRetry(temporary, full, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
            throw;
        }
    }

    public static void MoveWithRetry(string source, string destination, bool overwrite)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < RetryDelaysMs.Length)
            {
                Thread.Sleep(RetryDelaysMs[attempt]);
            }
        }
    }
}
